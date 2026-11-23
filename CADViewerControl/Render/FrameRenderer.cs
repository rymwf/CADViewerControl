using OpenTK.Graphics.OpenGL;
using CadViewer3D.Camera;
using CadViewer3D.Render.Passes;
using CadViewer3D.Render.VisualStyles;
using CameraType = CadViewer3D.Camera.Camera;
using MediaColor = System.Windows.Media.Color;

namespace CadViewer3D.Render
{
    internal static class FrameRenderer
    {
        public static void Render(
            RendererContext renderer,
            CameraType camera,
            RenderScene scene,
            VisualStyleDescriptor descriptor,
            bool showGrid,
            MediaColor backgroundColor,
            RenderScene? ucsScene = null,
            RenderScene? compassScene = null,
            RenderScene? selectionScene = null,
            CameraType? compassCamera = null,
            float dpiScaleX = 1f,
            float dpiScaleY = 1f)
        {
            GL.ClearColor(
                backgroundColor.R / 255f,
                backgroundColor.G / 255f,
                backgroundColor.B / 255f,
                1f);
            GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
            GL.Viewport(0, 0, camera.Width, camera.Height);

            // Camera input only changes CPU state. Upload once here while this control's
            // OpenGL context is current, before using its frustum and uniform buffer.
            camera.UploadToGPU();
            camera.GPUBuffer?.Bind((int)BufferRangeTarget.UniformBuffer, 0);
            if (descriptor.LightingModel == LightingModel.Material)
            {
                var cameraWorld = camera.LocalTransform.GetMatrix() * camera.ParentTransform.GetMatrix();
                scene.Resources.UpdateLighting(scene.Data, cameraWorld);
                scene.Resources.BindLightingBuffer();
            }
            renderer.Pipelines.ApplyDescriptor(descriptor);

            var frustum = camera.Frustum;
            scene.UpdateInfiniteLineGeometry(frustum);

            // Hidden: fill depth with solid faces first, then draw only visible edges.
            if (descriptor.EdgeMode == EdgeMode.HiddenLines)
                FacePass.Execute(renderer, scene, frustum, descriptor, depthOnly: true);

            FacePass.Execute(renderer, scene, frustum, descriptor, depthOnly: false);
            EdgePass.Execute(renderer, scene, frustum, descriptor);

            // After scene geometry: depth-test so solids occlude the grid, but never write
            // depth — otherwise coplanar 2D entities on z=0 lose to grid FragDepth.
            if (showGrid)
            {
                GL.DepthMask(false);
                var grid = renderer.Pipelines.GetPipeline<GraphicsPipelineGrid3D>();
                grid.Bind(descriptor);
                grid.ApplyGridStyle(GridScale.ForCamera(camera), GridPalette.ForBackground(backgroundColor));
                GL.DrawArrays(PrimitiveType.Triangles, 0, 3);
                GL.DepthMask(true);
            }

            WipeoutPass.Execute(
                renderer,
                scene,
                frustum,
                descriptor,
                ViewportBackground.PackColor(backgroundColor));

            OverlayPass.Execute(
                renderer,
                descriptor,
                camera,
                ucsScene,
                compassScene,
                compassCamera,
                frustum,
                dpiScaleX,
                dpiScaleY,
                selectionScene);
        }
    }
}
