using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using CadViewer3D.Mathematics;
using CadViewer3D.Scene;
using System.Runtime.CompilerServices;
using Xunit;
using GpuVector3 = OpenTK.Mathematics.Vector3;

namespace CADViewerControl.Tests;

public sealed class SpatialIndexTests
{
    [Fact]
    public void SpatialSplitKeepsEveryMeshExactlyOnceAndHonorsLeafMeshLimit()
    {
        var layer = new Layer("wide-layer");
        for (var i = 0; i < 9; i++)
            layer.Meshes.Add(MeshAt(layer, i, i * 100, 2));

        var index = SceneSpatialIndex.Build([layer], maxMeshesPerChunk: 2, maxElementsPerChunk: 100);

        Assert.Equal(5, index.Chunks.Count);
        Assert.All(index.Chunks, chunk => Assert.InRange(chunk.MeshCount, 1, 2));
        Assert.Equal(
            Enumerable.Range(0, 9),
            index.Chunks.SelectMany(chunk => chunk.MeshIds).OrderBy(id => id));
        var meshesById = layer.Meshes.ToDictionary(mesh => mesh.Id);
        foreach (var chunk in index.Chunks)
        {
            var members = chunk.MeshIds.Select(id => meshesById[id]).ToArray();
            Assert.Equal(members.Min(mesh => mesh.AABB.Min.X), chunk.Bounds.Min.X);
            Assert.Equal(members.Max(mesh => mesh.AABB.Max.X), chunk.Bounds.Max.X);
        }
    }

    [Fact]
    public void SingleOversizedMeshRemainsInAnExclusiveLeaf()
    {
        var layer = new Layer("large-entity");
        layer.Meshes.Add(MeshAt(layer, 0, 0, 40000));

        var index = SceneSpatialIndex.Build([layer], maxMeshesPerChunk: 64, maxElementsPerChunk: 32768);

        var chunk = Assert.Single(index.Chunks);
        Assert.Equal(new[] { 0 }, chunk.MeshIds);
    }

    [Fact]
    public void SpatialSplitAlsoHonorsDrawElementLimit()
    {
        var layer = new Layer("element-limited");
        for (var i = 0; i < 4; i++)
            layer.Meshes.Add(MeshAt(layer, i, i * 10, 6));

        var index = SceneSpatialIndex.Build([layer], maxMeshesPerChunk: 64, maxElementsPerChunk: 10);

        Assert.All(index.Chunks, chunk =>
        {
            var drawElementCount = chunk.MeshIds.Sum(id => (int)layer.Meshes.Single(mesh => mesh.Id == id).vertexCount);
            Assert.InRange(drawElementCount, 1, 10);
        });
        Assert.Equal(4, index.Chunks.Count);
    }

    [Fact]
    public void OrthographicFrustumRejectsDistantChunksAndKeepsBoundaryIntersections()
    {
        var layer = new Layer("drawing");
        layer.Meshes.Add(MeshAt(layer, 0, 0, 2));
        layer.Meshes.Add(MeshAt(layer, 1, 9.9f, 2));
        layer.Meshes.Add(MeshAt(layer, 2, 30, 2));
        layer.Meshes.Add(MeshAt(layer, 3, 40, 2));
        layer.Meshes.Add(MeshAt(layer, 4, 50, 2));
        var index = SceneSpatialIndex.Build([layer], maxMeshesPerChunk: 1);
        var visible = new List<ChunkDrawBatch>();
        var frustum = new ViewFrustum(Matrix4.CreateOrthographicOffCenter(-10, 10, -10, 10, -10, 10));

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
        layer.Meshes.Add(MeshAt(layer, 0, 0, 2, new GpuVector3(-0.5f, -0.5f, -5), new GpuVector3(0.5f, 0.5f, -4)));
        layer.Meshes.Add(MeshAt(layer, 1, 0, 2, new GpuVector3(8, -0.5f, -5), new GpuVector3(9, 0.5f, -4)));
        layer.Meshes.Add(MeshAt(layer, 2, 0, 2, new GpuVector3(-0.5f, -0.5f, -0.5f), new GpuVector3(0.5f, 0.5f, -0.25f)));
        layer.Meshes.Add(MeshAt(layer, 3, 0, 2, new GpuVector3(-0.5f, -0.5f, -12), new GpuVector3(0.5f, 0.5f, -11)));
        var index = SceneSpatialIndex.Build([layer], maxMeshesPerChunk: 1);
        var visible = new List<ChunkDrawBatch>();
        var perspective = Matrix4.CreatePerspectiveFieldOfView(MathHelper.PiOver2, 1, 1, 10);
        var frustum = new ViewFrustum(Matrix4.LookAt(Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY) * perspective);

        index.CollectVisibleBatches(frustum, [layer], visible, out _, out _, out var meshCount);

        Assert.True(frustum.IsValid);
        Assert.Equal(1, meshCount);
        Assert.Equal(0, visible[0].Chunk.MeshIds.Single());
    }

