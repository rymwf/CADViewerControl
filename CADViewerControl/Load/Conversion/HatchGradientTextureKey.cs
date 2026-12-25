// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
namespace CadViewer3D.Load
{
    internal readonly record struct HatchGradientTextureKey(
        string Name,
        uint FirstColor,
        uint SecondColor,
        bool Shifted,
        double CenteredPosition,
        double MaximumOffsetFraction,
        double RadialStartTangent,
        double RadialEndTangent,
        double FirstStop = 0.0,
        double SecondStop = 1.0);
}
