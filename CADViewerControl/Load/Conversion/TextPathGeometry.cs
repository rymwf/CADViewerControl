// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Tables;
using CSMath;
using CadViewer3D.Mathematics;
using CadViewer3D.Scene;
using SceneGraph = CadViewer3D.Scene.Scene;
using ViewerLayer = CadViewer3D.Scene.Layer;
using ViewerVertex = CadViewer3D.Scene.Vertex;

namespace CadViewer3D.Load
{
    internal static class TextPathGeometry
    {
        internal static bool HasAlignmentPoint(TextEntity text)
        {
            if (text.HorizontalAlignment == TextHorizontalAlignment.Left &&
                text.VerticalAlignment == TextVerticalAlignmentType.Baseline)
            {
                return false;
            }

            if (!text.HasAlignmentPoint)
                return false;

            if (text.HorizontalAlignment is TextHorizontalAlignment.Aligned or TextHorizontalAlignment.Fit &&
                text.AlignmentPoint.Equals(XYZ.Zero) &&
                text.InsertPoint.Equals(XYZ.Zero))
            {
                return false;
            }

            return true;
        }

        internal static bool AddTextPath(
            SceneGraph scene,
            ViewerLayer layer,
            string value,
            XYZ position,
            double height,
            double rotation,
            double widthFactor,
            uint color,
            TextStyle? style,
            FontCatalog fonts,
            string? fontNameOverride = null,
            bool mirrorX = false,
            bool mirrorY = false,
            double mirrorOriginX = 0,
            double mirrorOriginY = 0,
            bool vertical = false,
            double obliqueAngle = 0,
            Entity? styleEntity = null,
            XYZ? normal = null,
            bool forceContinuousLineType = false,
            Func<Vec3, Vec3>? transformPoint = null,
            CadViewer3D.Scene.EntityDrawOrderKey? drawOrderKey = null,
            bool isPlanar2D = false,
            float? lineWidthOverride = null,
            System.Drawing.FontStyle fontStyle = System.Drawing.FontStyle.Regular,
            float tracking = 1f,
            string? cjkFontNameOverride = null,
            LoadContext? context = null,
            bool hasColorOverride = false)
        {
            ArgumentNullException.ThrowIfNull(fonts);
            if (string.IsNullOrWhiteSpace(value) || height <= 0)
                return false;

            var geometry = FontLoader.GetFontGeometry(
                value,
                fontNameOverride ?? fonts.GetFontName(style),
                cjkFontNameOverride ?? fonts.GetCjkFontName(style),
                (float)height,
                vertical,
                fonts,
                fontStyle,
                tracking);
            if (geometry.OutlineTriangles.Length < 6 && geometry.ShapeLineSegments.Length < 4)
                return false;

            var angle = Common.Deg2Rad(rotation);
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);
            var textNormal = normal ?? XYZ.AxisZ;
            var obliqueShear = (float)Math.Tan(Common.Deg2Rad(obliqueAngle));
            List<Vec3> TransformVertices(float[] vertices)
            {
                var points = new List<Vec3>(vertices.Length / 2);
                for (var i = 0; i < vertices.Length; i += 2)
                {
                    var x = vertices[i] * (float)widthFactor;
                    var y = vertices[i + 1];
                    x += y * obliqueShear;
                    if (mirrorX)
                        x = (float)(2 * mirrorOriginX - x);
                    if (mirrorY)
                        y = (float)(2 * mirrorOriginY - y);
                    var rotatedX = x * cos - y * sin;
                    var rotatedY = x * sin + y * cos;
                    var offset = DxfCoordinateMap.TransformOcsOffsetToWorld(rotatedX, rotatedY, textNormal);
                    var mapped = DxfCoordinateMap.Map(new XYZ(
                        position.X + offset.X,
                        position.Y + offset.Y,
                        position.Z + offset.Z));
                    points.Add(transformPoint?.Invoke(mapped) ?? mapped);
                }

                return points;
            }

            var loaded = false;
            if (geometry.OutlineTriangles.Length >= 6)
            {
                loaded |= GeometryWriter.AddTriangles(
                    scene,
                    layer,
                    TransformVertices(geometry.OutlineTriangles),
                    new Line(),
                    color,
                    keepFilledInWireframe: true,
                    styleEntity: styleEntity,
                    inheritLayerStyle: styleEntity != null,
                    context: hasColorOverride ? context : null,
                    drawOrderKey: drawOrderKey,
                    isPlanar2D: isPlanar2D);
            }

            if (geometry.ShapeLineSegments.Length >= 4)
            {
                loaded |= AddTextLineSegments(
                    scene,
                    layer,
                    TransformVertices(geometry.ShapeLineSegments),
                    color,
                    styleEntity,
                    forceContinuousLineType,
                    drawOrderKey,
                    isPlanar2D,
                    lineWidthOverride,
                    context: hasColorOverride ? context : null,
                    hasColorOverride: hasColorOverride);
            }

            return loaded;
        }

        internal static bool AddTextDecorationLines(
            SceneGraph scene,
            ViewerLayer layer,
            IReadOnlyList<Vec3> points,
            uint color,
            Entity? styleEntity) =>
            AddTextLineSegments(scene, layer, points, color, styleEntity, forceContinuousLineType: true);

        private static bool AddTextLineSegments(
            SceneGraph scene,
            ViewerLayer layer,
            IReadOnlyList<Vec3> points,
            uint color,
            Entity? styleEntity,
            bool forceContinuousLineType,
            CadViewer3D.Scene.EntityDrawOrderKey? drawOrderKey = null,
            bool isPlanar2D = false,
            float? lineWidthOverride = null,
            LoadContext? context = null,
            bool hasColorOverride = false)
        {
            if (points.Count < 2)
                return false;

            var mesh = GeometryWriter.BeginMesh(scene, layer, styleEntity ?? new Line(), GeometryPrimitive.Lines, color, lineWidthOverride);
            mesh.RenderState.Role = GeometryRenderRole.AnnotationLine;
            if (forceContinuousLineType)
                mesh.RenderState.AssignedLineType = CadViewer3D.Mathematics.LineType.Continuous;
            mesh.DrawOrderKey = drawOrderKey;
            mesh.IsPlanar2D = isPlanar2D;
            if (context?.CaptureBlockStyleInheritance == true && hasColorOverride)
            {
                context.BlockStyleByGeometry[mesh] = BlockStyleInheritance.FromEntity(
                    styleEntity ?? new Line(),
                    hasColorOverride: true);
            }

            foreach (var point in points)
                scene.Vertices.Add(new ViewerVertex(point));
            mesh.vertexCount = (uint)points.Count;
            return true;
        }
    }
}
