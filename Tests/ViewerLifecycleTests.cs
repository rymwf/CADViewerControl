// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using CadViewer3D;
using CadViewer3D.Load;
using CadViewer3D.Render;
using CadViewer3D.Scene;
using OpenTK.Windowing.Desktop;
using Xunit;
using Viewer = CadViewer3D.CADViewerControl;

namespace CADViewerControl.Tests;

[Collection(OpenGlRenderingCollection.Name)]
public sealed class ViewerLifecycleTests
{
    private static string Drawing => Path.Combine(AppContext.BaseDirectory, "Fixtures", "examples_dxf", "3dface.dxf");

    [Fact]
    public void CancelledFinalizationDoesNotPublishAPartialIndex()
    {
        using var source = new CancellationTokenSource();
        var token = source.Token;
        var cancelled = Assert.ThrowsAny<OperationCanceledException>(() => DXFLoader.Load(Drawing, token, progress: progress =>
        {
            if (progress.Stage == DxfLoadProgressStage.FinalizingScene)
                source.Cancel();
        }));
        Assert.Equal(token, cancelled.CancellationToken);

        using var scene = new Scene();
        Assert.ThrowsAny<OperationCanceledException>(() => scene.UpdateAABB(token));
        Assert.ThrowsAny<OperationCanceledException>(() => MeshCoalescer.Coalesce(scene, cancellationToken: token));
        Assert.ThrowsAny<OperationCanceledException>(() => MeshEdgeBuilder.BuildAll(scene, token));
        Assert.ThrowsAny<OperationCanceledException>(() => scene.BuildSpatialIndex(token));
        Assert.ThrowsAny<OperationCanceledException>(() => SceneSpatialIndex.Build(scene.Layers, cancellationToken: token));
        Assert.Null(scene.SpatialIndex);
    }

    [Fact]
    public Task ThrowingSelectionSubscriberCannotInterruptDisposal() => RunOnDispatcher(() =>
    {
        var viewer = new Viewer();
        var scene = Field<Scene>(viewer, "testScene");
        var id = scene.RegisterSceneEntity("A", "LINE", "0");
        Assert.True(viewer.SelectEntity(id));
        var called = false;
        viewer.SelectionChanged += (_, _) =>
        {
            called = true;
            throw new InvalidOperationException("Fault injected by the test host");
        };
        viewer.Dispose();
        Assert.True(called);
        Assert.Null(viewer.SelectedEntity);
        Assert.Empty(scene.EntityMappings);
        Assert.Throws<ObjectDisposedException>(() => Field<DxfLoadCoordinator>(viewer, "loadCoordinator").Begin(default));
        Assert.Throws<ObjectDisposedException>(viewer.Init);
        viewer.Dispose();
        return Task.CompletedTask;
    });

