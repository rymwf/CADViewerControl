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
    public class CADViewerControl : GLWpfControl, IDisposable
    {
        private static readonly PropertyInfo? GlWpfContextProperty = typeof(GLWpfControl).GetProperty("Context");
        private static Type? cachedContextType;
        private static PropertyInfo? cachedIsCurrentProperty;
        private static MethodInfo? cachedMakeCurrentMethod;

        private SceneType testScene = new SceneType();
        private SceneType? selectedEntityScene;
        private RenderScene? testRenderScene;
        private RenderScene? selectionRenderScene;
        private RenderScene? axisScene;
        private RenderScene? compassScene;
        private RendererContext? rendererContext;

        private CameraType mainCamera = new CameraType();
        private CameraType compassCamera = new CameraType();
        private CameraController mainCameraController = null!;
        private List<LoadedLayout> loadedLayouts = [];
        private LoadedLayout? activeLayout;
        private LoadedViewport? enteredViewport;
        private CameraType? enteredViewportCamera;
        private CameraController? enteredViewportController;

        private DpiScale dpiScale = new DpiScale(1.0, 1.0);
        private bool glReady;
        private readonly DxfLoadCoordinator loadCoordinator = new();
        private IReadOnlyList<string> hatchPatternFiles = Array.Empty<string>();
        private int maxHatchPatternSegments = HatchConversion.DefaultMaxHatchPatternSegments;
        private HatchGradientShiftOptions gradientShiftOptions = HatchGradientShiftOptions.Default;
        private FontOptions fontOptions = FontOptions.Default;
        private InitialCameraMode initialCameraMode = InitialCameraMode.FitVisibleExtents;
        private DxfActiveViewportData? loadedActiveViewport;
        private bool hasRenderSize;
        private bool pendingInitialCameraFit;
        private bool initStarted;
        private bool resourcesReleased;
        private bool disposed;
        private bool glWpfStarted;
        private bool reinitOnNextLoad;
        private bool renderOnDemand;
        private bool showGrid = true;
        private VisualStyle visualStyle = VisualStyle.TwoDWireframe;
        private System.Windows.Media.Color viewportBackgroundColor = ViewportBackground.DefaultColor;
        private ViewerEntityDetails? selectedEntity;
        private Point? leftClickStart;
        private bool leftClickMoved;
        private bool compassDragActive;
        private Point lastCompassDragPosition;

        /// <summary>Outcome of the most recent DXF load, including loads initiated by file drop.</summary>
        public DxfLoadResult? LastDxfLoadResult { get; private set; }

        /// <summary>Raised on the viewer Dispatcher as the current asynchronous DXF load advances.</summary>
        public event EventHandler<DxfLoadProgressEventArgs>? LoadProgressChanged;

        /// <summary>Raised on the viewer Dispatcher when an asynchronous DXF load attempt completes.</summary>
        public event EventHandler<DxfLoadCompletedEventArgs>? LoadCompleted;

        /// <summary>Names of the loaded model and paper-space layouts.</summary>
        public IReadOnlyList<string> LayoutNames
        {
            get
            {
                VerifyDispatcherAccess();
                return new[] { "Model" }.Concat(loadedLayouts.Select(layout => layout.Data.Name)).ToArray();
            }
        }

        /// <summary>Name of the currently displayed layout, or <c>Model</c>.</summary>
        public string ActiveLayoutName
        {
            get
            {
                VerifyDispatcherAccess();
                return activeLayout?.Data.Name ?? "Model";
            }
        }

        /// <summary>Raised after the active layout changes or a new drawing is loaded.</summary>
        public event EventHandler? ActiveLayoutChanged;

        /// <summary>Raised when any layer's visibility or frozen state changes.</summary>
        public event EventHandler? LayerVisibilityChanged;

        /// <summary>Raised when entering or exiting a paper-space model viewport.</summary>
        public event EventHandler? ActiveViewportChanged;

        /// <summary>Whether the user is currently interacting inside a paper-space model viewport.</summary>
        public bool IsInViewport
        {
            get
            {
                VerifyDispatcherAccess();
                return enteredViewport != null;
            }
        }

        /// <summary>Exits the active paper-space model viewport back to paper space.</summary>
        public void ExitActiveViewport()
        {
            VerifyDispatcherAccess();
            if (enteredViewport != null)
                ExitViewport();
        }

        /// <summary>Path of the most recent DXF load attempt (including drag-and-drop).</summary>
        public string? LastLoadedPath { get; private set; }

        /// <summary>
        /// Ordered PAT files or directories used when a predefined or custom DXF hatch has no embedded
        /// line definitions. Directory entries load top-level <c>*.pat</c> files sorted by file name
        /// (case-insensitive). Relative paths are resolved from the drawing directory. Top-level
        /// <c>*.pat</c> files under the application's <c>Patterns</c> directory
        /// (<c>AppContext.BaseDirectory\Patterns</c>) are also loaded automatically after these entries.
        /// The setting applies to subsequent loads.
        /// </summary>
        public IReadOnlyList<string> HatchPatternFiles
        {
            get => hatchPatternFiles;
            set
            {
                VerifyDispatcherAccess();
                ArgumentNullException.ThrowIfNull(value);
                hatchPatternFiles = Array.AsReadOnly(value.ToArray());
            }
        }

        /// <summary>
        /// Maximum number of line segments and dots generated for a single patterned HATCH entity.
        /// Defaults to 100,000 (matching AutoCAD's MAXHATCH default); valid range is 100 to 10,000,000.
        /// Changes apply to subsequent DXF loads.
        /// </summary>
        public int MaxHatchPatternSegments
        {
            get => maxHatchPatternSegments;
            set
            {
                VerifyDispatcherAccess();
                maxHatchPatternSegments = HatchConversion.ValidateMaxHatchPatternSegments(value, nameof(value));
            }
        }

        /// <summary>
        /// Parameters for the configurable normalized offset used by shifted radial HATCH gradients.
        /// Changes apply to subsequent DXF loads.
        /// </summary>
        public HatchGradientShiftOptions GradientShiftOptions
        {
            get => gradientShiftOptions;
            set
            {
                VerifyDispatcherAccess();
                ArgumentNullException.ThrowIfNull(value);
                gradientShiftOptions = value;
            }
        }

        /// <summary>
        /// Font search paths, substitutions, and fallback families used when resolving DXF text styles.
        /// Relative search paths resolve from the drawing directory. Changes apply to subsequent loads.
        /// </summary>
        public FontOptions FontOptions
        {
            get => fontOptions;
            set
            {
                VerifyDispatcherAccess();
                ArgumentNullException.ThrowIfNull(value);
                fontOptions = value;
            }
        }

        /// <summary>
        /// Controls how the model-space camera is initialized after loading a DXF drawing.
        /// Changes apply to subsequent DXF loads.
        /// </summary>
        public InitialCameraMode InitialCameraMode
        {
            get => initialCameraMode;
            set
            {
                VerifyDispatcherAccess();
                initialCameraMode = value;
            }
        }

        /// <summary>Currently selected entity, or null when no entity is selected.</summary>
        public ViewerEntityDetails? SelectedEntity
        {
            get
            {
                VerifyDispatcherAccess();
                return selectedEntity;
            }
        }

        /// <summary>Fired when viewport picking or host interaction changes the selected entity.</summary>
        public event EventHandler<ViewerEntitySelectionChangedEventArgs>? SelectionChanged;

        /// <summary>
        /// When true, the control renders only after <see cref="RequestRender"/> or state/input changes
        /// rather than continuously every WPF composition tick. Must be configured before <see cref="Init"/>
        /// for GLWpfControl to stop continuous rendering.
        /// </summary>
        public bool RenderOnDemand
        {
            get
            {
                VerifyDispatcherAccess();
                return renderOnDemand;
            }
            set
            {
                VerifyDispatcherAccess();
                if (renderOnDemand == value)
                    return;
                renderOnDemand = value;
                if (initStarted)
                {
                    RenderContinuously = !renderOnDemand;
                    RequestRender();
                }
            }
        }

        /// <summary>Marks the viewport dirty and schedules a frame when <see cref="RenderOnDemand"/> is enabled.</summary>
        public void RequestRender()
        {
            VerifyDispatcherAccess();
            if (!resourcesReleased && !disposed)
                InvalidateVisual();
        }

        public bool ShowGrid
        {
            get => showGrid;
            set
            {
                VerifyDispatcherAccess();
                if (showGrid == value)
                    return;
                showGrid = value;
                RequestRender();
            }
        }

        /// <summary>Current adaptive minor and major grid spacing, in drawing units.</summary>
        public GridSpacingInfo CurrentGridSpacing
        {
            get
            {
                VerifyDispatcherAccess();
                var scale = enteredViewport != null && enteredViewportCamera != null
                    ? GridScaleFor(enteredViewportCamera, enteredViewport.Data.Grid)
                    : activeLayout != null
                        ? GridScaleFor(activeLayout.PaperCamera, activeLayout.Data.PaperGrid)
                        : GridScale.ForCamera(InteractionCamera);
                return new GridSpacingInfo(scale.MinorStep, scale.MajorStep);
            }
        }

        /// <summary>Viewport visual style (AutoCAD-like: wireframe, shaded, realistic, x-ray, …).</summary>
        public VisualStyle VisualStyle
        {
            get => visualStyle;
            set
            {
                VerifyDispatcherAccess();
                if (visualStyle == value)
                    return;
                visualStyle = value;
                RequestRender();
            }
        }

        /// <summary>Opaque viewport background color, also used to fill WIPEOUT masks.</summary>
        public System.Windows.Media.Color ViewportBackgroundColor
        {
            get
            {
                VerifyDispatcherAccess();
                return viewportBackgroundColor;
            }
            set
            {
                VerifyDispatcherAccess();
                if (viewportBackgroundColor == value)
                    return;
                viewportBackgroundColor = value;
                RequestRender();
            }
        }

        /// <summary>Whether the camera is in orthographic projection mode.</summary>
        public bool IsOrtho
        {
            get
            {
                VerifyDispatcherAccess();
                return InteractionCamera.IsOrtho;
            }
            set
            {
                VerifyDispatcherAccess();
                if (activeLayout != null && enteredViewport == null)
                    return;
                var camera = InteractionCamera;
                if (camera.IsOrtho == value)
                    return;
                pendingInitialCameraFit = false;
                if (InteractionController != null)
                    InteractionController.SetProjection(value);
                else
                    camera.IsOrtho = value;
                RequestRender();
            }
        }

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
            if (disposed)
                throw new ObjectDisposedException(nameof(CADViewerControl));
            if (initStarted)
                return;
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
                if (!glWpfStarted)
                {
                    base.Start(settings);
                    glWpfStarted = true;
                }
                else
                {
                    MakeControlContextCurrent();
                }

                RenderContinuously = !renderOnDemand;

                dpiScale = VisualTreeHelper.GetDpi(this);

#if DEBUG
                Trace.WriteLine(GL.GetString(StringName.Vendor));
                Trace.WriteLine(GL.GetString(StringName.Version));
                Trace.WriteLine(GL.GetString(StringName.Renderer));
                Trace.WriteLine(GL.GetString(StringName.ShadingLanguageVersion));
                Trace.WriteLine($"MSAA Samples={settings.Samples}, SupportsMSAA={SupportsMSAA}");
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
                mainCameraController.DpiScale = (float)Math.Max(dpiScale.DpiScaleX, 1.0);
                if (ActualWidth > 0 && ActualHeight > 0)
                    ApplyFramebufferSize(new Size(ActualWidth, ActualHeight));

                var axisData = new SceneType();
                SceneType.BuildAxis(axisData);
                axisScene = rendererContext.UploadScene(axisData);
                var compassData = new SceneType();
                SceneType.BuildCompass(compassData);
                compassScene = rendererContext.UploadScene(compassData);
                testRenderScene = rendererContext.UploadScene(testScene);

                glReady = true;
                Render -= Draw;
                Render += Draw;
                RequestRender();
            }
            catch
            {
                glReady = false;
                initStarted = false;
                Render -= Draw;
                Unloaded -= OnControlUnloaded;
                axisScene?.Dispose();
                axisScene = null;
                compassScene?.Dispose();
                compassScene = null;
                testRenderScene?.Dispose();
                testRenderScene = null;
                rendererContext?.Dispose();
                rendererContext = null;
                throw;
            }
        }

        public new void Dispose()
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
                base.Dispose();
                GC.SuppressFinalize(this);
            }
        }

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
            ActiveLayoutChanged?.Invoke(this, EventArgs.Empty);
            RequestRender();
            return true;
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
            var outcome = DXFLoader.Load(path, CancellationToken.None, hatchPatternFiles, gradientShiftOptions, fontOptions: fontOptions, maxHatchPatternSegments: maxHatchPatternSegments);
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
            {
                var notInitialized = SetLoadResult(new DxfLoadResult(
                    DxfLoadStatus.Failed,
                    errorMessage: "Initialize the control with Init() before loading a DXF file."));
                try
                {
                    LoadCompleted?.Invoke(this, new DxfLoadCompletedEventArgs(path, notInitialized));
                }
                catch (Exception exception)
                {
                    Trace.WriteLine($"Load completed callback failed: {exception.Message}");
                }
                return notInitialized;
            }

            return await LoadDxfAsyncCore(path, cancellationToken, ApplyLoadOutcome).ConfigureAwait(true);
        }

        internal async Task<DxfLoadResult> LoadDxfAsyncCore(
            string path, CancellationToken cancellationToken, Func<DxfLoadOutcome, DxfLoadResult> applyOutcome)
        {
            VerifyDispatcherAccess();
            var patternFiles = hatchPatternFiles;
            var shiftOptions = gradientShiftOptions;
            var fonts = fontOptions;
            var maxHatchSegments = maxHatchPatternSegments;

            var request = loadCoordinator.Begin(cancellationToken);
            try
            {
                PublishLoadProgress(request, new DxfLoadProgressEventArgs(
                    path,
                    DxfLoadProgressStage.ReadingFile,
                    string.Empty,
                    0,
                    0));
            }
            catch
            {
                loadCoordinator.Complete(request);
                var failed = SetLoadResult(new DxfLoadResult(DxfLoadStatus.Failed, errorMessage: "Load progress callback failed."));
                return CompleteLoadRequest(request, path, failed);
            }

            DxfLoadOutcome outcome;
            try
            {
                outcome = await Task.Run(
                    () => DXFLoader.Load(
                        path,
                        request.Token,
                        patternFiles,
                        shiftOptions,
                        progress => PublishLoadProgress(request, progress),
                        fonts,
                        maxHatchSegments),
                    request.Token).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                if (!loadCoordinator.IsCurrent(request))
                    return new DxfLoadResult(DxfLoadStatus.Failed, errorMessage: "Load superseded.");
                var cancelled = SetLoadResult(new DxfLoadResult(DxfLoadStatus.Failed, errorMessage: "Load cancelled."));
                return CompleteLoadRequest(request, path, cancelled);
            }

            if (!loadCoordinator.CanCommit(request))
            {
                DisposeOutcomeScenes(outcome);
                if (!loadCoordinator.IsCurrent(request))
                    return new DxfLoadResult(DxfLoadStatus.Failed, errorMessage: "Load superseded.");

                var cancelled = SetLoadResult(new DxfLoadResult(DxfLoadStatus.Failed, errorMessage: "Load cancelled."));
                return CompleteLoadRequest(request, path, cancelled);
            }

            if (outcome.Scene != null)
            {
                PublishLoadProgress(request, new DxfLoadProgressEventArgs(
                    path,
                    DxfLoadProgressStage.UploadingToGpu,
                    string.Empty,
                    0,
                    0));
                if (!loadCoordinator.CanCommit(request))
                {
                    DisposeOutcomeScenes(outcome);
                    if (!loadCoordinator.IsCurrent(request))
                        return new DxfLoadResult(DxfLoadStatus.Failed, errorMessage: "Load superseded.");

                    var cancelled = SetLoadResult(new DxfLoadResult(DxfLoadStatus.Failed, errorMessage: "Load cancelled."));
                    return CompleteLoadRequest(request, path, cancelled);
                }
            }

            try
            {
                var result = applyOutcome(outcome);
                return CompleteLoadRequest(request, path, result);
            }
            catch (Exception exception)
            {
                DisposeOutcomeScenes(outcome);
                var failed = SetLoadResult(new DxfLoadResult(DxfLoadStatus.Failed, errorMessage: exception.Message));
                return CompleteLoadRequest(request, path, failed);
            }
        }

        private void PublishLoadProgress(DxfLoadRequest request, DxfLoadProgressEventArgs progress)
        {
            if (!Dispatcher.CheckAccess())
            {
                if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
                    return;

                try
                {
                    _ = Dispatcher.BeginInvoke(
                        DispatcherPriority.Background,
                        new Action(() => PublishLoadProgress(request, progress)));
                }
                catch (Exception ex) when (ex is InvalidOperationException or TaskCanceledException)
                {
                }
                return;
            }

            if (loadCoordinator.CanCommit(request))
            {
                try
                {
                    LoadProgressChanged?.Invoke(this, progress);
                }
                catch (Exception exception)
                {
                    Trace.WriteLine($"Load progress callback failed: {exception.Message}");
                }
            }
        }

        private DxfLoadResult CompleteLoadRequest(DxfLoadRequest request, string path, DxfLoadResult result)
        {
            loadCoordinator.Complete(request);
            if (loadCoordinator.IsCurrent(request))
            {
                try
                {
                    LoadCompleted?.Invoke(this, new DxfLoadCompletedEventArgs(path, result));
                }
                catch (Exception exception)
                {
                    Trace.WriteLine($"Load completed callback failed: {exception.Message}");
                }
            }
            return result;
        }

        internal static bool ApplyInitialModelCamera(
            CameraType camera,
            CameraController controller,
            SceneType scene,
            DxfActiveViewportData? activeViewport,
            InitialCameraMode mode)
        {
            if (mode == InitialCameraMode.DxfActiveViewportOrFit && activeViewport != null)
            {
                var moveSpeed = DxfViewportCamera.ConfigureActiveViewport(
                    camera,
                    activeViewport,
                    scene.AABB,
                    camera.Width,
                    camera.Height);
                controller.SetInitCamera(camera, moveSpeed);
                return true;
            }

            var fitBounds = scene.ComputeVisibleAABB();
            if (!fitBounds.IsValid)
                return false;

            var fitMoveSpeed = CameraFitter.FitBounds(camera, fitBounds, preserveOrientation: false);
            controller.SetInitCamera(camera, fitMoveSpeed);
            return true;
        }

        private static void RestoreCameraState(CameraType target, CameraType snapshot)
        {
            target.ParentTransform = snapshot.ParentTransform;
            target.LocalTransform = snapshot.LocalTransform;
            target.OrthoScale = snapshot.OrthoScale;
            target.IsOrtho = snapshot.IsOrtho;
            target.Fovy = snapshot.Fovy;
            target.ZNear = snapshot.ZNear;
            target.ZFar = snapshot.ZFar;
            target.OrthoDepthHalfRange = snapshot.OrthoDepthHalfRange;
        }

        private DxfLoadResult ApplyLoadOutcome(DxfLoadOutcome outcome)
        {
            if (outcome.Scene == null)
                return SetLoadResult(outcome.Result);

            var candidateData = outcome.Scene;
            RenderScene? candidate = null;
            List<LoadedLayout> candidateLayouts = [];
            var previousCamera = (CameraType)mainCamera.Clone();
            var previousInitCamera = (CameraType)mainCameraController.InitCamera.Clone();
            var previousMoveSpeed = mainCameraController.MoveSpeed3D;
            var previousInitMoveSpeed = mainCameraController.InitMoveSpeed3D;
            var cameraInitialized = false;
            try
            {
                if (!glReady || rendererContext == null)
                    throw new InvalidOperationException("The viewer control is no longer initialized.");
                MakeControlContextCurrent();

                candidate = rendererContext.UploadScene(candidateData);
                candidateLayouts = UploadLayouts(rendererContext, outcome.Layouts ?? [], candidateData, mainCamera.Width, mainCamera.Height);

                cameraInitialized = ApplyInitialModelCamera(
                    mainCamera,
                    mainCameraController,
                    candidateData,
                    outcome.ActiveViewport,
                    initialCameraMode);
                if (cameraInitialized)
                    mainCamera.UploadToGPU();
            }
            catch (Exception e)
            {
                // Before model upload succeeds, the loader still owns *all* CPU scenes.
                // The camera is untouched and there may be no current OpenGL context.
                if (candidate == null)
                {
                    DisposeOutcomeScenes(outcome);
                    return SetLoadResult(outcome.Result.WithFailure(e.Message));
                }
                RestoreCameraState(mainCamera, previousCamera);
                mainCameraController.InitCamera = previousInitCamera;
                mainCameraController.MoveSpeed3D = previousMoveSpeed;
                mainCameraController.InitMoveSpeed3D = previousInitMoveSpeed;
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
                    try { DisposeLayoutSet(candidateLayouts); }
                    finally { candidate.Dispose(); }
                }
                catch (Exception disposeError)
                {
                    Trace.WriteLine($"Failed to release temporary DXF scene: {disposeError.Message}");
                }
                return SetLoadResult(outcome.Result.WithFailure(e.Message));
            }

            // A host callback can synchronously open another drawing or dispose the viewer.
            // Publish only after the swap and all GL work for this request are complete.
            var previousSelection = selectedEntity;
            selectedEntity = null;
            selectedEntityScene = null;
            RebuildSelectionOverlay();
            var previousScene = testScene;
            var previousRenderScene = testRenderScene;
            var previousLayouts = loadedLayouts;
            var wasInViewport = DetachViewport();
            testScene = candidateData;
            testRenderScene = candidate;
            loadedLayouts = candidateLayouts;
            loadedActiveViewport = outcome.ActiveViewport;
            if (outcome.ActiveViewport?.VisualStyle is { } loadedVisualStyle)
                visualStyle = loadedVisualStyle;
            pendingInitialCameraFit = cameraInitialized && !hasRenderSize;
            activeLayout = loadedLayouts.FirstOrDefault(layout => layout.Data.IsInitiallyActive);
            SyncLayoutLayerVisibility();
            RequestRender();
            var result = SetLoadResult(outcome.Result);
            try
            {
                try { DisposeLayoutSet(previousLayouts); }
                finally
                {
                    if (previousRenderScene != null)
                        previousRenderScene.Dispose();
                    else
                        previousScene.Dispose();
                }
            }
            catch (Exception e)
            {
                Trace.WriteLine($"Failed to release previous DXF scene: {e.Message}");
            }
            NotifySceneTransition(previousSelection, wasInViewport, candidate);
            return result;
        }

        private void NotifySceneTransition(ViewerEntityDetails? previousSelection, bool wasInViewport, RenderScene? committed)
        {
            if (previousSelection != null)
            {
                try
                {
                    SelectionChanged?.Invoke(this, new ViewerEntitySelectionChangedEventArgs(previousSelection, null));
                }
                catch (Exception exception)
                {
                    Trace.WriteLine($"Selection callback failed: {exception.Message}");
                }
            }
            if (wasInViewport && ReferenceEquals(testRenderScene, committed))
            {
                try
                {
                    ActiveViewportChanged?.Invoke(this, EventArgs.Empty);
                }
                catch (Exception exception)
                {
                    Trace.WriteLine($"Active viewport callback failed: {exception.Message}");
                }
            }
            if (committed != null && ReferenceEquals(testRenderScene, committed))
            {
                try
                {
                    ActiveLayoutChanged?.Invoke(this, EventArgs.Empty);
                }
                catch (Exception exception)
                {
                    Trace.WriteLine($"Active layout callback failed: {exception.Message}");
                }
            }
        }

        internal static List<LoadedLayout> UploadLayouts(
            RendererContext renderer,
            IReadOnlyList<DxfLayoutSceneData> layoutData,
            SceneType modelSceneData,
            int viewportWidth,
            int viewportHeight)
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
                        var paperController = new CameraController(paperCamera, adjustOrthographicDistance: false);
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

        private static void DisposeOutcomeScenes(DxfLoadOutcome outcome)
        {
            outcome.Scene?.Dispose();
            foreach (var layout in outcome.Layouts ?? [])
            {
                layout.PaperScene.Dispose();
                layout.PaperSheetScene?.Dispose();
                layout.ViewportBorderScene.Dispose();
            }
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
            var context = GlWpfContextProperty?.GetValue(this)
                ?? throw new InvalidOperationException("The OpenGL context is not available.");
            var contextType = context.GetType();
            if (!ReferenceEquals(cachedContextType, contextType))
            {
                cachedIsCurrentProperty = contextType.GetProperty("IsCurrent");
                cachedMakeCurrentMethod = contextType.GetMethod("MakeCurrent", Type.EmptyTypes);
                cachedContextType = contextType;
            }
            if (cachedIsCurrentProperty?.GetValue(context) is not true)
            {
                var makeCurrent = cachedMakeCurrentMethod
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
            if (disposed || !reinitOnNextLoad)
                return;
            Loaded -= OnControlLoaded;
            ResumeAfterUnload();
        }

        private void SuspendForUnload()
        {
            if (!initStarted || resourcesReleased)
                return;

            glReady = false;
            resourcesReleased = true;
            CancelInteractionDrag();
            if (IsMouseCaptured)
                ReleaseMouseCapture();
            Render -= Draw;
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
                Init();
                reinitOnNextLoad = false;
                return;
            }

            resourcesReleased = false;
            glReady = true;
            reinitOnNextLoad = false;
            Unloaded -= OnControlUnloaded;
            Unloaded += OnControlUnloaded;
            Render -= Draw;
            Render += Draw;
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
            if (IsMouseCaptured)
                ReleaseMouseCapture();
            Render -= Draw;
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
                Trace.WriteLine($"Unable to make the viewer context current during release: {contextError.Message}");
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
            NotifySceneTransition(previousSelection, wasInViewport, committed: null);
        }

        protected override void OnDrop(DragEventArgs e)
        {
            if (e.Data?.GetDataPresent(DataFormats.FileDrop) != true)
                return;

            if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files &&
                !string.IsNullOrWhiteSpace(files[0]))
            {
                var fileName = files[0];
                if (fileName.EndsWith(".dxf", StringComparison.OrdinalIgnoreCase))
                    _ = LoadDxfAsync(fileName);
                else
                    Trace.WriteLine($"Ignoring dropped non-DXF file: {fileName}");
            }
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.Escape && enteredViewport != null)
            {
                ExitViewport();
                e.Handled = true;
            }
        }
        protected override void OnKeyUp(KeyEventArgs e)
        {
            if (activeLayout == null || enteredViewport != null)
            {
                if (e.Key == Key.Space)
                    pendingInitialCameraFit = false;
                InteractionController?.OnKeyUp(e);
            }

            if (e.Key == Key.D0)
            {
                ShowAllLayers();
                return;
            }

            var hotkeyLayerCount = Math.Min(testScene.Layers.Count, 9);
            for (var i = 0; i < hotkeyLayerCount; i++)
            {
                if (e.Key == Key.D1 + i)
                {
                    for (var j = 0; j < testScene.Layers.Count; j++)
                        testScene.Layers[j].Enable = false;
                    testScene.Layers[i].Enable = true;
                    testScene.Layers[i].Frozen = false;
                    ClearSelectionIfHidden();
                    SyncLayoutLayerVisibility();
                    LayerVisibilityChanged?.Invoke(this, EventArgs.Empty);
                    RequestRender();
                    break;
                }
            }
            RequestRender();
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (mainCameraController == null || resourcesReleased) return;
            if (Focusable && !IsKeyboardFocused)
                Focus();
            var pos = Map2Pixel(e.GetPosition(this));
            if (activeLayout != null && enteredViewport == null && e.ClickCount >= 2 &&
                TryGetViewportAt(pos, out var targetViewport, out _))
            {
                EnterViewport(targetViewport);
                e.Handled = true;
                return;
            }

            if (activeLayout == null && enteredViewport == null && compassScene != null && TryGetCompassBounds(out var compassBounds) &&
                compassBounds.Contains((float)pos.X, (float)pos.Y))
            {
                pendingInitialCameraFit = false;
                compassDragActive = true;
                lastCompassDragPosition = pos;
                leftClickStart = null;
                leftClickMoved = false;
                CaptureMouse();
                e.Handled = true;
                return;
            }

            leftClickStart = e.GetPosition(this);
            leftClickMoved = false;
            if (!InteractionCamera.IsOrtho)
            {
                pendingInitialCameraFit = false;
                InteractionController.OnMouseLeftButtonDown(pos);
                CaptureMouse();
            }
        }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (mainCameraController == null || resourcesReleased) return;

            if (compassDragActive)
            {
                compassDragActive = false;
                if (IsMouseCaptured)
                    ReleaseMouseCapture();
                e.Handled = true;
                return;
            }

            var position = e.GetPosition(this);
            var pos = Map2Pixel(e.GetPosition(this));
            InteractionController.OnMouseLeftButtonUp(pos);
            ReleaseCaptureIfIdle();
            if (leftClickStart is Point start && !leftClickMoved && (position - start).Length <= 4.0)
                PickEntityAtPixel(pos);
            leftClickStart = null;
            leftClickMoved = false;
        }
        protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
        {
            if (mainCameraController == null || resourcesReleased) return;
            if (Focusable && !IsKeyboardFocused)
                Focus();
            pendingInitialCameraFit = false;
            var pos = Map2Pixel(e.GetPosition(this));
            InteractionController.OnMouseRightButtonDown(pos);
            CaptureMouse();
            e.Handled = true;
        }
        protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
        {
            if (mainCameraController == null || resourcesReleased) return;
            var pos = Map2Pixel(e.GetPosition(this));
            InteractionController.OnMouseRightButtonUp(pos);
            ReleaseCaptureIfIdle();
            e.Handled = true;
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Middle && mainCameraController != null && !resourcesReleased)
            {
                if (Focusable && !IsKeyboardFocused)
                    Focus();
                pendingInitialCameraFit = false;
                var pos = Map2Pixel(e.GetPosition(this));
                InteractionController.OnMouseMiddleButtonDown(pos);
                CaptureMouse();
                e.Handled = true;
            }
            base.OnMouseDown(e);
        }
        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Middle && mainCameraController != null && !resourcesReleased)
            {
                var pos = Map2Pixel(e.GetPosition(this));
                InteractionController.OnMouseMiddleButtonUp(pos);
                ReleaseCaptureIfIdle();
                e.Handled = true;
            }
            base.OnMouseUp(e);
        }
        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            if (resourcesReleased) return;
            if (Focusable && !IsKeyboardFocused)
                Focus();
            pendingInitialCameraFit = false;
            InteractionController?.OnMouseWheel(e.Delta);
            e.Handled = true;
            RequestRender();
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (mainCameraController == null || resourcesReleased) return;
            var pos = Map2Pixel(e.GetPosition(this));
            if (compassDragActive)
            {
                var delta = pos - lastCompassDragPosition;
                InteractionController.RotateFromNavigationCompass((float)delta.X, (float)delta.Y);
                lastCompassDragPosition = pos;
                e.Handled = true;
                RequestRender();
                return;
            }

            if (leftClickStart is Point start && (e.GetPosition(this) - start).Length > 4.0)
                leftClickMoved = true;
            var wasDragging = InteractionController.IsDragging;
            InteractionController.OnMouseMove(pos);
            if (wasDragging)
                RequestRender();
        }

        private void CancelInteractionDrag()
        {
            compassDragActive = false;
            leftClickStart = null;
            leftClickMoved = false;
            InteractionController?.CancelDrag();
        }

        private void ReleaseCaptureIfIdle()
        {
            if (!compassDragActive && (InteractionController == null || !InteractionController.IsDragging) && IsMouseCaptured)
                ReleaseMouseCapture();
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            CancelInteractionDrag();
            base.OnLostMouseCapture(e);
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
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
            RequestRender();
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

        public void ShowAllLayers()
        {
            VerifyDispatcherAccess();
            foreach (var layer in testScene.Layers)
            {
                layer.Enable = true;
                layer.Frozen = false;
            }
            SyncLayoutLayerVisibility();
            ClearSelectionIfHidden();
            LayerVisibilityChanged?.Invoke(this, EventArgs.Empty);
            RequestRender();
        }
        public void HideAllLayers()
        {
            VerifyDispatcherAccess();
            foreach (var layer in testScene.Layers)
                layer.Enable = false;
            SyncLayoutLayerVisibility();
            ClearSelectionIfHidden();
            LayerVisibilityChanged?.Invoke(this, EventArgs.Empty);
            RequestRender();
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
            var changed = SetLayerStateInScene(testScene, name, isVisible, thawWhenVisible: true);
            SyncLayoutLayerVisibility();
            ClearSelectionIfHidden();
            if (changed && glReady && rendererContext != null)
                RebuildLayoutDrawCaches();
            LayerVisibilityChanged?.Invoke(this, EventArgs.Empty);
            RequestRender();
        }

        private bool SetLayerStateInScene(SceneType scene, string name, bool isVisible, bool thawWhenVisible)
        {
            var layer = scene.GetLayer(name);
            if (layer == null)
                return false;
            var changed = layer.Enable != isVisible || isVisible && thawWhenVisible && layer.Frozen;
            layer.Enable = isVisible;
            if (isVisible && thawWhenVisible)
                layer.Frozen = false;
            if (changed && !ReferenceEquals(scene, testScene))
                scene.RebuildSpatialIndex();
            return changed;
        }

        private bool RebuildRenderScenesForData(SceneType data)
        {
            var found = false;
            if (testRenderScene != null && ReferenceEquals(testRenderScene.Data, data))
            {
                testRenderScene.RebuildDrawBatches();
                found = true;
            }
            foreach (var layout in loadedLayouts)
            {
                if (ReferenceEquals(layout.PaperRenderScene.Data, data))
                {
                    layout.PaperRenderScene.RebuildDrawBatches();
                    found = true;
                }
                if (layout.PaperSheetRenderScene != null && ReferenceEquals(layout.PaperSheetRenderScene.Data, data))
                {
                    layout.PaperSheetRenderScene.RebuildDrawBatches();
                    found = true;
                }
                if (ReferenceEquals(layout.BorderRenderScene.Data, data))
                {
                    layout.BorderRenderScene.RebuildDrawBatches();
                    found = true;
                }
            }
            return found;
        }

        private void RebuildLayoutDrawCaches()
        {
            if (rendererContext == null)
                return;
            MakeControlContextCurrent();
            foreach (var layout in loadedLayouts)
            {
                layout.PaperRenderScene.RebuildDrawBatches();
                layout.BorderRenderScene.RebuildDrawBatches();
                layout.PaperSheetRenderScene?.RebuildDrawBatches();
            }
        }

        /// <summary>Returns whether the named layer is visible (enabled and not frozen), or false if not found.</summary>
        public bool GetLayerVisibility(string name)
        {
            VerifyDispatcherAccess();
            var layer = GetActiveEntityScene().GetLayer(name);
            return layer != null && layer.Enable && !layer.Frozen;
        }

        /// <summary>Returns whether the named layer is frozen, or false if not found.</summary>
        public bool GetLayerFrozen(string name)
        {
            VerifyDispatcherAccess();
            var layer = GetActiveEntityScene().GetLayer(name);
            return layer != null && layer.Frozen;
        }

        /// <summary>Sets the frozen state of the named layer (case-insensitive).</summary>
        public void SetLayerFrozen(string name, bool isFrozen)
        {
            VerifyDispatcherAccess();
            var layer = testScene.GetLayer(name);
            if (layer == null)
                return;
            var changed = layer.Frozen != isFrozen;
            layer.Frozen = isFrozen;
            SyncLayoutLayerVisibility();
            if (changed && glReady && rendererContext != null)
                RebuildLayoutDrawCaches();
            ClearSelectionIfHidden();
            LayerVisibilityChanged?.Invoke(this, EventArgs.Empty);
            RequestRender();
        }

        /// <summary>Toggles orthographic and perspective projection (same as Space key).</summary>
        public void ToggleProjection()
        {
            VerifyDispatcherAccess();
            if (activeLayout != null && enteredViewport == null)
                return;
            pendingInitialCameraFit = false;
            InteractionController?.ToggleProjection();
            RequestRender();
        }
        public void ResetView()
        {
            VerifyDispatcherAccess();
            pendingInitialCameraFit = false;
            InteractionController?.Reset();
            RequestRender();
        }
        public void CenterAndFitContent()
        {
            VerifyDispatcherAccess();
            pendingInitialCameraFit = false;
            if (enteredViewport != null && enteredViewportCamera != null)
            {
                ApplyViewportFrozenLayers(enteredViewport);
                try
                {
                    CenterAndFitBounds(testScene.ComputeVisibleAABB());
                }
                finally
                {
                    RestoreViewportFrozenLayers(enteredViewport);
                }
                return;
            }

            if (activeLayout == null)
            {
                CenterAndFitBounds(testScene.ComputeVisibleAABB());
                return;
            }

            InteractionController?.Reset();
        }
        public void CenterAndFitLayer(string name)
        {
            VerifyDispatcherAccess();
            var layer = testScene.GetLayer(name);
            if (layer == null) return;

            pendingInitialCameraFit = false;
            if (enteredViewport != null)
            {
                ApplyViewportFrozenLayers(enteredViewport);
                try
                {
                    CenterAndFitBounds(testScene.ComputeVisibleLayerAABB(layer));
                }
                finally
                {
                    RestoreViewportFrozenLayers(enteredViewport);
                }
                return;
            }

            CenterAndFitBounds(testScene.ComputeVisibleLayerAABB(layer));
        }

        /// <summary>Returns a snapshot of top-level model-space entities for UI listing.</summary>
        internal IReadOnlyList<ViewerEntitySummary> GetEntitySummaries(SceneType? requestedScene = null)
        {
            VerifyDispatcherAccess();
            var scene = requestedScene ?? (activeLayout != null && enteredViewport == null ? activeLayout.PaperRenderScene.Data : testScene);
            var summaries = new List<ViewerEntitySummary>(scene.EntityMappings.Count);
            foreach (var mapping in scene.EntityMappings.Values.OrderBy(m => m.Id))
            {
                summaries.Add(new ViewerEntitySummary
                {
                    Id = mapping.Id,
                    Handle = mapping.Handle,
                    EntityType = mapping.EntityType,
                    LayerName = mapping.LayerName,
                    HasGeometry = mapping.GeometryRanges.Count > 0 && mapping.AABB.IsValid
                });
            }

            return summaries;
        }

        /// <summary>Returns an immutable property snapshot for an entity, or null for an unknown id.</summary>
        public ViewerEntityDetails? GetEntityDetails(int entityId)
        {
            VerifyDispatcherAccess();
            var scene = ResolveEntitySceneForId(entityId);
            if (!scene.TryGetSceneEntity(entityId, out var entity) || entity == null)
                return null;

            var origin = scene.OriginOffset;
            var bounds = entity.AABB.IsValid
                ? new ViewerEntityBounds(
                    (float)(entity.AABB.Min.X + origin.X), (float)(entity.AABB.Min.Y + origin.Y), (float)(entity.AABB.Min.Z + origin.Z),
                    (float)(entity.AABB.Max.X + origin.X), (float)(entity.AABB.Max.Y + origin.Y), (float)(entity.AABB.Max.Z + origin.Z))
                : null;
            return new ViewerEntityDetails(
                entity.Id,
                entity.Handle,
                entity.EntityType,
                entity.LayerName,
                bounds,
                entity.Properties);
        }

        /// <summary>Selects a loaded entity and raises <see cref="SelectionChanged"/> when it changes.</summary>
        public bool SelectEntity(int entityId)
        {
            VerifyDispatcherAccess();
            var targetScene = ResolveEntitySceneForId(entityId);
            var details = ReferenceEquals(targetScene, testScene)
                ? GetEntityDetails(entityId)
                : GetEntityDetailsFromScene(targetScene, entityId);
            if (details == null)
                return false;

            bool visible;
            if (enteredViewport != null)
            {
                ApplyViewportFrozenLayers(enteredViewport);
                try
                {
                    visible = IsEntityVisible(targetScene, entityId);
                }
                finally
                {
                    RestoreViewportFrozenLayers(enteredViewport);
                }
            }
            else
            {
                visible = IsEntityVisible(targetScene, entityId);
            }

            if (!visible)
                return false;

            SetSelectedEntity(entityId, targetScene);
            return true;
        }

        /// <summary>Clears the current entity selection.</summary>
        public void ClearEntitySelection()
        {
            VerifyDispatcherAccess();
            SetSelectedEntity(null);
        }

        /// <summary>
        /// Centers the camera on the entity AABB (same ortho fit as layers).
        /// Returns false when the id is unknown or the entity has no valid bounds.
        /// </summary>
        public bool CenterAndFitEntity(int entityId)
        {
            VerifyDispatcherAccess();
            var targetScene = ResolveEntitySceneForId(entityId);
            if (!targetScene.TryGetSceneEntity(entityId, out var entity) || entity == null)
                return false;
            if (!entity.AABB.IsValid)
                return false;

            pendingInitialCameraFit = false;
            var camera = ReferenceEquals(targetScene, testScene) ? InteractionCamera : activeLayout!.PaperCamera;
            var controller = ReferenceEquals(targetScene, testScene) ? InteractionController : activeLayout!.PaperController;
            var moveSpeed = CameraFitter.FitBounds(camera, entity.AABB, preserveOrientation: true);
            controller.MoveSpeed3D = moveSpeed;
            RequestRender();
            return true;
        }

        /// <summary>Returns the entity visibility flag, or false when the id is unknown.</summary>
        public bool GetEntityVisibility(int entityId)
        {
            VerifyDispatcherAccess();
            var targetScene = ResolveEntitySceneForId(entityId);
            if (!targetScene.TryGetSceneEntity(entityId, out var entity) || entity == null)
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
            var targetScene = ResolveEntitySceneForId(entityId);
            if (!targetScene.TryGetSceneEntity(entityId, out var entity) || entity == null)
                return false;
            var hasGeometry = targetScene.SetEntityVisibility(entityId, isVisible);
            if (!isVisible && ReferenceEquals(selectedEntityScene, targetScene) && selectedEntity?.Id == entityId)
                SetSelectedEntity(null, targetScene);
            if (hasGeometry && glReady && rendererContext != null)
            {
                MakeControlContextCurrent();
                RebuildRenderScenesForData(targetScene);
            }
            RequestRender();
            return hasGeometry;
        }

        private SceneType ResolveEntitySceneForId(int entityId)
        {
            if (activeLayout != null && enteredViewport == null &&
                activeLayout.PaperRenderScene.Data.TryGetSceneEntity(entityId, out _) &&
                (!testScene.TryGetSceneEntity(entityId, out _) || selectedEntityScene == activeLayout.PaperRenderScene.Data))
                return activeLayout.PaperRenderScene.Data;
            return testScene;
        }

        public bool SetActiveLayoutLayerVisibility(string name, bool isVisible)
        {
            VerifyDispatcherAccess();
            var scene = GetActiveEntityScene();
            if (ReferenceEquals(scene, testScene))
            {
                SetLayerVisibility(name, isVisible);
                return scene.GetLayer(name) != null;
            }
            if (testScene.GetLayer(name) != null)
            {
                // Layer enable/freeze is document-wide; route through the model scene so all
                // loaded layouts and viewport frozen-layer baselines stay synchronized.
                SetLayerVisibility(name, isVisible);
                return true;
            }
            var changed = SetLayerStateInScene(scene, name, isVisible, thawWhenVisible: true);
            if (changed && glReady && rendererContext != null)
                RebuildLayoutDrawCaches();
            if (changed)
            {
                ClearSelectionIfHidden();
                LayerVisibilityChanged?.Invoke(this, EventArgs.Empty);
                RequestRender();
            }
            return changed;
        }

        public IReadOnlyList<ViewerEntitySummary> GetActiveLayoutEntitySummaries()
        {
            VerifyDispatcherAccess();
            var scene = GetActiveEntityScene();
            return scene.EntityMappings.Values.OrderBy(entity => entity.Id)
                .Select(entity => new ViewerEntitySummary
                {
                    Id = entity.Id,
                    Handle = entity.Handle,
                    EntityType = entity.EntityType,
                    LayerName = entity.LayerName,
                    HasGeometry = entity.GeometryRanges.Count > 0 && entity.AABB.IsValid
                })
                .ToArray();
        }

        public IReadOnlyList<ViewerEntitySummary> GetEntitySummaries() => GetActiveLayoutEntitySummaries();

        public ViewerEntityDetails? GetActiveLayoutEntityDetails(int entityId)
        {
            VerifyDispatcherAccess();
            return GetEntityDetailsFromScene(GetActiveEntityScene(), entityId);
        }

        public bool SelectActiveLayoutEntity(int entityId)
        {
            VerifyDispatcherAccess();
            var scene = GetActiveEntityScene();
            if (!scene.TryGetSceneEntity(entityId, out _) || !IsEntityVisible(scene, entityId))
                return false;
            SetSelectedEntity(entityId, scene);
            return true;
        }

        public bool CenterAndFitActiveLayoutEntity(int entityId)
        {
            VerifyDispatcherAccess();
            var scene = GetActiveEntityScene();
            if (!scene.TryGetSceneEntity(entityId, out var entity) || entity == null || !entity.AABB.IsValid)
                return false;
            var camera = ReferenceEquals(scene, testScene) ? InteractionCamera : activeLayout?.PaperCamera;
            var controller = ReferenceEquals(scene, testScene) ? InteractionController : activeLayout?.PaperController;
            if (camera == null || controller == null)
                return false;
            pendingInitialCameraFit = false;
            controller.MoveSpeed3D = CameraFitter.FitBounds(camera, entity.AABB, preserveOrientation: true);
            RequestRender();
            return true;
        }

        public bool GetActiveLayoutEntityVisibility(int entityId)
        {
            VerifyDispatcherAccess();
            var scene = GetActiveEntityScene();
            return scene.TryGetSceneEntity(entityId, out var entity) && entity?.Visible == true;
        }

        public bool GetActiveLayoutLayerVisibility(string name)
        {
            VerifyDispatcherAccess();
            var layer = GetActiveEntityScene().GetLayer(name);
            return layer != null && layer.Enable && !layer.Frozen;
        }

        public bool SetActiveLayoutEntityVisibility(int entityId, bool isVisible)
        {
            VerifyDispatcherAccess();
            var scene = GetActiveEntityScene();
            if (!scene.TryGetSceneEntity(entityId, out var entity) || entity == null)
                return false;
            var hasGeometry = scene.SetEntityVisibility(entityId, isVisible);
            if (!isVisible && ReferenceEquals(selectedEntityScene, scene) && selectedEntity?.Id == entityId)
                SetSelectedEntity(null, scene);
            if (hasGeometry && glReady && rendererContext != null)
            {
                MakeControlContextCurrent();
                RebuildRenderScenesForData(scene);
            }
            RequestRender();
            return hasGeometry;
        }

        private SceneType GetActiveEntityScene() => activeLayout != null && enteredViewport == null
            ? activeLayout.PaperRenderScene.Data
            : testScene;

        internal bool GetLayerVisibility(SceneType scene, string name)
        {
            VerifyDispatcherAccess();
            var layer = scene.GetLayer(name);
            return layer != null && layer.Enable && !layer.Frozen;
        }

        private void CenterAndFitBounds(AABB bounds)
        {
            VerifyDispatcherAccess();
            var camera = enteredViewportCamera ?? mainCamera;
            var controller = enteredViewportController ?? mainCameraController;
            if (!bounds.IsValid || camera == null)
                return;

            var moveSpeed = CameraFitter.FitBounds(camera, bounds, preserveOrientation: true);
            if (controller != null)
                controller.MoveSpeed3D = moveSpeed;
            RequestRender();
        }
        public void ZoomIn()
        {
            VerifyDispatcherAccess();
            InteractionController?.OnMouseWheel(120);
            RequestRender();
        }
        public void ZoomOut()
        {
            VerifyDispatcherAccess();
            InteractionController?.OnMouseWheel(-120);
            RequestRender();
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
            var layer = testScene.GetLayer(name);
            if (layer == null)
                return;

            if (selectedEntity != null && selectedEntityScene != null && selectedEntityScene != testScene &&
                selectedEntityScene.GetLayer(layer.Name) is { } selectedLayer &&
                selectedEntityScene.TryGetSceneEntity(selectedEntity.Id, out var selectedLayoutEntity) &&
                string.Equals(selectedLayoutEntity?.LayerName, selectedLayer.Name, StringComparison.OrdinalIgnoreCase))
                SetSelectedEntity(null, selectedEntityScene);

            testScene.RemoveLayer(layer);
            if (glReady && testRenderScene != null)
            {
                MakeControlContextCurrent();
                testRenderScene.RebuildDrawBatches();
                foreach (var layout in loadedLayouts)
                {
                    if (layout.PaperRenderScene.Data.GetLayer(name) is { } paperLayer)
                        layout.PaperRenderScene.Data.RemoveLayer(paperLayer);
                    if (layout.BorderRenderScene.Data.GetLayer(name) is { } borderLayer)
                        layout.BorderRenderScene.Data.RemoveLayer(borderLayer);
                    if (layout.PaperSheetRenderScene?.Data.GetLayer(name) is { } sheetLayer)
                        layout.PaperSheetRenderScene.Data.RemoveLayer(sheetLayer);
                    layout.PaperRenderScene.RebuildDrawBatches();
                    layout.BorderRenderScene.RebuildDrawBatches();
                    layout.PaperSheetRenderScene?.RebuildDrawBatches();
                }
            }
            if (selectedEntity != null)
            {
                var selectionScene = selectedEntityScene ?? testScene;
                if (!selectionScene.TryGetSceneEntity(selectedEntity.Id, out _) || !IsEntityVisible(selectionScene, selectedEntity.Id))
                {
                    SetSelectedEntity(null, selectionScene);
                }
                else
                {
                    selectedEntity = ReferenceEquals(selectionScene, testScene)
                        ? GetEntityDetails(selectedEntity.Id)
                        : GetEntityDetailsFromScene(selectionScene, selectedEntity.Id);
                    RebuildSelectionOverlay();
                }
            }
            SyncLayoutLayerVisibility();
            LayerVisibilityChanged?.Invoke(this, EventArgs.Empty);
            RequestRender();
        }
        internal Vec3d SceneOriginOffset => testScene.OriginOffset;

        public void MoveToPoint(float x, float y, float z) => MoveToPoint((double)x, (double)y, (double)z);

        public void MoveToPoint(double x, double y, double z)
        {
            VerifyDispatcherAccess();
            if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z))
                return;
            pendingInitialCameraFit = false;
            if (activeLayout == null || enteredViewport != null)
            {
                var origin = testScene.OriginOffset;
                x -= origin.X;
                y -= origin.Y;
                z -= origin.Z;
            }
            InteractionCamera.ParentTransform.Translation = ((float)x, (float)y, (float)z);
            InteractionCamera.LocalTransform.Translation = new Vector3(0f, 0f, InteractionCamera.LocalTransform.Translation.Z);
            RequestRender();
        }

        private void PickEntityAtPixel(Point pixel)
        {
            if (!glReady)
            {
                SetSelectedEntity(null, activeLayout?.PaperRenderScene.Data ?? testScene);
                return;
            }

            var pixelTolerance = 6f * (float)Math.Max(dpiScale.DpiScaleX, 1.0);
            if (activeLayout != null && enteredViewport == null && activeLayout.PaperRenderScene.Data.SpatialIndex != null)
            {
                var paperCam = activeLayout.PaperCamera;
                paperCam.CreatePickRay((float)pixel.X, (float)pixel.Y, out var pOrigin, out var pDir);
                if (activeLayout.PaperRenderScene.Data.TryPickEntity(
                        OpenTkAdapter.FromOpenTk(pOrigin),
                        OpenTkAdapter.FromOpenTk(pDir),
                        distance => paperCam.OrthoScale * pixelTolerance,
                        out var paperEntityId,
                        allowSurfaceTrianglePick: false,
                        face3DEdges: StyleRenderPlan.From(VisualStyleCatalog.Get(VisualStyle.TwoDWireframe)).MeshEdgesFilter))
                {
                    SetSelectedEntity(paperEntityId, activeLayout.PaperRenderScene.Data);
                    return;
                }
            }

            if (testScene.SpatialIndex == null)
            {
                SetSelectedEntity(null, activeLayout?.PaperRenderScene.Data ?? testScene);
                return;
            }

            var camera = mainCamera;
            var cameraPixel = pixel;
            LoadedViewport? viewportForPick = null;
            var effectiveStyle = VisualStyle;
            if (enteredViewportCamera != null && enteredViewport != null)
            {
                camera = enteredViewportCamera;
                viewportForPick = enteredViewport;
                effectiveStyle = DxfViewportCamera.ToVisualStyle(enteredViewport.Data);
            }
            else if (activeLayout != null)
            {
                if (!TryGetViewportAt(pixel, out var layoutViewport, out cameraPixel))
                {
                    SetSelectedEntity(null, activeLayout.PaperRenderScene.Data);
                    return;
                }
                viewportForPick = layoutViewport;
                camera = layoutViewport.PreviewCamera;
                effectiveStyle = DxfViewportCamera.ToVisualStyle(layoutViewport.Data);
            }

            if (viewportForPick != null)
                ApplyViewportFrozenLayers(viewportForPick);
            try
            {
                if (testScene.HasInfiniteLines && testRenderScene != null)
                {
                    MakeControlContextCurrent();
                    camera.UploadToGPU();
                    testRenderScene.UpdateInfiniteLineGeometry(camera.Frustum);
                }

                camera.CreatePickRay((float)cameraPixel.X, (float)cameraPixel.Y, out var origin, out var direction);
                var minDist = camera.IsOrtho ? 0f : MathF.Max(camera.ZNear, 0f);
                var maxDist = camera.IsOrtho ? float.PositiveInfinity : camera.ZFar;
                var styleDesc = VisualStyleCatalog.Get(effectiveStyle);
                var allowSurfaceTriangles = styleDesc.FaceMode == FaceMode.Solid &&
                                            (styleDesc.ShowSurfaceMeshFill || styleDesc.ShowFace3DFill);
                var picked = testScene.TryPickEntity(
                    OpenTkAdapter.FromOpenTk(origin),
                    OpenTkAdapter.FromOpenTk(direction),
                    distance => camera.IsOrtho
                        ? camera.OrthoScale * pixelTolerance
                        : Math.Max(1e-6f, 2f * Math.Max(distance, 0f) * MathF.Tan(camera.Fovy * MathF.PI / 360f)
                            * pixelTolerance / Math.Max(camera.Height, 1)),
                    out var entityId,
                    minDistance: minDist,
                    maxDistance: maxDist,
                    allowSurfaceTrianglePick: allowSurfaceTriangles,
                    face3DEdges: StyleRenderPlan.From(styleDesc).MeshEdgesFilter);

                SetSelectedEntity(picked ? entityId : null, testScene);
            }
            finally
            {
                if (viewportForPick != null)
                    RestoreViewportFrozenLayers(viewportForPick);
            }
        }

        private void SetSelectedEntity(int? entityId, SceneType? scene = null)
        {
            var targetScene = scene ?? testScene;
            if (entityId == null && scene == null && selectedEntityScene != null)
                targetScene = selectedEntityScene;
            ViewerEntityDetails? current = null;
            if (entityId is int id)
            {
                current = ReferenceEquals(targetScene, testScene)
                    ? GetEntityDetails(id)
                    : GetEntityDetailsFromScene(targetScene, id);
            }
            if (current?.Id == selectedEntity?.Id &&
                (current == null || ReferenceEquals(selectedEntityScene, targetScene)))
                return;

            var previous = selectedEntity;
            selectedEntity = current;
            selectedEntityScene = current == null ? null : targetScene;
            RebuildSelectionOverlay();
            SelectionChanged?.Invoke(this, new ViewerEntitySelectionChangedEventArgs(previous, current));
            RequestRender();
        }

        private static ViewerEntityDetails? GetEntityDetailsFromScene(SceneType scene, int entityId)
        {
            if (!scene.TryGetSceneEntity(entityId, out var entity) || entity == null)
                return null;
            var origin = scene.OriginOffset;
            var bounds = entity.AABB.IsValid
                ? new ViewerEntityBounds(
                    (float)(entity.AABB.Min.X + origin.X), (float)(entity.AABB.Min.Y + origin.Y), (float)(entity.AABB.Min.Z + origin.Z),
                    (float)(entity.AABB.Max.X + origin.X), (float)(entity.AABB.Max.Y + origin.Y), (float)(entity.AABB.Max.Z + origin.Z))
                : null;
            return new ViewerEntityDetails(
                entity.Id,
                entity.Handle,
                entity.EntityType,
                entity.LayerName,
                bounds,
                entity.Properties);
        }

        private void ClearSelectionIfHidden()
        {
            var targetScene = selectedEntityScene ?? testScene;
            if (selectedEntity == null || !IsEntityVisible(targetScene, selectedEntity.Id))
                SetSelectedEntity(null, targetScene);
        }

        private void RebuildSelectionOverlay()
        {
            if (!glReady || rendererContext == null)
                return;

            RenderScene? next = null;
            SceneType? data = null;
            var contextMadeCurrent = false;
            try
            {
                var targetScene = selectedEntityScene ?? testScene;
                if (selectedEntity != null &&
                    targetScene.TryGetSceneEntity(selectedEntity.Id, out var sceneEntity) &&
                    sceneEntity != null &&
                    sceneEntity.AABB.IsValid &&
                    IsEntityVisible(targetScene, selectedEntity.Id))
                {
                    var localBounds = new ViewerEntityBounds(
                        sceneEntity.AABB.Min.X, sceneEntity.AABB.Min.Y, sceneEntity.AABB.Min.Z,
                        sceneEntity.AABB.Max.X, sceneEntity.AABB.Max.Y, sceneEntity.AABB.Max.Z);
                    if (HasFiniteBounds(localBounds))
                    {
                        MakeControlContextCurrent();
                        contextMadeCurrent = true;
                        var minHalfExtent = ComputeSelectionPointHalfExtent();
                        data = CreateSelectionOutline(localBounds, minHalfExtent);
                        next = rendererContext.UploadScene(data);
                        data = null;
                    }
                }
            }
            catch (Exception exception)
            {
                next?.Dispose();
                data?.Dispose();
                Trace.WriteLine($"Failed to update the selection outline: {exception.Message}");
            }

            var previous = selectionRenderScene;
            selectionRenderScene = next;
            if (previous == null)
                return;

            try
            {
                if (!contextMadeCurrent)
                    MakeControlContextCurrent();
                previous.Dispose();
            }
            catch (Exception exception)
            {
                Trace.WriteLine($"Failed to release the previous selection outline: {exception.Message}");
            }
        }

        private bool IsEntityVisible(int entityId) => IsEntityVisible(testScene, entityId);

        private static bool IsEntityVisible(SceneType scene, int entityId)
        {
            if (!scene.TryGetSceneEntity(entityId, out var entity) || entity == null)
                return false;
            return scene.HasVisibleGeometry(entity);
        }

        private float ComputeSelectionPointHalfExtent()
        {
            var cam = InteractionCamera;
            var pixelSize = 8f * (float)Math.Max(dpiScale.DpiScaleX, 1.0);
            if (cam.IsOrtho)
                return MathF.Max(cam.OrthoScale * pixelSize, 1e-3f);
            var dist = MathF.Max(cam.LocalTransform.Translation.Z, MathF.Max(cam.ZNear, 1e-3f));
            var tanHalfY = MathF.Tan(Common.Deg2Rad(Math.Clamp(cam.Fovy, 1f, 179f)) * 0.5f);
            return MathF.Max(2f * dist * tanHalfY * pixelSize / Math.Max(cam.Height, 1), 1e-3f);
        }

        private static bool HasFiniteBounds(ViewerEntityBounds bounds) =>
            float.IsFinite(bounds.MinX) && float.IsFinite(bounds.MinY) && float.IsFinite(bounds.MinZ) &&
            float.IsFinite(bounds.MaxX) && float.IsFinite(bounds.MaxY) && float.IsFinite(bounds.MaxZ);

        internal static SceneType CreateSelectionOutline(ViewerEntityBounds bounds, float minHalfExtent = 0.5f)
        {
            var minimum = new Vec3(bounds.MinX, bounds.MinY, bounds.MinZ);
            var maximum = new Vec3(bounds.MaxX, bounds.MaxY, bounds.MaxZ);
            if (MathF.Abs(maximum.X - minimum.X) <= 1e-6f &&
                MathF.Abs(maximum.Y - minimum.Y) <= 1e-6f &&
                MathF.Abs(maximum.Z - minimum.Z) <= 1e-6f)
            {
                var pad = MathF.Max(minHalfExtent, 1e-4f);
                minimum = new Vec3(minimum.X - pad, minimum.Y - pad, minimum.Z - pad);
                maximum = new Vec3(maximum.X + pad, maximum.Y + pad, maximum.Z + pad);
            }
            var corners = new[]
            {
                new Vec3(minimum.X, minimum.Y, minimum.Z),
                new Vec3(maximum.X, minimum.Y, minimum.Z),
                new Vec3(maximum.X, maximum.Y, minimum.Z),
                new Vec3(minimum.X, maximum.Y, minimum.Z),
                new Vec3(minimum.X, minimum.Y, maximum.Z),
                new Vec3(maximum.X, minimum.Y, maximum.Z),
                new Vec3(maximum.X, maximum.Y, maximum.Z),
                new Vec3(minimum.X, maximum.Y, maximum.Z)
            };
            var edges = new (int Start, int End)[]
            {
                (0, 1), (1, 2), (2, 3), (3, 0),
                (4, 5), (5, 6), (6, 7), (7, 4),
                (0, 4), (1, 5), (2, 6), (3, 7)
            };
            var outline = new SceneType();
            foreach (var (start, end) in edges)
            {
                SceneType.BuildLine(outline, corners[start], corners[end], new Vec3(1f, 0.82f, 0.12f));
                var instance = outline.InstanceAttributes[^1];
                instance.LineWidth = 2.5f;
                outline.InstanceAttributes[^1] = instance;
            }
            outline.UpdateAABB();
            return outline;
        }

        private CameraType InteractionCamera => enteredViewportCamera ?? activeLayout?.PaperCamera ?? mainCamera;

        private CameraController InteractionController => enteredViewportController ?? activeLayout?.PaperController ?? mainCameraController;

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
            ActiveViewportChanged?.Invoke(this, EventArgs.Empty);
            RequestRender();
        }

        private void ExitViewport()
        {
            if (DetachViewport())
            {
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
                    Trace.WriteLine($"Failed to release entered viewport camera: {exception.Message}");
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

