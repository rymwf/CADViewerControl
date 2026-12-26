// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.IO;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Extensions;
using ACadSharp.Tables;
using CSMath;
using CadViewer3D.Mathematics;
using CadViewer3D.Render;
using CadViewer3D.Scene;
using SceneGraph = CadViewer3D.Scene.Scene;
using ViewerLayer = CadViewer3D.Scene.Layer;
using ViewerMesh = CadViewer3D.Scene.SceneGeometry;
using ViewerVertex = CadViewer3D.Scene.Vertex;
using CadViewer3D;

namespace CadViewer3D.Load
{

    internal static class WidePolylineGeometry
    {
        private const double Epsilon = 1e-8;

        internal static RibbonVertex CreateRibbonVertex(ACadSharp.Entities.Vertex vertex) =>
            new(new XY(vertex.Location.X, vertex.Location.Y), vertex.Bulge, vertex.StartWidth, vertex.EndWidth);

        internal static RibbonVertex CreateRibbonVertex(LwPolyline.Vertex vertex) =>
            new(vertex.Location, vertex.Bulge, vertex.StartWidth, vertex.EndWidth);

        internal static RibbonVertex[] CreateRibbonVertices(Polyline2D polyline)
        {
            var hasDefaultWidth = polyline.StartWidth > Epsilon || polyline.EndWidth > Epsilon;
            IEnumerable<ACadSharp.Entities.Vertex> source = polyline.Vertices;
            if (polyline.Flags.HasFlag(PolylineFlags.SplineFit))
            {
                var fitted = polyline.Vertices
                    .Where(v => v.Flags.HasFlag(VertexFlags.SplineVertexFromSplineFitting))
                    .ToArray();
                if (fitted.Length >= 2)
                    source = fitted;
            }
            var list = source as IList<ACadSharp.Entities.Vertex> ?? source.ToList();
            var vertices = new RibbonVertex[list.Count];
            var index = 0;
            foreach (var vertex in list)
            {
                var useDefault = hasDefaultWidth && vertex.StartWidth <= Epsilon && vertex.EndWidth <= Epsilon;
                var startWidth = useDefault ? polyline.StartWidth : vertex.StartWidth;
                var endWidth = useDefault ? polyline.EndWidth : vertex.EndWidth;
                vertices[index++] = new RibbonVertex(
                    new XY(vertex.Location.X, vertex.Location.Y),
                    vertex.Bulge,
                    startWidth,
                    endWidth);
            }
            return vertices;
        }

        internal static RibbonVertex[] CreateRibbonVertices(LwPolyline polyline)
        {
            var hasVertexWidth = polyline.Vertices.Any(vertex => vertex.StartWidth > Epsilon || vertex.EndWidth > Epsilon);
            var useConstantWidth = !hasVertexWidth && polyline.ConstantWidth > Epsilon;
            var vertices = new RibbonVertex[polyline.Vertices.Count];
            for (var index = 0; index < polyline.Vertices.Count; index++)
            {
                var vertex = polyline.Vertices[index];
                vertices[index] = useConstantWidth
                    ? new RibbonVertex(vertex.Location, vertex.Bulge, polyline.ConstantWidth, polyline.ConstantWidth)
                    : CreateRibbonVertex(vertex);
            }
            return vertices;
        }

        internal static bool HasPolylineWidth(IEnumerable<RibbonVertex> vertices) =>
            vertices.Any(vertex => vertex.StartWidth > Epsilon || vertex.EndWidth > Epsilon);

        internal static bool AddPolylineGeometry(
            SceneGraph scene,
            IPolyline polyline,
            Entity styleSource,
            LoadContext? context = null)
        {
            var vertices = GetPolylinePoints(polyline);
            var points = vertices.Select(vertex => DxfCoordinateMap.Map(vertex, polyline.Normal, polyline.Elevation)).ToList();
            var layer = GeometryWriter.GetLayer(scene, styleSource.Layer?.Name);
            if (context != null)
                return AddPathWithOptionalComplexLinetype(
                    scene,
                    layer,
                    points,
                    styleSource,
                    polyline.Normal,
                    context,
                    polyline.IsClosed);
            return GeometryWriter.AddLineStrip(scene, layer, points, styleSource, polyline.IsClosed);
        }

