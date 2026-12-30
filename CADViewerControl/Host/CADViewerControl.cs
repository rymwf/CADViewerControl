// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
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
    /// <summary>
    /// WPF control that hosts an OpenGL 4.5 DXF viewer via composition over <see cref="GLWpfControl"/>
    /// without exposing OpenTK types on its public surface.
    /// </summary>
    [TemplatePart(Name = ViewportHostPartName, Type = typeof(Border))]
    [TemplatePart(Name = PlaceholderHostPartName, Type = typeof(Border))]
    [TemplatePart(Name = PlaceholderContentPartName, Type = typeof(ContentPresenter))]
    public partial class CADViewerControl : Control, IDisposable
    {
        private const string ViewportHostPartName = "PART_ViewportHost";
        private const string PlaceholderHostPartName = "PART_PlaceholderHost";
        private const string PlaceholderContentPartName = "PART_PlaceholderContent";
        private static readonly PropertyInfo? GlWpfContextProperty = typeof(GLWpfControl).GetProperty("Context");
        private sealed record ContextAccessors(
            Type ContextType,
            PropertyInfo? IsCurrentProperty,
            MethodInfo? MakeCurrentMethod);

        private static volatile ContextAccessors? cachedContextAccessors;

        /// <summary>Identifies the <see cref="FallbackContent"/> dependency property.</summary>
        public static readonly DependencyProperty FallbackContentProperty = DependencyProperty.Register(
            nameof(FallbackContent),
            typeof(object),
            typeof(CADViewerControl),
            new PropertyMetadata(null, OnFallbackContentChanged));

        /// <summary>Identifies the <see cref="AutoInitialize"/> dependency property.</summary>
        public static readonly DependencyProperty AutoInitializeProperty = DependencyProperty.Register(
            nameof(AutoInitialize),
            typeof(bool),
            typeof(CADViewerControl),
            new PropertyMetadata(true, OnAutoInitializePropertyChanged));

        /// <summary>Identifies the <see cref="RenderOnDemand"/> dependency property.</summary>
        public static readonly DependencyProperty RenderOnDemandProperty = DependencyProperty.Register(
            nameof(RenderOnDemand),
            typeof(bool),
            typeof(CADViewerControl),
            new PropertyMetadata(true, OnRenderOnDemandPropertyChanged));

        /// <summary>Identifies the <see cref="ShowGrid"/> dependency property.</summary>
        public static readonly DependencyProperty ShowGridProperty = DependencyProperty.Register(
            nameof(ShowGrid),
            typeof(bool),
            typeof(CADViewerControl),
            new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnShowGridPropertyChanged));

        /// <summary>Identifies the <see cref="VisualStyle"/> dependency property.</summary>
        public static readonly DependencyProperty VisualStyleProperty = DependencyProperty.Register(
            nameof(VisualStyle),
            typeof(VisualStyle),
            typeof(CADViewerControl),
            new FrameworkPropertyMetadata(VisualStyle.TwoDWireframe, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnVisualStylePropertyChanged));

        /// <summary>Identifies the <see cref="ViewportBackgroundColor"/> dependency property.</summary>
        public static readonly DependencyProperty ViewportBackgroundColorProperty = DependencyProperty.Register(
            nameof(ViewportBackgroundColor),
            typeof(System.Windows.Media.Color),
            typeof(CADViewerControl),
            new PropertyMetadata(ViewportBackground.DefaultColor, OnViewportBackgroundColorPropertyChanged));

        /// <summary>Identifies the <see cref="IsOrtho"/> dependency property.</summary>
        public static readonly DependencyProperty IsOrthoProperty = DependencyProperty.Register(
            nameof(IsOrtho),
            typeof(bool),
            typeof(CADViewerControl),
            new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnIsOrthoPropertyChanged));

        /// <summary>Identifies the <see cref="InitialCameraMode"/> dependency property.</summary>
        public static readonly DependencyProperty InitialCameraModeProperty = DependencyProperty.Register(
            nameof(InitialCameraMode),
            typeof(InitialCameraMode),
            typeof(CADViewerControl),
            new PropertyMetadata(InitialCameraMode.FitVisibleExtents, OnInitialCameraModePropertyChanged));

        /// <summary>Identifies the <see cref="FontOptions"/> dependency property.</summary>
        public static readonly DependencyProperty FontOptionsProperty = DependencyProperty.Register(
            nameof(FontOptions),
            typeof(FontOptions),
            typeof(CADViewerControl),
            new PropertyMetadata(FontOptions.Default, OnFontOptionsPropertyChanged, CoerceFontOptions));

        /// <summary>Identifies the <see cref="HatchPatternFiles"/> dependency property.</summary>
        public static readonly DependencyProperty HatchPatternFilesProperty = DependencyProperty.Register(
            nameof(HatchPatternFiles),
            typeof(IReadOnlyList<string>),
            typeof(CADViewerControl),
            new PropertyMetadata(Array.Empty<string>(), OnHatchPatternFilesPropertyChanged, CoerceHatchPatternFiles));

        /// <summary>Identifies the <see cref="MaxHatchPatternSegments"/> dependency property.</summary>
        public static readonly DependencyProperty MaxHatchPatternSegmentsProperty = DependencyProperty.Register(
            nameof(MaxHatchPatternSegments),
            typeof(int),
            typeof(CADViewerControl),
            new PropertyMetadata(HatchConversion.DefaultMaxHatchPatternSegments, OnMaxHatchPatternSegmentsPropertyChanged, CoerceMaxHatchPatternSegments));

        /// <summary>Identifies the <see cref="GradientShiftOptions"/> dependency property.</summary>
        public static readonly DependencyProperty GradientShiftOptionsProperty = DependencyProperty.Register(
            nameof(GradientShiftOptions),
            typeof(HatchGradientShiftOptions),
            typeof(CADViewerControl),
            new PropertyMetadata(HatchGradientShiftOptions.Default, OnGradientShiftOptionsPropertyChanged, CoerceGradientShiftOptions));

        /// <summary>Identifies the <see cref="InteractionOptions"/> dependency property.</summary>
        public static readonly DependencyProperty InteractionOptionsProperty = DependencyProperty.Register(
            nameof(InteractionOptions),
            typeof(ViewerInteractionOptions),
            typeof(CADViewerControl),
            new PropertyMetadata(ViewerInteractionOptions.Default, OnInteractionOptionsPropertyChanged, CoerceInteractionOptions));

        /// <summary>Identifies the <see cref="PdfUnderlayRenderer"/> dependency property.</summary>
        public static readonly DependencyProperty PdfUnderlayRendererProperty = DependencyProperty.Register(
            nameof(PdfUnderlayRenderer),
            typeof(IPdfUnderlayRenderer),
            typeof(CADViewerControl),
            new PropertyMetadata(null, OnPdfUnderlayRendererPropertyChanged));

        private static readonly DependencyPropertyKey IsInitializedPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(IsInitialized),
            typeof(bool),
            typeof(CADViewerControl),
            new PropertyMetadata(false));

        /// <summary>Identifies the read-only <see cref="IsInitialized"/> dependency property.</summary>
        public static readonly DependencyProperty IsInitializedProperty = IsInitializedPropertyKey.DependencyProperty;

        private static readonly DependencyPropertyKey InitializationStatePropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(InitializationState),
            typeof(ViewerInitializationState),
            typeof(CADViewerControl),
            new PropertyMetadata(ViewerInitializationState.Uninitialized));

        /// <summary>Identifies the read-only <see cref="InitializationState"/> dependency property.</summary>
        public static readonly DependencyProperty InitializationStateProperty = InitializationStatePropertyKey.DependencyProperty;

        private static readonly DependencyPropertyKey InitializationErrorPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(InitializationError),
            typeof(ViewerInitializationError),
            typeof(CADViewerControl),
            new PropertyMetadata(null));

        /// <summary>Identifies the read-only <see cref="InitializationError"/> dependency property.</summary>
        public static readonly DependencyProperty InitializationErrorProperty = InitializationErrorPropertyKey.DependencyProperty;

        private static readonly DependencyPropertyKey ActiveLayoutNamePropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(ActiveLayoutName),
            typeof(string),
            typeof(CADViewerControl),
            new PropertyMetadata("Model"));

        /// <summary>Identifies the read-only <see cref="ActiveLayoutName"/> dependency property.</summary>
        public static readonly DependencyProperty ActiveLayoutNameProperty = ActiveLayoutNamePropertyKey.DependencyProperty;

        private static readonly DependencyPropertyKey LayoutNamesPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(LayoutNames),
            typeof(IReadOnlyList<string>),
            typeof(CADViewerControl),
            new PropertyMetadata(Array.AsReadOnly(new[] { "Model" })));

        /// <summary>Identifies the read-only <see cref="LayoutNames"/> dependency property.</summary>
        public static readonly DependencyProperty LayoutNamesProperty = LayoutNamesPropertyKey.DependencyProperty;

        private static readonly DependencyPropertyKey SelectedEntityPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(SelectedEntity),
            typeof(ViewerEntityDetails),
            typeof(CADViewerControl),
            new PropertyMetadata(null));

        /// <summary>Identifies the read-only <see cref="SelectedEntity"/> dependency property.</summary>
        public static readonly DependencyProperty SelectedEntityProperty = SelectedEntityPropertyKey.DependencyProperty;

        private static readonly DependencyPropertyKey IsInViewportPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(IsInViewport),
            typeof(bool),
            typeof(CADViewerControl),
            new PropertyMetadata(false));

        /// <summary>Identifies the read-only <see cref="IsInViewport"/> dependency property.</summary>
        public static readonly DependencyProperty IsInViewportProperty = IsInViewportPropertyKey.DependencyProperty;

        private static readonly DependencyPropertyKey CurrentGridSpacingPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(CurrentGridSpacing),
            typeof(GridSpacingInfo),
            typeof(CADViewerControl),
            new PropertyMetadata(default(GridSpacingInfo)));

        /// <summary>Identifies the read-only <see cref="CurrentGridSpacing"/> dependency property.</summary>
        public static readonly DependencyProperty CurrentGridSpacingProperty = CurrentGridSpacingPropertyKey.DependencyProperty;

        private static readonly DependencyPropertyKey LastLoadedPathPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(LastLoadedPath),
            typeof(string),
            typeof(CADViewerControl),
            new PropertyMetadata(null));

        /// <summary>Identifies the read-only <see cref="LastLoadedPath"/> dependency property.</summary>
        public static readonly DependencyProperty LastLoadedPathProperty = LastLoadedPathPropertyKey.DependencyProperty;

        private static readonly DependencyPropertyKey LastDxfLoadResultPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(LastDxfLoadResult),
            typeof(DxfLoadResult),
            typeof(CADViewerControl),
            new PropertyMetadata(null));

        /// <summary>Identifies the read-only <see cref="LastDxfLoadResult"/> dependency property.</summary>
        public static readonly DependencyProperty LastDxfLoadResultProperty = LastDxfLoadResultPropertyKey.DependencyProperty;

        private GLWpfControl? glControl;
        private Border? viewportHost;
        private Border? placeholderHost;
        private ContentPresenter? placeholderContent;
        private bool autoInitialize = true;
        private ViewerInitializationState initializationState = ViewerInitializationState.Uninitialized;
        private ViewerInitializationError? initializationError;
        internal Func<bool>? DesignModeOverride;
        internal Func<DpiScale>? DpiScaleOverride;
        internal Action<GLWpfControl, GLWpfControlSettings>? StartGlHostOverride;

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
        private bool renderOnDemand = true;
        private bool showGrid = true;
        private VisualStyle visualStyle = VisualStyle.TwoDWireframe;
        private System.Windows.Media.Color viewportBackgroundColor = ViewportBackground.DefaultColor;
        private ViewerInteractionOptions interactionOptions = ViewerInteractionOptions.Default;
        private IPdfUnderlayRenderer? pdfUnderlayRenderer;
        private DxfLoadResult? lastDxfLoadResult;
        private string? lastLoadedPath;
        private ViewerEntityDetails? selectedEntity;
        private Point? leftClickStart;
        private bool leftClickMoved;
        private bool compassDragActive;
        private Point lastCompassDragPosition;
        private bool syncingIsOrtho;
        private bool lastNotifiedIsOrtho;
        private GridSpacingInfo lastNotifiedGridSpacing;
        private Action<ViewerLogEntry>? diagnosticLogger;
        private bool interactionCursorActive;
        private object? savedCursorLocalValue = DependencyProperty.UnsetValue;

        /// <summary>Outcome of the most recent DXF load, including loads initiated by file drop.</summary>
        public DxfLoadResult? LastDxfLoadResult
        {
            get => lastDxfLoadResult;
            private set
            {
                lastDxfLoadResult = value;
                SetValue(LastDxfLoadResultPropertyKey, value);
            }
        }

        /// <summary>Raised on the viewer Dispatcher after each rendered frame with the elapsed frame delta.</summary>
        public event EventHandler<TimeSpan>? FrameRendered;

        /// <summary>Raised on the viewer Dispatcher when OpenGL viewport initialization fails.</summary>
        public event EventHandler<ViewerInitializationFailedEventArgs>? InitializationFailed;

        /// <summary>Raised on the viewer Dispatcher when <see cref="VisualStyle"/> changes.</summary>
        public event EventHandler? VisualStyleChanged;

        /// <summary>Raised on the viewer Dispatcher when <see cref="ShowGrid"/> changes.</summary>
        public event EventHandler? ShowGridChanged;

        /// <summary>Raised on the viewer Dispatcher when the active camera projection (<see cref="IsOrtho"/>) changes.</summary>
        public event EventHandler? ProjectionChanged;

        /// <summary>Raised on the viewer Dispatcher when <see cref="CurrentGridSpacing"/> changes.</summary>
        public event EventHandler? GridSpacingChanged;

        /// <summary>Raised on the viewer Dispatcher when the active camera position, orientation, scale, or projection changes.</summary>
        public event EventHandler? CameraChanged;

        /// <summary>Raised on the viewer Dispatcher before a dropped file is loaded, allowing the host to cancel or handle it.</summary>
        public event EventHandler<ViewerFileDroppingEventArgs>? FileDropping;

        /// <summary>Raised when the control emits a structured diagnostic log entry.</summary>
        public event EventHandler<ViewerLogEntry>? DiagnosticLogReceived;

        /// <summary>
        /// Optional callback invoked synchronously when the control emits a structured diagnostic log entry.
        /// Exceptions thrown by the callback are swallowed.
        /// </summary>
        public Action<ViewerLogEntry>? DiagnosticLogger
        {
            get => Volatile.Read(ref diagnosticLogger);
            set => Volatile.Write(ref diagnosticLogger, value);
        }

        /// <summary>
        /// Interaction settings controlling keyboard shortcuts, mouse gestures, entity picking, and file drop behavior.
        /// </summary>
        public ViewerInteractionOptions InteractionOptions
        {
            get
            {
                VerifyDispatcherAccess();
                return interactionOptions;
            }
            set
            {
                VerifyDispatcherAccess();
                ArgumentNullException.ThrowIfNull(value);
                SetValue(InteractionOptionsProperty, value);
            }
        }

        /// <summary>
        /// Optional per-control backend used to rasterize DXF <c>PDFUNDERLAY</c> entities.
        /// When null (the default), <see cref="PdfUnderlayRendering.Default"/> is used;
        /// install <c>CADViewerControl.PdfUnderlay</c> to enable built-in PDFium rendering.
        /// </summary>
        public IPdfUnderlayRenderer? PdfUnderlayRenderer
        {
            get
            {
                VerifyDispatcherAccess();
                return pdfUnderlayRenderer;
            }
            set
            {
                VerifyDispatcherAccess();
                SetValue(PdfUnderlayRendererProperty, value);
            }
        }

        /// <summary>
        /// When true (the default), the control automatically calls <see cref="TryInit"/> when loaded
        /// outside a XAML designer. Set to false to control initialization explicitly via <see cref="Init"/> or <see cref="TryInit"/>.
        /// </summary>
        public bool AutoInitialize
        {
            get
            {
                VerifyDispatcherAccess();
                return autoInitialize;
            }
            set
            {
                VerifyDispatcherAccess();
                SetValue(AutoInitializeProperty, value);
            }
        }

        /// <summary>Whether the OpenGL viewport and rendering resources are initialized and ready.</summary>
        public new bool IsInitialized
        {
            get
            {
                VerifyDispatcherAccess();
                return initializationState == ViewerInitializationState.Initialized;
            }
        }

        /// <summary>Current rendering initialization lifecycle state.</summary>
        public ViewerInitializationState InitializationState
        {
            get
            {
                VerifyDispatcherAccess();
                return initializationState;
            }
        }

        /// <summary>Structured error details from the most recent failed initialization, or null.</summary>
        public ViewerInitializationError? InitializationError
        {
            get
            {
                VerifyDispatcherAccess();
                return initializationError;
            }
        }

        /// <summary>Optional custom content shown in place of the default fallback message when initialization fails.</summary>
        public object? FallbackContent
        {
            get => GetValue(FallbackContentProperty);
            set => SetValue(FallbackContentProperty, value);
        }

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
        public string? LastLoadedPath
        {
            get => lastLoadedPath;
            private set
            {
                lastLoadedPath = value;
                SetValue(LastLoadedPathPropertyKey, value);
            }
        }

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
                SetValue(HatchPatternFilesProperty, Array.AsReadOnly(value.ToArray()));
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
                var validated = HatchConversion.ValidateMaxHatchPatternSegments(value, nameof(value));
                SetValue(MaxHatchPatternSegmentsProperty, validated);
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
                SetValue(GradientShiftOptionsProperty, value);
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
                SetValue(FontOptionsProperty, value);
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
                SetValue(InitialCameraModeProperty, value);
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
        /// When true (the default), the control renders only after <see cref="RequestRender"/> or
        /// state/input changes rather than continuously every WPF composition tick. Can be changed
        /// before or after <see cref="Init"/>.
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
                SetValue(RenderOnDemandProperty, value);
            }
        }

        internal bool IsContinuousRenderingActive => initStarted && !resourcesReleased && !disposed && !renderOnDemand;

        private void SyncContinuousRendering()
        {
            if (glWpfStarted && glControl != null)
                glControl.RenderContinuously = IsContinuousRenderingActive;
        }

        /// <summary>Marks the viewport dirty and schedules a frame when <see cref="RenderOnDemand"/> is enabled.</summary>
        public void RequestRender()
        {
            VerifyDispatcherAccess();
            if (!resourcesReleased && !disposed)
            {
                glControl?.InvalidateVisual();
                InvalidateVisual();
            }
        }

        /// <summary>Whether the background coordinate grid is displayed.</summary>
        public bool ShowGrid
        {
            get => showGrid;
            set
            {
                VerifyDispatcherAccess();
                SetValue(ShowGridProperty, value);
            }
        }

        /// <summary>Current adaptive minor and major grid spacing, in drawing units.</summary>
        public GridSpacingInfo CurrentGridSpacing
        {
            get
            {
                VerifyDispatcherAccess();
                return ComputeCurrentGridSpacing();
            }
        }

        private GridSpacingInfo ComputeCurrentGridSpacing()
        {
            var scale = enteredViewport != null && enteredViewportCamera != null
                ? GridScaleFor(enteredViewportCamera, enteredViewport.Data.Grid)
                : activeLayout != null
                    ? GridScaleFor(activeLayout.PaperCamera, activeLayout.Data.PaperGrid)
                    : GridScale.ForCamera(InteractionCamera);
            return new GridSpacingInfo(scale.MinorStep, scale.MajorStep);
        }

        /// <summary>Viewport visual style (AutoCAD-like: wireframe, shaded, realistic, x-ray, …).</summary>
        public VisualStyle VisualStyle
        {
            get => visualStyle;
            set
            {
                VerifyDispatcherAccess();
                SetValue(VisualStyleProperty, value);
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
                SetValue(ViewportBackgroundColorProperty, value);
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
                SetCurrentValue(IsOrthoProperty, value);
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

        static CADViewerControl()
        {
            DefaultStyleKeyProperty.OverrideMetadata(
                typeof(CADViewerControl),
                new FrameworkPropertyMetadata(typeof(CADViewerControl)));
        }

        /// <summary>Creates a new <see cref="CADViewerControl"/> instance.</summary>
        public CADViewerControl()
        {
            mainCameraController = new CameraController(mainCamera);
            Loaded += OnControlLoaded;
            lastNotifiedIsOrtho = mainCamera.IsOrtho;
            lastNotifiedGridSpacing = ComputeCurrentGridSpacing();
            SetValue(CurrentGridSpacingPropertyKey, lastNotifiedGridSpacing);
            if (IsInDesignMode())
                SetInitializationState(ViewerInitializationState.DesignMode, null);
        }

        private static void OnFallbackContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is CADViewerControl viewer)
                viewer.UpdatePlaceholderVisual();
        }

        private static void OnAutoInitializePropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is CADViewerControl viewer)
                viewer.autoInitialize = (bool)e.NewValue;
        }

        private static void OnRenderOnDemandPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not CADViewerControl viewer)
                return;
            var value = (bool)e.NewValue;
            if (viewer.renderOnDemand == value)
                return;
            viewer.renderOnDemand = value;
            if (viewer.initStarted && !viewer.resourcesReleased && !viewer.disposed)
            {
                viewer.SyncContinuousRendering();
                viewer.RequestRender();
            }
        }

        private static void OnShowGridPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not CADViewerControl viewer)
                return;
            var value = (bool)e.NewValue;
            if (viewer.showGrid == value)
                return;
            viewer.showGrid = value;
            viewer.RequestRender();
            viewer.SafeInvokeEvent(viewer.ShowGridChanged, nameof(ShowGridChanged));
            viewer.SyncCameraNotifications(raiseCameraChanged: false);
        }

        private static void OnVisualStylePropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not CADViewerControl viewer)
                return;
            var value = (VisualStyle)e.NewValue;
            if (viewer.visualStyle == value)
                return;
            viewer.visualStyle = value;
            viewer.RequestRender();
            viewer.SafeInvokeEvent(viewer.VisualStyleChanged, nameof(VisualStyleChanged));
        }

        private static void OnViewportBackgroundColorPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not CADViewerControl viewer)
                return;
            var value = (System.Windows.Media.Color)e.NewValue;
            if (viewer.viewportBackgroundColor == value)
                return;
            viewer.viewportBackgroundColor = value;
            viewer.RequestRender();
        }

        private static void OnIsOrthoPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not CADViewerControl viewer || viewer.syncingIsOrtho)
                return;
            var value = (bool)e.NewValue;
            if (viewer.activeLayout != null && viewer.enteredViewport == null)
            {
                viewer.syncingIsOrtho = true;
                try
                {
                    viewer.SetCurrentValue(IsOrthoProperty, viewer.InteractionCamera.IsOrtho);
                }
                finally
                {
                    viewer.syncingIsOrtho = false;
                }
                return;
            }
            var camera = viewer.InteractionCamera;
            if (camera.IsOrtho == value)
                return;
            viewer.pendingInitialCameraFit = false;
            if (viewer.InteractionController != null)
                viewer.InteractionController.SetProjection(value);
            else
                camera.IsOrtho = value;
            viewer.RequestRender();
            viewer.SyncCameraNotifications();
        }

        private static void OnInitialCameraModePropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is CADViewerControl viewer)
                viewer.initialCameraMode = (InitialCameraMode)e.NewValue;
        }

        private static object CoerceFontOptions(DependencyObject d, object baseValue) =>
            baseValue as FontOptions ?? FontOptions.Default;

        private static void OnFontOptionsPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is CADViewerControl viewer)
                viewer.fontOptions = (FontOptions?)e.NewValue ?? FontOptions.Default;
        }

        private static object CoerceHatchPatternFiles(DependencyObject d, object baseValue) =>
            baseValue is IReadOnlyList<string> list ? Array.AsReadOnly(list.ToArray()) : Array.Empty<string>();

        private static void OnHatchPatternFilesPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is CADViewerControl viewer)
                viewer.hatchPatternFiles = (IReadOnlyList<string>?)e.NewValue ?? Array.Empty<string>();
        }

        private static object CoerceMaxHatchPatternSegments(DependencyObject d, object baseValue) =>
            HatchConversion.ValidateMaxHatchPatternSegments(baseValue is int count ? count : HatchConversion.DefaultMaxHatchPatternSegments);

        private static void OnMaxHatchPatternSegmentsPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is CADViewerControl viewer)
                viewer.maxHatchPatternSegments = (int)e.NewValue;
        }

        private static object CoerceGradientShiftOptions(DependencyObject d, object baseValue) =>
            baseValue as HatchGradientShiftOptions ?? HatchGradientShiftOptions.Default;

        private static void OnGradientShiftOptionsPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is CADViewerControl viewer)
                viewer.gradientShiftOptions = (HatchGradientShiftOptions?)e.NewValue ?? HatchGradientShiftOptions.Default;
        }

        private static object CoerceInteractionOptions(DependencyObject d, object baseValue) =>
            baseValue as ViewerInteractionOptions ?? ViewerInteractionOptions.Default;

        private static void OnInteractionOptionsPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is CADViewerControl viewer)
                viewer.interactionOptions = (ViewerInteractionOptions?)e.NewValue ?? ViewerInteractionOptions.Default;
        }

        private static void OnPdfUnderlayRendererPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is CADViewerControl viewer)
                viewer.pdfUnderlayRenderer = e.NewValue as IPdfUnderlayRenderer;
        }

        private void SetInitializationState(ViewerInitializationState state, ViewerInitializationError? error)
        {
            initializationState = state;
            initializationError = error;
            SetValue(InitializationStatePropertyKey, state);
            SetValue(IsInitializedPropertyKey, state == ViewerInitializationState.Initialized);
            SetValue(InitializationErrorPropertyKey, error);
        }

        private void SyncLayoutDependencyProperties()
        {
            SetValue(ActiveLayoutNamePropertyKey, activeLayout?.Data.Name ?? "Model");
            SetValue(LayoutNamesPropertyKey, Array.AsReadOnly(new[] { "Model" }.Concat(loadedLayouts.Select(layout => layout.Data.Name)).ToArray()));
            SetValue(IsInViewportPropertyKey, enteredViewport != null);
        }

        private void SyncCameraNotifications(bool raiseCameraChanged = true)
        {
            var ortho = InteractionCamera.IsOrtho;
            var projectionChanged = ortho != lastNotifiedIsOrtho;
            if (projectionChanged)
            {
                lastNotifiedIsOrtho = ortho;
                syncingIsOrtho = true;
                try
                {
                    SetCurrentValue(IsOrthoProperty, ortho);
                }
                finally
                {
                    syncingIsOrtho = false;
                }
            }

            var spacing = ComputeCurrentGridSpacing();
            var spacingChanged = spacing != lastNotifiedGridSpacing;
            if (spacingChanged)
            {
                lastNotifiedGridSpacing = spacing;
                SetValue(CurrentGridSpacingPropertyKey, spacing);
            }

            if (projectionChanged)
                SafeInvokeEvent(ProjectionChanged, nameof(ProjectionChanged));
            if (spacingChanged)
                SafeInvokeEvent(GridSpacingChanged, nameof(GridSpacingChanged));
            if (raiseCameraChanged)
                SafeInvokeEvent(CameraChanged, nameof(CameraChanged));
        }

        internal void LogDiagnostic(ViewerLogLevel level, string category, string message, Exception? exception = null)
        {
            Trace.WriteLine($"[CADViewerControl][{level}][{category}] {message}");
            var entry = new ViewerLogEntry(level, category, message, exception);
            var logger = Volatile.Read(ref diagnosticLogger);
            if (logger != null)
            {
                try
                {
                    logger(entry);
                }
                catch (Exception loggerError)
                {
                    Trace.WriteLine($"[CADViewerControl][Error][Diagnostics] DiagnosticLogger threw: {loggerError.Message}");
                }
            }

            var handler = DiagnosticLogReceived;
            if (handler == null)
                return;

            if (Dispatcher.CheckAccess())
            {
                try
                {
                    handler(this, entry);
                }
                catch (Exception handlerError)
                {
                    Trace.WriteLine($"[CADViewerControl][Error][Diagnostics] DiagnosticLogReceived threw: {handlerError.Message}");
                }
                return;
            }

            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
                return;

            try
            {
                _ = Dispatcher.BeginInvoke(
                    DispatcherPriority.Background,
                    new Action(() =>
                    {
                        try
                        {
                            DiagnosticLogReceived?.Invoke(this, entry);
                        }
                        catch (Exception handlerError)
                        {
                            Trace.WriteLine($"[CADViewerControl][Error][Diagnostics] DiagnosticLogReceived threw: {handlerError.Message}");
                        }
                    }));
            }
            catch (Exception dispatchError) when (dispatchError is InvalidOperationException or TaskCanceledException)
            {
            }
        }

        private void SafeInvokeEvent(EventHandler? handler, string eventName)
        {
            if (handler == null)
                return;
            try
            {
                handler(this, EventArgs.Empty);
            }
            catch (Exception exception)
            {
                LogDiagnostic(ViewerLogLevel.Error, "HostCallback", $"{eventName} callback failed: {exception.Message}", exception);
            }
        }

        /// <inheritdoc />
        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            if (viewportHost != null)
                viewportHost.Child = null;
            viewportHost = GetTemplateChild(ViewportHostPartName) as Border;
            placeholderHost = GetTemplateChild(PlaceholderHostPartName) as Border;
            placeholderContent = GetTemplateChild(PlaceholderContentPartName) as ContentPresenter;
            if (viewportHost != null && glControl != null)
                viewportHost.Child = glControl;
            UpdatePlaceholderVisual();
        }

        private bool IsInDesignMode() =>
            DesignModeOverride?.Invoke() ?? DesignerProperties.GetIsInDesignMode(this);

        private DpiScale GetCurrentDpiScale() =>
            DpiScaleOverride?.Invoke() ?? VisualTreeHelper.GetDpi(this);

        private void UpdatePlaceholderVisual()
        {
            if (placeholderHost == null || placeholderContent == null)
                return;

            if (initializationState == ViewerInitializationState.DesignMode || IsInDesignMode())
            {
                placeholderContent.Content = BuildDefaultPlaceholder(
                    "CADViewerControl",
                    "Design-time preview (OpenGL disabled)");
                placeholderHost.Visibility = Visibility.Visible;
                return;
            }

            if (initializationState == ViewerInitializationState.Failed)
            {
                placeholderContent.Content = FallbackContent ?? BuildDefaultPlaceholder(
                    initializationError?.Message ?? "OpenGL viewport initialization failed.",
                    initializationError?.Details);
                placeholderHost.Visibility = Visibility.Visible;
                return;
            }

            placeholderContent.Content = null;
            placeholderHost.Visibility = Visibility.Collapsed;
        }

        private static UIElement BuildDefaultPlaceholder(string title, string? details)
        {
            var panel = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 520,
            };
            panel.Children.Add(new TextBlock
            {
                Text = title,
                Foreground = new SolidColorBrush(Color.FromRgb(0xEA, 0xEE, 0xF3)),
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            });
            if (!string.IsNullOrWhiteSpace(details))
            {
                panel.Children.Add(new TextBlock
                {
                    Text = details,
                    Foreground = new SolidColorBrush(Color.FromRgb(0xB0, 0xBA, 0xC6)),
                    FontSize = 12,
                    Margin = new Thickness(0, 8, 0, 0),
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                });
            }
            return panel;
        }

        private GLWpfControl EnsureGlControl()
        {
            if (glControl != null)
                return glControl;
            glControl = new GLWpfControl
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                Focusable = false,
            };
            if (viewportHost != null)
                viewportHost.Child = glControl;
            return glControl;
        }

        private void VerifyDispatcherAccess() => Dispatcher.VerifyAccess();

        internal Vec3d SceneOriginOffset => testScene.OriginOffset;

        private CameraType InteractionCamera => enteredViewportCamera ?? activeLayout?.PaperCamera ?? mainCamera;

        private CameraController InteractionController => enteredViewportController ?? activeLayout?.PaperController ?? mainCameraController;
    }
}
