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
            var descriptor = plan.Descriptor;
            if (depthOnly)
            {
                try
                {
                    GL.ColorMask(false, false, false, false);
                    // Push face depth slightly away from the view so source edges lying on
                    // the surface survive the hidden-line depth test instead of z-fighting.
                    GL.Enable(EnableCap.PolygonOffsetFill);
                    GL.PolygonOffset(1f, 1f);
                    scene.Draw(renderer, frustum, plan.DepthPrepassFilter);
                }
                finally
                {
                    GL.PolygonOffset(0f, 0f);
                    GL.Disable(EnableCap.PolygonOffsetFill);
                    GL.ColorMask(true, true, true, true);
                }
                return;
            }

            if (!plan.DrawModelFaces)
            {
                // Wireframe / Hidden: non-planar CAD curves as native lines. Planar ordered
                // geometry is submitted only by WipeoutPass so draw order stays intact.
                // Shown lineweights are screen-space quads; GL.LineWidth stays a hairline.
                // Sketchy strokes are expanded by GraphicsPipelineSketchyLine, so native
                // lines (curves, annotations) keep the 1 px hairline in every style.
                GL.GetInteger(GetPName.DepthFunc, out var previousDepthFunc);
                var nativeBlendWasEnabled = GL.IsEnabled(EnableCap.Blend);
                GL.GetInteger(GetPName.BlendSrcRgb, out var nativeBlendSrcRgb);
                GL.GetInteger(GetPName.BlendDstRgb, out var nativeBlendDstRgb);
                GL.GetInteger(GetPName.BlendSrcAlpha, out var nativeBlendSrcAlpha);
                GL.GetInteger(GetPName.BlendDstAlpha, out var nativeBlendDstAlpha);
                try
                {
                    LineRasterState.SetWidth(1f);
                    GL.DepthFunc(DepthFunction.Lequal);
                    if (scene.Data.HasTransparentInstances)
                    {
                        GL.Enable(EnableCap.Blend);
                        GL.BlendFuncSeparate(
                            BlendingFactorSrc.SrcAlpha,
                            BlendingFactorDest.OneMinusSrcAlpha,
                            BlendingFactorSrc.One,
                            BlendingFactorDest.OneMinusSrcAlpha);
                        scene.Draw(renderer, frustum, plan.NativeLinesFilter);
                    }
                    else
                    {
                        if (nativeBlendWasEnabled)
                            GL.Disable(EnableCap.Blend);
                        scene.Draw(renderer, frustum, plan.NativeLinesFilter);
                    }
                }
                finally
                {
                    GL.DepthFunc((DepthFunction)previousDepthFunc);
                    GL.BlendFuncSeparate(
                        (BlendingFactorSrc)nativeBlendSrcRgb,
                        (BlendingFactorDest)nativeBlendDstRgb,
                        (BlendingFactorSrc)nativeBlendSrcAlpha,
                        (BlendingFactorDest)nativeBlendDstAlpha);
                    if (nativeBlendWasEnabled)
                        GL.Enable(EnableCap.Blend);
                    else
                        GL.Disable(EnableCap.Blend);
                    LineRasterState.SetWidth(1f);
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
            var blendWasEnabled = GL.IsEnabled(EnableCap.Blend);
            GL.GetBoolean(GetPName.DepthWritemask, out var previousDepthWriteMask);
            GL.GetInteger(GetPName.BlendSrcRgb, out var previousBlendSourceRgb);
            GL.GetInteger(GetPName.BlendDstRgb, out var previousBlendDestinationRgb);
            GL.GetInteger(GetPName.BlendSrcAlpha, out var previousBlendSourceAlpha);
            GL.GetInteger(GetPName.BlendDstAlpha, out var previousBlendDestinationAlpha);
            var offsetFacesForEdges = plan.DrawModelEdges;
            var deferWidePolylineOutline = plan.ShowWidePolylineFill && plan.ShowWidePolylineOutline;

            try
            {
                // Style-affected geometry only; annotation fills are drawn stably below.
                // Planar ordered ranges are omitted from chunk batches and drawn solely by WipeoutPass.
                // When model edges are overlaid, push face depth slightly away so edges lying on
                // the surface survive the depth test instead of z-fighting.
                if (offsetFacesForEdges)
                {
                    GL.Enable(EnableCap.PolygonOffsetFill);
                    GL.PolygonOffset(1f, 1f);
                }

                var baseFaceFilter = deferWidePolylineOutline
                    ? plan.FaceFilter() with { ExcludeWidePolylineOutline = true }
                    : plan.FaceFilter();
                GL.GetInteger(GetPName.DepthFunc, out var previousDepthFunc);
                try
                {
                    GL.DepthFunc(DepthFunction.Lequal);
                    if (xray)
                    {
                        GL.DepthMask(false);
                        EnableAlphaBlend();
                        scene.Draw(renderer, frustum, baseFaceFilter);
                    }
                    else if (materialTransparency)
                    {
                        // Draw opaque faces with depth writes enabled first, then transparent material faces
                        // without depth writes so opaque 3D solids occlude properly and never vanish with wipeouts.
                        GL.DepthMask(previousDepthWriteMask);
                        if (entityTransparency)
                            EnableAlphaBlend();
                        var opaqueFilter = plan.FaceFilter(transparentMaterialFilter: false);
                        var transparentFilter = plan.FaceFilter(transparentMaterialFilter: true);
                        if (deferWidePolylineOutline)
                        {
                            opaqueFilter = opaqueFilter with { ExcludeWidePolylineOutline = true };
                            transparentFilter = transparentFilter with { ExcludeWidePolylineOutline = true };
                        }
                        scene.Draw(renderer, frustum, opaqueFilter);

                        GL.DepthMask(false);
                        EnableAlphaBlend();
                        scene.Draw(renderer, frustum, transparentFilter);
                    }
                    else
                    {
                        if (entityTransparency)
                            EnableAlphaBlend();
                        scene.Draw(renderer, frustum, baseFaceFilter);
                    }
                }
                finally
                {
                    GL.DepthFunc((DepthFunction)previousDepthFunc);
                }
            }
            finally
            {
                if (offsetFacesForEdges)
                {
                    GL.PolygonOffset(0f, 0f);
                    GL.Disable(EnableCap.PolygonOffsetFill);
                }
                GL.DepthMask(previousDepthWriteMask);
                GL.BlendFuncSeparate(
                    (BlendingFactorSrc)previousBlendSourceRgb,
                    (BlendingFactorDest)previousBlendDestinationRgb,
                    (BlendingFactorSrc)previousBlendSourceAlpha,
                    (BlendingFactorDest)previousBlendDestinationAlpha);
                if (blendWasEnabled)
                    GL.Enable(EnableCap.Blend);
                else
                    GL.Disable(EnableCap.Blend);
                LineRasterState.SetWidth(1f);
            }

            static void EnableAlphaBlend()
            {
                GL.Enable(EnableCap.Blend);
                GL.BlendFuncSeparate(
                    BlendingFactorSrc.SrcAlpha,
                    BlendingFactorDest.OneMinusSrcAlpha,
                    BlendingFactorSrc.One,
                    BlendingFactorDest.OneMinusSrcAlpha);
            }

            LineRasterState.SetWidth(1f);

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
            var descriptor = plan.Descriptor;
            GL.GetInteger(GetPName.DepthFunc, out var previousDepthFunction);
            try
            {
                GL.DepthFunc(DepthFunction.Lequal);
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
                        {
                            GL.Enable(EnableCap.PolygonOffsetFill);
                            GL.PolygonOffset(1f, 1f);
                        }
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
                        {
                            GL.PolygonOffset(0f, 0f);
                            GL.Disable(EnableCap.PolygonOffsetFill);
                        }
                    }

                    if (plan.DrawModelFaces && plan.ShowWidePolylineOutline)
                    {
                        var blendWasEnabled = GL.IsEnabled(EnableCap.Blend);
                        GL.GetInteger(GetPName.BlendSrcRgb, out var prevBlendSrcRgb);
                        GL.GetInteger(GetPName.BlendDstRgb, out var prevBlendDstRgb);
                        GL.GetInteger(GetPName.BlendSrcAlpha, out var prevBlendSrcAlpha);
                        GL.GetInteger(GetPName.BlendDstAlpha, out var prevBlendDstAlpha);
                        try
                        {
                            renderer.Pipelines.ApplyDescriptor(descriptor);
                            LineRasterState.SetWidth(1f);
                            if (descriptor.FaceOpacity < 0.999f || scene.Data.HasTransparentInstances)
                            {
                                GL.Enable(EnableCap.Blend);
                                GL.BlendFuncSeparate(
                                    BlendingFactorSrc.SrcAlpha,
                                    BlendingFactorDest.OneMinusSrcAlpha,
                                    BlendingFactorSrc.One,
                                    BlendingFactorDest.OneMinusSrcAlpha);
                            }
                            else if (blendWasEnabled)
                            {
                                GL.Disable(EnableCap.Blend);
                            }
                            scene.Draw(renderer, frustum, plan.WidePolylineOutlineFilter);
                        }
                        finally
                        {
                            GL.BlendFuncSeparate(
                                (BlendingFactorSrc)prevBlendSrcRgb,
                                (BlendingFactorDest)prevBlendDstRgb,
                                (BlendingFactorSrc)prevBlendSrcAlpha,
                                (BlendingFactorDest)prevBlendDstAlpha);
                            if (blendWasEnabled)
                                GL.Enable(EnableCap.Blend);
                            else
                                GL.Disable(EnableCap.Blend);
                            LineRasterState.SetWidth(1f);
                        }
                    }
                }
            }
            finally
            {
                GL.DepthFunc((DepthFunction)previousDepthFunction);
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
            renderer.Pipelines.ApplyDescriptor(passDescriptor);
            var translucent = passDescriptor.FaceOpacity < 0.999f;
            if (!translucent && !scene.Data.HasTransparentInstances && scene.Data.ImageTextures.Count == 0)
            {
                var blendWasEnabled = GL.IsEnabled(EnableCap.Blend);
                try
                {
                    if (blendWasEnabled)
                        GL.Disable(EnableCap.Blend);
                    scene.Draw(renderer, frustum, filter);
                }
                finally
                {
                    if (blendWasEnabled)
                        GL.Enable(EnableCap.Blend);
                    else
                        GL.Disable(EnableCap.Blend);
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
            var blendWasEnabled = GL.IsEnabled(EnableCap.Blend);
            GL.GetBoolean(GetPName.DepthWritemask, out var previousDepthWriteMask);
            GL.GetInteger(GetPName.BlendSrcRgb, out var previousBlendSourceRgb);
            GL.GetInteger(GetPName.BlendDstRgb, out var previousBlendDestinationRgb);
            GL.GetInteger(GetPName.BlendSrcAlpha, out var previousBlendSourceAlpha);
            GL.GetInteger(GetPName.BlendDstAlpha, out var previousBlendDestinationAlpha);
            try
            {
                if (disableDepthWrite)
                    GL.DepthMask(false);
                GL.Enable(EnableCap.Blend);
                GL.BlendFuncSeparate(
                    BlendingFactorSrc.SrcAlpha,
                    BlendingFactorDest.OneMinusSrcAlpha,
                    BlendingFactorSrc.One,
                    BlendingFactorDest.OneMinusSrcAlpha);
                scene.Draw(renderer, frustum, filter);
            }
            finally
            {
                GL.DepthMask(previousDepthWriteMask);
                GL.BlendFuncSeparate(
                    (BlendingFactorSrc)previousBlendSourceRgb,
                    (BlendingFactorDest)previousBlendDestinationRgb,
                    (BlendingFactorSrc)previousBlendSourceAlpha,
                    (BlendingFactorDest)previousBlendDestinationAlpha);
                if (blendWasEnabled)
                    GL.Enable(EnableCap.Blend);
                else
                    GL.Disable(EnableCap.Blend);
            }
        }
    }
}
