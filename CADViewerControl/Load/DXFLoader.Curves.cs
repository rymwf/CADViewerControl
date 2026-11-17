using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Extensions;
using ACadSharp.Objects;
using ACadSharp.Tables;
using CSMath;
using GpuVector3 = OpenTK.Mathematics.Vector3;
using CadViewer3D.Mathematics;
using SceneGraph = CadViewer3D.Scene.Scene;
using ViewerLayer = CadViewer3D.Scene.Layer;
using ViewerMesh = CadViewer3D.Scene.SceneGeometry;
using ViewerVertex = CadViewer3D.Scene.Vertex;
using ViewerInstanceAttribute = CadViewer3D.Scene.InstanceAttribute;
using ViewerImageTexture = CadViewer3D.Scene.SceneImageTexture;
using CadViewer3D;

namespace CadViewer3D.Load
{
    internal static partial class DXFLoader
    {
        private const int SplineMaxSegments = 256;
        private const int SplineMaxSubdivisionDepth = 8;
        private const double SplineFlatnessRatio = 0.01;

        private readonly record struct RibbonVertex(XY Location, double Bulge, double StartWidth, double EndWidth);

        private static bool AddEntity(SceneGraph scene, ACadSharp.Entities.Point point)
        {
            var layer = GetLayer(scene, point.Layer?.Name);
            var mesh = BeginMesh(scene, layer, point, PrimitiveType.Points);
            mesh.RenderState.PointMarkerStyle = CadViewer3D.Scene.PointMarkerStyle.AutoCad;
            scene.Vertices.Add(new ViewerVertex(Map(point.Location)));
            mesh.vertexCount = 1;
            return true;
        }

        private static bool AddEntity(SceneGraph scene, Line line)
        {
            var layer = GetLayer(scene, line.Layer?.Name);
            return AddLineStrip(scene, layer, [Map(line.StartPoint), Map(line.EndPoint)], line);
        }

        private static bool AddEntity(SceneGraph scene, Line line, LoadContext context)
        {
            var layer = GetLayer(scene, line.Layer?.Name);
            var style = ResolveLinetype(line);
            var complexSegments = style?.Segments.Where(segment => segment.IsShape || segment.IsText).ToArray() ?? [];
            if (complexSegments.Length == 0)
                return AddLineStrip(scene, layer, [Map(line.StartPoint), Map(line.EndPoint)], line);

            if (TryAddLineTypeComplexGeometry(scene, layer, line, style!, complexSegments, context))
                return true;

            var shapeSegments = complexSegments.Where(segment => segment.IsShape).ToArray();
            var missingShapeStyle = shapeSegments
                .Select(segment => segment.Style?.Filename)
                .FirstOrDefault(filename => !string.IsNullOrWhiteSpace(filename)) ?? "<unspecified>";
            var shapesAvailable = shapeSegments.Length > 0 &&
                                  shapeSegments.All(segment => TryGetShapeStrokes(segment, context, style!.Name, out _));
            if (shapeSegments.Length > 0 && !shapesAvailable)
            {
                AddIssue(context, line, line, DxfLoadIssueKind.MissingExternalResource,
                    $"SHX shape file '{missingShapeStyle}' for linetype '{style!.Name}' is unavailable or does not contain its referenced shape; shape symbols were omitted.");
            }
            else
            {
                AddIssue(context, line, line, DxfLoadIssueKind.StyleDegraded,
                    $"Complex linetype '{style!.Name}' contains text segments that could not be rendered; those segments were omitted.");
            }
            return AddLineStrip(scene, layer, [Map(line.StartPoint), Map(line.EndPoint)], line);
        }