    [Fact]
    public void RotatedCameraFrustumFollowsViewProjectionMatrix()
    {
        var layer = new Layer("rotated-camera");
        layer.Meshes.Add(MeshAt(layer, 0, 0, 2, new GpuVector3(4, -0.5f, -0.5f), new GpuVector3(5, 0.5f, 0.5f)));
        layer.Meshes.Add(MeshAt(layer, 1, 0, 2, new GpuVector3(-5, -0.5f, -0.5f), new GpuVector3(-4, 0.5f, 0.5f)));
        var index = SceneSpatialIndex.Build([layer], maxMeshesPerChunk: 1);
        var visible = new List<ChunkDrawBatch>();
        var view = Matrix4.LookAt(Vector3.Zero, Vector3.UnitX, Vector3.UnitY);
        var projection = Matrix4.CreatePerspectiveFieldOfView(MathHelper.PiOver2, 1, 1, 10);
        var frustum = new ViewFrustum(view * projection);

        index.CollectVisibleBatches(frustum, [layer], visible, out _, out _, out var meshCount);

        Assert.True(frustum.IsValid);
        Assert.Equal(1, meshCount);
        Assert.Equal(0, visible[0].Chunk.MeshIds.Single());
    }

    [Fact]
    public void InvalidFrustumAndInvalidMeshBoundsAreConservativelyVisible()
    {
        var layer = new Layer("fallback");
        layer.Meshes.Add(MeshAt(layer, 0, 0, 2));
        layer.Meshes.Add(new Mesh(layer) { Id = 1, vertexCount = 2 });
        var index = SceneSpatialIndex.Build([layer], maxMeshesPerChunk: 1);
        var visible = new List<ChunkDrawBatch>();

        index.CollectVisibleBatches(new ViewFrustum(Matrix4.Zero), [layer], visible, out _, out var chunks, out var meshes);

        Assert.Equal(2, chunks);
        Assert.Equal(2, meshes);
    }

    [Fact]
    public void LayerVisibilityFiltersSubbatchesWithoutChangingSpatialChunks()
    {
        var visibleLayer = new Layer("visible");
        var hiddenLayer = new Layer("hidden");
        visibleLayer.Meshes.Add(MeshAt(visibleLayer, 0, 0, 2));
        hiddenLayer.Meshes.Add(MeshAt(hiddenLayer, 1, 1, 2));
        var index = SceneSpatialIndex.Build([visibleLayer, hiddenLayer]);
        var chunksBeforeToggle = index.Chunks.Count;
        var visible = new List<ChunkDrawBatch>();
        var frustum = new ViewFrustum(Matrix4.CreateOrthographicOffCenter(-10, 10, -10, 10, -10, 10));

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
        layer.Meshes.Add(MeshAt(layer, 0, 0, 2));
        layer.Meshes.Add(MeshAt(layer, 1, 1, 2));
        var index = SceneSpatialIndex.Build([layer], maxMeshesPerChunk: 64);
        var chunksBefore = index.Chunks.Count;
        var visible = new List<ChunkDrawBatch>();
        var frustum = new ViewFrustum(Matrix4.CreateOrthographicOffCenter(-10, 10, -10, 10, -10, 10));

        index.CollectVisibleBatches(frustum, [layer], visible, out _, out _, out var beforeHide);
        Assert.Equal(2, beforeHide);
        Assert.Equal(2, Assert.Single(index.Chunks).Batches.Sum(batch => batch.CommandCount));

        layer.Meshes[0].Visible = false;
        index.RebuildDrawBatches([layer]);

        Assert.Equal(chunksBefore, index.Chunks.Count);
        Assert.Equal(1, Assert.Single(index.Chunks).Batches.Sum(batch => batch.CommandCount));

        index.CollectVisibleBatches(frustum, [layer], visible, out _, out _, out var afterHide);
        Assert.Equal(1, afterHide);

        layer.Meshes[0].Visible = true;
        index.RebuildDrawBatches([layer]);
        index.CollectVisibleBatches(frustum, [layer], visible, out _, out _, out var afterShow);
        Assert.Equal(2, afterShow);
    }

