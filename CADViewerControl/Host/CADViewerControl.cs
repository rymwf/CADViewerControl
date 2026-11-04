using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;

using OpenTK.Wpf;
using CadViewer3D.Camera;
using CadViewer3D.Load;
using CadViewer3D.Render;
using CadViewer3D.Render.VisualStyles;
using CadViewer3D.Scene;
using CameraType = CadViewer3D.Camera.Camera;
using SceneType = CadViewer3D.Scene.Scene;

namespace CadViewer3D
{
    public class CADViewerControl : GLWpfControl
    {
        private SceneType testScene = new SceneType();
        private RenderScene? testRenderScene;
        private RenderScene? axisScene;
        private RenderScene? compassScene;
        private RendererContext? rendererContext;

        private CameraType mainCamera = new CameraType();
        private CameraController mainCameraController = null!;

        private DpiScale dpiScale;
        private bool glReady;
        private readonly DxfLoadCoordinator loadCoordinator = new();
        private bool initStarted;
        private bool resourcesReleased;
        private bool showGrid = true;
        private VisualStyle visualStyle = VisualStyle.TwoDWireframe;

        /// <summary>Outcome of the most recent DXF load, including loads initiated by file drop.</summary>
        public DxfLoadResult? LastDxfLoadResult { get; private set; }

        /// <summary>Path of the most recent DXF load attempt (including drag-and-drop).</summary>
        public string? LastLoadedPath { get; private set; }

        public bool ShowGrid
        {
            get => showGrid;
            set
            {
                VerifyDispatcherAccess();
                showGrid = value;
            }
        }

        /// <summary>Viewport visual style (AutoCAD-like: wireframe, shaded, realistic, x-ray, …).</summary>
        public VisualStyle VisualStyle
        {
            get => visualStyle;
            set
            {
                VerifyDispatcherAccess();
                visualStyle = value;
            }
        }

        /// <summary>Whether the camera is in orthographic projection mode.</summary>
        public bool IsOrtho
        {
            get
            {
                VerifyDispatcherAccess();
                return mainCamera.IsOrtho;
            }
            set
            {
                VerifyDispatcherAccess();
                if (mainCamera.IsOrtho == value)
                    return;
                mainCamera.IsOrtho = value;
                if (value && mainCameraController != null)
                    mainCameraController.Reset();
            }
        }

        private static void OnDebugMessage(
    DebugSource source,     // Source of the debugging message.
    DebugType type,         // Type of the debugging message.
    int id,                 // ID associated with the message.
    DebugSeverity severity, // Severity of the message.
    int length,             // Length of the string in pMessage.
    IntPtr pMessage,        // Pointer to message string.
    IntPtr pUserParam)      // The pointer you gave to OpenGL, explained later.
        {
            if (id == 131204 || id == 131076 || id == 131185 || id == 131169 || id == 131154 || id == 131218 || id == 131140)
                return;  // ignore these non-significant error codes

            // In order to access the string pointed to by pMessage, you can use Marshal
            // class to copy its contents to a C# string without unsafe code. You can
            // also use the new function Marshal.PtrToStringUTF8 since .NET Core 1.1.
            string message = Marshal.PtrToStringAnsi(pMessage, length);

            // The rest of the function is up to you to implement, however a debug output
            // is always useful.
            Debug.WriteLine("[{0} source={1} type={2} id={3}] {4}", severity, source, type, id, message);

            // Potentially, you may want to throw from the function for certain severity
            // messages.
            if (type == DebugType.DebugTypeError)
            {
                throw new Exception(message);
            }
        }

        private float Map2Pixel(float x)
        {
            return x * (float)dpiScale.DpiScaleX;
        }
        private Point Map2Pixel(Point pos)
        {
            return new Point(pos.X * dpiScale.DpiScaleX, pos.Y * dpiScale.DpiScaleY);
        }

        static CADViewerControl() { }

