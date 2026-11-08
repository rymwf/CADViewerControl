using OpenTK.Graphics.OpenGL;
using CadViewer3D.Scene;
using SceneData = CadViewer3D.Scene.Scene;

namespace CadViewer3D.Render.Passes
{
    internal static class WipeoutPass
    {
        public static void Execute(RendererContext renderer, RenderScene scene, ViewFrustum frustum)
        {
            var depthWasEnabled = GL.IsEnabled(EnableCap.DepthTest);
            var blendWasEnabled = GL.IsEnabled(EnableCap.Blend);
            GL.GetInteger(GetPName.DepthFunc, out var previousDepthFunction);
            GL.GetInteger(GetPName.BlendSrcRgb, out var previousBlendSourceRgb);
            GL.GetInteger(GetPName.BlendDstRgb, out var previousBlendDestinationRgb);
            GL.GetInteger(GetPName.BlendSrcAlpha, out var previousBlendSourceAlpha);
            GL.GetInteger(GetPName.BlendDstAlpha, out var previousBlendDestinationAlpha);
            GL.GetBoolean(GetPName.DepthWritemask, out var previousDepthWriteMask);

            try
            {
                // Zero source and destination erase covered pixels to transparent, exposing the WPF host background.
                GL.Enable(EnableCap.Blend);
                GL.BlendFuncSeparate(
                    BlendingFactorSrc.Zero,
                    BlendingFactorDest.Zero,
                    BlendingFactorSrc.Zero,
                    BlendingFactorDest.Zero);
                GL.Enable(EnableCap.DepthTest);
                // Clear geometry at or behind the wipeout's DXF draw-order depth; foreground entities fail this test.
                GL.DepthFunc(DepthFunction.Lequal);
                GL.DepthMask(true);
                scene.Draw(renderer, frustum, SceneData.SceneDrawFilter.WipeoutsOnly);
            }
            finally
            {
                GL.BlendFuncSeparate(
                    (BlendingFactorSrc)previousBlendSourceRgb,
                    (BlendingFactorDest)previousBlendDestinationRgb,
                    (BlendingFactorSrc)previousBlendSourceAlpha,
                    (BlendingFactorDest)previousBlendDestinationAlpha);
                GL.DepthFunc((DepthFunction)previousDepthFunction);
                GL.DepthMask(previousDepthWriteMask);
                if (!blendWasEnabled)
                    GL.Disable(EnableCap.Blend);
                if (!depthWasEnabled)
                    GL.Disable(EnableCap.DepthTest);
            }
        }
    }
}
