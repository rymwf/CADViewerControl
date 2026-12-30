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
#if DEBUG
        private static readonly DebugProc DebugMessageCallbackDelegate = OnDebugMessage;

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

            // Never throw managed exceptions across native OpenGL driver frames.
            if (type == DebugType.DebugTypeError)
            {
                Trace.WriteLine($"[OpenGL Error source={source} id={id}] {message}");
            }
        }
#endif

        /// <summary>
        /// Explicitly initializes the OpenGL viewport and rendering resources.
        /// Idempotent after initialization. Throws if initialization fails (prefer <see cref="TryInit"/> or default <see cref="AutoInitialize"/> for non-throwing startup).
        /// </summary>
        public void Init()
        {
            VerifyDispatcherAccess();
            if (disposed)
                throw new ObjectDisposedException(nameof(CADViewerControl));
            if (IsInDesignMode())
            {
                SetInitializationState(ViewerInitializationState.DesignMode, null);
                UpdatePlaceholderVisual();
                return;
            }
            if (initStarted)
                return;
            InitializeCore(throwOnFailure: true);
        }

        /// <summary>
        /// Attempts to initialize the OpenGL viewport without throwing on graphics/driver errors.
        /// On failure, populates <see cref="InitializationError"/>, sets <see cref="InitializationState"/> to <see cref="ViewerInitializationState.Failed"/>,
        /// shows the fallback placeholder UI, and raises <see cref="InitializationFailed"/>.
        /// </summary>
        public bool TryInit()
        {
            VerifyDispatcherAccess();
            if (disposed)
                return false;
            if (IsInDesignMode())
            {
                SetInitializationState(ViewerInitializationState.DesignMode, null);
                UpdatePlaceholderVisual();
                return false;
            }
            if (initStarted)
                return true;
            return InitializeCore(throwOnFailure: false);
        }

        private bool InitializeCore(bool throwOnFailure)
        {
            initStarted = true;
            resourcesReleased = false;
            reinitOnNextLoad = false;

            var settings = new GLWpfControlSettings
            {
                MajorVersion = 4,
                MinorVersion = 5,
                // 4x MSAA via GLWpfControl's DXGI interop FBO; ignored when SupportsMSAA is false.
                Samples = 4,
                RenderContinuously = !renderOnDemand,
            };

            try
            {
                // Suspend drawing and cancel requests before the host handles Unloaded.
                // Permanent teardown is the owner's responsibility via Dispose().
                Unloaded -= OnControlUnloaded;
                Unloaded += OnControlUnloaded;
                var host = EnsureGlControl();
                if (!glWpfStarted)
                {
                    if (StartGlHostOverride != null)
                        StartGlHostOverride(host, settings);
                    else
                        host.Start(settings);
                    glWpfStarted = true;
                }
                else
                {
                    MakeControlContextCurrent();
                }

                SyncContinuousRendering();

                dpiScale = GetCurrentDpiScale();

#if DEBUG
                Trace.WriteLine(GL.GetString(StringName.Vendor));
                Trace.WriteLine(GL.GetString(StringName.Version));
                Trace.WriteLine(GL.GetString(StringName.Renderer));
                Trace.WriteLine(GL.GetString(StringName.ShadingLanguageVersion));
                Trace.WriteLine($"MSAA Samples={settings.Samples}, SupportsMSAA={host.SupportsMSAA}");
                GL.Enable(EnableCap.DebugOutput);
                GL.DebugMessageCallback(DebugMessageCallbackDelegate, IntPtr.Zero);
#endif

                GL.Enable(EnableCap.DepthTest);
                GL.Enable(EnableCap.Multisample);
                GL.Enable(EnableCap.Blend);
                GL.BlendFuncSeparate(BlendingFactorSrc.SrcAlpha, BlendingFactorDest.OneMinusSrcAlpha, BlendingFactorSrc.One, BlendingFactorDest.OneMinusSrcAlpha);
                // GLWpfControl's DXGI interop target is not sRGB-capable; FramebufferSrgb is a no-op
                // and CAD/ACI colors are already display-space, so leave it disabled.

                rendererContext = new RendererContext();
                mainCameraController ??= new CameraController(mainCamera);
                ApplyDpiScale(dpiScale);

                var axisData = new SceneType();
                SceneType.BuildAxis(axisData);
                axisScene = rendererContext.UploadScene(axisData);
                var compassData = new SceneType();
                SceneType.BuildCompass(compassData);
                compassScene = rendererContext.UploadScene(compassData);
                testRenderScene = rendererContext.UploadScene(testScene);

                glReady = true;
                SetInitializationState(ViewerInitializationState.Initialized, null);
                UpdatePlaceholderVisual();
                host.Render -= OnGlRender;
                host.Render += OnGlRender;
                SyncCameraNotifications(raiseCameraChanged: false);
                RequestRender();
                return true;
            }
            catch (Exception ex)
            {
                glReady = false;
                initStarted = false;
                if (glControl != null)
                    glControl.Render -= OnGlRender;
                Unloaded -= OnControlUnloaded;
                axisScene?.Dispose();
                axisScene = null;
                compassScene?.Dispose();
                compassScene = null;
                testRenderScene?.Dispose();
                testRenderScene = null;
                rendererContext?.Dispose();
                rendererContext = null;

                var error = CreateInitializationError(ex);
                SetInitializationState(ViewerInitializationState.Failed, error);
                LogDiagnostic(ViewerLogLevel.Error, "Lifecycle", $"{error.Message} {error.Details}", ex);
                UpdatePlaceholderVisual();
                try
                {
                    InitializationFailed?.Invoke(this, new ViewerInitializationFailedEventArgs(error));
                }
                catch (Exception callbackError)
                {
                    LogDiagnostic(ViewerLogLevel.Error, "HostCallback", $"InitializationFailed callback failed: {callbackError.Message}", callbackError);
                }

                if (throwOnFailure)
                    throw;
                return false;
            }
        }

        private static ViewerInitializationError CreateInitializationError(Exception exception)
        {
            var rawMessage = exception.Message;
            if (rawMessage.Contains("NV_DX_interop", StringComparison.OrdinalIgnoreCase))
            {
                return new ViewerInitializationError(
                    "OpenGL/Direct3D interop (WGL_NV_DX_interop) is unavailable.",
                    "A Windows desktop session with a graphics driver supporting OpenGL 4.5 and WGL_NV_DX_interop is required. Do not copy software Mesa opengl32.dll into the app directory.",
                    exception);
            }

            if (rawMessage.Contains("OpenGL", StringComparison.OrdinalIgnoreCase) ||
                rawMessage.Contains("WGL", StringComparison.OrdinalIgnoreCase))
            {
                return new ViewerInitializationError(
                    "OpenGL 4.5 viewport initialization failed.",
                    rawMessage,
                    exception);
            }

            return new ViewerInitializationError(
                "Failed to initialize the CAD viewport.",
                rawMessage,
                exception);
        }

        /// <summary>Permanently releases OpenGL and managed resources owned by this control.</summary>
        public void Dispose()
        {
            if (disposed)
                return;
            VerifyDispatcherAccess();
            try
            {
                ReleaseResources(permanent: true);
            }
            finally
            {
                if (viewportHost != null)
                    viewportHost.Child = null;
                glControl?.Dispose();
                glControl = null;
                GC.SuppressFinalize(this);
            }
        }

        private void MakeControlContextCurrent()
        {
            // GLWpfControl exposes a context from its own OpenTK dependency version.
            var context = (glControl != null ? GlWpfContextProperty?.GetValue(glControl) : null)
                ?? throw new InvalidOperationException("The OpenGL context is not available.");
            var contextType = context.GetType();
            var accessors = cachedContextAccessors;
            if (accessors == null || !ReferenceEquals(accessors.ContextType, contextType))
            {
                accessors = new ContextAccessors(
                    contextType,
                    contextType.GetProperty("IsCurrent"),
                    contextType.GetMethod("MakeCurrent", Type.EmptyTypes));
                cachedContextAccessors = accessors;
            }
            if (accessors.IsCurrentProperty?.GetValue(context) is not true)
            {
                var makeCurrent = accessors.MakeCurrentMethod
                    ?? throw new InvalidOperationException("The OpenGL context cannot be made current.");
                makeCurrent.Invoke(context, null);
            }
        }

        private void OnControlUnloaded(object sender, RoutedEventArgs e)
        {
            ReleaseResources(permanent: false);
        }

        private void OnControlLoaded(object sender, RoutedEventArgs e)
        {
            if (disposed)
                return;
            if (reinitOnNextLoad)
            {
                Loaded -= OnControlLoaded;
                ResumeAfterUnload();
                return;
            }
            if (IsInDesignMode())
            {
                SetInitializationState(ViewerInitializationState.DesignMode, null);
                UpdatePlaceholderVisual();
                return;
            }
            if (!initStarted && autoInitialize)
                _ = TryInit();
        }

        private void SuspendForUnload()
        {
            if (!initStarted || resourcesReleased)
                return;

            glReady = false;
            resourcesReleased = true;
            CancelInteractionDrag();
            ClearInteractionCursor();
            if (IsMouseCaptured)
                ReleaseMouseCapture();
            if (glControl != null)
                glControl.Render -= OnGlRender;
            SyncContinuousRendering();
            Unloaded -= OnControlUnloaded;
            loadCoordinator.CancelPending();
            reinitOnNextLoad = true;
            Loaded -= OnControlLoaded;
            Loaded += OnControlLoaded;
            leftClickStart = null;
            compassDragActive = false;
        }

        private void ResumeAfterUnload()
        {
            if (disposed)
                return;

            if (!initStarted || rendererContext == null || testRenderScene == null)
            {
                initStarted = false;
                resourcesReleased = true;
                _ = TryInit();
                reinitOnNextLoad = false;
                return;
            }

            resourcesReleased = false;
            glReady = true;
            SetInitializationState(ViewerInitializationState.Initialized, null);
            UpdatePlaceholderVisual();
            reinitOnNextLoad = false;
            Unloaded -= OnControlUnloaded;
            Unloaded += OnControlUnloaded;
            if (glControl != null)
            {
                glControl.Render -= OnGlRender;
                glControl.Render += OnGlRender;
            }
            SyncContinuousRendering();
            ApplyDpiScale(GetCurrentDpiScale());
            RequestRender();
        }

        private void ReleaseResources(bool permanent)
        {
            if (!permanent)
            {
                SuspendForUnload();
                return;
            }

            disposed = true;
            reinitOnNextLoad = false;
            Loaded -= OnControlLoaded;

            var previousSelection = selectedEntity;
            selectedEntity = null;
            selectedEntityScene = null;
            var wasInViewport = enteredViewport != null;

            glReady = false;
            initStarted = false;
            resourcesReleased = true;
            CancelInteractionDrag();
            ClearInteractionCursor();
            if (IsMouseCaptured)
                ReleaseMouseCapture();
            if (glControl != null)
                glControl.Render -= OnGlRender;
            SyncContinuousRendering();
            Unloaded -= OnControlUnloaded;

            loadCoordinator.Dispose();

            var contextCurrent = false;
            try
            {
                MakeControlContextCurrent();
                contextCurrent = true;
            }
            catch (Exception contextError)
            {
                LogDiagnostic(ViewerLogLevel.Warning, "Lifecycle", $"Unable to make the viewer context current during release: {contextError.Message}", contextError);
            }

            void Release(Action dispose, string resourceName)
            {
                try
                {
                    dispose();
                }
                catch (Exception disposeError)
                {
                    LogDiagnostic(ViewerLogLevel.Error, "Lifecycle", $"Failed to release {resourceName}: {disposeError.Message}", disposeError);
                }
            }

            if (contextCurrent)
            {
                DetachViewport();
                foreach (var layout in loadedLayouts)
                {
                    Release(layout.PaperRenderScene.Dispose, "paper-space scene GPU resources");
                    if (layout.PaperSheetRenderScene != null)
                        Release(layout.PaperSheetRenderScene.Dispose, "paper-sheet scene GPU resources");
                    Release(layout.BorderRenderScene.Dispose, "viewport-border scene GPU resources");
                    if (layout.PaperCamera.GPUBuffer != null)
                        Release(layout.PaperCamera.GPUBuffer.Dispose, "paper camera buffer");
                    foreach (var viewport in layout.Viewports)
                        if (viewport.PreviewCamera.GPUBuffer != null)
                            Release(viewport.PreviewCamera.GPUBuffer.Dispose, "viewport camera buffer");
                }
                if (selectionRenderScene != null)
                    Release(selectionRenderScene.Dispose, "selection render scene GPU resources");
                if (testRenderScene != null)
                    Release(testRenderScene.Dispose, "DXF render scene GPU resources");
                if (axisScene != null) Release(axisScene.Dispose, "axis render scene GPU resources");
                if (compassScene != null) Release(compassScene.Dispose, "compass render scene GPU resources");
                if (mainCamera.GPUBuffer != null) Release(mainCamera.GPUBuffer.Dispose, "camera buffer");
                if (compassCamera.GPUBuffer != null) Release(compassCamera.GPUBuffer.Dispose, "compass camera buffer");
                if (rendererContext != null) Release(rendererContext.Dispose, "renderer pipelines");
            }
            else
            {
                // The GL context is no longer available, so release CPU-owned scene data and
                // clear GPU handles without issuing OpenGL calls against a dead context.
                if (enteredViewportCamera != null)
                    enteredViewportCamera.GPUBuffer = null;
                foreach (var layout in loadedLayouts)
                {
                    layout.PaperRenderScene.Data.Dispose();
                    layout.PaperSheetRenderScene?.Data.Dispose();
                    layout.BorderRenderScene.Data.Dispose();
                    layout.PaperCamera.GPUBuffer = null;
                    foreach (var viewport in layout.Viewports)
                        viewport.PreviewCamera.GPUBuffer = null;
                }
                selectionRenderScene?.Data.Dispose();
                if (testRenderScene != null)
                    testRenderScene.Data.Dispose();
                else
                    testScene.Dispose();
                axisScene?.Data.Dispose();
                compassScene?.Data.Dispose();
            }

            testRenderScene = null;
            selectionRenderScene = null;
            axisScene = null;
            compassScene = null;
            pendingInitialCameraFit = false;
            enteredViewport = null;
            enteredViewportCamera = null;
            enteredViewportController = null;
            mainCamera.GPUBuffer = null;
            compassCamera.GPUBuffer = null;
            rendererContext = null;
            testScene = new SceneType();
            loadedLayouts = [];
            loadedActiveViewport = null;
            activeLayout = null;
            leftClickStart = null;
            compassDragActive = false;
            SetInitializationState(ViewerInitializationState.Disposed, null);
            SetValue(SelectedEntityPropertyKey, null);
            SyncLayoutDependencyProperties();
            UpdatePlaceholderVisual();
            NotifySceneTransition(previousSelection, wasInViewport, committed: null);
        }

        /// <inheritdoc />
        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            ApplyDpiScale(newDpi);
        }

        private void ApplyDpiScale(DpiScale newDpi)
        {
            dpiScale = newDpi;
            var factor = (float)Math.Max(dpiScale.DpiScaleX, 1.0);
            if (mainCameraController != null)
                mainCameraController.DpiScale = factor;
            if (enteredViewportController != null)
                enteredViewportController.DpiScale = factor;
            foreach (var layout in loadedLayouts)
                layout.PaperController.DpiScale = factor;
            if (ActualWidth > 0 && ActualHeight > 0)
                ApplyFramebufferSize(new Size(ActualWidth, ActualHeight));
        }

        /// <inheritdoc />
        protected override void OnRenderSizeChanged(SizeChangedInfo info)
        {
            base.OnRenderSizeChanged(info);
            ApplyFramebufferSize(info.NewSize);
        }

        private void ApplyFramebufferSize(Size logicalSize)
        {
            if (logicalSize.Width <= 0 || logicalSize.Height <= 0)
                return;

            var width = Math.Max((int)Math.Round(logicalSize.Width * dpiScale.DpiScaleX), 1);
            var height = Math.Max((int)Math.Round(logicalSize.Height * dpiScale.DpiScaleY), 1);
            Trace.WriteLine($"{width} {height}");

            var firstSize = !hasRenderSize;
            hasRenderSize = true;
            mainCamera.Width = width;
            mainCamera.Height = height;
            if (pendingInitialCameraFit && mainCameraController != null)
            {
                ApplyInitialModelCamera(mainCamera, mainCameraController, testScene, loadedActiveViewport, initialCameraMode);
                pendingInitialCameraFit = false;
            }
            if (firstSize && activeLayout != null)
            {
                // A drawing loaded before layout used the provisional framebuffer aspect ratio.
                DxfViewportCamera.ConfigurePaper(activeLayout.PaperCamera, activeLayout.Data.PaperBounds, width, height);
                activeLayout.PaperController.SetInitCamera(activeLayout.PaperCamera);
            }
            else if (activeLayout != null)
                ResizePaperCamera(activeLayout, width, height);
            if (enteredViewportCamera != null)
                ResizeViewportCamera(enteredViewportCamera, width, height);
            SyncCameraNotifications();
            RequestRender();
        }

        private void OnGlRender(TimeSpan dt)
        {
            Draw(dt);
            FrameRendered?.Invoke(this, dt);
        }

        private void Draw(TimeSpan dt)
        {
            if (rendererContext == null || testRenderScene == null)
                return;
            if (enteredViewport is not null && enteredViewportCamera is not null)
            {
                ApplyViewportFrozenLayers(enteredViewport);
                try
                {
                    FrameRenderer.Render(
                        rendererContext,
                        enteredViewportCamera,
                        testRenderScene,
                        VisualStyleCatalog.Get(DxfViewportCamera.ToVisualStyle(enteredViewport.Data)),
                        showGrid: enteredViewport.Data.Grid.Enabled,
                        backgroundColor: Colors.White,
                        selectionScene: selectionRenderScene,
                        dpiScaleX: (float)dpiScale.DpiScaleX,
                        dpiScaleY: (float)dpiScale.DpiScaleY,
                        gridScale: GridScaleFor(enteredViewportCamera, enteredViewport.Data.Grid));
                }
                finally
                {
                    RestoreViewportFrozenLayers(enteredViewport);
                }
                return;
            }

            if (activeLayout is not null)
            {
                activeLayout.PaperCamera.Width = mainCamera.Width;
                activeLayout.PaperCamera.Height = mainCamera.Height;
                DrawLayout(rendererContext, testRenderScene, activeLayout, dpiScale, selectedEntity?.Id, selectionRenderScene, selectedEntityScene);
                return;
            }

            var descriptor = VisualStyleCatalog.Get(VisualStyle);
            FrameRenderer.Render(
                rendererContext,
                mainCamera,
                testRenderScene,
                descriptor,
                ShowGrid,
                ViewportBackgroundColor,
                ucsScene: axisScene,
                compassScene: compassScene,
                selectionScene: selectionRenderScene,
                compassCamera: compassCamera,
                dpiScaleX: (float)dpiScale.DpiScaleX,
                dpiScaleY: (float)dpiScale.DpiScaleY);
        }

        private bool TryGetCompassBounds(out NavigationCompassBounds bounds) =>
            NavigationCompassLayout.TryCreate(
                mainCamera.Width,
                mainCamera.Height,
                (float)dpiScale.DpiScaleX,
                (float)dpiScale.DpiScaleY,
                out bounds);
    }
}
