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
using ACadSharp.XData;
using CSMath;
using GpuVector3 = OpenTK.Mathematics.Vector3;
using CadViewer3D.Mathematics;
using GeometryEdgePolicy = CadViewer3D.Scene.GeometryEdgePolicy;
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
        private const int MaxHatchPatternSegments = 1024;

        private static bool AddEntity(SceneGraph scene, Hatch hatch, LoadContext context)
        {
            // FILLMODE controls all HATCH fill geometry, including solid fills and pattern strokes.
            // Boundary paths clip the HATCH; they are not independent visible edges.
            if (!scene.FillMode)
                return true;

            var contours = new List<List<PointF>>();
            var hasOutermostLoops = hatch.Paths.Any(path => path.Flags.HasFlag(BoundaryPathFlags.Outermost));
            foreach (var boundary in hatch.Paths)
            {
                // Textbox paths describe the associated text extent, not additional hatch fill.
                if (boundary.Flags.HasFlag(BoundaryPathFlags.Textbox))
                    continue;
                // DXF Outermost loops bound a single filled region; deeper derived loops are not holes in that region.
                if (hasOutermostLoops &&
                    !boundary.Flags.HasFlag(BoundaryPathFlags.External) &&
                    !boundary.Flags.HasFlag(BoundaryPathFlags.Outermost))
                    continue;

                // Edges are the serialized HATCH boundary; associated source entities are optional.
                var points = boundary.Edges.Any(edge => edge is Hatch.BoundaryPath.Spline)
                    ? GetBoundaryEdgePoints(boundary)
                    : boundary.GetPoints(Precision)
                        .Select(point => new XY(point.X, point.Y))
                        .ToList();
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

            var gradient = hatch.GradientColor;
            var isGradient = gradient is { Enabled: true };
            var gradientTextureIndex = -1;
            uint? gradientFallbackColor = null;
            if (isGradient)
            {
                var name = string.IsNullOrWhiteSpace(gradient.Name) ? "(unnamed)" : gradient.Name;
                if (TryGetHatchGradientTexture(scene, context, gradient, out gradientTextureIndex, out var unsupported))
                {
                    if (Math.Abs(gradient.Shift) > Epsilon)
                    {
                        AddIssue(context, hatch, hatch, DxfLoadIssueKind.StyleDegraded,
                            $"HATCH gradient '{name}' used the configured shift formula; its placement has not been verified against AutoCAD.");
                    }
                }
                else
                {
                    var alpha = GetAlpha(hatch.Layer, hatch.Transparency);
                    gradientFallbackColor = gradient.Colors.Count > 0
                        ? Common.PackUnorm4x8(
                            gradient.Colors[0].Color.R,
                            gradient.Colors[0].Color.G,
                            gradient.Colors[0].Color.B,
                            alpha)
                        : null;
                    AddIssue(context, hatch, hatch, DxfLoadIssueKind.StyleDegraded,
                        $"HATCH gradient '{name}' was rendered with a solid color because {unsupported}.");
                }
            }

            var layer = GetLayer(scene, hatch.Layer?.Name);
            if (hatch.IsSolid || isGradient)
            {
                var solidContours = contours;
                LibTessDotNet.WindingRule windingRule;
                if (hatch.Style == HatchStyleType.Outer)
                {
                    // Outer fills only the first region inside each external contour. Keep its
                    // immediate island boundary, but discard any deeper nested boundaries.
                    solidContours = SelectOutermostAreaContours(contours);
                    windingRule = LibTessDotNet.WindingRule.EvenOdd;
                }
                else if (hatch.Style == HatchStyleType.Ignore)
                    windingRule = LibTessDotNet.WindingRule.AbsGeqTwo;
                else
                    windingRule = LibTessDotNet.WindingRule.EvenOdd;
                Common.Triangulate(solidContours, windingRule, out var tessellated);
                var triangles = tessellated.Chunk(2)
                    .Select(pair => Map(new XY(pair[0], pair[1]), hatch.Normal, hatch.Elevation))
                    .ToList();
                AddTriangles(
                    scene,
                    layer,
                    triangles,
                    hatch,
                    color: gradientTextureIndex >= 0
                        ? Common.PackUnorm4x8(255, 255, 255, GetAlpha(hatch.Layer, hatch.Transparency))
                        : gradientFallbackColor,
                    keepFilledInWireframe: true,
                    context: context,
                    textureIndex: gradientTextureIndex,
                    textureBounds: gradientTextureIndex >= 0 ? BoundsOf(triangles) : null,
                    useHatchGradientUv: gradientTextureIndex >= 0,
                    generateMeshEdges: false);
            }

            if (!hatch.IsSolid && !isGradient)
            {
                var definitions = ResolveHatchPatternLines(hatch, context, out var definitionIssue);
                // Boundary paths only clip pattern strokes; an empty hatch pattern must not show as an outline.
                var lineCount = AddHatchPatternLines(scene, layer, hatch, contours, definitions, out var truncated, out var unsupported);

                var reasons = new List<string>();
                if (definitionIssue != null)
                    reasons.Add(definitionIssue);
                if (unsupported)
                    reasons.Add("some line definitions could not be interpreted");
                if (truncated)
                    reasons.Add($"generation reached the {MaxHatchPatternSegments}-segment limit");
                if (lineCount == 0)
                    reasons.Add("no pattern geometry was generated");
                if (reasons.Count > 0)
                {
                    var patternName = string.IsNullOrWhiteSpace(hatch.Pattern?.Name) ? "(unnamed)" : hatch.Pattern.Name;
                    AddIssue(context, hatch, hatch, DxfLoadIssueKind.StyleDegraded,
                        $"HATCH pattern '{patternName}' was degraded: {string.Join("; ", reasons)}.");
                }
            }
            return true;
        }

        private static int AddHatchPatternLines(
            SceneGraph scene,
            ViewerLayer layer,
            Hatch hatch,
            List<List<PointF>> contours,
            IReadOnlyList<HatchPattern.Line> definitions,
            out bool truncated,
            out bool unsupported)
        {
            truncated = false;
            unsupported = false;
            if (definitions.Count == 0)
                return 0;

            var patternOrigin = GetHatchPatternOrigin(hatch);
            if (!double.IsFinite(patternOrigin.X) || !double.IsFinite(patternOrigin.Y))
            {
                unsupported = true;
                return 0;
            }

            if (!double.IsFinite(hatch.PatternScale) || Math.Abs(hatch.PatternScale) <= Epsilon ||
                !double.IsFinite(hatch.PatternAngle))
            {
                unsupported = true;
                return 0;
            }

            var minX = contours.SelectMany(c => c).Min(p => p.X);
            var maxX = contours.SelectMany(c => c).Max(p => p.X);
            var minY = contours.SelectMany(c => c).Min(p => p.Y);
            var maxY = contours.SelectMany(c => c).Max(p => p.Y);
            var lineSegments = new List<(PointF Start, PointF End)>();
            var dots = new List<PointF>();
            var count = 0;
            var inspectedLines = 0;

            foreach (var definition in definitions)
            {
                if (truncated)
                    break;

                if (!double.IsFinite(definition.Angle) ||
                    !double.IsFinite(definition.BasePoint.X) || !double.IsFinite(definition.BasePoint.Y) ||
                    !double.IsFinite(definition.Offset.X) || !double.IsFinite(definition.Offset.Y))
                {
                    unsupported = true;
                    continue;
                }

                // Embedded DXF lines and resolved PAT templates both provide final OCS values.
                var lineAngle = definition.Angle;
                if (!double.IsFinite(lineAngle))
                {
                    unsupported = true;
                    continue;
                }
                var direction = new PointF((float)Math.Cos(lineAngle), (float)Math.Sin(lineAngle));
                var normal = new PointF(-direction.Y, direction.X);
                var offsetX = definition.Offset.X;
                var offsetY = definition.Offset.Y;
                var normalStep = offsetX * normal.X + offsetY * normal.Y;
                var alongStep = offsetX * direction.X + offsetY * direction.Y;
                if (!double.IsFinite(normalStep) || Math.Abs(normalStep) <= Epsilon)
                {
                    unsupported = true;
                    continue;
                }

                var anchorX = patternOrigin.X + definition.BasePoint.X;
                var anchorY = patternOrigin.Y + definition.BasePoint.Y;
                if (!double.IsFinite(anchorX) || !double.IsFinite(anchorY) ||
                    Math.Abs(anchorX) > float.MaxValue || Math.Abs(anchorY) > float.MaxValue)
                {
                    unsupported = true;
                    continue;
                }
                var anchor = new PointF((float)anchorX, (float)anchorY);
                var minOffset = float.PositiveInfinity;
                var maxOffset = float.NegativeInfinity;
                foreach (var corner in new[] { new PointF(minX, minY), new PointF(minX, maxY), new PointF(maxX, minY), new PointF(maxX, maxY) })
                {
                    var projection = (corner.X - anchor.X) * normal.X + (corner.Y - anchor.Y) * normal.Y;
                    minOffset = Math.Min(minOffset, projection);
                    maxOffset = Math.Max(maxOffset, projection);
                }

                var firstLine = Math.Ceiling(Math.Min(minOffset / normalStep, maxOffset / normalStep));
                var lastLine = Math.Floor(Math.Max(minOffset / normalStep, maxOffset / normalStep));
                if (!double.IsFinite(firstLine) || !double.IsFinite(lastLine) ||
                    Math.Abs(firstLine) > 9_000_000_000_000_000d || Math.Abs(lastLine) > 9_000_000_000_000_000d)
                {
                    unsupported = true;
                    continue;
                }

                var dashPattern = definition.DashLengths ?? [];
                var scaledDashPattern = new double[dashPattern.Count];
                var dashPeriod = 0.0;
                var hasVisibleDash = false;
                var invalidDashPattern = false;
                for (var i = 0; i < dashPattern.Count; i++)
                {
                    var value = dashPattern[i];
                    if (!double.IsFinite(value))
                    {
                        invalidDashPattern = true;
                        break;
                    }
                    scaledDashPattern[i] = value;
                    if (Math.Abs(value) > Epsilon)
                        dashPeriod += Math.Abs(value);
                    if (value > Epsilon || Math.Abs(value) <= Epsilon)
                        hasVisibleDash = true;
                }
                if (invalidDashPattern || dashPattern.Count > 0 &&
                    (!double.IsFinite(dashPeriod) || dashPeriod <= Epsilon || !hasVisibleDash))
                {
                    unsupported = true;
                    continue;
                }

                var lineIndex = (long)firstLine;
                var lastLineIndex = (long)lastLine;
                for (; lineIndex <= lastLineIndex; lineIndex++)
                {
                    if (inspectedLines >= MaxHatchPatternSegments)
                    {
                        truncated = true;
                        break;
                    }
                    inspectedLines++;

                    var acrossStep = normalStep * lineIndex;
                    if (!double.IsFinite(alongStep) || !double.IsFinite(acrossStep))
                    {
                        unsupported = true;
                        break;
                    }
                    var lineOrigin = new PointF(
                        (float)(anchor.X + direction.X * alongStep * lineIndex + normal.X * acrossStep),
                        (float)(anchor.Y + direction.Y * alongStep * lineIndex + normal.Y * acrossStep));
                    if (!float.IsFinite(lineOrigin.X) || !float.IsFinite(lineOrigin.Y))
                    {
                        unsupported = true;
                        break;
                    }
                    foreach (var (start, end) in ClipLineToContours(lineOrigin, direction, contours, hatch.Style))
                    {
                        if (dashPattern.Count == 0)
                        {
                            if (!TryAddHatchPatternSegment(start, end, lineSegments, ref count))
                            {
                                truncated = true;
                                break;
                            }
                            continue;
                        }

                        var startParameter = (start.X - lineOrigin.X) * direction.X + (start.Y - lineOrigin.Y) * direction.Y;
                        var endParameter = (end.X - lineOrigin.X) * direction.X + (end.Y - lineOrigin.Y) * direction.Y;
                        if (!AddDashedHatchPatternInterval(
                                lineOrigin,
                                direction,
                                startParameter,
                                endParameter,
                                scaledDashPattern,
                                dashPeriod,
                                lineSegments,
                                dots,
                                ref count,
                                out var invalidInterval))
                        {
                            truncated = true;
                            break;
                        }
                        unsupported |= invalidInterval;
                    }
                    if (truncated || lineIndex == long.MaxValue)
                        break;
                }
            }

            if (lineSegments.Count > 0)
            {
                var mesh = BeginMesh(scene, layer, hatch, PrimitiveType.Lines);
                foreach (var (start, end) in lineSegments)
                {
                    scene.Vertices.Add(new ViewerVertex(Map(new XY(start.X, start.Y), hatch.Normal, hatch.Elevation)));
                    scene.Vertices.Add(new ViewerVertex(Map(new XY(end.X, end.Y), hatch.Normal, hatch.Elevation)));
                }
                mesh.vertexCount = (uint)(lineSegments.Count * 2);
                mesh.RenderState.AssignedLineType = CadViewer3D.Mathematics.LineType.Continuous;
            }

            if (dots.Count > 0)
            {
                var mesh = BeginMesh(scene, layer, hatch, PrimitiveType.Points);
                foreach (var point in dots)
                    scene.Vertices.Add(new ViewerVertex(Map(new XY(point.X, point.Y), hatch.Normal, hatch.Elevation)));
                mesh.vertexCount = (uint)dots.Count;
                mesh.RenderState.AssignedLineType = CadViewer3D.Mathematics.LineType.Continuous;
            }

            return count;
        }

        private static XY GetHatchPatternOrigin(Hatch hatch)
        {
            // DXF stores the pattern origin in ACAD XData rather than the HATCH pattern definition.
            if (!hatch.ExtendedData.TryGet("ACAD", out var data))
                return XY.Zero;

            var coordinate = data.Records.OfType<ExtendedDataCoordinate>().FirstOrDefault();
            return coordinate == null ? XY.Zero : new XY(coordinate.Value.X, coordinate.Value.Y);
        }

        private static bool TryAddHatchPatternSegment(
            PointF start,
            PointF end,
            List<(PointF Start, PointF End)> output,
            ref int count)
        {
            if (count >= MaxHatchPatternSegments)
                return false;
            var dx = start.X - end.X;
            var dy = start.Y - end.Y;
            if (dx * dx + dy * dy <= Epsilon * Epsilon)
                return true;
            output.Add((start, end));
            count++;
            return true;
        }

        private static bool AddDashedHatchPatternInterval(
            PointF lineOrigin,
            PointF direction,
            double start,
            double end,
            IReadOnlyList<double> dashPattern,
            double period,
            List<(PointF Start, PointF End)> lineSegments,
            List<PointF> dots,
            ref int count,
            out bool unsupported)
        {
            unsupported = false;
            var cycleStart = Math.Floor(start / period) * period;
            if (!double.IsFinite(cycleStart) || Math.Abs(cycleStart) > 9_000_000_000_000_000d)
            {
                unsupported = true;
                return true;
            }

            while (cycleStart <= end + Epsilon)
            {
                var cursor = cycleStart;
                foreach (var dash in dashPattern)
                {
                    var length = Math.Abs(dash);
                    if (length <= Epsilon)
                    {
                        if (cursor >= start - Epsilon && cursor <= end + Epsilon)
                        {
                            if (count >= MaxHatchPatternSegments)
                                return false;
                            dots.Add(new PointF(
                                (float)(lineOrigin.X + direction.X * cursor),
                                (float)(lineOrigin.Y + direction.Y * cursor)));
                            count++;
                        }
                        continue;
                    }

                    var next = cursor + length;
                    if (dash > Epsilon)
                    {
                        var clippedStart = Math.Max(cursor, start);
                        var clippedEnd = Math.Min(next, end);
                        if (clippedEnd - clippedStart > Epsilon)
                        {
                            if (count >= MaxHatchPatternSegments)
                                return false;
                            lineSegments.Add((
                                new PointF((float)(lineOrigin.X + direction.X * clippedStart), (float)(lineOrigin.Y + direction.Y * clippedStart)),
                                new PointF((float)(lineOrigin.X + direction.X * clippedEnd), (float)(lineOrigin.Y + direction.Y * clippedEnd))));
                            count++;
                        }
                    }
                    cursor = next;
                }

                var nextCycle = cycleStart + period;
                if (nextCycle <= cycleStart)
                {
                    unsupported = true;
                    return true;
                }
                cycleStart = nextCycle;
            }

            return true;
        }

        private static IEnumerable<(PointF Start, PointF End)> ClipLineToContours(
            PointF origin,
            PointF direction,
            IReadOnlyList<List<PointF>> contours,
            HatchStyleType style)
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
                if (!IsInsideContours(middle, contours, style))
                    continue;
                yield return (
                    new PointF((float)(origin.X + startT * direction.X), (float)(origin.Y + startT * direction.Y)),
                    new PointF((float)(origin.X + endT * direction.X), (float)(origin.Y + endT * direction.Y)));
            }
        }

        private static bool IsInsideContours(PointF point, IReadOnlyList<List<PointF>> contours, HatchStyleType style)
        {
            var containingContours = 0;
            foreach (var contour in contours)
            {
                if (IsInsideContour(point, contour))
                    containingContours++;
            }
            return style switch
            {
                HatchStyleType.Outer => containingContours == 1,
                HatchStyleType.Ignore => containingContours > 0,
                _ => containingContours % 2 == 1,
            };
        }

        private static List<List<PointF>> SelectOutermostAreaContours(IReadOnlyList<List<PointF>> contours)
        {
            var result = new List<List<PointF>>();
            for (var index = 0; index < contours.Count; index++)
            {
                var contour = contours[index];
                if (contour.Count < 3)
                    continue;

                // HATCH boundary loops are nested without crossing. A vertex of this loop lies
                // inside each enclosing loop and on none of its own nested loops, so it reveals
                // the loop's containment depth without depending on its winding direction.
                var depth = 0;
                var probe = contour[0];
                for (var otherIndex = 0; otherIndex < contours.Count; otherIndex++)
                {
                    if (otherIndex != index && IsInsideContour(probe, contours[otherIndex]))
                        depth++;
                }

                if (depth <= 1)
                    result.Add(contour);
            }

            return result;
        }

        private static bool IsInsideContour(PointF point, IReadOnlyList<PointF> contour)
        {
            var inside = false;
            for (int i = 0, j = contour.Count - 1; i < contour.Count; j = i++)
            {
                var a = contour[i];
                var b = contour[j];
                if ((a.Y > point.Y) != (b.Y > point.Y) &&
                    point.X < (b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X)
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

        private static void AppendBoundaryEdge(List<XY> points, Hatch.BoundaryPath.Edge edge)
        {
            switch (edge)
            {
                case Hatch.BoundaryPath.Line line:
                    AppendPoint(points, line.Start);
                    AppendPoint(points, line.End);
                    break;
                case Hatch.BoundaryPath.Arc arc:
                    // Clockwise HATCH arcs encode their angles on the mirrored side of the axis.
                    // Reflect both angles as well as reversing the sweep so their endpoints join adjacent edges.
                    var startAngle = Common.Rad2Deg(arc.CounterClockWise ? arc.StartAngle : -arc.StartAngle);
                    var endAngle = Common.Rad2Deg(arc.CounterClockWise ? arc.EndAngle : -arc.EndAngle);
                    AppendArc(points, new XY(arc.Center.X, arc.Center.Y), arc.Radius, startAngle, endAngle, arc.CounterClockWise);
                    break;
                case Hatch.BoundaryPath.Ellipse ellipse:
                    AppendEllipse(
                        points,
                        new XY(ellipse.Center.X, ellipse.Center.Y),
                        new XY(ellipse.MajorAxisEndPoint.X, ellipse.MajorAxisEndPoint.Y),
                        ellipse.RadiusRatio,
                        Common.Rad2Deg(ellipse.StartAngle),
                        Common.Rad2Deg(ellipse.EndAngle),
                        ellipse.CounterClockWise);
                    break;
                case Hatch.BoundaryPath.Polyline polyline:
                    if (polyline.ToEntity() is Polyline2D hatchPolyline)
                        foreach (var point in hatchPolyline.GetPoints<XY>(Precision))
                            AppendPoint(points, point);
                    break;
                case Hatch.BoundaryPath.Spline spline:
                    foreach (var point in GetSplinePoints(spline))
                        AppendPoint(points, new XY(point.X, point.Y));
                    break;
            }
        }

        private static List<XY> GetBoundaryEdgePoints(Hatch.BoundaryPath boundary)
        {
            var points = new List<XY>();
            foreach (var edge in boundary.Edges)
                AppendBoundaryEdge(points, edge);
            return points;
        }

        private static void AppendBoundaryEntity(List<XY> points, Entity entity)
        {
            switch (entity)
            {
                case Line line:
                    AppendPoint(points, new XY(line.StartPoint.X, line.StartPoint.Y));
                    AppendPoint(points, new XY(line.EndPoint.X, line.EndPoint.Y));
                    break;
                case Arc arc:
                    AppendArc(
                        points,
                        new XY(arc.Center.X, arc.Center.Y),
                        arc.Radius,
                        Common.Rad2Deg(arc.StartAngle),
                        Common.Rad2Deg(arc.EndAngle),
                        true);
                    break;
                case Circle circle:
                    AppendArc(points, new XY(circle.Center.X, circle.Center.Y), circle.Radius, 0, 360, true);
                    break;
                case Ellipse ellipse:
                    foreach (var point in ellipse.PolygonalVertexes(Precision))
                        AppendPoint(points, new XY(point.X, point.Y));
                    break;
                case Polyline2D polyline:
                    foreach (var point in polyline.GetPoints<XY>(Precision))
                        AppendPoint(points, point);
                    break;
                case LwPolyline polyline:
                    foreach (var point in polyline.GetPoints<XY>(Precision))
                        AppendPoint(points, point);
                    break;
                case Spline spline:
                    foreach (var point in GetSplinePoints(spline))
                        AppendPoint(points, new XY(point.X, point.Y));
                    break;
            }
        }

        private static void AppendArc(
            List<XY> points,
            XY center,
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
                AppendPoint(points, new XY(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle)));
            }
        }

        private static void AppendEllipse(
            List<XY> points,
            XY center,
            XY majorAxis,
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
            var minorAxis = new XY(-majorAxis.Y * minorRatio, majorAxis.X * minorRatio);
            var count = Math.Max(4, (int)Math.Ceiling(Math.Abs(delta) / (Math.PI * 2) * Precision));
            for (var i = 0; i <= count; i++)
            {
                var angle = start + delta * i / count;
                AppendPoint(points, new XY(
                    center.X + majorAxis.X * Math.Cos(angle) + minorAxis.X * Math.Sin(angle),
                    center.Y + majorAxis.Y * Math.Cos(angle) + minorAxis.Y * Math.Sin(angle)));
            }
        }

        private static void AppendPoint(List<XY> points, XY point)
        {
            if (points.Count == 0 || Math.Abs(points[^1].X - point.X) > Epsilon || Math.Abs(points[^1].Y - point.Y) > Epsilon)
                points.Add(point);
        }

        private static void RemoveAdjacentDuplicates(List<XY> points)
        {
            for (var i = points.Count - 1; i > 0; i--)
            {
                if (Math.Abs(points[i - 1].X - points[i].X) <= Epsilon && Math.Abs(points[i - 1].Y - points[i].Y) <= Epsilon)
                    points.RemoveAt(i);
            }
            if (points.Count > 1 && Math.Abs(points[0].X - points[^1].X) <= Epsilon && Math.Abs(points[0].Y - points[^1].Y) <= Epsilon)
                points.RemoveAt(points.Count - 1);
        }


        private static bool AddEntity(SceneGraph scene, RasterImage image, LoadContext context)
        {
            var resourcePath = image.Definition == null ? null : ResolvePath(context.BaseDirectory, image.Definition.FileName);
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
                AddIssue(context, image, image, DxfLoadIssueKind.MissingExternalResource, $"Image resource '{image.Definition?.FileName}' was not found.");
            }

            var layer = GetLayer(scene, image.Layer?.Name);
            var width = image.Size.X > 0 ? image.Size.X : image.Definition?.Size.X ?? 1;
            var height = image.Size.Y > 0 ? image.Size.Y : image.Definition?.Size.Y ?? 1;
            var definitionWidth = Math.Max(1, image.Definition?.Size.X ?? (int)width);
            var definitionHeight = Math.Max(1, image.Definition?.Size.Y ?? (int)height);
            var textureIndex = -1;
            if (texture != null)
            {
                textureIndex = scene.ImageTextures.Count;
                scene.ImageTextures.Add(texture);
            }

            var uvTriangles = new List<(GpuVector3 Position, OpenTK.Mathematics.Vector2 Uv)>();
            var clipBoundary = image.ClippingState ? image.ClipBoundaryVertices : null;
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
            mesh.RenderState.TextureIndex = textureIndex;
            mesh.RenderState.EdgePolicy = GeometryEdgePolicy.Suppress;
            foreach (var (position, uv) in uvTriangles)
                scene.Vertices.Add(new ViewerVertex(position, OpenTK.Mathematics.Vector3.UnitZ, uv));
            mesh.vertexCount = (uint)uvTriangles.Count;
            if (textureIndex < 0)
                AddIssue(context, image, image, DxfLoadIssueKind.StyleDegraded, "Image placement was rendered as a footprint because its raster resource could not be loaded.");
            return true;
        }

        private static GpuVector3 ImagePosition(RasterImage image, double width, double height, float u, float v)
        {
            return Map(new XYZ(
                image.InsertPoint.X + image.UVector.X * width * u + image.VVector.X * height * v,
                image.InsertPoint.Y + image.UVector.Y * width * u + image.VVector.Y * height * v,
                image.InsertPoint.Z + image.UVector.Z * width * u + image.VVector.Z * height * v));
        }

        private static ViewerImageTexture LoadImageTexture(string path, RasterImage image)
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

        private static bool AddEntity(SceneGraph scene, PdfUnderlay underlay, LoadContext context)
        {
            var resourcePath = underlay.Definition == null ? null : ResolvePath(context.BaseDirectory, underlay.Definition.File);
            if (string.IsNullOrWhiteSpace(resourcePath) || !File.Exists(resourcePath))
                AddIssue(context, underlay, underlay, DxfLoadIssueKind.MissingExternalResource, $"Underlay resource '{underlay.Definition?.File}' was not found.");

            var local = underlay.ClipBoundaryVertices;
            if (local == null || local.Count < 2)
            {
                AddIssue(context, underlay, underlay, DxfLoadIssueKind.StyleDegraded,
                    "PDF underlay has no explicit clip boundary; placeholder geometry was omitted.");
                return false;
            }

            AddIssue(context, underlay, underlay, DxfLoadIssueKind.StyleDegraded,
                "PDF underlay content is not rendered; its explicit clip boundary is shown.");
            if (local.Count == 2)
            {
                var lowerLeft = local[0];
                var upperRight = local[1];
                local =
                [
                    lowerLeft,
                    new XY(upperRight.X, lowerLeft.Y),
                    upperRight,
                    new XY(lowerLeft.X, upperRight.Y)
                ];
            }

            var points = local.Select(point => Map(AddPlanarOffsetToWorld(
                underlay.InsertPoint,
                point.X * underlay.XScale,
                point.Y * underlay.YScale,
                underlay.Rotation,
                underlay.Normal))).ToList();
            return AddLineStrip(scene, GetLayer(scene, underlay.Layer?.Name), points, underlay, true);
        }


    }
}
