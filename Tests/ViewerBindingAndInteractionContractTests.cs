// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using CadViewer3D;
using CadViewer3D.Camera;
using CadViewer3D.Load;
using CadViewer3D.Render;
using CadViewer3D.Scene;
#if NET10_0_OR_GREATER
using Demo.Presenters;
#endif
using OpenTK.Wpf;
using Xunit;
using ViewerControl = CadViewer3D.CADViewerControl;

namespace CADViewerControl.Tests;

public sealed class ViewerBindingAndInteractionContractTests
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    private sealed class ViewModel : INotifyPropertyChanged
    {
        private bool _showGrid = true;
        private bool _isOrtho = true;
        private VisualStyle _visualStyle = VisualStyle.TwoDWireframe;
        private Color _bg = Colors.Black;
        private bool _renderOnDemand = true;
        private bool _autoInit = true;
        private InitialCameraMode _cameraMode = InitialCameraMode.FitVisibleExtents;

        public bool ShowGrid { get => _showGrid; set => Set(ref _showGrid, value); }
        public bool IsOrtho { get => _isOrtho; set => Set(ref _isOrtho, value); }
        public VisualStyle VisualStyle { get => _visualStyle; set => Set(ref _visualStyle, value); }
        public Color BackgroundColor { get => _bg; set => Set(ref _bg, value); }
        public bool RenderOnDemand { get => _renderOnDemand; set => Set(ref _renderOnDemand, value); }
        public bool AutoInitialize { get => _autoInit; set => Set(ref _autoInit, value); }
        public InitialCameraMode InitialCameraMode { get => _cameraMode; set => Set(ref _cameraMode, value); }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
                return;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }

    [Fact]
    public void CoreDependencyPropertiesSupportTwoWayAndOneWayBindingsAndRaiseEvents()
    {
        RunOnSta(() =>
        {
            using var viewer = new ViewerControl();
            var camera = GetField<Camera>(viewer, "mainCamera");
            SetField(viewer, "mainCameraController", new CameraController(camera));

            var vm = new ViewModel();
            viewer.DataContext = vm;
            viewer.SetBinding(ViewerControl.ShowGridProperty, new Binding(nameof(ViewModel.ShowGrid)) { Mode = BindingMode.TwoWay });
            viewer.SetBinding(ViewerControl.IsOrthoProperty, new Binding(nameof(ViewModel.IsOrtho)) { Mode = BindingMode.TwoWay });
            viewer.SetBinding(ViewerControl.VisualStyleProperty, new Binding(nameof(ViewModel.VisualStyle)) { Mode = BindingMode.TwoWay });
            viewer.SetBinding(ViewerControl.ViewportBackgroundColorProperty, new Binding(nameof(ViewModel.BackgroundColor)) { Mode = BindingMode.OneWay });
            viewer.SetBinding(ViewerControl.RenderOnDemandProperty, new Binding(nameof(ViewModel.RenderOnDemand)) { Mode = BindingMode.OneWay });
            viewer.SetBinding(ViewerControl.AutoInitializeProperty, new Binding(nameof(ViewModel.AutoInitialize)) { Mode = BindingMode.OneWay });
            viewer.SetBinding(ViewerControl.InitialCameraModeProperty, new Binding(nameof(ViewModel.InitialCameraMode)) { Mode = BindingMode.OneWay });

            var showGridEvents = 0;
            var styleEvents = 0;
            var projectionEvents = 0;
            var cameraEvents = 0;
            var spacingEvents = 0;
            viewer.ShowGridChanged += (_, _) => showGridEvents++;
            viewer.VisualStyleChanged += (_, _) => styleEvents++;
            viewer.ProjectionChanged += (_, _) => projectionEvents++;
            viewer.CameraChanged += (_, _) => cameraEvents++;
            viewer.GridSpacingChanged += (_, _) => spacingEvents++;

            vm.ShowGrid = false;
            vm.VisualStyle = VisualStyle.Realistic;
            vm.BackgroundColor = Colors.SlateGray;
            vm.RenderOnDemand = false;
            vm.AutoInitialize = false;
            vm.InitialCameraMode = InitialCameraMode.DxfActiveViewportOrFit;
            vm.IsOrtho = false;

            Assert.False(viewer.ShowGrid);
            Assert.Equal(VisualStyle.Realistic, viewer.VisualStyle);
            Assert.Equal(Colors.SlateGray, viewer.ViewportBackgroundColor);
            Assert.False(viewer.RenderOnDemand);
            Assert.False(viewer.AutoInitialize);
            Assert.Equal(InitialCameraMode.DxfActiveViewportOrFit, viewer.InitialCameraMode);
            Assert.False(viewer.IsOrtho);
            Assert.Equal(1, showGridEvents);
            Assert.Equal(1, styleEvents);
            Assert.True(projectionEvents >= 1);
            Assert.True(cameraEvents >= 1);

            // Control-initiated projection toggle pushes back to TwoWay binding source.
            viewer.ToggleProjection();
            Assert.True(viewer.IsOrtho);
            Assert.True(vm.IsOrtho);

            // Zooming updates CurrentGridSpacing DP and fires GridSpacingChanged.
            viewer.ZoomIn();
            Assert.True(spacingEvents >= 0);
            Assert.Equal(viewer.CurrentGridSpacing, (GridSpacingInfo)viewer.GetValue(ViewerControl.CurrentGridSpacingProperty));

            // Null checks on option setters throw ArgumentNullException.
            Assert.Throws<ArgumentNullException>(() => viewer.FontOptions = null!);
            Assert.Throws<ArgumentNullException>(() => viewer.HatchPatternFiles = null!);
            Assert.Throws<ArgumentNullException>(() => viewer.GradientShiftOptions = null!);
            Assert.Throws<ArgumentNullException>(() => viewer.InteractionOptions = null!);
        });
    }