        public void Init()
        {
            VerifyDispatcherAccess();
            if (resourcesReleased)
                throw new ObjectDisposedException(nameof(CADViewerControl));
            if (initStarted)
                return;
            initStarted = true;

            var settings = new GLWpfControlSettings
            {
                MajorVersion = 4,
                MinorVersion = 6,
                // 4x MSAA via GLWpfControl's DXGI interop FBO; ignored when SupportsMSAA is false.
                Samples = 4,
            };

            // Register before Start so our GL resources are released before GLWpfControl
            // tears down its context from its own Unloaded handler.
            Unloaded += OnControlUnloaded;
            base.Start(settings);

            dpiScale = VisualTreeHelper.GetDpi(this);

            //
            Trace.WriteLine(GL.GetString(StringName.Vendor));
            Trace.WriteLine(GL.GetString(StringName.Version));
            Trace.WriteLine(GL.GetString(StringName.Renderer));
            Trace.WriteLine(GL.GetString(StringName.ShadingLanguageVersion));
            Trace.WriteLine($"MSAA Samples={settings.Samples}, SupportsMSAA={SupportsMSAA}");

            GL.Enable(EnableCap.DepthTest);
            GL.Enable(EnableCap.Multisample);
            GL.Enable(EnableCap.Blend);
            GL.BlendFuncSeparate(BlendingFactorSrc.SrcAlpha, BlendingFactorDest.OneMinusSrcAlpha, BlendingFactorSrc.One, BlendingFactorDest.OneMinusSrcAlpha);
            // GLWpfControl's DXGI interop target is not sRGB-capable; FramebufferSrgb is a no-op
            // and CAD/ACI colors are already display-space, so leave it disabled.
            GL.Enable(EnableCap.PolygonOffsetFill);

            GL.Enable(EnableCap.DebugOutput);
            GL.DebugMessageCallback(OnDebugMessage, 0);

            rendererContext = new RendererContext();
            mainCameraController = new CameraController(mainCamera);

            var axisData = new SceneType();
            SceneType.BuildAxis(axisData);
            axisScene = rendererContext.UploadScene(axisData);
            var compassData = new SceneType();
            SceneType.BuildCompass(compassData);
            compassScene = rendererContext.UploadScene(compassData);
            testRenderScene = rendererContext.UploadScene(testScene);

            AABB aabb = new AABB();
            aabb.Reset();
            aabb.Merge((1, 1, 1));
            aabb.Merge((2, 2, 2));

            Trace.WriteLine($"{aabb.Center()}");

            glReady = true;
            Render += Draw;
        }

        /// <summary>
        /// Loads a DXF file on the control's Dispatcher thread and replaces the current drawing
        /// only after parsing and GPU upload complete successfully.
        /// Prefer <see cref="LoadDxfAsync"/> so parsing does not block the UI thread.
        /// </summary>
        public DxfLoadResult LoadDxf(string path)
        {
            if (!Dispatcher.CheckAccess())
                return new DxfLoadResult(DxfLoadStatus.Failed, errorMessage: "LoadDxf must be called on the control's Dispatcher thread.");
            LastLoadedPath = path;
            if (!glReady)
                return SetLoadResult(new DxfLoadResult(DxfLoadStatus.Failed, errorMessage: "Initialize the control with Init() before loading a DXF file."));

            loadCoordinator.CancelPending();
            var outcome = DXFLoader.Load(path, CancellationToken.None);
            return ApplyLoadOutcome(outcome);
        }

