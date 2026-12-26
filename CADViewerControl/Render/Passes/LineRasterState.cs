// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using OpenTK.Graphics.OpenGL;

namespace CadViewer3D.Render.Passes
{
    /// <summary>
    /// Per-context OpenGL raster/depth/blend state cache. Eliminates redundant driver queries
    /// (GL.Get*/GL.IsEnabled) and isolates hardware capabilities such as max aliased line width
    /// per OpenGL context.
    /// </summary>
    internal sealed class RenderStateTracker
    {
        private float maxAliasedLineWidth = float.NaN;
        private bool synced;
        private bool depthTest;
        private bool depthMask = true;
        private DepthFunction depthFunc = DepthFunction.Less;
        private bool blend;
        private int blendSrcRgb = (int)BlendingFactorSrc.SrcAlpha;
        private int blendDstRgb = (int)BlendingFactorDest.OneMinusSrcAlpha;
        private int blendSrcAlpha = (int)BlendingFactorSrc.One;
        private int blendDstAlpha = (int)BlendingFactorDest.OneMinusSrcAlpha;
        private bool polygonOffsetFill;
        private float polygonOffsetFactor;
        private float polygonOffsetUnits;
        private float lineWidth = 1f;

        internal bool DepthTest => depthTest;
        internal bool DepthMask => depthMask;
        internal DepthFunction DepthFunc => depthFunc;
        internal bool Blend => blend;

        internal float MaxAliasedLineWidth
        {
            get
            {
                if (float.IsNaN(maxAliasedLineWidth))
                {
                    var range = new float[2];
                    GL.GetFloat(GetPName.AliasedLineWidthRange, range);
                    maxAliasedLineWidth = Math.Max(1f, range[1]);
                }

                return maxAliasedLineWidth;
            }
        }

        internal void BeginFrame()
        {
            if (!synced)
                SyncFromGl();
        }

        internal void Invalidate()
        {
            synced = false;
        }

        internal void EndFrame()
        {
            // Leave predictable defaults after FrameRenderer finishes.
            SetPolygonOffset(false);
            SetLineWidth(1f);
            SetDepthMask(true);
            SetDepthFunc(DepthFunction.Lequal);
            SetDepthTest(true);
            SetBlend(true);
            SetBlendFuncStandard();
        }

        private void SyncFromGl()
        {
            depthTest = GL.IsEnabled(EnableCap.DepthTest);
            GL.GetBoolean(GetPName.DepthWritemask, out depthMask);
            GL.GetInteger(GetPName.DepthFunc, out var df);
            depthFunc = (DepthFunction)df;
            blend = GL.IsEnabled(EnableCap.Blend);
            GL.GetInteger(GetPName.BlendSrcRgb, out blendSrcRgb);
            GL.GetInteger(GetPName.BlendDstRgb, out blendDstRgb);
            GL.GetInteger(GetPName.BlendSrcAlpha, out blendSrcAlpha);
            GL.GetInteger(GetPName.BlendDstAlpha, out blendDstAlpha);
            polygonOffsetFill = GL.IsEnabled(EnableCap.PolygonOffsetFill);
            GL.GetFloat(GetPName.PolygonOffsetFactor, out polygonOffsetFactor);
            GL.GetFloat(GetPName.PolygonOffsetUnits, out polygonOffsetUnits);
            GL.GetFloat(GetPName.LineWidth, out lineWidth);
            synced = true;
        }

        internal void SetDepthTest(bool enabled)
        {
            if (synced && depthTest == enabled)
                return;
            if (enabled)
                GL.Enable(EnableCap.DepthTest);
            else
                GL.Disable(EnableCap.DepthTest);
            depthTest = enabled;
        }

        internal void SetDepthMask(bool enabled)
        {
            if (synced && depthMask == enabled)
                return;
            GL.DepthMask(enabled);
            depthMask = enabled;
        }

        internal void SetDepthFunc(DepthFunction func)
        {
            if (synced && depthFunc == func)
                return;
            GL.DepthFunc(func);
            depthFunc = func;
        }

        internal void SetBlend(bool enabled)
        {
            if (synced && blend == enabled)
                return;
            if (enabled)
                GL.Enable(EnableCap.Blend);
            else
                GL.Disable(EnableCap.Blend);
            blend = enabled;
        }

