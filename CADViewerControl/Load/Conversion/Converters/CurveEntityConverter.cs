// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.IO;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Extensions;
using ACadSharp.Objects;
using ACadSharp.Tables;
using CSMath;
using CSMath.Extensions;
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

    internal sealed class CurveEntityConverter : IEntityConverter
    {
        private const double Epsilon = 1e-8;

        public bool TryConvert(SceneGraph scene, Entity entity, Entity sourceEntity, LoadContext context) =>
            entity switch
            {
                ACadSharp.Entities.Point point => Convert(scene, point),
                Line line => Convert(scene, line, context),
                Arc arc => Convert(scene, arc, context),
                Circle circle => Convert(scene, circle, context),
                Ellipse ellipse => Convert(scene, ellipse, context),
                Polyline2D polyline2D => Convert(scene, polyline2D, context),
                LwPolyline lwPolyline => Convert(scene, lwPolyline, context),
                Polyline3D polyline3D => Convert(scene, polyline3D, context),
                Spline spline => Convert(scene, spline, context),
                MLine mline => Convert(scene, mline, sourceEntity, context),
                Leader leader => Convert(scene, leader, context),
                MultiLeader multiLeader => Convert(scene, multiLeader, context),
                _ => false
            };

        private static bool Convert(SceneGraph scene, ACadSharp.Entities.Point point)
        {
            var layer = GeometryWriter.GetLayer(scene, point.Layer?.Name);
            var mesh = GeometryWriter.BeginMesh(scene, layer, point, GeometryPrimitive.Points);
            mesh.RenderState.PointMarkerStyle = CadViewer3D.Scene.PointMarkerStyle.AutoCad;
            scene.Vertices.Add(new ViewerVertex(DxfCoordinateMap.Map(point.Location)));
            mesh.vertexCount = 1;
            return true;
        }

        private static bool Convert(SceneGraph scene, Line line, LoadContext context)
        {
            var layer = GeometryWriter.GetLayer(scene, line.Layer?.Name);
            var path = new[] { DxfCoordinateMap.Map(line.StartPoint), DxfCoordinateMap.Map(line.EndPoint) };
            if (context.CaptureBlockStyleInheritance && LinetypeApplier.ShouldDeferBlockLinetypePattern(line))
                return GeometryWriter.AddLineStrip(scene, layer, path, line, context: context, deferredEntityNormal: line.Normal);

            var style = StyleResolver.ResolveLinetype(line);
            var complexSegments = style?.Segments.Where(segment => segment.IsShape || segment.IsText).ToArray() ?? [];
            if (complexSegments.Length == 0)
                return GeometryWriter.AddLineStrip(scene, layer, path, line, context: context);

            if (ComplexLinetypeGeometry.TryAddLineTypeComplexGeometry(scene, layer, line, path, line.Normal, style!, complexSegments, context))
                return true;

            return GeometryWriter.AddLineStrip(scene, layer, path, line, context: context);
        }

        private static bool Convert(SceneGraph scene, Arc arc, LoadContext context)
        {
            var points = arc.PolygonalVertexes(DxfLoadTessellation.Precision).Select(DxfCoordinateMap.Map).ToList();
            return WidePolylineGeometry.AddPathWithOptionalComplexLinetype(
                scene,
                GeometryWriter.GetLayer(scene, arc.Layer?.Name),
                points,
                arc,
                arc.Normal,
                context,
                close: false,
                role: GeometryRenderRole.CurveStroke);
        }

        private static bool Convert(SceneGraph scene, Circle circle, LoadContext context)
        {
            // The DXF reader can retain its default epsilon radius after rejecting an invalid source value.
            if (!double.IsFinite(circle.Radius) || circle.Radius <= Epsilon)
            {
                GeometryWriter.AddIssue(context, circle, circle, DxfLoadIssueKind.ConversionFailed,
                    "Circle radius must be greater than zero.");
                return false;
            }

            var points = circle.PolygonalVertexes(DxfLoadTessellation.Precision).Select(DxfCoordinateMap.Map).ToList();
            return WidePolylineGeometry.AddPathWithOptionalComplexLinetype(
                scene,
                GeometryWriter.GetLayer(scene, circle.Layer?.Name),
                points,
                circle,
                circle.Normal,
                context,
                close: true,
                role: GeometryRenderRole.CurveStroke);
        }

        private static bool Convert(SceneGraph scene, Ellipse ellipse, LoadContext context)
        {
            var points = ellipse.PolygonalVertexes(DxfLoadTessellation.Precision).Select(DxfCoordinateMap.Map).ToList();
            return WidePolylineGeometry.AddPathWithOptionalComplexLinetype(
                scene,
                GeometryWriter.GetLayer(scene, ellipse.Layer?.Name),
                points,
                ellipse,
                ellipse.Normal,
                context,
                close: ellipse.IsFullEllipse,
                role: GeometryRenderRole.CurveStroke);
        }

        private static bool Convert(SceneGraph scene, Spline spline, LoadContext context)
        {
            var points = SplineTessellation.GetSplinePoints(spline).Select(DxfCoordinateMap.Map).ToList();
            var rawNormal = spline.Normal;
            var normalLength = Math.Sqrt(
                rawNormal.X * rawNormal.X + rawNormal.Y * rawNormal.Y + rawNormal.Z * rawNormal.Z);
            var normal = double.IsFinite(normalLength) && normalLength > Epsilon
                ? rawNormal
                : XYZ.AxisZ;
            return WidePolylineGeometry.AddPathWithOptionalComplexLinetype(
                scene,
                GeometryWriter.GetLayer(scene, spline.Layer?.Name),
                points,
                spline,
                normal,
                context,
                close: spline.IsClosed || spline.IsPeriodic,
                role: GeometryRenderRole.CurveStroke);
        }
        private static bool Convert(
            SceneGraph scene,
            MLine mline,
            Entity sourceEntity,
            LoadContext context)
        {
            var layer = GeometryWriter.GetLayer(scene, sourceEntity.Layer?.Name);
            var styleElements = mline.Style?.Elements.ToArray() ?? [];
            if (styleElements.Length == 0 || mline.Vertices.Count < 2)
                return false;

            var isClosed = mline.Flags.HasFlag(MLineFlags.Closed);
            var segmentCount = isClosed
                ? mline.Vertices.Count
                : mline.Vertices.Count - 1;
            var styleFlags = mline.Style?.Flags ?? ACadSharp.Objects.MLineStyleFlags.None;

            var minElementIndex = 0;
            var maxElementIndex = 0;
            for (var i = 1; i < styleElements.Length; i++)
            {
                if (styleElements[i].Offset < styleElements[minElementIndex].Offset)
                    minElementIndex = i;
                if (styleElements[i].Offset > styleElements[maxElementIndex].Offset)
                    maxElementIndex = i;
            }

            var loaded = false;
            if (scene.FillMode &&
                styleFlags.HasFlag(ACadSharp.Objects.MLineStyleFlags.FillOn) &&
                styleElements.Length >= 2 &&
                minElementIndex != maxElementIndex)
            {
                var fillTriangles = new List<Vec3>(segmentCount * 6);
                for (var segmentIndex = 0; segmentIndex < segmentCount; segmentIndex++)
                {
                    var nextIndex = (segmentIndex + 1) % mline.Vertices.Count;
                    var pMinStart = GetMLineElementPoint(mline, styleElements, segmentIndex, minElementIndex);
                    var pMinEnd = GetMLineElementPoint(mline, styleElements, nextIndex, minElementIndex);
                    var pMaxStart = GetMLineElementPoint(mline, styleElements, segmentIndex, maxElementIndex);
                    var pMaxEnd = GetMLineElementPoint(mline, styleElements, nextIndex, maxElementIndex);
                    fillTriangles.Add(pMinStart);
                    fillTriangles.Add(pMinEnd);
                    fillTriangles.Add(pMaxEnd);
                    fillTriangles.Add(pMinStart);
                    fillTriangles.Add(pMaxEnd);
                    fillTriangles.Add(pMaxStart);
                }

                var rawFillColor = mline.Style!.FillColor.IsByBlock ? mline.Color : mline.Style.FillColor;
                var fillColor = StyleResolver.GetColor(rawFillColor, mline.Layer, mline.Transparency);
                loaded |= GeometryWriter.AddTriangles(
                    scene,
                    layer,
                    fillTriangles,
                    sourceEntity,
                    fillColor,
                    generateMeshEdges: false,
                    styleEntity: sourceEntity,
                    context: context,
                    fill2D: true);
            }

            for (var elementIndex = 0; elementIndex < styleElements.Length; elementIndex++)
            {
                var element = styleElements[elementIndex];
                var elementColor = element.Color.IsByBlock
                    ? mline.Color
                    : element.Color;
                var elementUsesSourceColor = element.Color.IsByBlock;
                var elementLineType = element.LineType;
                var isElementByBlockLineType = elementLineType == null || StyleResolver.IsByBlockLineType(elementLineType);
                var isElementByLayerLineType = !isElementByBlockLineType && StyleResolver.IsByLayerLineType(elementLineType);
                var elementUsesSourceLineType = isElementByBlockLineType ||
                    (isElementByLayerLineType && StyleResolver.IsByLayerLineType(mline.LineType));

                var elementStyleEntity = elementUsesSourceColor && elementUsesSourceLineType
                    ? sourceEntity
                    : new Line
                    {
                        Layer = sourceEntity.Layer ?? mline.Layer,
                        Color = elementColor,
                        LineType = elementUsesSourceLineType
                            ? sourceEntity.LineType
                            : (isElementByLayerLineType ? ACadSharp.Tables.LineType.ByLayer : elementLineType!),
                        LineWeight = sourceEntity.LineWeight,
                        Transparency = sourceEntity.Transparency,
                        LineTypeScale = sourceEntity.LineTypeScale
                    };

                var linePath = new List<Vec3>();

                void FlushLinePath()
                {
                    if (linePath.Count >= 2)
                    {
                        loaded |= WidePolylineGeometry.AddPathWithOptionalComplexLinetype(
                            scene,
                            layer,
                            linePath,
                            elementStyleEntity,
                            mline.Normal,
                            context,
                            close: false,
                            role: GeometryRenderRole.CurveStroke);
                    }
                    linePath.Clear();
                }

                void AppendLine(Vec3 start, Vec3 end)
                {
                    if (NearlySame(start, end))
                        return;

                    if (linePath.Count > 0 && NearlySame(linePath[^1], start))
                    {
                        if (!NearlySame(linePath[^1], end))
                            linePath.Add(end);
                        return;
                    }

                    FlushLinePath();
                    linePath.Add(start);
                    linePath.Add(end);
                }

                MLine.Vertex.Segment? SegmentAt(MLine.Vertex vertex) =>
                    vertex.Segments.Count > elementIndex ? vertex.Segments[elementIndex] : null;

                for (var segmentIndex = 0; segmentIndex < segmentCount; segmentIndex++)
                {
                    var vertex = mline.Vertices[segmentIndex];
                    var nextVertex = mline.Vertices[(segmentIndex + 1) % mline.Vertices.Count];
                    var vertexSegment = SegmentAt(vertex);
                    var nextVertexSegment = SegmentAt(nextVertex);
                    IReadOnlyList<double> parameters = vertexSegment == null
                        ? Array.Empty<double>()
                        : vertexSegment.Parameters;
                    IReadOnlyList<double> nextParameters = nextVertexSegment == null
                        ? Array.Empty<double>()
                        : nextVertexSegment.Parameters;
                    var defaultOffset = styleElements[elementIndex].Offset * mline.ScaleFactor;
                    var offset = parameters.Count > 0 ? parameters[0] : defaultOffset;
                    var nextOffset = nextParameters.Count > 0 ? nextParameters[0] : defaultOffset;
                    var lineStart = DxfCoordinateMap.Map(vertex.Position + vertex.Miter * offset);
                    var lineEnd = DxfCoordinateMap.Map(nextVertex.Position + nextVertex.Miter * nextOffset);

                    var direction = DxfCoordinateMap.Map(vertex.Direction);
                    if (direction.LengthSquared <= 1e-12f)
                    {
                        direction = lineEnd - lineStart;
                        if (direction.LengthSquared <= 1e-12f)
                            continue;
                    }
                    direction = direction.Normalized();

                    var lineStartOffset = parameters.Count > 1 && double.IsFinite(parameters[1])
                        ? parameters[1]
                        : 0;
                    lineStart += direction * (float)lineStartOffset;
                    var lineLength = Vec3.Dot(lineEnd - lineStart, direction);
                    if (!float.IsFinite(lineLength) || lineLength <= Epsilon)
                    {
                        FlushLinePath();
                        continue;
                    }

                    if (parameters.Count <= 2)
                    {
                        AppendLine(lineStart, lineEnd);
                        continue;
                    }

                    var distance = 0.0;
                    var isVisible = true;
                    for (var parameterIndex = 2; parameterIndex < parameters.Count; parameterIndex++)
                    {
                        var parameter = parameters[parameterIndex];
                        if (!double.IsFinite(parameter))
                            continue;

                        var boundary = Math.Clamp(parameter, distance, lineLength);
                        if (isVisible && boundary - distance > Epsilon)
                        {
                            var dashStart = lineStart + direction * (float)distance;
                            var dashEnd = boundary >= lineLength - Epsilon
                                ? lineEnd
                                : lineStart + direction * (float)boundary;
                            AppendLine(dashStart, dashEnd);
                        }

                        if (isVisible)
                            FlushLinePath();
                        distance = boundary;
                        isVisible = !isVisible;
                    }

                    if (isVisible && lineLength - distance > Epsilon)
                        AppendLine(lineStart + direction * (float)distance, lineEnd);
                    else
                        FlushLinePath();
                }

                FlushLinePath();
            }

            if (styleElements.Length >= 2 && minElementIndex != maxElementIndex)
            {
                var capSegments = new List<Vec3>();
                var capArcs = new List<List<Vec3>>();

                if (styleFlags.HasFlag(ACadSharp.Objects.MLineStyleFlags.DisplayJoints))
                {
                    var jointStart = isClosed ? 0 : 1;
                    var jointEnd = isClosed ? mline.Vertices.Count : mline.Vertices.Count - 1;
                    for (var vertexIndex = jointStart; vertexIndex < jointEnd; vertexIndex++)
                    {
                        capSegments.Add(GetMLineElementPoint(mline, styleElements, vertexIndex, minElementIndex));
                        capSegments.Add(GetMLineElementPoint(mline, styleElements, vertexIndex, maxElementIndex));
                    }
                }

                if (!isClosed)
                {
                    var sortedIndices = Enumerable.Range(0, styleElements.Length)
                        .OrderBy(i => styleElements[i].Offset)
                        .ToArray();

                    if (!mline.Flags.HasFlag(MLineFlags.NoStartCaps))
                    {
                        var startOutDir = -GetMLineSegmentDirection(mline, 0);
                        AppendMLineCap(
                            mline,
                            styleElements,
                            vertexIndex: 0,
                            sortedIndices,
                            startOutDir,
                            styleFlags.HasFlag(ACadSharp.Objects.MLineStyleFlags.StartSquareCap),
                            styleFlags.HasFlag(ACadSharp.Objects.MLineStyleFlags.StartRoundCap),
                            styleFlags.HasFlag(ACadSharp.Objects.MLineStyleFlags.StartInnerArcsCap),
                            capSegments,
                            capArcs);
                    }

                    if (!mline.Flags.HasFlag(MLineFlags.NoEndCaps))
                    {
                        var lastIndex = mline.Vertices.Count - 1;
                        var endOutDir = GetMLineSegmentDirection(mline, lastIndex - 1);
                        AppendMLineCap(
                            mline,
                            styleElements,
                            vertexIndex: lastIndex,
                            sortedIndices,
                            endOutDir,
                            styleFlags.HasFlag(ACadSharp.Objects.MLineStyleFlags.EndSquareCap),
                            styleFlags.HasFlag(ACadSharp.Objects.MLineStyleFlags.EndRoundCap),
                            styleFlags.HasFlag(ACadSharp.Objects.MLineStyleFlags.EndInnerArcsCap),
                            capSegments,
                            capArcs);
                    }
                }

                if (capSegments.Count >= 2)
                    loaded |= GeometryWriter.AddLineSegments(scene, layer, capSegments, sourceEntity, GeometryRenderRole.CurveStroke, context: context);
                foreach (var arcPoints in capArcs)
                    loaded |= GeometryWriter.AddLineStrip(scene, layer, arcPoints, sourceEntity, close: false, context: context, role: GeometryRenderRole.CurveStroke);
            }

            return loaded;
        }

        private static Vec3 GetMLineElementPoint(
            MLine mline,
            ACadSharp.Objects.MLineStyle.Element[] styleElements,
            int vertexIndex,
            int elementIndex)
        {
            var vertex = mline.Vertices[vertexIndex];
            var defaultOffset = styleElements[elementIndex].Offset * mline.ScaleFactor;
            var offset = vertex.Segments.Count > elementIndex && vertex.Segments[elementIndex].Parameters.Count > 0
                ? vertex.Segments[elementIndex].Parameters[0]
                : defaultOffset;
            return DxfCoordinateMap.Map(vertex.Position + vertex.Miter * offset);
        }

        private static Vec3 GetMLineSegmentDirection(MLine mline, int segmentIndex)
        {
            var vertex = mline.Vertices[segmentIndex];
            var direction = DxfCoordinateMap.Map(vertex.Direction);
            if (direction.LengthSquared <= 1e-12f && segmentIndex + 1 < mline.Vertices.Count)
                direction = DxfCoordinateMap.Map(mline.Vertices[segmentIndex + 1].Position - vertex.Position);
            return direction.LengthSquared > 1e-12f ? direction.Normalized() : Vec3.UnitX;
        }

        private static void AppendMLineCap(
            MLine mline,
            ACadSharp.Objects.MLineStyle.Element[] styleElements,
            int vertexIndex,
            int[] sortedIndices,
            Vec3 outDirection,
            bool squareCap,
            bool roundCap,
            bool innerArcsCap,
            List<Vec3> capSegments,
            List<List<Vec3>> capArcs)
        {
            var outerMin = GetMLineElementPoint(mline, styleElements, vertexIndex, sortedIndices[0]);
            var outerMax = GetMLineElementPoint(mline, styleElements, vertexIndex, sortedIndices[^1]);
            if (squareCap)
            {
                capSegments.Add(outerMin);
                capSegments.Add(outerMax);
            }

            if (roundCap)
                capArcs.Add(BuildMLineCapArc(outerMin, outerMax, outDirection));

            if (innerArcsCap)
            {
                for (var pair = 1; pair < sortedIndices.Length - 1 - pair; pair++)
                {
                    var pA = GetMLineElementPoint(mline, styleElements, vertexIndex, sortedIndices[pair]);
                    var pB = GetMLineElementPoint(mline, styleElements, vertexIndex, sortedIndices[sortedIndices.Length - 1 - pair]);
                    capArcs.Add(BuildMLineCapArc(pA, pB, outDirection));
                }
            }
        }

        private static List<Vec3> BuildMLineCapArc(Vec3 start, Vec3 end, Vec3 outDirection)
        {
            const int steps = 16;
            var center = (start + end) * 0.5f;
            var radial = start - center;
            var radius = radial.Length;
            if (radius <= Epsilon || outDirection.LengthSquared <= 1e-12f)
                return [start, end];

            var bulge = outDirection.Normalized() * radius;
            var points = new List<Vec3>(steps + 1);
            for (var step = 0; step <= steps; step++)
            {
                var angle = Math.PI * step / steps;
                points.Add(center + radial * (float)Math.Cos(angle) + bulge * (float)Math.Sin(angle));
            }
            return points;
        }

        private static bool Convert(SceneGraph scene, Polyline2D polyline, LoadContext context)
        {
            var ribbonVertices = WidePolylineGeometry.CreateRibbonVertices(polyline);
            if (polyline.SmoothSurface == SmoothSurfaceType.NoSmooth && WidePolylineGeometry.HasPolylineWidth(ribbonVertices))
                return WidePolylineGeometry.AddWidePolyline(scene, polyline, ribbonVertices, polyline, context);
            return WidePolylineGeometry.AddPolylineGeometry(scene, polyline, polyline, context);
        }

        private static bool Convert(SceneGraph scene, LwPolyline polyline, LoadContext context)
        {
            var ribbonVertices = WidePolylineGeometry.CreateRibbonVertices(polyline);
            if (WidePolylineGeometry.HasPolylineWidth(ribbonVertices))
                return WidePolylineGeometry.AddWidePolyline(scene, polyline, ribbonVertices, polyline, context);
            return WidePolylineGeometry.AddPolylineGeometry(scene, polyline, polyline, context);
        }

        private static bool Convert(SceneGraph scene, Polyline3D polyline, LoadContext context)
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

            var points = vertices.Select(vertex => DxfCoordinateMap.Map(vertex.Location)).ToList();
            return WidePolylineGeometry.AddPathWithOptionalComplexLinetype(
                scene,
                GeometryWriter.GetLayer(scene, polyline.Layer?.Name),
                points,
                polyline,
                XYZ.AxisZ,
                context,
                polyline.IsClosed);
        }

        private static Vec3 ComputeArrowheadSide(Vec3 direction, Vec3 preferredNormal)
        {
            var normal = preferredNormal.LengthSquared > 1e-12f
                ? preferredNormal.Normalized()
                : Vec3.UnitZ;
            var side = Vec3.Cross(direction, normal);
            if (side.LengthSquared <= 1e-12f)
            {
                var fallbackAxis = Math.Abs(direction.Z) < 0.9f ? Vec3.UnitZ : Vec3.UnitX;
                side = Vec3.Cross(direction, fallbackAxis);
            }
            return side.Normalized();
        }

        private static bool IsNonZeroVector(XYZ vector) =>
            vector.X * vector.X + vector.Y * vector.Y + vector.Z * vector.Z > 1e-8;

        private static bool Convert(SceneGraph scene, Leader leader, LoadContext context)
        {
            var layer = GeometryWriter.GetLayer(scene, leader.Layer?.Name);
            var points = leader.Vertices.Select(DxfCoordinateMap.Map).ToList();
            var color = StyleResolver.GetColor(leader.Color, leader.Layer, leader.Transparency);
            var loaded = GeometryWriter.AddLineStrip(scene, layer, points, leader, false, color);
            if (loaded && leader.ArrowHeadEnabled && points.Count >= 2)
            {
                var tip = points[0];
                var basePoint = points[1];
                var direction = tip - basePoint;
                if (direction.LengthSquared > 1e-12f)
                {
                    direction = direction.Normalized();
                    var side = ComputeArrowheadSide(direction, DxfCoordinateMap.Map(leader.Normal));
                    var size = (float)(leader.Style?.ArrowSize ?? 1.0);
                    if (size > 1e-6f)
                        GeometryWriter.AddTriangles(scene, layer, [tip, tip - direction * size + side * size * 0.4f, tip - direction * size - side * size * 0.4f], leader, color, keepFilledInWireframe: true, context: context);
                }
            }

            // AssociatedAnnotation (DXF group 340) normally belongs to the owning BlockRecord and is
            // already converted there. Only convert detached annotations with no owning block.
            if (leader.AssociatedAnnotation != null && leader.AssociatedAnnotation.Owner == null)
                loaded |= DXFLoader.ConvertNestedEntity(scene, leader.AssociatedAnnotation, leader, context);
            return loaded;
        }

        private static bool Convert(SceneGraph scene, MultiLeader multiLeader, LoadContext context)
        {
            var layer = GeometryWriter.GetLayer(scene, multiLeader.Layer?.Name);
            var data = multiLeader.ContextData;
            var color = StyleResolver.GetColor(multiLeader.LineColor.IsByBlock ? multiLeader.Color : multiLeader.LineColor,
                multiLeader.Layer, multiLeader.Transparency);
            var arrowhead = multiLeader.Arrowhead ?? multiLeader.Style?.Arrowhead;
            var drawsDefaultFilledArrowhead = arrowhead == null ||
                string.Equals(arrowhead.Name, "_CLOSED_FILLED", StringComparison.OrdinalIgnoreCase);
            var hasCustomArrowhead = arrowhead != null && !drawsDefaultFilledArrowhead;
            if (hasCustomArrowhead)
                GeometryWriter.AddIssue(context, multiLeader, multiLeader, DxfLoadIssueKind.StyleDegraded,
                    "Custom MULTILEADER arrowhead blocks are not rendered.");

            Vec3 preferredNormal;
            if (multiLeader.ContentType == LeaderContentType.Block && IsNonZeroVector(data.BlockContentNormal))
                preferredNormal = DxfCoordinateMap.Map(data.BlockContentNormal);
            else if (IsNonZeroVector(data.TextNormal))
                preferredNormal = DxfCoordinateMap.Map(data.TextNormal);
            else
            {
                var baseCross = Vec3.Cross(DxfCoordinateMap.Map(data.BaseDirection), DxfCoordinateMap.Map(data.BaseVertical));
                preferredNormal = baseCross.LengthSquared > 1e-12f ? baseCross : Vec3.UnitZ;
            }

            var loaded = false;
            foreach (var root in data.LeaderRoots)
            {
                foreach (var leaderLine in root.Lines)
                {
                    var points = leaderLine.Points.Select(DxfCoordinateMap.Map).ToList();
                    if (points.Count == 0)
                        continue;

                    var connection = DxfCoordinateMap.Map(root.ConnectionPoint);
                    if ((points[^1] - connection).LengthSquared > 1e-12f)
                        points.Add(connection);

                    if (root.LandingDistance > 1e-9 && root.Direction.GetLength() > 1e-9)
                    {
                        var doglegEnd = DxfCoordinateMap.Map(root.ConnectionPoint + root.Direction * root.LandingDistance);
                        if ((points[^1] - doglegEnd).LengthSquared > 1e-12f)
                            points.Add(doglegEnd);
                    }

                    var lineLoaded = GeometryWriter.AddLineStrip(scene, layer, points, multiLeader, false, color);
                    loaded |= lineLoaded;
                    if (lineLoaded && !hasCustomArrowhead && points.Count >= 2)
                    {
                        var tip = points[0];
                        var basePoint = points[1];
                        var direction = tip - basePoint;
                        if (direction.LengthSquared > 1e-12f)
                        {
                            direction = direction.Normalized();
                            var side = ComputeArrowheadSide(direction, preferredNormal);
                            var resolvedSize = leaderLine.ArrowheadSize > 0 ? leaderLine.ArrowheadSize
                                : data.ArrowheadSize > 0 ? data.ArrowheadSize
                                : multiLeader.ArrowheadSize > 0 ? multiLeader.ArrowheadSize
                                : multiLeader.Style?.ArrowheadSize ?? 0.0;
                            var size = (float)resolvedSize;
                            if (size > 1e-6f)
                            {
                                loaded |= GeometryWriter.AddTriangles(
                                    scene,
                                    layer,
                                    [tip, tip - direction * size + side * size * 0.4f, tip - direction * size - side * size * 0.4f],
                                    multiLeader,
                                    color,
                                    keepFilledInWireframe: true,
                                    context: context);
                            }
                        }
                    }
                }
            }

            if (multiLeader.ContentType == LeaderContentType.MText && !string.IsNullOrWhiteSpace(data.TextLabel))
            {
                var radians = data.TextRotation;
                var textColor = multiLeader.PropertyOverrideFlags.HasFlag(MultiLeaderPropertyOverrideFlags.TextColor)
                    ? data.TextColor
                    : multiLeader.Style?.TextColor ?? multiLeader.TextColor;
                if (textColor.IsByBlock)
                    textColor = multiLeader.Color;

                var annotation = new MText(data.TextLabel)
                {
                    InsertPoint = data.TextLocation,
                    AlignmentPoint = new XYZ(Math.Cos(radians), Math.Sin(radians), 0),
                    Height = data.TextHeight > 0 ? data.TextHeight : multiLeader.Style?.TextHeight ?? 1,
                    RectangleWidth = data.BoundaryWidth,
                    AttachmentPoint = data.TextAttachmentPoint switch
                    {
                        TextAttachmentPointType.Center => AttachmentPointType.MiddleCenter,
                        TextAttachmentPointType.Right => AttachmentPointType.MiddleRight,
                        _ => AttachmentPointType.MiddleLeft
                    },
                    Normal = IsNonZeroVector(data.TextNormal) ? data.TextNormal : XYZ.AxisZ,
                    Style = data.TextStyle ?? multiLeader.TextStyle,
                    Color = textColor,
                    Layer = multiLeader.Layer,
                    Transparency = multiLeader.Transparency
                };
                loaded |= DXFLoader.ConvertNestedEntity(scene, annotation, annotation, context);
            }
            else if (multiLeader.ContentType == LeaderContentType.Block)
            {
                var blockRecord = data.BlockContent ?? multiLeader.BlockContent ?? multiLeader.Style?.BlockContent;
                if (blockRecord == null)
                {
                    GeometryWriter.AddIssue(context, multiLeader, multiLeader, DxfLoadIssueKind.StyleDegraded,
                        "MULTILEADER block content definition was unavailable.");
                }
                else
                {
                    var blockNormal = IsNonZeroVector(data.BlockContentNormal) ? data.BlockContentNormal : XYZ.AxisZ;
                    var worldLocation = !data.BlockContentLocation.Equals(XYZ.Zero) || data.ContentBasePoint.Equals(XYZ.Zero)
                        ? data.BlockContentLocation
                        : data.ContentBasePoint;
                    var hasDataScale = IsNonZeroVector(data.BlockContentScale);
                    var rawScale = hasDataScale ? data.BlockContentScale : multiLeader.BlockContentScale;
                    var blockColor = multiLeader.PropertyOverrideFlags.HasFlag(MultiLeaderPropertyOverrideFlags.BlockContentColor)
                        ? data.BlockContentColor
                        : multiLeader.Style?.BlockContentColor ?? multiLeader.BlockContentColor;
                    if (blockColor.IsByBlock)
                        blockColor = multiLeader.Color;

                    var blockInsert = new Insert(blockRecord)
                    {
                        InsertPoint = DxfGeometryTransform.WorldToOcs(worldLocation, blockNormal),
                        Normal = blockNormal,
                        Rotation = Math.Abs(data.BlockContentRotation) > 1e-12
                            ? data.BlockContentRotation
                            : multiLeader.BlockContentRotation,
                        XScale = Math.Abs(rawScale.X) > 1e-12 ? rawScale.X : 1.0,
                        YScale = Math.Abs(rawScale.Y) > 1e-12 ? rawScale.Y : 1.0,
                        ZScale = Math.Abs(rawScale.Z) > 1e-12 ? rawScale.Z : 1.0,
                        Color = blockColor,
                        Layer = multiLeader.Layer,
                        Transparency = multiLeader.Transparency,
                        LineType = multiLeader.LineType,
                        LineWeight = multiLeader.LineWeight
                    };

                    if (multiLeader.BlockAttributes.Count > 0)
                    {
                        var transform = blockInsert.GetTransform();
                        foreach (var blockAttribute in multiLeader.BlockAttributes)
                        {
                            var def = blockAttribute.AttributeDefinition;
                            if (def == null)
                                continue;

                            var attr = new AttributeEntity
                            {
                                Tag = def.Tag,
                                Value = blockAttribute.Text ?? def.Value,
                                InsertPoint = def.InsertPoint,
                                AlignmentPoint = def.AlignmentPoint,
                                Height = def.Height,
                                WidthFactor = def.WidthFactor,
                                ObliqueAngle = def.ObliqueAngle,
                                Rotation = def.Rotation,
                                HorizontalAlignment = def.HorizontalAlignment,
                                VerticalAlignment = def.VerticalAlignment,
                                Mirror = def.Mirror,
                                Normal = def.Normal,
                                Style = def.Style,
                                Color = def.Color,
                                Layer = def.Layer,
                                LineType = def.LineType,
                                LineWeight = def.LineWeight,
                                Transparency = def.Transparency,
                                Flags = def.Flags
                            };
                            attr.ApplyTransform(transform);
                            blockInsert.Attributes.Add(attr);
                        }
                    }

                    loaded |= DXFLoader.ConvertNestedEntity(scene, blockInsert, multiLeader, context);
                }
            }

            return loaded;
        }

        private static bool NearlySame(Vec3 a, Vec3 b) =>
            Math.Abs(a.X - b.X) <= 1e-5 && Math.Abs(a.Y - b.Y) <= 1e-5 && Math.Abs(a.Z - b.Z) <= 1e-5;
    }
}
