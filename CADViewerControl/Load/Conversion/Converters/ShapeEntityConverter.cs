// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using ACadSharp.Entities;
using ACadSharp.Tables;
using CSMath;
using CadViewer3D.Mathematics;
using SceneGraph = CadViewer3D.Scene.Scene;
using CadViewer3D;

namespace CadViewer3D.Load
{

    internal sealed class ShapeEntityConverter : IEntityConverter
    {
        public bool TryConvert(SceneGraph scene, Entity entity, Entity sourceEntity, LoadContext context) =>
            entity switch
            {
                Shape shape => ConvertShape(scene, shape, context),
                Tolerance tolerance => ConvertTolerance(scene, tolerance, context),
                _ => false
            };
        private bool ConvertTolerance(SceneGraph scene, Tolerance tolerance, LoadContext context)
        {
            var layer = GeometryWriter.GetLayer(scene, tolerance.Layer?.Name);
            var dimScale = tolerance.Style?.ScaleFactor > 0 ? tolerance.Style.ScaleFactor : 1.0;
            var textHeight = (tolerance.Style?.TextHeight > 0 ? tolerance.Style.TextHeight : 1.0) * dimScale;
            var textStyle = tolerance.Style?.Style ?? TextStyle.Default;
            var widthFactor = textStyle.Width > 1e-8 ? textStyle.Width : 1.0;
            var color = StyleResolver.GetColor(tolerance.Color, tolerance.Layer, tolerance.Transparency);
            var ocsDirection = DxfGeometryTransform.WorldToOcs(tolerance.Direction, tolerance.Normal);
            var rotation = ocsDirection.X * ocsDirection.X + ocsDirection.Y * ocsDirection.Y > 1e-16
                ? Math.Atan2(ocsDirection.Y, ocsDirection.X) * 180.0 / Math.PI
                : 0.0;

            var rows = ParseToleranceRows(tolerance.Text);
            if (rows.Count == 0)
                return false;

            var fonts = context.Fonts;
            var fontName = fonts.GetFontName(textStyle);
            var cjkFontName = fonts.GetCjkFontName(textStyle);
            var rowHeight = 2.0 * textHeight;
            var padX = 0.5 * textHeight;
            var frameSegments = new List<Vec3>();
            var textPlacements = new List<(string Text, double X, double Y)>();

            Vec3 MapLocal(double x, double y) =>
                DxfCoordinateMap.Map(DxfCoordinateMap.AddPlanarOffsetToWorld(
                    tolerance.InsertionPoint, x, y, rotation, tolerance.Normal));

            for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
            {
                var cells = rows[rowIndex];
                var rowTop = rowHeight * 0.5 - rowIndex * rowHeight;
                var rowBottom = rowTop - rowHeight;
                var cursorX = 0.0;
                var cellWidths = new double[cells.Count];
                for (var cellIndex = 0; cellIndex < cells.Count; cellIndex++)
                {
                    var cellText = cells[cellIndex];
                    var measuredWidth = string.IsNullOrEmpty(cellText)
                        ? 0.0
                        : FontLoader.MeasureWidth(cellText, fontName, cjkFontName, (float)textHeight, fonts) * widthFactor;
                    cellWidths[cellIndex] = Math.Max(rowHeight, measuredWidth + 2.0 * padX);
                    if (!string.IsNullOrEmpty(cellText))
                    {
                        var ascent = FontLoader.GetBaselineAscent(cellText, fontName, cjkFontName, (float)textHeight, fonts);
                        var textX = cursorX + (cellWidths[cellIndex] - measuredWidth) * 0.5;
                        var textY = rowBottom + (rowHeight - ascent) * 0.5;
                        textPlacements.Add((cellText, textX, textY));
                    }

                    cursorX += cellWidths[cellIndex];
                    if (cellIndex + 1 < cells.Count)
                    {
                        frameSegments.Add(MapLocal(cursorX, rowBottom));
                        frameSegments.Add(MapLocal(cursorX, rowTop));
                    }
                }

                var rowWidth = cursorX;
                frameSegments.Add(MapLocal(0, rowTop));
                frameSegments.Add(MapLocal(rowWidth, rowTop));
                frameSegments.Add(MapLocal(0, rowBottom));
                frameSegments.Add(MapLocal(rowWidth, rowBottom));
                frameSegments.Add(MapLocal(0, rowBottom));
                frameSegments.Add(MapLocal(0, rowTop));
                frameSegments.Add(MapLocal(rowWidth, rowBottom));
                frameSegments.Add(MapLocal(rowWidth, rowTop));
            }

            var loaded = GeometryWriter.AddLineSegments(
                scene,
                layer,
                frameSegments,
                tolerance,
                CadViewer3D.Scene.GeometryRenderRole.AnnotationLine,
                color);

            foreach (var (text, localX, localY) in textPlacements)
            {
                var worldPos = DxfCoordinateMap.AddPlanarOffsetToWorld(
                    tolerance.InsertionPoint, localX, localY, rotation, tolerance.Normal);
                loaded |= TextPathGeometry.AddTextPath(
                    scene,
                    layer,
                    text,
                    worldPos,
                    textHeight,
                    rotation,
                    widthFactor,
                    color,
                    textStyle,
                    fonts,
                    normal: tolerance.Normal,
                    styleEntity: tolerance);
            }

            return loaded;
        }