        internal void SetBlendFuncStandard()
        {
            SetBlendFuncSeparate(
                (int)BlendingFactorSrc.SrcAlpha,
                (int)BlendingFactorDest.OneMinusSrcAlpha,
                (int)BlendingFactorSrc.One,
                (int)BlendingFactorDest.OneMinusSrcAlpha);
        }

        internal void SetBlendFuncSeparate(int srcRgb, int dstRgb, int srcAlpha, int dstAlpha)
        {
            if (synced &&
                blendSrcRgb == srcRgb &&
                blendDstRgb == dstRgb &&
                blendSrcAlpha == srcAlpha &&
                blendDstAlpha == dstAlpha)
                return;

            GL.BlendFuncSeparate(
                (BlendingFactorSrc)srcRgb,
                (BlendingFactorDest)dstRgb,
                (BlendingFactorSrc)srcAlpha,
                (BlendingFactorDest)dstAlpha);
            blendSrcRgb = srcRgb;
            blendDstRgb = dstRgb;
            blendSrcAlpha = srcAlpha;
            blendDstAlpha = dstAlpha;
        }

        internal void SetPolygonOffset(bool enabled, float factor = 0f, float units = 0f)
        {
            if (synced &&
                polygonOffsetFill == enabled &&
                polygonOffsetFactor == factor &&
                polygonOffsetUnits == units)
                return;

            if (enabled)
            {
                if (!synced || !polygonOffsetFill)
                    GL.Enable(EnableCap.PolygonOffsetFill);
                if (!synced || polygonOffsetFactor != factor || polygonOffsetUnits != units)
                    GL.PolygonOffset(factor, units);
            }
            else
            {
                if (!synced || polygonOffsetFactor != 0f || polygonOffsetUnits != 0f)
                    GL.PolygonOffset(0f, 0f);
                if (!synced || polygonOffsetFill)
                    GL.Disable(EnableCap.PolygonOffsetFill);
                factor = 0f;
                units = 0f;
            }

            polygonOffsetFill = enabled;
            polygonOffsetFactor = factor;
            polygonOffsetUnits = units;
        }

        internal void SetLineWidth(float desiredPixels)
        {
            var clamped = Math.Clamp(desiredPixels, 1f, MaxAliasedLineWidth);
            if (synced && lineWidth == clamped)
                return;
            GL.LineWidth(clamped);
            lineWidth = clamped;
        }

        internal readonly record struct BlendSnapshot(bool Enabled, int SrcRgb, int DstRgb, int SrcAlpha, int DstAlpha);

        internal BlendSnapshot CaptureBlend() => new(blend, blendSrcRgb, blendDstRgb, blendSrcAlpha, blendDstAlpha);

        internal void RestoreBlend(BlendSnapshot snapshot)
        {
            SetBlendFuncSeparate(snapshot.SrcRgb, snapshot.DstRgb, snapshot.SrcAlpha, snapshot.DstAlpha);
            SetBlend(snapshot.Enabled);
        }
    }

    /// <summary>
    /// Core-profile line raster helpers delegating to a per-context <see cref="RenderStateTracker"/>.
    /// Wide <see cref="GL.LineWidth"/> is often clamped to 1; opaque wireframe also disables blending
    /// so coverage does not darken into a black clear.
    /// </summary>
    internal static class LineRasterState
    {
        public static void SetWidth(RenderStateTracker state, float desiredPixels) =>
            state.SetLineWidth(desiredPixels);

        public static void DrawOpaque(RenderStateTracker state, Action draw)
        {
            var blendWasEnabled = state.Blend;
            try
            {
                if (blendWasEnabled)
                    state.SetBlend(false);
                draw();
            }
            finally
            {
                state.SetBlend(blendWasEnabled);
            }
        }

        public static void DrawWithLequalDepth(RenderStateTracker state, Action draw)
        {
            var previousDepthFunction = state.DepthFunc;
            try
            {
                state.SetDepthFunc(DepthFunction.Lequal);
                draw();
            }
            finally
            {
                state.SetDepthFunc(previousDepthFunction);
            }
        }
    }
}
