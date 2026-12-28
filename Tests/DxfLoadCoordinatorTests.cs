// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using CadViewer3D.Load;
using Xunit;

namespace CADViewerControl.Tests;

public sealed class DxfLoadCoordinatorTests
{
    [Fact]
    public void BeginningNewLoadCancelsAndSupersedesThePreviousRequest()
    {
        using var coordinator = new DxfLoadCoordinator();
        var first = coordinator.Begin(CancellationToken.None);
        var second = coordinator.Begin(CancellationToken.None);

        Assert.True(first.Token.IsCancellationRequested);
        Assert.False(coordinator.IsCurrent(first));
        Assert.True(coordinator.IsCurrent(second));
    }

    [Fact]
    public void CompletingOldRequestDoesNotReleaseTheCurrentRequest()
    {
        using var coordinator = new DxfLoadCoordinator();
        var first = coordinator.Begin(CancellationToken.None);
        var second = coordinator.Begin(CancellationToken.None);

        coordinator.Complete(first);

        Assert.True(coordinator.IsCurrent(second));
        Assert.False(second.Token.IsCancellationRequested);
    }

    [Fact]
    public void CompletedLoadRemainsCurrentForNotificationButRejectsQueuedProgress()
    {
        using var coordinator = new DxfLoadCoordinator();
        var first = coordinator.Begin(CancellationToken.None);
        Assert.True(coordinator.CanCommit(first));
        coordinator.Complete(first);

        Assert.True(coordinator.IsCurrent(first));
        Assert.False(coordinator.CanCommit(first));

        var next = coordinator.Begin(CancellationToken.None);
        Assert.False(coordinator.CanCommit(first));
        Assert.True(coordinator.CanCommit(next));
    }

    [Fact]
    public void ExternalCancellationPreventsCommitWithoutTreatingRequestAsSuperseded()
    {
        using var coordinator = new DxfLoadCoordinator();
        using var cancellation = new CancellationTokenSource();
        var request = coordinator.Begin(cancellation.Token);

        cancellation.Cancel();

        Assert.True(coordinator.IsCurrent(request));
        Assert.False(coordinator.CanCommit(request));
    }

    [Fact]
    public void DisposingCoordinatorCancelsCurrentRequestAndRejectsNewLoads()
    {
        var coordinator = new DxfLoadCoordinator();
        var request = coordinator.Begin(CancellationToken.None);

        coordinator.Dispose();

        Assert.True(request.Token.IsCancellationRequested);
        Assert.False(coordinator.IsCurrent(request));
        Assert.Throws<ObjectDisposedException>(() => coordinator.Begin(CancellationToken.None));
    }
}
