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
using CadViewer3D.Scene;
using CameraType = CadViewer3D.Camera.Camera;
using SceneType = CadViewer3D.Scene.Scene;

namespace CadViewer3D
{
    public class CADViewerControl : GLWpfControl
    {
        private SceneType testScene = new SceneType();
        private SceneType axisScene = new SceneType();

        private CameraType mainCamera = new CameraType();
        private CameraController mainCameraController;

        private DpiScale dpiScale;
        private bool glReady;
        private CancellationTokenSource? loadCts;
        private int loadGeneration;

        /// <summary>Outcome of the most recent DXF load, including loads initiated by file drop.</summary>
        public DxfLoadResult? LastDxfLoadResult { get; private set; }

        /// <summary>Path of the most recent DXF load attempt (including drag-and-drop).</summary>
        public string? LastLoadedPath { get; private set; }

        public bool ShowGrid { get; set; } = true;

        /// <summary>Viewport visual style (wireframe / shaded / realistic).</summary>
        public VisualStyle VisualStyle { get; set; } = VisualStyle.Shaded;

        /// <summary>Whether the camera is in orthographic projection mode.</summary>
        public bool IsOrtho
        {
            get => mainCamera.IsOrtho;
            set
            {
                if (mainCamera.IsOrtho == value)
                    return;
                mainCamera.IsOrtho = value;
                if (value && mainCameraController != null)
                    mainCameraController.Reset();
                else
                    mainCamera.UploadToGPU();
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
            var settings = new GLWpfControlSettings
            {
                MajorVersion = 4,
                MinorVersion = 6
            };

            base.Start(settings);

            dpiScale = VisualTreeHelper.GetDpi(this);

            //
            Trace.WriteLine(GL.GetString(StringName.Vendor));
            Trace.WriteLine(GL.GetString(StringName.Version));
            Trace.WriteLine(GL.GetString(StringName.Renderer));
            Trace.WriteLine(GL.GetString(StringName.ShadingLanguageVersion));

            GL.Enable(EnableCap.DepthTest);
            GL.Enable(EnableCap.Blend);
            GL.BlendFuncSeparate(BlendingFactorSrc.SrcAlpha, BlendingFactorDest.OneMinusSrcAlpha, BlendingFactorSrc.One, BlendingFactorDest.OneMinusSrcAlpha);
            GL.Enable(EnableCap.FramebufferSrgb);
            GL.Enable(EnableCap.PolygonOffsetFill);

            GL.Enable(EnableCap.DebugOutput);
            GL.DebugMessageCallback(OnDebugMessage, 0);

            mainCameraController = new CameraController(mainCamera);

            SceneType.BuildAxis(axisScene);
            axisScene.UploadToGPU();

            Render += Draw;


            AABB aabb = new AABB();
            aabb.Reset();
            aabb.Merge((1, 1, 1));
            aabb.Merge((2, 2, 2));

            Trace.WriteLine($"{aabb.Center()}");

            //var textPath = FontLoader.GetFontPath("ABC", "Arial", 12);
            //Scene.BuildTriangles(testScene, textPath);
            //testScene.UploadToGPU();
            //ShowGrid = false;
            glReady = true;
        }

        /// <summary>
        /// Loads a DXF file on the control's Dispatcher thread and replaces the current drawing
        /// only after parsing and GPU upload complete successfully.
        /// Prefer <see cref="LoadDxfAsync"/> so parsing does not block the UI thread.
        /// </summary>
        public DxfLoadResult LoadDxf(string path)
        {
            LastLoadedPath = path;

            if (!Dispatcher.CheckAccess())
                return SetLoadResult(new DxfLoadResult(DxfLoadStatus.Failed, errorMessage: "LoadDxf must be called on the control's Dispatcher thread."));
            if (!glReady)
                return SetLoadResult(new DxfLoadResult(DxfLoadStatus.Failed, errorMessage: "Initialize the control with Init() before loading a DXF file."));

            CancelPendingLoad();
            var outcome = DXFLoader.Load(path);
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

            CancelPendingLoad();
            loadCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var token = loadCts.Token;
            var generation = loadGeneration;

            DxfLoadOutcome outcome;
            try
            {
                outcome = await Task.Run(() => DXFLoader.Load(path), token).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return SetLoadResult(new DxfLoadResult(DxfLoadStatus.Failed, errorMessage: "Load cancelled."));
            }

            if (token.IsCancellationRequested || generation != loadGeneration)
            {
                try
                {
                    outcome.Scene?.Dispose();
                }
                catch (Exception disposeError)
                {
                    Trace.WriteLine($"Failed to release superseded DXF scene: {disposeError.Message}");
                }
                return LastDxfLoadResult
                    ?? SetLoadResult(new DxfLoadResult(DxfLoadStatus.Failed, errorMessage: "Load superseded."));
            }

            return ApplyLoadOutcome(outcome);
        }

        private void CancelPendingLoad()
        {
            loadGeneration++;
            if (loadCts == null)
                return;
            try
            {
                loadCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            loadCts.Dispose();
            loadCts = null;
        }

        private DxfLoadResult ApplyLoadOutcome(DxfLoadOutcome outcome)
        {
            if (outcome.Scene == null)
                return SetLoadResult(outcome.Result);

            var candidate = outcome.Scene;
            var previousCamera = (CameraType)mainCamera.Clone();
            try
            {
                MakeControlContextCurrent();

                candidate.UploadToGPU();

                if (candidate.AABB.IsValid)
                {
                    mainCamera.ParentTransform = mainCameraController.InitCamera.ParentTransform;
                    mainCamera.LocalTransform = mainCameraController.InitCamera.LocalTransform;
                    mainCamera.ParentTransform.Translation = candidate.AABB.Center();

                    var size = candidate.AABB.Size();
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
                    candidate.Dispose();
                }
                catch (Exception disposeError)
                {
                    Trace.WriteLine($"Failed to release temporary DXF scene: {disposeError.Message}");
                }
                return SetLoadResult(outcome.Result.WithFailure(e.Message));
            }

            var previousScene = testScene;
            testScene = candidate;
            var result = SetLoadResult(outcome.Result);
            try
            {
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
            mainCameraController.OnKeyUp(e);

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
            var pos = Map2Pixel(e.GetPosition(this));
            mainCameraController.OnMouseLeftButtonDown(pos);
        }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            var pos = Map2Pixel(e.GetPosition(this));
            mainCameraController.OnMouseLeftButtonUp(pos);
        }
        protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
        {
            var pos = Map2Pixel(e.GetPosition(this));
            mainCameraController.OnMouseRightButtonDown(pos);
        }
        protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
        {
            var pos = Map2Pixel(e.GetPosition(this));
            mainCameraController.OnMouseRightButtonUp(pos);
        }
        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            mainCameraController.OnMouseWheel(e.Delta);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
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
            mainCamera.UploadToGPU();
        }

        private void Draw(TimeSpan dt)
        {
            GL.ClearColor(0, 0, 0, 0);
            GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);

            GL.Viewport(0, 0, mainCamera.Width, mainCamera.Height);

            mainCamera.GPUBuffer.Bind((int)BufferRangeTarget.UniformBuffer, 0);

            if (ShowGrid)
            {
                GL.PolygonOffset(10, 10);
                PipelineManager.GetPipeline<GraphicsPipelineGrid3D>().Bind();
                GL.DrawArrays(PrimitiveType.Triangles, 0, 3);
                GL.PolygonOffset(0, 0f);
            }

            PipelineManager.ShadingMode = VisualStyle == VisualStyle.Realistic ? 1 : 0;
            bool wireframe = VisualStyle == VisualStyle.Wireframe;
            if (wireframe)
                GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Line);

