// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
namespace CadViewer3D.Render
{
    internal readonly record struct NavigationCompassBounds(int X, int Top, int Width, int Height)
    {
        public int Bottom(int viewportHeight) => viewportHeight - Top - Height;

        public bool Contains(float x, float y) =>
            x >= X && x < X + Width && y >= Top && y < Top + Height;
    }

    internal static class NavigationCompassLayout
    {
        internal const float DefaultSizeDip = 96f;
        internal const float MarginDip = 12f;
        internal const float MinimumSizeDip = 48f;

        internal static bool TryCreate(
            int viewportWidthPixels,
            int viewportHeightPixels,
            float dpiScaleX,
            float dpiScaleY,
            out NavigationCompassBounds bounds)
        {
            bounds = default;
            if (viewportWidthPixels <= 0 || viewportHeightPixels <= 0 ||
                !float.IsFinite(dpiScaleX) || !float.IsFinite(dpiScaleY) ||
                dpiScaleX <= 0f || dpiScaleY <= 0f)
            {
                return false;
            }

            var viewportWidthDip = viewportWidthPixels / dpiScaleX;
            var viewportHeightDip = viewportHeightPixels / dpiScaleY;
            var sizeDip = Math.Min(
                DefaultSizeDip,
                Math.Min(viewportWidthDip - MarginDip * 2f, viewportHeightDip - MarginDip * 2f));
            if (!float.IsFinite(sizeDip) || sizeDip < MinimumSizeDip)
                return false;

            var xDip = viewportWidthDip - MarginDip - sizeDip;
            var topDip = MarginDip;
            var x = (int)MathF.Round(xDip * dpiScaleX);
            var top = (int)MathF.Round(topDip * dpiScaleY);
            var width = (int)MathF.Round(sizeDip * dpiScaleX);
            var height = (int)MathF.Round(sizeDip * dpiScaleY);

            x = Math.Clamp(x, 0, viewportWidthPixels - 1);
            top = Math.Clamp(top, 0, viewportHeightPixels - 1);
            width = Math.Clamp(width, 1, viewportWidthPixels - x);
            height = Math.Clamp(height, 1, viewportHeightPixels - top);
            bounds = new NavigationCompassBounds(x, top, width, height);
            return true;
        }
    }
}
