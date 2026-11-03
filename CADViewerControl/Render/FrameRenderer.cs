using OpenTK.Graphics.OpenGL;
using CadViewer3D.Camera;
using CadViewer3D.Render.Passes;
using CadViewer3D.Render.VisualStyles;
using CadViewer3D.Scene;
using CameraType = CadViewer3D.Camera.Camera;
using SceneType = CadViewer3D.Scene.Scene;

namespace CadViewer3D.Render
{
    internal static class FrameRenderer
    {
        public static void Render(
            CameraType camera,
            SceneType scene,
            VisualStyleDescriptor descriptor,
            bool showGrid,
            SceneType? ucsScene = null,
            SceneType? compassScene = null)
        {
            GL.ClearColor(0, 0, 0, 0);
            GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
            GL.Viewport(0, 0, camera.Width, camera.Height);

            camera.GPUBuffer?.Bind((int)BufferRangeTarget.UniformBuffer, 0);
            PipelineManager.ApplyDescriptor(descriptor);

            var frustum = camera.Frustum;

            // Hidden: fill depth with solid faces first, then draw only visible edges.
            if (descriptor.EdgeMode == EdgeMode.HiddenLines)
                FacePass.Execute(scene, frustum, descriptor, depthOnly: true);

            FacePass.Execute(scene, frustum, descriptor, depthOnly: false);
            EdgePass.Execute(scene, frustum, descriptor);

            // After scene geometry: depth-test so solids occlude the grid, but never write
            // depth — otherwise coplanar 2D entities on z=0 lose to grid FragDepth.
            if (showGrid)
            {
                GL.DepthMask(false);
                PipelineManager.GetPipeline<GraphicsPipelineGrid3D>().Bind();
                GL.DrawArrays(PrimitiveType.Triangles, 0, 3);
                GL.DepthMask(true);
            }

            OverlayPass.Execute(descriptor, ucsScene, compassScene, frustum);
        }
    }
}
