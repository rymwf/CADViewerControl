// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using ACadSharp.Entities;
using CSMath;

namespace CadViewer3D.Load
{
    internal static class SplineTessellation
    {
        private const double Epsilon = 1e-8;

        private const int SplineMaxSegments = 256;
        private const int SplineMaxSubdivisionDepth = 8;
        private const double SplineFlatnessRatio = 0.01;

        private sealed class NurbsData
        {
            internal required XYZ[] ControlPoints { get; init; }
            internal required double[] Weights { get; init; }
            internal required double[] Knots { get; init; }
            internal required int Degree { get; init; }
            internal required double UStart { get; init; }
            internal required double UEnd { get; init; }
            internal required bool Closed { get; init; }
        }

        internal static bool IsFiniteSplinePoint(XYZ point) =>
            double.IsFinite(point.X) && double.IsFinite(point.Y) && double.IsFinite(point.Z);

        internal static bool NearlySame(XYZ first, XYZ second) =>
            Math.Abs(first.X - second.X) <= Epsilon &&
            Math.Abs(first.Y - second.Y) <= Epsilon &&
            Math.Abs(first.Z - second.Z) <= Epsilon;

        internal static List<XYZ> NormalizeSplinePoints(IEnumerable<XYZ> source)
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

        internal static double PointToSegmentDistance(XYZ point, XYZ start, XYZ end)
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

        private static bool TryPrepareNurbs(Spline source, out NurbsData data)
        {
            data = null!;
            var spline = source;

            // Fit-points-only splines omit explicit control points in DXF. Compute them
            // via ACadSharp's interpolation solver on a clone so the source entity stays untouched.
            if (spline.ControlPoints.Count == 0 && spline.FitPoints.Count >= 2)
            {
                try
                {
                    var fitted = (Spline)spline.Clone();
                    if (fitted.Degree <= 0)
                        fitted.Degree = 3;
                    if (fitted.KnotParametrization == KnotParametrization.Custom)
                        fitted.KnotParametrization = KnotParametrization.Chord;
                    if (fitted.UpdateFromFitPoints() && fitted.ControlPoints.Count > 0)
                        spline = fitted;
                }
                catch (Exception)
                {
                    return false;
                }
            }

            var degree = spline.Degree;
            var rawCtrlCount = spline.ControlPoints.Count;
            if (degree < 1 || rawCtrlCount <= degree)
                return false;

            var rawControls = new XYZ[rawCtrlCount];
            for (var i = 0; i < rawCtrlCount; i++)
            {
                var pt = spline.ControlPoints[i];
                if (!IsFiniteSplinePoint(pt))
                    return false;
                rawControls[i] = pt;
            }

            double[] rawWeights;
            if (spline.Weights.Count == rawCtrlCount &&
                spline.Weights.All(w => double.IsFinite(w) && w > Epsilon))
            {
                rawWeights = spline.Weights.ToArray();
            }
            else
            {
                rawWeights = new double[rawCtrlCount];
                Array.Fill(rawWeights, 1.0);
            }

            var rawKnots = spline.Knots.ToArray();
            var isPeriodic = spline.IsPeriodic;
            var closed = spline.IsClosed || isPeriodic;

            XYZ[] controls;
            double[] weights;
            double[] knots;

            if (rawKnots.Length == 0)
            {
                if (isPeriodic)
                {
                    var totalCtrl = rawCtrlCount + degree;
                    controls = new XYZ[totalCtrl];
                    weights = new double[totalCtrl];
                    for (var i = 0; i < degree; i++)
                    {
                        var wrapIndex = rawCtrlCount - degree + i;
                        controls[i] = rawControls[wrapIndex];
                        weights[i] = rawWeights[wrapIndex];
                    }
                    Array.Copy(rawControls, 0, controls, degree, rawCtrlCount);
                    Array.Copy(rawWeights, 0, weights, degree, rawCtrlCount);

                    knots = new double[totalCtrl + degree + 1];
                    for (var i = 0; i < knots.Length; i++)
                        knots[i] = i;
                }
                else
                {
                    controls = rawControls;
                    weights = rawWeights;
                    knots = new double[rawCtrlCount + degree + 1];
                    var interiorSpanCount = rawCtrlCount - degree;
                    for (var i = 0; i <= degree; i++)
                        knots[i] = 0.0;
                    for (var i = 1; i < interiorSpanCount; i++)
                        knots[degree + i] = (double)i / interiorSpanCount;
                    for (var i = rawCtrlCount; i < knots.Length; i++)
                        knots[i] = 1.0;
                }
            }
            else if (isPeriodic && rawKnots.Length == rawCtrlCount + 2 * degree + 1)
            {
                var totalCtrl = rawCtrlCount + degree;
                controls = new XYZ[totalCtrl];
                weights = new double[totalCtrl];
                for (var i = 0; i < degree; i++)
                {
                    var wrapIndex = rawCtrlCount - degree + i;
                    controls[i] = rawControls[wrapIndex];
                    weights[i] = rawWeights[wrapIndex];
                }
                Array.Copy(rawControls, 0, controls, degree, rawCtrlCount);
                Array.Copy(rawWeights, 0, weights, degree, rawCtrlCount);
                knots = rawKnots;
            }
            else if (rawKnots.Length == rawCtrlCount + degree + 1)
            {
                controls = rawControls;
                weights = rawWeights;
                knots = rawKnots;
            }
            else
            {
                return false;
            }

            for (var i = 0; i < knots.Length; i++)
            {
                if (!double.IsFinite(knots[i]))
                    return false;
                if (i > 0 && knots[i] < knots[i - 1] - Epsilon)
                    return false;
            }

            // Standard B-spline active parameter domain is [knots[p], knots[n + 1]] where
            // n + 1 = controls.Length. This avoids evaluating zero-basis tails on both
            // periodic closed and unclamped open splines.
            var uStart = knots[degree];
            var uEnd = knots[controls.Length];
            if (!double.IsFinite(uStart) || !double.IsFinite(uEnd) || uEnd - uStart <= Epsilon)
                return false;

            data = new NurbsData
            {
                ControlPoints = controls,
                Weights = weights,
                Knots = knots,
                Degree = degree,
                UStart = uStart,
                UEnd = uEnd,
                Closed = closed
            };
            return true;
        }