        private static bool TryAddLineTypeComplexGeometry(
            SceneGraph scene,
            ViewerLayer layer,
            Line line,
            ACadSharp.Tables.LineType lineType,
            IReadOnlyList<ACadSharp.Tables.LineType.Segment> complexSegments,
            LoadContext context)
        {
            var shapeSegments = complexSegments.Where(segment => segment.IsShape).ToArray();
            var segmentStrokes = new Dictionary<ACadSharp.Tables.LineType.Segment, IReadOnlyList<ShxShapeFile.Stroke>>();
            foreach (var segment in shapeSegments)
            {
                if (!TryGetShapeStrokes(segment, context, lineType.Name, out var strokes))
                    return false;
                segmentStrokes[segment] = strokes;
            }

            var start = Map(line.StartPoint);
            var end = Map(line.EndPoint);
            var lineVector = end - start;
            var lineLength = lineVector.Length;
            if (lineLength <= Epsilon)
                return false;

            var direction = lineVector / lineLength;
            var normal = Map(line.Normal);
            if (normal.LengthSquared <= 1e-12f)
                normal = GpuVector3.UnitZ;
            else
                normal.Normalize();
            var side = GpuVector3.Cross(normal, direction);
            if (side.LengthSquared <= 1e-12f)
                side = GpuVector3.Cross(Math.Abs(direction.Z) < 0.9f ? GpuVector3.UnitZ : GpuVector3.UnitY, direction);
            if (side.LengthSquared <= 1e-12f)
                return false;
            side.Normalize();

            var linetypeScale = Math.Max(Math.Abs(line.LineTypeScale), 1e-6);
            var patternLength = lineType.PatternLength * linetypeScale;
            if (!double.IsFinite(patternLength) || patternLength <= Epsilon)
                return false;

            var points = new List<GpuVector3>();
            var initialVertexCount = scene.Vertices.Count;
            var initialIndexCount = scene.Indices.Count;
            var initialInstanceCount = scene.InstanceAttributes.Count;
            var initialDrawableCount = layer.Drawables.Count;
            var textLoaded = true;
            var lineNormal = line.Normal;
            if (Math.Abs(lineNormal.X) <= Epsilon && Math.Abs(lineNormal.Y) <= Epsilon && Math.Abs(lineNormal.Z) <= Epsilon)
                lineNormal = XYZ.AxisZ;
            var objectDirection = DxfGeometryTransform.WorldToOcs(
                new XYZ(line.EndPoint.X - line.StartPoint.X, line.EndPoint.Y - line.StartPoint.Y, line.EndPoint.Z - line.StartPoint.Z),
                lineNormal);
            var lineRotation = Math.Atan2(objectDirection.Y, objectDirection.X) * 180.0 / Math.PI;
            var cycleStart = 0.0;
            var cycles = 0;
            while (cycleStart < lineLength - Epsilon && cycles++ < 10000)
            {
                var distance = cycleStart;
                foreach (var segment in lineType.Segments)
                {
                    var elementLength = Math.Abs(segment.Length) * linetypeScale;
                    if (segment.IsShape && segmentStrokes.TryGetValue(segment, out var strokes))
                    {
                        var offsetX = segment.Offset.X * linetypeScale;
                        var offsetY = segment.Offset.Y * linetypeScale;
                        var anchor = start + direction * (float)(distance + elementLength + offsetX) + side * (float)offsetY;
                        var shapeScale = (float)(Math.Abs(segment.Scale) * linetypeScale);
                        var cosine = (float)Math.Cos(segment.Rotation);
                        var sine = (float)Math.Sin(segment.Rotation);
                        foreach (var stroke in strokes)
                        {
                            for (var pointIndex = 1; pointIndex < stroke.Points.Count; pointIndex++)
                            {
                                var first = TransformShapePoint(stroke.Points[pointIndex - 1]);
                                var second = TransformShapePoint(stroke.Points[pointIndex]);
                                points.Add(anchor + direction * first.X + side * first.Y);
                                points.Add(anchor + direction * second.X + side * second.Y);
                            }
                        }

                        Vector2 TransformShapePoint(Vector2 point)
                        {
                            var x = point.X * shapeScale;
                            var y = point.Y * shapeScale;
                            return new Vector2(x * cosine - y * sine, x * sine + y * cosine);
                        }
                    }
                    else if (segment.IsText)
                    {
                        var offsetX = segment.Offset.X * linetypeScale;
                        var offsetY = segment.Offset.Y * linetypeScale;
                        var anchor = start + direction * (float)(distance + elementLength + offsetX) + side * (float)offsetY;
                        var textHeight = Math.Abs(segment.Scale) * linetypeScale;
                        var textRotation = segment.Flags.HasFlag(ACadSharp.Tables.LineTypeShapeFlags.RotationIsAbsolute)
                            ? Common.Rad2Deg(segment.Rotation)
                            : lineRotation + Common.Rad2Deg(segment.Rotation);
                        var textPosition = new XYZ(anchor.X, anchor.Y, anchor.Z);
                        textLoaded &= AddTextPath(
                            scene,
                            layer,
                            segment.Text,
                            textPosition,
                            textHeight,
                            textRotation,
                            segment.Style?.Width ?? 1.0,
                            GetEntityColor(line),
                            segment.Style,
                            styleEntity: line,
                            normal: lineNormal,
                            forceContinuousLineType: true);
                    }
                    else if (!segment.IsShape && !segment.IsText && segment.Length > Epsilon && elementLength > Epsilon)
                    {
                        var segmentEnd = Math.Min(distance + elementLength, lineLength);
                        if (segmentEnd - distance > Epsilon)
                        {
                            points.Add(start + direction * (float)distance);
                            points.Add(start + direction * (float)segmentEnd);
                        }
                    }

                    distance += elementLength;
                }

                cycleStart += patternLength;
            }

            if (cycles >= 10000 || !textLoaded)
            {
                scene.Vertices.RemoveRange(initialVertexCount, scene.Vertices.Count - initialVertexCount);
                scene.Indices.RemoveRange(initialIndexCount, scene.Indices.Count - initialIndexCount);
                scene.InstanceAttributes.RemoveRange(initialInstanceCount, scene.InstanceAttributes.Count - initialInstanceCount);
                layer.Drawables.RemoveRange(initialDrawableCount, layer.Drawables.Count - initialDrawableCount);
                return false;
            }

            if (points.Count >= 2)
            {
                var mesh = BeginMesh(scene, layer, line, PrimitiveType.Lines);
                foreach (var point in points)
                    scene.Vertices.Add(new ViewerVertex(point));
                mesh.vertexCount = (uint)points.Count;
                mesh.RenderState.AssignedLineType = CadViewer3D.Mathematics.LineType.Continuous;
            }

            return points.Count >= 2 || complexSegments.Any(segment => segment.IsText && !string.IsNullOrWhiteSpace(segment.Text));
        }

