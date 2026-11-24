using System.IO;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Tables;
using CSMath;
using GpuVector3 = OpenTK.Mathematics.Vector3;
using CadViewer3D.Mathematics;
using SceneGraph = CadViewer3D.Scene.Scene;
using ViewerLayer = CadViewer3D.Scene.Layer;
using ViewerVertex = CadViewer3D.Scene.Vertex;

namespace CadViewer3D.Load
{
    internal static class TextPathGeometry
    {
        internal static bool HasAlignmentPoint(TextEntity text) =>
            !text.AlignmentPoint.Equals(XYZ.Zero);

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
            Func<GpuVector3, GpuVector3>? transformPoint = null,
            CadViewer3D.Scene.EntityDrawOrderKey? drawOrderKey = null,
            bool isPlanar2D = false,
            float? lineWidthOverride = null)
        {
            if (string.IsNullOrWhiteSpace(value) || height <= 0)
                return false;

            var geometry = FontLoader.GetFontGeometry(
                value,
                fontNameOverride ?? GetFontName(style),
                GetCjkFontName(style),
                (float)height,
                vertical);
            if (geometry.OutlineTriangles.Length < 6 && geometry.ShapeLineSegments.Length < 4)
                return false;

            var angle = Common.Deg2Rad(rotation);
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);
            var textNormal = normal ?? XYZ.AxisZ;
            var obliqueShear = (float)Math.Tan(Common.Deg2Rad(obliqueAngle));
            List<GpuVector3> TransformVertices(float[] vertices)
            {
                var points = new List<GpuVector3>(vertices.Length / 2);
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
                    inheritLayerStyle: styleEntity != null);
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
                    lineWidthOverride);
            }

            return loaded;
        }

        private static bool AddTextLineSegments(
            SceneGraph scene,
            ViewerLayer layer,
            IReadOnlyList<GpuVector3> points,
            uint color,
            Entity? styleEntity,
            bool forceContinuousLineType,
            CadViewer3D.Scene.EntityDrawOrderKey? drawOrderKey = null,
            bool isPlanar2D = false,
            float? lineWidthOverride = null)
        {
            if (points.Count < 2)
                return false;

            var mesh = GeometryWriter.BeginMesh(scene, layer, styleEntity ?? new Line(), PrimitiveType.Lines, color, lineWidthOverride);
            if (forceContinuousLineType)
                mesh.RenderState.AssignedLineType = CadViewer3D.Mathematics.LineType.Continuous;
            mesh.DrawOrderKey = drawOrderKey;
            mesh.IsPlanar2D = isPlanar2D;

            foreach (var point in points)
                scene.Vertices.Add(new ViewerVertex(point));
            mesh.vertexCount = (uint)points.Count;
            return true;
        }

        internal static string GetFontName(TextStyle? style)
        {
            const string defaultFontFileName = "simplex.shx";
            var font = string.IsNullOrWhiteSpace(style?.Filename) ? defaultFontFileName : style.Filename;
            if (string.Equals(Path.GetExtension(font), ".shx", StringComparison.OrdinalIgnoreCase))
                return EmbeddedShxFont.FontName;

            var fontFamily = Path.GetFileNameWithoutExtension(font);
            return string.IsNullOrWhiteSpace(fontFamily) ? "Arial" : fontFamily;
        }

        internal static string GetCjkFontName(TextStyle? style)
        {
            var bigFont = style?.BigFontFilename;
            if (!string.IsNullOrWhiteSpace(bigFont))
            {
                if (string.Equals(Path.GetExtension(bigFont), ".shx", StringComparison.OrdinalIgnoreCase))
                    return "FangSong";

                var bigFontFamily = Path.GetFileNameWithoutExtension(bigFont);
                if (!string.IsNullOrWhiteSpace(bigFontFamily))
                    return bigFontFamily;
            }

            var font = style?.Filename;
            if (!string.IsNullOrWhiteSpace(font) &&
                !string.Equals(Path.GetExtension(font), ".shx", StringComparison.OrdinalIgnoreCase))
                return Path.GetFileNameWithoutExtension(font);

            return "FangSong";
        }
    }
}