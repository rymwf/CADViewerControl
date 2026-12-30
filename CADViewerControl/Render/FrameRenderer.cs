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
            var effectiveWidth = targetViewport?.Width ?? camera.Width;
            var effectiveHeight = targetViewport?.Height ?? camera.Height;
            if (effectiveWidth <= 0 || effectiveHeight <= 0)
                return;
            if (scissorRectangle is Rectangle scissorRect && (scissorRect.Width <= 0 || scissorRect.Height <= 0))
                return;

            var state = renderer.State;
            state.BeginFrame();
            try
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

                var plan = StyleRenderPlan.From(descriptor, backgroundColor);
                var effectiveDescriptor = plan.EffectiveDescriptor;
                renderer.Pipelines.ApplyDescriptor(effectiveDescriptor);

                var frustum = camera.Frustum;
                if (updateInfiniteLines)
                    scene.UpdateInfiniteLineGeometry(frustum);

                if (plan.ShowSurfaceMeshSilhouettes)
                    scene.UpdateSurfaceSilhouetteGeometry(camera);
                // Collect visible ordered planar batches up front so LastOrderedCommandCount reflects
                // the current frame/viewport when FacePass and EdgePass evaluate WideLineCommandBudget.
                var orderedBatches = scene.Data.HasWipeouts || scene.HasOrderedPlanarEntities
                    ? scene.CollectVisibleOrderedBatches(frustum)
                    : null;

                // Hidden / Sketchy: fill depth with solid 3D faces and opaque planar occluders first,
                // then draw only visible edges and lines.
                if (plan.DrawHiddenLineDepthPrepass)
                {
                    FacePass.Execute(renderer, scene, frustum, plan, depthOnly: true);
                    WipeoutPass.ExecuteDepthPrepass(renderer, scene, plan, orderedBatches);
                }

                FacePass.Execute(renderer, scene, frustum, plan, depthOnly: false);
                EdgePass.Execute(renderer, scene, frustum, plan);

                // After scene geometry: depth-test so solids occlude the grid, but never write
                // depth — otherwise coplanar 2D entities on z=0 lose to grid FragDepth.
                if (showGrid)
                {
                    var prevGridBlend = state.CaptureBlend();
                    var prevGridDepthTest = state.DepthTest;
                    var prevGridDepthMask = state.DepthMask;
                    try
                    {
                        state.SetDepthTest(true);
                        state.SetDepthMask(false);
                        state.SetBlend(true);
                        state.SetBlendFuncStandard();
                        var grid = renderer.Pipelines.GetPipeline<GraphicsPipelineGrid3D>();
                        grid.Bind(effectiveDescriptor);
                        grid.ApplyGridStyle(gridScale ?? GridScale.ForCamera(camera), GridPalette.ForBackground(backgroundColor), scene.Data.OriginOffset);
                        GL.DrawArrays(PrimitiveType.Triangles, 0, 3);
                    }
                    finally
                    {
                        state.SetDepthMask(prevGridDepthMask);
                        state.SetDepthTest(prevGridDepthTest);
                        state.RestoreBlend(prevGridBlend);
                    }
                }

                // When the camera looks toward +Z (from below the XY plane), process higher Z
                // planes before lower Z planes so opaque far planes cannot erase closer lines.
                var descendingPlanes = camera.ForwardDirection.Z > 0f;
                WipeoutPass.Execute(
                    renderer,
                    scene,
                    frustum,
                    plan,
                    ViewportBackground.PackColor(backgroundColor),
                    orderedBatches,
                    descendingPlanes);

                OverlayPass.Execute(
                    renderer,
                    effectiveDescriptor,
                    camera,
                    ucsScene,
                    compassScene,
                    compassCamera,
                    frustum,
                    dpiScaleX,
                    dpiScaleY,
                    selectionScene,
                    targetViewport);
            }
            finally
            {
                if (targetViewport.HasValue)
                    GL.Disable(EnableCap.ScissorTest);
                state.EndFrame();
            }
        }

        /// <summary>
        /// Renders <paramref name="renderAction"/> into a temporary offscreen RGBA8/Depth24Stencil8 FBO,
        /// reads back top-down BGRA32 pixels, and restores the caller's framebuffer, viewport, and scissor state.
        /// </summary>
        internal static byte[] RenderToBgraPixels(int width, int height, Action renderAction)
        {
            if (width <= 0)
                throw new ArgumentOutOfRangeException(nameof(width));
            if (height <= 0)
                throw new ArgumentOutOfRangeException(nameof(height));
            ArgumentNullException.ThrowIfNull(renderAction);

            var prevFbo = GL.GetInteger(GetPName.FramebufferBinding);
            var prevViewport = new int[4];
            GL.GetInteger(GetPName.Viewport, prevViewport);
            var prevScissor = GL.IsEnabled(EnableCap.ScissorTest);
            var prevPackAlignment = GL.GetInteger(GetPName.PackAlignment);

            var fbo = 0;
            var colorRbo = 0;
            var depthRbo = 0;
            try
            {
                fbo = GL.GenFramebuffer();
                colorRbo = GL.GenRenderbuffer();
                depthRbo = GL.GenRenderbuffer();

                GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, colorRbo);
                GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.Rgba8, width, height);

                GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, depthRbo);
                GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.Depth24Stencil8, width, height);

                GL.BindFramebuffer(FramebufferTarget.Framebuffer, fbo);
                GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, RenderbufferTarget.Renderbuffer, colorRbo);
                GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthStencilAttachment, RenderbufferTarget.Renderbuffer, depthRbo);

                var status = GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
                if (status != FramebufferErrorCode.FramebufferComplete)
                    throw new InvalidOperationException($"Offscreen snapshot framebuffer is incomplete: {status}.");

                GL.Disable(EnableCap.ScissorTest);
                GL.Viewport(0, 0, width, height);
                renderAction();

                var stride = width * 4;
                var pixels = new byte[stride * height];
                GL.PixelStore(PixelStoreParameter.PackAlignment, 1);
                GL.ReadPixels(0, 0, width, height, PixelFormat.Bgra, PixelType.UnsignedByte, pixels);

                // Flip scanlines vertically so row 0 is the top edge (WPF BitmapSource convention).
                var rowBuffer = new byte[stride];
                for (var y = 0; y < height / 2; y++)
                {
                    var topOffset = y * stride;
                    var bottomOffset = (height - 1 - y) * stride;
                    System.Buffer.BlockCopy(pixels, topOffset, rowBuffer, 0, stride);
                    System.Buffer.BlockCopy(pixels, bottomOffset, pixels, topOffset, stride);
                    System.Buffer.BlockCopy(rowBuffer, 0, pixels, bottomOffset, stride);
                }

                return pixels;
            }
            finally
            {
                GL.PixelStore(PixelStoreParameter.PackAlignment, prevPackAlignment);
                GL.BindFramebuffer(FramebufferTarget.Framebuffer, prevFbo);
                GL.Viewport(prevViewport[0], prevViewport[1], prevViewport[2], prevViewport[3]);
                if (prevScissor)
                    GL.Enable(EnableCap.ScissorTest);
                else
                    GL.Disable(EnableCap.ScissorTest);
                if (depthRbo != 0)
                    GL.DeleteRenderbuffer(depthRbo);
                if (colorRbo != 0)
                    GL.DeleteRenderbuffer(colorRbo);
                if (fbo != 0)
                    GL.DeleteFramebuffer(fbo);
            }
        }
    }
}