        internal static bool AddPathWithOptionalComplexLinetype(
            SceneGraph scene,
            ViewerLayer layer,
            IReadOnlyList<Vec3> points,
            Entity entity,
            XYZ normal,
            LoadContext context,
            bool close,
            GeometryRenderRole role = GeometryRenderRole.Standard)
        {
            var path = points.ToList();
            if (close && path.Count > 2)
                path.Add(path[0]);

            if (context.CaptureBlockStyleInheritance && LinetypeApplier.ShouldDeferBlockLinetypePattern(entity))
                return GeometryWriter.AddLineStrip(scene, layer, points, entity, close, context: context,
                    deferredEntityNormal: normal, role: role);

            var style = StyleResolver.ResolveLinetype(entity);
            var complexSegments = style?.Segments.Where(segment => segment.IsShape || segment.IsText).ToArray() ?? [];
            if (complexSegments.Length > 0 &&
                ComplexLinetypeGeometry.TryAddLineTypeComplexGeometry(scene, layer, entity, path, normal, style!, complexSegments, context))
                return true;

            return GeometryWriter.AddLineStrip(scene, layer, points, entity, close, context: context, role: role);
        }

        internal static IEnumerable<XY> GetPolylinePoints(IPolyline polyline)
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

            return polyline.GetPoints<XY>(DxfLoadTessellation.Precision);
        }