        private static List<List<string>> ParseToleranceRows(string? rawText)
        {
            if (string.IsNullOrEmpty(rawText))
                return [];

            var normalized = rawText
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n')
                .Replace("\\P", "\n", StringComparison.Ordinal)
                .Replace("^J", "\n", StringComparison.Ordinal);

            var rows = new List<List<string>>();
            foreach (var rawRow in normalized.Split('\n'))
            {
                if (rawRow.Length == 0 && rows.Count > 0)
                    continue;

                var rawCells = SplitToleranceCells(rawRow);
                var cells = new List<string>(rawCells.Count);
                foreach (var rawCell in rawCells)
                {
                    var gdtDecoded = DecodeGdtFontRuns(rawCell);
                    var stripped = gdtDecoded.Replace("{", string.Empty, StringComparison.Ordinal)
                        .Replace("}", string.Empty, StringComparison.Ordinal);
                    cells.Add(TextEncoding.DecodeDxfText(stripped));
                }

                if (cells.Count > 0)
                    rows.Add(cells);
            }

            return rows;
        }

        private static List<string> SplitToleranceCells(string row)
        {
            var cells = new List<string>();
            var start = 0;
            for (var index = 0; index + 2 < row.Length; index++)
            {
                if (row[index] == '%' && row[index + 1] == '%' && row[index + 2] is 'v' or 'V')
                {
                    cells.Add(row[start..index]);
                    index += 2;
                    start = index + 1;
                }
            }

            var tail = row[start..];
            if (tail.Length > 0 || cells.Count == 0)
                cells.Add(tail);
            return cells;
        }

        private static string DecodeGdtFontRuns(string text)
        {
            if (!text.Contains("gdt", StringComparison.OrdinalIgnoreCase))
                return text;

            var builder = new System.Text.StringBuilder(text.Length);
            var inGdt = false;
            var braceDepth = 0;
            var gdtBraceDepth = -1;

            for (var index = 0; index < text.Length; index++)
            {
                var ch = text[index];
                if (ch == '{')
                {
                    braceDepth++;
                    continue;
                }
                if (ch == '}')
                {
                    if (inGdt && braceDepth == gdtBraceDepth)
                    {
                        inGdt = false;
                        gdtBraceDepth = -1;
                    }
                    if (braceDepth > 0)
                        braceDepth--;
                    continue;
                }

                if (ch == '\\' && index + 1 < text.Length && text[index + 1] is 'f' or 'F')
                {
                    var semicolon = text.IndexOf(';', index + 2);
                    if (semicolon > index + 2)
                    {
                        var spec = text.AsSpan(index + 2, semicolon - (index + 2));
                        var pipe = spec.IndexOf('|');
                        var family = pipe >= 0 ? spec[..pipe] : spec;
                        if (family.Equals("gdt", StringComparison.OrdinalIgnoreCase) ||
                            family.Equals("gdt.shx", StringComparison.OrdinalIgnoreCase))
                        {
                            inGdt = true;
                            gdtBraceDepth = braceDepth;
                            index = semicolon;
                            continue;
                        }

                        if (inGdt)
                        {
                            inGdt = false;
                            gdtBraceDepth = -1;
                        }
                        index = semicolon;
                        continue;
                    }
                }

                builder.Append(inGdt ? MapGdtChar(ch) : ch);
            }

            return builder.ToString();
        }

