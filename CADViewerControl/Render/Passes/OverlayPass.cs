// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Drawing;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using CadViewer3D.Camera;
using CadViewer3D.Mathematics;
using CadViewer3D.Render.VisualStyles;
using CadViewer3D.Scene;
using CameraType = CadViewer3D.Camera.Camera;
using SceneData = CadViewer3D.Scene.Scene;

namespace CadViewer3D.Render.Passes
{
    internal static class OverlayPass
    {
        private static readonly VisualStyleDescriptor OverlayDescriptor = new()
        {
            FaceMode = FaceMode.None,
            LightingModel = LightingModel.Off,
            EdgeMode = EdgeMode.Off,
            FaceOpacity = 1f,
            ColorMode = ColorMode.Object,
            SketchyEnabled = false,
            SketchyAmount = 0f,
            ShowUcsIcon = false,
            ShowLineweightAndLinetype = false,
        };

        public static void Execute(
            RendererContext renderer,
            VisualStyleDescriptor descriptor,
            CameraType camera,
            RenderScene? ucsScene,
            RenderScene? compassScene,
            CameraType? compassCamera,
            ViewFrustum frustum,
            float dpiScaleX,
            float dpiScaleY,
            RenderScene? selectionScene = null,
            Rectangle? targetViewport = null)
        {
            var restoreViewport = targetViewport ?? new Rectangle(0, 0, camera.Width, camera.Height);
            var state = renderer.State;
            // Overlays (selection box, UCS icon, compass) always ignore visual-style opacity,
            // grayscale conversion, sketchy jitter, and entity lineweights.
            renderer.Pipelines.ApplyDescriptor(OverlayDescriptor);

            try
            {
                if (selectionScene != null)
                {
                    state.SetDepthTest(true);
                    state.SetDepthMask(false);
                    GL.DepthRange(0.0, 0.99995);
                    var previousDepthFunc = state.DepthFunc;
                    var previousBlend = state.CaptureBlend();
                    state.SetDepthFunc(DepthFunction.Lequal);
                    state.SetBlend(false);
                    state.SetLineWidth(3f);
                    try
                    {
                        selectionScene.Draw(renderer, frustum, SceneData.SceneDrawFilter.NativeLinesOnly);
                    }
                    finally
                    {
                        state.RestoreBlend(previousBlend);
                        state.SetDepthFunc(previousDepthFunc);
                        state.SetLineWidth(1f);
                        GL.DepthRange(0.0, 1.0);
                        state.SetDepthMask(true);
                    }
                }

                if (!descriptor.ShowUcsIcon && ucsScene == null && compassScene == null)
                    return;

                if (descriptor.ShowUcsIcon && ucsScene != null || compassScene != null && compassCamera != null)
                {
                    var previousDepthTest = state.DepthTest;
                    state.SetDepthTest(false);
                    state.SetLineWidth(2f);
                    try
                    {
                        if (descriptor.ShowUcsIcon && ucsScene != null)
                        {
                            var previousBlend = state.CaptureBlend();
                            state.SetBlend(false);
                            try
                            {
                                ucsScene.Draw(renderer, frustum, SceneData.SceneDrawFilter.NativeLinesOnly);
                            }
                            finally
                            {
                                state.RestoreBlend(previousBlend);
                            }
                        }

                        if (compassScene != null && compassCamera != null &&
                            NavigationCompassLayout.TryCreate(restoreViewport.Width, restoreViewport.Height, dpiScaleX, dpiScaleY, out var bounds))
                        {
                            DrawNavigationCompass(
                                renderer,
                                camera,
                                compassCamera,
                                compassScene,
                                bounds,
                                restoreViewport,
                                dpiScaleX,
                                dpiScaleY);
                        }
                    }
                    finally
                    {
                        state.SetDepthTest(previousDepthTest);
                    }
                }
            }
            finally
            {
                state.SetLineWidth(1f);
                GL.DepthRange(0.0, 1.0);
                state.SetDepthMask(true);
                state.SetDepthTest(true);
                GL.Viewport(restoreViewport.X, restoreViewport.Y, restoreViewport.Width, restoreViewport.Height);
                camera.GPUBuffer?.Bind((int)BufferRangeTarget.UniformBuffer, 0);
                renderer.Pipelines.ApplyDescriptor(descriptor);
            }
        }

        private static void DrawNavigationCompass(
            RendererContext renderer,
            CameraType camera,
            CameraType compassCamera,
            RenderScene compassScene,
            NavigationCompassBounds bounds,
            Rectangle targetViewport,
            float dpiScaleX,
            float dpiScaleY)
        {
            compassCamera.Width = bounds.Width;
            compassCamera.Height = bounds.Height;
            compassCamera.IsOrtho = true;
            compassCamera.OrthoScale = 200f / (Math.Min(bounds.Width, bounds.Height) * 0.375f);
            compassCamera.ParentTransform = new Transform
            {
                Rotation = camera.ParentTransform.Rotation,
            };
            compassCamera.LocalTransform = new Transform
            {
                Rotation = camera.LocalTransform.Rotation,
                Translation = new Vector3(0f, 0f, 300f),
            };

            compassCamera.UploadToGPU();
            compassCamera.GPUBuffer?.Bind((int)BufferRangeTarget.UniformBuffer, 0);
            GL.Viewport(
                targetViewport.X + bounds.X,
                targetViewport.Y + bounds.Bottom(targetViewport.Height),
                bounds.Width,
                bounds.Height);
            renderer.Pipelines.ApplyDescriptor(OverlayDescriptor);
            renderer.State.SetLineWidth(2f);
            compassScene.Draw(renderer, compassCamera.Frustum, SceneData.SceneDrawFilter.NativeLinesOnly);
            renderer.DrawNavigationCompassLabels(
                compassCamera.ViewProjection,
                bounds.Width,
                bounds.Height,
                dpiScaleX,
                dpiScaleY,
                compassScene.Data.CompassArrowTipDistance);
            renderer.State.Invalidate();
        }
    }
}