        private static bool TryGetShapeStrokes(
            ACadSharp.Tables.LineType.Segment segment,
            LoadContext context,
            string lineTypeName,
            out IReadOnlyList<ShxShapeFile.Stroke> strokes)
        {
            var styleFilename = segment.Style?.Filename;
            if (!string.IsNullOrWhiteSpace(styleFilename))
            {
                var resolvedPath = ResolvePath(context.BaseDirectory, styleFilename);
                if (File.Exists(resolvedPath) && ShxShapeFile.TryLoad(resolvedPath, out var externalShapeFile) &&
                    externalShapeFile!.TryRender(segment.ShapeNumber, out strokes))
                    return true;

                if (Path.GetFileName(styleFilename).Equals("ltypeshp.shx", StringComparison.OrdinalIgnoreCase) &&
                    ShxShapeFile.GetEmbeddedLineTypeFont().TryRender(segment.ShapeNumber, out strokes))
                    return true;
            }

            if ((string.IsNullOrWhiteSpace(styleFilename) ||
                 lineTypeName.Equals("BATTING", StringComparison.OrdinalIgnoreCase) ||
                 lineTypeName.Equals("BATTMAN", StringComparison.OrdinalIgnoreCase) ||
                 lineTypeName.Equals("BATTING_LINE", StringComparison.OrdinalIgnoreCase)) &&
                ShxShapeFile.GetEmbeddedLineTypeFont().TryRender(segment.ShapeNumber, out strokes))
                return true;

            strokes = [];
            return false;
        }

        private static bool AddEntity(SceneGraph scene, Arc arc)
        {
            return AddLineStrip(
                scene,
                GetLayer(scene, arc.Layer?.Name),
                arc.PolygonalVertexes(Precision).Select(Map).ToList(),
                arc);
        }