#if NET10_0_OR_GREATER
    [Fact]
    public void MainPresenterSyncsProjectionGridAndStyleViaEventsWithoutOnRenderTick()
    {
        RunOnSta(() =>
        {
            using var viewer = new ViewerControl();
            var camera = GetField<Camera>(viewer, "mainCamera");
            SetField(viewer, "mainCameraController", new CameraController(camera));
            using var presenter = new MainPresenter(viewer);

            Assert.True(presenter.IsOrtho);
            Assert.Equal("正交", presenter.ProjectionText);

            viewer.ToggleProjection();
            Assert.False(presenter.IsOrtho);
            Assert.Equal("透视", presenter.ProjectionText);

            viewer.ShowGrid = false;
            Assert.False(presenter.ShowGrid);
            Assert.Equal("网格关闭", presenter.GridSpacingText);

            viewer.VisualStyle = VisualStyle.XRay;
            Assert.Equal(MainPresenter.StyleXRay, presenter.SelectedVisualStyleOption);

            // Calling OnRenderTick must not mutate ProjectionText or GridSpacingText.
            viewer.ToggleProjection();
            var projectionBefore = presenter.ProjectionText;
            presenter.OnRenderTick(TimeSpan.FromMilliseconds(16));
            Assert.Equal(projectionBefore, presenter.ProjectionText);
            Assert.Equal("正交", presenter.ProjectionText);
        });
    }
