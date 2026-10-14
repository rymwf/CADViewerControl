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
        private static bool AddEntity(SceneGraph scene, Hatch hatch, LoadContext context)
        {
            var contours = new List<List<PointF>>();
            foreach (var boundary in hatch.BoundaryPaths)
            {
                // Loaded DXF paths may contain only edges; Update rebuilds those edges from Entities and clears them.
                var points = new List<netDxf.Vector2>();
                foreach (var edge in boundary.Edges)
                    AppendBoundaryEdge(points, edge);
                if (points.Count == 0)
                {
                    foreach (var entity in boundary.Entities)
                        AppendBoundaryEntity(points, entity);
                }
                RemoveAdjacentDuplicates(points);
                if (points.Count >= 3)
                    contours.Add(points.Select(p => new PointF((float)p.X, (float)p.Y)).ToList());
            }

            if (contours.Count == 0)
                return false;

            var layer = GetLayer(scene, hatch.Layer?.Name);
            var fill = hatch.Pattern?.Fill ?? HatchFillType.PatternFill;
            if (fill == HatchFillType.SolidFill)
            {
                LibTessDotNet.WindingRule windingRule;
                if (hatch.Pattern?.Style == HatchStyle.Outer)
                    windingRule = LibTessDotNet.WindingRule.Positive;
                else if (hatch.Pattern?.Style == HatchStyle.Ignore)
                    windingRule = LibTessDotNet.WindingRule.AbsGeqTwo;
                else
                    windingRule = LibTessDotNet.WindingRule.EvenOdd;
                Common.Triangulate(contours, windingRule, out var tessellated);
                var triangles = tessellated.Chunk(2)
                    .Select(pair => Map(new netDxf.Vector2(pair[0], pair[1]), hatch.Normal, hatch.Elevation))
                    .ToList();
                AddTriangles(scene, layer, triangles, hatch);
            }

            var lineCount = fill == HatchFillType.PatternFill ? AddHatchPatternLines(scene, layer, hatch, contours) : 0;
            if (fill == HatchFillType.PatternFill)
            {
                if (lineCount == 0)
                {
                    foreach (var contour in contours)
                    {
                        var points = contour.Select(p => Map(new netDxf.Vector2(p.X, p.Y), hatch.Normal, hatch.Elevation)).ToList();
                        AddLineStrip(scene, layer, points, hatch, true);
                    }
                }
                AddIssue(context, hatch, hatch, DxfLoadIssueKind.StyleDegraded,
                    lineCount == 0
                        ? "HATCH pattern definition is unavailable; only its boundary was rendered."
                        : "HATCH pattern is approximated by clipped pattern lines; dash segments are not preserved.");
            }
            return true;
        }

        private static int AddHatchPatternLines(SceneGraph scene, ViewerLayer layer, Hatch hatch, List<List<PointF>> contours)
        {
            if (hatch.Pattern == null || hatch.Pattern.LineDefinitions.Count == 0)
                return 0;

            var minX = contours.SelectMany(c => c).Min(p => p.X);
            var maxX = contours.SelectMany(c => c).Max(p => p.X);
            var minY = contours.SelectMany(c => c).Min(p => p.Y);
            var maxY = contours.SelectMany(c => c).Max(p => p.Y);
            var diagonal = Math.Sqrt((maxX - minX) * (maxX - minX) + (maxY - minY) * (maxY - minY));
            var count = 0;
            foreach (var definition in hatch.Pattern.LineDefinitions)
            {
                if (count >= 1024)
                    break;
                var angle = Common.Deg2Rad(definition.Angle + hatch.Pattern.Angle);
                var direction = new PointF((float)Math.Cos(angle), (float)Math.Sin(angle));
                var normal = new PointF(-direction.Y, direction.X);
                var spacing = (float)(Math.Sqrt(definition.Delta.X * definition.Delta.X + definition.Delta.Y * definition.Delta.Y) * Math.Abs(hatch.Pattern.Scale));
                if (spacing < 1e-4f)
                    spacing = (float)Math.Max(diagonal / 16.0, 1.0);
                var anchor = new PointF(
                    (float)(hatch.Pattern.Origin.X + definition.Origin.X),
                    (float)(hatch.Pattern.Origin.Y + definition.Origin.Y));
                var minOffset = float.PositiveInfinity;
                var maxOffset = float.NegativeInfinity;
                foreach (var corner in new[] { new PointF(minX, minY), new PointF(minX, maxY), new PointF(maxX, minY), new PointF(maxX, maxY) })
                {
                    var projection = (corner.X - anchor.X) * normal.X + (corner.Y - anchor.Y) * normal.Y;
                    minOffset = Math.Min(minOffset, projection);
                    maxOffset = Math.Max(maxOffset, projection);
                }
                var firstOffset = Math.Floor(minOffset / spacing) * spacing;
                for (var offset = firstOffset; offset <= maxOffset && count < 1024; offset += spacing)
                {
                    var c = new PointF((float)(anchor.X + normal.X * offset), (float)(anchor.Y + normal.Y * offset));
                    foreach (var (start, end) in ClipLineToContours(c, direction, contours))
                    {
                        AddLineStrip(
                            scene,
                            layer,
                            [Map(new netDxf.Vector2(start.X, start.Y), hatch.Normal, hatch.Elevation), Map(new netDxf.Vector2(end.X, end.Y), hatch.Normal, hatch.Elevation)],
                            hatch);
                        count++;
                        if (count >= 1024)
                            break;
                    }
                }
            }
            return count;
        }

        private static IEnumerable<(PointF Start, PointF End)> ClipLineToContours(
            PointF origin,
            PointF direction,
            IReadOnlyList<List<PointF>> contours)
        {
            var intersections = new List<double>();
            foreach (var contour in contours)
            {
                for (var i = 0; i < contour.Count; i++)
                {
                    var a = contour[i];
                    var b = contour[(i + 1) % contour.Count];
                    var edgeX = b.X - a.X;
                    var edgeY = b.Y - a.Y;
                    var denominator = direction.X * edgeY - direction.Y * edgeX;
                    if (Math.Abs(denominator) < Epsilon)
                        continue;
                    var ax = a.X - origin.X;
                    var ay = a.Y - origin.Y;
                    var t = (ax * edgeY - ay * edgeX) / denominator;
                    var u = (ax * direction.Y - ay * direction.X) / denominator;
                    if (u >= -Epsilon && u <= 1 + Epsilon)
                        intersections.Add(t);
                }
            }

            intersections.Sort();
            var unique = new List<double>();
            foreach (var value in intersections)
            {
                if (unique.Count == 0 || Math.Abs(unique[^1] - value) > Epsilon)
                    unique.Add(value);
            }
            for (var i = 1; i < unique.Count; i++)
            {
                var startT = unique[i - 1];
                var endT = unique[i];
                if (endT - startT <= Epsilon)
                    continue;
                var middleT = (startT + endT) * 0.5;
                var middle = new PointF(
                    (float)(origin.X + middleT * direction.X),
                    (float)(origin.Y + middleT * direction.Y));
                if (!IsInsideContours(middle, contours))
                    continue;
                yield return (
                    new PointF((float)(origin.X + startT * direction.X), (float)(origin.Y + startT * direction.Y)),
                    new PointF((float)(origin.X + endT * direction.X), (float)(origin.Y + endT * direction.Y)));
            }
        }

        private static bool IsInsideContours(PointF point, IReadOnlyList<List<PointF>> contours)
        {
            var inside = false;
            foreach (var contour in contours)
            {
                var contourInside = false;
                for (int i = 0, j = contour.Count - 1; i < contour.Count; j = i++)
                {
                    var a = contour[i];
                    var b = contour[j];
                    if ((a.Y > point.Y) != (b.Y > point.Y) &&
                        point.X < (b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X)
                        contourInside = !contourInside;
                }
                if (contourInside)
                    inside = !inside;
            }
            return inside;
        }

        private static bool ClipLineToBounds(
            PointF center,
            PointF direction,
            float minX,
            float minY,
            float maxX,
            float maxY,
            out PointF start,
            out PointF end)
        {
            var low = double.NegativeInfinity;
            var high = double.PositiveInfinity;
            if (!ClipParameter(center.X, direction.X, minX, maxX, ref low, ref high) ||
                !ClipParameter(center.Y, direction.Y, minY, maxY, ref low, ref high) ||
                high - low < Epsilon)
            {
                start = end = default;
                return false;
            }
            start = new PointF((float)(center.X + low * direction.X), (float)(center.Y + low * direction.Y));
            end = new PointF((float)(center.X + high * direction.X), (float)(center.Y + high * direction.Y));
            return true;
        }

        private static bool ClipParameter(float center, float direction, float min, float max, ref double low, ref double high)
        {
            if (Math.Abs(direction) < Epsilon)
                return center >= min && center <= max;
            var a = (min - center) / direction;
            var b = (max - center) / direction;
            if (a > b)
                (a, b) = (b, a);
            low = Math.Max(low, a);
            high = Math.Min(high, b);
            return low <= high;
        }

        private static void AppendBoundaryEdge(List<netDxf.Vector2> points, HatchBoundaryPath.Edge edge)
        {
            switch (edge)
            {
                case HatchBoundaryPath.Line line:
                    AppendPoint(points, line.Start);
                    AppendPoint(points, line.End);
                    break;
                case HatchBoundaryPath.Arc arc:
                    AppendArc(points, arc.Center, arc.Radius, arc.StartAngle, arc.EndAngle, arc.IsCounterclockwise);
                    break;
                case HatchBoundaryPath.Ellipse ellipse:
                    AppendEllipse(points, ellipse.Center, ellipse.EndMajorAxis, ellipse.MinorRatio, ellipse.StartAngle, ellipse.EndAngle, ellipse.IsCounterclockwise);
                    break;
                case HatchBoundaryPath.Polyline polyline:
                    foreach (var child in polyline.Explode())
                        AppendBoundaryEdge(points, child);
                    break;
                case HatchBoundaryPath.Spline spline:
                    if (spline.ConvertTo() is Spline splineEntity)
                        foreach (var point in splineEntity.PolygonalVertexes(Precision))
                            AppendPoint(points, new netDxf.Vector2(point.X, point.Y));
                    break;
            }
        }

        private static void AppendBoundaryEntity(List<netDxf.Vector2> points, EntityObject entity)
        {
            switch (entity)
            {
                case Line line:
                    AppendPoint(points, new netDxf.Vector2(line.StartPoint.X, line.StartPoint.Y));
                    AppendPoint(points, new netDxf.Vector2(line.EndPoint.X, line.EndPoint.Y));
                    break;
                case Circle circle:
                    AppendArc(points, new netDxf.Vector2(circle.Center.X, circle.Center.Y), circle.Radius, 0, 360, true);
                    break;
                case Arc arc:
                    AppendArc(points, new netDxf.Vector2(arc.Center.X, arc.Center.Y), arc.Radius, arc.StartAngle, arc.EndAngle, true);
                    break;
                case Ellipse ellipse:
                    foreach (var point in ellipse.ToPolyline2D(Precision).PolygonalVertexes(Precision))
                        AppendPoint(points, point);
                    break;
                case Polyline2D polyline:
                    foreach (var point in polyline.PolygonalVertexes(Precision))
                        AppendPoint(points, point);
                    break;
                case Spline spline:
                    foreach (var point in spline.PolygonalVertexes(Precision))
                        AppendPoint(points, new netDxf.Vector2(point.X, point.Y));
                    break;
            }
        }

        private static void AppendArc(
            List<netDxf.Vector2> points,
            netDxf.Vector2 center,
            double radius,
            double startAngle,
            double endAngle,
            bool counterClockwise)
        {
            var start = Common.Deg2Rad(startAngle);
            var end = Common.Deg2Rad(endAngle);
            var delta = end - start;
            if (counterClockwise)
            {
                while (delta < 0) delta += Math.PI * 2;
            }
            else
            {
                while (delta > 0) delta -= Math.PI * 2;
            }
            var count = Math.Max(2, (int)Math.Ceiling(Math.Abs(delta) / (Math.PI * 2) * Precision));
            for (var i = 0; i <= count; i++)
            {
                var angle = start + delta * i / count;
                AppendPoint(points, new netDxf.Vector2(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle)));
            }
        }

        private static void AppendEllipse(
            List<netDxf.Vector2> points,
            netDxf.Vector2 center,
            netDxf.Vector2 majorAxis,
            double minorRatio,
            double startAngle,
            double endAngle,
            bool counterClockwise)
        {
            var start = Common.Deg2Rad(startAngle);
            var end = Common.Deg2Rad(endAngle);
            var delta = end - start;
            if (counterClockwise)
            {
                while (delta < 0) delta += Math.PI * 2;
            }
            else
            {
                while (delta > 0) delta -= Math.PI * 2;
            }
            var minorAxis = new netDxf.Vector2(-majorAxis.Y * minorRatio, majorAxis.X * minorRatio);
            var count = Math.Max(4, (int)Math.Ceiling(Math.Abs(delta) / (Math.PI * 2) * Precision));
            for (var i = 0; i <= count; i++)
            {
                var angle = start + delta * i / count;
                AppendPoint(points, new netDxf.Vector2(
                    center.X + majorAxis.X * Math.Cos(angle) + minorAxis.X * Math.Sin(angle),
                    center.Y + majorAxis.Y * Math.Cos(angle) + minorAxis.Y * Math.Sin(angle)));
            }
        }

        private static void AppendPoint(List<netDxf.Vector2> points, netDxf.Vector2 point)
        {
            if (points.Count == 0 || Math.Abs(points[^1].X - point.X) > Epsilon || Math.Abs(points[^1].Y - point.Y) > Epsilon)
                points.Add(point);
        }

        private static void RemoveAdjacentDuplicates(List<netDxf.Vector2> points)
        {
            for (var i = points.Count - 1; i > 0; i--)
            {
                if (Math.Abs(points[i - 1].X - points[i].X) <= Epsilon && Math.Abs(points[i - 1].Y - points[i].Y) <= Epsilon)
                    points.RemoveAt(i);
            }
            if (points.Count > 1 && Math.Abs(points[0].X - points[^1].X) <= Epsilon && Math.Abs(points[0].Y - points[^1].Y) <= Epsilon)
                points.RemoveAt(points.Count - 1);
        }


        private static bool AddEntity(SceneGraph scene, DxfImage image, LoadContext context)
        {
            var resourcePath = image.Definition == null ? null : ResolvePath(context.BaseDirectory, image.Definition.File);
            ViewerImageTexture? texture = null;
            if (!string.IsNullOrWhiteSpace(resourcePath) && File.Exists(resourcePath))
            {
                try
                {
                    texture = LoadImageTexture(resourcePath, image);
                }
                catch (Exception exception)
                {
                    AddIssue(context, image, image, DxfLoadIssueKind.MissingExternalResource, $"Image '{resourcePath}' could not be decoded: {exception.Message}");
                }
            }
            else
            {
                AddIssue(context, image, image, DxfLoadIssueKind.MissingExternalResource, $"Image resource '{image.Definition?.File}' was not found.");
            }

            var layer = GetLayer(scene, image.Layer?.Name);
            var width = image.Width > 0 ? image.Width : image.Definition?.Width ?? 1;
            var height = image.Height > 0 ? image.Height : image.Definition?.Height ?? 1;
            var definitionWidth = Math.Max(1, image.Definition?.Width ?? (int)width);
            var definitionHeight = Math.Max(1, image.Definition?.Height ?? (int)height);
            var textureIndex = -1;
            if (texture != null)
            {
                textureIndex = scene.ImageTextures.Count;
                scene.ImageTextures.Add(texture);
            }

            var uvTriangles = new List<(GpuVector3 Position, OpenTK.Mathematics.Vector2 Uv)>();
            var clipBoundary = image.Clipping ? image.ClippingBoundary?.Vertexes : null;
            if (clipBoundary != null && clipBoundary.Count >= 3)
            {
                var contour = clipBoundary.Select(point => new PointF((float)(point.X / definitionWidth), (float)(point.Y / definitionHeight))).ToList();
                Common.Triangulate([contour], LibTessDotNet.WindingRule.Positive, out var tessellated);
                foreach (var pair in tessellated.Chunk(2))
                {
                    var uv = new OpenTK.Mathematics.Vector2(pair[0], pair[1]);
                    uvTriangles.Add((ImagePosition(image, width, height, uv.X, uv.Y), uv));
                }
            }
            else
            {
                var uv00 = new OpenTK.Mathematics.Vector2(0, 0);
                var uv10 = new OpenTK.Mathematics.Vector2(1, 0);
                var uv11 = new OpenTK.Mathematics.Vector2(1, 1);
                var uv01 = new OpenTK.Mathematics.Vector2(0, 1);
                uvTriangles.AddRange([
                    (ImagePosition(image, width, height, uv00.X, uv00.Y), uv00),
                    (ImagePosition(image, width, height, uv10.X, uv10.Y), uv10),
                    (ImagePosition(image, width, height, uv11.X, uv11.Y), uv11),
                    (ImagePosition(image, width, height, uv00.X, uv00.Y), uv00),
                    (ImagePosition(image, width, height, uv11.X, uv11.Y), uv11),
                    (ImagePosition(image, width, height, uv01.X, uv01.Y), uv01)
                ]);
            }

            if (uvTriangles.Count < 3)
                return false;

            var mesh = BeginMesh(
                scene,
                layer,
                image,
                PrimitiveType.Triangles,
                textureIndex >= 0
                    ? Common.PackUnorm4x8(255, 255, 255, GetAlpha(image.Layer, image.Transparency))
                    : Common.PackUnorm4x8(180, 180, 180, GetAlpha(image.Layer, image.Transparency)));
            mesh.TextureIndex = textureIndex;
            foreach (var (position, uv) in uvTriangles)
                scene.Vertices.Add(new ViewerVertex(position, OpenTK.Mathematics.Vector3.UnitZ, uv));
            mesh.vertexCount = (uint)uvTriangles.Count;
            if (textureIndex < 0)
                AddIssue(context, image, image, DxfLoadIssueKind.StyleDegraded, "Image placement was rendered as a footprint because its raster resource could not be loaded.");
            return true;
        }

        private static GpuVector3 ImagePosition(DxfImage image, double width, double height, float u, float v)
        {
            return Map(new netDxf.Vector3(
                image.Position.X + image.Uvector.X * width * u + image.Vvector.X * height * v,
                image.Position.Y + image.Uvector.Y * width * u + image.Vvector.Y * height * v,
                image.Position.Z));
        }

        private static ViewerImageTexture LoadImageTexture(string path, DxfImage image)
        {
            using var source = new Bitmap(path);
            using var bitmap = new Bitmap(source.Width, source.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
                graphics.DrawImage(source, 0, 0, source.Width, source.Height);

            var bounds = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
            var data = bitmap.LockBits(bounds, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                var sourcePixels = new byte[Math.Abs(data.Stride) * data.Height];
                Marshal.Copy(data.Scan0, sourcePixels, 0, sourcePixels.Length);
                var rgba = new byte[bitmap.Width * bitmap.Height * 4];
                var contrast = Math.Clamp((image.Contrast + 50.0) / 100.0, 0.0, 2.0);
                var brightness = (image.Brightness - 50.0) * 2.55;
                var fade = Math.Clamp(image.Fade / 100.0, 0.0, 1.0);
                for (var y = 0; y < bitmap.Height; y++)
                {
                    var sourceY = data.Stride >= 0 ? y : bitmap.Height - 1 - y;
                    var destinationY = bitmap.Height - 1 - y;
                    for (var x = 0; x < bitmap.Width; x++)
                    {
                        var sourceOffset = sourceY * Math.Abs(data.Stride) + x * 4;
                        var targetOffset = (destinationY * bitmap.Width + x) * 4;
                        var blue = AdjustPixel(sourcePixels[sourceOffset], contrast, brightness, fade);
                        var green = AdjustPixel(sourcePixels[sourceOffset + 1], contrast, brightness, fade);
                        var red = AdjustPixel(sourcePixels[sourceOffset + 2], contrast, brightness, fade);
                        rgba[targetOffset] = red;
                        rgba[targetOffset + 1] = green;
                        rgba[targetOffset + 2] = blue;
                        rgba[targetOffset + 3] = sourcePixels[sourceOffset + 3];
                    }
                }
                return new ViewerImageTexture(bitmap.Width, bitmap.Height, rgba);
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
        }

        private static byte AdjustPixel(byte value, double contrast, double brightness, double fade)
        {
            var adjusted = Math.Clamp(((value - 127.5) * contrast) + 127.5 + brightness, 0.0, 255.0);
            adjusted = adjusted * (1.0 - fade) + 255.0 * fade;
            return (byte)Math.Clamp((int)Math.Round(adjusted), 0, 255);
        }

        private static bool AddEntity(SceneGraph scene, Underlay underlay, LoadContext context)
        {
            var resourcePath = underlay.Definition == null ? null : ResolvePath(context.BaseDirectory, underlay.Definition.File);
            if (string.IsNullOrWhiteSpace(resourcePath) || !File.Exists(resourcePath))
                AddIssue(context, underlay, underlay, DxfLoadIssueKind.MissingExternalResource, $"Underlay resource '{underlay.Definition?.File}' was not found.");
            AddIssue(context, underlay, underlay, DxfLoadIssueKind.StyleDegraded, $"{underlay.Definition?.Type} underlay is shown as a placement placeholder.");

            var scale = underlay.Scale;
            var local = underlay.ClippingBoundary?.Vertexes?.ToList();
            if (local == null || local.Count < 3)
                local = [new netDxf.Vector2(0, 0), new netDxf.Vector2(1, 0), new netDxf.Vector2(1, 1), new netDxf.Vector2(0, 1)];
            var angle = Common.Deg2Rad(underlay.Rotation);
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);
            var points = local.Select(point => Map(new netDxf.Vector3(
                underlay.Position.X + point.X * scale.X * cos - point.Y * scale.Y * sin,
                underlay.Position.Y + point.X * scale.X * sin + point.Y * scale.Y * cos,
                underlay.Position.Z))).ToList();
            return AddLineStrip(scene, GetLayer(scene, underlay.Layer?.Name), points, underlay, true);
        }


    }
}
