// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;

using OpenTK.Wpf;
using CadViewer3D.Camera;
using CadViewer3D.Mathematics;
using CadViewer3D.Load;
using CadViewer3D.Render;
using CadViewer3D.Render.VisualStyles;
using CadViewer3D.Scene;
using CameraType = CadViewer3D.Camera.Camera;
using SceneType = CadViewer3D.Scene.Scene;

namespace CadViewer3D
{
    public partial class CADViewerControl
    {
        /// <summary>Switches to the model space or a loaded paper-space layout.</summary>
        /// <returns><see langword="false"/> if no loaded layout has the requested name.</returns>
        public bool SetActiveLayout(string name)
        {
            VerifyDispatcherAccess();
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            LoadedLayout? next = string.Equals(name, "Model", StringComparison.OrdinalIgnoreCase)
                ? null
                : loadedLayouts.FirstOrDefault(layout => string.Equals(layout.Data.Name, name, StringComparison.OrdinalIgnoreCase));
            if (!string.Equals(name, "Model", StringComparison.OrdinalIgnoreCase) && next == null)
                return false;
            if (ReferenceEquals(activeLayout, next))
                return true;

            CancelInteractionDrag();
            ExitViewport();
            activeLayout = next;
            if (activeLayout != null)
                ResizePaperCamera(activeLayout, mainCamera.Width, mainCamera.Height);
            SetSelectedEntity(null);
            SyncLayoutDependencyProperties();
            SyncCameraNotifications();
            ActiveLayoutChanged?.Invoke(this, EventArgs.Empty);
            RequestRender();
            return true;
        }

        internal static List<LoadedLayout> UploadLayouts(
            RendererContext renderer,
            IReadOnlyList<DxfLayoutSceneData> layoutData,
            SceneType modelSceneData,
            int viewportWidth,
            int viewportHeight,
            float dpiScaleFactor = 1f)
        {
            var result = new List<LoadedLayout>(layoutData.Count);
            var uploadedPaperScenes = new HashSet<SceneType>();
            var uploadedPaperSheetScenes = new HashSet<SceneType>();
            var uploadedBorderScenes = new HashSet<SceneType>();
            try
            {
                foreach (var data in layoutData)
                {
                    var paperScene = renderer.UploadScene(data.PaperScene);
                    uploadedPaperScenes.Add(data.PaperScene);
                    RenderScene? paperSheetScene = null;
                    RenderScene? borderScene = null;
                    try
                    {
                        if (data.PaperSheetScene != null)
                        {
                            paperSheetScene = renderer.UploadScene(data.PaperSheetScene);
                            uploadedPaperSheetScenes.Add(data.PaperSheetScene);
                        }

                        borderScene = renderer.UploadScene(data.ViewportBorderScene);
                        uploadedBorderScenes.Add(data.ViewportBorderScene);

                        var paperCamera = new CameraType();
                        var paperController = new CameraController(paperCamera, adjustOrthographicDistance: false)
                        {
                            DpiScale = MathF.Max(dpiScaleFactor, 1f)
                        };
                        DxfViewportCamera.ConfigurePaper(paperCamera, data.PaperBounds, viewportWidth, viewportHeight);
                        paperController.SetInitCamera((CameraType)paperCamera.Clone());
                        var loadedViewports = new List<LoadedViewport>(data.Viewports.Count);
                        foreach (var viewport in data.Viewports)
                        {
                            var camera = new CameraType();
                            DxfViewportCamera.Configure(camera, viewport, 1, 1);
                            var moveSpeed = CameraFitter.ConfigureClipPlanesForBounds(camera, modelSceneData.AABB);
                            var frozenLayers = viewport.FrozenLayers
                                .Select(name => modelSceneData.Layers.Find(layer =>
                                    string.Equals(layer.Name, name, StringComparison.OrdinalIgnoreCase)))
                                .Where(layer => layer != null)
                                .Select(layer => new LoadedFrozenLayer(layer!, layer!.Frozen))
                                .ToArray();
                            loadedViewports.Add(new LoadedViewport(viewport, camera, frozenLayers, moveSpeed));
                        }

                        result.Add(new LoadedLayout(
                            data,
                            paperScene,
                            paperSheetScene,
                            borderScene,
                            paperCamera,
                            paperController,
                            loadedViewports));
                    }
                    catch
                    {
                        borderScene?.Dispose();
                        paperSheetScene?.Dispose();
                        paperScene.Dispose();
                        throw;
                    }
                }

                return result;
            }
            catch
            {
                DisposeLayoutSet(result);
                foreach (var data in layoutData)
                {
                    if (!uploadedPaperScenes.Contains(data.PaperScene))
                        data.PaperScene.Dispose();
                    if (data.PaperSheetScene != null && !uploadedPaperSheetScenes.Contains(data.PaperSheetScene))
                        data.PaperSheetScene.Dispose();
                    if (!uploadedBorderScenes.Contains(data.ViewportBorderScene))
                        data.ViewportBorderScene.Dispose();
                }
                throw;
            }
        }