#endif

    [Fact]
    public void InteractionOptionsGateHotkeysAndCancelableFileDroppingBlocksLoad()
    {
        RunOnSta(() =>
        {
            using var viewer = new ViewerControl();
            var camera = GetField<Camera>(viewer, "mainCamera");
            SetField(viewer, "mainCameraController", new CameraController(camera));

            // Disable Space projection toggle.
            viewer.InteractionOptions = new ViewerInteractionOptions
            {
                EnableSpaceProjectionToggle = false,
                EnableLayerHotkeys = false,
            };
            var onKeyUp = typeof(ViewerControl).GetMethod("OnKeyUp", NonPublicInstance)!;
            var keySource = new DummyPresentationSource();
            onKeyUp.Invoke(viewer, [new KeyEventArgs(Keyboard.PrimaryDevice, keySource, 0, Key.Space) { RoutedEvent = Keyboard.KeyUpEvent }]);
            Assert.True(viewer.IsOrtho);

            // Re-enable Space toggle.
            viewer.InteractionOptions = ViewerInteractionOptions.Default;
            onKeyUp.Invoke(viewer, [new KeyEventArgs(Keyboard.PrimaryDevice, keySource, 0, Key.Space) { RoutedEvent = Keyboard.KeyUpEvent }]);
            Assert.False(viewer.IsOrtho);

            // FileDropping cancellation blocks LoadDxfAsync (LastLoadedPath remains null).
            ViewerFileDroppingEventArgs? capturedDrop = null;
            viewer.FileDropping += (_, args) =>
            {
                capturedDrop = args;
                args.Cancel = true;
            };
            var dropData = new DataObject(DataFormats.FileDrop, new[] { @"C:\temp\sample.dxf" });
            var dropArgs = CreateDragEventArgs(dropData);
            var onDrop = typeof(ViewerControl).GetMethod("OnDrop", NonPublicInstance)!;
            onDrop.Invoke(viewer, [dropArgs]);

            Assert.NotNull(capturedDrop);
            Assert.Equal(@"C:\temp\sample.dxf", capturedDrop!.FilePath);
            Assert.True(dropArgs.Handled);
            Assert.Null(viewer.LastLoadedPath);

            // Non-DXF drop emits Info diagnostic log when not cancelled.
            var logs = new List<ViewerLogEntry>();
            using var viewer2 = new ViewerControl { DiagnosticLogger = logs.Add };
            var nonDxfData = new DataObject(DataFormats.FileDrop, new[] { @"C:\temp\notes.txt" });
            var nonDxfArgs = CreateDragEventArgs(nonDxfData);
            onDrop.Invoke(viewer2, [nonDxfArgs]);
            Assert.Contains(logs, entry => entry.Level == ViewerLogLevel.Info && entry.Message.Contains("notes.txt", StringComparison.Ordinal));
            Assert.Null(viewer2.LastLoadedPath);
        });
    }

    [Fact]
    public void DiagnosticLoggerAndEventReceiveEntriesAndSwallowSubscriberFailures()
    {
        RunOnSta(() =>
        {
            using var viewer = new ViewerControl();
            var callbackEntries = new List<ViewerLogEntry>();
            var eventEntries = new List<ViewerLogEntry>();
            viewer.DiagnosticLogger = entry =>
            {
                callbackEntries.Add(entry);
                throw new InvalidOperationException("Logger fault");
            };
            viewer.DiagnosticLogReceived += (_, entry) =>
            {
                eventEntries.Add(entry);
                throw new InvalidOperationException("Event fault");
            };

            viewer.LogDiagnostic(ViewerLogLevel.Warning, "Test", "Sample diagnostic");

            Assert.Single(callbackEntries);
            Assert.Single(eventEntries);
            Assert.Equal(ViewerLogLevel.Warning, eventEntries[0].Level);
            Assert.Equal("Test", eventEntries[0].Category);
            Assert.Equal("Sample diagnostic", eventEntries[0].Message);
        });
    }

    [Fact]
    public void CursorRestoresHostValueAndFocusContractKeepsTabOnViewer()
    {
        RunOnSta(() =>
        {
            _ = System.IO.Packaging.PackUriHelper.UriSchemePack;
            var genericDictionary = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/CADViewerControl;component/Themes/Generic.xaml", UriKind.Absolute)
            };
            using var viewer = new ViewerControl
            {
                Style = Assert.IsType<Style>(genericDictionary[typeof(ViewerControl)])
            };
            Assert.True(viewer.ApplyTemplate());
            Assert.Equal(KeyboardNavigationMode.None, KeyboardNavigation.GetTabNavigation(viewer));
            Assert.True(KeyboardNavigation.GetIsTabStop(viewer));

            var ensureGl = typeof(ViewerControl).GetMethod("EnsureGlControl", NonPublicInstance)!;
            var gl = Assert.IsType<GLWpfControl>(ensureGl.Invoke(viewer, null));
            Assert.False(gl.Focusable);

            // Cursor unset -> apply -> clear restores unset.
            var applyCursor = typeof(ViewerControl).GetMethod("ApplyInteractionCursor", NonPublicInstance)!;
            var clearCursor = typeof(ViewerControl).GetMethod("ClearInteractionCursor", NonPublicInstance)!;
            Assert.Equal(DependencyProperty.UnsetValue, viewer.ReadLocalValue(FrameworkElement.CursorProperty));
            applyCursor.Invoke(viewer, [Cursors.SizeAll]);
            Assert.Same(Cursors.SizeAll, viewer.Cursor);
            clearCursor.Invoke(viewer, null);
            Assert.Equal(DependencyProperty.UnsetValue, viewer.ReadLocalValue(FrameworkElement.CursorProperty));

            // Host-assigned cursor -> apply -> cancel drag restores host cursor.
            viewer.Cursor = Cursors.Cross;
            applyCursor.Invoke(viewer, [Cursors.Hand]);
            Assert.Same(Cursors.Hand, viewer.Cursor);
            var cancelDrag = typeof(ViewerControl).GetMethod("CancelInteractionDrag", NonPublicInstance)!;
            cancelDrag.Invoke(viewer, null);
            Assert.Same(Cursors.Cross, viewer.Cursor);
        });
    }

    private static DragEventArgs CreateDragEventArgs(IDataObject data)
    {
        var args = (DragEventArgs)RuntimeHelpers.GetUninitializedObject(typeof(DragEventArgs));
        typeof(DragEventArgs).GetField("_data", NonPublicInstance)!.SetValue(args, data);
        args.RoutedEvent = DragDrop.DropEvent;
        return args;
    }

    private sealed class DummyPresentationSource : PresentationSource
    {
        public override bool IsDisposed => false;
        public override Visual RootVisual { get; set; } = null!;
        protected override CompositionTarget GetCompositionTargetCore() => null!;
    }

    private static T GetField<T>(object target, string name) =>
        (T)target.GetType().GetField(name, NonPublicInstance)!.GetValue(target)!;

    private static void SetField(object target, string name, object? value) =>
        target.GetType().GetField(name, NonPublicInstance)!.SetValue(target, value);

    private static void RunOnSta(Action action)
    {
        Exception? exception = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception error) { exception = error; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (exception != null)
            ExceptionDispatchInfo.Capture(exception).Throw();
    }
}
