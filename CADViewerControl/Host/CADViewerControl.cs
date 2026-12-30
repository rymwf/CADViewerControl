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
        private ViewerEntityDetails? selectedEntity;
        private Point? leftClickStart;
        private bool leftClickMoved;
        private bool compassDragActive;
        private Point lastCompassDragPosition;

        /// <summary>Outcome of the most recent DXF load, including loads initiated by file drop.</summary>
        public DxfLoadResult? LastDxfLoadResult { get; private set; }

        /// <summary>Raised on the viewer Dispatcher after each rendered frame with the elapsed frame delta.</summary>
        public event EventHandler<TimeSpan>? FrameRendered;

        /// <summary>Raised on the viewer Dispatcher when OpenGL viewport initialization fails.</summary>
        public event EventHandler<ViewerInitializationFailedEventArgs>? InitializationFailed;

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
                autoInitialize = value;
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
                if (renderOnDemand == value)
                    return;
                renderOnDemand = value;
                if (initStarted && !resourcesReleased && !disposed)
                {
                    SyncContinuousRendering();
                    RequestRender();
                }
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
            Loaded += OnControlLoaded;
            if (IsInDesignMode())
                initializationState = ViewerInitializationState.DesignMode;
        }

        private static void OnFallbackContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is CADViewerControl viewer)
                viewer.UpdatePlaceholderVisual();
        }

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