        private static bool AddEntity(SceneGraph scene, Circle circle, LoadContext context)
        {
            // The DXF reader can retain its default epsilon radius after rejecting an invalid source value.
            if (!double.IsFinite(circle.Radius) || circle.Radius <= Epsilon)
            {
                AddIssue(context, circle, circle, DxfLoadIssueKind.ConversionFailed,
                    "Circle radius must be greater than zero.");
                return false;
            }

            return AddLineStrip(
                scene,
                GetLayer(scene, circle.Layer?.Name),
                circle.PolygonalVertexes(Precision).Select(Map).ToList(),
                circle,
                close: true);
        }

        private static bool AddEntity(SceneGraph scene, Ellipse ellipse)
        {
            return AddLineStrip(
                scene,
                GetLayer(scene, ellipse.Layer?.Name),
                ellipse.PolygonalVertexes(Precision).Select(Map).ToList(),
                ellipse,
                close: ellipse.IsFullEllipse);
        }

        private static bool AddPolylineGeometry(SceneGraph scene, IPolyline polyline, Entity styleSource)
        {
            var vertices = GetPolylinePoints(polyline);
            var points = vertices.Select(vertex => Map(vertex, polyline.Normal, polyline.Elevation)).ToList();
            var layer = GetLayer(scene, styleSource.Layer?.Name);
            return AddLineStrip(scene, layer, points, styleSource, polyline.IsClosed);
        }

        private static IEnumerable<XY> GetPolylinePoints(IPolyline polyline)
        {
            if (polyline is Polyline2D splineFitPolyline &&
                splineFitPolyline.Flags.HasFlag(PolylineFlags.SplineFit))
            {
                var splineFitPoints = splineFitPolyline.Vertices
                    .Where(vertex => vertex.Flags.HasFlag(VertexFlags.SplineVertexFromSplineFitting))
                    .Select(vertex => new XY(vertex.Location.X, vertex.Location.Y))
                    .ToArray();
                if (splineFitPoints.Length > 0)
                    return splineFitPoints;
            }

            return polyline.GetPoints<XY>(Precision);
        }

        private static bool AddEntity(SceneGraph scene, Polyline2D polyline)
        {
            var ribbonVertices = polyline.Vertices.Select(CreateRibbonVertex).ToArray();
            // Spline-fit polylines are expanded by PolygonalVertexes; width there is not a per-segment ribbon.
            if (polyline.SmoothSurface == SmoothSurfaceType.NoSmooth && HasPolylineWidth(ribbonVertices))
                return AddWidePolyline(scene, polyline, ribbonVertices, polyline);
            return AddPolylineGeometry(scene, polyline, polyline);
        }

        private static bool AddEntity(SceneGraph scene, LwPolyline polyline)
        {
            var ribbonVertices = polyline.Vertices.Select(CreateRibbonVertex).ToArray();
            if (HasPolylineWidth(ribbonVertices))
                return AddWidePolyline(scene, polyline, ribbonVertices, polyline);
            return AddPolylineGeometry(scene, polyline, polyline);
        }

        private static RibbonVertex CreateRibbonVertex(Vertex vertex) =>
            new(new XY(vertex.Location.X, vertex.Location.Y), vertex.Bulge, vertex.StartWidth, vertex.EndWidth);

        private static RibbonVertex CreateRibbonVertex(LwPolyline.Vertex vertex) =>
            new(vertex.Location, vertex.Bulge, vertex.StartWidth, vertex.EndWidth);

        private static bool HasPolylineWidth(IEnumerable<RibbonVertex> vertices) =>
            vertices.Any(vertex => vertex.StartWidth > Epsilon || vertex.EndWidth > Epsilon);

