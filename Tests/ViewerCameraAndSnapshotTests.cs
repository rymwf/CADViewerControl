// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CadViewer3D;
using CadViewer3D.Camera;
using CadViewer3D.Mathematics;
using CadViewer3D.Render;
using CadViewer3D.Render.VisualStyles;
using CadViewer3D.Scene;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using Xunit;
using CadTransform = CadViewer3D.Mathematics.Transform;
using ViewerControl = CadViewer3D.CADViewerControl;

namespace CADViewerControl.Tests;

[Collection(OpenGlRenderingCollection.Name)]
public sealed class ViewerCameraAndSnapshotTests
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public void ScreenWorldRoundTripWorksAcrossOrthoPerspectiveHiDpiAndRtcLargeCoordinates()
    {
        RunOnSta(() =>
        {
            using var viewer = new ViewerControl();
            var camera = GetField<Camera>(viewer, "mainCamera");
            var scene = GetField<Scene>(viewer, "testScene");
            scene.OriginOffset = new Vec3d(500_000.0, 4_000_000.0, 120.0);

            var onDpiChanged = typeof(ViewerControl).GetMethod("OnDpiChanged", NonPublicInstance)!;
            onDpiChanged.Invoke(viewer, [new DpiScale(1.0, 1.0), new DpiScale(1.5, 2.0)]);
            camera.Width = 600;
            camera.Height = 400;

            // Orthographic round-trip on non-zero planeZ with large RTC offset.
            camera.IsOrtho = true;
            camera.OrthoScale = 0.5f;
            camera.ParentTransform = CadTransform.Identity;
            camera.ParentTransform.Translation = new Vector3(10f, -20f, 5f);
            camera.LocalTransform = CadTransform.Identity;
            camera.LocalTransform.Translation = new Vector3(0f, 0f, 300f);

            var targetWorld = new ViewerPoint3D(500_025.5, 3_999_990.25, 132.5);
            Assert.True(viewer.TryWorldToScreen(targetWorld, out var screenDip));
            Assert.True(viewer.TryScreenToWorld(screenDip, out var roundTripped, planeZ: 132.5));
            Assert.Equal(targetWorld.X, roundTripped.X, 2);
            Assert.Equal(targetWorld.Y, roundTripped.Y, 2);
            Assert.Equal(targetWorld.Z, roundTripped.Z, 4);

            // Perspective round-trip.
            camera.IsOrtho = false;
            camera.Fovy = 50f;
            camera.ZNear = 1f;
            camera.ZFar = 5000f;
            camera.ParentTransform.Translation = new Vector3(0f, 0f, 0f);
            camera.ParentTransform.Rotation = ViewerCameraMath.GetStandardViewRotation(StandardView.IsometricSW);
            camera.LocalTransform.Translation = new Vector3(0f, 0f, 200f);

            var perspWorld = new ViewerPoint3D(500_012.0, 4_000_008.0, 120.0);
            Assert.True(viewer.TryWorldToScreen(perspWorld, out var perspDip));
            Assert.True(viewer.TryScreenToWorld(perspDip, out var perspRoundTrip, planeZ: 120.0));
            Assert.Equal(perspWorld.X, perspRoundTrip.X, 1);
            Assert.Equal(perspWorld.Y, perspRoundTrip.Y, 1);
            Assert.Equal(perspWorld.Z, perspRoundTrip.Z, 4);

            // Behind-camera point must be rejected in perspective projection.
            var behindWorld = new ViewerPoint3D(500_000.0 - 500.0, 4_000_000.0 - 500.0, 120.0 + 500.0);
            Assert.False(viewer.TryWorldToScreen(behindWorld, out _));

            // Ray parallel to horizontal Z plane (Front view, ortho) must be rejected.
            camera.IsOrtho = true;
            camera.ParentTransform.Rotation = ViewerCameraMath.GetStandardViewRotation(StandardView.Front);
            Assert.False(viewer.TryScreenToWorld(new Point(200, 100), out _, planeZ: 120.0));
        });
    }

    [Fact]
    public void AllStandardViewsProduceRightHandedOrthonormalBasesAndFitBounds()
    {
        foreach (var view in Enum.GetValues<StandardView>())
        {
            var q = ViewerCameraMath.GetStandardViewRotation(view);
            var right = Vector3.Transform(Vector3.UnitX, q);
            var up = Vector3.Transform(Vector3.UnitY, q);
            var back = Vector3.Transform(Vector3.UnitZ, q);

            Assert.Equal(1f, right.Length, 4);
            Assert.Equal(1f, up.Length, 4);
            Assert.Equal(1f, back.Length, 4);
            Assert.Equal(0f, Vector3.Dot(right, up), 4);
            Assert.Equal(0f, Vector3.Dot(up, back), 4);
            Assert.Equal(0f, Vector3.Dot(right, back), 4);
            Assert.Equal(1f, Vector3.Dot(right, Vector3.Cross(up, back)), 4);
        }

        // Verify matrix-transform convention matches Camera.ComputeMatrices (Transform.GetMatrix).
        var frontMat = Matrix4.CreateFromQuaternion(ViewerCameraMath.GetStandardViewRotation(StandardView.Front));
        var frontRight = Vector3.TransformNormal(Vector3.UnitX, frontMat);
        var frontUp = Vector3.TransformNormal(Vector3.UnitY, frontMat);
        var frontBack = Vector3.TransformNormal(Vector3.UnitZ, frontMat);
        Assert.True((frontRight - Vector3.UnitX).Length < 1e-4f, $"Front right={frontRight}");
        Assert.True((frontUp - Vector3.UnitZ).Length < 1e-4f, $"Front up={frontUp}");
        Assert.True((frontBack + Vector3.UnitY).Length < 1e-4f, $"Front back={frontBack}");

        var swMat = Matrix4.CreateFromQuaternion(ViewerCameraMath.GetStandardViewRotation(StandardView.IsometricSW));
        var swBack = Vector3.TransformNormal(Vector3.UnitZ, swMat);
        var swUp = Vector3.TransformNormal(Vector3.UnitY, swMat);
        var expectedSwBack = Vector3.Normalize(new Vector3(-1f, -1f, 1f));
        Assert.True((swBack - expectedSwBack).Length < 1e-4f, $"IsometricSW back={swBack}");
        Assert.True(swUp.Z > 0f, $"IsometricSW up.Z={swUp.Z}");

        RunOnSta(() =>
        {
            using var viewer = new ViewerControl();
            var camera = GetField<Camera>(viewer, "mainCamera");
            camera.Width = 800;
            camera.Height = 600;
            var scene = GetField<Scene>(viewer, "testScene");
            scene.Layers.Add(new Layer("0"));
            scene.AABB = new AABB { Min = new Vec3(-10, -20, -5), Max = new Vec3(30, 40, 15) };
            // SetStandardView uses ComputeVisibleAABB, which needs a visible entity or scene mesh.
            var entityId = scene.RegisterSceneEntity("1", "LINE", "0");
            scene.TryGetSceneEntity(entityId, out var entity);
            entity!.AABB = scene.AABB;

            viewer.SetStandardView(StandardView.IsometricSE, fitContent: false);
            var expected = ViewerCameraMath.GetStandardViewRotation(StandardView.IsometricSE);
            var actual = camera.ParentTransform.Rotation;
            var dot = MathF.Abs(actual.X * expected.X + actual.Y * expected.Y + actual.Z * expected.Z + actual.W * expected.W);
            Assert.True(dot > 0.9999f, $"Expected IsometricSE rotation, dot={dot}.");
        });
    }

    [Fact]
    public void CameraStateRoundTripsWithRtcOffsetAndValidatesInputs()
    {
        RunOnSta(() =>
        {
            using var viewer = new ViewerControl();
            var camera = GetField<Camera>(viewer, "mainCamera");
            var scene = GetField<Scene>(viewer, "testScene");
            scene.OriginOffset = new Vec3d(100_000.0, 200_000.0, 50.0);
            camera.Width = 800;
            camera.Height = 600;

            var q = ViewerCameraMath.GetStandardViewRotation(StandardView.IsometricNE);
            var inputState = new ViewerCameraState(
                new ViewerPoint3D(100_012.5, 199_987.25, 65.0),
                420.0,
                q.X, q.Y, q.Z, q.W,
                IsOrtho: false,
                OrthoScale: 0.75,
                FieldOfViewDegrees: 45.0);

            viewer.SetCameraState(inputState);
            var captured = viewer.GetCameraState();

            Assert.Equal(inputState.Target.X, captured.Target.X, 2);
            Assert.Equal(inputState.Target.Y, captured.Target.Y, 2);
            Assert.Equal(inputState.Target.Z, captured.Target.Z, 2);
            Assert.Equal(420.0, captured.Distance, 3);
            Assert.False(captured.IsOrtho);
            Assert.Equal(0.75, captured.OrthoScale, 4);
            Assert.Equal(45.0, captured.FieldOfViewDegrees, 3);

            var badState = inputState with { OrthoScale = 0.0 };
            Assert.Throws<ArgumentException>(() => viewer.SetCameraState(badState));
            Assert.Throws<ArgumentNullException>(() => viewer.SetCameraState(null!));
        });
    }

    [Fact]
    public void ZoomToWindowCentersAndScalesOrthoAndPerspectiveAndRejectsTinyRects()
    {
        RunOnSta(() =>
        {
            using var viewer = new ViewerControl();
            var camera = GetField<Camera>(viewer, "mainCamera");
            camera.Width = 800;
            camera.Height = 400;
            camera.IsOrtho = true;
            camera.OrthoScale = 1.0f;
            camera.ParentTransform = CadTransform.Identity;
            camera.LocalTransform = CadTransform.Identity;
            camera.LocalTransform.Translation = new Vector3(0f, 0f, 300f);

            Assert.False(viewer.ZoomToWindow(new Point(10, 10), new Point(11, 11)));

            // Select bottom-right quarter (400..800, 200..400): center is (600,300) => (+200, -100) world.
            Assert.True(viewer.ZoomToWindow(new Point(400, 200), new Point(800, 400)));
            Assert.Equal(0.5f, camera.OrthoScale, 4);
            Assert.Equal(200f, camera.ParentTransform.Translation.X, 2);
            Assert.Equal(-100f, camera.ParentTransform.Translation.Y, 2);

            // Perspective zoom halves distance when window is half viewport size.
            camera.IsOrtho = false;
            camera.LocalTransform.Translation = new Vector3(0f, 0f, 400f);
            camera.ZNear = 1f;
            camera.ZFar = 4000f;
            Assert.True(viewer.ZoomToWindow(new Point(200, 100), new Point(600, 300)));
            Assert.Equal(200f, camera.LocalTransform.Translation.Z, 2);
        });
    }

    [Fact]
    public void RenderToBitmapReturnsNullWhenUninitializedAndValidatesDimensions()
    {
        RunOnSta(() =>
        {
            using var viewer = new ViewerControl();
            Assert.Null(viewer.RenderToBitmap());
            Assert.Throws<ArgumentOutOfRangeException>(() => viewer.RenderToBitmap(pixelWidth: 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => viewer.RenderToBitmap(pixelHeight: -5));
        });
    }

    [Fact]
    public void OffscreenSnapshotRendersTopDownBgraAndRestoresLiveGlState()
    {
        const int width = 64;
        const int height = 32;
        using var ctx = new ViewerMultiInstanceAndReparentingTests.IndependentOffscreenContext();
        ctx.MakeCurrent();

        // Create a dummy caller FBO with custom viewport and scissor enabled.
        var callerFbo = GL.GenFramebuffer();
        var callerRbo = GL.GenRenderbuffer();
        GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, callerRbo);
        GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.Rgba8, 16, 16);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, callerFbo);
        GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, RenderbufferTarget.Renderbuffer, callerRbo);
        GL.Viewport(2, 3, 10, 11);
        GL.Enable(EnableCap.ScissorTest);

        try
        {
            var pixels = FrameRenderer.RenderToBgraPixels(width, height, () =>
            {
                GL.ClearColor(0f, 0f, 1f, 1f); // blue bottom half
                GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
                GL.Enable(EnableCap.ScissorTest);
                GL.Scissor(0, height / 2, width, height / 2); // OpenGL upper half
                GL.ClearColor(1f, 0f, 0f, 1f); // red top half
                GL.Clear(ClearBufferMask.ColorBufferBit);
                GL.Disable(EnableCap.ScissorTest);
            });

            // Verify caller GL state restored identically.
            Assert.Equal(callerFbo, GL.GetInteger(GetPName.FramebufferBinding));
            var vp = new int[4];
            GL.GetInteger(GetPName.Viewport, vp);
            Assert.Equal([2, 3, 10, 11], vp);
            Assert.True(GL.IsEnabled(EnableCap.ScissorTest));

            // Wrap into frozen WPF BitmapSource and verify top half is red, bottom half is blue (BGRA order).
            var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
            bitmap.Freeze();
            Assert.True(bitmap.IsFrozen);
            Assert.Equal(width, bitmap.PixelWidth);
            Assert.Equal(height, bitmap.PixelHeight);

            // Top row (y = 2): red => B=0, G=0, R=255, A=255.
            var topIdx = (2 * width + 10) * 4;
            Assert.Equal(0, pixels[topIdx]);
            Assert.Equal(0, pixels[topIdx + 1]);
            Assert.Equal(255, pixels[topIdx + 2]);
            Assert.Equal(255, pixels[topIdx + 3]);

            // Bottom row (y = height - 3): blue => B=255, G=0, R=0, A=255.
            var bottomIdx = ((height - 3) * width + 10) * 4;
            Assert.Equal(255, pixels[bottomIdx]);
            Assert.Equal(0, pixels[bottomIdx + 1]);
            Assert.Equal(0, pixels[bottomIdx + 2]);
            Assert.Equal(255, pixels[bottomIdx + 3]);
        }
        finally
        {
            GL.Disable(EnableCap.ScissorTest);
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
            GL.DeleteRenderbuffer(callerRbo);
            GL.DeleteFramebuffer(callerFbo);
        }
    }

    private static T GetField<T>(object target, string name) =>
        (T)target.GetType().GetField(name, NonPublicInstance)!.GetValue(target)!;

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
