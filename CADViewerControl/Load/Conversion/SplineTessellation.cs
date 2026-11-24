using System.IO;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Extensions;
using ACadSharp.Tables;
using CSMath;
using GpuVector3 = OpenTK.Mathematics.Vector3;
using CadViewer3D.Mathematics;
using CadViewer3D.Render;
using CadViewer3D.Scene;
using SceneGraph = CadViewer3D.Scene.Scene;
using ViewerLayer = CadViewer3D.Scene.Layer;
using ViewerMesh = CadViewer3D.Scene.SceneGeometry;
using ViewerVertex = CadViewer3D.Scene.Vertex;

namespace CadViewer3D.Load
{

    internal static class SplineTessellation
    {
        private const double Epsilon = 1e-8;

        private const int SplineMaxSegments = 256;
        private const int SplineMaxSubdivisionDepth = 8;
        private const double SplineFlatnessRatio = 0.01;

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

        internal static void AppendSplineSegment(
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

        internal static bool TryAdaptiveSplinePoints(Spline spline, out List<XYZ> points)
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

            var chordLength = Math.Sqrt(
                Math.Pow(points[^1].X - points[0].X, 2) +
                Math.Pow(points[^1].Y - points[0].Y, 2) +
                Math.Pow(points[^1].Z - points[0].Z, 2));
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
