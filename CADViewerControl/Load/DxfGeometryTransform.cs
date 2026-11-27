// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using CSMath;

namespace CadViewer3D.Load;

internal static class DxfGeometryTransform
{
    // ACadSharp stores planar coordinates in OCS with the entity normal stored separately.
    internal static XYZ OcsToWorld(XY point, XYZ normal, double elevation = 0) =>
        Matrix3.ArbitraryAxis(normal) * new XYZ(point.X, point.Y, elevation);

    internal static XYZ OcsToWorld(XYZ point, XYZ normal) =>
        Matrix3.ArbitraryAxis(normal) * point;

    internal static XYZ WorldToOcs(XYZ point, XYZ normal) =>
        Matrix3.ArbitraryAxis(normal).Transpose() * point;
}
