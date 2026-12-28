// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using CadViewer3D.Mathematics;
using CadViewer3D.Render;
using CadViewer3D.Render.VisualStyles;
using CadViewer3D.Scene;
using System.Runtime.CompilerServices;
using Xunit;

namespace CADViewerControl.Tests;

public sealed class SpatialIndexTests
{
    [Fact]
    public void MovingViewKeepsGlobalBatchOrderWithoutPerComparisonAllocations()
    {
        var layers = new[] { new Layer("front"), new Layer("back") };
        for (var i = 0; i < 1024; i++)
        {
            var layer = layers[i % 2];
            layer.Drawables.Add(MeshAt(layer, i, i, 2, textureIndex: i % 3));
        }
        var index = SceneSpatialIndex.Build(layers, maxGeometryPerChunk: 1);
        var visible = new List<ChunkDrawBatch>();
        var full = Frustum(-1, 1025);
        var partial = Frustum(31.5f, 993.5f);
        var zoom = Frustum(32.5f, 60.5f);
        var expected = index.Chunks.SelectMany(c => c.Batches).OrderBy(b => b.LayerOrder)
            .ThenBy(b => b.Key.RenderKey.TextureIndex).ThenBy(b => b.Chunk.Id).ToArray();
        Collect(full);
        Assert.Equal(expected, visible);
        Collect(zoom);
        Assert.Equal(expected.Where(b => b.Chunk.Id >= 33 && b.Chunk.Id <= 60), visible);
        Collect(partial);
        Assert.Equal(expected.Where(b => b.Chunk.Id >= 32 && b.Chunk.Id <= 993), visible);

        for (var i = 0; i < 8; i++) Collect(i % 2 == 0 ? zoom : full);
        var start = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 32; i++) Collect(i % 2 == 0 ? zoom : partial);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.True(allocated <= 32 * 128, $"Moving views allocated {allocated} bytes over 32 collections.");

        layers[0].Frozen = true;
        index.RebuildDrawBatches(layers);
        Collect(full);
        Assert.Equal(expected.Where(b => b.LayerOrder == 1).Select(b => b.Chunk.Id), visible.Select(b => b.Chunk.Id));
        Assert.All(visible, batch => Assert.Contains(batch, batch.Chunk.Batches));

