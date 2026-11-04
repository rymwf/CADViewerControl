using OpenTK.Graphics.OpenGL;
using CadViewer3D.Render.VisualStyles;
using CadViewer3D.Scene;
using SceneData = CadViewer3D.Scene.Scene;

namespace CadViewer3D.Render.Passes
{
    internal static class EdgePass
    {
        public static void Execute(RendererContext renderer, RenderScene scene, ViewFrustum frustum, VisualStyleDescriptor descriptor)
        {
            if (descriptor.EdgeMode == EdgeMode.Off)
                return;

            float width;
            if (descriptor.ShowLineweightAndLinetype)
                width = descriptor.SketchyEnabled ? 2.5f : 2f;
            else
                width = descriptor.SketchyEnabled ? 2f : 1f;
            LineRasterState.SetWidth(width);

            // Keep edges slightly in front of shaded faces when both are drawn.
            if (descriptor.FaceMode == FaceMode.Solid)
            {
                GL.Enable(EnableCap.PolygonOffsetLine);
                GL.PolygonOffset(-1f, -1f);
            }

            var depthWasEnabled = GL.IsEnabled(EnableCap.DepthTest);
            if (descriptor.EdgeMode == EdgeMode.HiddenLines)
                GL.Enable(EnableCap.DepthTest);

            // Sketchy: exaggerate edge jitter / overhang relative to faces.
            if (descriptor.SketchyEnabled)
            {
                renderer.Pipelines.ApplyDescriptor(new VisualStyleDescriptor
                {
                    FaceMode = descriptor.FaceMode,
                    LightingModel = descriptor.LightingModel,
                    EdgeMode = descriptor.EdgeMode,
                    FaceOpacity = descriptor.FaceOpacity,
                    ColorMode = descriptor.ColorMode,
                    SketchyEnabled = true,
                    SketchyAmount = descriptor.SketchyAmount * 2.2f,
                    ShowUcsIcon = descriptor.ShowUcsIcon,
                    ShowCompass = descriptor.ShowCompass,
                    ShowLineweightAndLinetype = descriptor.ShowLineweightAndLinetype,
                });
            }

            // Opaque wireframe/edges: avoid SrcAlpha blend darkening into black clear.
            // X-ray keeps blend so translucent faces behind edges still composite.
            if (descriptor.FaceOpacity >= 0.999f)
            {
                LineRasterState.DrawOpaque(() =>
                    scene.Draw(renderer, frustum, SceneData.SceneDrawFilter.MeshEdgesOnly));
            }
            else
            {
                scene.Draw(renderer, frustum, SceneData.SceneDrawFilter.MeshEdgesOnly);
            }

            if (descriptor.SketchyEnabled)
                renderer.Pipelines.ApplyDescriptor(descriptor);

            if (descriptor.FaceMode == FaceMode.Solid)
            {
                GL.PolygonOffset(0f, 0f);
                GL.Disable(EnableCap.PolygonOffsetLine);
            }

            LineRasterState.SetWidth(1f);

            if (!depthWasEnabled)
                GL.Disable(EnableCap.DepthTest);
        }
    }
}
