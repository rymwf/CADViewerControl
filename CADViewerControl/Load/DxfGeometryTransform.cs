// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using CSMath;

namespace CadViewer3D.Load;

internal static class DxfGeometryTransform
{
    private const double ArbitraryAxisThreshold = 1.0 / 64.0;
    private const double ZeroLengthEpsilon = 1e-12;

    // ACadSharp stores planar coordinates in OCS with the entity normal stored separately.
    internal static XYZ OcsToWorld(XY point, XYZ normal, double elevation = 0) =>
        CreateArbitraryAxis(normal) * new XYZ(point.X, point.Y, elevation);

    internal static XYZ OcsToWorld(XYZ point, XYZ normal) =>
        CreateArbitraryAxis(normal) * point;

    internal static XYZ WorldToOcs(XYZ point, XYZ normal) =>
        Transpose(CreateArbitraryAxis(normal)) * point;

    // ACadSharp's Matrix3.Transpose() passes arguments in the constructor's row-major order,
    // returning an identical copy instead of transposing.
    private static Matrix3 Transpose(Matrix3 matrix) =>
        new(
            matrix.M00, matrix.M01, matrix.M02,
            matrix.M10, matrix.M11, matrix.M12,
            matrix.M20, matrix.M21, matrix.M22);

    // Implements the Autodesk DXF Arbitrary Axis Algorithm with orthonormal basis vectors.
    // ACadSharp's Matrix3.ArbitraryAxis discards Normalize() return values on the struct XYZ.
    private static Matrix3 CreateArbitraryAxis(XYZ normal)
    {
        var length = Math.Sqrt(normal.X * normal.X + normal.Y * normal.Y + normal.Z * normal.Z);
        if (!double.IsFinite(length) || length <= ZeroLengthEpsilon)
            return Matrix3.Identity;

        var zAxis = new XYZ(normal.X / length, normal.Y / length, normal.Z / length);
        if (Math.Abs(zAxis.X) < ZeroLengthEpsilon &&
            Math.Abs(zAxis.Y) < ZeroLengthEpsilon &&
            Math.Abs(zAxis.Z - 1.0) < ZeroLengthEpsilon)
            return Matrix3.Identity;

        var reference = Math.Abs(zAxis.X) < ArbitraryAxisThreshold && Math.Abs(zAxis.Y) < ArbitraryAxisThreshold
            ? XYZ.AxisY
            : XYZ.AxisZ;

        var aX = NormalizeOrFallback(XYZ.Cross(reference, zAxis), XYZ.AxisX);
        var aY = NormalizeOrFallback(XYZ.Cross(zAxis, aX), XYZ.AxisY);
        return new Matrix3(aX.X, aY.X, zAxis.X, aX.Y, aY.Y, zAxis.Y, aX.Z, aY.Z, zAxis.Z);
    }

    private static XYZ NormalizeOrFallback(XYZ vector, XYZ fallback)
    {
        var length = Math.Sqrt(vector.X * vector.X + vector.Y * vector.Y + vector.Z * vector.Z);
        return double.IsFinite(length) && length > ZeroLengthEpsilon
            ? new XYZ(vector.X / length, vector.Y / length, vector.Z / length)
            : fallback;
    }
}