        private static char MapGdtChar(char ch) => char.ToLowerInvariant(ch) switch
        {
            'a' => '\u2220', // Angularity
            'b' => '\u22A5', // Perpendicularity
            'c' => '\u23E5', // Flatness
            'd' => '\u2313', // Profile of a surface
            'e' => '\u25CB', // Circularity
            'f' => '\u2225', // Parallelism
            'g' => '\u232D', // Cylindricity
            'h' => '\u2197', // Circular runout
            'i' => '\u232F', // Symmetry
            'j' => '\u2316', // Position
            'k' => '\u2312', // Profile of a line
            'l' => '\u24C1', // LMC
            'm' => '\u24C2', // MMC
            'n' => '\u2205', // Diameter
            'p' => '\u24C5', // Projected tolerance zone
            'r' => '\u25CE', // Concentricity
            's' => '\u24C8', // RFS
            't' => '\u2330', // Total runout
            'u' => '\u23E4', // Straightness
            _ => ch
        };

        private bool ConvertShape(SceneGraph scene, Shape shape, LoadContext context)
        {
            var shapeName = shape.ShapeName;
            var resolution = context.ShapeFiles.Resolve(shapeName, shape.ShapeStyle?.Filename);

            string OmissionMessage() => resolution.Kind switch
            {
                ShxShapeCatalog.ResolutionKind.Found =>
                    $"SHAPE '{shapeName}' in '{Path.GetFileName(resolution.FilePath)}' contains no supported drawable strokes; SHAPE geometry was omitted.",
                ShxShapeCatalog.ResolutionKind.FileFoundWithoutName =>
                    $"SHAPE entity's SHX file '{Path.GetFileName(resolution.FilePath)}' was found, but its shape name is unavailable; SHAPE geometry was omitted.",
                ShxShapeCatalog.ResolutionKind.MissingName =>
                    "SHAPE entity has no shape name; SHAPE geometry was omitted.",
                ShxShapeCatalog.ResolutionKind.MissingFile =>
                    $"No SHAPEFILE SHX file was found for shape '{shapeName}' in the drawing directory or configured SHX search paths; SHAPE geometry was omitted.",
                ShxShapeCatalog.ResolutionKind.InvalidFile =>
                    $"SHAPEFILE resources ('{string.Join("', '", resolution.MatchingPaths!.Select(Path.GetFileName))}') were found for shape '{shapeName}', but none are supported SHX shape files; SHAPE geometry was omitted.",
                ShxShapeCatalog.ResolutionKind.Ambiguous =>
                    $"Shape '{shapeName}' was found in multiple SHAPEFILE resources ('{string.Join("', '", resolution.MatchingPaths!.Select(Path.GetFileName))}'); SHAPE geometry was omitted.",
                _ =>
                    $"Shape '{shapeName}' was not defined in the SHAPEFILE resources referenced by the drawing; SHAPE geometry was omitted."
            };

            var kind = resolution.Kind is ShxShapeCatalog.ResolutionKind.MissingFile or ShxShapeCatalog.ResolutionKind.MissingShape
                ? DxfLoadIssueKind.MissingExternalResource
                : DxfLoadIssueKind.StyleDegraded;

            bool Omit(DxfLoadIssueKind issueKind, string message)
            {
                GeometryWriter.AddIssue(context, shape, shape, issueKind, message);
                return false;
            }

            if (resolution.Kind != ShxShapeCatalog.ResolutionKind.Found)
                return Omit(kind, OmissionMessage());

            if (!double.IsFinite(shape.Thickness) || Math.Abs(shape.Thickness) > 1e-8)
                return Omit(DxfLoadIssueKind.StyleDegraded,
                    $"SHAPE '{shapeName}' has non-zero thickness, which is not supported; SHAPE geometry was omitted.");

            if (!double.IsFinite(shape.Size) || shape.Size <= 0 ||
                !double.IsFinite(shape.RelativeXScale) ||
                !double.IsFinite(shape.Rotation) || !double.IsFinite(shape.ObliqueAngle) ||
                !double.IsFinite(shape.InsertionPoint.X) || !double.IsFinite(shape.InsertionPoint.Y) ||
                !double.IsFinite(shape.InsertionPoint.Z) ||
                !double.IsFinite(shape.Normal.X) || !double.IsFinite(shape.Normal.Y) || !double.IsFinite(shape.Normal.Z) ||
                shape.Normal.X == 0 && shape.Normal.Y == 0 && shape.Normal.Z == 0)
                return Omit(DxfLoadIssueKind.StyleDegraded,
                    $"SHAPE '{shapeName}' has invalid transform parameters; SHAPE geometry was omitted.");

            if (!context.ShapeFiles.TryRender(shapeName, resolution, out var strokes))
                return Omit(DxfLoadIssueKind.StyleDegraded, OmissionMessage());

            var cosine = Math.Cos(shape.Rotation);
            var sine = Math.Sin(shape.Rotation);
            var obliqueShear = Math.Tan(shape.ObliqueAngle);
            if (!double.IsFinite(obliqueShear))
                return Omit(DxfLoadIssueKind.StyleDegraded,
                    $"SHAPE '{shapeName}' has invalid transform parameters; SHAPE geometry was omitted.");

            var transformedStrokes = new List<IReadOnlyList<Vec3>>(strokes.Count);
            foreach (var stroke in strokes)
            {
                if (stroke.Points.Count < 2)
                    continue;

                var points = new List<Vec3>(stroke.Points.Count);
                foreach (var point in stroke.Points)
                {
                    var x = (point.X * shape.RelativeXScale + point.Y * obliqueShear) * shape.Size;
                    var y = point.Y * shape.Size;
                    var rotatedX = x * cosine - y * sine;
                    var rotatedY = x * sine + y * cosine;
                    var offset = DxfCoordinateMap.TransformOcsOffsetToWorld(rotatedX, rotatedY, shape.Normal);
                    var world = DxfCoordinateMap.Map(new XYZ(
                        shape.InsertionPoint.X + offset.X,
                        shape.InsertionPoint.Y + offset.Y,
                        shape.InsertionPoint.Z + offset.Z));
                    if (!float.IsFinite(world.X) || !float.IsFinite(world.Y) || !float.IsFinite(world.Z))
                        return Omit(DxfLoadIssueKind.StyleDegraded,
                            $"SHAPE '{shapeName}' has invalid transform parameters; SHAPE geometry was omitted.");
                    points.Add(world);
                }

                transformedStrokes.Add(points);
            }

            if (transformedStrokes.Count == 0)
                return Omit(DxfLoadIssueKind.StyleDegraded, OmissionMessage());

            var layer = GeometryWriter.GetLayer(scene, shape.Layer?.Name);
            var loaded = false;
            foreach (var points in transformedStrokes)
            {
                loaded |= GeometryWriter.AddLineStrip(
                    scene,
                    layer,
                    points,
                    shape,
                    context: context,
                    deferredEntityNormal: shape.Normal);
            }

            return loaded;
        }
    }
}
