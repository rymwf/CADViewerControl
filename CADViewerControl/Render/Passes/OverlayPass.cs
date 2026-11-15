using OpenTK.Graphics.OpenGL;
using CadViewer3D.Render.VisualStyles;
using CadViewer3D.Scene;
using SceneData = CadViewer3D.Scene.Scene;

namespace CadViewer3D.Render.Passes
{
    internal static class OverlayPass
    {
        public static void Execute(
            RendererContext renderer,
            VisualStyleDescriptor descriptor,
            RenderScene? ucsScene,
            RenderScene? compassScene,
            ViewFrustum frustum,
            RenderScene? selectionScene = null)
        {
            // Icons and the selection box use GL.LineWidth. Entity lineweights would
            // otherwise replace that width inside the same draw path.
            var showEntityLineweight = descriptor.ShowLineweightAndLinetype;
            if (showEntityLineweight)
                renderer.Pipelines.ApplyDescriptor(WithoutEntityLineweight(descriptor));

            try
            {
                if (selectionScene != null)
                {
                    GL.Enable(EnableCap.DepthTest);
                    GL.DepthMask(false);
                    LineRasterState.SetWidth(3f);
                    selectionScene.Draw(renderer, frustum, SceneData.SceneDrawFilter.NativeLinesOnly);
                    LineRasterState.SetWidth(1f);
                    GL.DepthMask(true);
                }

                if (!descriptor.ShowUcsIcon && !descriptor.ShowCompass)
                    return;

                // Overlays ignore the active face opacity / xray state.
                GL.Disable(EnableCap.DepthTest);
                LineRasterState.SetWidth(2f);

                if (descriptor.ShowUcsIcon && ucsScene != null)
                    ucsScene.Draw(renderer, frustum, SceneData.SceneDrawFilter.NativeLinesOnly);

                // AutoCAD: COMPASS never appears in 2D wireframe (descriptor already forces ShowCompass=false).
                if (descriptor.ShowCompass && compassScene != null)
                    compassScene.Draw(renderer, frustum, SceneData.SceneDrawFilter.NativeLinesOnly);

                LineRasterState.SetWidth(1f);
                GL.Enable(EnableCap.DepthTest);
            }
            finally
            {
                if (showEntityLineweight)
                    renderer.Pipelines.ApplyDescriptor(descriptor);
            }
        }

        private static VisualStyleDescriptor WithoutEntityLineweight(VisualStyleDescriptor descriptor) => new()
        {
            FaceMode = descriptor.FaceMode,
            LightingModel = descriptor.LightingModel,
            EdgeMode = descriptor.EdgeMode,
            FaceOpacity = descriptor.FaceOpacity,
            ShowFace3DFill = descriptor.ShowFace3DFill,
            ShowSurfaceMeshFill = descriptor.ShowSurfaceMeshFill,
            ColorMode = descriptor.ColorMode,
            SketchyEnabled = descriptor.SketchyEnabled,
            SketchyAmount = descriptor.SketchyAmount,
            ShowUcsIcon = descriptor.ShowUcsIcon,
            ShowCompass = descriptor.ShowCompass,
            ShowLineweightAndLinetype = false,
        };
    }
}
