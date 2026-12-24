// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using OpenTK.Mathematics;
using CadViewer3D;
using CadViewer3D.Camera;
using CadViewer3D.Load;
using Xunit;
using CadVisualStyle = CadViewer3D.VisualStyle;

namespace CADViewerControl.Tests;

public sealed class DxfViewportCameraTests
{
    [Fact]
    public void SavedViewportVisualStyleOverridesRenderModeFallback()
    {
        var viewport = CreateViewport();
        Assert.Equal(CadVisualStyle.TwoDWireframe, DxfViewportCamera.ToVisualStyle(viewport));
        Assert.Equal(CadVisualStyle.Hidden,
            DxfViewportCamera.ToVisualStyle(viewport with { VisualStyle = CadVisualStyle.Hidden }));
    }

    [Fact]
    public void TopViewportMapsDcsCenterAndViewHeightToCamera()
    {
        var viewport = CreateViewport();
        var view = DxfViewportCamera.CreateView(viewport);

        Assert.Equal(new Vector3(12, 23, 30), view.Target);
        Assert.Equal(new Vector3(12, 23, 1030), view.Eye);
        Assert.Equal(Vector3.UnitY, view.Up);

        var camera = new Camera();
        DxfViewportCamera.Configure(camera, viewport, 100, 50);
        camera.CreatePickRay(50, 25, out _, out var direction);

        Assert.True(camera.IsOrtho);
        Assert.Equal(0.4f, camera.OrthoScale, 5);
        Assert.True(Vector3.Distance(new Vector3(0, 0, -1), direction) < 1e-5f);
    }

    [Fact]
    public void PerspectiveViewportUsesPerspectiveProjectionAndNormalizedDirection()
    {
        var viewport = CreateViewport() with
        {
            DirectionX = 1,
            DirectionY = 1,
            DirectionZ = 1,
            IsPerspective = true
        };

        var view = DxfViewportCamera.CreateView(viewport);
        var expectedDirection = Vector3.Normalize(new Vector3(1, 1, 1));
        var actualDirection = Vector3.Normalize(view.Eye - view.Target);
        var camera = new Camera();
        DxfViewportCamera.Configure(camera, viewport, 320, 200);

        Assert.False(camera.IsOrtho);
        Assert.True(Vector3.Distance(expectedDirection, actualDirection) < 1e-5f);
        Assert.InRange(camera.Fovy, 0.1f, 179f);
    }

    [Fact]
    public void ObliqueViewportCenterRayFollowsItsViewDirection()
    {
        var viewport = CreateViewport() with
        {
            DirectionX = 1,
            DirectionY = 2,
            DirectionZ = 3,
            IsPerspective = true
        };
        var camera = new Camera();
        DxfViewportCamera.Configure(camera, viewport, 240, 120);
        camera.CreatePickRay(120, 60, out _, out var direction);
        var expected = -Vector3.Normalize(new Vector3(1, 2, 3));

        Assert.True(Vector3.Distance(expected, direction) < 1e-5f, $"Expected {expected}, got {direction}");
    }

    [Fact]
    public void TwistedViewportPanAndZoomFollowTheCameraPlane()
    {
        var viewport = CreateViewport() with { TwistAngle = MathF.PI / 2 };
        var camera = new Camera();
        var controller = new CameraController(camera, adjustOrthographicDistance: false);
        DxfViewportCamera.Configure(camera, viewport, 100, 50);
        controller.SetInitCamera((Camera)camera.Clone());
        var cameraWorld = camera.LocalTransform.GetMatrix() * camera.ParentTransform.GetMatrix();
        var right = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitX, cameraWorld));
        var up = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, cameraWorld));
        var target = camera.ParentTransform.Translation;

        controller.OnMouseMiddleButtonDown(new System.Windows.Point(0, 0));
        controller.OnMouseMove(new System.Windows.Point(10, 10));
        controller.OnMouseMiddleButtonUp(new System.Windows.Point(10, 10));

        var expectedPan = right * (-10 * camera.OrthoScale) + up * (10 * camera.OrthoScale);
        Assert.True(Vector3.Distance(target + expectedPan, camera.ParentTransform.Translation) < 1e-5f);

        var targetAfterPan = camera.ParentTransform.Translation;
        var distanceBeforeZoom = camera.LocalTransform.Translation;
        controller.OnMouseWheel(120);
        Assert.Equal(targetAfterPan, camera.ParentTransform.Translation);
        Assert.Equal(distanceBeforeZoom, camera.LocalTransform.Translation);
    }

    [Fact]
    public void ScreenPixelMappingFlipsFramebufferOriginAndPreservesViewportLocalY()
    {
        var viewport = new System.Drawing.Rectangle(20, 10, 100, 50);

        Assert.True(DxfViewportCamera.TryMapScreenPixelToViewport(viewport, 200, 20, 140, out var topLeft));
        Assert.Equal(new Vector2(0, 0), topLeft);
        Assert.True(DxfViewportCamera.TryMapScreenPixelToViewport(viewport, 200, 119, 189, out var bottomRight));
        Assert.Equal(new Vector2(99, 49), bottomRight);
        Assert.False(DxfViewportCamera.TryMapScreenPixelToViewport(viewport, 200, 20, 190, out _));
    }

    private static DxfViewportData CreateViewport() => new(
        CenterX: 50,
        CenterY: 40,
        Width: 100,
        Height: 50,
        ViewCenterX: 2,
        ViewCenterY: 3,
        ViewHeight: 20,
        TargetX: 10,
        TargetY: 20,
        TargetZ: 30,
        DirectionX: 0,
        DirectionY: 0,
        DirectionZ: 1,
        TwistAngle: 0,
        LensLength: 50,
        IsPerspective: false,
        IsClipped: false,
        RenderMode: ACadSharp.RenderMode.Optimized2D,
        FrozenLayers: new HashSet<string>(StringComparer.OrdinalIgnoreCase));
}
