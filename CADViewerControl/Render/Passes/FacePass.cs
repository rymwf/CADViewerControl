// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using OpenTK.Graphics.OpenGL;
using CadViewer3D.Render.VisualStyles;
using CadViewer3D.Scene;
using SceneData = CadViewer3D.Scene.Scene;

namespace CadViewer3D.Render.Passes
{
    internal static class FacePass
    {
        public static void Execute(RendererContext renderer, RenderScene scene, ViewFrustum frustum, StyleRenderPlan plan, bool depthOnly)
        {
            var state = renderer.State;
            var descriptor = plan.EffectiveDescriptor;
            if (depthOnly)
            {
                try
                {
                    GL.ColorMask(false, false, false, false);
                    state.SetDepthMask(true);
                    state.SetDepthTest(true);
                    // Push face depth slightly away from the view so source edges lying on
                    // the surface survive the hidden-line depth test instead of z-fighting.
                    state.SetPolygonOffset(true, 1f, 1f);
                    scene.Draw(renderer, frustum, plan.DepthPrepassFilter);
                }
                finally
                {
                    state.SetPolygonOffset(false);
                    GL.ColorMask(true, true, true, true);
                }
                return;
            }

            if (!plan.DrawModelFaces)
            {
                // Wireframe / Hidden / Sketchy: non-planar CAD curves as native lines. Planar ordered
                // geometry is submitted only by WipeoutPass so draw order stays intact.
                // Shown lineweights are screen-space quads; GL.LineWidth stays a hairline.
                // Sketchy strokes are expanded by GraphicsPipelineSketchyLine, so native
                // lines (curves, annotations) keep the 1 px hairline in every style.
                var previousDepthFunc = state.DepthFunc;
                var previousBlend = state.CaptureBlend();
                try
                {
                    state.SetLineWidth(1f);
                    state.SetDepthFunc(DepthFunction.Lequal);
                    if (scene.Data.HasTransparentInstances)
                    {
                        state.SetBlend(true);
                        state.SetBlendFuncStandard();
                        scene.Draw(renderer, frustum, plan.NativeLinesFilter);
                    }
                    else
                    {
                        state.SetBlend(false);
                        scene.Draw(renderer, frustum, plan.NativeLinesFilter);
                    }
                }
                finally
                {
                    state.SetDepthFunc(previousDepthFunc);
                    state.RestoreBlend(previousBlend);
                    state.SetLineWidth(1f);
                }

                // TEXT/MTEXT stay filled and unstyled (no sketchy / x-ray) in every mode.
                // Planar annotation fills are omitted from chunk batches and drawn by WipeoutPass;
                // this pass still covers any non-planar annotation geometry.
                DrawFilledAnnotations(renderer, scene, frustum, plan);
                return;
            }

            var xray = descriptor.FaceOpacity < 0.999f;
            var materialTransparency = descriptor.LightingModel == LightingModel.Material && scene.Data.HasTransparentMaterials;
            var entityTransparency = scene.Data.HasTransparentInstances;
            var previousBlendState = state.CaptureBlend();
            var previousDepthWriteMask = state.DepthMask;
            var previousDepthFuncState = state.DepthFunc;
            var offsetFacesForEdges = plan.DrawModelEdges;
            var deferWidePolylineOutline = plan.ShowWidePolylineFill && plan.ShowWidePolylineOutline;

            try
            {
                // Style-affected geometry only; annotation fills are drawn stably below.
                // Planar ordered ranges are omitted from chunk batches and drawn solely by WipeoutPass.
                // When model edges are overlaid, push face depth slightly away so edges lying on
                // the surface survive the depth test instead of z-fighting.
                if (offsetFacesForEdges)
                    state.SetPolygonOffset(true, 1f, 1f);

                var baseFaceFilter = deferWidePolylineOutline
                    ? plan.FaceFilter() with { ExcludeWidePolylineOutline = true }
                    : plan.FaceFilter();
                state.SetDepthFunc(DepthFunction.Lequal);
                if (xray)
                {
                    state.SetDepthMask(false);
                    state.SetBlend(true);
                    state.SetBlendFuncStandard();
                    scene.Draw(renderer, frustum, baseFaceFilter);
                }
                else if (materialTransparency || entityTransparency)
                {
                    // Draw opaque faces with depth writes enabled first, then transparent material
                    // or entity-transparency faces without depth writes so opaque 3D solids occlude
                    // properly and transparent geometry never hides objects behind it.
                    state.SetDepthMask(previousDepthWriteMask);
                    state.SetBlend(false);
                    var opaqueFilter = baseFaceFilter with
                    {
                        AnyTransparentFilter = false,
                        IncludeMaterialTransparencyInFilter = materialTransparency
                    };
                    var transparentFilter = baseFaceFilter with
                    {
                        AnyTransparentFilter = true,
                        IncludeMaterialTransparencyInFilter = materialTransparency
                    };
                    scene.Draw(renderer, frustum, opaqueFilter);

                    state.SetDepthMask(false);
                    state.SetBlend(true);
                    state.SetBlendFuncStandard();
                    scene.Draw(renderer, frustum, transparentFilter);
                }
                else
                {
                    state.SetBlend(false);
                    scene.Draw(renderer, frustum, baseFaceFilter);
                }
            }
            finally
            {
                state.SetDepthFunc(previousDepthFuncState);
                if (offsetFacesForEdges)
                    state.SetPolygonOffset(false);
                state.SetDepthMask(previousDepthWriteMask);
                state.RestoreBlend(previousBlendState);
                state.SetLineWidth(1f);
            }

            state.SetLineWidth(1f);

            DrawFilledAnnotations(renderer, scene, frustum, plan);
        }

