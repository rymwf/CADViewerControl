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
        public EntityConversionStatus TryConvert(SceneGraph scene, Entity entity, Entity sourceEntity, LoadContext context) =>
            entity switch
            {
                Shape shape => ConvertShape(scene, shape, context) ? EntityConversionStatus.Converted : EntityConversionStatus.NoGeometry,
                Tolerance tolerance => ConvertTolerance(scene, tolerance, context) ? EntityConversionStatus.Converted : EntityConversionStatus.NoGeometry,
                _ => EntityConversionStatus.NotHandled
            };
        private readonly record struct ToleranceTextRun(
            string Text,
            string? FontName,
            System.Drawing.FontStyle FontStyle);

        private bool ConvertTolerance(SceneGraph scene, Tolerance tolerance, LoadContext context)
        {
            var layer = GeometryWriter.GetLayer(scene, tolerance.Layer?.Name);
            var dimScale = tolerance.Style?.ScaleFactor > 0 ? tolerance.Style.ScaleFactor : 1.0;
            var textHeight = (tolerance.Style?.TextHeight > 0 ? tolerance.Style.TextHeight : 1.0) * dimScale;
            var textStyle = tolerance.Style?.Style ?? TextStyle.Default;
            var widthFactor = textStyle.Width > 1e-8 ? textStyle.Width : 1.0;
            var fonts = context.Fonts;
            var color = StyleResolver.GetColor(tolerance.Color, tolerance.Layer, tolerance.Transparency);
            var frameColor = tolerance.Style != null && !tolerance.Style.DimensionLineColor.IsByBlock
                ? StyleResolver.GetColor(tolerance.Style.DimensionLineColor, tolerance.Layer, tolerance.Transparency)
                : color;
            var textColor = tolerance.Style != null && !tolerance.Style.TextColor.IsByBlock
                ? StyleResolver.GetColor(tolerance.Style.TextColor, tolerance.Layer, tolerance.Transparency)
                : color;
            var baseFontStyle = fonts.GetFontStyle(textStyle);
            var ocsDirection = DxfGeometryTransform.WorldToOcs(tolerance.Direction, tolerance.Normal);
            var rotation = ocsDirection.X * ocsDirection.X + ocsDirection.Y * ocsDirection.Y > 1e-16
                ? Math.Atan2(ocsDirection.Y, ocsDirection.X) * 180.0 / Math.PI
                : 0.0;

            var rows = ParseToleranceRows(tolerance.Text, fonts);
            if (rows.Count == 0)
                return false;

            var fontName = fonts.GetFontName(textStyle);
            var cjkFontName = fonts.GetCjkFontName(textStyle);
            var rowHeight = 2.0 * textHeight;
            var padX = tolerance.Style?.DimensionLineGap > 0
                ? tolerance.Style.DimensionLineGap * dimScale
                : 0.5 * textHeight;
            var frameSegments = new List<Vec3>();
            var textPlacements = new List<(ToleranceTextRun Run, double X, double Y)>();
            var prevRowWidth = 0.0;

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
                    var runs = cells[cellIndex];
                    var measuredWidth = 0.0;
                    var maxAscent = 0.0;
                    for (var runIndex = 0; runIndex < runs.Count; runIndex++)
                    {
                        var run = runs[runIndex];
                        var runFont = run.FontName ?? fontName;
                        var isLastRun = runIndex + 1 == runs.Count;
                        measuredWidth += (isLastRun
                            ? FontLoader.MeasureWidth(run.Text, runFont, cjkFontName, (float)textHeight, fonts, run.FontStyle)
                            : FontLoader.MeasureAdvanceWidth(run.Text, runFont, cjkFontName, (float)textHeight, fonts, run.FontStyle)) * widthFactor;
                        maxAscent = Math.Max(
                            maxAscent,
                            FontLoader.GetBaselineAscent(run.Text, runFont, cjkFontName, (float)textHeight, fonts));
                    }

                    cellWidths[cellIndex] = Math.Max(rowHeight, measuredWidth + 2.0 * padX);
                    if (runs.Count > 0)
                    {
                        var runX = cursorX + (cellWidths[cellIndex] - measuredWidth) * 0.5;
                        var textY = rowBottom + (rowHeight - maxAscent) * 0.5;
                        for (var runIndex = 0; runIndex < runs.Count; runIndex++)
                        {
                            var run = runs[runIndex];
                            var runFont = run.FontName ?? fontName;
                            textPlacements.Add((run, runX, textY));
                            if (runIndex + 1 < runs.Count)
                            {
                                runX += FontLoader.MeasureAdvanceWidth(
                                    run.Text, runFont, cjkFontName, (float)textHeight, fonts, run.FontStyle) * widthFactor;
                            }
                        }
                    }

                    cursorX += cellWidths[cellIndex];
                    if (cellIndex + 1 < cells.Count)
                    {
                        frameSegments.Add(MapLocal(cursorX, rowBottom));
                        frameSegments.Add(MapLocal(cursorX, rowTop));
                    }
                }

                var rowWidth = cursorX;
                if (rowIndex == 0)
                {
                    frameSegments.Add(MapLocal(0, rowTop));
                    frameSegments.Add(MapLocal(rowWidth, rowTop));
                }
                else if (rowWidth > prevRowWidth + 1e-6)
                {
                    frameSegments.Add(MapLocal(prevRowWidth, rowTop));
                    frameSegments.Add(MapLocal(rowWidth, rowTop));
                }
                frameSegments.Add(MapLocal(0, rowBottom));
                frameSegments.Add(MapLocal(rowWidth, rowBottom));
                frameSegments.Add(MapLocal(0, rowBottom));
                frameSegments.Add(MapLocal(0, rowTop));
                frameSegments.Add(MapLocal(rowWidth, rowBottom));
                frameSegments.Add(MapLocal(rowWidth, rowTop));
                prevRowWidth = rowWidth;
            }

            var loaded = GeometryWriter.AddLineSegments(
                scene,
                layer,
                frameSegments,
                tolerance,
                CadViewer3D.Scene.GeometryRenderRole.AnnotationLine,
                frameColor);

            foreach (var (run, localX, localY) in textPlacements)
            {
                var worldPos = DxfCoordinateMap.AddPlanarOffsetToWorld(
                    tolerance.InsertionPoint, localX, localY, rotation, tolerance.Normal);
                loaded |= TextPathGeometry.AddTextPath(
                    scene,
                    layer,
                    run.Text,
                    worldPos,
                    textHeight,
                    rotation,
                    widthFactor,
                    textColor,
                    textStyle,
                    fonts,
                    fontNameOverride: run.FontName,
                    normal: tolerance.Normal,
                    styleEntity: tolerance,
                    fontStyle: run.FontStyle != System.Drawing.FontStyle.Regular ? run.FontStyle : baseFontStyle);
            }

            return loaded;
        }

        private static List<List<List<ToleranceTextRun>>> ParseToleranceRows(string? rawText, FontCatalog fonts)
        {
            if (string.IsNullOrEmpty(rawText))
                return [];

            var normalized = rawText
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n')
                .Replace("\\P", "\n", StringComparison.Ordinal)
                .Replace("^J", "\n", StringComparison.Ordinal);

            var rows = new List<List<List<ToleranceTextRun>>>();
            foreach (var rawRow in normalized.Split('\n'))
            {
                if (rawRow.Length == 0 && rows.Count > 0)
                    continue;

                var rawCells = SplitToleranceCells(rawRow);
                var cells = new List<List<ToleranceTextRun>>(rawCells.Count);
                foreach (var rawCell in rawCells)
                    cells.Add(ParseToleranceCellRuns(rawCell, fonts));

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

        private static List<ToleranceTextRun> ParseToleranceCellRuns(string rawCell, FontCatalog fonts)
        {
            var runs = new List<ToleranceTextRun>();
            if (string.IsNullOrEmpty(rawCell))
                return runs;

            var styleStack = new Stack<(string? FontName, System.Drawing.FontStyle FontStyle)>();
            string? currentFont = null;
            var currentStyle = System.Drawing.FontStyle.Regular;
            var buffer = new System.Text.StringBuilder(rawCell.Length);

            void Flush()
            {
                if (buffer.Length == 0)
                    return;

                var decoded = TextEncoding.DecodeDxfText(buffer.ToString());
                buffer.Clear();
                if (decoded.Length > 0)
                    runs.Add(new ToleranceTextRun(decoded, currentFont, currentStyle));
            }

            for (var index = 0; index < rawCell.Length; index++)
            {
                var ch = rawCell[index];
                if (ch == '{')
                {
                    Flush();
                    styleStack.Push((currentFont, currentStyle));
                    continue;
                }
                if (ch == '}')
                {
                    Flush();
                    if (styleStack.Count > 0)
                        (currentFont, currentStyle) = styleStack.Pop();
                    continue;
                }

                if (ch == '\\' && index + 1 < rawCell.Length)
                {
                    var next = rawCell[index + 1];
                    if (next is '{' or '}' or '\\')
                    {
                        buffer.Append(next);
                        index++;
                        continue;
                    }

                    if (next is 'f' or 'F')
                    {
                        var semicolon = rawCell.IndexOf(';', index + 2);
                        if (semicolon > index + 2)
                        {
                            Flush();
                            var parts = rawCell[(index + 2)..semicolon].Split('|');
                            if (!string.IsNullOrWhiteSpace(parts[0]))
                                currentFont = fonts.ResolveInlineFontName(parts[0], preferShx: next == 'F');
                            currentStyle = ParseToleranceFontStyle(parts);
                            index = semicolon;
                            continue;
                        }
                    }
                }

                buffer.Append(ch);
            }

            Flush();
            return runs;
        }

        private static System.Drawing.FontStyle ParseToleranceFontStyle(string[] fontParts)
        {
            var fontStyle = System.Drawing.FontStyle.Regular;
            for (var partIndex = 1; partIndex < fontParts.Length; partIndex++)
            {
                var part = fontParts[partIndex];
                if (part.Length < 2)
                    continue;

                var key = char.ToLowerInvariant(part[0]);
                if (key is not ('b' or 'i'))
                    continue;

                if (int.TryParse(
                        part.AsSpan(1),
                        System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out var flag) && flag != 0)
                {
                    fontStyle |= key == 'b' ? System.Drawing.FontStyle.Bold : System.Drawing.FontStyle.Italic;
                }
            }

            return fontStyle;
        }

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
