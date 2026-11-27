// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using CadViewer3D.Render;
using Xunit;

namespace CADViewerControl.Tests;

public sealed class NavigationCompassLayoutTests
{
    [Fact]
    public void PlacesNinetySixDipCompassAtTopRight()
    {
        Assert.True(NavigationCompassLayout.TryCreate(800, 600, 1f, 1f, out var bounds));

        Assert.Equal(692, bounds.X);
        Assert.Equal(12, bounds.Top);
        Assert.Equal(96, bounds.Width);
        Assert.Equal(96, bounds.Height);
        Assert.Equal(12, 800 - bounds.X - bounds.Width);
        Assert.Equal(492, bounds.Bottom(600));
        Assert.True(bounds.Contains(692, 12));
        Assert.False(bounds.Contains(788, 108));
    }

    [Fact]
    public void KeepsDipSizeAndMarginsAtHighDpi()
    {
        Assert.True(NavigationCompassLayout.TryCreate(1200, 900, 1.5f, 1.5f, out var bounds));

        Assert.Equal(1038, bounds.X);
        Assert.Equal(18, bounds.Top);
        Assert.Equal(144, bounds.Width);
        Assert.Equal(144, bounds.Height);
        Assert.Equal(18, 1200 - bounds.X - bounds.Width);
        Assert.Equal(738, bounds.Bottom(900));
    }

    [Theory]
    [InlineData(65, 65, 1f, 1f)]
    [InlineData(120, 120, 2f, 2f)]
    [InlineData(0, 600, 1f, 1f)]
    public void HidesWhenTheViewportCannotFitTheMinimumWidget(
        int widthPixels,
        int heightPixels,
        float dpiScaleX,
        float dpiScaleY)
    {
        Assert.False(NavigationCompassLayout.TryCreate(
            widthPixels, heightPixels, dpiScaleX, dpiScaleY, out _));
    }
}
