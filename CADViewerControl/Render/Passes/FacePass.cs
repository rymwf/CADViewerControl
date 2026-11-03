using OpenTK.Graphics.OpenGL;
using CadViewer3D.Render.VisualStyles;
using CadViewer3D.Scene;
using SceneType = CadViewer3D.Scene.Scene;

namespace CadViewer3D.Render.Passes
{
    internal static class FacePass
    {
        public static void Execute(SceneType scene, ViewFrustum frustum, VisualStyleDescriptor descriptor, bool depthOnly)
        {
            if (depthOnly)
            {
                GL.ColorMask(false, false, false, false);
                scene.Draw(frustum, SceneType.SceneDrawFilter.SolidFacesOnly);
                GL.ColorMask(true, true, true, true);
                return;
            }

            if (descriptor.FaceMode == FaceMode.None)
            {
                // Wireframe / Hidden: CAD curves as native lines. Skip blend so thin
                // coverage does not darken into the transparent/black clear color.
                var width = descriptor.ShowLineweightAndLinetype ? 2f : 1f;
                LineRasterState.SetWidth(width);
                LineRasterState.DrawOpaque(() =>
                    scene.Draw(frustum, SceneType.SceneDrawFilter.NativeLinesOnly));
                LineRasterState.SetWidth(1f);

                // TEXT/MTEXT stay filled and unstyled (no sketchy / x-ray) in every mode.
                DrawFilledAnnotations(scene, frustum, descriptor);
                return;
            }

            if (descriptor.ShowLineweightAndLinetype)
                LineRasterState.SetWidth(2f);

            var xray = descriptor.FaceOpacity < 0.999f;
            if (xray)
            {
                GL.DepthMask(false);
                GL.Enable(EnableCap.Blend);
            }

            // Style-affected geometry only; annotation fills are drawn stably below.
            scene.Draw(frustum, SceneType.SceneDrawFilter.FacesAndNativeLinesWithoutAnnotations);

            if (xray)
                GL.DepthMask(true);

            LineRasterState.SetWidth(1f);

            DrawFilledAnnotations(scene, frustum, descriptor);
        }

        /// <summary>
        /// Glyph fills keep entity color across visual styles: no lighting, wireframe
        /// edges, sketchy jitter, or x-ray opacity. Drawn opaque so SrcAlpha blend
        /// into the transparent/black clear does not darken ACI colors.
        /// </summary>
        private static void DrawFilledAnnotations(
            SceneType scene,
            ViewFrustum frustum,
            VisualStyleDescriptor descriptor)
        {
            PipelineManager.ApplyDescriptor(new VisualStyleDescriptor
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

            LineRasterState.DrawOpaque(() =>
                scene.Draw(frustum, SceneType.SceneDrawFilter.FilledAnnotationsOnly));

            PipelineManager.ApplyDescriptor(descriptor);
        }
    }
}