        internal static void DisposeLayoutSet(IEnumerable<LoadedLayout> layouts)
        {
            foreach (var layout in layouts)
            {
                layout.PaperRenderScene.Dispose();
                layout.PaperSheetRenderScene?.Dispose();
                layout.BorderRenderScene.Dispose();
                DisposeCamera(layout.PaperCamera);
                foreach (var viewport in layout.Viewports)
                    DisposeCamera(viewport.PreviewCamera);
            }
        }

        private static void DisposeCamera(CameraType camera)
        {
            camera.GPUBuffer?.Dispose();
            camera.GPUBuffer = null;
        }

        private void EnterViewport(LoadedViewport viewport)
        {
            if (enteredViewport != null)
                ExitViewport();

            var camera = (CameraType)viewport.PreviewCamera.Clone();
            camera.GPUBuffer = null;
            var controller = new CameraController(camera, adjustOrthographicDistance: false);
            camera.ParentTransform = viewport.PreviewCamera.ParentTransform;
            camera.LocalTransform = viewport.PreviewCamera.LocalTransform;
            camera.IsOrtho = viewport.PreviewCamera.IsOrtho;
            camera.OrthoScale = viewport.PreviewCamera.OrthoScale;
            camera.Fovy = viewport.PreviewCamera.Fovy;
            camera.ZNear = viewport.PreviewCamera.ZNear;
            camera.ZFar = viewport.PreviewCamera.ZFar;
            camera.Width = mainCamera.Width;
            camera.Height = mainCamera.Height;
            if (camera.IsOrtho)
                camera.OrthoScale = viewport.Data.ViewHeight / Math.Max(camera.Height, 1);
            var moveSpeed = CameraFitter.ConfigureClipPlanesForBounds(camera, testScene.AABB);
            controller.SetInitCamera((CameraType)camera.Clone(), moveSpeed);
            controller.DpiScale = (float)Math.Max(dpiScale.DpiScaleX, 1.0);
            enteredViewport = viewport;
            enteredViewportCamera = camera;
            enteredViewportController = controller;
            leftClickStart = null;
            leftClickMoved = false;
            SetSelectedEntity(null);
            SyncLayoutDependencyProperties();
            SyncCameraNotifications();
            ActiveViewportChanged?.Invoke(this, EventArgs.Empty);
            RequestRender();
        }

        private void ExitViewport()
        {
            if (DetachViewport())
            {
                SyncLayoutDependencyProperties();
                SyncCameraNotifications();
                ActiveViewportChanged?.Invoke(this, EventArgs.Empty);
                RequestRender();
            }
        }