    [Fact]
    public void AChunkKeepsSeparateLayerAndMaterialSubbatches()
    {
        var layerA = new Layer("A");
        var layerB = new Layer("B");
        layerA.Meshes.Add(MeshAt(layerA, 0, 0, 2));
        layerA.Meshes.Add(MeshAt(layerA, 1, 1, 2, textureIndex: 3));
        layerB.Meshes.Add(MeshAt(layerB, 2, 2, 2, textureIndex: 7));

        var index = SceneSpatialIndex.Build([layerA, layerB], maxMeshesPerChunk: 64);

        var chunk = Assert.Single(index.Chunks);
        Assert.Equal(3, chunk.MeshCount);
        Assert.Equal(3, chunk.Batches.Count);
        Assert.Contains(chunk.Batches, batch => ReferenceEquals(batch.Layer, layerA) && batch.CommandCount == 1 && batch.Key.TextureIndex == -1);
        Assert.Contains(chunk.Batches, batch => ReferenceEquals(batch.Layer, layerA) && batch.CommandCount == 1 && batch.Key.TextureIndex == 3);
        Assert.Contains(chunk.Batches, batch => ReferenceEquals(batch.Layer, layerB) && batch.Key.TextureIndex == 7);
    }

    [Fact]
    public void PointStyleFlagKeepsPointBatchesSeparate()
    {
        var layer = new Layer("points");
        var styled = MeshAt(layer, 0, 0, 1);
        styled.primitiveType = PrimitiveType.Points;
        styled.UsesAutoCadPointStyle = true;
        var ordinary = MeshAt(layer, 1, 1, 1);
        ordinary.primitiveType = PrimitiveType.Points;
        layer.Meshes.Add(styled);
        layer.Meshes.Add(ordinary);

        var index = SceneSpatialIndex.Build([layer]);

        var chunk = Assert.Single(index.Chunks);
        var pointBatches = chunk.Batches.Where(batch => batch.Key.PrimitiveType == PrimitiveType.Points).ToArray();
        Assert.Equal(2, pointBatches.Length);
        Assert.Contains(pointBatches, batch => batch.Key.UsesAutoCadPointStyle);
        Assert.Contains(pointBatches, batch => !batch.Key.UsesAutoCadPointStyle);
    }

    [Fact]
    public void ArrayAndIndexedCommandsUseNonOverlappingRangesInTheChunkBuffer()
    {
        var layer = new Layer("mixed-topology");
        layer.Meshes.Add(MeshAt(layer, 0, 0, 2));
        layer.Meshes.Add(MeshAt(layer, 1, 0, 3));
        layer.Meshes[1].indexCount = 3;
        layer.Meshes[1].firstIndex = 6;
        var index = SceneSpatialIndex.Build([layer]);

        var chunk = Assert.Single(index.Chunks);
        var arrayBatch = Assert.Single(chunk.Batches, batch => !batch.Key.UsesIndices);
        var elementBatch = Assert.Single(chunk.Batches, batch => batch.Key.UsesIndices);

        Assert.Equal(0, arrayBatch.CommandOffsetBytes);
        Assert.Equal(Unsafe.SizeOf<ChunkDrawArraysCommand>(), elementBatch.CommandOffsetBytes);
    }

    private static Mesh MeshAt(
        Layer layer,
        int id,
        float centerX,
        int elementCount,
        GpuVector3? min = null,
        GpuVector3? max = null,
        int textureIndex = -1)
    {
        var boundsMin = min ?? new GpuVector3(centerX - 0.1f, -0.1f, -0.1f);
        var boundsMax = max ?? new GpuVector3(centerX + 0.1f, 0.1f, 0.1f);
        return new Mesh(layer)
        {
            Id = id,
            vertexCount = (uint)elementCount,
            TextureIndex = textureIndex,
            AABB = new AABB { Min = boundsMin, Max = boundsMax }
        };
    }
}