            try
            {
                //axisScene.Draw();
                testScene.Draw(mainCamera.Frustum);
            }
            finally
            {
                if (wireframe)
                    GL.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Fill);
            }
        }

        public void ShowAllLayers()
        {
            foreach (var layer in testScene.Layers)
                layer.Enable = true;
        }
        public void HideAllLayers()
        {
            foreach (var layer in testScene.Layers)
                layer.Enable = false;
        }
        public int GetLayerCount()
        {
            return testScene.Layers.Count;
        }

        public string GetLayerName(int index)
        {
            if (index >= testScene.Layers.Count || index < 0)
                return null;
            return testScene.Layers[(int)index].Name;
        }

        public void SetLayerVisibility(string name, bool isVisible)
        {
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
            var layer = testScene.Layers.Find(x => x.Name == name);
            return layer != null && layer.Enable;
        }

        /// <summary>Toggles orthographic and perspective projection (same as Space key).</summary>
        public void ToggleProjection()
        {
            mainCameraController?.ToggleProjection();
        }
        public void ResetView()
        {
            mainCameraController.Reset();
        }
        public void CenterAndFitContent()
        {
            mainCameraController.Reset();
        }
        public void CenterAndFitLayer(string name)
        {
            var layer = testScene.Layers.Find(x => x.Name == name);
            if (layer == null) return;

            var c = layer.AABB.Center();
            var s = layer.AABB.Size();

            var smax = Math.Max(s.X, s.Y);
            var w = Math.Min(mainCamera.Width, mainCamera.Height);

            //Trace.WriteLine($"{c}");
            mainCamera.ParentTransform.Translation = c;
            mainCamera.OrthoScale = smax / w * 1.2f;
            mainCamera.UploadToGPU();
        }
        public void ZoomIn()
        {
            mainCameraController.OnMouseWheel(120);
        }
        public void ZoomOut()
        {
            mainCameraController.OnMouseWheel(-120);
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
            var layer = testScene.Layers.Find(x => x.Name == name);
            if (layer != null)
                testScene.Layers.Remove(layer);
        }
        public void MoveToPoint(float x, float y, float z)
        {
            mainCamera.ParentTransform.Translation = (x, y, z);
            mainCamera.UploadToGPU();
        }
    }
}

