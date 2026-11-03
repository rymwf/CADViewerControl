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
                // Wireframe / Hidden: native lines only. Skip blend so thin coverage does not
                // darken into the transparent/black clear color.
                var width = descriptor.ShowLineweightAndLinetype ? 2f : 1f;
                LineRasterState.SetWidth(width);
                LineRasterState.DrawOpaque(() =>
                    scene.Draw(frustum, SceneType.SceneDrawFilter.NativeLinesOnly));
                LineRasterState.SetWidth(1f);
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

            scene.Draw(frustum, SceneType.SceneDrawFilter.FacesAndNativeLines);

            if (xray)
                GL.DepthMask(true);

            LineRasterState.SetWidth(1f);
        }
    }
}