        /// <summary>
        /// Parses and converts the DXF on a background thread, then uploads GPU resources on the
        /// Dispatcher thread. Concurrent loads cancel the previous parse.
        /// </summary>
        public async Task<DxfLoadResult> LoadDxfAsync(string path, CancellationToken cancellationToken = default)
        {
            if (!Dispatcher.CheckAccess())
            {
                return await await Dispatcher.InvokeAsync(
                    () => LoadDxfAsync(path, cancellationToken)).Task.ConfigureAwait(false);
            }

            LastLoadedPath = path;
            if (!glReady)
                return SetLoadResult(new DxfLoadResult(DxfLoadStatus.Failed, errorMessage: "Initialize the control with Init() before loading a DXF file."));

            var request = loadCoordinator.Begin(cancellationToken);

            DxfLoadOutcome outcome;
            try
            {
                outcome = await Task.Run(() => DXFLoader.Load(path, request.Token), request.Token).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                if (!loadCoordinator.IsCurrent(request))
                    return LastDxfLoadResult ?? new DxfLoadResult(DxfLoadStatus.Failed, errorMessage: "Load superseded.");
                loadCoordinator.Complete(request);
                return SetLoadResult(new DxfLoadResult(DxfLoadStatus.Failed, errorMessage: "Load cancelled."));
            }

            if (!loadCoordinator.CanCommit(request))
            {
                outcome.Scene?.Dispose();
                if (!loadCoordinator.IsCurrent(request))
                    return LastDxfLoadResult
                        ?? SetLoadResult(new DxfLoadResult(DxfLoadStatus.Failed, errorMessage: "Load superseded."));

                loadCoordinator.Complete(request);
                return SetLoadResult(new DxfLoadResult(DxfLoadStatus.Failed, errorMessage: "Load cancelled."));
            }

            loadCoordinator.Complete(request);
            return ApplyLoadOutcome(outcome);
        }

        private DxfLoadResult ApplyLoadOutcome(DxfLoadOutcome outcome)
        {
            if (outcome.Scene == null)
                return SetLoadResult(outcome.Result);

            var candidateData = outcome.Scene;
            RenderScene? candidate = null;
            var previousCamera = (CameraType)mainCamera.Clone();
            try
            {
                if (!glReady || rendererContext == null)
                    throw new InvalidOperationException("The viewer control is no longer initialized.");
                MakeControlContextCurrent();

                candidate = rendererContext.UploadScene(candidateData);

                if (candidateData.AABB.IsValid)
                {
                    mainCamera.ParentTransform = mainCameraController.InitCamera.ParentTransform;
                    mainCamera.LocalTransform = mainCameraController.InitCamera.LocalTransform;
                    mainCamera.ParentTransform.Translation = candidateData.AABB.Center();

                    var size = candidateData.AABB.Size();
                    var maxSize = Math.Max(size.X, size.Y);
                    var viewportSize = Math.Min(mainCamera.Width, mainCamera.Height);
                    if (maxSize > 0 && viewportSize > 0)
                        mainCamera.OrthoScale = maxSize / viewportSize * 1.2f;
                    mainCamera.UploadToGPU();
                    mainCameraController.InitCamera = (CameraType)mainCamera.Clone();
                }
            }
            catch (Exception e)
            {
                mainCamera.ParentTransform = previousCamera.ParentTransform;
                mainCamera.LocalTransform = previousCamera.LocalTransform;
                mainCamera.OrthoScale = previousCamera.OrthoScale;
                mainCamera.IsOrtho = previousCamera.IsOrtho;
                mainCameraController.InitCamera = (CameraType)previousCamera.Clone();
                try
                {
                    mainCamera.UploadToGPU();
                }
                catch (Exception restoreError)
                {
                    Trace.WriteLine($"Failed to restore camera after DXF upload failure: {restoreError.Message}");
                }
                try
                {
                    if (candidate != null)
                        candidate.Dispose();
                    else
                        candidateData.Dispose();
                }
                catch (Exception disposeError)
                {
                    Trace.WriteLine($"Failed to release temporary DXF scene: {disposeError.Message}");
                }
                return SetLoadResult(outcome.Result.WithFailure(e.Message));
            }

            var previousScene = testScene;
            var previousRenderScene = testRenderScene;
            testScene = candidateData;
            testRenderScene = candidate;
            var result = SetLoadResult(outcome.Result);
            try
            {
                if (previousRenderScene != null)
                    previousRenderScene.Dispose();
                else
                    previousScene.Dispose();
            }
            catch (Exception e)
            {
                Trace.WriteLine($"Failed to release previous DXF scene: {e.Message}");
            }
            return result;
        }