        /// <summary>
        /// Glyph fills keep entity color across visual styles: no lighting, wireframe
        /// edges, sketchy jitter, or x-ray opacity. Drawn opaque so SrcAlpha blend
        /// into the transparent/black clear does not darken ACI colors.
        /// Wide polyline ribbon fills follow the style face opacity instead.
        /// </summary>
        private static void DrawFilledAnnotations(
            RendererContext renderer,
            RenderScene scene,
            ViewFrustum frustum,
            StyleRenderPlan plan)
        {
            var state = renderer.State;
            var descriptor = plan.EffectiveDescriptor;
            var previousDepthFunction = state.DepthFunc;
            try
            {
                state.SetDepthFunc(DepthFunction.Lequal);
                DrawFilledAnnotationFilter(
                    renderer,
                    scene,
                    frustum,
                    plan.AnnotationDescriptor,
                    plan.FilledAnnotationsFilter with { ExcludeWidePolylineFill = true });
                if (plan.ShowWidePolylineFill)
                {
                    try
                    {
                        if (plan.ShowWidePolylineOutline)
                            state.SetPolygonOffset(true, 1f, 1f);
                        DrawFilledAnnotationFilter(
                            renderer,
                            scene,
                            frustum,
                            plan.WidePolylineFillDescriptor,
                            plan.WidePolylineFillFilter);
                    }
                    finally
                    {
                        if (plan.ShowWidePolylineOutline)
                            state.SetPolygonOffset(false);
                    }

                    if (plan.DrawModelFaces && plan.ShowWidePolylineOutline)
                    {
                        var previousBlend = state.CaptureBlend();
                        try
                        {
                            renderer.Pipelines.ApplyDescriptor(descriptor);
                            state.SetLineWidth(1f);
                            if (descriptor.FaceOpacity < 0.999f || scene.Data.HasTransparentInstances)
                            {
                                state.SetBlend(true);
                                state.SetBlendFuncStandard();
                            }
                            else
                            {
                                state.SetBlend(false);
                            }
                            scene.Draw(renderer, frustum, plan.WidePolylineOutlineFilter);
                        }
                        finally
                        {
                            state.RestoreBlend(previousBlend);
                            state.SetLineWidth(1f);
                        }
                    }
                }
            }
            finally
            {
                state.SetDepthFunc(previousDepthFunction);
                renderer.Pipelines.ApplyDescriptor(descriptor);
            }
        }

        private static void DrawFilledAnnotationFilter(
            RendererContext renderer,
            RenderScene scene,
            ViewFrustum frustum,
            VisualStyleDescriptor passDescriptor,
            SceneData.SceneDrawFilter filter)
        {
            var state = renderer.State;
            renderer.Pipelines.ApplyDescriptor(passDescriptor);
            var translucent = passDescriptor.FaceOpacity < 0.999f;
            if (!translucent && !scene.Data.HasTransparentInstances && scene.Data.ImageTextures.Count == 0)
            {
                var previousBlend = state.CaptureBlend();
                try
                {
                    state.SetBlend(false);
                    scene.Draw(renderer, frustum, filter);
                }
                finally
                {
                    state.RestoreBlend(previousBlend);
                }
                return;
            }

            if (!translucent && scene.Data.HasTransparentInstances)
            {
                var previousBlend = state.CaptureBlend();
                var previousDepthMask = state.DepthMask;
                try
                {
                    var opaqueFilter = filter with { TransparentEntityFilter = false };
                    var transparentFilter = filter with { TransparentEntityFilter = true };
                    if (scene.Data.ImageTextures.Count == 0)
                    {
                        state.SetBlend(false);
                    }
                    else
                    {
                        state.SetBlend(true);
                        state.SetBlendFuncStandard();
                    }
                    state.SetDepthMask(previousDepthMask);
                    scene.Draw(renderer, frustum, opaqueFilter);

                    state.SetDepthMask(false);
                    state.SetBlend(true);
                    state.SetBlendFuncStandard();
                    scene.Draw(renderer, frustum, transparentFilter);
                }
                finally
                {
                    state.SetDepthMask(previousDepthMask);
                    state.RestoreBlend(previousBlend);
                }
                return;
            }

            DrawWithAlphaBlend(renderer, scene, frustum, filter, disableDepthWrite: translucent);
        }

        private static void DrawWithAlphaBlend(
            RendererContext renderer,
            RenderScene scene,
            ViewFrustum frustum,
            SceneData.SceneDrawFilter filter,
            bool disableDepthWrite)
        {
            var state = renderer.State;
            var previousBlend = state.CaptureBlend();
            var previousDepthWriteMask = state.DepthMask;
            try
            {
                if (disableDepthWrite)
                    state.SetDepthMask(false);
                state.SetBlend(true);
                state.SetBlendFuncStandard();
                scene.Draw(renderer, frustum, filter);
            }
            finally
            {
                state.SetDepthMask(previousDepthWriteMask);
                state.RestoreBlend(previousBlend);
            }
        }
    }
}