        // Segment width is world-space geometry. Each segment is its own butt-capped ribbon
        // (straight taper, or a radial offset along a bulge). Those caps are what DXF extents
        // measure; neighboring segments are not mitered. The fill stays up in wireframe styles,
        // and tessellation spokes are not emitted as the entity outline.
        private static bool AddWidePolyline(
            SceneGraph scene,
            IPolyline polyline,
            IEnumerable<RibbonVertex> sourceVertices,
            Entity styleSource)
        {
            var vertices = sourceVertices.ToArray();
            if (vertices.Length < 2)
                return false;

            var segmentCount = polyline.IsClosed ? vertices.Length : vertices.Length - 1;
            var layer = GetLayer(scene, styleSource.Layer?.Name);
            var centerline = new List<GpuVector3>();
            var fill = scene.FillMode ? new List<GpuVector3>() : null;
            var outline = scene.FillMode ? null : new List<GpuVector3>();
            var loaded = false;

            void FlushCenterline()
            {
                if (centerline.Count >= 2)
                    loaded |= AddLineStrip(scene, layer, centerline, styleSource);
                centerline.Clear();
            }

            for (var i = 0; i < segmentCount; i++)
            {
                var start = vertices[i];
                var end = vertices[(i + 1) % vertices.Length];
                var samples = SampleRibbon(
                    start.Location,
                    end.Location,
                    start.Bulge);
                if (samples.Count < 2)
                    continue;

                if (start.StartWidth <= Epsilon && start.EndWidth <= Epsilon)
                {
                    foreach (var sample in samples)
                    {
                        var world = Map(sample.Point, polyline.Normal, polyline.Elevation);
                        if (centerline.Count == 0 || !NearlySame(centerline[^1], world))
                            centerline.Add(world);
                    }
                    continue;
                }

                FlushCenterline();
                for (var sampleIndex = 1; sampleIndex < samples.Count; sampleIndex++)
                {
                    var previous = samples[sampleIndex - 1];
                    var current = samples[sampleIndex];
                    AppendWideQuad(
                        fill,
                        outline,
                        polyline.Normal,
                        polyline.Elevation,
                        previous,
                        current,
                        start.StartWidth,
                        start.EndWidth,
                        isSegmentStart: sampleIndex == 1,
                        isSegmentEnd: sampleIndex == samples.Count - 1);
                }
            }

            FlushCenterline();
            if (fill is { Count: >= 3 })
            {
                loaded |= AddTriangles(
                    scene,
                    layer,
                    fill,
                    styleSource,
                    keepFilledInWireframe: true,
                    generateMeshEdges: false);
            }
            if (outline is { Count: >= 2 })
                loaded |= AddLineSegments(scene, layer, outline, styleSource);

            return loaded;
        }

        private readonly record struct RibbonSample(XY Point, double LeftX, double LeftY, double Parameter);

        private static List<RibbonSample> SampleRibbon(XY start, XY end, double bulge)
        {
            var samples = new List<RibbonSample>();
            var dx = end.X - start.X;
            var dy = end.Y - start.Y;
            var chord = Math.Sqrt(dx * dx + dy * dy);
            if (chord <= Epsilon)
                return samples;

            if (!TryGetBulgeArc(start, end, bulge, chord, out var center, out var radius, out var startAngle, out var sweep))
            {
                var leftX = -dy / chord;
                var leftY = dx / chord;
                samples.Add(new RibbonSample(start, leftX, leftY, 0));
                samples.Add(new RibbonSample(end, leftX, leftY, 1));
                return samples;
            }

            // Match PolygonalVertexes: precision is divisions of a full circle, and a
            // truncated arc still keeps one extra step so a short bulge is not a single chord.
            var arcPrecision = (int)(Precision * Math.Abs(sweep) / (Math.PI * 2));
            var steps = Math.Max(1, arcPrecision + 1);
            var direction = sweep >= 0 ? 1.0 : -1.0;
            for (var step = 0; step <= steps; step++)
            {
                var t = step / (double)steps;
                var angle = startAngle + sweep * t;
                var radialX = Math.Cos(angle);
                var radialY = Math.Sin(angle);
                var point = new XY(center.X + radialX * radius, center.Y + radialY * radius);
                var tangentX = -radialY * direction;
                var tangentY = radialX * direction;
                samples.Add(new RibbonSample(point, -tangentY, tangentX, t));
            }

            return samples;
        }