    [Fact]
    public Task UnavailableRendererReleasesUncommittedModelAndPaperScenes() => RunOnDispatcher(() =>
    {
        using var viewer = new Viewer();
        var previous = Field<Scene>(viewer, "testScene");
        var camera = Field<CadViewer3D.Camera.Camera>(viewer, "mainCamera");
        typeof(Viewer).GetField("mainCameraController", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(viewer, new CadViewer3D.Camera.CameraController(camera));
        var outcome = DXFLoader.Load(Path.Combine(AppContext.BaseDirectory, "Fixtures", "sample.dxf"));
        Assert.NotNull(outcome.Scene);
        Assert.NotEmpty(outcome.Layouts!);
        Assert.Contains(outcome.Layouts!, layout => layout.PaperScene.Layers.Count > 0);
        var apply = typeof(Viewer).GetMethod("ApplyLoadOutcome", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var result = Assert.IsType<DxfLoadResult>(apply.Invoke(viewer, [outcome]));
        Assert.Equal(DxfLoadStatus.Failed, result.Status);
        Assert.Same(previous, Field<Scene>(viewer, "testScene"));
        Assert.Empty(outcome.Scene.Layers);
        foreach (var layout in outcome.Layouts!)
        {
            Assert.Empty(layout.PaperScene.Layers);
            Assert.Empty(layout.ViewportBorderScene.Layers);
            if (layout.PaperSheetScene != null) Assert.Empty(layout.PaperSheetScene.Layers);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task CancellationAtUploadBoundaryRetainsTheOldSceneAndCompletesOnce() => RunOnDispatcher(async () =>
    {
        using var viewer = new Viewer();
        var previous = Field<Scene>(viewer, "testScene");
        using var source = new CancellationTokenSource();
        var completions = new List<DxfLoadResult>();
        viewer.LoadCompleted += (_, e) => completions.Add(e.Result);
        viewer.LoadProgressChanged += (_, e) =>
        {
            if (e.Stage == DxfLoadProgressStage.UploadingToGpu)
                source.Cancel();
        };
        var result = await viewer.LoadDxfAsyncCore(Drawing, source.Token, _ => throw new InvalidOperationException("Unexpected upload"));
        Assert.Equal(DxfLoadStatus.Cancelled, result.Status);
        Assert.Equal(DxfLoadErrorCode.Cancelled, result.ErrorCode);
        Assert.Equal("Load cancelled.", result.ErrorMessage);
        Assert.Same(result, Assert.Single(completions));
        Assert.Same(result, viewer.LastDxfLoadResult);
        Assert.Same(previous, Field<Scene>(viewer, "testScene"));
    });

    // Requires native WGL/D3D interop. Software OpenGL in CI only supports the offscreen tests.
    [SkippableFact]
    [Trait("Category", "LocalWpf")]
    public async Task NativeViewerSurvivesReentrantLoadsUnloadAndCallbackErrors()
    {
        Skip.If(Environment.GetEnvironmentVariable("CADVIEWER_WPF_TESTS") != "1" ||
            Environment.GetEnvironmentVariable("CI") != null || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != null,
            "Requires an interactive Windows desktop with WGL_NV_DX_interop. See docs/CADViewer.md.");
        await RunOnDispatcher(async () =>
        {
            var viewer = new Viewer { RenderOnDemand = true };
            var window = new Window { Content = viewer, Width = 640, Height = 480, ShowActivated = false, ShowInTaskbar = false };
            // xUnit owns the process entry thread. Use one exclusive STA dispatcher for all
            // GLFW calls in this Windows-only test, and restore the process setting on exit.
            var previousCheck = GLFWProvider.CheckForMainThread;
            try
            {
                GLFWProvider.CheckForMainThread = false;
                viewer.Init();
                window.Show();
                await NextFrame(viewer);
                var first = await viewer.LoadDxfAsync(Drawing);
                Assert.Equal(DxfLoadStatus.Success, first.Status);
                Assert.True(viewer.SelectEntity(0));
                var completed = 0;
                viewer.LoadCompleted += (_, _) => completed++;
                DxfLoadResult? inner = null;
                void OpenAnother(object? sender, ViewerEntitySelectionChangedEventArgs args)
                {
                    viewer.SelectionChanged -= OpenAnother;
                    inner = viewer.LoadDxf(Drawing);
                }
                viewer.SelectionChanged += OpenAnother;
                var sample = Path.Combine(AppContext.BaseDirectory, "Fixtures", "sample.dxf");
                await viewer.LoadDxfAsync(sample);
                Assert.NotNull(inner);
                Assert.Same(inner, viewer.LastDxfLoadResult);
                Assert.Equal(first.LoadedEntityCount, viewer.GetEntitySummaries().Count);
                Assert.Equal(0, completed);

                window.Content = null;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.False(viewer.IsLoaded);
                window.Content = viewer;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                await NextFrame(viewer);
                Assert.True(viewer.SelectEntity(0));
                viewer.SelectionChanged += (_, _) => throw new InvalidOperationException("Fault during swap");
                var next = await viewer.LoadDxfAsync(sample);
                Assert.NotEqual(DxfLoadStatus.Failed, next.Status);
                Assert.Same(next, viewer.LastDxfLoadResult);
                Assert.Equal(1, completed);
                Assert.Null(viewer.SelectedEntity);
                await NextFrame(viewer);

                var current = Field<RenderScene>(viewer, "testRenderScene");
                var failed = await viewer.LoadDxfAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "examples_dxf", "Minimal_DXF_AC1006.dxf"));
                Assert.Equal(DxfLoadStatus.Failed, failed.Status);
                Assert.Same(current, Field<RenderScene>(viewer, "testRenderScene"));
                Assert.Equal(2, completed);
                viewer.LoadProgressChanged += (_, e) =>
                {
                    if (e.Stage == DxfLoadProgressStage.UploadingToGpu) viewer.Dispose();
                };
                var discarded = await viewer.LoadDxfAsync(Drawing);
                Assert.Equal(DxfLoadStatus.Cancelled, discarded.Status);
                Assert.Equal(DxfLoadErrorCode.Cancelled, discarded.ErrorCode);
                Assert.Equal(2, completed);
                Assert.Empty(current.Data.EntityMappings);
                Assert.Equal(0, current.Resources.VertexBuffer);
                Assert.Throws<ObjectDisposedException>(viewer.Init);
            }
            finally
            {
                try { viewer.Dispose(); window.Close(); }
                finally { GLFWProvider.CheckForMainThread = previousCheck; }
            }
        });
    }

    private static async Task NextFrame(Viewer viewer)
    {
        var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnRender(object? _, TimeSpan __) => rendered.TrySetResult();
        viewer.FrameRendered += OnRender;
        try
        {
            viewer.RequestRender();
            await rendered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally { viewer.FrameRendered -= OnRender; }
    }

    private static T Field<T>(Viewer viewer, string name) =>
        (T)typeof(Viewer).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(viewer)!;

    private static async Task RunOnDispatcher(Func<Task> test)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var owner = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await test(); done.TrySetResult(); }
                catch (Exception error) { done.TrySetException(error); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal); }
            }));
            Dispatcher.Run();
        }) { IsBackground = true };
        owner.SetApartmentState(ApartmentState.STA);
        owner.Start();
        try { await done.Task.WaitAsync(TimeSpan.FromSeconds(45)); }
        finally
        {
            if (Dispatcher.FromThread(owner) is { HasShutdownStarted: false } dispatcher)
                dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
            Assert.True(owner.Join(TimeSpan.FromSeconds(5)), "The viewer dispatcher did not exit.");
        }
    }
}
