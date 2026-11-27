// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
namespace CadViewer3D.Load
{
    /// <summary>
    /// Maps a DXF lineweight, in hundredths of a millimetre, to zoom-invariant screen pixels.
    /// A world-space width would vanish when zoomed out; this keeps the stroke readable and
    /// still orders the standard table from 0.00 mm to 2.11 mm.
    /// </summary>
    internal static class LineweightMapping
    {
        internal const float HairlinePixels = 1f;

        /// <summary>Cap so 2.11 mm stays a stroke rather than a filled band.</summary>
        internal const float MaxPixels = 14f;

        // 0.01 mm adds 0.06 px: Default (0.25 mm) is 2.5 px, 2.11 mm is about 13.7 px.
        private const float PixelsPerHundredth = 0.06f;

        internal static float ToScreenPixels(int hundredthsOfMillimeter)
        {
            if (hundredthsOfMillimeter <= 0)
                return HairlinePixels;

            return Math.Clamp(
                HairlinePixels + hundredthsOfMillimeter * PixelsPerHundredth,
                HairlinePixels,
                MaxPixels);
        }
    }
}
