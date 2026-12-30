// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CadViewer3D;
using CadViewer3D.Camera;
using CadViewer3D.Load;
using CadViewer3D.Mathematics;
using CadViewer3D.Render;
using CadViewer3D.Render.VisualStyles;
using CadViewer3D.Scene;
using OpenTK;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using OpenTK.Windowing.Desktop;
using OpenTK.Wpf;
using Xunit;
using CameraType = CadViewer3D.Camera.Camera;
using MediaColor = System.Windows.Media.Color;
using PixelFormat = OpenTK.Graphics.OpenGL.PixelFormat;
using SceneType = CadViewer3D.Scene.Scene;
using ViewerControl = CadViewer3D.CADViewerControl;
using ViewerLayer = CadViewer3D.Scene.Layer;

namespace CADViewerControl.Tests;

[Collection(OpenGlRenderingCollection.Name)]
public sealed class ViewerMultiInstanceAndReparentingTests
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    private static string Drawing => Path.Combine(AppContext.BaseDirectory, "Fixtures", "examples_dxf", "3dface.dxf");

    [Fact]
    public void MultipleViewerInstancesMaintainIndependentStateAndDisposalOnSta()
    {
        RunOnSta(() =>
        {
            var first = new ViewerControl
            {
                VisualStyle = VisualStyle.TwoDWireframe,
                ViewportBackgroundColor = Colors.Black,
                ShowGrid = true,
                RenderOnDemand = true,
            };
            var second = new ViewerControl
            {
                VisualStyle = VisualStyle.Shaded,
                ViewportBackgroundColor = Colors.White,
                ShowGrid = false,
                RenderOnDemand = false,
            };

            var sceneA = GetField<SceneType>(first, "testScene");
            var sceneB = GetField<SceneType>(second, "testScene");
            sceneA.Layers.Add(new ViewerLayer("LayerA") { Enable = true });
            sceneB.Layers.Add(new ViewerLayer("LayerB") { Enable = true });
            var entityA = sceneA.RegisterSceneEntity("A1", "LINE", "LayerA");
            var entityB = sceneB.RegisterSceneEntity("B1", "LINE", "LayerB");

            Assert.True(first.SelectEntity(entityA));
            Assert.True(second.SelectEntity(entityB));
            first.MoveToPoint(10f, 20f, 0f);
            second.MoveToPoint(-5f, 15f, 0f);

            var glB = InvokeNonPublic<GLWpfControl>(second, "EnsureGlControl");

            // Mutating and permanently disposing first must not affect second.
            first.SetLayerVisibility("LayerA", false);
            first.Dispose();

            Assert.Equal(ViewerInitializationState.Disposed, first.InitializationState);
            Assert.Equal(ViewerInitializationState.Uninitialized, second.InitializationState);
            Assert.Equal(VisualStyle.Shaded, second.VisualStyle);
            Assert.Equal(Colors.White, second.ViewportBackgroundColor);
            Assert.False(second.ShowGrid);
            Assert.False(second.RenderOnDemand);
            Assert.True(second.GetLayerVisibility("LayerB"));
            Assert.Equal(entityB, second.SelectedEntity?.Id);
            Assert.Same(glB, GetField<GLWpfControl?>(second, "glControl"));
            var camB = GetField<CameraType>(second, "mainCamera");
            Assert.Equal(-5f, camB.ParentTransform.Translation.X, 3);
            Assert.Equal(15f, camB.ParentTransform.Translation.Y, 3);

            second.Dispose();
        });
    }

    [Fact]
    public void ReparentingAcrossTemplatesAndDpiRefreshesControllersAndPreservesSceneOnSta()
    {
        RunOnSta(() =>
        {
            var viewer = new ViewerControl
            {
                DesignModeOverride = () => false,
                DpiScaleOverride = () => new DpiScale(1.0, 1.0),
            };
            ApplyGenericTemplate(viewer);
            var oldHost = GetField<Border>(viewer, "viewportHost");
            var gl = InvokeNonPublic<GLWpfControl>(viewer, "EnsureGlControl");
            Assert.Same(gl, oldHost.Child);

            var scene = GetField<SceneType>(viewer, "testScene");
            scene.Layers.Add(new ViewerLayer("Walls") { Enable = true });
            using var renderer = new RendererContext();
            var renderScene = new RenderScene(scene, null!);
            var mainCamera = GetField<CameraType>(viewer, "mainCamera");
            var mainController = new CameraController(mainCamera);
            var enteredController = new CameraController(new CameraType());
            using var paperScene = new SceneType();
            using var borderScene = new SceneType();
            var paperCamera = new CameraType { Width = 800, Height = 600, IsOrtho = true, OrthoScale = 1f };
            var paperController = new CameraController(paperCamera, adjustOrthographicDistance: false);
            var layoutData = new DxfLayoutSceneData(
                "Layout1",
                1,
                paperScene,
                null,
                borderScene,
                new AABB { Min = new Vec3(0, 0, 0), Max = new Vec3(297, 210, 0) },
                new AABB(),
                new DxfGridSettings(false, 10f, 10f, 5, true, false, false),
                []);
            var layout = new ViewerControl.LoadedLayout(
                layoutData,
                new RenderScene(paperScene, null!),
                null,
                new RenderScene(borderScene, null!),
                paperCamera,
                paperController,
                []);

            SetField(viewer, "initStarted", true);
            SetField(viewer, "glReady", true);
            SetField(viewer, "resourcesReleased", false);
            SetField(viewer, "rendererContext", renderer);
            SetField(viewer, "testRenderScene", renderScene);
            SetField(viewer, "mainCameraController", mainController);
            SetField(viewer, "enteredViewportController", enteredController);
            SetField(viewer, "loadedLayouts", new List<ViewerControl.LoadedLayout> { layout });

            // Simulate transient unload + reparenting into a new template host at 150% DPI.
            InvokeNonPublic(viewer, "OnControlUnloaded", viewer, new RoutedEventArgs());
            var hostFactory = new FrameworkElementFactory(typeof(Border)) { Name = "PART_ViewportHost" };
            viewer.Template = new ControlTemplate(typeof(ViewerControl)) { VisualTree = hostFactory };
            Assert.True(viewer.ApplyTemplate());
            var newHost = GetField<Border>(viewer, "viewportHost");
            Assert.NotSame(oldHost, newHost);
            Assert.Null(oldHost.Child);
            Assert.Same(gl, newHost.Child);

            viewer.DpiScaleOverride = () => new DpiScale(1.5, 1.5);
            InvokeNonPublic(viewer, "OnControlLoaded", viewer, new RoutedEventArgs());

            Assert.Equal(ViewerInitializationState.Initialized, viewer.InitializationState);
            Assert.Equal(1.5, GetField<DpiScale>(viewer, "dpiScale").DpiScaleX, 3);
            Assert.Equal(1.5f, mainController.DpiScale, 3);
            Assert.Equal(1.5f, enteredController.DpiScale, 3);
            Assert.Equal(1.5f, paperController.DpiScale, 3);
            Assert.Same(scene, GetField<SceneType>(viewer, "testScene"));
            Assert.Single(GetField<List<ViewerControl.LoadedLayout>>(viewer, "loadedLayouts"));

            // Subsequent OnDpiChanged updates all three controllers consistently.
            InvokeNonPublic(viewer, "OnDpiChanged", new DpiScale(1.5, 1.5), new DpiScale(2.0, 2.0));
            Assert.Equal(2.0f, mainController.DpiScale, 3);
            Assert.Equal(2.0f, enteredController.DpiScale, 3);
            Assert.Equal(2.0f, paperController.DpiScale, 3);
        });
    }

    [Fact]
    public void UploadLayoutsAppliesCurrentDpiScaleToPaperController()
    {
        using var context = new IndependentOffscreenContext();
        using var renderer = new RendererContext();
        using var modelScene = new SceneType();
        using var paperScene = new SceneType();
        using var borderScene = new SceneType();
        var layoutData = new DxfLayoutSceneData(
            "Layout1",
            1,
            paperScene,
            null,
            borderScene,
            new AABB { Min = new Vec3(0, 0, 0), Max = new Vec3(297, 210, 0) },
            new AABB(),
            new DxfGridSettings(false, 10f, 10f, 5, true, false, false),
            []);

        var layouts = ViewerControl.UploadLayouts(renderer, [layoutData], modelScene, 800, 600, dpiScaleFactor: 1.75f);
        try
        {
            var layout = Assert.Single(layouts);
            Assert.Equal(1.75f, layout.PaperController.DpiScale, 3);
        }
        finally
        {
            ViewerControl.DisposeLayoutSet(layouts);
        }
    }

    [Fact]
    public void TwoIndependentOffscreenContextsRenderDistinctScenesWithoutBleed()
    {
        const int size = 32;
        using var ctxA = new IndependentOffscreenContext();
        ctxA.MakeCurrent();
        using var fboA = new OffscreenFramebuffer(size, size);
        using var rendererA = new RendererContext();
        using var sceneA = CreateColoredQuadScene(Common.PackUnorm4x8(220, 40, 40, 255));
        using var renderSceneA = rendererA.UploadScene(sceneA);

        using var ctxB = new IndependentOffscreenContext();
        ctxB.MakeCurrent();
        using var fboB = new OffscreenFramebuffer(size, size);
        using var rendererB = new RendererContext();
        using var sceneB = CreateColoredQuadScene(Common.PackUnorm4x8(40, 80, 230, 255));
        using var renderSceneB = rendererB.UploadScene(sceneB);

        var cameraA = CreateOrthoCamera(size, size);
        var cameraB = CreateOrthoCamera(size, size);
        var style = VisualStyleCatalog.Get(VisualStyle.TwoDWireframe);

        // Alternate rendering across both contexts (each context owns its own Camera/UBO).
        ctxA.MakeCurrent();
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, fboA.Handle);
        FrameRenderer.Render(rendererA, cameraA, renderSceneA, style, showGrid: false, MediaColor.FromRgb(0, 0, 0));
        var pixelA = ReadCenterPixel(size);
        Assert.True(pixelA[0] > 180 && pixelA[2] < 80, $"Expected red in context A, got ({pixelA[0]},{pixelA[1]},{pixelA[2]}).");

        ctxB.MakeCurrent();
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, fboB.Handle);
        FrameRenderer.Render(rendererB, cameraB, renderSceneB, style, showGrid: false, MediaColor.FromRgb(0, 0, 0));
        var pixelB = ReadCenterPixel(size);
        Assert.True(pixelB[2] > 180 && pixelB[0] < 80, $"Expected blue in context B, got ({pixelB[0]},{pixelB[1]},{pixelB[2]}).");

        // Disposing context A resources must leave context B fully functional.
        ctxA.MakeCurrent();
        cameraA.GPUBuffer?.Dispose();
        renderSceneA.Dispose();
        rendererA.Dispose();
        fboA.Dispose();
        ctxA.Dispose();

        ctxB.MakeCurrent();
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, fboB.Handle);
        FrameRenderer.Render(rendererB, cameraB, renderSceneB, style, showGrid: false, MediaColor.FromRgb(0, 0, 0));
        var pixelBAfter = ReadCenterPixel(size);
        Assert.True(pixelBAfter[2] > 180 && pixelBAfter[0] < 80, $"Expected blue in context B after disposing A, got ({pixelBAfter[0]},{pixelBAfter[1]},{pixelBAfter[2]}).");
        cameraB.GPUBuffer?.Dispose();
    }

    [SkippableFact]
    [Trait("Category", "LocalWpf")]
    public async Task NativeTwoInstancesAndCrossWindowReparentingSurvive()
    {
        Skip.If(Environment.GetEnvironmentVariable("CADVIEWER_WPF_TESTS") != "1" ||
            Environment.GetEnvironmentVariable("CI") != null || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != null,
            "Requires an interactive Windows desktop with WGL_NV_DX_interop. See docs/CADViewer.md.");

        await RunOnDispatcher(async () =>
        {
            var previousCheck = GLFWProvider.CheckForMainThread;
            var viewerA = new ViewerControl { RenderOnDemand = true };
            var viewerB = new ViewerControl { RenderOnDemand = true };
            var win1 = new Window { Content = viewerA, Width = 480, Height = 360, ShowActivated = false, ShowInTaskbar = false };
            var win2 = new Window { Content = viewerB, Width = 480, Height = 360, ShowActivated = false, ShowInTaskbar = false };
            var win3 = new Window { Width = 480, Height = 360, ShowActivated = false, ShowInTaskbar = false };
            try
            {
                GLFWProvider.CheckForMainThread = false;
                win1.Show();
                win2.Show();
                await WaitForFrame(viewerA);
                await WaitForFrame(viewerB);

                var resA = await viewerA.LoadDxfAsync(Drawing);
                var resB = await viewerB.LoadDxfAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "sample.dxf"));
                Assert.NotEqual(DxfLoadStatus.Failed, resA.Status);
                Assert.NotEqual(DxfLoadStatus.Failed, resB.Status);

                // Reparent viewerA from win1 to win3 while viewerB remains active.
                win1.Content = null;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                win3.Content = viewerA;
                win3.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                await WaitForFrame(viewerA);
                await WaitForFrame(viewerB);
                Assert.True(viewerA.IsInitialized);
                Assert.True(viewerB.IsInitialized);
            }
            finally
            {
                try { viewerA.Dispose(); } finally { viewerB.Dispose(); }
                win1.Close();
                win2.Close();
                win3.Close();
                GLFWProvider.CheckForMainThread = previousCheck;
            }
        });
    }

    private static async Task WaitForFrame(ViewerControl viewer)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(object? _, TimeSpan __) => tcs.TrySetResult();
        viewer.FrameRendered += Handler;
        try
        {
            viewer.RequestRender();
            await tcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            viewer.FrameRendered -= Handler;
        }
    }

    private static SceneType CreateColoredQuadScene(uint packedColor)
    {
        var scene = new SceneType();
        var layer = new ViewerLayer("Quad") { Enable = true };
        scene.Layers.Add(layer);
        var entityId = scene.RegisterSceneEntity("1", "SOLID", "Quad");
        Assert.True(scene.TryGetSceneEntity(entityId, out var entity) && entity != null);

        var geom = new SceneGeometry
        {
            primitiveType = GeometryPrimitive.Triangles,
            vertexOffset = scene.Vertices.Count,
            vertexCount = 6,
            firstInstance = (uint)scene.InstanceAttributes.Count,
            instanceCount = 1,
            RenderState = new GeometryRenderState { Role = GeometryRenderRole.AnnotationFill },
        };
        scene.Vertices.Add(new Vertex(new Vec3(-10, -10, 0)));
        scene.Vertices.Add(new Vertex(new Vec3(10, -10, 0)));
        scene.Vertices.Add(new Vertex(new Vec3(10, 10, 0)));
        scene.Vertices.Add(new Vertex(new Vec3(-10, -10, 0)));
        scene.Vertices.Add(new Vertex(new Vec3(10, 10, 0)));
        scene.Vertices.Add(new Vertex(new Vec3(-10, 10, 0)));
        scene.InstanceAttributes.Add(new InstanceAttribute { Color = packedColor, LineWidth = 1f });
        geom.AABB = new AABB { Min = new Vec3(-10, -10, 0), Max = new Vec3(10, 10, 0) };
        geom.EntityRanges.Add(new EntityGeometryRange(entity, 0, 6, 0, 0, geom.AABB));
        layer.Drawables.Add(geom);
        scene.UpdateAABB();
        scene.BuildSpatialIndex();
        return scene;
    }

    private static CameraType CreateOrthoCamera(int width, int height)
    {
        var camera = new CameraType
        {
            Width = width,
            Height = height,
            IsOrtho = true,
            OrthoScale = 0.25f,
            ZNear = 0.1f,
            ZFar = 100f,
        };
        camera.LocalTransform.Translation = new Vector3(0, 0, 20);
        return camera;
    }

    private static byte[] ReadCenterPixel(int size)
    {
        var pixel = new byte[4];
        GL.ReadPixels(size / 2, size / 2, 1, 1, PixelFormat.Rgba, PixelType.UnsignedByte, pixel);
        return pixel;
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

    private static T GetField<T>(object target, string name) =>
        (T)target.GetType().GetField(name, NonPublicInstance)!.GetValue(target)!;

    private static void SetField(object target, string name, object? value) =>
        target.GetType().GetField(name, NonPublicInstance)!.SetValue(target, value);

    private static void InvokeNonPublic(object target, string name, params object[] args) =>
        target.GetType().GetMethod(name, NonPublicInstance)!.Invoke(target, args);

    private static T InvokeNonPublic<T>(object target, string name, params object[] args) =>
        (T)target.GetType().GetMethod(name, NonPublicInstance)!.Invoke(target, args)!;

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

    private static async Task RunOnDispatcher(Func<Task> test)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var owner = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await test(); done.SetResult(); }
                catch (Exception ex) { done.SetException(ex); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            }));
            Dispatcher.Run();
        });
        owner.SetApartmentState(ApartmentState.STA);
        owner.Start();
        await done.Task;
        owner.Join();
    }

    private sealed class OffscreenFramebuffer : IDisposable
    {
        private readonly int colorTexture;
        private readonly int depthStencil;

        internal OffscreenFramebuffer(int width, int height)
        {
            Handle = GL.GenFramebuffer();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, Handle);
            colorTexture = GL.GenTexture();
            GL.BindTexture(TextureTarget.Texture2D, colorTexture);
            GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba8, width, height, 0, PixelFormat.Rgba, PixelType.UnsignedByte, IntPtr.Zero);
            GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, colorTexture, 0);
            depthStencil = GL.GenRenderbuffer();
            GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, depthStencil);
            GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.Depth24Stencil8, width, height);
            GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthStencilAttachment, RenderbufferTarget.Renderbuffer, depthStencil);
            GL.DrawBuffer(DrawBufferMode.ColorAttachment0);
            Assert.Equal(FramebufferErrorCode.FramebufferComplete, GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer));
        }

        internal int Handle { get; }

        public void Dispose()
        {
            GL.DeleteRenderbuffer(depthStencil);
            GL.DeleteTexture(colorTexture);
            GL.DeleteFramebuffer(Handle);
        }
    }

    internal sealed class IndependentOffscreenContext : IBindingsContext, IDisposable
    {
        private const uint OwnDeviceContext = 0x0020;
        private const uint DrawToWindow = 0x00000004;
        private const uint SupportOpenGl = 0x00000020;
        private const uint DoubleBuffer = 0x00000001;
        private const int WglContextMajorVersion = 0x2091;
        private const int WglContextMinorVersion = 0x2092;
        private const int WglContextProfileMask = 0x9126;
        private const int WglContextCoreProfileBit = 0x00000001;

        private static readonly IntPtr OpenGlModule = NativeLibrary.Load("opengl32.dll", typeof(IndependentOffscreenContext).Assembly, null);
        private static readonly string OpenGlModulePath = GetModulePath(OpenGlModule);
        private static readonly bool UseSystemPixelFormats = string.Equals(
            Path.GetDirectoryName(OpenGlModulePath), Environment.SystemDirectory, StringComparison.OrdinalIgnoreCase);

        private readonly string className = $"CADViewerControl-MI-{Guid.NewGuid():N}";
        private readonly WindowProcedure windowProcedure;
        private readonly IntPtr instance;
        private ushort registeredClass;
        private IntPtr window;
        private IntPtr deviceContext;
        private IntPtr renderContext;
        private bool disposed;

        internal IndependentOffscreenContext()
        {
            windowProcedure = DefWindowProc;
            instance = GetModuleHandle(null);
            var windowClass = new WindowClassEx
            {
                Size = (uint)Marshal.SizeOf<WindowClassEx>(),
                Style = OwnDeviceContext,
                WindowProcedure = windowProcedure,
                Instance = instance,
                ClassName = className,
            };
            registeredClass = RegisterClassEx(ref windowClass);
            if (registeredClass == 0)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not register WGL test window class.");

            window = CreateWindowEx(0, className, "", 0x80000000, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
            if (window == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create WGL test window.");

            deviceContext = GetDC(window);
            var pixelFormat = new PixelFormatDescriptor
            {
                Size = (ushort)Marshal.SizeOf<PixelFormatDescriptor>(),
                Version = 1,
                Flags = DrawToWindow | SupportOpenGl | DoubleBuffer,
                PixelType = 0,
                ColorBits = 32,
                DepthBits = 24,
                StencilBits = 8,
                LayerType = 0,
            };
            var format = UseSystemPixelFormats
                ? ChoosePixelFormat(deviceContext, ref pixelFormat)
                : WglChoosePixelFormat(deviceContext, ref pixelFormat);
            if (format == 0)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "ChoosePixelFormat failed.");
            var formatSet = UseSystemPixelFormats
                ? SetPixelFormat(deviceContext, format, ref pixelFormat)
                : WglSetPixelFormat(deviceContext, format, ref pixelFormat);
            if (!formatSet)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "SetPixelFormat failed.");

            var legacyContext = WglCreateContext(deviceContext);
            if (legacyContext == IntPtr.Zero || !WglMakeCurrent(deviceContext, legacyContext))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Legacy WGL bootstrap failed.");

            var createContextAddress = ResolveWglAddress("wglCreateContextAttribsARB");
            var createContext = Marshal.GetDelegateForFunctionPointer<CreateContextAttribs>(createContextAddress);
            int[] attributes = [WglContextMajorVersion, 4, WglContextMinorVersion, 5, WglContextProfileMask, WglContextCoreProfileBit, 0];
            renderContext = createContext(deviceContext, IntPtr.Zero, attributes);
            WglMakeCurrent(IntPtr.Zero, IntPtr.Zero);
            WglDeleteContext(legacyContext);
            if (renderContext == IntPtr.Zero || !WglMakeCurrent(deviceContext, renderContext))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenGL 4.5 core context failed.");
            GL.LoadBindings(this);
        }

        internal void MakeCurrent()
        {
            if (disposed || !WglMakeCurrent(deviceContext, renderContext))
                throw new InvalidOperationException("Failed to make offscreen OpenGL context current.");
        }

        public IntPtr GetProcAddress(string procName) => ResolveWglAddress(procName);

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            WglMakeCurrent(IntPtr.Zero, IntPtr.Zero);
            if (renderContext != IntPtr.Zero) WglDeleteContext(renderContext);
            if (window != IntPtr.Zero && deviceContext != IntPtr.Zero) ReleaseDC(window, deviceContext);
            if (window != IntPtr.Zero) DestroyWindow(window);
            if (registeredClass != 0) UnregisterClass(className, instance);
        }

        private static IntPtr ResolveWglAddress(string procName)
        {
            var address = WglGetProcAddress(procName);
            if (address != IntPtr.Zero && address != new IntPtr(1) && address != new IntPtr(2) &&
                address != new IntPtr(3) && address != new IntPtr(-1))
                return address;
            return GetProcAddress(OpenGlModule, procName);
        }

        private static string GetModulePath(IntPtr module)
        {
            var path = new System.Text.StringBuilder(512);
            GetModuleFileName(module, path, (uint)path.Capacity);
            return path.ToString();
        }

        private delegate IntPtr WindowProcedure(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
        private delegate IntPtr CreateContextAttribs(IntPtr hdc, IntPtr shared, int[] attributes);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WindowClassEx
        {
            public uint Size;
            public uint Style;
            public WindowProcedure WindowProcedure;
            public int ClassExtra;
            public int WindowExtra;
            public IntPtr Instance;
            public IntPtr Icon;
            public IntPtr Cursor;
            public IntPtr Background;
            public string? MenuName;
            public string ClassName;
            public IntPtr SmallIcon;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PixelFormatDescriptor
        {
            public ushort Size;
            public ushort Version;
            public uint Flags;
            public byte PixelType;
            public byte ColorBits;
            public byte RedBits, RedShift, GreenBits, GreenShift, BlueBits, BlueShift, AlphaBits, AlphaShift;
            public byte AccumBits, AccumRedBits, AccumGreenBits, AccumBlueBits, AccumAlphaBits;
            public byte DepthBits, StencilBits, AuxBuffers, LayerType, Reserved;
            public uint LayerMask, VisibleMask, DamageMask;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? moduleName);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr module, string procName);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern uint GetModuleFileName(IntPtr module, System.Text.StringBuilder filename, uint size);
        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern ushort RegisterClassEx(ref WindowClassEx windowClass);
        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool UnregisterClass(string className, IntPtr instance);
        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
        [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("gdi32.dll", SetLastError = true)] private static extern int ChoosePixelFormat(IntPtr hdc, ref PixelFormatDescriptor pfd);
        [DllImport("gdi32.dll", SetLastError = true)] private static extern bool SetPixelFormat(IntPtr hdc, int format, ref PixelFormatDescriptor pfd);
        [DllImport("opengl32.dll", EntryPoint = "wglChoosePixelFormat", SetLastError = true)] private static extern int WglChoosePixelFormat(IntPtr hdc, ref PixelFormatDescriptor pfd);
        [DllImport("opengl32.dll", EntryPoint = "wglSetPixelFormat", SetLastError = true)] private static extern bool WglSetPixelFormat(IntPtr hdc, int format, ref PixelFormatDescriptor pfd);
        [DllImport("opengl32.dll", EntryPoint = "wglCreateContext", SetLastError = true)] private static extern IntPtr WglCreateContext(IntPtr hdc);
        [DllImport("opengl32.dll", EntryPoint = "wglDeleteContext", SetLastError = true)] private static extern bool WglDeleteContext(IntPtr context);
        [DllImport("opengl32.dll", EntryPoint = "wglMakeCurrent", SetLastError = true)] private static extern bool WglMakeCurrent(IntPtr hdc, IntPtr context);
        [DllImport("opengl32.dll", EntryPoint = "wglGetProcAddress")] private static extern IntPtr WglGetProcAddress(string name);
    }
}
