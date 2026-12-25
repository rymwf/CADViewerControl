// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using ACadSharp.Entities;
using CadViewer3D.Mathematics;
using CadViewer3D.Scene;
using SceneGraph = CadViewer3D.Scene.Scene;

namespace CadViewer3D.Load
{
    /// <summary>CPU dash/gap/dot stationing from DXF LTYPE group-49 lengths.</summary>
    internal static class LinetypeApplier
    {
        private const double Epsilon = 1e-8;

        /// <summary>
        /// True when block-baked linework must defer CPU dash tessellation until INSERT time:
        /// ByBlock inherits the insert's LTYPE; layer-0 ByLayer adopts the insert layer's LTYPE.
        /// </summary>
        internal static bool ShouldDeferBlockLinetypePattern(Entity entity)
        {
            if (entity.LineType?.Name.Equals(ACadSharp.Tables.LineType.ByBlockName, StringComparison.OrdinalIgnoreCase) == true)
                return true;

            var isByLayer = entity.LineType == null ||
                            entity.LineType.Name.Equals(ACadSharp.Tables.LineType.ByLayerName, StringComparison.OrdinalIgnoreCase);
            return isByLayer && StyleResolver.IsLayerZero(entity.Layer?.Name);
        }

        internal static bool NeedsInheritedBlockLinetypeRetessellation(BlockGeometryPiece piece) =>
            piece.IsDeferredLinetypePath &&
            (piece.StyleInheritance.LineTypeIsByBlock ||
             (piece.StyleInheritance.LineTypeIsByLayer && StyleResolver.IsLayerZero(piece.LayerName)));

        internal static double[]? BuildSimpleLinetypePattern(SceneGraph scene, Entity entity) =>
            BuildSimpleLinetypePattern(StyleResolver.ResolveLinetype(entity), StyleResolver.EffectiveLineTypeScale(scene, entity));

        /// <summary>
        /// Builds a dash/gap/dot pattern from LTYPE group-49 lengths.
        /// Unavailable text/SHX complex segments keep their absolute length as a blank (gap) slot so
        /// the period and later dash stations stay aligned with the DXF definition.
        /// </summary>
        internal static double[]? BuildSimpleLinetypePattern(ACadSharp.Tables.LineType? lineType, double scale)
        {
            var segments = lineType?.Segments.ToArray();
            if (segments is not { Length: > 0 } || !segments.Any(segment => Math.Abs(segment.Length) > Epsilon))
                return null;

            var safeScale = Math.Max(Math.Abs(scale), 1e-6);
            var pattern = new double[segments.Length];
            for (var i = 0; i < segments.Length; i++)
            {
                var length = segments[i].Length * safeScale;
                // Complex text/SHX elements occupy their group-49 length even when the glyph is omitted.
                pattern[i] = segments[i].IsShape || segments[i].IsText ? -Math.Abs(length) : length;
            }

            var period = 0.0;
            foreach (var length in pattern)
                period += Math.Abs(length);
            if (period <= Epsilon)
                return null;

            // Continuous-only definitions (all positive dashes) are not tessellated here.
            if (!pattern.Any(length => length <= Epsilon))
                return null;
            return pattern;
        }

