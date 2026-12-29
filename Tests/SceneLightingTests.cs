// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using CadViewer3D.Mathematics;
using CadViewer3D.Render;
using OpenTK.Mathematics;
using Xunit;

namespace CADViewerControl.Tests;

public sealed class SceneLightingTests
{
    [Theory]
    [InlineData(true, 1, 1)]
    [InlineData(true, 2, 2)]
    [InlineData(false, 2, 0)]
    public void DefaultLightingPacksViewportSwitchAndLightCount(bool enabled, int type, int expectedCount)
    {
        var lighting = new SceneLighting
        {
            DefaultLightingEnabled = enabled,
            UseTwoDefaultLights = type == 2,
        };

        var data = lighting.GetGpuData(Matrix4.Identity).ToArray();

        Assert.Equal(expectedCount, (int)data[1].X);
        Assert.Equal(expectedCount, (int)data[1].Y);
    }

    [Fact]
    public void DefaultDistantLightsFollowTheCameraTransform()
    {
        var lighting = new SceneLighting
        {
            DefaultLightingEnabled = true,
            UseTwoDefaultLights = true,
        };

        var initial = lighting.GetGpuData(Matrix4.Identity).ToArray();
        var rotated = lighting.GetGpuData(Matrix4.CreateRotationZ(MathHelper.PiOver2)).ToArray();

        Assert.Equal(-initial[2].Y, rotated[2].X, 4);
        Assert.Equal(initial[2].X, rotated[2].Y, 4);
        Assert.Equal(initial[2].Z, rotated[2].Z, 4);
        Assert.Equal(-initial[6].Y, rotated[6].X, 4);
        Assert.Equal(initial[6].X, rotated[6].Y, 4);
        Assert.Equal(initial[6].Z, rotated[6].Z, 4);
        Assert.Equal(1f, rotated[2].Xyz.Length, 5);
        Assert.Equal(1f, rotated[6].Xyz.Length, 5);
    }

    [Fact]
    public void TwoDefaultLightsMatchTheCalibratedAutoCadCameraSpaceDirections()
    {
        var lighting = new SceneLighting
        {
            DefaultLightingEnabled = true,
            UseTwoDefaultLights = true,
        };

        var data = lighting.GetGpuData(Matrix4.Identity).ToArray();

        Assert.Equal(0.2f, data[0].X, 5);
        Assert.Equal(1.0f, data[0].W, 5);
        Assert.Equal(-0.573462f, data[2].X, 4);
        Assert.Equal(0.491539f, data[2].Y, 4);
        Assert.Equal(0.655386f, data[2].Z, 4);
        Assert.Equal(0.58f, data[3].W, 5);
        Assert.Equal(0.870388f, data[6].X, 4);
        Assert.Equal(-0.348155f, data[6].Y, 4);
        Assert.Equal(0.348155f, data[6].Z, 4);
        Assert.Equal(0.35f, data[7].W, 5);
    }

    [Fact]
    public void SceneLightsRemainInWorldCoordinatesWhenDefaultLightsAreDisabled()
    {
        var expectedPosition = new Vec3(2f, 3f, 4f);
        var expectedDirection = new Vec3(1f, 0f, -2f).Normalized();
        var lighting = new SceneLighting
        {
            DefaultLightingEnabled = false,
        };
        lighting.Lights.Add(new SceneLight(
            SceneLightType.Spot,
            expectedPosition,
            expectedPosition + expectedDirection,
            Vec3.One,
            1f,
            SceneLightAttenuation.InverseSquare,
            true,
            1f,
            20f,
            0.25f,
            0.5f));

        var data = lighting.GetGpuData(Matrix4.CreateRotationZ(MathHelper.PiOver2)).ToArray();

        Assert.Equal(1, (int)data[1].X);
        Assert.Equal(0, (int)data[1].Y);
        Assert.Equal((float)SceneLightType.Spot, data[2].W);
        Assert.Equal(new Vector3(expectedPosition.X, expectedPosition.Y, expectedPosition.Z), data[2].Xyz);
        Assert.Equal(expectedDirection.X, data[3].X, 5);
        Assert.Equal(expectedDirection.Y, data[3].Y, 5);
        Assert.Equal(expectedDirection.Z, data[3].Z, 5);
        Assert.Equal(6f, data[4].W);
        Assert.Equal(20f, data[5].W);
    }
}