        private DxfLoadResult SetLoadResult(DxfLoadResult result)
        {
            LastDxfLoadResult = result;
            return result;
        }

        private void VerifyDispatcherAccess() => Dispatcher.VerifyAccess();

        private void MakeControlContextCurrent()
        {
            // GLWpfControl exposes a context from its own OpenTK dependency version.
            var context = typeof(GLWpfControl).GetProperty("Context")?.GetValue(this)
                ?? throw new InvalidOperationException("The OpenGL context is not available.");
            var contextType = context.GetType();
            if (contextType.GetProperty("IsCurrent")?.GetValue(context) is not true)
            {
                var makeCurrent = contextType.GetMethod("MakeCurrent", Type.EmptyTypes)
                    ?? throw new InvalidOperationException("The OpenGL context cannot be made current.");
                makeCurrent.Invoke(context, null);
            }
        }

        private void OnControlUnloaded(object sender, RoutedEventArgs e)
        {
            if (!initStarted || resourcesReleased)
                return;

            glReady = false;
            resourcesReleased = true;
            Render -= Draw;
            loadCoordinator.Dispose();

            var contextCurrent = false;
            try
            {
                MakeControlContextCurrent();
                contextCurrent = true;
            }
            catch (Exception contextError)
            {
                Trace.WriteLine($"Unable to make the viewer context current during unload: {contextError.Message}");
            }

            void Release(Action dispose, string resourceName)
            {
                try
                {
                    dispose();
                }
                catch (Exception disposeError)
                {
                    Trace.WriteLine($"Failed to release {resourceName}: {disposeError.Message}");
                }
            }

            if (contextCurrent)
            {
                if (testRenderScene != null)
                    Release(testRenderScene.Dispose, "DXF render scene");
                else
                    Release(testScene.Dispose, "CPU scene");
                if (axisScene != null) Release(axisScene.Dispose, "axis render scene");
                if (compassScene != null) Release(compassScene.Dispose, "compass render scene");
                if (mainCamera.GPUBuffer != null) Release(mainCamera.GPUBuffer.Dispose, "camera buffer");
                if (rendererContext != null) Release(rendererContext.Dispose, "renderer pipelines");
            }
            else
            {
                // The base control will destroy the context; release CPU-owned arrays here.
                testRenderScene?.Data.Dispose();
                axisScene?.Data.Dispose();
                compassScene?.Data.Dispose();
                if (testRenderScene == null)
                    testScene.Dispose();
            }

            testRenderScene = null;
            axisScene = null;
            compassScene = null;
            testScene = new SceneType();
            mainCamera.GPUBuffer = null;
            rendererContext = null;
            Unloaded -= OnControlUnloaded;
        }

