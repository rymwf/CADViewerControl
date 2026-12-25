// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using OpenTK.Graphics.OpenGL;

namespace CadViewer3D.Render.Passes
{
    /// <summary>
    /// Core-profile line raster helpers. Wide <see cref="GL.LineWidth"/> is often clamped to 1;
    /// opaque wireframe also disables blending so coverage does not darken into a black clear.
    /// </summary>
    internal static class LineRasterState
    {
        private static float _maxAliasedWidth = float.NaN;

        public static float MaxAliasedWidth
        {
            get
            {
                if (float.IsNaN(_maxAliasedWidth))
                {
                    var range = new float[2];
                    GL.GetFloat(GetPName.AliasedLineWidthRange, range);
                    _maxAliasedWidth = Math.Max(1f, range[1]);
                }

                return _maxAliasedWidth;
            }
        }

        public static void SetWidth(float desiredPixels)
        {
            GL.LineWidth(Math.Clamp(desiredPixels, 1f, MaxAliasedWidth));
        }

        /// <summary>
        /// Draws opaque line geometry without alpha blending against the cleared (black) buffer.
        /// Restores the previous blend enable state afterwards.
        /// </summary>
        public static void DrawOpaque(Action draw)
        {
            var blendWasEnabled = GL.IsEnabled(EnableCap.Blend);
            try
            {
                if (blendWasEnabled)
                    GL.Disable(EnableCap.Blend);
                draw();
            }
            finally
            {
                if (blendWasEnabled)
                    GL.Enable(EnableCap.Blend);
            }
        }

        /// <summary>Allows expanded strokes to pass when they exactly match a coplanar face depth.</summary>
        public static void DrawWithLequalDepth(Action draw)
        {
            GL.GetInteger(GetPName.DepthFunc, out var previousDepthFunction);
            try
            {
                GL.DepthFunc(DepthFunction.Lequal);
                draw();
            }
            finally
            {
                GL.DepthFunc((DepthFunction)previousDepthFunction);
            }
        }
    }
}
