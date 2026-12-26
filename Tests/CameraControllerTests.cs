// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Windows;
using CadViewer3D.Camera;
using OpenTK.Mathematics;
using Xunit;

namespace CADViewerControl.Tests;

public sealed class CameraControllerTests
{
    [Fact]
    public void MiddleDragPansOrthographicViewAndLeftDragDoesNot()
    {
        var camera = new Camera { IsOrtho = true };
        var controller = new CameraController(camera);

        controller.OnMouseLeftButtonDown(new Point(0, 0));
        controller.OnMouseMove(new Point(10, 10));
        controller.OnMouseLeftButtonUp(new Point(10, 10));

        Assert.Equal(Vector3.Zero, camera.ParentTransform.Translation);

        controller.OnMouseMiddleButtonDown(new Point(0, 0));
        controller.OnMouseMove(new Point(10, 10));
        controller.OnMouseMiddleButtonUp(new Point(10, 10));

        Assert.Equal(new Vector3(-10f, 10f, 0f), camera.ParentTransform.Translation);
    }

    [Fact]
    public void MiddleDragPansPerspectiveView()
    {
        var camera = new Camera { IsOrtho = false };
        var controller = new CameraController(camera);
        controller.ToggleProjection();

        controller.OnMouseMiddleButtonDown(new Point(0, 0));
        controller.OnMouseMove(new Point(10, 10));
        controller.OnMouseMiddleButtonUp(new Point(10, 10));

        Assert.True(camera.ParentTransform.Translation.X < 0f);
        Assert.True(camera.ParentTransform.Translation.Y > 0f);
        Assert.Equal(0f, camera.LocalTransform.Translation.X);
        Assert.Equal(0f, camera.LocalTransform.Translation.Y);
        var expectedDistance = CameraFitter.ComputeEquivalentDistance(camera.Height, camera.OrthoScale, camera.Fovy);
        Assert.Equal(expectedDistance, camera.LocalTransform.Translation.Z, 3);
    }

    [Fact]
    public void NavigationCompassRotatesOrthographicViewWithoutChangingProjectionOrTarget()
    {
        var camera = new Camera { IsOrtho = true };
        camera.ParentTransform.Translation = new Vector3(12f, -4f, 7f);
        var controller = new CameraController(camera);

        controller.RotateFromNavigationCompass(10f, 20f);

        Assert.True(camera.IsOrtho);
        Assert.Equal(new Vector3(12f, -4f, 7f), camera.ParentTransform.Translation);
        Assert.NotEqual(Quaternion.Identity, camera.ParentTransform.Rotation);
    }
}
