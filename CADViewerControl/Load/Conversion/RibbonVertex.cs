// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using CSMath;

namespace CadViewer3D.Load
{
    /// <summary>Source ribbon sample for width-bearing polyline bake / INSERT retessellation.</summary>
    internal readonly record struct RibbonVertex(XY Location, double Bulge, double StartWidth, double EndWidth);
}