        private bool DetachViewport()
        {
            var wasInViewport = enteredViewport != null;
            enteredViewportController?.CancelDrag();
            if (enteredViewportCamera != null)
            {
                try
                {
                    if (glReady && !resourcesReleased)
                        MakeControlContextCurrent();
                    DisposeCamera(enteredViewportCamera);
                }
                catch (Exception exception)
                {
                    LogDiagnostic(ViewerLogLevel.Error, "Layouts", $"Failed to release entered viewport camera: {exception.Message}", exception);
                }
            }
            enteredViewport = null;
            enteredViewportCamera = null;
            enteredViewportController = null;
            return wasInViewport;
        }

        private static bool TryGetViewportRectangle(LoadedLayout layout, LoadedViewport viewport, out System.Drawing.Rectangle rectangle)
        {
            rectangle = System.Drawing.Rectangle.Empty;
            var paperCamera = layout.PaperCamera;
            if (paperCamera.Width <= 0 || paperCamera.Height <= 0 || paperCamera.OrthoScale <= 0)
                return false;

            var scale = paperCamera.OrthoScale;
            var paperCameraWorld = paperCamera.LocalTransform.GetMatrix() * paperCamera.ParentTransform.GetMatrix();
            var cameraPosition = Vector3.TransformPosition(Vector3.Zero, paperCameraWorld);
            var centerX = cameraPosition.X;
            var centerY = cameraPosition.Y;
            var x = (viewport.Data.CenterX - viewport.Data.Width * 0.5f - centerX) / scale + paperCamera.Width * 0.5f;
            var y = (viewport.Data.CenterY - viewport.Data.Height * 0.5f - centerY) / scale + paperCamera.Height * 0.5f;
            var width = viewport.Data.Width / scale;
            var height = viewport.Data.Height / scale;
            var left = Math.Floor(x);
            var bottom = Math.Floor(y);
            var right = Math.Ceiling(x + width);
            var top = Math.Ceiling(y + height);
            if (!double.IsFinite(left) || !double.IsFinite(bottom) || !double.IsFinite(right) || !double.IsFinite(top) ||
                right <= left || top <= bottom || right <= 0 || top <= 0 ||
                left >= paperCamera.Width || bottom >= paperCamera.Height ||
                left < int.MinValue || bottom < int.MinValue || right > int.MaxValue || top > int.MaxValue ||
                right - left > int.MaxValue || top - bottom > int.MaxValue)
                return false;

            rectangle = new System.Drawing.Rectangle((int)left, (int)bottom, (int)(right - left), (int)(top - bottom));
            return true;
        }

        private static void ResizePaperCamera(LoadedLayout layout, int width, int height)
        {
            ResizeViewportCamera(layout.PaperCamera, width, height);
        }

        private static void ResizeViewportCamera(CameraType camera, int width, int height)
        {
            var oldHeight = Math.Max(camera.Height, 1);
            var visibleHeight = camera.OrthoScale * oldHeight;
            camera.Width = Math.Max(width, 1);
            camera.Height = Math.Max(height, 1);
            camera.OrthoScale = visibleHeight / camera.Height;
        }

        private bool TryGetViewportAt(Point pixel, out LoadedViewport viewport, out Point viewportPixel)
        {
            viewport = null!;
            viewportPixel = default;
            if (activeLayout == null)
                return false;

            for (var i = activeLayout.Viewports.Count - 1; i >= 0; i--)
            {
                var candidate = activeLayout.Viewports[i];
                if (!TryGetViewportRectangle(activeLayout, candidate, out var rectangle))
                    continue;
                if (!DxfViewportCamera.TryMapScreenPixelToViewport(
                        rectangle,
                        activeLayout.PaperCamera.Height,
                        (float)pixel.X,
                        (float)pixel.Y,
                        out var mappedPixel))
                    continue;

                candidate.PreviewCamera.Width = rectangle.Width;
                candidate.PreviewCamera.Height = rectangle.Height;
                if (candidate.PreviewCamera.IsOrtho)
                    candidate.PreviewCamera.OrthoScale = candidate.Data.ViewHeight / Math.Max(rectangle.Height, 1);
                viewport = candidate;
                viewportPixel = new Point(mappedPixel.X, mappedPixel.Y);
                return true;
            }

            return false;
        }

