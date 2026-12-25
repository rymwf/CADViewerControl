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
                GL.ColorMask(false, false, false, false);
                // Push face depth slightly away from the view so source edges lying on
                // the surface survive the hidden-line depth test instead of z-fighting.
                GL.Enable(EnableCap.PolygonOffsetFill);
                GL.PolygonOffset(1f, 1f);
                try
                {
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
                LineRasterState.SetWidth(1f);
                LineRasterState.DrawWithLequalDepth(() =>
                    LineRasterState.DrawOpaque(() =>
                        scene.Draw(renderer, frustum, plan.NativeLinesFilter)));
                LineRasterState.SetWidth(1f);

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
            if (xray || materialTransparency)
            {
                GL.DepthMask(false);
            }
            if (xray || materialTransparency || entityTransparency)
            {
                GL.Enable(EnableCap.Blend);
                GL.BlendFuncSeparate(
                    BlendingFactorSrc.SrcAlpha,
                    BlendingFactorDest.OneMinusSrcAlpha,
                    BlendingFactorSrc.One,
                    BlendingFactorDest.OneMinusSrcAlpha);
            }

            // Style-affected geometry only; annotation fills are drawn stably below.
            // Planar ordered ranges are omitted from chunk batches and drawn solely by WipeoutPass.
            // When model edges are overlaid, push face depth slightly away so edges lying on
            // the surface survive the depth test instead of z-fighting.
            var offsetFacesForEdges = plan.DrawModelEdges;
            if (offsetFacesForEdges)
            {
                GL.Enable(EnableCap.PolygonOffsetFill);
                GL.PolygonOffset(1f, 1f);
            }
            try
            {
                LineRasterState.DrawWithLequalDepth(() =>
                    scene.Draw(renderer, frustum, plan.FaceFilter(materialTransparency && scene.Data.HasWipeouts)));
            }
            finally
            {
                if (offsetFacesForEdges)
                {
                    GL.PolygonOffset(0f, 0f);
                    GL.Disable(EnableCap.PolygonOffsetFill);
                }
            }

            if (xray || materialTransparency)
            {
                GL.DepthMask(previousDepthWriteMask);
            }
            if (xray || materialTransparency || entityTransparency)
            {
                GL.BlendFuncSeparate(
                    (BlendingFactorSrc)previousBlendSourceRgb,
                    (BlendingFactorDest)previousBlendDestinationRgb,
                    (BlendingFactorSrc)previousBlendSourceAlpha,
                    (BlendingFactorDest)previousBlendDestinationAlpha);
                if (!blendWasEnabled)
                    GL.Disable(EnableCap.Blend);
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
            GL.DepthFunc(DepthFunction.Lequal);
            try
            {
                DrawFilledAnnotationFilter(
                    renderer,
                    scene,
                    frustum,
                    plan.AnnotationDescriptor,
                    plan.FilledAnnotationsFilter with { ExcludeWidePolylineFill = true });
                if (plan.ShowWidePolylineFill)
                {
                    DrawFilledAnnotationFilter(
                        renderer,
                        scene,
                        frustum,
                        plan.WidePolylineFillDescriptor,
                        plan.WidePolylineFillFilter);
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
            if (passDescriptor.FaceOpacity >= 0.999f)
            {
                LineRasterState.DrawOpaque(() => scene.Draw(renderer, frustum, filter));
                return;
            }

            var blendWasEnabled = GL.IsEnabled(EnableCap.Blend);
            GL.GetBoolean(GetPName.DepthWritemask, out var previousDepthWriteMask);
            GL.GetInteger(GetPName.BlendSrcRgb, out var previousBlendSourceRgb);
            GL.GetInteger(GetPName.BlendDstRgb, out var previousBlendDestinationRgb);
            GL.GetInteger(GetPName.BlendSrcAlpha, out var previousBlendSourceAlpha);
            GL.GetInteger(GetPName.BlendDstAlpha, out var previousBlendDestinationAlpha);
            try
            {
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
                if (!blendWasEnabled)
                    GL.Disable(EnableCap.Blend);
            }
        }
    }
}
