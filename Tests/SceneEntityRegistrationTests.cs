// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using CadViewer3D.Scene;
using Xunit;

namespace CADViewerControl.Tests;

public sealed class SceneEntityRegistrationTests
{
    [Fact]
    public void RegistrationReusesLowestFreeIdsAcrossLayerRemovalAndReset()
    {
        using var scene = new Scene();
        var removed = new Layer("removed");
        var kept = new Layer("kept");
        scene.Layers.AddRange([removed, kept]);
        Assert.Equal(0, scene.RegisterSceneEntity("A", "LINE", kept.Name));
        Assert.Equal(1, scene.RegisterSceneEntity("B", "LINE", removed.Name));
        Assert.Equal(2, scene.RegisterSceneEntity("C", "LINE", kept.Name));
        Assert.Equal(3, scene.RegisterSceneEntity(null, "LINE", removed.Name));
        Assert.Equal(4, scene.RegisterSceneEntity("E", "LINE", kept.Name));

        Assert.True(scene.RemoveLayer(removed));
        Assert.False(scene.TryGetSceneEntityId("B", out _));
        Assert.Equal(1, scene.RegisterSceneEntity("F"));
        Assert.Equal(3, scene.RegisterSceneEntity("10"));
        Assert.Equal(5, scene.RegisterSceneEntity("11"));
        Assert.True(scene.TryGetSceneEntityId("c", out var keptId));
        Assert.Equal(2, keptId);
        Assert.Equal("F", scene.EntityMappings[1].Handle);

        scene.Reset();
        Assert.Empty(scene.EntityMappings);
        Assert.False(scene.TryGetSceneEntityId("F", out _));
        Assert.Equal(0, scene.RegisterSceneEntity("F"));
    }
}
