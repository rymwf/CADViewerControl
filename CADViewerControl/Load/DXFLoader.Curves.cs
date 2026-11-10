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
        private static bool AddEntity(SceneGraph scene, DxfPoint point)
        {
            var layer = GetLayer(scene, point.Layer?.Name);
            var mesh = BeginMesh(scene, layer, point, PrimitiveType.Points);
            mesh.RenderState.PointMarkerStyle = CadViewer3D.Scene.PointMarkerStyle.AutoCad;
            scene.Vertices.Add(new ViewerVertex(Map(point.Position)));
            mesh.vertexCount = 1;
            return true;
        }

        private static bool AddEntity(SceneGraph scene, Line line)
        {
            var layer = GetLayer(scene, line.Layer?.Name);
            return AddLineStrip(scene, layer, [Map(line.StartPoint), Map(line.EndPoint)], line);
        }

        private static bool AddEntity(SceneGraph scene, Arc arc)
        {
            return AddPolylineGeometry(scene, arc.ToPolyline2D(Precision), arc);
        }

        private static bool AddEntity(SceneGraph scene, Circle circle, LoadContext context)
        {
            if (circle.SourceRadius is <= 0)
            {
                AddIssue(context, circle, circle, DxfLoadIssueKind.ConversionFailed,
                    "Circle with a non-positive DXF radius was skipped.");
                return false;
            }

            return AddPolylineGeometry(scene, circle.ToPolyline2D(Precision), circle);
        }

        private static bool AddEntity(SceneGraph scene, Ellipse ellipse)
        {
            return AddPolylineGeometry(scene, ellipse.ToPolyline2D(Precision), ellipse);
        }

        private static bool AddPolylineGeometry(SceneGraph scene, Polyline2D polyline, EntityObject styleSource)
        {
            var vertices = polyline.PolygonalVertexes(Precision);
            var points = vertices.Select(vertex => Map(vertex, polyline.Normal, polyline.Elevation)).ToList();
            var layer = GetLayer(scene, styleSource.Layer?.Name ?? polyline.Layer?.Name);
            return AddLineStrip(scene, layer, points, styleSource, polyline.IsClosed);
        }

        private static bool AddEntity(SceneGraph scene, Polyline2D polyline)
        {
            // Spline-fit polylines are expanded by PolygonalVertexes; width there is not a per-segment ribbon.
            if (polyline.SmoothType == PolylineSmoothType.NoSmooth && HasPolylineWidth(polyline))
                return AddWidePolyline(scene, polyline);
            return AddPolylineGeometry(scene, polyline, polyline);
        }

        private static bool HasPolylineWidth(Polyline2D polyline)
        {
            foreach (var vertex in polyline.Vertexes)
            {
                if (vertex.StartWidth > Epsilon || vertex.EndWidth > Epsilon)
                    return true;
            }

            return false;
        }

        // Segment width is world-space geometry. Each segment is its own butt-capped ribbon
        // (straight taper, or a radial offset along a bulge). Those caps are what DXF extents
        // measure; neighboring segments are not mitered. The fill stays up in wireframe styles,
        // and tessellation spokes are not emitted as the entity outline.
        private static bool AddWidePolyline(SceneGraph scene, Polyline2D polyline)
        {
            var vertices = polyline.Vertexes;
            if (vertices.Count < 2)
                return false;

            var segmentCount = polyline.IsClosed ? vertices.Count : vertices.Count - 1;
            var layer = GetLayer(scene, polyline.Layer?.Name);
            var centerline = new List<GpuVector3>();
            var fill = new List<GpuVector3>();
            var loaded = false;

            void FlushCenterline()
            {
                if (centerline.Count >= 2)
                    loaded |= AddLineStrip(scene, layer, centerline, polyline);
                centerline.Clear();
            }

            for (var i = 0; i < segmentCount; i++)
            {
                var start = vertices[i];
                var end = vertices[(i + 1) % vertices.Count];
                var samples = SampleRibbon(start.Position, end.Position, start.Bulge);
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
                    AppendWideQuad(fill, polyline, previous, current, start.StartWidth, start.EndWidth);
                }
            }

            FlushCenterline();
            if (fill.Count >= 3)
            {
                loaded |= AddTriangles(
                    scene,
                    layer,
                    fill,
                    polyline,
                    keepFilledInWireframe: true,
                    generateMeshEdges: false);
            }

            return loaded;
        }

        private readonly record struct RibbonSample(netDxf.Vector2 Point, double LeftX, double LeftY, double Parameter);

        private static List<RibbonSample> SampleRibbon(netDxf.Vector2 start, netDxf.Vector2 end, double bulge)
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
                var point = new netDxf.Vector2(center.X + radialX * radius, center.Y + radialY * radius);
                var tangentX = -radialY * direction;
                var tangentY = radialX * direction;
                samples.Add(new RibbonSample(point, -tangentY, tangentX, t));
            }

            return samples;
        }

        // bulge = tan(includedAngle / 4). A negative bulge is clockwise; the signed radius
        // carries that direction into the center so the arc leaves the start vertex correctly.
        private static bool TryGetBulgeArc(
            netDxf.Vector2 start,
            netDxf.Vector2 end,
            double bulge,
            double chord,
            out netDxf.Vector2 center,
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
            center = new netDxf.Vector2(
                start.X + Math.Cos(centerAngle) * signedRadius,
                start.Y + Math.Sin(centerAngle) * signedRadius);
            startAngle = Math.Atan2(start.Y - center.Y, start.X - center.X);
            sweep = 4 * Math.Atan(bulge);
            return true;
        }

        private static void AppendWideQuad(
            List<GpuVector3> fill,
            Polyline2D polyline,
            RibbonSample previous,
            RibbonSample current,
            double startWidth,
            double endWidth)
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

            var normal = polyline.Normal;
            var elevation = polyline.Elevation;
            fill.Add(Map(aRight, normal, elevation));
            fill.Add(Map(bRight, normal, elevation));
            fill.Add(Map(bLeft, normal, elevation));
            fill.Add(Map(aRight, normal, elevation));
            fill.Add(Map(bLeft, normal, elevation));
            fill.Add(Map(aLeft, normal, elevation));
        }

        private static netDxf.Vector2 Offset(RibbonSample sample, double signedHalfWidth)
        {
            return new netDxf.Vector2(
                sample.Point.X + sample.LeftX * signedHalfWidth,
                sample.Point.Y + sample.LeftY * signedHalfWidth);
        }

        private static bool NearlySame(GpuVector3 a, GpuVector3 b)
        {
            return Math.Abs(a.X - b.X) <= 1e-5 && Math.Abs(a.Y - b.Y) <= 1e-5 && Math.Abs(a.Z - b.Z) <= 1e-5;
        }

        private static bool AddEntity(SceneGraph scene, Polyline3D polyline)
        {
            var vertices = polyline.PolygonalVertexes(Precision);
            var points = vertices.Select(Map).ToList();
            var layer = GetLayer(scene, polyline.Layer?.Name);
            return AddLineStrip(scene, layer, points, polyline, polyline.IsClosed);
        }


        private static bool AddEntity(SceneGraph scene, Spline spline)
        {
            var points = spline.PolygonalVertexes(Precision).Select(Map).ToList();
            return AddLineStrip(scene, GetLayer(scene, spline.Layer?.Name), points, spline);
        }


        private static bool AddEntity(SceneGraph scene, Ray ray, EntityObject rootEntity, LoadContext context)
        {
            context.PendingInfiniteLines.Add(new PendingInfiniteLine(
                ray, rootEntity, context.CurrentSceneEntityId, context.CurrentEntityHandle,
                GetLayer(scene, ray.Layer?.Name), ray.Origin, ray.Direction, false,
                styleInheritance: context.CaptureBlockStyleInheritance ? context.CurrentBlockStyleInheritance : null));
            return true;
        }

        private static bool AddEntity(SceneGraph scene, XLine xline, EntityObject rootEntity, LoadContext context)
        {
            context.PendingInfiniteLines.Add(new PendingInfiniteLine(
                xline, rootEntity, context.CurrentSceneEntityId, context.CurrentEntityHandle,
                GetLayer(scene, xline.Layer?.Name), xline.Origin, xline.Direction, true,
                styleInheritance: context.CaptureBlockStyleInheritance ? context.CurrentBlockStyleInheritance : null));
            return true;
        }


    }
}
