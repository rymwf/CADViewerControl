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
    }
}