        internal static void DrawLayout(
            RendererContext renderer,
            RenderScene modelScene,
            LoadedLayout layout,
            DpiScale dpiScale,
            int? selectedEntityId = null,
            RenderScene? selectionScene = null,
            SceneType? selectedScene = null)
        {
            var paperGrid = layout.Data.PaperGrid;
            var paperGridScale = GridScaleFor(layout.PaperCamera, paperGrid);
            var paperStyle = VisualStyleCatalog.Get(VisualStyle.TwoDWireframe);
            if (layout.PaperSheetRenderScene != null)
            {
                FrameRenderer.Render(
                    renderer,
                    layout.PaperCamera,
                    layout.PaperSheetRenderScene,
                    paperStyle,
                    showGrid: paperGrid.Enabled,
                    backgroundColor: Colors.White,
                    clear: true,
                    gridScale: paperGridScale);
            }
            else
            {
                GL.Disable(EnableCap.ScissorTest);
                GL.Viewport(0, 0, layout.PaperCamera.Width, layout.PaperCamera.Height);
                GL.ClearColor(1f, 1f, 1f, 1f);
                GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
                if (paperGrid.Enabled)
                {
                    layout.PaperCamera.UploadToGPU();
                    layout.PaperCamera.GPUBuffer?.Bind((int)BufferRangeTarget.UniformBuffer, 0);
                    GL.DepthMask(false);
                    var grid = renderer.Pipelines.GetPipeline<GraphicsPipelineGrid3D>();
                    grid.Bind(paperStyle);
                    grid.ApplyGridStyle(paperGridScale, GridPalette.ForBackground(Colors.White));
                    GL.DrawArrays(PrimitiveType.Triangles, 0, 3);
                    GL.DepthMask(true);
                }
            }

            foreach (var viewport in layout.Viewports)
            {
                if (!TryGetViewportRectangle(layout, viewport, out var rectangle))
                    continue;
                var scissor = System.Drawing.Rectangle.Intersect(
                    rectangle,
                    new System.Drawing.Rectangle(0, 0, layout.PaperCamera.Width, layout.PaperCamera.Height));
                if (scissor.IsEmpty)
                    continue;

                var camera = viewport.PreviewCamera;
                camera.Width = rectangle.Width;
                camera.Height = rectangle.Height;
                if (camera.IsOrtho)
                    camera.OrthoScale = viewport.Data.ViewHeight / Math.Max(camera.Height, 1);

                ApplyViewportFrozenLayers(viewport);
                try
                {
                    FrameRenderer.Render(
                        renderer,
                        camera,
                        modelScene,
                        VisualStyleCatalog.Get(DxfViewportCamera.ToVisualStyle(viewport.Data)),
                        showGrid: viewport.Data.Grid.Enabled,
                        backgroundColor: Colors.White,
                        selectionScene: selectedEntityId is int entityId &&
                                        ReferenceEquals(selectedScene, modelScene.Data) &&
                                        IsEntityVisible(modelScene.Data, entityId)
                            ? selectionScene
                            : null,
                        dpiScaleX: (float)dpiScale.DpiScaleX,
                        dpiScaleY: (float)dpiScale.DpiScaleY,
                        targetViewport: rectangle,
                        scissorRectangle: scissor,
                        updateInfiniteLines: true,
                        gridScale: GridScaleFor(camera, viewport.Data.Grid));
                }
                finally
                {
                    RestoreViewportFrozenLayers(viewport);
                }
            }

            GL.Disable(EnableCap.ScissorTest);
            GL.Viewport(0, 0, layout.PaperCamera.Width, layout.PaperCamera.Height);
            GL.Clear(ClearBufferMask.DepthBufferBit);
            // Draw paper-space entities and viewport borders after viewports so viewport clears
            // cannot erase overlapping title blocks, annotations, or callouts.
            var paperSelectionScene = selectedEntityId is int paperEntityId &&
                                      ReferenceEquals(selectedScene, layout.PaperRenderScene.Data) &&
                                      IsEntityVisible(layout.PaperRenderScene.Data, paperEntityId)
                ? selectionScene
                : null;
            FrameRenderer.Render(
                renderer,
                layout.PaperCamera,
                layout.PaperRenderScene,
                paperStyle,
                showGrid: false,
                backgroundColor: Colors.White,
                clear: false,
                selectionScene: paperSelectionScene,
                dpiScaleX: (float)dpiScale.DpiScaleX,
                dpiScaleY: (float)dpiScale.DpiScaleY);
            FrameRenderer.Render(
                renderer,
                layout.PaperCamera,
                layout.BorderRenderScene,
                paperStyle,
                showGrid: false,
                backgroundColor: Colors.White,
                clear: false);
        }