        void Collect(ViewFrustum frustum) => index.CollectVisibleBatches(frustum, layers, visible, out _, out _, out _);
        static ViewFrustum Frustum(float left, float right) => new(OpenTkAdapter.FromOpenTk(
            Matrix4.CreateOrthographicOffCenter(left, right, -1, 1, -1, 1)));
    }

    [Theory]
    [InlineData(17, 64, 1000, false)] // Unsplit root preserves input order.
    [InlineData(257, 11, 1000, true)] // Ties use geometry IDs, including sparse IDs.
    [InlineData(513, 16, 43, false)]  // Mixed axes and element-limited leaves.
    public void MedianPartitionMatchesFullSortForEveryLeaf(int count, int maxMeshes, int maxElements, bool coincident)
    {
        var layer = new Layer("model");
        var random = new Random(173);
        for (var i = 0; i < count; i++)
        {
            var center = coincident ? Vec3.Zero : new Vec3(random.Next(13), random.Next(29), random.Next(7));
            var mesh = MeshAt(layer, 3 * (count - i), 0, 2 + i % 5, center - Vec3.One, center + Vec3.One);
            mesh.vertexOffset = i * 10;
            if (i % 7 == 0)
                mesh.indexCount = 12;
            layer.Drawables.Add(mesh);
        }

        var expected = new List<int[]>();
        Split(layer.Drawables.ToArray());
        var index = SceneSpatialIndex.Build([layer], maxMeshes, maxElements);
        Assert.Equal(expected.Count, index.Chunks.Count);
        for (var i = 0; i < expected.Count; i++)
            Assert.Equal(expected[i], index.Chunks[i].GeometryIds);

        void Split(SceneGeometry[] meshes)
        {
            if (meshes.Length == 1 || meshes.Length <= maxMeshes &&
                meshes.Sum(m => m.indexCount > 0 ? m.indexCount : m.vertexCount) <= maxElements)
            {
                expected.Add(meshes.Select(m => m.Id).ToArray());
                return;
            }
            var bounds = new AABB();
            foreach (var mesh in meshes)
                bounds.Merge(mesh.AABB);
            var size = bounds.Size();
            var axis = size.X >= size.Y && size.X >= size.Z ? Vec3.UnitX : size.Y >= size.Z ? Vec3.UnitY : Vec3.UnitZ;
            var sorted = meshes.OrderBy(m => Vec3.Dot(m.AABB.Center(), axis)).ThenBy(m => m.Id).ToArray();
            Split(sorted[..(meshes.Length / 2)]);
            Split(sorted[(meshes.Length / 2)..]);
        }
    }

    [Fact]
    public void SpatialSplitKeepsEveryGeometryExactlyOnceAndHonorsLeafGeometryLimit()
    {
        var layer = new Layer("wide-layer");
        for (var i = 0; i < 9; i++)
            layer.Drawables.Add(MeshAt(layer, i, i * 100, 2));

        var index = SceneSpatialIndex.Build([layer], maxGeometryPerChunk: 2, maxElementsPerChunk: 100);

        Assert.Equal(5, index.Chunks.Count);
        Assert.All(index.Chunks, chunk => Assert.InRange(chunk.GeometryCount, 1, 2));
        Assert.Equal(
            Enumerable.Range(0, 9),
            index.Chunks.SelectMany(chunk => chunk.GeometryIds).OrderBy(id => id));
        var geometryById = layer.Drawables.ToDictionary(geometry => geometry.Id);
        foreach (var chunk in index.Chunks)
        {
            var members = chunk.GeometryIds.Select(id => geometryById[id]).ToArray();
            Assert.Equal(members.Min(geometry => geometry.AABB.Min.X), chunk.Bounds.Min.X);
            Assert.Equal(members.Max(geometry => geometry.AABB.Max.X), chunk.Bounds.Max.X);
        }
    }

    [Fact]
    public void SingleOversizedMeshRemainsInAnExclusiveLeaf()
    {
        var layer = new Layer("large-entity");
        layer.Drawables.Add(MeshAt(layer, 0, 0, 40000));

        var index = SceneSpatialIndex.Build([layer], maxGeometryPerChunk: 64, maxElementsPerChunk: 32768);

        var chunk = Assert.Single(index.Chunks);
        Assert.Equal(new[] { 0 }, chunk.GeometryIds);
    }

    [Fact]
    public void SpatialSplitAlsoHonorsDrawElementLimit()
    {
        var layer = new Layer("element-limited");
        for (var i = 0; i < 4; i++)
            layer.Drawables.Add(MeshAt(layer, i, i * 10, 6));

        var index = SceneSpatialIndex.Build([layer], maxGeometryPerChunk: 64, maxElementsPerChunk: 10);

        Assert.All(index.Chunks, chunk =>
        {
            var drawElementCount = chunk.GeometryIds.Sum(id => (int)layer.Drawables.Single(geometry => geometry.Id == id).vertexCount);
            Assert.InRange(drawElementCount, 1, 10);
        });
        Assert.Equal(4, index.Chunks.Count);
    }

    [Fact]
    public void OrthographicFrustumRejectsDistantChunksAndKeepsBoundaryIntersections()
    {
        var layer = new Layer("drawing");
        layer.Drawables.Add(MeshAt(layer, 0, 0, 2));
        layer.Drawables.Add(MeshAt(layer, 1, 9.9f, 2));
        layer.Drawables.Add(MeshAt(layer, 2, 30, 2));
        layer.Drawables.Add(MeshAt(layer, 3, 40, 2));
        layer.Drawables.Add(MeshAt(layer, 4, 50, 2));
        var index = SceneSpatialIndex.Build([layer], maxGeometryPerChunk: 1);
        var visible = new List<ChunkDrawBatch>();
        var frustum = new ViewFrustum(OpenTkAdapter.FromOpenTk(Matrix4.CreateOrthographicOffCenter(-10, 10, -10, 10, -10, 10)));

        index.CollectVisibleBatches(frustum, [layer], visible, out var visited, out var chunkCount, out var meshCount);

        Assert.True(frustum.IsValid);
        Assert.Equal(2, visible.Sum(batch => batch.CommandCount));
        Assert.Equal(2, chunkCount);
        Assert.Equal(2, meshCount);
        Assert.True(visited < 9);
    }

    [Fact]
    public void PerspectiveFrustumUsesCurrentCameraDirectionAndDepthRange()
    {
        var layer = new Layer("perspective");
        layer.Drawables.Add(MeshAt(layer, 0, 0, 2, new Vec3(-0.5f, -0.5f, -5), new Vec3(0.5f, 0.5f, -4)));
        layer.Drawables.Add(MeshAt(layer, 1, 0, 2, new Vec3(8, -0.5f, -5), new Vec3(9, 0.5f, -4)));
        layer.Drawables.Add(MeshAt(layer, 2, 0, 2, new Vec3(-0.5f, -0.5f, -0.5f), new Vec3(0.5f, 0.5f, -0.25f)));
        layer.Drawables.Add(MeshAt(layer, 3, 0, 2, new Vec3(-0.5f, -0.5f, -12), new Vec3(0.5f, 0.5f, -11)));
        var index = SceneSpatialIndex.Build([layer], maxGeometryPerChunk: 1);
        var visible = new List<ChunkDrawBatch>();
        var perspective = Matrix4.CreatePerspectiveFieldOfView(MathHelper.PiOver2, 1, 1, 10);
        var frustum = new ViewFrustum(OpenTkAdapter.FromOpenTk(Matrix4.LookAt(Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY) * perspective));

        index.CollectVisibleBatches(frustum, [layer], visible, out _, out _, out var meshCount);

        Assert.True(frustum.IsValid);
        Assert.Equal(1, meshCount);
        Assert.Equal(0, visible[0].Chunk.GeometryIds.Single());
    }

    [Fact]
    public void RotatedCameraFrustumFollowsViewProjectionMatrix()
    {
        var layer = new Layer("rotated-camera");
        layer.Drawables.Add(MeshAt(layer, 0, 0, 2, new Vec3(4, -0.5f, -0.5f), new Vec3(5, 0.5f, 0.5f)));
        layer.Drawables.Add(MeshAt(layer, 1, 0, 2, new Vec3(-5, -0.5f, -0.5f), new Vec3(-4, 0.5f, 0.5f)));
        var index = SceneSpatialIndex.Build([layer], maxGeometryPerChunk: 1);
        var visible = new List<ChunkDrawBatch>();
        var view = Matrix4.LookAt(Vector3.Zero, Vector3.UnitX, Vector3.UnitY);
        var projection = Matrix4.CreatePerspectiveFieldOfView(MathHelper.PiOver2, 1, 1, 10);
        var frustum = new ViewFrustum(OpenTkAdapter.FromOpenTk(view * projection));

        index.CollectVisibleBatches(frustum, [layer], visible, out _, out _, out var meshCount);

        Assert.True(frustum.IsValid);
        Assert.Equal(1, meshCount);
        Assert.Equal(0, visible[0].Chunk.GeometryIds.Single());
    }

    [Fact]
    public void InvalidFrustumAndInvalidMeshBoundsAreConservativelyVisible()
    {
        var layer = new Layer("fallback");
        layer.Drawables.Add(MeshAt(layer, 0, 0, 2));
        layer.Drawables.Add(new SceneGeometry { Id = 1, vertexCount = 2 });
        var index = SceneSpatialIndex.Build([layer], maxGeometryPerChunk: 1);
        var visible = new List<ChunkDrawBatch>();

        index.CollectVisibleBatches(new ViewFrustum(OpenTkAdapter.FromOpenTk(Matrix4.Zero)), [layer], visible, out _, out var chunks, out var meshes);

        Assert.Equal(2, chunks);
        Assert.Equal(2, meshes);
    }

    [Fact]
    public void LayerVisibilityFiltersSubbatchesWithoutChangingSpatialChunks()
    {
        var visibleLayer = new Layer("visible");
        var hiddenLayer = new Layer("hidden");
        visibleLayer.Drawables.Add(MeshAt(visibleLayer, 0, 0, 2));
        hiddenLayer.Drawables.Add(MeshAt(hiddenLayer, 1, 1, 2));
        var index = SceneSpatialIndex.Build([visibleLayer, hiddenLayer]);
        var chunksBeforeToggle = index.Chunks.Count;
        var visible = new List<ChunkDrawBatch>();
        var frustum = new ViewFrustum(OpenTkAdapter.FromOpenTk(Matrix4.CreateOrthographicOffCenter(-10, 10, -10, 10, -10, 10)));

        index.CollectVisibleBatches(frustum, [visibleLayer, hiddenLayer], visible, out _, out _, out var allMeshes);
        Assert.Equal(2, allMeshes);

        hiddenLayer.Enable = false;
        index.CollectVisibleBatches(frustum, [visibleLayer, hiddenLayer], visible, out _, out _, out var visibleMeshes);

        Assert.Equal(1, visibleMeshes);
        Assert.Same(visibleLayer, Assert.Single(visible).Layer);
        Assert.Equal(chunksBeforeToggle, index.Chunks.Count);
    }

    [Fact]
    public void MeshVisibilityRebuildOmitsHiddenMeshesWithoutChangingSpatialChunks()
    {
        var layer = new Layer("entities");
        layer.Drawables.Add(MeshAt(layer, 0, 0, 2));
        layer.Drawables.Add(MeshAt(layer, 1, 1, 2));
        var index = SceneSpatialIndex.Build([layer], maxGeometryPerChunk: 64);
        var chunksBefore = index.Chunks.Count;
        var visible = new List<ChunkDrawBatch>();
        var frustum = new ViewFrustum(OpenTkAdapter.FromOpenTk(Matrix4.CreateOrthographicOffCenter(-10, 10, -10, 10, -10, 10)));

        index.CollectVisibleBatches(frustum, [layer], visible, out _, out _, out var beforeHide);
        Assert.Equal(2, beforeHide);
        Assert.Equal(2, Assert.Single(index.Chunks).Batches.Sum(batch => batch.CommandCount));

        var entity = new SceneEntity(0, "A");
        layer.Drawables[0].EntityRanges.Add(new EntityGeometryRange(entity, 0, 2, 0, 0));
        layer.Drawables[1].EntityRanges.Add(new EntityGeometryRange(new SceneEntity(1, "B"), 0, 2, 0, 0));
        entity.Visible = false;
        index.RebuildDrawBatches([layer]);

        Assert.Equal(chunksBefore, index.Chunks.Count);
        Assert.Equal(1, Assert.Single(index.Chunks).Batches.Sum(batch => batch.CommandCount));

        index.CollectVisibleBatches(frustum, [layer], visible, out _, out _, out var afterHide);
        Assert.Equal(1, afterHide);

        entity.Visible = true;
        index.RebuildDrawBatches([layer]);
        index.CollectVisibleBatches(frustum, [layer], visible, out _, out _, out var afterShow);
        Assert.Equal(2, afterShow);
    }

    [Fact]
    public void AChunkKeepsSeparateLayerAndMaterialSubbatches()
    {
        var layerA = new Layer("A");
        var layerB = new Layer("B");
        layerA.Drawables.Add(MeshAt(layerA, 0, 0, 2));
        layerA.Drawables.Add(MeshAt(layerA, 1, 1, 2, textureIndex: 3));
        layerB.Drawables.Add(MeshAt(layerB, 2, 2, 2, textureIndex: 7));

        var index = SceneSpatialIndex.Build([layerA, layerB], maxGeometryPerChunk: 64);

        var chunk = Assert.Single(index.Chunks);
        Assert.Equal(3, chunk.GeometryCount);
        Assert.Equal(3, chunk.Batches.Count);
        Assert.Contains(chunk.Batches, batch => ReferenceEquals(batch.Layer, layerA) && batch.CommandCount == 1 && batch.Key.RenderKey.TextureIndex == -1);
        Assert.Contains(chunk.Batches, batch => ReferenceEquals(batch.Layer, layerA) && batch.CommandCount == 1 && batch.Key.RenderKey.TextureIndex == 3);
        Assert.Contains(chunk.Batches, batch => ReferenceEquals(batch.Layer, layerB) && batch.Key.RenderKey.TextureIndex == 7);
    }

    [Fact]
    public void PointStyleFlagKeepsPointBatchesSeparate()
    {
        var layer = new Layer("points");
        var styled = MeshAt(layer, 0, 0, 1);
        styled.primitiveType = CadViewer3D.Scene.GeometryPrimitive.Points;
        styled.RenderState.PointMarkerStyle = PointMarkerStyle.AutoCad;
        var ordinary = MeshAt(layer, 1, 1, 1);
        ordinary.primitiveType = CadViewer3D.Scene.GeometryPrimitive.Points;
        layer.Drawables.Add(styled);
        layer.Drawables.Add(ordinary);

        var index = SceneSpatialIndex.Build([layer]);

        var chunk = Assert.Single(index.Chunks);
        var pointBatches = chunk.Batches.Where(batch => batch.Key.PrimitiveType == GeometryPrimitive.Points).ToArray();
        Assert.Equal(2, pointBatches.Length);
        Assert.Contains(pointBatches, batch => batch.Key.RenderKey.PointMarkerStyle == PointMarkerStyle.AutoCad);
        Assert.Contains(pointBatches, batch => batch.Key.RenderKey.PointMarkerStyle == PointMarkerStyle.Native);
    }

    [Fact]
    public void ArrayAndIndexedCommandsUseNonOverlappingRangesInTheChunkBuffer()
    {
        var layer = new Layer("mixed-topology");
        layer.Drawables.Add(MeshAt(layer, 0, 0, 2));
        layer.Drawables.Add(MeshAt(layer, 1, 0, 3));
        layer.Drawables[1].indexCount = 3;
        layer.Drawables[1].firstIndex = 6;
        var index = SceneSpatialIndex.Build([layer]);

        var chunk = Assert.Single(index.Chunks);
        var arrayBatch = Assert.Single(chunk.Batches, batch => !batch.Key.UsesIndices);
        var elementBatch = Assert.Single(chunk.Batches, batch => batch.Key.UsesIndices);

        Assert.Equal(0, arrayBatch.CommandOffsetBytes);
        Assert.Equal(Unsafe.SizeOf<ChunkDrawArraysCommand>(), elementBatch.CommandOffsetBytes);
    }

    [Fact]
    public void OrderedPlanarCollectCachesUnchangedFrustumCullsZoomedViewAndTracksLayerVisibility()
    {
        const int gridSize = 20;
        const int totalCount = gridSize * gridSize;
        var layerA = new Layer("ordered-a");
        var layerB = new Layer("ordered-b");
        var expectedZoomedAll = new List<uint>();
        var expectedZoomedLayerA = new List<uint>();

        var id = 0;
        for (var y = 0; y < gridSize; y++)
        {
            for (var x = 0; x < gridSize; x++)
            {
                var layer = (x + y) % 2 == 0 ? layerA : layerB;
                var drawOrder = totalCount - 1 - id;
                var cx = x * 10f;
                var cy = y * 10f;
                var bounds = new AABB
                {
                    Min = new Vec3(cx - 0.1f, cy - 0.1f, 0f),
                    Max = new Vec3(cx + 0.1f, cy + 0.1f, 0f)
                };
                var entity = new SceneEntity(id, id.ToString());
                var geometry = new SceneGeometry
                {
                    Id = id,
                    vertexCount = 2,
                    vertexOffset = drawOrder * 2,
                    AABB = bounds
                };
                geometry.EntityRanges.Add(new EntityGeometryRange(
                    entity,
                    firstVertex: 0,
                    vertexCount: 2,
                    firstIndex: 0,
                    indexCount: 0,
                    bounds: bounds,
                    drawOrderKey: new EntityDrawOrderKey(drawOrder),
                    isPlanar2D: true));
                layer.Drawables.Add(geometry);

                if (x <= 4 && y <= 4)
                {
                    expectedZoomedAll.Add((uint)(drawOrder * 2));
                    if (ReferenceEquals(layer, layerA))
                        expectedZoomedLayerA.Add((uint)(drawOrder * 2));
                }

                id++;
            }
        }

        expectedZoomedAll.Sort();
        expectedZoomedLayerA.Sort();

        var layers = new[] { layerA, layerB };
        var index = SceneSpatialIndex.Build(layers, maxGeometryPerChunk: 16);
        Assert.True(index.HasOrderedPlanarEntities);
        Assert.Equal(totalCount, index.OrderedPlanarEntryCount);
        Assert.True(index.Chunks.Count > 1);

        var ordered = new List<OrderedDrawBatch>();
        var arrays = new List<ChunkDrawArraysCommand>();
        var elements = new List<ChunkDrawElementsCommand>();

        var fullFrustum = new ViewFrustum(OpenTkAdapter.FromOpenTk(
            Matrix4.CreateOrthographicOffCenter(-10, 210, -10, 210, -10, 10)));
        Assert.True(index.CollectVisibleOrderedBatches(fullFrustum, layers, ordered, arrays, elements));
        Assert.Equal(1, index.OrderedCommandRebuildCount);
        Assert.Equal(totalCount, arrays.Count);
        Assert.Empty(elements);
        Assert.Equal(
            Enumerable.Range(0, totalCount).Select(order => (uint)(order * 2)),
            arrays.Select(cmd => cmd.FirstVertex));

        // Same frustum and layer visibility should reuse cached commands without rebuilding.
        var sameFullFrustum = new ViewFrustum(OpenTkAdapter.FromOpenTk(
            Matrix4.CreateOrthographicOffCenter(-10, 210, -10, 210, -10, 10)));
        Assert.False(index.CollectVisibleOrderedBatches(sameFullFrustum, layers, ordered, arrays, elements));
        Assert.Equal(1, index.OrderedCommandRebuildCount);
        Assert.Equal(totalCount, arrays.Count);

        // Zooming into [0..45] x [0..45] should cull distant chunks/entries while preserving DXF order.
        var zoomedFrustum = new ViewFrustum(OpenTkAdapter.FromOpenTk(
            Matrix4.CreateOrthographicOffCenter(-5, 45, -5, 45, -10, 10)));
        Assert.True(index.CollectVisibleOrderedBatches(zoomedFrustum, layers, ordered, arrays, elements));
        Assert.Equal(2, index.OrderedCommandRebuildCount);
        Assert.Equal(expectedZoomedAll, arrays.Select(cmd => cmd.FirstVertex));

        // Hiding a layer with the same frustum should invalidate the cache and omit that layer's entries.
        layerB.Enable = false;
        Assert.True(index.CollectVisibleOrderedBatches(zoomedFrustum, layers, ordered, arrays, elements));
        Assert.Equal(3, index.OrderedCommandRebuildCount);
        Assert.Equal(expectedZoomedLayerA, arrays.Select(cmd => cmd.FirstVertex));
        Assert.All(ordered, batch => Assert.Same(layerA, batch.Layer));
    }

    [Fact]
    public void RemoveLayerExcludesOrderedPlanarBatchesInFitViewAndPrunesMultiLayerEntities()
    {
        var scene = new Scene();
        var layerA = new Layer("A");
        var layerB = new Layer("B");
        scene.Layers.Add(layerA);
        scene.Layers.Add(layerB);

        var onlyBId = scene.RegisterSceneEntity("1", "LINE", "B");
        var insertId = scene.RegisterSceneEntity("2", "INSERT", "B");

        var geomBOnly = MeshAt(layerB, 0, 0, 2, new Vec3(0, 0, 0), new Vec3(2, 0, 0));
        geomBOnly.vertexOffset = 0;
        geomBOnly.EntityRanges.Add(new EntityGeometryRange(
            scene.EntityMappings[onlyBId], 0, 2, 0, 0, geomBOnly.AABB, new EntityDrawOrderKey(1), isPlanar2D: true));
        layerB.Drawables.Add(geomBOnly);

        var geomInsertOnB = MeshAt(layerB, 1, 5, 2, new Vec3(5, 0, 0), new Vec3(7, 0, 0));
        geomInsertOnB.vertexOffset = 2;
        geomInsertOnB.EntityRanges.Add(new EntityGeometryRange(
            scene.EntityMappings[insertId], 0, 2, 0, 0, geomInsertOnB.AABB, new EntityDrawOrderKey(2), isPlanar2D: true));
        layerB.Drawables.Add(geomInsertOnB);

        var geomInsertOnA = MeshAt(layerA, 2, 10, 2, new Vec3(10, 0, 0), new Vec3(12, 0, 0));
        geomInsertOnA.vertexOffset = 4;
        geomInsertOnA.EntityRanges.Add(new EntityGeometryRange(
            scene.EntityMappings[insertId], 0, 2, 0, 0, geomInsertOnA.AABB, new EntityDrawOrderKey(3), isPlanar2D: true));
        layerA.Drawables.Add(geomInsertOnA);

        scene.BuildSpatialIndex();
        Assert.Equal("B", scene.EntityMappings[insertId].LayerName);

        var fullFrustum = new ViewFrustum(OpenTkAdapter.FromOpenTk(
            Matrix4.CreateOrthographicOffCenter(-10, 20, -10, 20, -10, 10)));
        var ordered = new List<OrderedDrawBatch>();
        var arrays = new List<ChunkDrawArraysCommand>();
        var elements = new List<ChunkDrawElementsCommand>();

        scene.SpatialIndex!.CollectVisibleOrderedBatches(fullFrustum, scene.Layers, ordered, arrays, elements);
        Assert.Equal(3, arrays.Count);

        Assert.True(scene.RemoveLayer(layerB));
        Assert.False(scene.TryGetSceneEntity(onlyBId, out _));
        Assert.False(scene.TryGetSceneEntityId("1", out _));
        Assert.True(scene.TryGetSceneEntity(insertId, out var remainingInsert));
        Assert.Equal("A", remainingInsert!.LayerName);
        Assert.Single(remainingInsert.GeometryRanges);
        Assert.Equal(10f, remainingInsert.AABB.Min.X, 4);

        scene.SpatialIndex.CollectVisibleOrderedBatches(fullFrustum, scene.Layers, ordered, arrays, elements);
        Assert.Single(arrays);
        Assert.All(ordered, batch => Assert.Same(layerA, batch.Layer));
        scene.Dispose();
    }

    [Fact]
    public void TransparentMaterialFilterSeparatesOpaqueAndTransparentMaterialBatches()
    {
        var layer = new Layer("materials");
        var opaqueMesh = MeshAt(layer, 0, 0, 3);
        opaqueMesh.primitiveType = GeometryPrimitive.Triangles;
        opaqueMesh.RenderState.HasMaterial = true;
        opaqueMesh.RenderState.MaterialHasTransparency = false;

        var transparentMesh = MeshAt(layer, 1, 2, 3);
        transparentMesh.primitiveType = GeometryPrimitive.Triangles;
        transparentMesh.RenderState.HasMaterial = true;
        transparentMesh.RenderState.MaterialHasTransparency = true;

        layer.Drawables.Add(opaqueMesh);
        layer.Drawables.Add(transparentMesh);
        var index = SceneSpatialIndex.Build([layer]);
        var batches = Assert.Single(index.Chunks).Batches;
        var plan = StyleRenderPlan.From(VisualStyleCatalog.Get(CadViewer3D.VisualStyle.Realistic));

        var opaqueFilter = plan.FaceFilter(transparentMaterialFilter: false);
        var transparentFilter = plan.FaceFilter(transparentMaterialFilter: true);

        Assert.Equal(2, batches.Count);
        var acceptedOpaque = batches.Where(batch => opaqueFilter.Accepts(batch)).ToArray();
        var acceptedTransparent = batches.Where(batch => transparentFilter.Accepts(batch)).ToArray();
        Assert.Single(acceptedOpaque);
        Assert.False(acceptedOpaque[0].Key.RenderKey.MaterialHasTransparency);
        Assert.Single(acceptedTransparent);
        Assert.True(acceptedTransparent[0].Key.RenderKey.MaterialHasTransparency);
    }

    [Fact]
    public void InfiniteLineCapacityPaddingProtectsAdjacentVerticesAfterCoalescing()
    {
        var scene = new Scene();
        var layer = new Layer("0");
        scene.Layers.Add(layer);

        // Patterned infinite line initially clipped to 0 active vertices with 2 reserved dash slots.
        var infinite = new SceneGeometry
        {
            primitiveType = GeometryPrimitive.Lines,
            vertexOffset = 0,
            vertexCount = 0,
            firstInstance = 0,
            instanceCount = 1,
            InfiniteLine = new InfiniteLineDefinition(
                new Vec3(0, 0, 0),
                new Vec3(1, 0, 0),
                BothDirections: true,
                Pattern: [1.0, -1.0],
                ReservedVertexCount: 2),
        };
        scene.InstanceAttributes.Add(new InstanceAttribute { Color = 0xFFFFFFFFu, primitiveType = (int)GeometryPrimitive.Lines });

        var sentinelStart = new Vertex(new Vec3(100, 100, 0));
        var sentinelEnd = new Vertex(new Vec3(200, 200, 0));
        var line = new SceneGeometry
        {
            primitiveType = GeometryPrimitive.Lines,
            vertexOffset = 0,
            vertexCount = 2,
            firstInstance = 1,
            instanceCount = 1,
        };
        scene.Vertices.Add(sentinelStart);
        scene.Vertices.Add(sentinelEnd);
        scene.InstanceAttributes.Add(new InstanceAttribute { Color = 0xFF00FF00u, primitiveType = (int)GeometryPrimitive.Lines });

        // Also add a 1-dot patterned infinite line with ReservedVertexCount = 1.
        var dotInfinite = new SceneGeometry
        {
            primitiveType = GeometryPrimitive.Points,
            vertexOffset = 2,
            vertexCount = 1,
            firstInstance = 2,
            instanceCount = 1,
            InfiniteLine = new InfiniteLineDefinition(
                new Vec3(0, 5, 0),
                new Vec3(1, 0, 0),
                BothDirections: true,
                Pattern: [0.0, -1.0],
                ReservedVertexCount: 1),
        };
        scene.Vertices.Add(new Vertex(new Vec3(0, 5, 0)));
        scene.InstanceAttributes.Add(new InstanceAttribute { Color = 0xFFFF0000u, primitiveType = (int)GeometryPrimitive.Points });

        var dotSentinelStart = new Vertex(new Vec3(300, 300, 0));
        var dotSentinelEnd = new Vertex(new Vec3(400, 400, 0));
        var line2 = new SceneGeometry
        {
            primitiveType = GeometryPrimitive.Lines,
            vertexOffset = 3,
            vertexCount = 2,
            firstInstance = 3,
            instanceCount = 1,
        };
        scene.Vertices.Add(dotSentinelStart);
        scene.Vertices.Add(dotSentinelEnd);
        scene.InstanceAttributes.Add(new InstanceAttribute { Color = 0xFF0000FFu, primitiveType = (int)GeometryPrimitive.Lines });

        layer.Drawables.Add(infinite);
        layer.Drawables.Add(line);
        layer.Drawables.Add(dotInfinite);
        layer.Drawables.Add(line2);

        MeshCoalescer.Coalesce(scene);
        var updatedLine = layer.Drawables.Single(g => g.InfiniteLine == null && scene.InstanceAttributes[(int)g.firstInstance].Color == 0xFF00FF00u);
        var updatedLine2 = layer.Drawables.Single(g => g.InfiniteLine == null && scene.InstanceAttributes[(int)g.firstInstance].Color == 0xFF0000FFu);
        var lineOffset = updatedLine.vertexOffset;
        var line2Offset = updatedLine2.vertexOffset;

        var frustum = new ViewFrustum(OpenTkAdapter.FromOpenTk(
            Matrix4.CreateOrthographicOffCenter(-5, 5, -5, 10, -10, 10)));
        var changed = new List<SceneGeometry>();
        scene.UpdateInfiniteLineGeometry(frustum, changed);

        Assert.Equal(sentinelStart.Position, scene.Vertices[updatedLine.vertexOffset].Position);
        Assert.Equal(sentinelEnd.Position, scene.Vertices[updatedLine.vertexOffset + 1].Position);
        Assert.Equal(dotSentinelStart.Position, scene.Vertices[updatedLine2.vertexOffset].Position);
        Assert.Equal(dotSentinelEnd.Position, scene.Vertices[updatedLine2.vertexOffset + 1].Position);
        Assert.True(lineOffset >= 2);
        Assert.True(line2Offset > updatedLine.vertexOffset + 1);
        scene.Dispose();
    }

    private static SceneGeometry MeshAt(
        Layer layer,
        int id,
        float centerX,
        int elementCount,
        Vec3? min = null,
        Vec3? max = null,
        int textureIndex = -1)
    {
        var boundsMin = min ?? new Vec3(centerX - 0.1f, -0.1f, -0.1f);
        var boundsMax = max ?? new Vec3(centerX + 0.1f, 0.1f, 0.1f);
        return new SceneGeometry
        {
            Id = id,
            vertexCount = (uint)elementCount,
            RenderState = new GeometryRenderState { TextureIndex = textureIndex },
            AABB = new AABB { Min = boundsMin, Max = boundsMax }
        };
    }
}

