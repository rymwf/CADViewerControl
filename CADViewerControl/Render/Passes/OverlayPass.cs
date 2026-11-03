using OpenTK.Graphics.OpenGL;
using CadViewer3D.Render.VisualStyles;
using CadViewer3D.Scene;
using SceneType = CadViewer3D.Scene.Scene;

namespace CadViewer3D.Render.Passes
{
    internal static class OverlayPass
    {
        public static void Execute(
            VisualStyleDescriptor descriptor,
            SceneType? ucsScene,
            SceneType? compassScene,
            ViewFrustum frustum)
        {
            if (!descriptor.ShowUcsIcon && !descriptor.ShowCompass)
                return;

            // Overlays ignore the active face opacity / xray state.
            GL.Disable(EnableCap.DepthTest);
            LineRasterState.SetWidth(2f);

            if (descriptor.ShowUcsIcon && ucsScene != null)
                ucsScene.Draw(frustum, SceneType.SceneDrawFilter.NativeLinesOnly);

            // AutoCAD: COMPASS never appears in 2D wireframe (descriptor already forces ShowCompass=false).
            if (descriptor.ShowCompass && compassScene != null)
                compassScene.Draw(frustum, SceneType.SceneDrawFilter.NativeLinesOnly);

            LineRasterState.SetWidth(1f);
            GL.Enable(EnableCap.DepthTest);
        }
    }
}
