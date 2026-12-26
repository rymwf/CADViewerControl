// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using CSMath;

namespace CadViewer3D.Load;

internal static class DxfGeometryTransform
{
    private const double ArbitraryAxisThreshold = 1.0 / 64.0;
    private const double ZeroLengthEpsilon = 1e-12;

    // ACadSharp stores planar coordinates in OCS with the entity normal stored separately.
    // Compute directly from the orthonormal DXF Arbitrary Axis basis rather than CSMath.Matrix3
    // multiplication, which applies the transpose relative to its column-oriented constructor.
    internal static XYZ OcsToWorld(XY point, XYZ normal, double elevation = 0)
    {
        GetArbitraryAxisBasis(normal, out var axisX, out var axisY, out var axisZ);
        return new XYZ(
            axisX.X * point.X + axisY.X * point.Y + axisZ.X * elevation,
            axisX.Y * point.X + axisY.Y * point.Y + axisZ.Y * elevation,
            axisX.Z * point.X + axisY.Z * point.Y + axisZ.Z * elevation);
    }

    internal static XYZ OcsToWorld(XYZ point, XYZ normal)
    {
        GetArbitraryAxisBasis(normal, out var axisX, out var axisY, out var axisZ);
        return new XYZ(
            axisX.X * point.X + axisY.X * point.Y + axisZ.X * point.Z,
            axisX.Y * point.X + axisY.Y * point.Y + axisZ.Y * point.Z,
            axisX.Z * point.X + axisY.Z * point.Y + axisZ.Z * point.Z);
    }

    internal static XYZ WorldToOcs(XYZ point, XYZ normal)
    {
        GetArbitraryAxisBasis(normal, out var axisX, out var axisY, out var axisZ);
        return new XYZ(
            axisX.X * point.X + axisX.Y * point.Y + axisX.Z * point.Z,
            axisY.X * point.X + axisY.Y * point.Y + axisY.Z * point.Z,
            axisZ.X * point.X + axisZ.Y * point.Y + axisZ.Z * point.Z);
    }

    // Implements the Autodesk DXF Arbitrary Axis Algorithm with orthonormal basis vectors.
    // ACadSharp's Matrix3.ArbitraryAxis discards Normalize() return values on the struct XYZ.
    private static void GetArbitraryAxisBasis(XYZ normal, out XYZ axisX, out XYZ axisY, out XYZ axisZ)
    {
        var length = Math.Sqrt(normal.X * normal.X + normal.Y * normal.Y + normal.Z * normal.Z);
        if (!double.IsFinite(length) || length <= ZeroLengthEpsilon)
        {
            axisX = XYZ.AxisX;
            axisY = XYZ.AxisY;
            axisZ = XYZ.AxisZ;
            return;
        }

        axisZ = new XYZ(normal.X / length, normal.Y / length, normal.Z / length);
        if (Math.Abs(axisZ.X) < ZeroLengthEpsilon &&
            Math.Abs(axisZ.Y) < ZeroLengthEpsilon &&
            Math.Abs(axisZ.Z - 1.0) < ZeroLengthEpsilon)
        {
            axisX = XYZ.AxisX;
            axisY = XYZ.AxisY;
            axisZ = XYZ.AxisZ;
            return;
        }

        var reference = Math.Abs(axisZ.X) < ArbitraryAxisThreshold && Math.Abs(axisZ.Y) < ArbitraryAxisThreshold
            ? XYZ.AxisY
            : XYZ.AxisZ;

        axisX = NormalizeOrFallback(XYZ.Cross(reference, axisZ), XYZ.AxisX);
        axisY = NormalizeOrFallback(XYZ.Cross(axisZ, axisX), XYZ.AxisY);
    }

    private static XYZ NormalizeOrFallback(XYZ vector, XYZ fallback)
    {
        var length = Math.Sqrt(vector.X * vector.X + vector.Y * vector.Y + vector.Z * vector.Z);
        return double.IsFinite(length) && length > ZeroLengthEpsilon
            ? new XYZ(vector.X / length, vector.Y / length, vector.Z / length)
            : fallback;
    }
}