        // bulge = tan(includedAngle / 4). A negative bulge is clockwise; the signed radius
        // carries that direction into the center so the arc leaves the start vertex correctly.
        private static bool TryGetBulgeArc(
            XY start,
            XY end,
            double bulge,
            double chord,
            out XY center,
            out double radius,
            out double startAngle,
            out double sweep)
        {
            center = default;
            radius = 0;
            startAngle = 0;
            sweep = 0;
            if (Math.Abs(bulge) <= 1e-6)
                return false;

            var signedRadius = chord * (1 + bulge * bulge) / (4 * bulge);
            radius = Math.Abs(signedRadius);
            if (radius <= Epsilon || !double.IsFinite(radius))
                return false;

            var chordAngle = Math.Atan2(end.Y - start.Y, end.X - start.X);
            var centerAngle = chordAngle + (Math.PI / 2 - Math.Atan(bulge) * 2);
            center = new XY(
                start.X + Math.Cos(centerAngle) * signedRadius,
                start.Y + Math.Sin(centerAngle) * signedRadius);
            startAngle = Math.Atan2(start.Y - center.Y, start.X - center.X);
            sweep = 4 * Math.Atan(bulge);
            return true;
        }

        private static void AppendWideQuad(
            List<GpuVector3>? fill,
            List<GpuVector3>? outline,
            XYZ normal,
            double elevation,
            RibbonSample previous,
            RibbonSample current,
            double startWidth,
            double endWidth,
            bool isSegmentStart,
            bool isSegmentEnd)
        {
            var previousHalf = (startWidth + (endWidth - startWidth) * previous.Parameter) * 0.5;
            var currentHalf = (startWidth + (endWidth - startWidth) * current.Parameter) * 0.5;
            var aLeft = Offset(previous, previousHalf);
            var aRight = Offset(previous, -previousHalf);
            var bLeft = Offset(current, currentHalf);
            var bRight = Offset(current, -currentHalf);
            var cross = (bRight.X - aRight.X) * (aLeft.Y - aRight.Y) - (bRight.Y - aRight.Y) * (aLeft.X - aRight.X);
            if (cross < 0)
            {
                (aLeft, aRight) = (aRight, aLeft);
                (bLeft, bRight) = (bRight, bLeft);
            }

            var mappedARight = Map(aRight, normal, elevation);
            var mappedBRight = Map(bRight, normal, elevation);
            var mappedBLeft = Map(bLeft, normal, elevation);
            var mappedALeft = Map(aLeft, normal, elevation);

            if (fill != null)
            {
                fill.Add(mappedARight);
                fill.Add(mappedBRight);
                fill.Add(mappedBLeft);
                fill.Add(mappedARight);
                fill.Add(mappedBLeft);
                fill.Add(mappedALeft);
            }

            if (outline != null)
            {
                if (isSegmentStart)
                    AddOutlineSegment(mappedARight, mappedALeft);
                AddOutlineSegment(mappedARight, mappedBRight);
                AddOutlineSegment(mappedBLeft, mappedALeft);
                if (isSegmentEnd)
                    AddOutlineSegment(mappedBRight, mappedBLeft);
            }

            void AddOutlineSegment(GpuVector3 start, GpuVector3 end)
            {
                if ((end - start).LengthSquared <= 1e-12f)
                    return;
                outline!.Add(start);
                outline.Add(end);
            }
        }

        private static XY Offset(RibbonSample sample, double signedHalfWidth)
        {
            return new XY(
                sample.Point.X + sample.LeftX * signedHalfWidth,
                sample.Point.Y + sample.LeftY * signedHalfWidth);
        }

        private static bool NearlySame(GpuVector3 a, GpuVector3 b)
        {
            return Math.Abs(a.X - b.X) <= 1e-5 && Math.Abs(a.Y - b.Y) <= 1e-5 && Math.Abs(a.Z - b.Z) <= 1e-5;
        }

        private static bool AddEntity(SceneGraph scene, Polyline3D polyline)
        {
            IEnumerable<Vertex3D> vertices = polyline.Vertices;
            if (polyline.Flags.HasFlag(PolylineFlags.SplineFit))
            {
                var splineFitVertices = polyline.Vertices
                    .Where(vertex => vertex.Flags.HasFlag(VertexFlags.SplineVertexFromSplineFitting))
                    .ToArray();
                if (splineFitVertices.Length > 0)
                    vertices = splineFitVertices;
            }

            var points = vertices.Select(vertex => Map(vertex.Location)).ToList();
            var layer = GetLayer(scene, polyline.Layer?.Name);
            return AddLineStrip(scene, layer, points, polyline, polyline.IsClosed);
        }

        private static bool IsFiniteSplinePoint(XYZ point) =>
            double.IsFinite(point.X) && double.IsFinite(point.Y) && double.IsFinite(point.Z);

