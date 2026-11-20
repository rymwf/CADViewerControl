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
            var path = new[] { Map(line.StartPoint), Map(line.EndPoint) };
            if (context.CaptureBlockStyleInheritance && ShouldDeferBlockLinetypePattern(line))
                return AddLineStrip(scene, layer, path, line, context: context, deferredEntityNormal: line.Normal);

            var style = ResolveLinetype(line);
            var complexSegments = style?.Segments.Where(segment => segment.IsShape || segment.IsText).ToArray() ?? [];
            if (complexSegments.Length == 0)
                return AddLineStrip(scene, layer, path, line, context: context);

            if (TryAddLineTypeComplexGeometry(scene, layer, line, path, line.Normal, style!, complexSegments, context))
                return true;

            return AddLineStrip(scene, layer, path, line, context: context);
        }

        private static bool TryAddLineTypeComplexGeometry(
            SceneGraph scene,
            ViewerLayer layer,
            Entity entity,
            IReadOnlyList<GpuVector3> path,
            XYZ entityNormal,
            ACadSharp.Tables.LineType lineType,
            IReadOnlyList<ACadSharp.Tables.LineType.Segment> complexSegments,
            LoadContext context,
            double? lineTypeScaleOverride = null,
            uint? colorOverride = null,
            float? lineWidthOverride = null,
            Func<GpuVector3, GpuVector3>? transformPoint = null,
            CadViewer3D.Scene.EntityDrawOrderKey? drawOrderKey = null,
            bool isPlanar2D = false,
            CadViewer3D.Scene.GeometryRenderState? renderStateTemplate = null,
            bool emitSimpleStrokes = true)
        {
            if (path.Count < 2)
                return false;

            var shapeSegments = complexSegments.Where(segment => segment.IsShape).ToArray();
            var segmentStrokes = new Dictionary<ACadSharp.Tables.LineType.Segment, IReadOnlyList<ShxShapeFile.Stroke>>();
            var missingShapeStyle = "<unspecified>";
            var omittedShapes = false;
            foreach (var segment in shapeSegments)
            {
                if (TryGetShapeStrokes(segment, context, lineType.Name, out var strokes))
                {
                    segmentStrokes[segment] = strokes;
                    continue;
                }

                omittedShapes = true;
                if (!string.IsNullOrWhiteSpace(segment.Style?.Filename))
                    missingShapeStyle = segment.Style!.Filename;
            }

            var cumulative = new double[path.Count];
            for (var i = 1; i < path.Count; i++)
                cumulative[i] = cumulative[i - 1] + (path[i] - path[i - 1]).Length;
            var pathLength = cumulative[^1];
            if (pathLength <= Epsilon)
                return false;

            var linetypeScale = lineTypeScaleOverride ?? EffectiveLineTypeScale(scene, entity);
            var patternLength = lineType.PatternLength * linetypeScale;
            if (!double.IsFinite(patternLength) || patternLength <= Epsilon)
                return false;

            var maximumCyclesValue = Math.Ceiling((pathLength - Epsilon) / patternLength);
            if (!double.IsFinite(maximumCyclesValue) || maximumCyclesValue > Array.MaxLength ||
                maximumCyclesValue * lineType.Segments.Count() > Array.MaxLength)
            {
                System.Diagnostics.Trace.WriteLine(
                    $"Complex linetype '{lineType.Name}' exceeds supported pattern iteration capacity; omitting it.");
                return false;
            }
            var maximumCycles = (int)maximumCyclesValue;

            var dashPoints = new List<GpuVector3>();
            var dots = new List<GpuVector3>();
            var textLoaded = true;
            var omittedText = false;
            var lineNormal = entityNormal;
            if (Math.Abs(lineNormal.X) <= Epsilon && Math.Abs(lineNormal.Y) <= Epsilon && Math.Abs(lineNormal.Z) <= Epsilon)
                lineNormal = XYZ.AxisZ;
            var normal = Map(lineNormal);
            if (normal.LengthSquared <= 1e-12f)
                normal = GpuVector3.UnitZ;
            else
                normal.Normalize();
            var color = colorOverride ?? GetEntityColor(entity);

            GpuVector3 Place(GpuVector3 point) => transformPoint?.Invoke(point) ?? point;

            var cycleStart = 0.0;
            var cycles = 0;
            while (cycleStart < pathLength - Epsilon)
            {
                if (cycles >= maximumCycles)
                {
                    System.Diagnostics.Trace.WriteLine(
                        $"Complex linetype '{lineType.Name}' exceeded its validated pattern iteration count; omitting it.");
                    return false;
                }
                cycles++;

                var distance = cycleStart;
                foreach (var segment in lineType.Segments)
                {
                    var elementLength = Math.Abs(segment.Length) * linetypeScale;
                    if (!TrySamplePathFrame(path, cumulative, distance + elementLength, normal, out var anchor, out var direction, out var side))
                    {
                        distance += elementLength;
                        continue;
                    }

                    if (segment.IsShape)
                    {
                        if (segmentStrokes.TryGetValue(segment, out var strokes))
                        {
                            var offsetX = segment.Offset.X * linetypeScale;
                            var offsetY = segment.Offset.Y * linetypeScale;
                            anchor = anchor + direction * (float)offsetX + side * (float)offsetY;
                            var shapeScale = (float)(Math.Abs(segment.Scale) * linetypeScale);
                            var cosine = (float)Math.Cos(segment.Rotation);
                            var sine = (float)Math.Sin(segment.Rotation);
                            foreach (var stroke in strokes)
                            {
                                for (var pointIndex = 1; pointIndex < stroke.Points.Count; pointIndex++)
                                {
                                    var first = TransformShapePoint(stroke.Points[pointIndex - 1]);
                                    var second = TransformShapePoint(stroke.Points[pointIndex]);
                                    dashPoints.Add(Place(anchor + direction * first.X + side * first.Y));
                                    dashPoints.Add(Place(anchor + direction * second.X + side * second.Y));
                                }
                            }

                            Vector2 TransformShapePoint(Vector2 point)
                            {
                                var x = point.X * shapeScale;
                                var y = point.Y * shapeScale;
                                return new Vector2(x * cosine - y * sine, x * sine + y * cosine);
                            }
                        }
                    }
                    else if (segment.IsText)
                    {
                        var offsetX = segment.Offset.X * linetypeScale;
                        var offsetY = segment.Offset.Y * linetypeScale;
                        anchor = anchor + direction * (float)offsetX + side * (float)offsetY;
                        var textHeight = Math.Abs(segment.Scale) * linetypeScale;
                        var objectDirection = DxfGeometryTransform.WorldToOcs(
                            new XYZ(direction.X, direction.Y, direction.Z),
                            lineNormal);
                        var pathRotation = Math.Atan2(objectDirection.Y, objectDirection.X) * 180.0 / Math.PI;
                        var textRotation = segment.Flags.HasFlag(ACadSharp.Tables.LineTypeShapeFlags.RotationIsAbsolute)
                            ? Common.Rad2Deg(segment.Rotation)
                            : pathRotation + Common.Rad2Deg(segment.Rotation);
                        var textPosition = new XYZ(anchor.X, anchor.Y, anchor.Z);
                        var placed = AddTextPath(
                            scene,
                            layer,
                            segment.Text,
                            textPosition,
                            textHeight,
                            textRotation,
                            segment.Style?.Width ?? 1.0,
                            color,
                            segment.Style,
                            styleEntity: entity,
                            normal: lineNormal,
                            forceContinuousLineType: true,
                            transformPoint: transformPoint,
                            drawOrderKey: drawOrderKey,
                            isPlanar2D: isPlanar2D,
                            lineWidthOverride: lineWidthOverride);
                        if (!placed)
                        {
                            textLoaded = false;
                            omittedText = true;
                        }
                    }
                    else if (emitSimpleStrokes && !segment.IsShape && !segment.IsText)
                    {
                        if (Math.Abs(segment.Length) <= Epsilon)
                        {
                            if (TrySamplePathFrame(path, cumulative, distance, normal, out var dot, out _, out _))
                                dots.Add(Place(dot));
                        }
                        else if (segment.Length > Epsilon && elementLength > Epsilon)
                        {
                            var segmentEnd = Math.Min(distance + elementLength, pathLength);
                            var segmentDashes = new List<GpuVector3>();
                            AppendPathDashVertices(path, cumulative, distance, segmentEnd, segmentDashes);
                            foreach (var point in segmentDashes)
                                dashPoints.Add(Place(point));
                        }
                    }

                    distance += elementLength;
                }

                var nextCycle = cycleStart + patternLength;
                if (!double.IsFinite(nextCycle) || nextCycle <= cycleStart)
                    return false;
                cycleStart = nextCycle;
            }

            if (omittedShapes)
            {
                AddIssue(context, entity, entity, DxfLoadIssueKind.MissingExternalResource,
                    $"SHX shape file '{missingShapeStyle}' for linetype '{lineType.Name}' is unavailable or does not contain its referenced shape; shape symbols were omitted.");
            }
            else if (omittedText || !textLoaded)
            {
                AddIssue(context, entity, entity, DxfLoadIssueKind.StyleDegraded,
                    $"Complex linetype '{lineType.Name}' contains text segments that could not be rendered; those segments were omitted.");
            }

            var loaded = false;
            if (dashPoints.Count >= 2)
            {
                var mesh = BeginMesh(scene, layer, entity, PrimitiveType.Lines, color, lineWidthOverride);
                if (renderStateTemplate != null)
                {
                    mesh.RenderState = renderStateTemplate.Clone();
                    mesh.RenderState.AssignedLineType = CadViewer3D.Mathematics.LineType.Continuous;
                }
                else
                {
                    mesh.RenderState.AssignedLineType = CadViewer3D.Mathematics.LineType.Continuous;
                }

                mesh.DrawOrderKey = drawOrderKey;
                mesh.IsPlanar2D = isPlanar2D;
                foreach (var point in dashPoints)
                    scene.Vertices.Add(new ViewerVertex(point));
                mesh.vertexCount = (uint)dashPoints.Count;
                loaded = true;
            }

            if (dots.Count > 0)
            {
                var mesh = BeginMesh(scene, layer, entity, PrimitiveType.Points, color, lineWidthOverride);
                if (renderStateTemplate != null)
                    mesh.RenderState = renderStateTemplate.Clone();
                mesh.RenderState.PointMarkerStyle = CadViewer3D.Scene.PointMarkerStyle.Native;
                mesh.RenderState.AssignedLineType = CadViewer3D.Mathematics.LineType.Continuous;
                mesh.DrawOrderKey = drawOrderKey;
                mesh.IsPlanar2D = isPlanar2D;
                foreach (var point in dots)
                    scene.Vertices.Add(new ViewerVertex(point));
                mesh.vertexCount = (uint)dots.Count;
                loaded = true;
            }

            return loaded || complexSegments.Any(segment => segment.IsText && !string.IsNullOrWhiteSpace(segment.Text) && textLoaded);
        }

        private static void AppendPathDashVertices(
            IReadOnlyList<GpuVector3> path,
            IReadOnlyList<double> cumulative,
            double startDistance,
            double endDistance,
            List<GpuVector3> linePoints)
        {
            var dashes = new List<(GpuVector3 Start, GpuVector3 End)>();
            AppendPathInterval(path, cumulative, startDistance, endDistance, dashes, int.MaxValue);
            foreach (var (start, end) in dashes)
            {
                linePoints.Add(start);
                linePoints.Add(end);
            }
        }

        private static bool TrySamplePathFrame(
            IReadOnlyList<GpuVector3> path,
            IReadOnlyList<double> cumulative,
            double distance,
            GpuVector3 normal,
            out GpuVector3 point,
            out GpuVector3 direction,
            out GpuVector3 side)
        {
            point = default;
            direction = default;
            side = default;
            if (!TrySamplePath(path, cumulative, distance, out point))
                return false;

            var sample = Math.Min(Math.Max(distance, 0), cumulative[^1]);
            var found = false;
            for (var i = 1; i < path.Count; i++)
            {
                if (cumulative[i] + Epsilon < sample && i < path.Count - 1)
                    continue;
                var delta = path[i] - path[i - 1];
                if (delta.LengthSquared <= 1e-12f)
                    continue;
                direction = delta.Normalized();
                found = true;
                break;
            }

            if (!found)
                return false;

            side = GpuVector3.Cross(normal, direction);
            if (side.LengthSquared <= 1e-12f)
                side = GpuVector3.Cross(Math.Abs(direction.Z) < 0.9f ? GpuVector3.UnitZ : GpuVector3.UnitY, direction);
            if (side.LengthSquared <= 1e-12f)
                return false;
            side.Normalize();
            return true;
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

        private static bool AddEntity(SceneGraph scene, Arc arc, LoadContext context)
        {
            var points = arc.PolygonalVertexes(Precision).Select(Map).ToList();
            return AddPathWithOptionalComplexLinetype(
                scene,
                GetLayer(scene, arc.Layer?.Name),
                points,
                arc,
                arc.Normal,
                context,
                close: false);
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

            var points = circle.PolygonalVertexes(Precision).Select(Map).ToList();
            return AddPathWithOptionalComplexLinetype(
                scene,
                GetLayer(scene, circle.Layer?.Name),
                points,
                circle,
                circle.Normal,
                context,
                close: true);
        }

        private static bool AddEntity(SceneGraph scene, Ellipse ellipse, LoadContext context)
        {
            var points = ellipse.PolygonalVertexes(Precision).Select(Map).ToList();
            return AddPathWithOptionalComplexLinetype(
                scene,
                GetLayer(scene, ellipse.Layer?.Name),
                points,
                ellipse,
                ellipse.Normal,
                context,
                close: ellipse.IsFullEllipse);
        }

        private static bool AddPolylineGeometry(
            SceneGraph scene,
            IPolyline polyline,
            Entity styleSource,
            LoadContext? context = null)
        {
            var vertices = GetPolylinePoints(polyline);
            var points = vertices.Select(vertex => Map(vertex, polyline.Normal, polyline.Elevation)).ToList();
            var layer = GetLayer(scene, styleSource.Layer?.Name);
            if (context != null)
                return AddPathWithOptionalComplexLinetype(
                    scene,
                    layer,
                    points,
                    styleSource,
                    polyline.Normal,
                    context,
                    polyline.IsClosed);
            return AddLineStrip(scene, layer, points, styleSource, polyline.IsClosed);
        }

        private static bool AddPathWithOptionalComplexLinetype(
            SceneGraph scene,
            ViewerLayer layer,
            IReadOnlyList<GpuVector3> points,
            Entity entity,
            XYZ normal,
            LoadContext context,
            bool close)
        {
            var path = points.ToList();
            if (close && path.Count > 2)
                path.Add(path[0]);

            if (context.CaptureBlockStyleInheritance && ShouldDeferBlockLinetypePattern(entity))
                return AddLineStrip(scene, layer, points, entity, close, context: context, deferredEntityNormal: normal);

            var style = ResolveLinetype(entity);
            var complexSegments = style?.Segments.Where(segment => segment.IsShape || segment.IsText).ToArray() ?? [];
            if (complexSegments.Length > 0 &&
                TryAddLineTypeComplexGeometry(scene, layer, entity, path, normal, style!, complexSegments, context))
                return true;

            return AddLineStrip(scene, layer, points, entity, close, context: context);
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

        private static bool AddEntity(SceneGraph scene, Polyline2D polyline, LoadContext context)
        {
            var ribbonVertices = polyline.Vertices.Select(CreateRibbonVertex).ToArray();
            // Spline-fit polylines are expanded by PolygonalVertexes; width there is not a per-segment ribbon.
            if (polyline.SmoothSurface == SmoothSurfaceType.NoSmooth && HasPolylineWidth(ribbonVertices))
                return AddWidePolyline(scene, polyline, ribbonVertices, polyline, context);
            return AddPolylineGeometry(scene, polyline, polyline, context);
        }

        private static bool AddEntity(SceneGraph scene, LwPolyline polyline, LoadContext context)
        {
            var ribbonVertices = polyline.Vertices.Select(CreateRibbonVertex).ToArray();
            if (HasPolylineWidth(ribbonVertices))
                return AddWidePolyline(scene, polyline, ribbonVertices, polyline, context);
            return AddPolylineGeometry(scene, polyline, polyline, context);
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
        // LTYPE is sampled along the center path: positive dashes keep width-preserving ribbons,
        // negative gaps omit geometry, and zero-length entries keep native point semantics.
        private static bool AddWidePolyline(
            SceneGraph scene,
            IPolyline polyline,
            IEnumerable<RibbonVertex> sourceVertices,
            Entity styleSource,
            LoadContext? context = null)
        {
            var vertices = sourceVertices.ToArray();
            if (vertices.Length < 2)
                return false;

            var layer = GetLayer(scene, styleSource.Layer?.Name);
            if (context?.CaptureBlockStyleInheritance == true && ShouldDeferBlockLinetypePattern(styleSource))
                return DeferWidePolyline(scene, layer, polyline, vertices, styleSource, context);

            return AddPatternedWidePolyline(
                scene,
                layer,
                vertices,
                polyline.IsClosed,
                polyline.Normal,
                polyline.Elevation,
                styleSource,
                context,
                ResolveLinetype(styleSource),
                EffectiveLineTypeScale(scene, styleSource));
        }

        private static bool DeferWidePolyline(
            SceneGraph scene,
            ViewerLayer layer,
            IPolyline polyline,
            RibbonVertex[] vertices,
            Entity styleSource,
            LoadContext context)
        {
            // Store the center path only — never outline/fill — so INSERT retessellates ribbons.
            var center = new List<GpuVector3>();
            var segmentCount = polyline.IsClosed ? vertices.Length : vertices.Length - 1;
            for (var i = 0; i < segmentCount; i++)
            {
                var start = vertices[i];
                var end = vertices[(i + 1) % vertices.Length];
                var samples = SampleRibbon(start.Location, end.Location, start.Bulge);
                foreach (var sample in samples)
                {
                    var world = Map(sample.Point, polyline.Normal, polyline.Elevation);
                    if (center.Count == 0 || !NearlySame(center[^1], world))
                        center.Add(world);
                }
            }

            if (center.Count < 2)
                return false;

            var deferred = BeginMesh(scene, layer, styleSource, PrimitiveType.LineStrip);
            foreach (var point in center)
                scene.Vertices.Add(new ViewerVertex(point));
            deferred.vertexCount = (uint)center.Count;
            context.DeferredBlockLinetypeByGeometry[deferred] = new DeferredBlockLinetypePath(
                styleSource.LineTypeScale,
                polyline.Normal,
                new DeferredWidePolylineSpec
                {
                    Vertices = vertices,
                    IsClosed = polyline.IsClosed,
                    Elevation = polyline.Elevation
                });
            return true;
        }

        /// <summary>
        /// Builds wide-polyline geometry with optional LTYPE dash/gap/dot sampling on the center path.
        /// Complex SHX/text markers reuse the shared path-frame emitter; simple strokes become ribbons.
        /// </summary>
        private static bool AddPatternedWidePolyline(
            SceneGraph scene,
            ViewerLayer layer,
            RibbonVertex[] vertices,
            bool isClosed,
            XYZ normal,
            double elevation,
            Entity styleSource,
            LoadContext? context,
            ACadSharp.Tables.LineType? lineType,
            double lineTypeScale,
            uint? colorOverride = null,
            float? lineWidthOverride = null,
            Func<GpuVector3, GpuVector3>? transformPoint = null,
            CadViewer3D.Scene.EntityDrawOrderKey? drawOrderKey = null,
            CadViewer3D.Scene.GeometryRenderState? renderStateTemplate = null)
        {
            if (vertices.Length < 2)
                return false;

            var pathSamples = BuildWidePathSamples(vertices, isClosed);
            if (pathSamples.Count < 2)
                return false;

            var centerPath = pathSamples.Select(sample => Map(sample.Point, normal, elevation)).ToList();
            var pattern = BuildSimpleLinetypePattern(lineType, lineTypeScale);
            var dashIntervals = new List<(double Start, double End)>();
            var dotDistances = new List<double>();
            if (pattern != null &&
                !CollectPathPatternIntervals(pathSamples[^1].Distance, pattern, dashIntervals, dotDistances))
            {
                System.Diagnostics.Trace.WriteLine(
                    "Wide polyline linetype exceeds supported buffer capacity; omitting the affected pattern geometry.");
                return false;
            }

            var complexSegments = lineType?.Segments.Where(segment => segment.IsShape || segment.IsText).ToArray() ?? [];
            var loaded = false;
            if (complexSegments.Length > 0 && context != null)
            {
                loaded |= TryAddLineTypeComplexGeometry(
                    scene,
                    layer,
                    styleSource,
                    centerPath,
                    normal,
                    lineType!,
                    complexSegments,
                    context,
                    lineTypeScaleOverride: lineTypeScale,
                    colorOverride: colorOverride,
                    lineWidthOverride: lineWidthOverride,
                    transformPoint: transformPoint,
                    drawOrderKey: drawOrderKey,
                    isPlanar2D: true,
                    renderStateTemplate: renderStateTemplate,
                    emitSimpleStrokes: false);
            }

            if (pattern == null)
            {
                // Continuous stroke: keep the solid ribbon path (including zero-width centerline runs).
                loaded |= AddSolidWidePolyline(
                    scene,
                    layer,
                    vertices,
                    isClosed,
                    normal,
                    elevation,
                    styleSource,
                    colorOverride,
                    lineWidthOverride,
                    transformPoint,
                    drawOrderKey,
                    renderStateTemplate);
                return loaded;
            }

            if (dashIntervals.Count == 0 && dotDistances.Count == 0)
                return loaded || pattern.All(length => length < -Epsilon);

            loaded |= EmitWideRibbonIntervals(
                scene,
                layer,
                styleSource,
                pathSamples,
                dashIntervals,
                dotDistances,
                normal,
                elevation,
                colorOverride,
                lineWidthOverride,
                transformPoint,
                drawOrderKey,
                renderStateTemplate);
            return loaded;
        }

        private static bool AddSolidWidePolyline(
            SceneGraph scene,
            ViewerLayer layer,
            RibbonVertex[] vertices,
            bool isClosed,
            XYZ normal,
            double elevation,
            Entity styleSource,
            uint? colorOverride = null,
            float? lineWidthOverride = null,
            Func<GpuVector3, GpuVector3>? transformPoint = null,
            CadViewer3D.Scene.EntityDrawOrderKey? drawOrderKey = null,
            CadViewer3D.Scene.GeometryRenderState? renderStateTemplate = null)
        {
            var segmentCount = isClosed ? vertices.Length : vertices.Length - 1;
            var centerline = new List<GpuVector3>();
            var fill = scene.FillMode ? new List<GpuVector3>() : null;
            var outline = scene.FillMode ? null : new List<GpuVector3>();
            var loaded = false;

            void FlushCenterline()
            {
                if (centerline.Count < 2)
                {
                    centerline.Clear();
                    return;
                }

                if (transformPoint != null)
                {
                    for (var i = 0; i < centerline.Count; i++)
                        centerline[i] = transformPoint(centerline[i]);
                }

                // Inherited continuous stroke is already resolved; keep a plain strip.
                var mesh = BeginMesh(scene, layer, styleSource, PrimitiveType.LineStrip, colorOverride, lineWidthOverride);
                if (renderStateTemplate != null)
                    mesh.RenderState = renderStateTemplate.Clone();
                mesh.DrawOrderKey = drawOrderKey;
                mesh.IsPlanar2D = true;
                foreach (var point in centerline)
                    scene.Vertices.Add(new ViewerVertex(point));
                mesh.vertexCount = (uint)centerline.Count;
                loaded = true;
                centerline.Clear();
            }

            for (var i = 0; i < segmentCount; i++)
            {
                var start = vertices[i];
                var end = vertices[(i + 1) % vertices.Length];
                var samples = SampleRibbon(start.Location, end.Location, start.Bulge);
                if (samples.Count < 2)
                    continue;

                if (start.StartWidth <= Epsilon && start.EndWidth <= Epsilon)
                {
                    foreach (var sample in samples)
                    {
                        var world = Map(sample.Point, normal, elevation);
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
                        normal,
                        elevation,
                        previous,
                        current,
                        start.StartWidth,
                        start.EndWidth,
                        isSegmentStart: sampleIndex == 1,
                        isSegmentEnd: sampleIndex == samples.Count - 1);
                }
            }

            FlushCenterline();
            GpuVector3 Place(GpuVector3 point) => transformPoint?.Invoke(point) ?? point;
            if (fill is { Count: >= 3 })
            {
                if (transformPoint != null)
                {
                    for (var i = 0; i < fill.Count; i++)
                        fill[i] = Place(fill[i]);
                }

                loaded |= AddWideTriangles(
                    scene, layer, fill, styleSource, colorOverride, drawOrderKey, renderStateTemplate);
            }

            if (outline is { Count: >= 2 })
            {
                if (transformPoint != null)
                {
                    for (var i = 0; i < outline.Count; i++)
                        outline[i] = Place(outline[i]);
                }

                loaded |= AddWideOutline(
                    scene, layer, outline, styleSource, colorOverride, lineWidthOverride, drawOrderKey, renderStateTemplate);
            }

            return loaded;
        }

        private readonly record struct WidePathSample(
            XY Point,
            double LeftX,
            double LeftY,
            double Distance,
            double HalfWidth);

        private static List<WidePathSample> BuildWidePathSamples(RibbonVertex[] vertices, bool isClosed)
        {
            var samples = new List<WidePathSample>();
            var segmentCount = isClosed ? vertices.Length : vertices.Length - 1;
            var distance = 0.0;
            for (var i = 0; i < segmentCount; i++)
            {
                var start = vertices[i];
                var end = vertices[(i + 1) % vertices.Length];
                var ribbon = SampleRibbon(start.Location, end.Location, start.Bulge);
                if (ribbon.Count < 2)
                    continue;

                for (var sampleIndex = 0; sampleIndex < ribbon.Count; sampleIndex++)
                {
                    var sample = ribbon[sampleIndex];
                    var isSegmentStart = sampleIndex == 0 && samples.Count > 0;
                    if (sampleIndex > 0)
                    {
                        var previous = ribbon[sampleIndex - 1];
                        var dx = sample.Point.X - previous.Point.X;
                        var dy = sample.Point.Y - previous.Point.Y;
                        distance += Math.Sqrt(dx * dx + dy * dy);
                    }
                    else if (samples.Count > 0)
                    {
                        var previous = samples[^1];
                        var dx = sample.Point.X - previous.Point.X;
                        var dy = sample.Point.Y - previous.Point.Y;
                        var step = Math.Sqrt(dx * dx + dy * dy);
                        if (step > Epsilon)
                            distance += step;
                    }

                    var halfWidth = (start.StartWidth + (start.EndWidth - start.StartWidth) * sample.Parameter) * 0.5;
                    if (samples.Count > 0 && NearlySameXY(samples[^1].Point, sample.Point))
                    {
                        if (isSegmentStart)
                        {
                            samples.Add(new WidePathSample(sample.Point, sample.LeftX, sample.LeftY, distance, halfWidth));
                            continue;
                        }

                        samples[^1] = samples[^1] with { HalfWidth = halfWidth, LeftX = sample.LeftX, LeftY = sample.LeftY };
                        continue;
                    }

                    samples.Add(new WidePathSample(sample.Point, sample.LeftX, sample.LeftY, distance, halfWidth));
                }
            }

            return samples;
        }

        private static bool NearlySameXY(XY a, XY b) =>
            Math.Abs(a.X - b.X) <= 1e-5 && Math.Abs(a.Y - b.Y) <= 1e-5;

        /// <summary>
        /// Walks LTYPE group-49 lengths along a finite path length.
        /// Positive → dash interval, negative → gap, zero → dot station (Autodesk LTYPE semantics).
        /// </summary>
        private static bool CollectPathPatternIntervals(
            double totalLength,
            IReadOnlyList<double> pattern,
            List<(double Start, double End)> dashIntervals,
            List<double> dotDistances)
        {
            if (totalLength <= Epsilon || pattern.Count == 0)
                return true;

            var period = 0.0;
            foreach (var length in pattern)
                period += Math.Abs(length);
            if (!double.IsFinite(period))
                return false;
            if (period <= Epsilon)
                return true;

            var dashCountPerCycle = pattern.Count(length => length > Epsilon);
            var dotCountPerCycle = pattern.Count(length => Math.Abs(length) <= Epsilon);
            if (dashCountPerCycle == 0 && dotCountPerCycle == 0)
                return true;

            var maximumCyclesValue = Math.Ceiling((totalLength + Epsilon) / period) + 1;
            if (!double.IsFinite(maximumCyclesValue) || maximumCyclesValue > Array.MaxLength ||
                maximumCyclesValue * pattern.Count > Array.MaxLength)
                return false;

            var maximumCycles = (int)maximumCyclesValue;
            var maximumDashes = (long)maximumCycles * dashCountPerCycle;
            var maximumDots = (long)maximumCycles * dotCountPerCycle;
            if (maximumDashes > Array.MaxLength - (long)dashIntervals.Count ||
                maximumDots > Array.MaxLength - (long)dotDistances.Count)
                return false;

            try
            {
                dashIntervals.EnsureCapacity(dashIntervals.Count + (int)maximumDashes);
                dotDistances.EnsureCapacity(dotDistances.Count + (int)maximumDots);
                var cycleStart = 0.0;
                var cycles = 0;
                while (cycleStart < totalLength + Epsilon)
                {
                    if (cycles++ >= maximumCycles)
                        return FailPathPatternCollection(dashIntervals, dotDistances);

                    var cursor = cycleStart;
                    foreach (var dash in pattern)
                    {
                        var length = Math.Abs(dash);
                        if (length <= Epsilon)
                        {
                            if (cursor >= -Epsilon && cursor <= totalLength + Epsilon)
                                dotDistances.Add(cursor);
                            continue;
                        }

                        var next = cursor + length;
                        if (dash > Epsilon)
                        {
                            var clippedStart = Math.Max(cursor, 0);
                            var clippedEnd = Math.Min(next, totalLength);
                            if (clippedEnd - clippedStart > Epsilon)
                                dashIntervals.Add((clippedStart, clippedEnd));
                        }

                        cursor = next;
                    }

                    var nextCycle = cycleStart + period;
                    if (!double.IsFinite(nextCycle) || nextCycle <= cycleStart)
                        return FailPathPatternCollection(dashIntervals, dotDistances);
                    cycleStart = nextCycle;
                }

                return true;
            }
            catch (Exception exception) when (
                exception is OutOfMemoryException or OverflowException or ArgumentOutOfRangeException)
            {
                return FailPathPatternCollection(dashIntervals, dotDistances);
            }
        }

        private static bool FailPathPatternCollection<TDash>(
            List<TDash> dashIntervals,
            List<double> dotDistances)
        {
            dashIntervals.Clear();
            dotDistances.Clear();
            return false;
        }

        private static bool EmitWideRibbonIntervals(
            SceneGraph scene,
            ViewerLayer layer,
            Entity styleSource,
            IReadOnlyList<WidePathSample> pathSamples,
            IReadOnlyList<(double Start, double End)> dashIntervals,
            IReadOnlyList<double> dotDistances,
            XYZ normal,
            double elevation,
            uint? colorOverride,
            float? lineWidthOverride,
            Func<GpuVector3, GpuVector3>? transformPoint,
            CadViewer3D.Scene.EntityDrawOrderKey? drawOrderKey,
            CadViewer3D.Scene.GeometryRenderState? renderStateTemplate)
        {
            var fill = scene.FillMode ? new List<GpuVector3>() : null;
            var outline = scene.FillMode ? null : new List<GpuVector3>();
            var loaded = false;

            foreach (var (dashStart, dashEnd) in dashIntervals)
            {
                if (!TryBuildDashRibbonSamples(pathSamples, dashStart, dashEnd, out var dashSamples) ||
                    dashSamples.Count < 2)
                    continue;

                for (var sampleIndex = 1; sampleIndex < dashSamples.Count; sampleIndex++)
                {
                var previous = dashSamples[sampleIndex - 1];
                var current = dashSamples[sampleIndex];
                if (NearlySameXY(previous.Sample.Point, current.Sample.Point))
                    continue;
                AppendWideQuadHalf(
                        fill,
                        outline,
                        normal,
                        elevation,
                        previous,
                        current,
                        isSegmentStart: sampleIndex == 1,
                        isSegmentEnd: sampleIndex == dashSamples.Count - 1);
                }
            }

            GpuVector3 Place(GpuVector3 point) => transformPoint?.Invoke(point) ?? point;

            if (fill is { Count: >= 3 })
            {
                if (transformPoint != null)
                {
                    for (var i = 0; i < fill.Count; i++)
                        fill[i] = Place(fill[i]);
                }

                loaded |= AddWideTriangles(
                    scene,
                    layer,
                    fill,
                    styleSource,
                    colorOverride,
                    drawOrderKey,
                    renderStateTemplate);
            }

            if (outline is { Count: >= 2 })
            {
                if (transformPoint != null)
                {
                    for (var i = 0; i < outline.Count; i++)
                        outline[i] = Place(outline[i]);
                }

                loaded |= AddWideOutline(
                    scene,
                    layer,
                    outline,
                    styleSource,
                    colorOverride,
                    lineWidthOverride,
                    drawOrderKey,
                    renderStateTemplate);
            }

            if (dotDistances.Count > 0)
            {
                var dots = new List<GpuVector3>();
                foreach (var distance in dotDistances)
                {
                    if (TrySampleWidePath(pathSamples, distance, out var sample))
                        dots.Add(Place(Map(sample.Point, normal, elevation)));
                }

                if (dots.Count > 0)
                {
                    var mesh = BeginMesh(scene, layer, styleSource, PrimitiveType.Points, colorOverride, lineWidthOverride);
                    if (renderStateTemplate != null)
                        mesh.RenderState = renderStateTemplate.Clone();
                    mesh.RenderState.PointMarkerStyle = CadViewer3D.Scene.PointMarkerStyle.Native;
                    mesh.RenderState.AssignedLineType = CadViewer3D.Mathematics.LineType.Continuous;
                    mesh.DrawOrderKey = drawOrderKey;
                    mesh.IsPlanar2D = true;
                    foreach (var point in dots)
                        scene.Vertices.Add(new ViewerVertex(point));
                    mesh.vertexCount = (uint)dots.Count;
                    loaded = true;
                }
            }

            return loaded;
        }

        private static bool AddWideTriangles(
            SceneGraph scene,
            ViewerLayer layer,
            IReadOnlyList<GpuVector3> points,
            Entity styleSource,
            uint? colorOverride,
            CadViewer3D.Scene.EntityDrawOrderKey? drawOrderKey,
            CadViewer3D.Scene.GeometryRenderState? renderStateTemplate)
        {
            if (points.Count < 3)
                return false;

            var mesh = BeginMesh(scene, layer, styleSource, PrimitiveType.Triangles, colorOverride);
            if (renderStateTemplate != null)
                mesh.RenderState = renderStateTemplate.Clone();
            mesh.RenderState.Role = CadViewer3D.Scene.GeometryRenderRole.AnnotationFill;
            mesh.RenderState.EdgePolicy = CadViewer3D.Scene.GeometryEdgePolicy.Suppress;
            mesh.DrawOrderKey = drawOrderKey;
            mesh.IsPlanar2D = true;

            var validPointCount = points.Count - points.Count % 3;
            for (var i = 0; i < validPointCount; i += 3)
            {
                var a = points[i];
                var b = points[i + 1];
                var c = points[i + 2];
                var triangleNormal = GpuVector3.Cross(b - a, c - a);
                if (triangleNormal.LengthSquared < 1e-12f)
                    continue;
                triangleNormal.Normalize();
                scene.Vertices.Add(new ViewerVertex(a, triangleNormal));
                scene.Vertices.Add(new ViewerVertex(b, triangleNormal));
                scene.Vertices.Add(new ViewerVertex(c, triangleNormal));
            }

            mesh.vertexCount = (uint)(scene.Vertices.Count - mesh.vertexOffset);
            if (mesh.vertexCount == 0)
            {
                layer.Drawables.Remove(mesh);
                scene.InstanceAttributes.RemoveAt(scene.InstanceAttributes.Count - 1);
                return false;
            }

            return true;
        }

        private static bool AddWideOutline(
            SceneGraph scene,
            ViewerLayer layer,
            IReadOnlyList<GpuVector3> points,
            Entity styleSource,
            uint? colorOverride,
            float? lineWidthOverride,
            CadViewer3D.Scene.EntityDrawOrderKey? drawOrderKey,
            CadViewer3D.Scene.GeometryRenderState? renderStateTemplate)
        {
            if (points.Count < 2)
                return false;

            var mesh = BeginMesh(scene, layer, styleSource, PrimitiveType.Lines, colorOverride, lineWidthOverride);
            if (renderStateTemplate != null)
                mesh.RenderState = renderStateTemplate.Clone();
            mesh.RenderState.AssignedLineType = CadViewer3D.Mathematics.LineType.Continuous;
            mesh.DrawOrderKey = drawOrderKey;
            mesh.IsPlanar2D = true;
            foreach (var point in points)
                scene.Vertices.Add(new ViewerVertex(point));
            mesh.vertexCount = (uint)points.Count;
            return true;
        }

        private static bool TryBuildDashRibbonSamples(
            IReadOnlyList<WidePathSample> pathSamples,
            double startDistance,
            double endDistance,
            out List<(RibbonSample Sample, double HalfWidth)> dashSamples)
        {
            dashSamples = [];
            if (endDistance - startDistance <= Epsilon || pathSamples.Count < 2)
                return false;

            if (!TrySampleWidePath(pathSamples, startDistance, out var startSample))
                return false;
            dashSamples.Add((new RibbonSample(startSample.Point, startSample.LeftX, startSample.LeftY, 0), startSample.HalfWidth));

            for (var i = 1; i < pathSamples.Count - 1; i++)
            {
                var sample = pathSamples[i];
                if (sample.Distance <= startDistance + Epsilon || sample.Distance >= endDistance - Epsilon)
                    continue;
                dashSamples.Add((new RibbonSample(sample.Point, sample.LeftX, sample.LeftY, 0), sample.HalfWidth));
            }

            if (!TrySampleWidePath(pathSamples, endDistance, out var endSample, preferFollowingSegment: false))
                return false;
            dashSamples.Add((new RibbonSample(endSample.Point, endSample.LeftX, endSample.LeftY, 1), endSample.HalfWidth));
            return dashSamples.Count >= 2;
        }

        private static bool TrySampleWidePath(
            IReadOnlyList<WidePathSample> pathSamples,
            double distance,
            out WidePathSample sample,
            bool preferFollowingSegment = true)
        {
            var firstAtStation = -1;
            var lastAtStation = -1;
            for (var i = 0; i < pathSamples.Count; i++)
            {
                if (Math.Abs(pathSamples[i].Distance - distance) > Epsilon)
                    continue;
                if (firstAtStation < 0)
                    firstAtStation = i;
                lastAtStation = i;
            }

            if (firstAtStation >= 0)
            {
                sample = pathSamples[preferFollowingSegment ? lastAtStation : firstAtStation];
                return true;
            }

            if (distance <= pathSamples[0].Distance + Epsilon)
            {
                sample = pathSamples[0];
                return true;
            }

            if (distance >= pathSamples[^1].Distance - Epsilon)
            {
                sample = pathSamples[^1];
                return true;
            }

            for (var i = 1; i < pathSamples.Count; i++)
            {
                if (pathSamples[i].Distance + Epsilon < distance)
                    continue;

                var previous = pathSamples[i - 1];
                var current = pathSamples[i];
                var span = current.Distance - previous.Distance;
                if (span <= Epsilon)
                {
                    sample = current;
                    return true;
                }

                var t = (distance - previous.Distance) / span;
                sample = new WidePathSample(
                    new XY(
                        previous.Point.X + (current.Point.X - previous.Point.X) * t,
                        previous.Point.Y + (current.Point.Y - previous.Point.Y) * t),
                    previous.LeftX + (current.LeftX - previous.LeftX) * t,
                    previous.LeftY + (current.LeftY - previous.LeftY) * t,
                    distance,
                    previous.HalfWidth + (current.HalfWidth - previous.HalfWidth) * t);
                return true;
            }

            sample = default;
            return false;
        }

        private static void AppendWideQuadHalf(
            List<GpuVector3>? fill,
            List<GpuVector3>? outline,
            XYZ normal,
            double elevation,
            (RibbonSample Sample, double HalfWidth) previous,
            (RibbonSample Sample, double HalfWidth) current,
            bool isSegmentStart,
            bool isSegmentEnd)
        {
            AppendWideQuad(
                fill,
                outline,
                normal,
                elevation,
                previous.Sample,
                current.Sample,
                previous.HalfWidth * 2,
                current.HalfWidth * 2,
                isSegmentStart,
                isSegmentEnd,
                useDirectHalfWidths: true,
                previousHalfWidth: previous.HalfWidth,
                currentHalfWidth: current.HalfWidth);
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
            bool isSegmentEnd,
            bool useDirectHalfWidths = false,
            double previousHalfWidth = 0,
            double currentHalfWidth = 0)
        {
            var previousHalf = useDirectHalfWidths
                ? previousHalfWidth
                : (startWidth + (endWidth - startWidth) * previous.Parameter) * 0.5;
            var currentHalf = useDirectHalfWidths
                ? currentHalfWidth
                : (startWidth + (endWidth - startWidth) * current.Parameter) * 0.5;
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

        private static bool AddEntity(SceneGraph scene, Polyline3D polyline, LoadContext context)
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
            return AddPathWithOptionalComplexLinetype(
                scene,
                GetLayer(scene, polyline.Layer?.Name),
                points,
                polyline,
                XYZ.AxisZ,
                context,
                polyline.IsClosed);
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

        private static bool AddEntity(SceneGraph scene, Spline spline, LoadContext context)
        {
            var points = GetSplinePoints(spline).Select(Map).ToList();
            return AddPathWithOptionalComplexLinetype(
                scene,
                GetLayer(scene, spline.Layer?.Name),
                points,
                spline,
                XYZ.AxisZ,
                context,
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
