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
            var value = TextEncoding.RemoveNonPrintableCharacters(TextEncoding.DecodeCaretEncoding(tolerance.Text), preserveLineBreaks: false);
            var direction = tolerance.Direction;
            var rotation = Math.Abs(direction.X) > 1e-8 || Math.Abs(direction.Y) > 1e-8
                ? Math.Atan2(direction.Y, direction.X) * 180.0 / Math.PI
                : 0.0;
            return TextPathGeometry.AddTextPath(
                scene,
                GeometryWriter.GetLayer(scene, tolerance.Layer?.Name),
                value,
                tolerance.InsertionPoint,
                tolerance.Style?.TextHeight ?? 1.0,
                rotation,
                1.0,
                StyleResolver.GetColor(tolerance.Color, tolerance.Layer, tolerance.Transparency),
                tolerance.Style?.Style ?? TextStyle.Default,
                context.Fonts,
                normal: tolerance.Normal,
                styleEntity: tolerance);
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
