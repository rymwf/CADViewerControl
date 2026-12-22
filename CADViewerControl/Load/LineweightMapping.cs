// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
namespace CadViewer3D.Load
{
    /// <summary>
    /// Maps a DXF lineweight, in hundredths of a millimetre, to zoom-invariant screen pixels.
    /// AutoCAD model space keeps these pixel widths fixed regardless of zoom.
    /// </summary>
    internal static class LineweightMapping
    {
        internal const float HairlinePixels = 1f;

        /// <summary>Widest model-space stroke, matching AutoCAD's 1.58-2.11 mm steps.</summary>
        internal const float MaxPixels = 15f;

        // Measured in AutoCAD 2026 at 96 DPI with the default display scale:
        // 0.00-0.25 mm -> 1 px, 0.30-0.35 -> 3 px, 0.40-0.53 -> 5 px, 0.60-0.70 -> 7 px,
        // 0.80-0.90 -> 9 px, 1.00-1.06 -> 11 px, 1.20-1.40 -> 13 px, 1.58-2.11 -> 15 px.
        internal static float ToScreenPixels(int hundredthsOfMillimeter) =>
            hundredthsOfMillimeter switch
            {
                <= 25 => HairlinePixels,
                <= 35 => 3f,
                <= 53 => 5f,
                <= 70 => 7f,
                <= 90 => 9f,
                <= 106 => 11f,
                <= 140 => 13f,
                _ => MaxPixels
            };
    }
}
