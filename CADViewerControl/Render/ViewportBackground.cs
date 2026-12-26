// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using CadViewer3D.Mathematics;
using MediaColor = System.Windows.Media.Color;

namespace CadViewer3D.Render
{
    /// <summary>Shared viewport background used by both frame clearing and WIPEOUT masks.</summary>
    internal static class ViewportBackground
    {
        internal static readonly MediaColor DefaultColor = MediaColor.FromRgb(33, 40, 48);

        internal static uint DefaultPackedColor => PackColor(DefaultColor);

        internal static uint PackColor(MediaColor color) =>
            Common.PackUnorm4x8(color.R, color.G, color.B, 255);

        internal static bool IsLightBackground(MediaColor background)
        {
            static float Linear(byte channel)
            {
                var value = channel / 255f;
                return value <= 0.04045f
                    ? value / 12.92f
                    : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);
            }

            var luminance = 0.2126f * Linear(background.R)
                + 0.7152f * Linear(background.G)
                + 0.0722f * Linear(background.B);
            return luminance >= 0.18f;
        }

        internal static uint? ResolveEdgeColorOverride(uint? edgeColorOverride, MediaColor background) =>
            ResolveEdgeColorOverride(edgeColorOverride, IsLightBackground(background));

        internal static uint? ResolveEdgeColorOverride(uint? edgeColorOverride, bool isLightBackground)
        {
            if (isLightBackground && edgeColorOverride is uint color && (color & 0x00FFFFFFu) == 0x00FFFFFFu)
                return color & 0xFF000000u;
            return edgeColorOverride;
        }
    }
}