        /// <summary>Piegl &amp; Tiller Algorithm A2.1 — FindSpan for active domain [knots[p], knots[n+1]].</summary>
        private static int FindSpan(NurbsData nurbs, double u)
        {
            var n = nurbs.ControlPoints.Length - 1;
            var p = nurbs.Degree;
            var knots = nurbs.Knots;

            if (u >= nurbs.UEnd - Epsilon)
            {
                var span = n;
                while (span > p && knots[span] >= nurbs.UEnd - Epsilon)
                    span--;
                return span;
            }

            if (u <= nurbs.UStart + Epsilon)
            {
                var span = p;
                while (span < n && knots[span + 1] <= nurbs.UStart + Epsilon)
                    span++;
                return span;
            }

            var low = p;
            var high = n + 1;
            var mid = (low + high) / 2;
            while (low < high && (u < knots[mid] || u >= knots[mid + 1]))
            {
                if (u < knots[mid])
                    high = mid;
                else
                    low = mid + 1;
                mid = (low + high) / 2;
            }
            return Math.Clamp(mid, p, n);
        }

        /// <summary>Piegl &amp; Tiller Algorithms A2.2 &amp; A4.1 — Rational B-spline point evaluation.</summary>
        private static XYZ EvaluateNurbs(NurbsData nurbs, double u)
        {
            var p = nurbs.Degree;
            var knots = nurbs.Knots;
            var span = FindSpan(nurbs, u);

            Span<double> basis = p <= 32 ? stackalloc double[p + 1] : new double[p + 1];
            Span<double> left = p <= 32 ? stackalloc double[p + 1] : new double[p + 1];
            Span<double> right = p <= 32 ? stackalloc double[p + 1] : new double[p + 1];

            basis[0] = 1.0;
            for (var j = 1; j <= p; j++)
            {
                left[j] = u - knots[span + 1 - j];
                right[j] = knots[span + j] - u;
                var saved = 0.0;
                for (var r = 0; r < j; r++)
                {
                    var denom = right[r + 1] + left[j - r];
                    var temp = Math.Abs(denom) > 1e-15 ? basis[r] / denom : 0.0;
                    basis[r] = saved + right[r + 1] * temp;
                    saved = left[j - r] * temp;
                }
                basis[j] = saved;
            }

            double x = 0.0, y = 0.0, z = 0.0, wSum = 0.0;
            for (var i = 0; i <= p; i++)
            {
                var ctrlIndex = span - p + i;
                var rw = basis[i] * nurbs.Weights[ctrlIndex];
                var pt = nurbs.ControlPoints[ctrlIndex];
                x += pt.X * rw;
                y += pt.Y * rw;
                z += pt.Z * rw;
                wSum += rw;
            }

            if (!double.IsFinite(wSum) || Math.Abs(wSum) <= 1e-15)
                throw new InvalidOperationException("Spline basis weight sum vanished.");

            return new XYZ(x / wSum, y / wSum, z / wSum);
        }

        private static List<double> BuildInitialBreakpoints(NurbsData nurbs)
        {
            var breaks = new List<double> { nurbs.UStart };
            var n = nurbs.ControlPoints.Length;
            for (var i = nurbs.Degree + 1; i < n; i++)
            {
                var k = nurbs.Knots[i];
                if (k > breaks[^1] + Epsilon && k < nurbs.UEnd - Epsilon)
                    breaks.Add(k);
            }
            breaks.Add(nurbs.UEnd);

            // Ensure at least 4 initial spans so symmetric S-curves cannot collapse on a single chord test.
            const int minInitialIntervals = 4;
            if (breaks.Count - 1 < minInitialIntervals)
            {
                breaks.Clear();
                for (var i = 0; i <= minInitialIntervals; i++)
                    breaks.Add(nurbs.UStart + (nurbs.UEnd - nurbs.UStart) * i / minInitialIntervals);
            }

            return breaks;
        }

