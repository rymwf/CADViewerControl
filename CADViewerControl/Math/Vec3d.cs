// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
namespace CadViewer3D.Mathematics
{
    /// <summary>Double-precision 3D vector used for RTC world-origin rebasing.</summary>
    internal readonly record struct Vec3d(double X, double Y, double Z)
    {
        internal static readonly Vec3d Zero = new(0.0, 0.0, 0.0);

        internal bool IsZero => X == 0.0 && Y == 0.0 && Z == 0.0;
    }
}
