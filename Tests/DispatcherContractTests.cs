// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using Xunit;
using ViewerControl = CadViewer3D.CADViewerControl;

namespace CADViewerControl.Tests;

public sealed class DispatcherContractTests
{
    [Fact]
    public void SceneApisRejectCallsFromOutsideTheOwningDispatcher()
    {
        using var ready = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        ViewerControl? viewer = null;
        Exception? constructionError = null;
        var ownerThread = new Thread(() =>
        {
            try
            {
                viewer = new ViewerControl();
                ready.Set();
                release.Wait();
            }
            catch (Exception exception)
            {
                constructionError = exception;
                ready.Set();
            }
        });
        ownerThread.SetApartmentState(ApartmentState.STA);
        ownerThread.Start();

        try
        {
            Assert.True(ready.Wait(TimeSpan.FromSeconds(5)), "The WPF control did not initialize on its owner thread.");
            Assert.Null(constructionError);
            Assert.NotNull(viewer);
            Assert.Throws<InvalidOperationException>(() => viewer!.GetLayerCount());
            Assert.Throws<InvalidOperationException>(() => viewer!.InitialCameraMode = CadViewer3D.InitialCameraMode.DxfActiveViewportOrFit);
            Assert.Throws<InvalidOperationException>(() => viewer!.MaxHatchPatternSegments = 50_000);
        }
        finally
        {
            release.Set();
            Assert.True(ownerThread.Join(TimeSpan.FromSeconds(5)), "The WPF owner thread did not exit.");
        }
    }
}
