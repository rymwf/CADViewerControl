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

            if (descriptor.ShowLineweightAndLinetype)
                GL.LineWidth(1.5f);

            if (descriptor.FaceMode == FaceMode.None)
            {
                // Wireframe / Hidden still need native line/curve entities.
                scene.Draw(frustum, SceneType.SceneDrawFilter.NativeLinesOnly);
                GL.LineWidth(1f);
                return;
            }

            var xray = descriptor.FaceOpacity < 0.999f;
            if (xray)
            {
                GL.DepthMask(false);
                GL.Enable(EnableCap.Blend);
            }

            scene.Draw(frustum, SceneType.SceneDrawFilter.FacesAndNativeLines);

            if (xray)
                GL.DepthMask(true);

            GL.LineWidth(1f);
        }
    }
}
