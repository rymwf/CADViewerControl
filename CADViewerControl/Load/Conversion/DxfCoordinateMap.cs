// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using CSMath;
using CadViewer3D.Mathematics;

namespace CadViewer3D.Load
{
    internal static class DxfCoordinateMap
    {
        private const double Epsilon = 1e-8;

        [ThreadStatic]
        private static XYZ originOffset;

        internal static XYZ OriginOffset => originOffset;

        internal readonly struct OriginScope : IDisposable
        {
            private readonly XYZ previous;

            internal OriginScope(XYZ previous)
            {
                this.previous = previous;
            }

            public void Dispose()
            {
                originOffset = previous;
            }
        }

        internal static OriginScope PushOriginOffset(XYZ offset)
        {
            var previous = originOffset;
            originOffset = offset;
            return new OriginScope(previous);
        }

        internal static Vec3 Map(XYZ value) =>
            new(
                (float)(value.X - originOffset.X),
                (float)(value.Y - originOffset.Y),
                (float)(value.Z - originOffset.Z));

        internal static Vec3 MapVector(XYZ value) =>
            new((float)value.X, (float)value.Y, (float)value.Z);

        internal static Vec3 Map(XY value, XYZ normal, double elevation) =>
            Map(DxfGeometryTransform.OcsToWorld(value, normal, elevation));

        internal static Vec3 Map(XY value) =>
            new(
                (float)(value.X - originOffset.X),
                (float)(value.Y - originOffset.Y),
                (float)-originOffset.Z);

        internal static XYZ TransformOcsOffsetToWorld(double x, double y, XYZ normal)
        {
            if (Math.Abs(normal.X) <= Epsilon && Math.Abs(normal.Y) <= Epsilon)
                return new XYZ(normal.Z < 0 ? -x : x, y, 0);

            return DxfGeometryTransform.OcsToWorld(new XY(x, y), normal);
        }

        private static XYZ TransformPlanarOffsetToWorld(
            double x,
            double y,
            double rotation,
            XYZ normal)
        {
            var angle = Common.Deg2Rad(rotation);
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);
            var rotated = new XY(x * cos - y * sin, x * sin + y * cos);
            return TransformOcsOffsetToWorld(rotated.X, rotated.Y, normal);
        }

        internal static XYZ AddPlanarOffsetToWorld(
            XYZ origin,
            double x,
            double y,
            double rotation,
            XYZ normal)
        {
            var offset = TransformPlanarOffsetToWorld(x, y, rotation, normal);
            return new XYZ(origin.X + offset.X, origin.Y + offset.Y, origin.Z + offset.Z);
        }

        internal static bool SamePoint(XYZ a, XYZ b) =>
            Math.Abs(a.X - b.X) <= Epsilon && Math.Abs(a.Y - b.Y) <= Epsilon && Math.Abs(a.Z - b.Z) <= Epsilon;
    }
}