        private static GridScale GridScaleFor(CameraType camera, DxfGridSettings grid) =>
            GridScale.ForCamera(camera, grid.SpacingX, grid.SpacingY, grid.MajorFrequency, grid.Adaptive);

        private void SyncLayoutLayerVisibility()
        {
            foreach (var layout in loadedLayouts)
            {
                SyncLayoutSceneLayerVisibility(layout.PaperRenderScene);
                SyncLayoutSceneLayerVisibility(layout.BorderRenderScene);
                foreach (var viewport in layout.Viewports)
                foreach (var frozenLayer in viewport.FrozenLayers)
                {
                    frozenLayer.OriginallyFrozen = testScene.Layers.Find(layer =>
                        string.Equals(layer.Name, frozenLayer.Layer.Name, StringComparison.OrdinalIgnoreCase))?.Frozen ??
                        frozenLayer.OriginallyFrozen;
                }
            }
        }

        private void SyncLayoutSceneLayerVisibility(RenderScene renderScene)
        {
            foreach (var paperLayer in renderScene.Data.Layers)
            {
                var modelLayer = testScene.Layers.Find(layer =>
                    string.Equals(layer.Name, paperLayer.Name, StringComparison.OrdinalIgnoreCase));
                paperLayer.Enable = modelLayer?.Enable == true;
                if (modelLayer != null)
                    paperLayer.Frozen = modelLayer.Frozen;
            }
        }

        private static void ApplyViewportFrozenLayers(LoadedViewport viewport)
        {
            foreach (var frozenLayer in viewport.FrozenLayers)
                frozenLayer.Layer.Frozen = true;
        }

        private static void RestoreViewportFrozenLayers(LoadedViewport viewport)
        {
            foreach (var frozenLayer in viewport.FrozenLayers)
                frozenLayer.Layer.Frozen = frozenLayer.OriginallyFrozen;
        }

        internal sealed class LoadedLayout(
            DxfLayoutSceneData data,
            RenderScene paperRenderScene,
            RenderScene? paperSheetRenderScene,
            RenderScene borderRenderScene,
            CameraType paperCamera,
            CameraController paperController,
            IReadOnlyList<LoadedViewport> viewports)
        {
            internal DxfLayoutSceneData Data { get; } = data;
            internal RenderScene PaperRenderScene { get; } = paperRenderScene;
            internal RenderScene? PaperSheetRenderScene { get; } = paperSheetRenderScene;
            internal RenderScene BorderRenderScene { get; } = borderRenderScene;
            internal CameraType PaperCamera { get; } = paperCamera;
            internal CameraController PaperController { get; } = paperController;
            internal IReadOnlyList<LoadedViewport> Viewports { get; } = viewports;
        }

        internal sealed record LoadedViewport(
            DxfViewportData Data,
            CameraType PreviewCamera,
            IReadOnlyList<LoadedFrozenLayer> FrozenLayers,
            float MoveSpeed3D = 1f);

        internal sealed record LoadedFrozenLayer(Layer Layer, bool OriginallyFrozen)
        {
            internal bool OriginallyFrozen { get; set; } = OriginallyFrozen;
        }
    }
}
