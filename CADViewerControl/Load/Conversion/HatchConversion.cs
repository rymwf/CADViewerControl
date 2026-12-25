// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Extensions;
using ACadSharp.Objects;
using ACadSharp.Tables;
using ACadSharp.XData;
using CSMath;
using CadViewer3D.Mathematics;
using CadViewer3D.Scene;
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
    internal static class HatchConversion
    {
        private const double Epsilon = 1e-8;
        internal const int DefaultMaxHatchPatternSegments = 100_000;
        internal const int MinHatchPatternSegments = 100;
        internal const int MaxAllowedHatchPatternSegments = 10_000_000;

        internal static int ValidateMaxHatchPatternSegments(int value, string paramName = "maxHatchPatternSegments")
        {
            if (value < MinHatchPatternSegments || value > MaxAllowedHatchPatternSegments)
            {
                throw new ArgumentOutOfRangeException(
                    paramName,
                    value,
                    $"MaxHatchPatternSegments must be between {MinHatchPatternSegments} and {MaxAllowedHatchPatternSegments}.");
            }
            return value;
        }
        private const int HatchGradientTextureSize = 256;

        /// <summary>
        /// Hydrates DXF group code 75 (<see cref="Hatch.Style"/>) from text DXF files.
        /// ACadSharp discards group 75 on read, leaving every loaded hatch at <see cref="HatchStyleType.Normal"/>.
        /// Binary DXF is left on the existing ACadSharp load path.
        /// </summary>
        internal static void ApplyRawHatchStyles(
            CadDocument document,
            string file,
            CancellationToken cancellationToken)
        {
            using var stream = File.OpenRead(file);
            var signature = Encoding.ASCII.GetBytes("AutoCAD Binary DXF\r\n\x1A\0");
            var header = new byte[signature.Length];
            var headerLength = 0;
            while (headerLength < header.Length)
            {
                var read = stream.Read(header, headerLength, header.Length - headerLength);
                if (read == 0)
                    break;
                headerLength += read;
            }

            if (headerLength == signature.Length &&
                Encoding.ASCII.GetString(header) == "AutoCAD Binary DXF\r\n\x1A\0")
            {
                return;
            }

            stream.Position = 0;
            using var reader = new StreamReader(stream);
            var section = string.Empty;
            var expectingSectionName = false;
            var inHatch = false;
            var inHatchSubclass = false;
            var insideAppGroup = false;
            ulong? handle = null;
            HatchStyleType? style = null;

            void FlushHatch()
            {
                if (inHatch && handle.HasValue && style.HasValue &&
                    document.TryGetCadObject<Hatch>(handle.Value, out var hatch))
                {
                    hatch.Style = style.Value;
                }

                inHatch = false;
                inHatchSubclass = false;
                insideAppGroup = false;
                handle = null;
                style = null;
            }

            while (reader.ReadLine() is { } codeLine)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var valueLine = reader.ReadLine();
                if (valueLine is null ||
                    !int.TryParse(codeLine.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var groupCode))
                {
                    break;
                }

                var value = valueLine.Trim();
                if (groupCode == 0)
                {
                    FlushHatch();
                    if (value.Equals("SECTION", StringComparison.OrdinalIgnoreCase))
                    {
                        expectingSectionName = true;
                    }
                    else if (value.Equals("ENDSEC", StringComparison.OrdinalIgnoreCase))
                    {
                        section = string.Empty;
                        expectingSectionName = false;
                    }
                    else
                    {
                        expectingSectionName = false;
                        var relevantSection = section.Equals("ENTITIES", StringComparison.OrdinalIgnoreCase) ||
                                              section.Equals("BLOCKS", StringComparison.OrdinalIgnoreCase);
                        inHatch = relevantSection && value.Equals("HATCH", StringComparison.OrdinalIgnoreCase);
                    }

                    continue;
                }

                if (expectingSectionName && groupCode == 2)
                {
                    section = value;
                    expectingSectionName = false;
                    continue;
                }

                if (!inHatch)
                    continue;

                if (groupCode == 102)
                {
                    if (value.StartsWith("{", StringComparison.Ordinal))
                        insideAppGroup = true;
                    else if (value == "}")
                        insideAppGroup = false;
                }
                else if (groupCode == 5 && !insideAppGroup)
                {
                    if (ulong.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var parsedHandle))
                        handle = parsedHandle;
                }
                else if (groupCode == 100 && !insideAppGroup)
                {
                    inHatchSubclass = value.Equals("AcDbHatch", StringComparison.OrdinalIgnoreCase);
                }
                else if (groupCode == 75 && inHatchSubclass && !insideAppGroup)
                {
                    if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var styleCode) &&
                        styleCode is 0 or 1 or 2)
                    {
                        style = (HatchStyleType)styleCode;
                    }
                }
            }

            FlushHatch();
        }

        internal static bool Convert(SceneGraph scene, Hatch hatch, LoadContext context)
        {
            // FILLMODE controls all HATCH fill geometry, including solid fills and pattern strokes.
            // Boundary paths clip the HATCH; they are not independent visible edges.
            if (!scene.FillMode)
                return true;

            var contours = new List<List<PointF>>();
            var textBoxContours = new List<List<PointF>>();
            var hasOutermostLoops = hatch.Paths.Any(path =>
                !path.Flags.HasFlag(BoundaryPathFlags.Textbox) &&
                path.Flags.HasFlag(BoundaryPathFlags.Outermost));
            foreach (var boundary in hatch.Paths)
            {
                var isAssociatedTextBox = boundary.Flags.HasFlag(BoundaryPathFlags.Textbox) &&
                                          boundary.Entities.Any(entity => entity is MText or TextEntity);
                // A Textbox loop is parity geometry associated with its annotation. It cuts
                // existing hatch fill, then creates an island when it lies inside a hatch hole.
                if (boundary.Flags.HasFlag(BoundaryPathFlags.Textbox) && !isAssociatedTextBox)
                    continue;
                // DXF Outermost loops bound a single filled region for HatchStyleType.Outer only.
                // AutoCAD also sets Outermost (16) on depth-1 islands in Normal (odd-parity) hatches.
                if (!isAssociatedTextBox && hatch.Style == HatchStyleType.Outer && hasOutermostLoops &&
                    !boundary.Flags.HasFlag(BoundaryPathFlags.External) &&
                    !boundary.Flags.HasFlag(BoundaryPathFlags.Outermost))
                    continue;

                // Edges are the serialized HATCH boundary; prefer direct edge sampling so CW
                // circular/elliptic arcs preserve their true direction instead of reversing.
                var points = boundary.Edges.Count > 0
                    ? GetBoundaryEdgePoints(boundary)
                    : boundary.GetPoints(DxfLoadTessellation.Precision)
                        .Select(point => new XY(point.X, point.Y))
                        .ToList();
                if (points.Count == 0)
                {
                    foreach (var entity in boundary.Entities)
                        AppendBoundaryEntity(points, entity, hatch.Normal);
                }
                RemoveAdjacentDuplicates(points);
                if (points.Count >= 3)
                {
                    var contour = points.Select(p => new PointF((float)p.X, (float)p.Y)).ToList();
                    contours.Add(contour);
                    if (isAssociatedTextBox)
                        textBoxContours.Add(contour);
                }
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
                if (!HatchConversion.TryGetHatchGradientTexture(scene, context, gradient, out gradientTextureIndex, out var unsupported, hatch.Layer))
                {
                    var alpha = StyleResolver.GetAlpha(hatch.Layer, hatch.Transparency);
                    if (gradient.Colors.Count > 0)
                    {
                        var fallbackRgb = ResolveGradientStopColor(gradient.Colors[0].Color, hatch.Layer);
                        gradientFallbackColor = Common.PackUnorm4x8(fallbackRgb.R, fallbackRgb.G, fallbackRgb.B, alpha);
                    }
                    GeometryWriter.AddIssue(context, hatch, hatch, DxfLoadIssueKind.StyleDegraded,
                        $"HATCH gradient '{name}' was rendered with a solid color because {unsupported}.");
                }
            }
            var layer = GeometryWriter.GetLayer(scene, hatch.Layer?.Name);
            if (hatch.IsSolid || isGradient)
            {
                var solidContours = contours;
                LibTessDotNet.WindingRule windingRule;
                if (hatch.Style == HatchStyleType.Outer)
                {
                    // Outer fills only the first region inside each external contour. Keep its
                    // immediate island boundary, but discard any deeper nested boundaries.
                    // Associated text boxes remain parity loops over the selected hatch region.
                    solidContours = SelectOutermostAreaContours(
                        contours.Where(contour => !textBoxContours.Contains(contour)).ToArray());
                    solidContours.AddRange(textBoxContours);
                    windingRule = LibTessDotNet.WindingRule.EvenOdd;
                }
                else if (hatch.Style == HatchStyleType.Ignore)
                {
                    // Ignore fills the union of all loops regardless of island nesting or original winding.
                    solidContours = NormalizeContoursCounterClockwise(solidContours);
                    windingRule = LibTessDotNet.WindingRule.Positive;
                }
                else
                    windingRule = LibTessDotNet.WindingRule.EvenOdd;
                Common.Triangulate(solidContours, windingRule, out var tessellated);
                var ocsPoints = tessellated.Chunk(2)
                    .Select(pair => new XY(pair[0], pair[1]))
                    .ToList();
                var triangles = ocsPoints
                    .Select(point => DxfCoordinateMap.Map(point, hatch.Normal, hatch.Elevation))
                    .ToList();
                var gradientUvs = gradientTextureIndex >= 0
                    ? ProjectHatchGradientUvs(ocsPoints, gradient!.Angle, IsIsotropicGradientProfile(gradient.Name))
                    : null;
                GeometryWriter.AddTriangles(
                    scene,
                    layer,
                    triangles,
                    hatch,
                    color: gradientTextureIndex >= 0
                        ? Common.PackUnorm4x8(255, 255, 255, StyleResolver.GetAlpha(hatch.Layer, hatch.Transparency))
                        : gradientFallbackColor,
                    keepFilledInWireframe: true,
                    fill2D: true,
                    context: context,
                    textureIndex: gradientTextureIndex,
                    textureCoordinates: gradientUvs,
                    generateMeshEdges: false);
            }

            if (!hatch.IsSolid && !isGradient)
            {
                var definitions = HatchConversion.ResolveHatchPatternLines(hatch, context, out var definitionIssue);
                // Boundary paths only clip pattern strokes; an empty hatch pattern must not show as an outline.
                AddHatchPatternLines(scene, layer, hatch, contours, definitions, context.MaxHatchPatternSegments, context.Cancellation, out var truncated, out var unsupported);

                var reasons = new List<string>();
                if (definitionIssue != null)
                    reasons.Add(definitionIssue);
                if (unsupported)
                    reasons.Add("some line definitions could not be interpreted");
                if (truncated)
                    reasons.Add($"generation reached the {context.MaxHatchPatternSegments}-segment limit");
                if (reasons.Count > 0)
                {
                    var patternName = string.IsNullOrWhiteSpace(hatch.Pattern?.Name) ? "(unnamed)" : hatch.Pattern.Name;
                    GeometryWriter.AddIssue(context, hatch, hatch, DxfLoadIssueKind.StyleDegraded,
                        $"HATCH pattern '{patternName}' was degraded: {string.Join("; ", reasons)}.");
                }
            }
            return true;
        }

        private static void AddHatchPatternLines(
            SceneGraph scene,
            ViewerLayer layer,
            Hatch hatch,
            List<List<PointF>> contours,
            IReadOnlyList<HatchPattern.Line> definitions,
            int maxSegments,
            CancellationToken cancellationToken,
            out bool truncated,
            out bool unsupported)
        {
            truncated = false;
            unsupported = false;
            if (definitions.Count == 0)
                return;

            var patternOrigin = GetHatchPatternOrigin(hatch);
            if (!double.IsFinite(patternOrigin.X) || !double.IsFinite(patternOrigin.Y))
            {
                unsupported = true;
                return;
            }

            if (!double.IsFinite(hatch.PatternAngle))
            {
                unsupported = true;
                return;
            }

            var lineSegments = new List<(PointF Start, PointF End)>();
            var dots = new List<PointF>();
            var count = 0;
            var inspectedLines = 0L;
            var maxInspectedLines = Math.Min((long)maxSegments * 8L, 20_000_000L);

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
                // Linear extrema of polygons occur at their vertices; projecting contour vertices
                // avoids scanning empty corners of thin diagonal hatches.
                foreach (var contour in contours)
                {
                    foreach (var point in contour)
                    {
                        var projection = (point.X - anchor.X) * normal.X + (point.Y - anchor.Y) * normal.Y;
                        minOffset = Math.Min(minOffset, projection);
                        maxOffset = Math.Max(maxOffset, projection);
                    }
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
                    if (inspectedLines >= maxInspectedLines)
                    {
                        truncated = true;
                        break;
                    }
                    if ((inspectedLines & 1023) == 0)
                        cancellationToken.ThrowIfCancellationRequested();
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
                            if (!TryAddHatchPatternSegment(start, end, lineSegments, maxSegments, ref count))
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
                                maxSegments,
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
                var mesh = GeometryWriter.BeginMesh(scene, layer, hatch, GeometryPrimitive.Lines);
                foreach (var (start, end) in lineSegments)
                {
                    scene.Vertices.Add(new ViewerVertex(DxfCoordinateMap.Map(new XY(start.X, start.Y), hatch.Normal, hatch.Elevation)));
                    scene.Vertices.Add(new ViewerVertex(DxfCoordinateMap.Map(new XY(end.X, end.Y), hatch.Normal, hatch.Elevation)));
                }
                mesh.vertexCount = (uint)(lineSegments.Count * 2);
                mesh.RenderState.AssignedLineType = CadViewer3D.Mathematics.LineType.Continuous;
            }

            if (dots.Count > 0)
            {
                var mesh = GeometryWriter.BeginMesh(scene, layer, hatch, GeometryPrimitive.Points);
                foreach (var point in dots)
                    scene.Vertices.Add(new ViewerVertex(DxfCoordinateMap.Map(new XY(point.X, point.Y), hatch.Normal, hatch.Elevation)));
                mesh.vertexCount = (uint)dots.Count;
                mesh.RenderState.AssignedLineType = CadViewer3D.Mathematics.LineType.Continuous;
            }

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
            int maxSegments,
            ref int count)
        {
            var dx = start.X - end.X;
            var dy = start.Y - end.Y;
            if (dx * dx + dy * dy <= Epsilon * Epsilon)
                return true;
            if (count >= maxSegments)
                return false;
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
            int maxSegments,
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
                            if (count >= maxSegments)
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
                            if (count >= maxSegments)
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
                if (IsOnContourBoundary(middle, contours) || !IsInsideContours(middle, contours, style))
                    continue;
                yield return (
                    new PointF((float)(origin.X + startT * direction.X), (float)(origin.Y + startT * direction.Y)),
                    new PointF((float)(origin.X + endT * direction.X), (float)(origin.Y + endT * direction.Y)));
            }
        }

        private static bool IsOnContourBoundary(PointF point, IReadOnlyList<List<PointF>> contours)
        {
            // The intersection math stores contours and pattern points in PointF. Treat one
            // representable float step at the current coordinate as the boundary tolerance.
            static double FloatStep(float value)
            {
                var magnitude = MathF.Abs(value);
                return MathF.BitIncrement(magnitude) - magnitude;
            }

            var tolerance = Math.Max(Epsilon, Math.Max(FloatStep(point.X), FloatStep(point.Y)) * 1.5);
            foreach (var contour in contours)
            {
                for (var index = 0; index < contour.Count; index++)
                {
                    var start = contour[index];
                    var end = contour[(index + 1) % contour.Count];
                    var edgeX = (double)end.X - start.X;
                    var edgeY = (double)end.Y - start.Y;
                    var relativeX = (double)point.X - start.X;
                    var relativeY = (double)point.Y - start.Y;
                    var edgeLengthSquared = edgeX * edgeX + edgeY * edgeY;
                    if (edgeLengthSquared <= tolerance * tolerance)
                        continue;

                    var edgeLength = Math.Sqrt(edgeLengthSquared);
                    var projection = (relativeX * edgeX + relativeY * edgeY) / edgeLengthSquared;
                    var parameterTolerance = tolerance / edgeLength;
                    if (projection < -parameterTolerance || projection > 1 + parameterTolerance)
                        continue;

                    var cross = relativeX * edgeY - relativeY * edgeX;
                    if (Math.Abs(cross) <= tolerance * edgeLength)
                        return true;
                }
            }

            return false;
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

        private static List<List<PointF>> NormalizeContoursCounterClockwise(IReadOnlyList<List<PointF>> contours)
        {
            var result = new List<List<PointF>>(contours.Count);
            foreach (var contour in contours)
            {
                var signedArea = 0.0;
                for (var i = 0; i < contour.Count; i++)
                {
                    var current = contour[i];
                    var next = contour[(i + 1) % contour.Count];
                    signedArea += (double)current.X * next.Y - (double)next.X * current.Y;
                }

                if (signedArea < 0)
                {
                    var reversed = new List<PointF>(contour);
                    reversed.Reverse();
                    result.Add(reversed);
                }
                else
                {
                    result.Add(contour);
                }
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
                    var ellipseStart = Common.Rad2Deg(ellipse.CounterClockWise ? ellipse.StartAngle : -ellipse.StartAngle);
                    var ellipseEnd = Common.Rad2Deg(ellipse.CounterClockWise ? ellipse.EndAngle : -ellipse.EndAngle);
                    AppendEllipse(
                        points,
                        new XY(ellipse.Center.X, ellipse.Center.Y),
                        new XY(ellipse.MajorAxisEndPoint.X, ellipse.MajorAxisEndPoint.Y),
                        ellipse.RadiusRatio,
                        ellipseStart,
                        ellipseEnd,
                        ellipse.CounterClockWise);
                    break;
                case Hatch.BoundaryPath.Polyline polyline:
                    if (polyline.ToEntity() is Polyline2D hatchPolyline)
                        foreach (var point in hatchPolyline.GetPoints<XY>(DxfLoadTessellation.Precision))
                            AppendPoint(points, point);
                    break;
                case Hatch.BoundaryPath.Spline spline:
                    foreach (var point in SplineTessellation.GetSplinePoints(spline))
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

        private static void AppendBoundaryEntity(List<XY> points, Entity entity, XYZ hatchNormal)
        {
            switch (entity)
            {
                case Line line:
                    AppendWorldPoint(points, line.StartPoint, hatchNormal);
                    AppendWorldPoint(points, line.EndPoint, hatchNormal);
                    break;
                case Arc arc:
                {
                    var arcPoints = new List<XY>();
                    AppendArc(
                        arcPoints,
                        new XY(arc.Center.X, arc.Center.Y),
                        arc.Radius,
                        Common.Rad2Deg(arc.StartAngle),
                        Common.Rad2Deg(arc.EndAngle),
                        true);
                    AppendOcsPoints(points, arcPoints, arc.Center.Z, arc.Normal, hatchNormal);
                    break;
                }
                case Circle circle:
                {
                    var circlePoints = new List<XY>();
                    AppendArc(circlePoints, new XY(circle.Center.X, circle.Center.Y), circle.Radius, 0, 360, true);
                    AppendOcsPoints(points, circlePoints, circle.Center.Z, circle.Normal, hatchNormal);
                    break;
                }
                case Ellipse ellipse:
                    foreach (var point in ellipse.PolygonalVertexes(DxfLoadTessellation.Precision))
                        AppendWorldPoint(points, point, hatchNormal);
                    break;
                case Polyline2D polyline:
                    AppendOcsPoints(
                        points,
                        polyline.GetPoints<XY>(DxfLoadTessellation.Precision).ToList(),
                        polyline.Elevation,
                        polyline.Normal,
                        hatchNormal);
                    break;
                case LwPolyline polyline:
                    AppendOcsPoints(
                        points,
                        polyline.GetPoints<XY>(DxfLoadTessellation.Precision).ToList(),
                        polyline.Elevation,
                        polyline.Normal,
                        hatchNormal);
                    break;
                case Spline spline:
                    foreach (var point in SplineTessellation.GetSplinePoints(spline))
                        AppendWorldPoint(points, point, hatchNormal);
                    break;
            }
        }

        private static void AppendWorldPoint(List<XY> points, XYZ world, XYZ hatchNormal)
        {
            var ocs = DxfGeometryTransform.WorldToOcs(world, hatchNormal);
            AppendPoint(points, new XY(ocs.X, ocs.Y));
        }

        private static void AppendOcsPoints(
            List<XY> points,
            IReadOnlyList<XY> entityPoints,
            double elevation,
            XYZ entityNormal,
            XYZ hatchNormal)
        {
            if (NormalsMatch(entityNormal, hatchNormal))
            {
                foreach (var point in entityPoints)
                    AppendPoint(points, point);
                return;
            }

            foreach (var point in entityPoints)
            {
                var world = DxfGeometryTransform.OcsToWorld(new XYZ(point.X, point.Y, elevation), entityNormal);
                AppendWorldPoint(points, world, hatchNormal);
            }
        }

        private static bool NormalsMatch(XYZ a, XYZ b)
        {
            var aLen = Math.Sqrt(a.X * a.X + a.Y * a.Y + a.Z * a.Z);
            var bLen = Math.Sqrt(b.X * b.X + b.Y * b.Y + b.Z * b.Z);
            var na = double.IsFinite(aLen) && aLen > Epsilon ? new XYZ(a.X / aLen, a.Y / aLen, a.Z / aLen) : XYZ.AxisZ;
            var nb = double.IsFinite(bLen) && bLen > Epsilon ? new XYZ(b.X / bLen, b.Y / bLen, b.Z / bLen) : XYZ.AxisZ;
            return na.X * nb.X + na.Y * nb.Y + na.Z * nb.Z > 1.0 - 1e-9;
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
            if (Math.Abs(end - start) > Epsilon && Math.Abs(delta) < Epsilon)
                delta = counterClockwise ? Math.PI * 2 : -Math.PI * 2;
            var count = Math.Max(2, (int)Math.Ceiling(Math.Abs(delta) / (Math.PI * 2) * DxfLoadTessellation.Precision));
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
            if (Math.Abs(end - start) > Epsilon && Math.Abs(delta) < Epsilon)
                delta = counterClockwise ? Math.PI * 2 : -Math.PI * 2;
            var minorAxis = new XY(-majorAxis.Y * minorRatio, majorAxis.X * minorRatio);
            var count = Math.Max(4, (int)Math.Ceiling(Math.Abs(delta) / (Math.PI * 2) * DxfLoadTessellation.Precision));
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

        private static bool IsIsotropicGradientProfile(string? name) =>
            (name ?? string.Empty).Trim().ToUpperInvariant() is
                "SPHERICAL" or "INVSPHERICAL" or "HEMISPHERICAL" or "INVHEMISPHERICAL";

        internal static bool TryGetHatchGradientTexture(
            SceneGraph scene,
            LoadContext context,
            HatchGradientPattern gradient,
            out int textureIndex,
            out string unsupported,
            ACadSharp.Tables.Layer? layer = null)
        {
            textureIndex = -1;
            var profile = (gradient.Name ?? string.Empty).Trim().ToUpperInvariant();
            if (profile is not (
                "LINEAR" or
                "CYLINDER" or "INVCYLINDER" or
                "SPHERICAL" or "INVSPHERICAL" or
                "HEMISPHERICAL" or "INVHEMISPHERICAL" or
                "CURVED" or "INVCURVED"))
            {
                unsupported = $"the '{profile}' profile is not supported";
                return false;
            }

            if (!double.IsFinite(gradient.Angle) || !double.IsFinite(gradient.Shift) ||
                gradient.Shift < 0 || gradient.Shift > 1 ||
                gradient.Colors.Count != 2 ||
                !double.IsFinite(gradient.Colors[0].Value) || gradient.Colors[0].Value < 0 || gradient.Colors[0].Value > 1 ||
                !double.IsFinite(gradient.Colors[1].Value) || gradient.Colors[1].Value < 0 || gradient.Colors[1].Value > 1)
            {
                unsupported = "its angle, shift, or color stops are invalid";
                return false;
            }

            // AutoCAD 2026 treats non-zero group 461 values as the shifted definition across [0.01, 1.0].
            var shifted = gradient.Shift > Epsilon;
            var firstColor = ResolveGradientStopColor(gradient.Colors[0].Color, layer);
            var secondColor = ResolveGradientStopColor(gradient.Colors[1].Color, layer);
            var firstStop = gradient.Colors[0].Value;
            var secondStop = gradient.Colors[1].Value;
            var first = PackRgb(firstColor);
            var second = PackRgb(secondColor);
            var shiftOptions = context.GradientShiftOptions;
            var key = new HatchGradientTextureKey(
                profile,
                first,
                second,
                shifted,
                shiftOptions.CenteredPosition,
                shiftOptions.MaximumOffsetFraction,
                shiftOptions.RadialStartTangent,
                shiftOptions.RadialEndTangent,
                firstStop,
                secondStop);
            if (context.HatchGradientTextureIndexes.TryGetValue(key, out textureIndex))
            {
                unsupported = string.Empty;
                return true;
            }

            var pixels = GenerateHatchGradientPixels(
                profile,
                firstColor,
                secondColor,
                shifted,
                shiftOptions,
                firstStop,
                secondStop);
            textureIndex = scene.ImageTextures.Count;
            scene.ImageTextures.Add(new ViewerImageTexture(HatchGradientTextureSize, HatchGradientTextureSize, pixels));
            context.HatchGradientTextureIndexes.Add(key, textureIndex);
            unsupported = string.Empty;
            return true;
        }

        private static ACadSharp.Color ResolveGradientStopColor(
            ACadSharp.Color color,
            ACadSharp.Tables.Layer? layer)
        {
            var resolved = color;
            if (resolved.IsByLayer)
                resolved = layer?.Color ?? ACadSharp.Color.Default;
            if (resolved.IsByLayer || resolved.IsByBlock)
                resolved = ACadSharp.Color.Default;
            return resolved;
        }

        private static uint PackRgb(ACadSharp.Color color) =>
            (uint)(color.R << 16 | color.G << 8 | color.B);

        private static Vec2[] ProjectHatchGradientUvs(IReadOnlyList<XY> ocsPoints, double angle, bool isotropic)
        {
            var result = new Vec2[ocsPoints.Count];
            if (ocsPoints.Count == 0)
                return result;

            var minX = double.PositiveInfinity;
            var maxX = double.NegativeInfinity;
            var minY = double.PositiveInfinity;
            var maxY = double.NegativeInfinity;
            for (var i = 0; i < ocsPoints.Count; i++)
            {
                var p = ocsPoints[i];
                if (p.X < minX) minX = p.X;
                if (p.X > maxX) maxX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.Y > maxY) maxY = p.Y;
            }

            // Rotate OCS vertices by -angle into gradient-local coordinates around the OCS
            // midpoint. Spherical/hemispherical families keep an isotropic square fitted to the
            // larger span; linear/cylinder/curved families stretch to the rotated bounding box.
            var pivotX = (minX + maxX) * 0.5;
            var pivotY = (minY + maxY) * 0.5;
            var cos = Math.Cos(-angle);
            var sin = Math.Sin(-angle);
            var rotatedX = new double[ocsPoints.Count];
            var rotatedY = new double[ocsPoints.Count];
            var minRx = double.PositiveInfinity;
            var maxRx = double.NegativeInfinity;
            var minRy = double.PositiveInfinity;
            var maxRy = double.NegativeInfinity;
            for (var i = 0; i < ocsPoints.Count; i++)
            {
                var dx = ocsPoints[i].X - pivotX;
                var dy = ocsPoints[i].Y - pivotY;
                var rx = dx * cos - dy * sin;
                var ry = dx * sin + dy * cos;
                rotatedX[i] = rx;
                rotatedY[i] = ry;
                if (rx < minRx) minRx = rx;
                if (rx > maxRx) maxRx = rx;
                if (ry < minRy) minRy = ry;
                if (ry > maxRy) maxRy = ry;
            }

            var spanX = maxRx - minRx;
            var spanY = maxRy - minRy;
            if (!double.IsFinite(spanX) || !double.IsFinite(spanY) || spanX <= Epsilon || spanY <= Epsilon)
                return result;

            if (isotropic)
            {
                var span = Math.Max(spanX, spanY);
                var midRx = (minRx + maxRx) * 0.5;
                var midRy = (minRy + maxRy) * 0.5;
                for (var i = 0; i < ocsPoints.Count; i++)
                {
                    result[i] = new Vec2(
                        (float)(0.5 + (rotatedX[i] - midRx) / span),
                        (float)(0.5 + (rotatedY[i] - midRy) / span));
                }
                return result;
            }

            for (var i = 0; i < ocsPoints.Count; i++)
            {
                result[i] = new Vec2(
                    (float)((rotatedX[i] - minRx) / spanX),
                    (float)((rotatedY[i] - minRy) / spanY));
            }
            return result;
        }

        private static byte[] GenerateHatchGradientPixels(
            string profile,
            ACadSharp.Color first,
            ACadSharp.Color second,
            bool shifted,
            HatchGradientShiftOptions shiftOptions,
            double firstStop = 0.0,
            double secondStop = 1.0)
        {
            var pixels = new byte[HatchGradientTextureSize * HatchGradientTextureSize * 4];
            var useCustomHermite =
                Math.Abs(shiftOptions.RadialStartTangent - 2.25) > Epsilon ||
                Math.Abs(shiftOptions.RadialEndTangent) > Epsilon;

            static double CosQuarter(double r) =>
                Math.Cos(Math.PI * 0.5 * Math.Clamp(r, 0.0, 1.0));

            static double ShiftedLinearU(double u) =>
                u <= 0.3 ? Math.Clamp(u / 0.6, 0.0, 1.0) : Math.Clamp(0.5 + (u - 0.3) / 1.4, 0.0, 1.0);

            double RadialProgress(double r)
            {
                var progress = 1.0 - CosQuarter(r);
                return useCustomHermite
                    ? EvaluateRadialHermite(progress, shiftOptions.RadialStartTangent, shiftOptions.RadialEndTangent)
                    : progress;
            }

            double EvaluateAmount(double u, double v)
            {
                var centerPos = shiftOptions.CenteredPosition;
                var offset = shiftOptions.MaximumOffsetFraction;
                return profile switch
                {
                    "LINEAR" => shifted ? ShiftedLinearU(u) : u,
                    "CYLINDER" => Math.Sin(Math.PI * (shifted ? ShiftedLinearU(u) : u)),
                    "INVCYLINDER" => 1.0 - Math.Sin(Math.PI * (shifted ? ShiftedLinearU(u) : u)),
                    "SPHERICAL" => 1.0 - RadialProgress(
                        Math.Sqrt(
                            Math.Pow(u - (shifted ? centerPos - offset : centerPos), 2) +
                            Math.Pow(v - (shifted ? centerPos + offset : centerPos), 2)) / 0.5),
                    "INVSPHERICAL" => RadialProgress(
                        Math.Sqrt(
                            Math.Pow(u - (shifted ? centerPos - offset : centerPos), 2) +
                            Math.Pow(v - (shifted ? centerPos + offset : centerPos), 2)) / 0.5),
                    "HEMISPHERICAL" => 1.0 - RadialProgress(
                        Math.Sqrt(Math.Pow(u - (shifted ? 0.0 : centerPos), 2) + v * v)),
                    "INVHEMISPHERICAL" => RadialProgress(
                        Math.Sqrt(Math.Pow(u - (shifted ? 0.0 : centerPos), 2) + v * v)),
                    "CURVED" => CosQuarter(
                        Math.Sqrt(
                            Math.Pow((shifted ? 0.80 : 0.70) * (u - (shifted ? 0.25 : 0.5)), 2) + v * v)),
                    "INVCURVED" => 1.0 - CosQuarter(
                        Math.Sqrt(
                            Math.Pow((shifted ? 0.80 : 0.70) * (u - (shifted ? 0.25 : 0.5)), 2) + v * v)),
                    _ => 0.0
                };
            }

            for (var y = 0; y < HatchGradientTextureSize; y++)
            {
                var v = (y + 0.5) / HatchGradientTextureSize;
                for (var x = 0; x < HatchGradientTextureSize; x++)
                {
                    var u = (x + 0.5) / HatchGradientTextureSize;
                    var amount = Math.Clamp(EvaluateAmount(u, v), 0.0, 1.0);
                    var span = secondStop - firstStop;
                    var stopAmount = Math.Abs(span) <= Epsilon
                        ? (amount < firstStop ? 0.0 : 1.0)
                        : Math.Clamp((amount - firstStop) / span, 0.0, 1.0);
                    var offset = (y * HatchGradientTextureSize + x) * 4;
                    pixels[offset] = Interpolate(first.R, second.R, stopAmount);
                    pixels[offset + 1] = Interpolate(first.G, second.G, stopAmount);
                    pixels[offset + 2] = Interpolate(first.B, second.B, stopAmount);
                    pixels[offset + 3] = 255;
                }
            }

            return pixels;
        }
        private static double EvaluateRadialHermite(double progress, double startTangent, double endTangent)
        {
            var t = Math.Clamp(progress, 0, 1);
            var tSquared = t * t;
            var tCubed = tSquared * t;
            var h10 = tCubed - 2 * tSquared + t;
            var h01 = -2 * tCubed + 3 * tSquared;
            var h11 = tCubed - tSquared;
            return Math.Clamp(h10 * startTangent + h01 + h11 * endTangent, 0, 1);
        }

        private static byte Interpolate(byte start, byte end, double amount) =>
            (byte)Math.Clamp((int)Math.Round(start + (end - start) * amount, MidpointRounding.AwayFromZero), 0, 255);

        internal static IReadOnlyList<HatchPattern.Line> ResolveHatchPatternLines(
            Hatch hatch,
            LoadContext context,
            out string? issue)
        {
            issue = null;
            if (hatch.Pattern?.Lines is { Count: > 0 } embedded)
                return embedded;

            var name = hatch.Pattern?.Name;
            if (hatch.PatternType is not (HatchPatternType.Predefined or HatchPatternType.Custom) ||
                string.IsNullOrWhiteSpace(name))
            {
                issue = "embedded line definitions are unavailable";
                return [];
            }

            if (!context.HatchPatterns.TryGetPattern(name, out var template, out issue))
                return [];

            if (!double.IsFinite(hatch.PatternAngle) || !double.IsFinite(hatch.PatternScale) || hatch.PatternScale <= Epsilon)
            {
                issue = "the PAT definition could not be placed because the DXF angle or scale is invalid";
                return [];
            }

            var resolved = template.Clone();
            resolved.Update(XY.Zero, hatch.PatternAngle, hatch.PatternScale);
            return resolved.Lines;
        }
    }
}
