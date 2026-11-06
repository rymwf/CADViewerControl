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
    }
}
