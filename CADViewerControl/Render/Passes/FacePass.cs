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
                    ExcludeFace3DFill = !descriptor.ShowFace3DFill
                });
                GL.ColorMask(true, true, true, true);
                return;
            }

            if (descriptor.FaceMode == FaceMode.None)
            {
                // Wireframe / Hidden: CAD curves as native lines. Skip blend so thin
                // coverage does not darken into the transparent/black clear color.
                // Shown lineweights are screen-space quads; GL.LineWidth stays a hairline.
                LineRasterState.SetWidth(1f);
                LineRasterState.DrawWithLequalDepth(() =>
                    LineRasterState.DrawOpaque(() =>
                        scene.Draw(renderer, frustum, SceneData.SceneDrawFilter.NativeLinesOnly)));
                LineRasterState.SetWidth(1f);

                // TEXT/MTEXT stay filled and unstyled (no sketchy / x-ray) in every mode.
                DrawFilledAnnotations(renderer, scene, frustum, descriptor);
                return;
            }

            var xray = descriptor.FaceOpacity < 0.999f;
            if (xray)
            {
                GL.DepthMask(false);
                GL.Enable(EnableCap.Blend);
            }

            // Style-affected geometry only; annotation fills are drawn stably below.
            LineRasterState.DrawWithLequalDepth(() =>
                scene.Draw(renderer, frustum, SceneData.SceneDrawFilter.FacesAndNativeLinesWithoutAnnotations with
                {
                    ExcludeFace3DFill = !descriptor.ShowFace3DFill
                }));

            if (xray)
                GL.DepthMask(true);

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
                ColorMode = descriptor.ColorMode,
                SketchyEnabled = false,
                SketchyAmount = 0f,
                ShowUcsIcon = descriptor.ShowUcsIcon,
                ShowCompass = descriptor.ShowCompass,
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