        /// <summary>
        /// DXF LTYPE lengths: positive = dash, negative = gap, zero = point at the current pattern station.
        /// Zero-length elements do not invent a short dash from path length (Autodesk LTYPE group 49).
        /// </summary>
        internal static bool ApplyLinetypePatternToPath(
            IReadOnlyList<Vec3> path,
            IReadOnlyList<double> pattern,
            List<(Vec3 Start, Vec3 End)> dashes,
            List<Vec3> dots,
            int maxPrimitives = int.MaxValue)
        {
            if (path.Count < 2 || pattern.Count == 0 || maxPrimitives <= 0)
                return true;

            var cumulative = new double[path.Count];
            for (var i = 1; i < path.Count; i++)
                cumulative[i] = cumulative[i - 1] + (path[i] - path[i - 1]).Length;
            var totalLength = cumulative[^1];
            if (!double.IsFinite(totalLength))
                return false;
            if (totalLength <= Epsilon)
                return true;

            var period = 0.0;
            foreach (var length in pattern)
                period += Math.Abs(length);
            if (!double.IsFinite(period))
                return false;
            if (period <= Epsilon)
                return true;

            var positiveCount = pattern.Count(length => length > Epsilon);
            var dotCount = pattern.Count(length => Math.Abs(length) <= Epsilon);
            if (positiveCount == 0 && dotCount == 0)
                return true;

            if (!TryEstimateLinetypeCycles(0, totalLength, period, pattern.Count, out var maximumCycles))
                return false;

            var pathSegments = path.Count - 1L;
            if (!TryMultiplyLinetypeCount(maximumCycles, positiveCount, out var dashElementsPerCycle) ||
                dashElementsPerCycle > long.MaxValue - pathSegments ||
                !TryMultiplyLinetypeCount(maximumCycles, dotCount, out var maximumDots))
                return false;

            // Splitting M polyline segments by D disjoint dashes produces at most D + M segments.
            var maximumDashes = dashElementsPerCycle + pathSegments;
            if (maximumDashes > long.MaxValue - maximumDots ||
                maximumDashes + maximumDots > maxPrimitives ||
                maximumDashes > Array.MaxLength / 2L ||
                maximumDots > Array.MaxLength - (long)dots.Count ||
                maximumDashes > Array.MaxLength - (long)dashes.Count)
                return false;

            try
            {
                dashes.EnsureCapacity(dashes.Count + (int)Math.Min(maximumDashes, 65_536L));
                dots.EnsureCapacity(dots.Count + (int)Math.Min(maximumDots, 65_536L));
                var cycleStart = 0.0;
                var cycles = 0;
                var segmentIndex = 1;
                while (cycleStart < totalLength + Epsilon)
                {
                    if (cycles++ >= maximumCycles)
                        return FailLinetypePatternCollection(dashes, dots);

                    var cursor = cycleStart;
                    foreach (var dash in pattern)
                    {
                        var length = Math.Abs(dash);
                        if (length <= Epsilon)
                        {
                            if (cursor >= -Epsilon && cursor <= totalLength + Epsilon &&
                                TrySamplePathMonotonic(path, cumulative, ref segmentIndex, cursor, out var point))
                            {
                                if (dashes.Count + dots.Count >= maxPrimitives)
                                    return FailLinetypePatternCollection(dashes, dots);
                                dots.Add(point);
                            }
                            continue;
                        }

                        var next = cursor + length;
                        if (dash > Epsilon)
                        {
                            AppendPathIntervalMonotonic(
                                path,
                                cumulative,
                                ref segmentIndex,
                                Math.Max(cursor, 0),
                                Math.Min(next, totalLength),
                                dashes,
                                maxPrimitives - dots.Count);
                            if (dashes.Count + dots.Count > maxPrimitives)
                                return FailLinetypePatternCollection(dashes, dots);
                        }
                        cursor = next;
                    }

                    var nextCycle = cycleStart + period;
                    if (!double.IsFinite(nextCycle) || nextCycle <= cycleStart)
                        return FailLinetypePatternCollection(dashes, dots);
                    cycleStart = nextCycle;
                }

                return true;
            }
            catch (Exception exception) when (
                exception is OutOfMemoryException or OverflowException or ArgumentOutOfRangeException)
            {
                return FailLinetypePatternCollection(dashes, dots);
            }
        }