        private static bool NearlySame(XYZ first, XYZ second) =>
            Math.Abs(first.X - second.X) <= Epsilon &&
            Math.Abs(first.Y - second.Y) <= Epsilon &&
            Math.Abs(first.Z - second.Z) <= Epsilon;

        private static List<XYZ> NormalizeSplinePoints(IEnumerable<XYZ> source)
        {
            var points = new List<XYZ>();
            foreach (var point in source)
            {
                if (!IsFiniteSplinePoint(point))
                    continue;
                if (points.Count == 0 || !NearlySame(points[^1], point))
                    points.Add(point);
            }
            return points;
        }

        private static double PointToSegmentDistance(XYZ point, XYZ start, XYZ end)
        {
            var dx = end.X - start.X;
            var dy = end.Y - start.Y;
            var dz = end.Z - start.Z;
            var lengthSquared = dx * dx + dy * dy + dz * dz;
            if (lengthSquared <= Epsilon * Epsilon)
            {
                var pointDx = point.X - start.X;
                var pointDy = point.Y - start.Y;
                var pointDz = point.Z - start.Z;
                return Math.Sqrt(pointDx * pointDx + pointDy * pointDy + pointDz * pointDz);
            }

            var offsetX = point.X - start.X;
            var offsetY = point.Y - start.Y;
            var offsetZ = point.Z - start.Z;
            var parameter = (offsetX * dx + offsetY * dy + offsetZ * dz) / lengthSquared;
            parameter = Math.Clamp(parameter, 0, 1);

            var closestX = start.X + dx * parameter;
            var closestY = start.Y + dy * parameter;
            var closestZ = start.Z + dz * parameter;
            var distanceX = point.X - closestX;
            var distanceY = point.Y - closestY;
            var distanceZ = point.Z - closestZ;
            return Math.Sqrt(distanceX * distanceX + distanceY * distanceY + distanceZ * distanceZ);
        }

        private static void AppendSplineSegment(
            Spline spline,
            double startParameter,
            XYZ start,
            double endParameter,
            XYZ end,
            int depth,
            ref int segmentCount,
            List<XYZ> points)
        {
            if (depth >= SplineMaxSubdivisionDepth || segmentCount >= SplineMaxSegments)
            {
                points.Add(end);
                return;
            }

            var middleParameter = (startParameter + endParameter) * 0.5;
            var middle = spline.PointOnSpline(middleParameter);
            if (!IsFiniteSplinePoint(middle))
                throw new InvalidOperationException("Spline evaluation produced a non-finite point.");
            var chordLength = Math.Sqrt(
                Math.Pow(end.X - start.X, 2) +
                Math.Pow(end.Y - start.Y, 2) +
                Math.Pow(end.Z - start.Z, 2));
            var flatness = PointToSegmentDistance(middle, start, end);
            var tolerance = Math.Max(Epsilon, chordLength * SplineFlatnessRatio);
            if (flatness <= tolerance)
            {
                points.Add(end);
                return;
            }

            segmentCount++;
            AppendSplineSegment(
                spline,
                startParameter,
                start,
                middleParameter,
                middle,
                depth + 1,
                ref segmentCount,
                points);
            AppendSplineSegment(
                spline,
                middleParameter,
                middle,
                endParameter,
                end,
                depth + 1,
                ref segmentCount,
                points);
        }

        private static bool TryAdaptiveSplinePoints(Spline spline, out List<XYZ> points)
        {
            points = [];
            try
            {
                var start = spline.PointOnSpline(0);
                var closed = spline.IsClosed || spline.IsPeriodic;
                // ACadSharp's PointOnSpline(1) subtracts double.Epsilon, which rounds
                // back to 1.0 and can evaluate the final NURBS basis interval as zero.
                // PolygonalVertexes uses the final control point for open splines, so
                // keep the same endpoint here and close periodic splines back to start.
                var end = closed
                    ? start
                    : spline.ControlPoints.Count > 0
                        ? spline.ControlPoints[^1]
                        : spline.PointOnSpline(1.0 - 1e-9);
                if (!IsFiniteSplinePoint(start) || !IsFiniteSplinePoint(end))
                    return false;

                var segmentCount = 1;
                points.Add(start);
                AppendSplineSegment(
                    spline,
                    0,
                    start,
                    1,
                    end,
                    0,
                    ref segmentCount,
                    points);

                if (closed)
                {
                    if (points.Count > 1)
                        points.RemoveAt(points.Count - 1);
                }

                points = NormalizeSplinePoints(points);
                return points.Count >= 2;
            }
            catch (Exception)
            {
                points.Clear();
                return false;
            }
        }

