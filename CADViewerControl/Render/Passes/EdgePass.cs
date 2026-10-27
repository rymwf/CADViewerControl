using OpenTK.Graphics.OpenGL;
using CadViewer3D.Render.VisualStyles;
using CadViewer3D.Scene;
using SceneType = CadViewer3D.Scene.Scene;

namespace CadViewer3D.Render.Passes
{
    internal static class EdgePass
    {
        public static void Execute(SceneType scene, ViewFrustum frustum, VisualStyleDescriptor descriptor)
        {
            if (descriptor.EdgeMode == EdgeMode.Off)
                return;

            if (descriptor.ShowLineweightAndLinetype)
                GL.LineWidth(descriptor.SketchyEnabled ? 2.2f : 1.5f);
            else
                GL.LineWidth(descriptor.SketchyEnabled ? 1.8f : 1f);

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
                PipelineManager.ApplyDescriptor(new VisualStyleDescriptor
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

            scene.Draw(frustum, SceneType.SceneDrawFilter.MeshEdgesOnly);

            if (descriptor.SketchyEnabled)
                PipelineManager.ApplyDescriptor(descriptor);

            if (descriptor.FaceMode == FaceMode.Solid)
            {
                GL.PolygonOffset(0f, 0f);
                GL.Disable(EnableCap.PolygonOffsetLine);
            }

            GL.LineWidth(1f);

            if (!depthWasEnabled)
                GL.Disable(EnableCap.DepthTest);
        }
    }
}
