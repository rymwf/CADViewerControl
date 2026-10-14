using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using netDxf;
using netDxf.Entities;
using netDxf.Tables;
using netDxf.Objects;
using GpuVector3 = OpenTK.Mathematics.Vector3;
using DxfPoint = netDxf.Entities.Point;
using DxfTrace = netDxf.Entities.Trace;
using DxfImage = netDxf.Entities.Image;
using MAS.DxfViewer3D.Mathematics;
using SceneGraph = MAS.DxfViewer3D.Scene.Scene;
using ViewerLayer = MAS.DxfViewer3D.Scene.Layer;
using ViewerMesh = MAS.DxfViewer3D.Scene.Mesh;
using ViewerVertex = MAS.DxfViewer3D.Scene.Vertex;
using ViewerInstanceAttribute = MAS.DxfViewer3D.Scene.InstanceAttribute;
using ViewerImageTexture = MAS.DxfViewer3D.Scene.SceneImageTexture;
using MAS.DxfViewer3D;

namespace MAS.DxfViewer3D.Load
{
    internal static partial class DXFLoader
    {
        private static bool AddEntity(SceneGraph scene, Text text)
        {
            var layer = GetLayer(scene, text.Layer?.Name);
            var fontName = GetFontName(text.Style);
            var height = (float)text.Height;
            var widthFactor = text.WidthFactor;
            var glyphBounds = FontLoader.MeasureBounds(text.Value, fontName, height);
            var width = glyphBounds.Width * widthFactor;
            if ((text.Alignment == TextAlignment.Fit || text.Alignment == TextAlignment.Aligned) && text.Width > 0 && width > Epsilon)
            {
                var scale = text.Width / width;
                if (text.Alignment == TextAlignment.Aligned)
                    height *= (float)scale;
                else
                    widthFactor *= scale;
                width = text.Width;
                glyphBounds = FontLoader.MeasureBounds(text.Value, fontName, height);
            }

            var horizontalOffset = text.Alignment switch
            {
                TextAlignment.TopCenter or TextAlignment.MiddleCenter or TextAlignment.BottomCenter or TextAlignment.BaselineCenter or TextAlignment.Middle => -(glyphBounds.Left * widthFactor + width / 2.0),
                TextAlignment.TopRight or TextAlignment.MiddleRight or TextAlignment.BottomRight or TextAlignment.BaselineRight => -(glyphBounds.Left * widthFactor + width),
                TextAlignment.TopLeft or TextAlignment.MiddleLeft or TextAlignment.BottomLeft => -glyphBounds.Left * widthFactor,
                _ => 0.0
            };
            var glyphHeight = glyphBounds.Height;
            var verticalOffset = text.Alignment switch
            {
                TextAlignment.TopLeft or TextAlignment.TopCenter or TextAlignment.TopRight => -glyphHeight,
                TextAlignment.MiddleLeft or TextAlignment.MiddleCenter or TextAlignment.MiddleRight or TextAlignment.Middle => -glyphHeight / 2.0,
                _ => 0.0
            };

            // TEXT's insertion point is its selected justification anchor; glyph tessellation uses a left baseline origin.
            var angle = Common.Deg2Rad(text.Rotation);
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);
            var position = new netDxf.Vector3(
                text.Position.X + horizontalOffset * cos - verticalOffset * sin,
                text.Position.Y + horizontalOffset * sin + verticalOffset * cos,
                text.Position.Z);
            return AddTextPath(scene, layer, text.Value, position, height, text.Rotation, widthFactor, GetColor(text.Color, text.Layer, text.Transparency), text.Style);
        }