        protected override void OnDrop(DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                string[] files = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (files.Length > 0)
                {
                    string fileName = files[0];
                    if (fileName.ToLower().EndsWith(".dxf"))
                    {
                        _ = LoadDxfAsync(fileName);
                    }
                    else
                    {
                        Debug.Fail($"======only accept dxf file");
                    }
                }
            }
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
        }
        protected override void OnKeyUp(KeyEventArgs e)
        {
            mainCameraController?.OnKeyUp(e);

            if (e.Key == Key.D0)
            {
                foreach (var layer in testScene.Layers)
                    layer.Enable = true;
                return;
            }

            for (var i = 0; i < testScene.Layers.Count; i++)
            {
                if (e.Key == Key.D1 + i)
                {
                    for (var j = 0; j < testScene.Layers.Count; j++)
                        testScene.Layers[j].Enable = false;
                    testScene.Layers[i].Enable = true;
                    break;
                }
            }
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (mainCameraController == null || resourcesReleased) return;
            var pos = Map2Pixel(e.GetPosition(this));
            mainCameraController.OnMouseLeftButtonDown(pos);
        }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (mainCameraController == null || resourcesReleased) return;
            var pos = Map2Pixel(e.GetPosition(this));
            mainCameraController.OnMouseLeftButtonUp(pos);
        }
        protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
        {
            if (mainCameraController == null || resourcesReleased) return;
            var pos = Map2Pixel(e.GetPosition(this));
            mainCameraController.OnMouseRightButtonDown(pos);
        }
        protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
        {
            if (mainCameraController == null || resourcesReleased) return;
            var pos = Map2Pixel(e.GetPosition(this));
            mainCameraController.OnMouseRightButtonUp(pos);
        }
        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            if (resourcesReleased) return;
            mainCameraController?.OnMouseWheel(e.Delta);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (mainCameraController == null || resourcesReleased) return;
            var pos = Map2Pixel(e.GetPosition(this));
            mainCameraController.OnMouseMove(pos);
        }
        protected override void OnRenderSizeChanged(SizeChangedInfo info)
        {
            base.OnRenderSizeChanged(info);
            //
            var width = info.NewSize.Width * dpiScale.DpiScaleX;
            var height = info.NewSize.Height * dpiScale.DpiScaleY;

            Trace.WriteLine($"{width} {height}");

            if (width == 0 || height == 0) return;
            mainCamera.Width = (int)width;
            mainCamera.Height = (int)height;
        }

        private void Draw(TimeSpan dt)
        {
            if (rendererContext == null || testRenderScene == null)
                return;
            var descriptor = VisualStyleCatalog.Get(VisualStyle);
            FrameRenderer.Render(
                rendererContext,
                mainCamera,
                testRenderScene,
                descriptor,
                ShowGrid,
                ucsScene: axisScene,
                compassScene: compassScene);
        }

        public void ShowAllLayers()
        {
            VerifyDispatcherAccess();
            foreach (var layer in testScene.Layers)
                layer.Enable = true;
        }
        public void HideAllLayers()
        {
            VerifyDispatcherAccess();
            foreach (var layer in testScene.Layers)
                layer.Enable = false;
        }
        public int GetLayerCount()
        {
            VerifyDispatcherAccess();
            return testScene.Layers.Count;
        }

        public string GetLayerName(int index)
        {
            VerifyDispatcherAccess();
            if (index >= testScene.Layers.Count || index < 0)
                return null!;
            return testScene.Layers[(int)index].Name;
        }

        public void SetLayerVisibility(string name, bool isVisible)
        {
            VerifyDispatcherAccess();
            var layer = testScene.Layers.Find(x => x.Name == name);
            if (layer != null)
                layer.Enable = isVisible;
            else
            {
                Trace.WriteLine($"failed to find layer {name}");
            }
        }

        /// <summary>Returns whether the named layer is visible, or false if not found.</summary>
        public bool GetLayerVisibility(string name)
        {
            VerifyDispatcherAccess();
            var layer = testScene.Layers.Find(x => x.Name == name);
            return layer != null && layer.Enable;
        }

        /// <summary>Toggles orthographic and perspective projection (same as Space key).</summary>
        public void ToggleProjection()
        {
            VerifyDispatcherAccess();
            mainCameraController?.ToggleProjection();
        }
        public void ResetView()
        {
            VerifyDispatcherAccess();
            mainCameraController?.Reset();
        }
        public void CenterAndFitContent()
        {
            VerifyDispatcherAccess();
            mainCameraController?.Reset();
        }
        public void CenterAndFitLayer(string name)
        {
            VerifyDispatcherAccess();
            var layer = testScene.Layers.Find(x => x.Name == name);
            if (layer == null) return;

            CenterAndFitBounds(layer.AABB);
        }

        /// <summary>Returns a snapshot of top-level model-space entities for UI listing.</summary>
        public IReadOnlyList<ViewerEntitySummary> GetEntitySummaries()
        {
            VerifyDispatcherAccess();
            var summaries = new List<ViewerEntitySummary>(testScene.EntityMappings.Count);
            foreach (var mapping in testScene.EntityMappings.Values.OrderBy(m => m.Id))
            {
                summaries.Add(new ViewerEntitySummary
                {
                    Id = mapping.Id,
                    Handle = mapping.Handle,
                    EntityType = mapping.EntityType,
                    LayerName = mapping.LayerName,
                    HasGeometry = mapping.MeshIds.Count > 0 && mapping.AABB.IsValid
                });
            }

            return summaries;
        }

        /// <summary>
        /// Centers the camera on the entity AABB (same ortho fit as layers).
        /// Returns false when the id is unknown or the entity has no valid bounds.
        /// </summary>
        public bool CenterAndFitEntity(int entityId)
        {
            VerifyDispatcherAccess();
            if (!testScene.TryGetSceneEntity(entityId, out var entity) || entity == null)
                return false;
            if (!entity.AABB.IsValid)
                return false;

            CenterAndFitBounds(entity.AABB);
            return true;
        }

        /// <summary>Returns the entity visibility flag, or false when the id is unknown.</summary>
        public bool GetEntityVisibility(int entityId)
        {
            VerifyDispatcherAccess();
            if (!testScene.TryGetSceneEntity(entityId, out var entity) || entity == null)
                return false;
            return entity.Visible;
        }

        /// <summary>
        /// Shows or hides a top-level entity's meshes and rebuilds draw batches.
        /// Returns false when the id is unknown or the entity has no meshes.
        /// </summary>
        public bool SetEntityVisibility(int entityId, bool isVisible)
        {
            VerifyDispatcherAccess();
            if (!testScene.TryGetSceneEntity(entityId, out var entity) || entity == null)
                return false;
            if (entity.MeshIds.Count == 0)
            {
                entity.Visible = isVisible;
                return false;
            }

            entity.Visible = isVisible;
            foreach (var meshId in entity.MeshIds)
            {
                if (testScene.TryGetMesh(meshId, out var mesh) && mesh != null)
                    mesh.Visible = isVisible;
            }

            if (glReady && testRenderScene != null)
            {
                MakeControlContextCurrent();
                testRenderScene.RebuildDrawBatches();
            }
            return true;
        }

        private void CenterAndFitBounds(AABB bounds)
        {
            VerifyDispatcherAccess();
            if (!bounds.IsValid || mainCamera == null)
                return;

            var c = bounds.Center();
            var s = bounds.Size();

            var smax = Math.Max(s.X, s.Y);
            if (smax <= 0)
                smax = 1f;

            float w = Math.Min(mainCamera.Width, mainCamera.Height);
            if (w <= 0)
                w = 1f;

            mainCamera.ParentTransform.Translation = c;
            mainCamera.OrthoScale = smax / w * 1.2f;
        }
        public void ZoomIn()
        {
            VerifyDispatcherAccess();
            mainCameraController?.OnMouseWheel(120);
        }
        public void ZoomOut()
        {
            VerifyDispatcherAccess();
            mainCameraController?.OnMouseWheel(-120);
        }
        //public void GetLayerContent(string name)
        //{
        //    var layer = testScene.Layers.Find(x => x.Name == name);
        //    if (layer == null) return;
        //}
        //public void SetLayerContent(string name)
        //{
        //    var layer = testScene.Layers.Find(x => x.Name == name);
        //    if (layer == null) return;
        //}
        public void RemoveLayer(string name)
        {
            VerifyDispatcherAccess();
            var layer = testScene.Layers.Find(x => x.Name == name);
            if (layer != null)
                testScene.Layers.Remove(layer);
        }
        public void MoveToPoint(float x, float y, float z)
        {
            VerifyDispatcherAccess();
            mainCamera.ParentTransform.Translation = (x, y, z);
        }
    }
}