        internal static bool ApplyLinetypePatternToRay(
            Vec3 origin,
            Vec3 direction,
            double startParameter,
            double endParameter,
            IReadOnlyList<double> pattern,
            List<(Vec3 Start, Vec3 End)> dashes,
            List<Vec3> dots,
            int maxPrimitives)
        {
            if (pattern.Count == 0)
                return true;
            if (!double.IsFinite(startParameter) || !double.IsFinite(endParameter) ||
                endParameter < startParameter - Epsilon || maxPrimitives <= 0)
                return false;

            var period = 0.0;
            foreach (var length in pattern)
                period += Math.Abs(length);
            if (!double.IsFinite(period))
                return false;
            if (period <= Epsilon)
                return true;

            var positiveCount = pattern.Count(length => length > Epsilon);
            var dotCount = pattern.Count(length => Math.Abs(length) <= Epsilon);
            if (positiveCount == 0 && dotCount == 0)
                return true;

            var cycleStart = Math.Floor(startParameter / period) * period;
            if (!double.IsFinite(cycleStart))
                return false;

            if (!TryEstimateLinetypeCycles(cycleStart, endParameter, period, pattern.Count, out var maximumCycles))
                return false;

            if (!TryMultiplyLinetypeCount(maximumCycles, positiveCount, out var maximumDashes) ||
                !TryMultiplyLinetypeCount(maximumCycles, dotCount, out var maximumDots) ||
                maximumDashes > long.MaxValue - maximumDots ||
                maximumDashes + maximumDots > maxPrimitives ||
                maximumDashes > Array.MaxLength / 2L - dashes.Count ||
                maximumDots > Array.MaxLength - (long)dots.Count)
                return false;

            try
            {
                dashes.EnsureCapacity(dashes.Count + (int)maximumDashes);
                dots.EnsureCapacity(dots.Count + (int)maximumDots);
                var cycles = 0;
                while (cycleStart <= endParameter + Epsilon)
                {
                    if (cycles++ >= maximumCycles)
                        return FailLinetypePatternCollection(dashes, dots);

                    var cursor = cycleStart;
                    foreach (var dash in pattern)
                    {
                        var length = Math.Abs(dash);
                        if (length <= Epsilon)
                        {
                            if (cursor >= startParameter - Epsilon && cursor <= endParameter + Epsilon)
                                dots.Add(origin + direction * (float)cursor);
                            continue;
                        }

                        var next = cursor + length;
                        if (dash > Epsilon)
                        {
                            var clippedStart = Math.Max(cursor, startParameter);
                            var clippedEnd = Math.Min(next, endParameter);
                            if (clippedEnd - clippedStart > Epsilon)
                            {
                                dashes.Add((
                                    origin + direction * (float)clippedStart,
                                    origin + direction * (float)clippedEnd));
                            }
                        }

                        cursor = next;
                    }

                    var nextCycle = cycleStart + period;
                    if (!double.IsFinite(nextCycle) || nextCycle <= cycleStart)
                        return FailLinetypePatternCollection(dashes, dots);
                    cycleStart = nextCycle;
                }

                return true;
            }
            catch (Exception exception) when (
                exception is OutOfMemoryException or OverflowException or ArgumentOutOfRangeException)
            {
                return FailLinetypePatternCollection(dashes, dots);
            }
        }

        internal static bool TryEstimateLinetypeCycles(
            double firstCycle,
            double endParameter,
            double period,
            int patternElementCount,
            out int maximumCycles)
        {
            maximumCycles = 0;
            var remaining = endParameter + Epsilon - firstCycle;
            if (!double.IsFinite(remaining) || remaining < 0)
                return false;

            var cycleCount = Math.Ceiling(remaining / period) + 1;
            if (!double.IsFinite(cycleCount) || cycleCount > Array.MaxLength ||
                cycleCount * patternElementCount > Array.MaxLength)
                return false;

            maximumCycles = (int)cycleCount;
            return true;
        }

        internal static bool TryMultiplyLinetypeCount(long left, long right, out long product)
        {
            product = 0;
            if (left < 0 || right < 0 || left > 0 && right > long.MaxValue / left)
                return false;

            product = left * right;
            return true;
        }

        internal static bool FailLinetypePatternCollection<T>(
            List<(Vec3 Start, Vec3 End)> dashes,
            List<T> dots)
        {
            dashes.Clear();
            dots.Clear();
            return false;
        }

        internal static bool TrySamplePath(
            IReadOnlyList<Vec3> path,
            IReadOnlyList<double> cumulative,
            double distance,
            out Vec3 point)
        {
            if (distance <= Epsilon)
            {
                point = path[0];
                return true;
            }

            var total = cumulative[^1];
            if (distance >= total - Epsilon)
            {
                point = path[^1];
                return true;
            }

            for (var i = 1; i < path.Count; i++)
            {
                if (cumulative[i] + Epsilon < distance)
                    continue;
                var segmentStart = cumulative[i - 1];
                var segmentLength = cumulative[i] - segmentStart;
                if (segmentLength <= Epsilon)
                {
                    point = path[i];
                    return true;
                }

                var t = (distance - segmentStart) / segmentLength;
                point = path[i - 1] + (path[i] - path[i - 1]) * (float)t;
                return true;
            }

            point = default;
            return false;
        }

