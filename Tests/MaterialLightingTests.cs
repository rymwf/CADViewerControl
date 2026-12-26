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
    public void PackUnorm4x8FloatUsesClampedNormalizedChannels()
    {
        Assert.Equal(0x004080FFu, Common.PackUnorm4x8(1f, 0.5f, 0.25f, 0f));
        Assert.Equal(0x000000FFu, Common.PackUnorm4x8(1.0001f, -0.25f, float.NaN, float.PositiveInfinity));
    }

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

    [Fact]
    public void ByBlockMaterialWithByLayerInsertResolvesInsertLayerMaterial()
    {
        var insertLayerMaterial = new CadMaterial("InsertLayerMat")
        {
            ChannelFlags = MaterialChannelFlags.UseDiffuse,
            DiffuseColorMethod = ColorMethod.Override,
            DiffuseColor = new CadColor(200, 40, 20),
            DiffuseColorFactor = 1.0,
        };
        var entityLayerMaterial = new CadMaterial("EntityLayerMat")
        {
            ChannelFlags = MaterialChannelFlags.UseDiffuse,
            DiffuseColorMethod = ColorMethod.Override,
            DiffuseColor = new CadColor(10, 20, 220),
            DiffuseColorFactor = 1.0,
        };

        var owner = CreateEntity();
        owner.Material = new CadMaterial("ByLayer");
        owner.Layer = new ACadSharp.Tables.Layer("InsertLayer") { Material = insertLayerMaterial };

        var (scene, _, geometry, entity) = CreateScene();
        entity.Material = new CadMaterial("ByBlock");
        entity.Layer = new ACadSharp.Tables.Layer("BlockEntityLayer") { Material = entityLayerMaterial };

        MaterialSceneBinder.Apply(scene, geometry, entity, owner, Path.GetTempPath(), []);

        Assert.True(geometry.RenderState.HasMaterial);
        Assert.Equal(200u, geometry.RenderState.MaterialColor & 0xFF);
        Assert.Equal(40u, (geometry.RenderState.MaterialColor >> 8) & 0xFF);
        Assert.Equal(20u, (geometry.RenderState.MaterialColor >> 16) & 0xFF);
        scene.Dispose();
    }

    [Fact]
    public void OpacityOnlyMaterialPreservesOpacityMapDimensionsAndAlpha()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"mat-opacity-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var opacityFile = Path.Combine(tempDir, "cutout.png");
            using (var bitmap = new System.Drawing.Bitmap(4, 4, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                for (var y = 0; y < 4; y++)
                for (var x = 0; x < 4; x++)
                {
                    var isOpaque = (x + y) % 2 == 0;
                    bitmap.SetPixel(x, y, isOpaque ? System.Drawing.Color.White : System.Drawing.Color.Black);
                }
                bitmap.Save(opacityFile, System.Drawing.Imaging.ImageFormat.Png);
            }

            var material = new CadMaterial("CutoutOnly")
            {
                ChannelFlags = MaterialChannelFlags.UseOpacity,
                OpacityMapSource = MapSource.UseImageFile,
                OpacityMapFileName = "cutout.png",
                OpacityMapBlendFactor = 1.0,
            };
            var (scene, _, geometry, entity) = CreateScene();
            entity.Material = material;

            MaterialSceneBinder.Apply(scene, geometry, entity, null, tempDir, []);

            Assert.True(geometry.RenderState.MaterialHasTransparency);
            Assert.True(geometry.RenderState.MaterialTextureIndex >= 0);
            var texture = scene.ImageTextures[geometry.RenderState.MaterialTextureIndex];
            Assert.Equal(4, texture.Width);
            Assert.Equal(4, texture.Height);
            Assert.Contains(Enumerable.Range(0, 16), i => texture.Pixels[i * 4 + 3] == 255);
            Assert.Contains(Enumerable.Range(0, 16), i => texture.Pixels[i * 4 + 3] == 0);
            scene.Dispose();
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void MaterialTextureCacheReusesSingleTextureAcrossCalls()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"mat-cache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var diffuseFile = Path.Combine(tempDir, "brick.png");
            using (var bitmap = new System.Drawing.Bitmap(2, 2, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                bitmap.SetPixel(0, 0, System.Drawing.Color.Red);
                bitmap.SetPixel(1, 0, System.Drawing.Color.Green);
                bitmap.SetPixel(0, 1, System.Drawing.Color.Blue);
                bitmap.SetPixel(1, 1, System.Drawing.Color.Yellow);
                bitmap.Save(diffuseFile, System.Drawing.Imaging.ImageFormat.Png);
            }

            var material = new CadMaterial("Brick")
            {
                ChannelFlags = MaterialChannelFlags.UseDiffuse,
                DiffuseMapSource = MapSource.UseImageFile,
                DiffuseMapFileName = "brick.png",
                DiffuseMapBlendFactor = 1.0,
            };
            var cache = new Dictionary<MaterialTextureCacheKey, int>();
            var (scene, layer, geometry1, entity1) = CreateScene();
            entity1.Material = material;
            var geometry2 = new SceneGeometry { firstInstance = 0 };
            layer.Drawables.Add(geometry2);
            var entity2 = CreateEntity();
            entity2.Material = material;

            MaterialSceneBinder.Apply(scene, geometry1, entity1, null, tempDir, [], cache);
            MaterialSceneBinder.Apply(scene, geometry2, entity2, null, tempDir, [], cache);

            Assert.Single(scene.ImageTextures);
            Assert.Equal(geometry1.RenderState.MaterialTextureIndex, geometry2.RenderState.MaterialTextureIndex);
            scene.Dispose();
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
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
