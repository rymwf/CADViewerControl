// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using OpenTK.Graphics.OpenGL;
using System.Drawing;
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
            float dpiScaleY = 1f,
            Rectangle? targetViewport = null,
            Rectangle? scissorRectangle = null,
            bool clear = true,
            bool updateInfiniteLines = true,
            GridScale? gridScale = null)
        {
            if (targetViewport is Rectangle viewport)
            {
                GL.Enable(EnableCap.ScissorTest);
                var scissor = scissorRectangle ?? viewport;
                GL.Scissor(scissor.X, scissor.Y, scissor.Width, scissor.Height);
                GL.Viewport(viewport.X, viewport.Y, viewport.Width, viewport.Height);
            }
            else
            {
                GL.Disable(EnableCap.ScissorTest);
                GL.Viewport(0, 0, camera.Width, camera.Height);
            }

            GL.ClearColor(
                backgroundColor.R / 255f,
                backgroundColor.G / 255f,
                backgroundColor.B / 255f,
                1f);
            if (clear)
                GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);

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
            if (updateInfiniteLines)
                scene.UpdateInfiniteLineGeometry(frustum);

            // Hidden: fill depth with solid faces first, then draw only visible edges.
            var plan = StyleRenderPlan.From(descriptor);
            if (plan.ShowSurfaceMeshSilhouettes)
                scene.UpdateSurfaceSilhouetteGeometry(camera);
            // Collect visible ordered planar batches up front so LastOrderedCommandCount reflects
            // the current frame/viewport when FacePass and EdgePass evaluate WideLineCommandBudget.
            var orderedBatches = scene.Data.HasWipeouts || scene.HasOrderedPlanarEntities
                ? scene.CollectVisibleOrderedBatches(frustum)
                : null;
            if (plan.DrawHiddenLineDepthPrepass)
                FacePass.Execute(renderer, scene, frustum, plan, depthOnly: true);

            FacePass.Execute(renderer, scene, frustum, plan, depthOnly: false);
            EdgePass.Execute(renderer, scene, frustum, plan);

            // After scene geometry: depth-test so solids occlude the grid, but never write
            // depth — otherwise coplanar 2D entities on z=0 lose to grid FragDepth.
            if (showGrid)
            {
                GL.DepthMask(false);
                var grid = renderer.Pipelines.GetPipeline<GraphicsPipelineGrid3D>();
                grid.Bind(descriptor);
                grid.ApplyGridStyle(gridScale ?? GridScale.ForCamera(camera), GridPalette.ForBackground(backgroundColor));
                GL.DrawArrays(PrimitiveType.Triangles, 0, 3);
                GL.DepthMask(true);
            }

            WipeoutPass.Execute(
                renderer,
                scene,
                frustum,
                plan,
                ViewportBackground.PackColor(backgroundColor),
                orderedBatches);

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

            if (targetViewport.HasValue)
                GL.Disable(EnableCap.ScissorTest);
        }
    }
}
