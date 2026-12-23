// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Windows.Media;
using OpenTK.Mathematics;
using CadViewer3D.Camera;
using CadViewer3D.Render;
using Xunit;

namespace CADViewerControl.Tests;

public sealed class GridScaleTests
{
    [Theory]
    [InlineData(0.1f, 1f, 5f)]
    [InlineData(1f, 10f, 50f)]
    [InlineData(10f, 100f, 500f)]
    [InlineData(0.2f, 2f, 10f)]
    public void UsesCadFriendlyOneTwoFiveSteps(float worldUnitsPerPixel, float minor, float major)
    {
        var scale = GridScale.FromWorldUnitsPerPixel(worldUnitsPerPixel);

        Assert.Equal(minor, scale.MinorStep);
        Assert.Equal(major, scale.MajorStep);
    }

    [Fact]
    public void InvalidScaleFallsBackToFiniteDefaults()
    {
        var scale = GridScale.FromWorldUnitsPerPixel(float.NaN);

        Assert.Equal(10f, scale.MinorStep);
        Assert.Equal(50f, scale.MajorStep);
    }

    [Fact]
    public void PaletteSwitchesForLightAndDarkViewports()
    {
        var dark = GridPalette.ForBackground(Color.FromRgb(33, 40, 48));
        var light = GridPalette.ForBackground(Color.FromRgb(245, 245, 245));

        Assert.True(dark.Minor.X > light.Minor.X);
        Assert.True(light.Major.X < dark.Major.X);
    }

    [Fact]
    public void OrthographicGridSpacingTracksZoomButNotPan()
    {
        var camera = new Camera { IsOrtho = true, OrthoScale = 0.1f };
        var close = GridScale.ForCamera(camera);

        camera.OrthoScale = 1f;
        camera.ParentTransform.Translation = new Vector3(250f, -120f, 0f);
        var zoomedOut = GridScale.ForCamera(camera);

        Assert.True(zoomedOut.MinorStep > close.MinorStep);
        Assert.Equal(zoomedOut.MinorStep * GridScale.MajorSubdivisions, zoomedOut.MajorStep);
    }

    [Fact]
    public void FixedGridSpacingUsesViewportGridUnits()
    {
        var camera = new Camera { IsOrtho = true, OrthoScale = 1f };
        var scale = GridScale.ForCamera(camera, 10f, 10f, 5, adaptive: false);

        Assert.Equal(10f, scale.MinorStep);
        Assert.Equal(50f, scale.MajorStep);
    }

    [Fact]
    public void PerspectiveGridSpacingTracksDistanceToTheWcsPlane()
    {
        var camera = new Camera { Height = 400, IsOrtho = false, Fovy = 60f };
        camera.LocalTransform.Translation = new Vector3(0f, 0f, 100f);
        var near = GridScale.ForCamera(camera);

        camera.LocalTransform.Translation = new Vector3(0f, 0f, 200f);
        var far = GridScale.ForCamera(camera);

        Assert.True(far.MinorStep > near.MinorStep);
    }
}
