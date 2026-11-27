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
        public static void Execute(RendererContext renderer, RenderScene scene, ViewFrustum frustum, VisualStyleDescriptor descriptor, bool depthOnly)
        {
            if (depthOnly)
            {
                GL.ColorMask(false, false, false, false);
                scene.Draw(renderer, frustum, SceneData.SceneDrawFilter.SolidFacesOnly with
                {
                    ExcludeFace3DFill = !descriptor.ShowFace3DFill,
                    ExcludeSurfaceMeshFill = !descriptor.ShowSurfaceMeshFill
                });
                GL.ColorMask(true, true, true, true);
                return;
            }

            if (descriptor.FaceMode == FaceMode.None)
            {
                // Wireframe / Hidden: non-planar CAD curves as native lines. Planar ordered
                // geometry is submitted only by WipeoutPass so draw order stays intact.
                // Shown lineweights are screen-space quads; GL.LineWidth stays a hairline.
                LineRasterState.SetWidth(1f);
                LineRasterState.DrawWithLequalDepth(() =>
                    LineRasterState.DrawOpaque(() =>
                        scene.Draw(renderer, frustum, SceneData.SceneDrawFilter.NativeLinesOnly)));
                LineRasterState.SetWidth(1f);

                // TEXT/MTEXT stay filled and unstyled (no sketchy / x-ray) in every mode.
                // Planar annotation fills are omitted from chunk batches and drawn by WipeoutPass;
                // this pass still covers any non-planar annotation geometry.
                DrawFilledAnnotations(renderer, scene, frustum, descriptor);
                return;
            }

            var xray = descriptor.FaceOpacity < 0.999f;
            var materialTransparency = descriptor.LightingModel == LightingModel.Material && scene.Data.HasTransparentMaterials;
            var blendWasEnabled = GL.IsEnabled(EnableCap.Blend);
            GL.GetBoolean(GetPName.DepthWritemask, out var previousDepthWriteMask);
            GL.GetInteger(GetPName.BlendSrcRgb, out var previousBlendSourceRgb);
            GL.GetInteger(GetPName.BlendDstRgb, out var previousBlendDestinationRgb);
            GL.GetInteger(GetPName.BlendSrcAlpha, out var previousBlendSourceAlpha);
            GL.GetInteger(GetPName.BlendDstAlpha, out var previousBlendDestinationAlpha);
            if (xray || materialTransparency)
            {
                GL.DepthMask(false);
                GL.Enable(EnableCap.Blend);
                GL.BlendFuncSeparate(
                    BlendingFactorSrc.SrcAlpha,
                    BlendingFactorDest.OneMinusSrcAlpha,
                    BlendingFactorSrc.One,
                    BlendingFactorDest.OneMinusSrcAlpha);
            }

            // Style-affected geometry only; annotation fills are drawn stably below.
            // Planar ordered ranges are omitted from chunk batches and drawn solely by WipeoutPass.
            LineRasterState.DrawWithLequalDepth(() =>
                scene.Draw(renderer, frustum, SceneData.SceneDrawFilter.FacesAndNativeLinesWithoutAnnotations with
                {
                    ExcludeFace3DFill = !descriptor.ShowFace3DFill,
                    ExcludeSurfaceMeshFill = !descriptor.ShowSurfaceMeshFill,
                    ExcludeMaterialFaces = materialTransparency && scene.Data.HasWipeouts
                }));

            if (xray || materialTransparency)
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

            LineRasterState.SetWidth(1f);

            DrawFilledAnnotations(renderer, scene, frustum, descriptor);
        }

        /// <summary>
        /// Glyph fills keep entity color across visual styles: no lighting, wireframe
        /// edges, sketchy jitter, or x-ray opacity. Drawn opaque so SrcAlpha blend
        /// into the transparent/black clear does not darken ACI colors.
        /// </summary>
        private static void DrawFilledAnnotations(
            RendererContext renderer,
            RenderScene scene,
            ViewFrustum frustum,
            VisualStyleDescriptor descriptor)
        {
            renderer.Pipelines.ApplyDescriptor(new VisualStyleDescriptor
            {
                FaceMode = FaceMode.Solid,
                LightingModel = LightingModel.Off,
                EdgeMode = EdgeMode.Off,
                FaceOpacity = 1f,
                ShowFace3DFill = true,
                ShowSurfaceMeshFill = true,
                ColorMode = descriptor.ColorMode,
                SketchyEnabled = false,
                SketchyAmount = 0f,
                ShowUcsIcon = descriptor.ShowUcsIcon,
                ShowLineweightAndLinetype = descriptor.ShowLineweightAndLinetype,
            });

            GL.GetInteger(GetPName.DepthFunc, out var previousDepthFunction);
            GL.DepthFunc(DepthFunction.Lequal);
            try
            {
                LineRasterState.DrawOpaque(() =>
                    scene.Draw(renderer, frustum, SceneData.SceneDrawFilter.FilledAnnotationsOnly));
            }
            finally
            {
                GL.DepthFunc((DepthFunction)previousDepthFunction);
            }

            renderer.Pipelines.ApplyDescriptor(descriptor);
        }
    }
}