        private static bool AddEntity(SceneGraph scene, MText mtext, LoadContext context)
        {
            var layer = GetLayer(scene, mtext.Layer?.Name);
            var plainText = mtext.PlainText();
            if (string.IsNullOrEmpty(plainText))
                return false;

            var inlineFormatting = mtext.Value.Replace("\\P", string.Empty, StringComparison.OrdinalIgnoreCase);
            if (inlineFormatting.Contains('\\') || inlineFormatting.Contains('{') || inlineFormatting.Contains('}'))
                AddIssue(context, mtext, mtext, DxfLoadIssueKind.StyleDegraded, "MTEXT inline formatting was reduced to plain text.");

            var lineSpacing = mtext.Height * (mtext.LineSpacingFactor > 0 ? mtext.LineSpacingFactor : 1.0);
            var fontName = GetFontName(mtext.Style);
            var lines = WrapMText(plainText, fontName, (float)mtext.Height, (float)mtext.RectangleWidth);
            if (mtext.DrawingDirection == MTextDrawingDirection.TopToBottom ||
                mtext.DrawingDirection == MTextDrawingDirection.ByStyle && mtext.Style?.IsVertical == true)
                AddIssue(context, mtext, mtext, DxfLoadIssueKind.StyleDegraded, "Vertical MTEXT drawing direction is rendered left to right.");

            var widthFactor = mtext.Style?.WidthFactor ?? 1.0;
            var lineBounds = lines.Select(line => FontLoader.MeasureBounds(line, fontName, (float)mtext.Height)).ToArray();
            var glyphHeight = lineBounds.Max(bounds => bounds.Height);
            var minLeft = lineBounds.Min(bounds => bounds.Left * (float)widthFactor);
            var maxRight = lineBounds.Max(bounds => bounds.Right * (float)widthFactor);
            var lineCount = lines.Count;
            var anchor = mtext.AttachmentPoint.ToString();
            var horizontalOffset = anchor.EndsWith("Center", StringComparison.Ordinal) ? -(minLeft + maxRight) / 2.0
                : anchor.EndsWith("Right", StringComparison.Ordinal) ? -maxRight
                : -minLeft;
            var verticalOffset = anchor.StartsWith("Top", StringComparison.Ordinal) ? -glyphHeight
                : anchor.StartsWith("Middle", StringComparison.Ordinal) ? ((lineCount - 1) * lineSpacing - glyphHeight) / 2.0
                : (lineCount - 1) * lineSpacing;
            var angle = Common.Deg2Rad(mtext.Rotation);
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);
            var loaded = false;
            for (var i = 0; i < lines.Count; i++)
            {
                var localX = horizontalOffset;
                var localY = verticalOffset - i * lineSpacing;
                var position = new netDxf.Vector3(
                    mtext.Position.X + localX * cos - localY * sin,
                    mtext.Position.Y + localX * sin + localY * cos,
                    mtext.Position.Z);
                loaded |= AddTextPath(scene, layer, lines[i], position, mtext.Height, mtext.Rotation, widthFactor, GetColor(mtext.Color, mtext.Layer, mtext.Transparency), mtext.Style);
            }
            return loaded;
        }

        private static List<string> WrapMText(string value, string fontName, float height, float rectangleWidth)
        {
            var wrapped = new List<string>();
            foreach (var paragraph in value.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
            {
                if (rectangleWidth <= 0 || string.IsNullOrEmpty(paragraph))
                {
                    wrapped.Add(paragraph);
                    continue;
                }

                var current = string.Empty;
                foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    var candidate = string.IsNullOrEmpty(current) ? word : $"{current} {word}";
                    if (current.Length > 0 && FontLoader.MeasureWidth(candidate, fontName, height) > rectangleWidth)
                    {
                        wrapped.Add(current);
                        current = word;
                    }
                    else
                    {
                        current = candidate;
                    }
                }
                wrapped.Add(current);
            }
            return wrapped;
        }

        private static bool AddTextPath(
            SceneGraph scene,
            ViewerLayer layer,
            string value,
            netDxf.Vector3 position,
            double height,
            double rotation,
            double widthFactor,
            uint color,
            TextStyle? style)
        {
            if (string.IsNullOrWhiteSpace(value) || height <= 0)
                return false;

            var path = FontLoader.GetFontPath(value, GetFontName(style), (float)height);
            if (path.Length < 6)
                return false;

            var angle = Common.Deg2Rad(rotation);
            var cos = (float)Math.Cos(angle);
            var sin = (float)Math.Sin(angle);
            var points = new List<GpuVector3>(path.Length / 2);
            for (var i = 0; i < path.Length; i += 2)
            {
                var x = path[i] * (float)widthFactor;
                var y = path[i + 1];
                points.Add(Map(new netDxf.Vector3(
                    position.X + x * cos - y * sin,
                    position.Y + x * sin + y * cos,
                    position.Z)));
            }
            return AddTriangles(scene, layer, points, new Line(), color);
        }

        private static string GetFontName(TextStyle? style)
        {
            var font = style?.FontFile;
            if (string.Equals(font, "simplex.shx", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(font, "txt.shx", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(font, "romans.shx", StringComparison.OrdinalIgnoreCase))
                return "Arial";
            return string.IsNullOrWhiteSpace(style?.FontFamilyName) ? "Arial" : style.FontFamilyName;
        }


        private static bool AddEntity(SceneGraph scene, Leader leader, LoadContext context)
        {
            var layer = GetLayer(scene, leader.Layer?.Name);
            var points = leader.Vertexes.Select(point => Map(new netDxf.Vector2(point.X, point.Y), leader.Normal, leader.Elevation)).ToList();
            var loaded = AddLineStrip(scene, layer, points, leader, false, GetColor(leader.LineColor, leader.Layer, leader.Transparency));
            if (loaded && leader.ShowArrowhead && points.Count >= 2)
            {
                var tip = points[0];
                var basePoint = points[1];
                var direction = tip - basePoint;
                if (direction.LengthSquared > 1e-12f)
                {
                    direction.Normalize();
                    var side = GpuVector3.Cross(direction, GpuVector3.UnitZ);
                    if (side.LengthSquared < 1e-12f)
                        side = GpuVector3.UnitY;
                    side.Normalize();
                    var size = Math.Max(1f, (float)(leader.Style?.ArrowSize ?? 1.0));
                    AddTriangles(scene, layer, [tip, tip - direction * size + side * size * 0.4f, tip - direction * size - side * size * 0.4f], leader, GetColor(leader.LineColor, leader.Layer, leader.Transparency));
                }
            }
            if (leader.Annotation != null)
                loaded |= AddEntity(scene, leader.Annotation, leader, context);
            return loaded;
        }

        private static bool AddEntity(SceneGraph scene, Tolerance tolerance)
        {
            var value = tolerance.ToStringRepresentation();
            return AddTextPath(
                scene,
                GetLayer(scene, tolerance.Layer?.Name),
                value,
                tolerance.Position,
                tolerance.TextHeight,
                tolerance.Rotation,
                1.0,
                GetColor(tolerance.Color, tolerance.Layer, tolerance.Transparency),
                tolerance.Style?.TextStyle ?? TextStyle.Default);
        }

        private static bool AddEntity(SceneGraph scene, Dimension dimension, LoadContext context)
        {
            dimension.Update();
            if (dimension.Block != null && dimension.Block.Entities.Count > 0)
            {
                var loaded = false;
                foreach (var child in dimension.Block.Entities)
                    loaded |= AddEntity(scene, child, dimension, context);
                return loaded;
            }

            var text = string.IsNullOrWhiteSpace(dimension.UserText)
                ? dimension.Measurement.ToString("G", System.Globalization.CultureInfo.InvariantCulture)
                : dimension.UserText;
            AddIssue(context, dimension, dimension, DxfLoadIssueKind.StyleDegraded, "Dimension block was unavailable; only dimension text was rendered.");
            return AddTextPath(
                scene,
                GetLayer(scene, dimension.Layer?.Name),
                text,
                new netDxf.Vector3(dimension.TextReferencePoint.X, dimension.TextReferencePoint.Y, dimension.Elevation),
                dimension.Style?.TextHeight > 0 ? dimension.Style.TextHeight : 1,
                dimension.TextRotation,
                1.0,
                GetColor(dimension.Color, dimension.Layer, dimension.Transparency),
                dimension.Style?.TextStyle ?? TextStyle.Default);
        }


        private static bool AddEntity(SceneGraph scene, Shape shape, LoadContext context)
        {
            var layer = GetLayer(scene, shape.Layer?.Name);
            var size = (float)Math.Max(shape.Size, 1.0);
            var center = Map(shape.Position);
            var right = new GpuVector3((float)Math.Cos(Common.Deg2Rad(shape.Rotation)), (float)Math.Sin(Common.Deg2Rad(shape.Rotation)), 0) * size;
            var up = new GpuVector3(-right.Y, right.X, 0) * size;
            var points = new[] { center - right - up, center + right - up, center + right + up, center - right + up };
            var loaded = AddLineStrip(scene, layer, points, shape, true);
            var shapeFile = shape.Style?.File;
            if (string.IsNullOrWhiteSpace(shapeFile) || !File.Exists(ResolvePath(context.BaseDirectory, shapeFile)))
                AddIssue(context, shape, shape, DxfLoadIssueKind.MissingExternalResource, $"SHX shape file '{shapeFile}' is unavailable; a placeholder outline was used.");
            else
                AddIssue(context, shape, shape, DxfLoadIssueKind.StyleDegraded, "SHX shape geometry is represented by a placeholder outline.");
            return loaded;
        }


    }
}