        private static bool TrySamplePathMonotonic(
            IReadOnlyList<Vec3> path,
            IReadOnlyList<double> cumulative,
            ref int segmentIndex,
            double distance,
            out Vec3 point)
        {
            if (distance <= Epsilon)
            {
                point = path[0];
                return true;
            }

            var total = cumulative[^1];
            if (distance >= total - Epsilon)
            {
                point = path[^1];
                segmentIndex = path.Count - 1;
                return true;
            }

            while (segmentIndex < path.Count - 1 && cumulative[segmentIndex] + Epsilon < distance)
                segmentIndex++;

            var segmentStart = cumulative[segmentIndex - 1];
            var segmentLength = cumulative[segmentIndex] - segmentStart;
            if (segmentLength <= Epsilon)
            {
                point = path[segmentIndex];
                return true;
            }

            var t = (distance - segmentStart) / segmentLength;
            point = path[segmentIndex - 1] + (path[segmentIndex] - path[segmentIndex - 1]) * (float)t;
            return true;
        }

        private static void AppendPathIntervalMonotonic(
            IReadOnlyList<Vec3> path,
            IReadOnlyList<double> cumulative,
            ref int segmentIndex,
            double startDistance,
            double endDistance,
            List<(Vec3 Start, Vec3 End)> dashes,
            int maxDashes)
        {
            if (endDistance - startDistance <= Epsilon || maxDashes <= 0)
                return;

            while (segmentIndex < path.Count && cumulative[segmentIndex] < startDistance - Epsilon)
                segmentIndex++;

            for (var i = Math.Max(1, segmentIndex); i < path.Count; i++)
            {
                var segmentStart = cumulative[i - 1];
                var segmentEnd = cumulative[i];
                if (segmentStart > endDistance + Epsilon)
                    break;

                var clippedStart = Math.Max(startDistance, segmentStart);
                var clippedEnd = Math.Min(endDistance, segmentEnd);
                var length = segmentEnd - segmentStart;
                if (clippedEnd - clippedStart > Epsilon && length > Epsilon)
                {
                    var startT = (clippedStart - segmentStart) / length;
                    var endT = (clippedEnd - segmentStart) / length;
                    dashes.Add((
                        path[i - 1] + (path[i] - path[i - 1]) * (float)startT,
                        path[i - 1] + (path[i] - path[i - 1]) * (float)endT));
                    if (dashes.Count >= maxDashes)
                    {
                        segmentIndex = i;
                        return;
                    }
                }

                if (segmentEnd <= endDistance + Epsilon)
                    segmentIndex = i + 1;
                else
                {
                    segmentIndex = i;
                    break;
                }
            }
        }

        internal static void AppendPathInterval(
            IReadOnlyList<Vec3> path,
            IReadOnlyList<double> cumulative,
            double startDistance,
            double endDistance,
            List<(Vec3 Start, Vec3 End)> dashes,
            int maxDashes)
        {
            if (endDistance - startDistance <= Epsilon || maxDashes <= 0)
                return;

            for (var i = 1; i < path.Count; i++)
            {
                var segmentStart = cumulative[i - 1];
                var segmentEnd = cumulative[i];
                if (segmentEnd < startDistance - Epsilon || segmentStart > endDistance + Epsilon)
                    continue;

                var clippedStart = Math.Max(startDistance, segmentStart);
                var clippedEnd = Math.Min(endDistance, segmentEnd);
                if (clippedEnd - clippedStart <= Epsilon)
                    continue;

                var length = segmentEnd - segmentStart;
                if (length <= Epsilon)
                    continue;

                var startT = (clippedStart - segmentStart) / length;
                var endT = (clippedEnd - segmentStart) / length;
                dashes.Add((
                    path[i - 1] + (path[i] - path[i - 1]) * (float)startT,
                    path[i - 1] + (path[i] - path[i - 1]) * (float)endT));
                if (dashes.Count >= maxDashes)
                    return;
            }
        }
    }
}
