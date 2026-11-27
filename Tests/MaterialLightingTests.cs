// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using ACadSharp.Objects;
using CadViewer3D.Load;
using CadViewer3D.Mathematics;
using CadViewer3D.Scene;
using System.IO;
using Xunit;
using CadMaterial = ACadSharp.Objects.Material;
using CadColor = ACadSharp.Color;

namespace CADViewerControl.Tests;

public sealed class MaterialLightingTests
{
    [Fact]
    public void ExplicitSpecularColorAndGlossReachSceneBatchState()
    {
        var material = new CadMaterial("CoatedSurface")
        {
            ChannelFlags = MaterialChannelFlags.UseDiffuse | MaterialChannelFlags.UseSpecular,
            DiffuseColorMethod = ColorMethod.Override,
            DiffuseColor = new CadColor(180, 150, 120),
            SpecularColorMethod = ColorMethod.Override,
            SpecularColor = new CadColor(200, 80, 40),
            SpecularColorFactor = 0.5,
            SpecularGlossFactor = 0.75,
        };
        var (scene, layer, geometry, entity) = CreateScene();
        entity.Material = material;

        MaterialSceneBinder.Apply(scene, geometry, entity, null, Path.GetTempPath(), []);

        Assert.Equal(100u, geometry.RenderState.MaterialSpecularColor & 0xFF);
        Assert.Equal(40u, (geometry.RenderState.MaterialSpecularColor >> 8) & 0xFF);
        Assert.Equal(20u, (geometry.RenderState.MaterialSpecularColor >> 16) & 0xFF);
        Assert.Equal(0.75f, geometry.RenderState.MaterialGloss, 5);
        var key = geometry.RenderState.CreateBatchKey(layer);
        Assert.Equal(geometry.RenderState.MaterialSpecularColor, key.MaterialSpecularColor);
        Assert.Equal(0.75f, key.MaterialGloss, 5);

        var cloned = geometry.RenderState.Clone();
        Assert.Equal(geometry.RenderState.MaterialSpecularColor, cloned.MaterialSpecularColor);
        Assert.Equal(geometry.RenderState.MaterialGloss, cloned.MaterialGloss);
        scene.Dispose();
    }

    [Fact]
    public void ByBlockMaterialUsesTheNearestInsertMaterialSpecularValues()
    {
        var owner = CreateEntity();
        owner.Material = new CadMaterial("InsertPaint")
        {
            ChannelFlags = MaterialChannelFlags.UseDiffuse | MaterialChannelFlags.UseSpecular,
            SpecularColorMethod = ColorMethod.Override,
            SpecularColor = new CadColor(90, 60, 30),
            SpecularColorFactor = 1,
            SpecularGlossFactor = 0.4,
        };
        var (scene, _, geometry, entity) = CreateScene();
        entity.Material = new CadMaterial("ByBlock");

        MaterialSceneBinder.Apply(scene, geometry, entity, owner, Path.GetTempPath(), []);

        Assert.Equal(90u, geometry.RenderState.MaterialSpecularColor & 0xFF);
        Assert.Equal(60u, (geometry.RenderState.MaterialSpecularColor >> 8) & 0xFF);
        Assert.Equal(30u, (geometry.RenderState.MaterialSpecularColor >> 16) & 0xFF);
        Assert.Equal(0.4f, geometry.RenderState.MaterialGloss, 5);
        scene.Dispose();
    }

    private static (Scene Scene, Layer Layer, SceneGeometry Geometry, ACadSharp.Entities.Mesh Entity) CreateScene()
    {
        var scene = new Scene();
        var layer = new Layer("0");
        scene.Layers.Add(layer);
        scene.InstanceAttributes.Add(new InstanceAttribute { Color = Common.PackUnorm4x8(255, 255, 255, 255) });
        var geometry = new SceneGeometry { firstInstance = 0 };
        layer.Drawables.Add(geometry);
        return (scene, layer, geometry, CreateEntity());
    }

    private static ACadSharp.Entities.Mesh CreateEntity() => new();
}