        private static List<XYZ> GetSplineFallbackPoints(IEnumerable<XYZ> controlPoints, IEnumerable<XYZ> fitPoints)
        {
            var controls = NormalizeSplinePoints(controlPoints);
            if (controls.Count >= 2)
                return controls;
            return NormalizeSplinePoints(fitPoints);
        }

        private static bool AreSplinePointsUsable(Spline spline, IReadOnlyList<XYZ> points)
        {
            if (points.Count < 2 || points.Any(point => !IsFiniteSplinePoint(point)))
                return false;
            if (points.Count > 2 || spline.ControlPoints.Count < 3 || spline.IsClosed || spline.IsPeriodic)
                return true;

            var chordLength = Math.Sqrt(
                Math.Pow(points[^1].X - points[0].X, 2) +
                Math.Pow(points[^1].Y - points[0].Y, 2) +
                Math.Pow(points[^1].Z - points[0].Z, 2));
            var tolerance = Math.Max(Epsilon, chordLength * SplineFlatnessRatio);
            return spline.ControlPoints
                .Where(IsFiniteSplinePoint)
                .All(controlPoint => PointToSegmentDistance(controlPoint, points[0], points[^1]) <= tolerance);
        }

        private static List<XYZ> GetSplinePoints(Spline spline)
        {
            if (TryAdaptiveSplinePoints(spline, out var adaptivePoints) && AreSplinePointsUsable(spline, adaptivePoints))
                return adaptivePoints;

            if (spline.TryPolygonalVertexes(SplineMaxSegments, out var polygonalPoints))
            {
                var normalized = NormalizeSplinePoints(polygonalPoints);
                if (AreSplinePointsUsable(spline, normalized))
                    return normalized;
            }

            return GetSplineFallbackPoints(spline.ControlPoints, spline.FitPoints);
        }

        private static List<XYZ> GetSplinePoints(Hatch.BoundaryPath.Spline spline)
        {
            try
            {
                if (spline.ToEntity() is Spline entity)
                    return GetSplinePoints(entity);
            }
            catch (Exception)
            {
                // Preserve the boundary through the control/fit point fallback below.
            }

            return GetSplineFallbackPoints(
                spline.ControlPoints.Select(point => new XYZ(point.X, point.Y, 0)),
                spline.FitPoints.Select(point => new XYZ(point.X, point.Y, 0)));
        }

        private static bool AddEntity(SceneGraph scene, Spline spline)
        {
            var points = GetSplinePoints(spline).Select(Map).ToList();
            return AddLineStrip(
                scene,
                GetLayer(scene, spline.Layer?.Name),
                points,
                spline,
                close: spline.IsClosed || spline.IsPeriodic);
        }


        private static bool AddEntity(SceneGraph scene, Ray ray, Entity rootEntity, LoadContext context)
        {
            context.PendingInfiniteLines.Add(new PendingInfiniteLine(
                ray, rootEntity, context.CurrentSceneEntityId, context.CurrentEntityHandle,
                GetLayer(scene, ray.Layer?.Name), ray.StartPoint, ray.Direction, false,
                styleInheritance: context.CaptureBlockStyleInheritance ? context.CurrentBlockStyleInheritance : null));
            return true;
        }

        private static bool AddEntity(SceneGraph scene, XLine xline, Entity rootEntity, LoadContext context)
        {
            context.PendingInfiniteLines.Add(new PendingInfiniteLine(
                xline, rootEntity, context.CurrentSceneEntityId, context.CurrentEntityHandle,
                GetLayer(scene, xline.Layer?.Name), xline.FirstPoint, xline.Direction, true,
                styleInheritance: context.CaptureBlockStyleInheritance ? context.CurrentBlockStyleInheritance : null));
            return true;
        }


    }
}
