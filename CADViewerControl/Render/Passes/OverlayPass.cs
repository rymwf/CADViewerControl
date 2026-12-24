// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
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
        private static readonly VisualStyleDescriptor CompassDescriptor = new()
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
            RenderScene? selectionScene = null)
        {
            // Icons and the selection box use GL.LineWidth. Entity lineweights would
            // otherwise replace that width inside the same draw path.
            var showEntityLineweight = descriptor.ShowLineweightAndLinetype;
            if (showEntityLineweight)
                renderer.Pipelines.ApplyDescriptor(WithoutEntityLineweight(descriptor));

            try
            {
                if (selectionScene != null)
                {
                    GL.Enable(EnableCap.DepthTest);
                    GL.DepthMask(false);
                    LineRasterState.SetWidth(3f);
                    selectionScene.Draw(renderer, frustum, SceneData.SceneDrawFilter.NativeLinesOnly);
                    LineRasterState.SetWidth(1f);
                    GL.DepthMask(true);
                }

                if (!descriptor.ShowUcsIcon && ucsScene == null && compassScene == null)
                    return;

                // Overlays ignore the active face opacity / xray state.
                GL.Disable(EnableCap.DepthTest);
                LineRasterState.SetWidth(2f);

                if (descriptor.ShowUcsIcon && ucsScene != null)
                    ucsScene.Draw(renderer, frustum, SceneData.SceneDrawFilter.NativeLinesOnly);

                if (compassScene != null && compassCamera != null &&
                    NavigationCompassLayout.TryCreate(camera.Width, camera.Height, dpiScaleX, dpiScaleY, out var bounds))
                {
                    DrawNavigationCompass(
                        renderer,
                        camera,
                        compassCamera,
                        compassScene,
                        bounds,
                        dpiScaleX,
                        dpiScaleY);
                }
            }
            finally
            {
                LineRasterState.SetWidth(1f);
                GL.DepthMask(true);
                GL.Enable(EnableCap.DepthTest);
                GL.Viewport(0, 0, camera.Width, camera.Height);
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
            GL.Viewport(bounds.X, bounds.Bottom(camera.Height), bounds.Width, bounds.Height);
            renderer.Pipelines.ApplyDescriptor(CompassDescriptor);
            LineRasterState.SetWidth(2f);
            compassScene.Draw(renderer, compassCamera.Frustum, SceneData.SceneDrawFilter.NativeLinesOnly);
            renderer.DrawNavigationCompassLabels(
                compassCamera.ViewProjection,
                bounds.Width,
                bounds.Height,
                dpiScaleX,
                dpiScaleY,
                compassScene.Data.CompassArrowTipDistance);
        }

        private static VisualStyleDescriptor WithoutEntityLineweight(VisualStyleDescriptor descriptor) => new()
        {
            FaceMode = descriptor.FaceMode,
            LightingModel = descriptor.LightingModel,
            EdgeMode = descriptor.EdgeMode,
            EdgeStyleModel = descriptor.EdgeStyleModel,
            EdgeCreaseAngleDegrees = descriptor.EdgeCreaseAngleDegrees,
            ShowSilhouetteEdges = descriptor.ShowSilhouetteEdges,
            FaceOpacity = descriptor.FaceOpacity,
            LightingAmbient = descriptor.LightingAmbient,
            LightingDiffusePrimary = descriptor.LightingDiffusePrimary,
            LightingDiffuseSecondary = descriptor.LightingDiffuseSecondary,
            SpecularExponent = descriptor.SpecularExponent,
            SpecularPrimary = descriptor.SpecularPrimary,
            SpecularSecondary = descriptor.SpecularSecondary,
            DefaultMaterialSpecularColor = descriptor.DefaultMaterialSpecularColor,
            DefaultMaterialGloss = descriptor.DefaultMaterialGloss,
            ShowFace3DFill = descriptor.ShowFace3DFill,
            ShowSurfaceMeshFill = descriptor.ShowSurfaceMeshFill,
            EdgeColorOverride = descriptor.EdgeColorOverride,
            ColorMode = descriptor.ColorMode,
            SketchyEnabled = descriptor.SketchyEnabled,
            SketchyAmount = descriptor.SketchyAmount,
            ShowUcsIcon = descriptor.ShowUcsIcon,
            ShowLineweightAndLinetype = false,
        };
    }
}