        private static void AppendNurbsSegment(
            NurbsData nurbs,
            double startParameter,
            XYZ start,
            double endParameter,
            XYZ end,
            int depth,
            int maxSegments,
            ref int segmentCount,
            List<XYZ> points)
        {
            if (depth >= SplineMaxSubdivisionDepth || segmentCount >= maxSegments)
            {
                points.Add(end);
                return;
            }

            var u25 = startParameter + (endParameter - startParameter) * 0.25;
            var u50 = (startParameter + endParameter) * 0.5;
            var u75 = startParameter + (endParameter - startParameter) * 0.75;
            var p25 = EvaluateNurbs(nurbs, u25);
            var p50 = EvaluateNurbs(nurbs, u50);
            var p75 = EvaluateNurbs(nurbs, u75);
            if (!IsFiniteSplinePoint(p25) || !IsFiniteSplinePoint(p50) || !IsFiniteSplinePoint(p75))
                throw new InvalidOperationException("Spline evaluation produced a non-finite point.");

            var dx = end.X - start.X;
            var dy = end.Y - start.Y;
            var dz = end.Z - start.Z;
            var chordLength = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            var flatness = Math.Max(
                PointToSegmentDistance(p25, start, end),
                Math.Max(
                    PointToSegmentDistance(p50, start, end),
                    PointToSegmentDistance(p75, start, end)));
            var tolerance = Math.Max(Epsilon, chordLength * SplineFlatnessRatio);
            if (flatness <= tolerance)
            {
                points.Add(end);
                return;
            }

            segmentCount++;
            AppendNurbsSegment(nurbs, startParameter, start, u50, p50, depth + 1, maxSegments, ref segmentCount, points);
            AppendNurbsSegment(nurbs, u50, p50, endParameter, end, depth + 1, maxSegments, ref segmentCount, points);
        }

        internal static bool TryAdaptiveSplinePoints(Spline spline, out List<XYZ> points)
        {
            points = [];
            try
            {
                if (!TryPrepareNurbs(spline, out var nurbs))
                    return false;

                var breakpoints = BuildInitialBreakpoints(nurbs);
                var initialIntervals = breakpoints.Count - 1;
                var maxSegments = Math.Max(SplineMaxSegments, initialIntervals * 4);
                var segmentCount = initialIntervals;

                var start = EvaluateNurbs(nurbs, breakpoints[0]);
                if (!IsFiniteSplinePoint(start))
                    return false;
                points.Add(start);

                var current = start;
                for (var i = 1; i < breakpoints.Count; i++)
                {
                    var next = EvaluateNurbs(nurbs, breakpoints[i]);
                    if (!IsFiniteSplinePoint(next))
                        return false;
                    AppendNurbsSegment(
                        nurbs,
                        breakpoints[i - 1],
                        current,
                        breakpoints[i],
                        next,
                        0,
                        maxSegments,
                        ref segmentCount,
                        points);
                    current = next;
                }

                points = NormalizeSplinePoints(points);
                if (nurbs.Closed && points.Count > 2 && NearlySame(points[^1], points[0]))
                    points.RemoveAt(points.Count - 1);

                return points.Count >= 2;
            }
            catch (Exception)
            {
                points.Clear();
                return false;
            }
        }

        internal static List<XYZ> GetSplineFallbackPoints(IEnumerable<XYZ> controlPoints, IEnumerable<XYZ> fitPoints)
        {
            var controls = NormalizeSplinePoints(controlPoints);
            if (controls.Count >= 2)
                return controls;
            return NormalizeSplinePoints(fitPoints);
        }

        internal static bool AreSplinePointsUsable(Spline spline, IReadOnlyList<XYZ> points)
        {
            if (points.Count < 2 || points.Any(point => !IsFiniteSplinePoint(point)))
                return false;
            if (points.Count > 2 || spline.ControlPoints.Count < 3 || spline.IsClosed || spline.IsPeriodic)
                return true;

            var dx = points[^1].X - points[0].X;
            var dy = points[^1].Y - points[0].Y;
            var dz = points[^1].Z - points[0].Z;
            var chordLength = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            var tolerance = Math.Max(Epsilon, chordLength * SplineFlatnessRatio);
            return spline.ControlPoints
                .Where(IsFiniteSplinePoint)
                .All(controlPoint => PointToSegmentDistance(controlPoint, points[0], points[^1]) <= tolerance);
        }

        internal static List<XYZ> GetSplinePoints(Spline spline)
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

        internal static List<XYZ> GetSplinePoints(Hatch.BoundaryPath.Spline spline)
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
    }
}