        internal static bool AddWidePolyline(
            SceneGraph scene,
            IPolyline polyline,
            IEnumerable<RibbonVertex> sourceVertices,
            Entity styleSource,
            LoadContext? context = null)
        {
            var vertices = sourceVertices.ToArray();
            if (vertices.Length < 2)
                return false;

            var layer = GeometryWriter.GetLayer(scene, styleSource.Layer?.Name);
            if (context?.CaptureBlockStyleInheritance == true && LinetypeApplier.ShouldDeferBlockLinetypePattern(styleSource))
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
                StyleResolver.ResolveLinetype(styleSource),
                StyleResolver.EffectiveLineTypeScale(scene, styleSource));
        }

        internal static bool DeferWidePolyline(
            SceneGraph scene,
            ViewerLayer layer,
            IPolyline polyline,
            RibbonVertex[] vertices,
            Entity styleSource,
            LoadContext context)
        {
            // Store the center path only — never outline/fill — so INSERT retessellates ribbons.
            var center = new List<Vec3>();
            var segmentCount = polyline.IsClosed ? vertices.Length : vertices.Length - 1;
            for (var i = 0; i < segmentCount; i++)
            {
                var start = vertices[i];
                var end = vertices[(i + 1) % vertices.Length];
                var samples = SampleRibbon(start.Location, end.Location, start.Bulge);
                foreach (var sample in samples)
                {
                    var world = DxfCoordinateMap.Map(sample.Point, polyline.Normal, polyline.Elevation);
                    if (center.Count == 0 || !NearlySame(center[^1], world))
                        center.Add(world);
                }
            }

            if (center.Count < 2)
                return false;

            var deferred = GeometryWriter.BeginMesh(scene, layer, styleSource, GeometryPrimitive.LineStrip);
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
        internal static bool AddPatternedWidePolyline(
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
            Func<Vec3, Vec3>? transformPoint = null,
            CadViewer3D.Scene.EntityDrawOrderKey? drawOrderKey = null,
            CadViewer3D.Scene.GeometryRenderState? renderStateTemplate = null)
        {
            if (vertices.Length < 2)
                return false;

            var pathSamples = BuildWidePathSamples(vertices, isClosed);
            if (pathSamples.Count < 2)
                return false;

            var centerPath = pathSamples.Select(sample => DxfCoordinateMap.Map(sample.Point, normal, elevation)).ToList();
            var pattern = LinetypeApplier.BuildSimpleLinetypePattern(lineType, lineTypeScale);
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
                loaded |= ComplexLinetypeGeometry.TryAddLineTypeComplexGeometry(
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

        internal static bool AddSolidWidePolyline(
            SceneGraph scene,
            ViewerLayer layer,
            RibbonVertex[] vertices,
            bool isClosed,
            XYZ normal,
            double elevation,
            Entity styleSource,
            uint? colorOverride = null,
            float? lineWidthOverride = null,
            Func<Vec3, Vec3>? transformPoint = null,
            CadViewer3D.Scene.EntityDrawOrderKey? drawOrderKey = null,
            CadViewer3D.Scene.GeometryRenderState? renderStateTemplate = null)
        {
            var segmentCount = isClosed ? vertices.Length : vertices.Length - 1;
            var centerline = new List<Vec3>();
            var fill = scene.FillMode ? new List<Vec3>() : null;
            var outline = new List<Vec3>();
            var loaded = false;
            var wideRun = new List<(List<RibbonSample> Samples, double StartWidth, double EndWidth)>();
            var allSegmentsWide = segmentCount > 0;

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
                var mesh = GeometryWriter.BeginMesh(scene, layer, styleSource, GeometryPrimitive.LineStrip, colorOverride, lineWidthOverride);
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

            void FlushWideRun(bool closeLoop)
            {
                if (wideRun.Count == 0)
                    return;

                var segQuads = new List<(XY ALeft, XY ARight, XY BLeft, XY BRight, bool EmitStartCap, bool EmitEndCap)[]>(wideRun.Count);
                for (var s = 0; s < wideRun.Count; s++)
                {
                    var (samples, startWidth, endWidth) = wideRun[s];
                    var quads = new (XY ALeft, XY ARight, XY BLeft, XY BRight, bool EmitStartCap, bool EmitEndCap)[samples.Count - 1];
                    for (var qi = 0; qi < quads.Length; qi++)
                    {
                        var prev = samples[qi];
                        var curr = samples[qi + 1];
                        var prevHalf = (startWidth + (endWidth - startWidth) * prev.Parameter) * 0.5;
                        var currHalf = (startWidth + (endWidth - startWidth) * curr.Parameter) * 0.5;
                        quads[qi] = (
                            Offset(prev, prevHalf),
                            Offset(prev, -prevHalf),
                            Offset(curr, currHalf),
                            Offset(curr, -currHalf),
                            EmitStartCap: qi == 0,
                            EmitEndCap: qi == quads.Length - 1);
                    }
                    segQuads.Add(quads);
                }

                var joinCount = closeLoop && wideRun.Count >= 2 ? wideRun.Count : wideRun.Count - 1;
                for (var j = 0; j < joinCount; j++)
                {
                    var nextIndex = (j + 1) % wideRun.Count;
                    var prevSeg = wideRun[j];
                    var nextSeg = wideRun[nextIndex];
                    var prevHalf = prevSeg.EndWidth * 0.5;
                    var nextHalf = nextSeg.StartWidth * 0.5;
                    var prevQuads = segQuads[j];
                    var nextQuads = segQuads[nextIndex];
                    var lastIdx = prevQuads.Length - 1;

                    if (Math.Abs(prevHalf - nextHalf) > Epsilon)
                        continue;

                    var prevSample = prevSeg.Samples[^1];
                    var nextSample = nextSeg.Samples[0];
                    var dxJoin = nextSample.Point.X - prevSample.Point.X;
                    var dyJoin = nextSample.Point.Y - prevSample.Point.Y;
                    if (dxJoin * dxJoin + dyJoin * dyJoin > 1e-10)
                        continue;

                    var n0x = prevSample.LeftX;
                    var n0y = prevSample.LeftY;
                    var n1x = nextSample.LeftX;
                    var n1y = nextSample.LeftY;
                    var cosTheta = n0x * n1x + n0y * n1y;
                    var denom = 1.0 + cosTheta;
                    if (denom > 1e-4)
                    {
                        var scale = prevHalf / denom;
                        var mx = (n0x + n1x) * scale;
                        var my = (n0y + n1y) * scale;
                        var miterLen = Math.Sqrt(mx * mx + my * my);
                        if (miterLen <= 4.0 * prevHalf)
                        {
                            var miterLeft = new XY(prevSample.Point.X + mx, prevSample.Point.Y + my);
                            var miterRight = new XY(prevSample.Point.X - mx, prevSample.Point.Y - my);
                            var pq = prevQuads[lastIdx];
                            prevQuads[lastIdx] = (pq.ALeft, pq.ARight, miterLeft, miterRight, pq.EmitStartCap, false);
                            var nq = nextQuads[0];
                            nextQuads[0] = (miterLeft, miterRight, nq.BLeft, nq.BRight, false, nq.EmitEndCap);
                        }
                        else
                        {
                            // Bevel extreme acute corners without drawing an internal cross-cap.
                            var turn = n0x * n1y - n0y * n1x;
                            var pq = prevQuads[lastIdx];
                            var nq = nextQuads[0];
                            prevQuads[lastIdx] = (pq.ALeft, pq.ARight, pq.BLeft, pq.BRight, pq.EmitStartCap, false);
                            nextQuads[0] = (nq.ALeft, nq.ARight, nq.BLeft, nq.BRight, false, nq.EmitEndCap);

                            var outerPrev = turn > 0 ? pq.BRight : pq.BLeft;
                            var outerNext = turn > 0 ? nq.ARight : nq.ALeft;
                            var mp = DxfCoordinateMap.Map(prevSample.Point, normal, elevation);
                            var mo1 = DxfCoordinateMap.Map(outerPrev, normal, elevation);
                            var mo2 = DxfCoordinateMap.Map(outerNext, normal, elevation);
                            if (fill != null)
                            {
                                var cross = (outerPrev.X - prevSample.Point.X) * (outerNext.Y - prevSample.Point.Y) -
                                            (outerPrev.Y - prevSample.Point.Y) * (outerNext.X - prevSample.Point.X);
                                if (cross >= 0)
                                {
                                    fill.Add(mp); fill.Add(mo1); fill.Add(mo2);
                                }
                                else
                                {
                                    fill.Add(mp); fill.Add(mo2); fill.Add(mo1);
                                }
                            }
                            if (outline != null && (mo2 - mo1).LengthSquared > 1e-12f)
                            {
                                outline.Add(mo1);
                                outline.Add(mo2);
                            }
                        }
                    }
                }

                for (var s = 0; s < segQuads.Count; s++)
                {
                    foreach (var q in segQuads[s])
                    {
                        var aLeft = q.ALeft;
                        var aRight = q.ARight;
                        var bLeft = q.BLeft;
                        var bRight = q.BRight;
                        var cross = (bRight.X - aRight.X) * (aLeft.Y - aRight.Y) - (bRight.Y - aRight.Y) * (aLeft.X - aRight.X);
                        if (cross < 0)
                        {
                            (aLeft, aRight) = (aRight, aLeft);
                            (bLeft, bRight) = (bRight, bLeft);
                        }

                        var mAR = DxfCoordinateMap.Map(aRight, normal, elevation);
                        var mBR = DxfCoordinateMap.Map(bRight, normal, elevation);
                        var mBL = DxfCoordinateMap.Map(bLeft, normal, elevation);
                        var mAL = DxfCoordinateMap.Map(aLeft, normal, elevation);

                        if (fill != null)
                        {
                            fill.Add(mAR); fill.Add(mBR); fill.Add(mBL);
                            fill.Add(mAR); fill.Add(mBL); fill.Add(mAL);
                        }

                        if (outline != null)
                        {
                            void Seg(Vec3 p1, Vec3 p2)
                            {
                                if ((p2 - p1).LengthSquared <= 1e-12f)
                                    return;
                                outline.Add(p1);
                                outline.Add(p2);
                            }
                            if (q.EmitStartCap) Seg(mAR, mAL);
                            Seg(mAR, mBR);
                            Seg(mBL, mAL);
                            if (q.EmitEndCap) Seg(mBR, mBL);
                        }
                    }
                }

                wideRun.Clear();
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
                    allSegmentsWide = false;
                    FlushWideRun(closeLoop: false);
                    foreach (var sample in samples)
                    {
                        var world = DxfCoordinateMap.Map(sample.Point, normal, elevation);
                        if (centerline.Count == 0 || !NearlySame(centerline[^1], world))
                            centerline.Add(world);
                    }
                    continue;
                }

                FlushCenterline();
                wideRun.Add((samples, start.StartWidth, start.EndWidth));
            }

            FlushCenterline();
            FlushWideRun(closeLoop: isClosed && allSegmentsWide);
            Vec3 Place(Vec3 point) => transformPoint?.Invoke(point) ?? point;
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

        internal readonly record struct WidePathSample(
            XY Point,
            double LeftX,
            double LeftY,
            double Distance,
            double HalfWidth);

        internal static List<WidePathSample> BuildWidePathSamples(RibbonVertex[] vertices, bool isClosed)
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

        internal static bool NearlySameXY(XY a, XY b) =>
            Math.Abs(a.X - b.X) <= 1e-5 && Math.Abs(a.Y - b.Y) <= 1e-5;

        /// <summary>
        /// Walks LTYPE group-49 lengths along a finite path length.
        /// Positive → dash interval, negative → gap, zero → dot station (Autodesk LTYPE semantics).
        /// </summary>
        internal static bool CollectPathPatternIntervals(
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

        internal static bool FailPathPatternCollection<TDash>(
            List<TDash> dashIntervals,
            List<double> dotDistances)
        {
            dashIntervals.Clear();
            dotDistances.Clear();
            return false;
        }

        internal static bool EmitWideRibbonIntervals(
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
            Func<Vec3, Vec3>? transformPoint,
            CadViewer3D.Scene.EntityDrawOrderKey? drawOrderKey,
            CadViewer3D.Scene.GeometryRenderState? renderStateTemplate)
        {
            var fill = scene.FillMode ? new List<Vec3>() : null;
            var outline = new List<Vec3>();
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

            Vec3 Place(Vec3 point) => transformPoint?.Invoke(point) ?? point;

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
                var dots = new List<Vec3>();
                foreach (var distance in dotDistances)
                {
                    if (TrySampleWidePath(pathSamples, distance, out var sample))
                        dots.Add(Place(DxfCoordinateMap.Map(sample.Point, normal, elevation)));
                }

                if (dots.Count > 0)
                {
                    var mesh = GeometryWriter.BeginMesh(scene, layer, styleSource, GeometryPrimitive.Points, colorOverride, lineWidthOverride);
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

        internal static bool AddWideTriangles(
            SceneGraph scene,
            ViewerLayer layer,
            IReadOnlyList<Vec3> points,
            Entity styleSource,
            uint? colorOverride,
            CadViewer3D.Scene.EntityDrawOrderKey? drawOrderKey,
            CadViewer3D.Scene.GeometryRenderState? renderStateTemplate)
        {
            if (points.Count < 3)
                return false;

            var mesh = GeometryWriter.BeginMesh(scene, layer, styleSource, GeometryPrimitive.Triangles, colorOverride);
            if (renderStateTemplate != null)
                mesh.RenderState = renderStateTemplate.Clone();
            mesh.RenderState.Role = CadViewer3D.Scene.GeometryRenderRole.WidePolylineFill;
            mesh.RenderState.EdgePolicy = CadViewer3D.Scene.GeometryEdgePolicy.Suppress;
            mesh.DrawOrderKey = drawOrderKey;
            mesh.IsPlanar2D = true;

            var validPointCount = points.Count - points.Count % 3;
            for (var i = 0; i < validPointCount; i += 3)
            {
                var a = points[i];
                var b = points[i + 1];
                var c = points[i + 2];
                var triangleNormal = Vec3.Cross(b - a, c - a);
                if (triangleNormal.LengthSquared < 1e-12f)
                    continue;
                triangleNormal = triangleNormal.Normalized();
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

        internal static bool AddWideOutline(
            SceneGraph scene,
            ViewerLayer layer,
            IReadOnlyList<Vec3> points,
            Entity styleSource,
            uint? colorOverride,
            float? lineWidthOverride,
            CadViewer3D.Scene.EntityDrawOrderKey? drawOrderKey,
            CadViewer3D.Scene.GeometryRenderState? renderStateTemplate)
        {
            if (points.Count < 2)
                return false;

            var mesh = GeometryWriter.BeginMesh(scene, layer, styleSource, GeometryPrimitive.Lines, colorOverride, lineWidthOverride);
            if (renderStateTemplate != null)
                mesh.RenderState = renderStateTemplate.Clone();
            mesh.RenderState.AssignedLineType = CadViewer3D.Mathematics.LineType.Continuous;
            mesh.RenderState.Role = CadViewer3D.Scene.GeometryRenderRole.WidePolylineOutline;
            mesh.DrawOrderKey = drawOrderKey;
            mesh.IsPlanar2D = true;
            foreach (var point in points)
                scene.Vertices.Add(new ViewerVertex(point));
            mesh.vertexCount = (uint)points.Count;
            return true;
        }

        internal static bool TryBuildDashRibbonSamples(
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

        internal static bool TrySampleWidePath(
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

        internal static void AppendWideQuadHalf(
            List<Vec3>? fill,
            List<Vec3>? outline,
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

        internal readonly record struct RibbonSample(XY Point, double LeftX, double LeftY, double Parameter);

        internal static List<RibbonSample> SampleRibbon(XY start, XY end, double bulge)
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
            var arcPrecision = (int)(DxfLoadTessellation.Precision * Math.Abs(sweep) / (Math.PI * 2));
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
        internal static bool TryGetBulgeArc(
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

        internal static void AppendWideQuad(
            List<Vec3>? fill,
            List<Vec3>? outline,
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

            var mappedARight = DxfCoordinateMap.Map(aRight, normal, elevation);
            var mappedBRight = DxfCoordinateMap.Map(bRight, normal, elevation);
            var mappedBLeft = DxfCoordinateMap.Map(bLeft, normal, elevation);
            var mappedALeft = DxfCoordinateMap.Map(aLeft, normal, elevation);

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

            void AddOutlineSegment(Vec3 start, Vec3 end)
            {
                if ((end - start).LengthSquared <= 1e-12f)
                    return;
                outline!.Add(start);
                outline.Add(end);
            }
        }

        internal static XY Offset(RibbonSample sample, double signedHalfWidth)
        {
            return new XY(
                sample.Point.X + sample.LeftX * signedHalfWidth,
                sample.Point.Y + sample.LeftY * signedHalfWidth);
        }

        internal static bool NearlySame(Vec3 a, Vec3 b)
        {
            return Math.Abs(a.X - b.X) <= 1e-5 && Math.Abs(a.Y - b.Y) <= 1e-5 && Math.Abs(a.Z - b.Z) <= 1e-5;
        }


    }
}
