// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using CadViewer3D;
using Xunit;
using ViewerControl = CadViewer3D.CADViewerControl;

namespace CADViewerControl.Tests;

public sealed class ViewerInitializationContractTests
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public void NewControlStartsUninitializedWithAutoInitializeEnabled()
    {
        RunOnSta(() =>
        {
            var viewer = new ViewerControl();
            Assert.True(viewer.AutoInitialize);
            Assert.False(viewer.IsInitialized);
            Assert.Equal(ViewerInitializationState.Uninitialized, viewer.InitializationState);
            Assert.Null(viewer.InitializationError);
        });
    }

    [Fact]
    public void DesignModeSkipsOpenGlAndShowsPlaceholderWithoutThrowing()
    {
        RunOnSta(() =>
        {
            var viewer = new ViewerControl
            {
                DesignModeOverride = () => true,
            };
            ApplyGenericTemplate(viewer);

            InvokeLoaded(viewer);
            viewer.Init();
            Assert.False(viewer.TryInit());

            Assert.Equal(ViewerInitializationState.DesignMode, viewer.InitializationState);
            Assert.False(viewer.IsInitialized);
            Assert.Null(GetField<object?>(viewer, "glControl"));

            var placeholderHost = GetField<Border>(viewer, "placeholderHost");
            var placeholderContent = GetField<ContentPresenter>(viewer, "placeholderContent");
            Assert.Equal(Visibility.Visible, placeholderHost.Visibility);
            Assert.NotNull(placeholderContent.Content);
        });
    }

    [Fact]
    public void AutoInitializeFalseSkipsInitializationOnLoaded()
    {
        RunOnSta(() =>
        {
            var viewer = new ViewerControl
            {
                AutoInitialize = false,
                DesignModeOverride = () => false,
                StartGlHostOverride = (_, _) => throw new InvalidOperationException("Should not start GL."),
            };

            InvokeLoaded(viewer);

            Assert.Equal(ViewerInitializationState.Uninitialized, viewer.InitializationState);
            Assert.False(viewer.IsInitialized);
            Assert.Null(viewer.InitializationError);
            Assert.Null(GetField<object?>(viewer, "glControl"));
        });
    }

    [Fact]
    public void LoadedAutoInitFailureRecordsDiagnosticsShowsFallbackAndDoesNotThrow()
    {
        RunOnSta(() =>
        {
            var viewer = new ViewerControl
            {
                DesignModeOverride = () => false,
                StartGlHostOverride = (_, _) =>
                    throw new InvalidOperationException("WGL_NV_DX_interop extension is not supported."),
            };
            ApplyGenericTemplate(viewer);

            ViewerInitializationError? captured = null;
            viewer.InitializationFailed += (_, args) => captured = args.Error;

            InvokeLoaded(viewer);

            Assert.Equal(ViewerInitializationState.Failed, viewer.InitializationState);
            Assert.False(viewer.IsInitialized);
            Assert.NotNull(viewer.InitializationError);
            Assert.Same(viewer.InitializationError, captured);
            Assert.Contains("WGL_NV_DX_interop", viewer.InitializationError!.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("WGL_NV_DX_interop", viewer.InitializationError.Details ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            Assert.IsType<InvalidOperationException>(viewer.InitializationError.Exception);

            var placeholderHost = GetField<Border>(viewer, "placeholderHost");
            var placeholderContent = GetField<ContentPresenter>(viewer, "placeholderContent");
            Assert.Equal(Visibility.Visible, placeholderHost.Visibility);
            Assert.NotNull(placeholderContent.Content);

            // Custom FallbackContent replaces the default fallback visual immediately.
            viewer.FallbackContent = "Custom fallback UI";
            Assert.Equal("Custom fallback UI", placeholderContent.Content);
        });
    }

    [Fact]
    public void TryInitSwallowsCallbackExceptionsAndExplicitInitRethrows()
    {
        RunOnSta(() =>
        {
            var viewer = new ViewerControl
            {
                DesignModeOverride = () => false,
                StartGlHostOverride = (_, _) =>
                    throw new InvalidOperationException("OpenGL 4.5 context creation failed."),
            };
            var eventCount = 0;
            viewer.InitializationFailed += (_, _) =>
            {
                eventCount++;
                throw new InvalidOperationException("Subscriber failure.");
            };

            Assert.False(viewer.TryInit());
            Assert.Equal(1, eventCount);
            Assert.Equal(ViewerInitializationState.Failed, viewer.InitializationState);

            Assert.Throws<InvalidOperationException>(viewer.Init);
            Assert.Equal(2, eventCount);
            Assert.Equal(ViewerInitializationState.Failed, viewer.InitializationState);

            viewer.Dispose();
            Assert.Equal(ViewerInitializationState.Disposed, viewer.InitializationState);
            Assert.Null(viewer.InitializationError);
            Assert.False(viewer.TryInit());
            Assert.Throws<ObjectDisposedException>(viewer.Init);
        });
    }

    private static void ApplyGenericTemplate(ViewerControl viewer)
    {
        _ = System.IO.Packaging.PackUriHelper.UriSchemePack;
        var genericDictionary = new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/CADViewerControl;component/Themes/Generic.xaml", UriKind.Absolute)
        };
        viewer.Style = Assert.IsType<Style>(genericDictionary[typeof(ViewerControl)]);
        Assert.True(viewer.ApplyTemplate());
    }

    private static void InvokeLoaded(ViewerControl viewer)
    {
        var method = typeof(ViewerControl).GetMethod("OnControlLoaded", NonPublicInstance)!;
        method.Invoke(viewer, [viewer, new RoutedEventArgs()]);
    }

    private static T GetField<T>(ViewerControl viewer, string name) =>
        (T)typeof(ViewerControl).GetField(name, NonPublicInstance)!.GetValue(viewer)!;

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
