// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Runtime.CompilerServices;

using CadViewer3D.Mathematics;

namespace CadViewer3D.Scene
{
    internal struct ChunkDrawArraysCommand
    {
        public uint VertexCount;
        public uint InstanceCount;
        public uint FirstVertex;
        public uint FirstInstance;
    }

    internal struct ChunkDrawElementsCommand
    {
        public uint IndexCount;
        public uint InstanceCount;
        public uint FirstIndex;
        public int VertexOffset;
        public uint FirstInstance;
    }

    internal readonly struct FrustumPlane
    {
        private readonly Vec3 normal;
        private readonly float distance;
        private readonly bool isFinite;

        internal FrustumPlane(float x, float y, float z, float distance)
        {
            var length = MathF.Sqrt(x * x + y * y + z * z);
            if (!float.IsFinite(length) || length <= 1e-20f)
            {
                normal = Vec3.Zero;
                this.distance = 0;
                isFinite = false;
                return;
            }
            normal = new Vec3(x, y, z) / length;
            this.distance = distance / length;
            isFinite = float.IsFinite(normal.X) && float.IsFinite(normal.Y) && float.IsFinite(normal.Z) && float.IsFinite(this.distance);
        }

        internal bool IsFinite => isFinite;

        internal bool HasSameCoefficients(in FrustumPlane other) =>
            isFinite == other.isFinite && normal.Equals(other.normal) && distance.Equals(other.distance);

        internal bool ClipLine(Vec3 origin, Vec3 direction, ref double low, ref double high)
        {
            var value = Vec3.Dot(normal, origin) + distance;
            var slope = Vec3.Dot(normal, direction);
            var scale = MathF.Abs(value) + MathF.Abs(slope) + 1f;
            if (!float.IsFinite(value) || !float.IsFinite(slope))
                return false;

            if (MathF.Abs(slope) <= 1e-20f)
                return value >= -1e-6f * scale;

            var crossing = -value / slope;
            if (!float.IsFinite(crossing))
                return false;
            if (slope > 0f)
                low = Math.Max(low, crossing);
            else
                high = Math.Min(high, crossing);
            return low <= high;
        }

        internal bool Intersects(AABB bounds)
        {
            var positive = new Vec3(
                normal.X >= 0 ? bounds.Max.X : bounds.Min.X,
                normal.Y >= 0 ? bounds.Max.Y : bounds.Min.Y,
                normal.Z >= 0 ? bounds.Max.Z : bounds.Min.Z);
            var signedDistance = Vec3.Dot(normal, positive) + distance;
            var scale = MathF.Abs(normal.X * positive.X) + MathF.Abs(normal.Y * positive.Y) +
                        MathF.Abs(normal.Z * positive.Z) + MathF.Abs(distance) + 1;
            return signedDistance >= -1e-6f * scale;
        }
    }

    internal readonly struct ViewFrustum
    {
        private readonly FrustumPlane left;
        private readonly FrustumPlane right;
        private readonly FrustumPlane bottom;
        private readonly FrustumPlane top;
        private readonly FrustumPlane near;
        private readonly FrustumPlane far;
        private readonly bool isValid;

        internal ViewFrustum(Mat4 viewProjection)
        {
            // Camera matrices use row-vector storage; these are the clip-space columns used by the shaders.
            left = new FrustumPlane(viewProjection.M11 + viewProjection.M14, viewProjection.M21 + viewProjection.M24,
                viewProjection.M31 + viewProjection.M34, viewProjection.M41 + viewProjection.M44);
            right = new FrustumPlane(viewProjection.M14 - viewProjection.M11, viewProjection.M24 - viewProjection.M21,
                viewProjection.M34 - viewProjection.M31, viewProjection.M44 - viewProjection.M41);
            bottom = new FrustumPlane(viewProjection.M12 + viewProjection.M14, viewProjection.M22 + viewProjection.M24,
                viewProjection.M32 + viewProjection.M34, viewProjection.M42 + viewProjection.M44);
            top = new FrustumPlane(viewProjection.M14 - viewProjection.M12, viewProjection.M24 - viewProjection.M22,
                viewProjection.M34 - viewProjection.M32, viewProjection.M44 - viewProjection.M42);
            near = new FrustumPlane(viewProjection.M13 + viewProjection.M14, viewProjection.M23 + viewProjection.M24,
                viewProjection.M33 + viewProjection.M34, viewProjection.M43 + viewProjection.M44);
            far = new FrustumPlane(viewProjection.M14 - viewProjection.M13, viewProjection.M24 - viewProjection.M23,
                viewProjection.M34 - viewProjection.M33, viewProjection.M44 - viewProjection.M43);
            isValid = left.IsFinite && right.IsFinite && bottom.IsFinite && top.IsFinite && near.IsFinite && far.IsFinite;
        }

        internal bool IsValid => isValid;

        internal bool HasSamePlanes(in ViewFrustum other) =>
            isValid == other.isValid && left.HasSameCoefficients(other.left) && right.HasSameCoefficients(other.right) &&
            bottom.HasSameCoefficients(other.bottom) && top.HasSameCoefficients(other.top) &&
            near.HasSameCoefficients(other.near) && far.HasSameCoefficients(other.far);

        /// <summary>Clips a ray or line to the six finite view planes.</summary>
        internal bool ClipLine(
            Vec3 origin,
            Vec3 direction,
            bool bothDirections,
            out Vec3 start,
            out Vec3 end)
        {
            start = end = default;
            if (!IsValid ||
                !float.IsFinite(origin.X) || !float.IsFinite(origin.Y) || !float.IsFinite(origin.Z) ||
                !float.IsFinite(direction.X) || !float.IsFinite(direction.Y) || !float.IsFinite(direction.Z) ||
                direction.LengthSquared <= 1e-20f)
                return false;

            var low = bothDirections ? double.NegativeInfinity : 0.0;
            var high = double.PositiveInfinity;
            if (!left.ClipLine(origin, direction, ref low, ref high) ||
                !right.ClipLine(origin, direction, ref low, ref high) ||
                !bottom.ClipLine(origin, direction, ref low, ref high) ||
                !top.ClipLine(origin, direction, ref low, ref high) ||
                !near.ClipLine(origin, direction, ref low, ref high) ||
                !far.ClipLine(origin, direction, ref low, ref high) ||
                !double.IsFinite(low) || !double.IsFinite(high) || high - low <= 1e-8)
                return false;

            start = origin + direction * (float)low;
            end = origin + direction * (float)high;
            return float.IsFinite(start.X) && float.IsFinite(start.Y) && float.IsFinite(start.Z) &&
                   float.IsFinite(end.X) && float.IsFinite(end.Y) && float.IsFinite(end.Z) &&
                   (end - start).LengthSquared > 1e-20f;
        }

        internal bool Intersects(AABB bounds)
        {
            if (!IsValid || !SceneSpatialIndex.HasFiniteBounds(bounds))
                return true;

            return left.Intersects(bounds) && right.Intersects(bounds) && bottom.Intersects(bounds) &&
                   top.Intersects(bounds) && near.Intersects(bounds) && far.Intersects(bounds);
        }
    }

    internal enum DrawBatchKind : byte
    {
        Geometry = 0,
        MeshEdges = 1,
    }

    internal sealed class OrderedDrawBatch
    {
        internal required Layer Layer { get; init; }
        internal required DrawBatchKey Key { get; init; }
        internal float PlaneZ { get; init; }
        internal int CommandOffsetBytes { get; set; }
        internal int CommandCount { get; set; }
        internal int FirstCommand { get; set; }
    }

    /// <summary>
    /// One planar entity range (plus optional mesh-edge follow-up) sorted once at index build.
    /// Per-frame ordered collection filters this table without re-sorting.
    /// </summary>
    internal readonly record struct OrderedEdgeCommand(
        DrawBatchKey Key,
        ChunkDrawElementsCommand Command);

    internal sealed class OrderedPlanarEntry
    {
        internal required int ChunkId { get; init; }
        internal required Layer Layer { get; init; }
        internal required SceneEntity Entity { get; init; }
        internal required DrawBatchKey GeometryKey { get; init; }
        internal required bool UsesIndices { get; init; }
        internal required AABB Bounds { get; init; }
        internal required bool BoundsFinite { get; init; }
        internal float PlaneZ { get; init; }
        internal ChunkDrawArraysCommand ArrayCommand { get; init; }
        internal ChunkDrawElementsCommand ElementCommand { get; init; }
        internal OrderedEdgeCommand[]? EdgeCommands { get; init; }
    }

    internal readonly record struct DrawBatchKey(
        GeometryRenderKey RenderKey,
        GeometryPrimitive PrimitiveType,
        bool UsesIndices,
        DrawBatchKind Kind = DrawBatchKind.Geometry);

    internal sealed class ChunkDrawBatch
    {
        internal required SpatialChunk Chunk { get; init; }
        internal required Layer Layer { get; init; }
        internal required int LayerOrder { get; init; }
        internal required DrawBatchKey Key { get; init; }
        internal int CommandOffsetBytes { get; init; }
        internal int CommandCount { get; init; }
    }

    internal sealed class SpatialChunk
    {
        internal List<ChunkDrawArraysCommand> ArrayCommands { get; } = [];
        internal List<ChunkDrawElementsCommand> ElementCommands { get; } = [];

        internal int Id { get; init; }
        internal AABB Bounds { get; init; }
        internal bool AlwaysVisible { get; init; }
        internal List<int> GeometryIds { get; } = [];
        internal List<ChunkDrawBatch> Batches { get; } = [];
        internal int GeometryCount => GeometryIds.Count;

        internal void ClearDrawData()
        {
            Batches.Clear();
            ArrayCommands.Clear();
            ElementCommands.Clear();
        }

        internal void AddBatch(Layer layer, int layerOrder, DrawBatchKey key, IEnumerable<SceneGeometry> geometries)
        {
            var offset = key.UsesIndices ? ElementCommands.Count : ArrayCommands.Count;
            foreach (var geometry in geometries)
            {
                if (key.Kind == DrawBatchKind.MeshEdges)
                {
                    if (geometry.EntityRanges.Count > 0 &&
                        !geometry.EntityRanges.Any(range => range.IsVisible && !range.IsPlanar2D))
                        continue;
                    var (firstIndex, indexCount) = EdgeRangeFor(geometry, key.RenderKey.Role);
                    if (indexCount < 2)
                        continue;
                    ElementCommands.Add(new ChunkDrawElementsCommand
                    {
                        IndexCount = indexCount,
                        InstanceCount = geometry.instanceCount,
                        FirstIndex = firstIndex,
                        VertexOffset = geometry.vertexOffset,
                        FirstInstance = geometry.firstInstance
                    });
                    continue;
                }

                if (key.UsesIndices)
                {
                    if (geometry.EntityRanges.Count == 0)
                    {
                        AddElements(geometry.firstIndex, geometry.indexCount);
                        continue;
                    }

                    foreach (var range in geometry.EntityRanges)
                    {
                        if (range.IsVisible && !range.IsPlanar2D && range.IndexCount > 0)
                            AddElements(geometry.firstIndex + range.FirstIndex, range.IndexCount);
                    }

                    void AddElements(uint firstIndex, uint indexCount) => ElementCommands.Add(new ChunkDrawElementsCommand
                    {
                        IndexCount = indexCount,
                        InstanceCount = geometry.instanceCount,
                        FirstIndex = firstIndex,
                        VertexOffset = geometry.vertexOffset,
                        FirstInstance = geometry.firstInstance
                    });
                }
                else
                {
                    if (geometry.EntityRanges.Count == 0)
                    {
                        AddArrays((uint)geometry.vertexOffset, geometry.vertexCount);
                        continue;
                    }

                    foreach (var range in geometry.EntityRanges)
                    {
                        if (range.IsVisible && !range.IsPlanar2D && range.VertexCount > 0)
                            AddArrays((uint)geometry.vertexOffset + range.FirstVertex, range.VertexCount);
                    }

                    void AddArrays(uint firstVertex, uint vertexCount) => ArrayCommands.Add(new ChunkDrawArraysCommand
                    {
                        VertexCount = vertexCount,
                        InstanceCount = geometry.instanceCount,
                        FirstVertex = firstVertex,
                        FirstInstance = geometry.firstInstance
                    });
                }
            }

            var count = (key.UsesIndices ? ElementCommands.Count : ArrayCommands.Count) - offset;
            if (count == 0)
                return;
            Batches.Add(new ChunkDrawBatch
            {
                Chunk = this,
                Layer = layer,
                LayerOrder = layerOrder,
                Key = key,
                CommandOffsetBytes = key.UsesIndices
                    ? ArrayCommands.Count * Unsafe.SizeOf<ChunkDrawArraysCommand>() + offset * Unsafe.SizeOf<ChunkDrawElementsCommand>()
                    : offset * Unsafe.SizeOf<ChunkDrawArraysCommand>(),
                CommandCount = count
            });
        }

        private static (uint FirstIndex, uint IndexCount) EdgeRangeFor(
            SceneGeometry geometry,
            GeometryRenderRole role) => role switch
        {
            GeometryRenderRole.SurfaceMeshIsoline => (geometry.edgeFirstIndex, geometry.edgeIndexCount),
            GeometryRenderRole.SurfaceMeshFacetEdge => (geometry.facetEdgeFirstIndex, geometry.facetEdgeIndexCount),
            GeometryRenderRole.SurfaceMeshSilhouetteEdge => (geometry.silhouetteEdgeFirstIndex, geometry.silhouetteEdgeIndexCount),
            _ => (geometry.edgeFirstIndex, geometry.edgeIndexCount),
        };

    }

    internal sealed class SceneSpatialIndex
    {
        internal const int DefaultMaxGeometryPerChunk = 64;
        internal const int DefaultMaxElementsPerChunk = 32768;

        private sealed class Node
        {
            internal AABB Bounds;
            internal int Left = -1;
            internal int Right = -1;
            internal SpatialChunk? Chunk;
        }

        private readonly List<Node> nodes = [];
        private readonly List<SpatialChunk> chunks = [];
        private readonly List<SpatialChunk> visibleChunks = [];
        private readonly List<ChunkDrawBatch> sortedBatches = [];
        private readonly HashSet<Layer> activeLayers = new(ReferenceEqualityComparer.Instance);
        private readonly List<OrderedPlanarEntry> orderedPlanarEntries = [];
        private int[][] orderedEntryIndicesByChunk = [];
        private readonly List<int> visibleOrderedIndicesScratch = [];
        private readonly List<OrderedDrawBatch> fullOrderedBatches = [];
        private readonly List<ChunkDrawArraysCommand> fullOrderedArrayCommands = [];
        private readonly List<ChunkDrawElementsCommand> fullOrderedElementCommands = [];
        private bool hasMultiplePlanarZPlanes;
        private Dictionary<int, SceneGeometry> geometryById = [];
        private Dictionary<int, Layer> layerByGeometryId = [];
        private int[] visibleChunkGeneration = [];
        private bool[] visibleChunkFlags = [];
        private int generation;
        private int root = -1;
        private int indexedLayerCount;
        private ViewFrustum? cachedOrderedFrustum;
        private int cachedOrderedLayerGeneration = int.MinValue;
        private bool orderedCacheValid;

        private SceneSpatialIndex() { }

        internal IReadOnlyList<SpatialChunk> Chunks => chunks;
        internal bool HasOrderedPlanarEntities => orderedPlanarEntries.Count > 0;
        internal bool HasMultiplePlanarZPlanes => hasMultiplePlanarZPlanes;
        internal int OrderedPlanarEntryCount => orderedPlanarEntries.Count;
        internal int OrderedCommandRebuildCount { get; private set; }

        internal static SceneSpatialIndex Build(
            IReadOnlyList<Layer> layers,
            int maxGeometryPerChunk = DefaultMaxGeometryPerChunk,
            int maxElementsPerChunk = DefaultMaxElementsPerChunk,
            CancellationToken cancellationToken = default)
        {
            if (maxGeometryPerChunk < 1)
                throw new ArgumentOutOfRangeException(nameof(maxGeometryPerChunk));
            if (maxElementsPerChunk < 1)
                throw new ArgumentOutOfRangeException(nameof(maxElementsPerChunk));

            cancellationToken.ThrowIfCancellationRequested();
            var total = layers.Sum(layer => layer.Drawables.Count);
            var index = new SceneSpatialIndex();
            index.geometryById.EnsureCapacity(total);
            index.layerByGeometryId.EnsureCapacity(total);
            var entries = new BuildEntry[total];
            var validCount = 0;
            List<int>? invalidIds = null;
            foreach (var layer in layers)
            foreach (var geometry in layer.Drawables)
            {
                cancellationToken.ThrowIfCancellationRequested();
                index.geometryById.Add(geometry.Id, geometry);
                index.layerByGeometryId.Add(geometry.Id, layer);
                if (HasFiniteBounds(geometry.AABB))
                    entries[validCount++] = new BuildEntry(geometry);
                else
                    (invalidIds ??= []).Add(geometry.Id);
            }
            if (validCount > 0)
                index.root = index.BuildNode(entries.AsSpan(0, validCount), maxGeometryPerChunk, maxElementsPerChunk, cancellationToken);

            if (invalidIds != null)
            {
                var fallback = index.CreateChunk(new AABB(), true);
                fallback.GeometryIds.AddRange(invalidIds);
            }

            index.visibleChunkGeneration = new int[index.chunks.Count];
            index.visibleChunkFlags = new bool[index.chunks.Count];
            index.indexedLayerCount = layers.Count;
            index.BuildChunkBatches(layers, cancellationToken);
            index.BuildOrderedPlanarEntries(layers, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return index;
        }

        /// <summary>Rebuilds draw commands from entity visibility without rebuilding the BVH.</summary>
        internal void RebuildDrawBatches(IReadOnlyList<Layer> layers)
        {
            indexedLayerCount = layers.Count;
            foreach (var chunk in chunks)
                chunk.ClearDrawData();
            BuildChunkBatches(layers);
            BuildOrderedPlanarEntries(layers);
            InvalidateOrderedCache();
        }

        internal void InvalidateOrderedCache()
        {
            orderedCacheValid = false;
            cachedOrderedFrustum = null;
            cachedOrderedLayerGeneration = int.MinValue;
        }

        internal void CollectVisibleBatches(
            ViewFrustum frustum,
            IReadOnlyList<Layer> currentLayers,
            List<ChunkDrawBatch> output,
            out int visitedNodeCount,
            out int visibleChunkCount,
            out int visibleMeshCount)
        {
            output.Clear();
            visibleChunks.Clear();
            activeLayers.Clear();
            for (var i = 0; i < currentLayers.Count; i++)
            {
                var layer = currentLayers[i];
                if (layer.Enable && !layer.Frozen)
                    activeLayers.Add(layer);
            }

            if (++generation == int.MaxValue)
            {
                Array.Clear(visibleChunkGeneration);
                generation = 1;
            }

            visitedNodeCount = 0;
            if (!frustum.IsValid)
            {
                foreach (var chunk in chunks)
                    MarkVisible(chunk);
            }
            else
            {
                if (root >= 0)
                    Visit(root, frustum, ref visitedNodeCount);
                foreach (var chunk in chunks)
                    if (chunk.AlwaysVisible)
                        MarkVisible(chunk);
            }

            visibleChunkCount = visibleChunks.Count;

            visibleMeshCount = 0;
            // Filtering a pre-sorted list preserves batch order. For a small zoomed-in
            // subset, keep BVH locality instead of scanning all offscreen batches.
            if (visibleChunkCount > chunks.Count / 8)
            {
                foreach (var batch in sortedBatches)
                {
                    if (visibleChunkGeneration[batch.Chunk.Id] != generation || !activeLayers.Contains(batch.Layer))
                        continue;
                    output.Add(batch);
                    visibleMeshCount += batch.CommandCount;
                }
                return;
            }
            foreach (var chunk in visibleChunks)
            {
                foreach (var batch in chunk.Batches)
                {
                    if (!activeLayers.Contains(batch.Layer))
                        continue;
                    output.Add(batch);
                    visibleMeshCount += batch.CommandCount;
                }
            }
            output.Sort(CompareBatches);
        }

        /// <summary>
        /// Collects planar entity ranges in DXF order while retaining the same BVH
        /// chunk culling used by the depth-rendered geometry path.
        /// Filters the pre-sorted planar table; does not re-sort.
        /// </summary>
        /// <returns>True when output command lists changed and need a GPU upload.</returns>
        internal bool CollectVisibleOrderedBatches(
            ViewFrustum frustum,
            IReadOnlyList<Layer> currentLayers,
            List<OrderedDrawBatch> output,
            List<ChunkDrawArraysCommand> arrayCommands,
            List<ChunkDrawElementsCommand> elementCommands)
        {
            var layerGeneration = LayerVisibilityGeneration(currentLayers);
            if (orderedCacheValid &&
                cachedOrderedFrustum is { } previousFrustum &&
                previousFrustum.HasSamePlanes(frustum) &&
                layerGeneration == cachedOrderedLayerGeneration)
                return false;

            OrderedCommandRebuildCount++;
            output.Clear();
            arrayCommands.Clear();
            elementCommands.Clear();
            if (orderedPlanarEntries.Count == 0)
            {
                cachedOrderedFrustum = frustum;
                cachedOrderedLayerGeneration = layerGeneration;
                orderedCacheValid = true;
                return true;
            }

            visibleChunks.Clear();
            activeLayers.Clear();
            foreach (var layer in currentLayers)
                if (layer.Enable && !layer.Frozen)
                    activeLayers.Add(layer);

            if (++generation == int.MaxValue)
            {
                Array.Clear(visibleChunkGeneration);
                generation = 1;
            }

            if (!frustum.IsValid)
            {
                foreach (var chunk in chunks)
                    MarkVisible(chunk);
            }
            else
            {
                var visitedNodes = 0;
                if (root >= 0)
                    Visit(root, frustum, ref visitedNodes);
                foreach (var chunk in chunks)
                    if (chunk.AlwaysVisible)
                        MarkVisible(chunk);
            }

            var allChunksVisible = visibleChunks.Count == chunks.Count;
            // Every indexed layer still present and Enable && !Frozen ⇒ fit-view can reuse the prebuilt full buffer.
            var allLayersActive = activeLayers.Count == indexedLayerCount && currentLayers.Count == indexedLayerCount;
            if (allChunksVisible && allLayersActive)
            {
                CopyOrderedCommands(fullOrderedBatches, fullOrderedArrayCommands, fullOrderedElementCommands,
                    output, arrayCommands, elementCommands);
            }
            else
            {
                Array.Clear(visibleChunkFlags);
                foreach (var chunk in visibleChunks)
                    visibleChunkFlags[chunk.Id] = true;

                EmitFilteredOrderedCommands(
                    frustum,
                    requireChunkFlag: true,
                    output,
                    arrayCommands,
                    elementCommands);
            }

            cachedOrderedFrustum = frustum;
            cachedOrderedLayerGeneration = layerGeneration;
            orderedCacheValid = true;
            return true;
        }

        private void EmitFilteredOrderedCommands(
            ViewFrustum frustum,
            bool requireChunkFlag,
            List<OrderedDrawBatch> output,
            List<ChunkDrawArraysCommand> arrayCommands,
            List<ChunkDrawElementsCommand> elementCommands)
        {
            OrderedDrawBatch? currentBatch = null;
            var splitByPlaneZ = hasMultiplePlanarZPlanes;

            if (requireChunkFlag && orderedEntryIndicesByChunk.Length == chunks.Count)
            {
                if (visibleChunks.Count == 1)
                {
                    var chunkIndices = orderedEntryIndicesByChunk[visibleChunks[0].Id];
                    for (var i = 0; i < chunkIndices.Length; i++)
                        EmitOrderedEntryIfVisible(orderedPlanarEntries[chunkIndices[i]], frustum, splitByPlaneZ, ref currentBatch, output, arrayCommands, elementCommands);
                    FinalizeOrderedBatchOffsets(output, arrayCommands.Count);
                    return;
                }

                var visibleEntryCount = 0;
                for (var i = 0; i < visibleChunks.Count; i++)
                    visibleEntryCount += orderedEntryIndicesByChunk[visibleChunks[i].Id].Length;
                if (visibleEntryCount * 4 < orderedPlanarEntries.Count)
                {
                    visibleOrderedIndicesScratch.Clear();
                    if (visibleOrderedIndicesScratch.Capacity < visibleEntryCount)
                        visibleOrderedIndicesScratch.Capacity = visibleEntryCount;
                    for (var i = 0; i < visibleChunks.Count; i++)
                        visibleOrderedIndicesScratch.AddRange(orderedEntryIndicesByChunk[visibleChunks[i].Id]);
                    visibleOrderedIndicesScratch.Sort();
                    for (var i = 0; i < visibleOrderedIndicesScratch.Count; i++)
                        EmitOrderedEntryIfVisible(orderedPlanarEntries[visibleOrderedIndicesScratch[i]], frustum, splitByPlaneZ, ref currentBatch, output, arrayCommands, elementCommands);
                    FinalizeOrderedBatchOffsets(output, arrayCommands.Count);
                    return;
                }
            }

            foreach (var entry in orderedPlanarEntries)
            {
                if (requireChunkFlag && !visibleChunkFlags[entry.ChunkId])
                    continue;
                EmitOrderedEntryIfVisible(entry, frustum, splitByPlaneZ, ref currentBatch, output, arrayCommands, elementCommands);
            }

            FinalizeOrderedBatchOffsets(output, arrayCommands.Count);
        }

        private void EmitOrderedEntryIfVisible(
            OrderedPlanarEntry entry,
            ViewFrustum frustum,
            bool splitByPlaneZ,
            ref OrderedDrawBatch? currentBatch,
            List<OrderedDrawBatch> output,
            List<ChunkDrawArraysCommand> arrayCommands,
            List<ChunkDrawElementsCommand> elementCommands)
        {
            if (!entry.Entity.Visible || !activeLayers.Contains(entry.Layer))
                return;
            if (frustum.IsValid && entry.BoundsFinite && !frustum.Intersects(entry.Bounds))
                return;

            var planeZ = splitByPlaneZ ? entry.PlaneZ : 0f;
            if (entry.UsesIndices)
                AppendOrderedElementCommand(ref currentBatch, entry.GeometryKey, entry.Layer, planeZ, splitByPlaneZ, output, elementCommands, entry.ElementCommand);
            else
                AppendOrderedArrayCommand(ref currentBatch, entry.GeometryKey, entry.Layer, planeZ, splitByPlaneZ, output, arrayCommands, entry.ArrayCommand);

            if (entry.EdgeCommands is not { Length: > 0 } edgeCommands)
                return;

            foreach (var edge in edgeCommands)
                AppendOrderedElementCommand(ref currentBatch, edge.Key, entry.Layer, planeZ, splitByPlaneZ, output, elementCommands, edge.Command);
        }

        private static void AppendOrderedArrayCommand(
            ref OrderedDrawBatch? currentBatch,
            DrawBatchKey key,
            Layer layer,
            float planeZ,
            bool splitByPlaneZ,
            List<OrderedDrawBatch> output,
            List<ChunkDrawArraysCommand> arrayCommands,
            ChunkDrawArraysCommand command)
        {
            if (currentBatch == null ||
                currentBatch.Key != key ||
                !ReferenceEquals(currentBatch.Layer, layer) ||
                (splitByPlaneZ && currentBatch.PlaneZ != planeZ))
            {
                currentBatch = new OrderedDrawBatch
                {
                    Layer = layer,
                    Key = key,
                    PlaneZ = planeZ,
                    FirstCommand = arrayCommands.Count
                };
                output.Add(currentBatch);
            }

            arrayCommands.Add(command);
            currentBatch.CommandCount++;
        }

        private static void AppendOrderedElementCommand(
            ref OrderedDrawBatch? currentBatch,
            DrawBatchKey key,
            Layer layer,
            float planeZ,
            bool splitByPlaneZ,
            List<OrderedDrawBatch> output,
            List<ChunkDrawElementsCommand> elementCommands,
            ChunkDrawElementsCommand command)
        {
            if (currentBatch == null ||
                currentBatch.Key != key ||
                !ReferenceEquals(currentBatch.Layer, layer) ||
                (splitByPlaneZ && currentBatch.PlaneZ != planeZ))
            {
                currentBatch = new OrderedDrawBatch
                {
                    Layer = layer,
                    Key = key,
                    PlaneZ = planeZ,
                    FirstCommand = elementCommands.Count
                };
                output.Add(currentBatch);
            }

            elementCommands.Add(command);
            currentBatch.CommandCount++;
        }

        private static void FinalizeOrderedBatchOffsets(List<OrderedDrawBatch> output, int arrayCommandCount)
        {
            var arrayBytes = arrayCommandCount * Unsafe.SizeOf<ChunkDrawArraysCommand>();
            foreach (var batch in output)
            {
                batch.CommandOffsetBytes = batch.Key.UsesIndices
                    ? arrayBytes + batch.FirstCommand * Unsafe.SizeOf<ChunkDrawElementsCommand>()
                    : batch.FirstCommand * Unsafe.SizeOf<ChunkDrawArraysCommand>();
            }
        }

        private static void CopyOrderedCommands(
            List<OrderedDrawBatch> sourceBatches,
            List<ChunkDrawArraysCommand> sourceArrays,
            List<ChunkDrawElementsCommand> sourceElements,
            List<OrderedDrawBatch> output,
            List<ChunkDrawArraysCommand> arrayCommands,
            List<ChunkDrawElementsCommand> elementCommands)
        {
            // Share the prebuilt batch objects; callers must not mutate offsets/counts.
            output.AddRange(sourceBatches);
            arrayCommands.AddRange(sourceArrays);
            elementCommands.AddRange(sourceElements);
        }

        private void BuildOrderedPlanarEntries(IReadOnlyList<Layer> layers, CancellationToken cancellationToken = default)
        {
            var layerSet = new HashSet<Layer>(layers, ReferenceEqualityComparer.Instance);
            orderedPlanarEntries.Clear();
            fullOrderedBatches.Clear();
            fullOrderedArrayCommands.Clear();
            fullOrderedElementCommands.Clear();
            var pending = new List<(
                SceneGeometry Geometry,
                Layer Layer,
                EntityGeometryRange Range,
                EntityDrawOrderKey Key,
                int RangeOrder,
                int ChunkId)>();

            // The final sort includes geometry ID and range ordinal. Walking chunks directly
            // avoids a temporary geometry-to-chunk dictionary even for fully 3D scenes.
            foreach (var chunk in chunks)
            foreach (var id in chunk.GeometryIds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var geometry = geometryById[id];
                if (geometry.EntityRanges.Count == 0)
                    continue;

                for (var rangeIndex = 0; rangeIndex < geometry.EntityRanges.Count; rangeIndex++)
                {
                    var range = geometry.EntityRanges[rangeIndex];
                    if (!range.IsVisible || !range.IsPlanar2D || range.DrawOrderKey is not { } drawOrderKey)
                        continue;
                    if (range.IndexCount == 0 && range.VertexCount == 0)
                        continue;

                    var layer = layerByGeometryId[id];
                    if (layerSet.Contains(layer))
                        pending.Add((geometry, layer, range, drawOrderKey, rangeIndex, chunk.Id));
                }
            }

            var minPlaneZ = float.PositiveInfinity;
            var maxPlaneZ = float.NegativeInfinity;
            var finiteCount = 0;
            for (var i = 0; i < pending.Count; i++)
            {
                var rangeBounds = pending[i].Range.Bounds;
                if (!HasFiniteBounds(rangeBounds))
                    continue;
                var z = (rangeBounds.Min.Z + rangeBounds.Max.Z) * 0.5f;
                if (z < minPlaneZ) minPlaneZ = z;
                if (z > maxPlaneZ) maxPlaneZ = z;
                finiteCount++;
            }
            hasMultiplePlanarZPlanes = finiteCount > 1 && maxPlaneZ - minPlaneZ > 1e-4f;
            var splitByPlaneZ = hasMultiplePlanarZPlanes;

            static float QuantizePlaneZ(AABB bounds)
            {
                if (!HasFiniteBounds(bounds))
                    return 0f;
                var z = (bounds.Min.Z + bounds.Max.Z) * 0.5f;
                return MathF.Round(z * 1000f) / 1000f;
            }

            cancellationToken.ThrowIfCancellationRequested();
            pending.Sort((left, right) =>
            {
                var compare = 0;
                if (splitByPlaneZ)
                {
                    var leftZ = QuantizePlaneZ(left.Range.Bounds);
                    var rightZ = QuantizePlaneZ(right.Range.Bounds);
                    compare = leftZ.CompareTo(rightZ);
                }
                if (compare == 0)
                    compare = left.Key.CompareTo(right.Key);
                if (compare == 0)
                    compare = left.Geometry.Id.CompareTo(right.Geometry.Id);
                if (compare == 0)
                    compare = left.RangeOrder.CompareTo(right.RangeOrder);
                return compare;
            });

            orderedPlanarEntries.Capacity = Math.Max(orderedPlanarEntries.Capacity, pending.Count);
            foreach (var item in pending)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var usesIndices = item.Range.IndexCount > 0;
                var geometryKey = new DrawBatchKey(
                    item.Geometry.RenderState.CreateBatchKey(item.Layer),
                    item.Geometry.primitiveType,
                    usesIndices);
                OrderedEdgeCommand[]? edgeCommands = null;
                if (item.Geometry.HasMeshEdges &&
                    item.Geometry.RenderState.EdgePolicy == GeometryEdgePolicy.Generate)
                {
                    var baseEdgeKey = new DrawBatchKey(
                        item.Geometry.RenderState.CreateBatchKey(item.Layer) with
                        {
                            TextureIndex = -1,
                            MaterialTextureIndex = -1,
                            MaterialColor = 0,
                            MaterialSpecularColor = 0,
                            MaterialGloss = 0.5f,
                            HasMaterial = false,
                            MaterialHasTransparency = false,
                            Role = GeometryRenderRole.Standard,
                            PointMarkerStyle = PointMarkerStyle.Native
                        },
                        GeometryPrimitive.Lines,
                        true,
                        DrawBatchKind.MeshEdges);

                    if (item.Geometry.RenderState.Role == GeometryRenderRole.SurfaceMeshFill)
                    {
                        var collected = new List<OrderedEdgeCommand>(3);
                        AddSurfaceEdgeCommand(collected, baseEdgeKey, item.Geometry, GeometryRenderRole.SurfaceMeshIsoline,
                            item.Geometry.edgeFirstIndex, item.Geometry.edgeIndexCount);
                        AddSurfaceEdgeCommand(collected, baseEdgeKey, item.Geometry, GeometryRenderRole.SurfaceMeshFacetEdge,
                            item.Geometry.facetEdgeFirstIndex, item.Geometry.facetEdgeIndexCount);
                        AddSurfaceEdgeCommand(collected, baseEdgeKey, item.Geometry, GeometryRenderRole.SurfaceMeshSilhouetteEdge,
                            item.Geometry.silhouetteEdgeFirstIndex, item.Geometry.silhouetteEdgeIndexCount);
                        if (collected.Count > 0)
                            edgeCommands = collected.ToArray();
                    }
                    else if (item.Geometry.edgeIndexCount >= 2)
                    {
                        edgeCommands =
                        [
                            new OrderedEdgeCommand(
                                baseEdgeKey,
                                new ChunkDrawElementsCommand
                                {
                                    IndexCount = item.Geometry.edgeIndexCount,
                                    InstanceCount = item.Geometry.instanceCount,
                                    FirstIndex = item.Geometry.edgeFirstIndex,
                                    VertexOffset = item.Geometry.vertexOffset,
                                    FirstInstance = item.Geometry.firstInstance
                                })
                        ];
                    }
                }

                orderedPlanarEntries.Add(new OrderedPlanarEntry
                {
                    ChunkId = item.ChunkId,
                    Layer = item.Layer,
                    Entity = item.Range.Entity,
                    GeometryKey = geometryKey,
                    UsesIndices = usesIndices,
                    Bounds = item.Range.Bounds,
                    BoundsFinite = HasFiniteBounds(item.Range.Bounds),
                    PlaneZ = splitByPlaneZ ? QuantizePlaneZ(item.Range.Bounds) : 0f,
                    ArrayCommand = usesIndices
                        ? default
                        : new ChunkDrawArraysCommand
                        {
                            VertexCount = item.Range.VertexCount,
                            InstanceCount = item.Geometry.instanceCount,
                            FirstVertex = (uint)item.Geometry.vertexOffset + item.Range.FirstVertex,
                            FirstInstance = item.Geometry.firstInstance
                        },
                    ElementCommand = usesIndices
                        ? new ChunkDrawElementsCommand
                        {
                            IndexCount = item.Range.IndexCount,
                            InstanceCount = item.Geometry.instanceCount,
                            FirstIndex = item.Geometry.firstIndex + item.Range.FirstIndex,
                            VertexOffset = item.Geometry.vertexOffset,
                            FirstInstance = item.Geometry.firstInstance
                        }
                        : default,
                    EdgeCommands = edgeCommands
                });

                static void AddSurfaceEdgeCommand(
                    List<OrderedEdgeCommand> list,
                    DrawBatchKey baseKey,
                    SceneGeometry geometry,
                    GeometryRenderRole role,
                    uint firstIndex,
                    uint indexCount)
                {
                    if (indexCount < 2)
                        return;
                    var key = baseKey with { RenderKey = baseKey.RenderKey with { Role = role } };
                    list.Add(new OrderedEdgeCommand(
                        key,
                        new ChunkDrawElementsCommand
                        {
                            IndexCount = indexCount,
                            InstanceCount = geometry.instanceCount,
                            FirstIndex = firstIndex,
                            VertexOffset = geometry.vertexOffset,
                            FirstInstance = geometry.firstInstance
                        }));
                }
            }

            var chunkIndexLists = new List<int>[chunks.Count];
            for (var i = 0; i < orderedPlanarEntries.Count; i++)
            {
                var chunkId = orderedPlanarEntries[i].ChunkId;
                (chunkIndexLists[chunkId] ??= []).Add(i);
            }
            orderedEntryIndicesByChunk = new int[chunks.Count][];
            for (var c = 0; c < chunks.Count; c++)
                orderedEntryIndicesByChunk[c] = chunkIndexLists[c]?.ToArray() ?? [];

            BuildFullOrderedCommandBuffers(cancellationToken);
        }

        private void BuildFullOrderedCommandBuffers(CancellationToken cancellationToken)
        {
            fullOrderedBatches.Clear();
            fullOrderedArrayCommands.Clear();
            fullOrderedElementCommands.Clear();
            OrderedDrawBatch? currentBatch = null;
            var splitByPlaneZ = hasMultiplePlanarZPlanes;
            foreach (var entry in orderedPlanarEntries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var planeZ = splitByPlaneZ ? entry.PlaneZ : 0f;
                if (entry.UsesIndices)
                    AppendOrderedElementCommand(ref currentBatch, entry.GeometryKey, entry.Layer, planeZ, splitByPlaneZ, fullOrderedBatches,
                        fullOrderedElementCommands, entry.ElementCommand);
                else
                    AppendOrderedArrayCommand(ref currentBatch, entry.GeometryKey, entry.Layer, planeZ, splitByPlaneZ, fullOrderedBatches,
                        fullOrderedArrayCommands, entry.ArrayCommand);

                if (entry.EdgeCommands is not { Length: > 0 } edgeCommands)
                    continue;

                foreach (var edge in edgeCommands)
                    AppendOrderedElementCommand(ref currentBatch, edge.Key, entry.Layer, planeZ, splitByPlaneZ, fullOrderedBatches,
                        fullOrderedElementCommands, edge.Command);
            }

            FinalizeOrderedBatchOffsets(fullOrderedBatches, fullOrderedArrayCommands.Count);
        }

        internal int ComputeLayerVisibilityGeneration(IReadOnlyList<Layer> layers) =>
            LayerVisibilityGeneration(layers);

        private static int LayerVisibilityGeneration(IReadOnlyList<Layer> layers)
        {
            var hash = layers.Count;
            foreach (var layer in layers)
            {
                hash = hash * 31 + (layer.Enable ? 1 : 0);
                hash = hash * 31 + (layer.Frozen ? 1 : 0);
                hash = hash * 31 + RuntimeHelpers.GetHashCode(layer);
            }
            return hash;
        }

        internal void CollectRayCandidates(
            Vec3 rayOrigin,
            Vec3 rayDirection,
            Func<AABB, float> toleranceForBounds,
            IReadOnlyList<Layer> currentLayers,
            List<SceneGeometry> output)
        {
            output.Clear();
            activeLayers.Clear();
            foreach (var layer in currentLayers)
                if (layer.Enable && !layer.Frozen)
                    activeLayers.Add(layer);

            if (root >= 0)
                VisitRay(root, rayOrigin, rayDirection, toleranceForBounds, output);

            foreach (var chunk in chunks)
            {
                if (!chunk.AlwaysVisible)
                    continue;
                foreach (var geometryId in chunk.GeometryIds)
                    AddRayCandidate(geometryId, rayOrigin, rayDirection, toleranceForBounds, output);
            }
        }

        // Keep the build working set contiguous: neither sorting nor bounds reduction needs
        // to follow references to millions of SceneGeometry objects at each tree level.
        private readonly struct BuildEntry(SceneGeometry geometry)
        {
            internal readonly AABB Bounds = geometry.AABB;
            internal readonly int Id = geometry.Id;
            internal readonly uint Elements = geometry.indexCount > 0 ? geometry.indexCount : geometry.vertexCount;
        }

        private readonly struct CenterComparer(int axis) : IComparer<BuildEntry>
        {
            public int Compare(BuildEntry left, BuildEntry right)
            {
                var compare = CenterComponent(left.Bounds, axis).CompareTo(CenterComponent(right.Bounds, axis));
                return compare != 0 ? compare : left.Id.CompareTo(right.Id);
            }
        }

        private int BuildNode(Span<BuildEntry> entries, int maxGeometryPerChunk, int maxElementsPerChunk,
            CancellationToken cancellationToken, int parentAxis = -1)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bounds = new AABB();
            long elementCount = 0;
            foreach (ref readonly var entry in entries)
            {
                bounds.Merge(entry.Bounds);
                elementCount += entry.Elements;
            }
            if (entries.Length <= maxGeometryPerChunk && elementCount <= maxElementsPerChunk || entries.Length == 1)
            {
                // A full sort at the parent used to define the order within each leaf.
                // Restore that exact order after partitioning. An unsplit root keeps input order.
                if (parentAxis >= 0)
                    entries.Sort(new CenterComparer(parentAxis));
                var chunk = CreateChunk(bounds, false);
                chunk.GeometryIds.EnsureCapacity(entries.Length);
                foreach (ref readonly var entry in entries)
                    chunk.GeometryIds.Add(entry.Id);
                var leafIndex = nodes.Count;
                nodes.Add(new Node { Bounds = bounds, Chunk = chunk });
                return leafIndex;
            }

            var size = bounds.Size();
            var axis = size.X >= size.Y && size.X >= size.Z ? 0 : size.Y >= size.Z ? 1 : 2;
            var middle = entries.Length / 2;
            PartitionAtMedian(entries, middle, new CenterComparer(axis), cancellationToken);
            var leftIndex = BuildNode(entries[..middle], maxGeometryPerChunk, maxElementsPerChunk, cancellationToken, axis);
            var rightIndex = BuildNode(entries[middle..], maxGeometryPerChunk, maxElementsPerChunk, cancellationToken, axis);
            var nodeIndex = nodes.Count;
            nodes.Add(new Node { Bounds = bounds, Left = leftIndex, Right = rightIndex });
            return nodeIndex;
        }

        private static void PartitionAtMedian(Span<BuildEntry> entries, int middle, CenterComparer comparer, CancellationToken cancellationToken)
        {
            // Each partition puts the pivot in its final position. The ID tie-break makes the
            // two halves unique even for coincident centers. Bound work on adversarial inputs.
            long budget = 4L * entries.Length;
            while (entries.Length > 24 && (budget -= entries.Length) >= 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var pivotIndex = entries.Length / 2;
                var pivot = entries[pivotIndex];
                entries[pivotIndex] = entries[^1];
                var split = 0;
                for (var i = 0; i < entries.Length - 1; i++)
                {
                    if (comparer.Compare(entries[i], pivot) >= 0)
                        continue;
                    (entries[i], entries[split]) = (entries[split], entries[i]);
                    split++;
                }
                entries[^1] = entries[split];
                entries[split] = pivot;
                if (middle == split || middle == split + 1)
                    return;
                if (middle < split)
                    entries = entries[..split];
                else
                {
                    entries = entries[(split + 1)..];
                    middle -= split + 1;
                }
            }
            entries.Sort(comparer);
        }

        private SpatialChunk CreateChunk(AABB bounds, bool alwaysVisible)
        {
            var chunk = new SpatialChunk { Id = chunks.Count, Bounds = bounds, AlwaysVisible = alwaysVisible };
            chunks.Add(chunk);
            return chunk;
        }

        private void BuildChunkBatches(IReadOnlyList<Layer> layers, CancellationToken cancellationToken = default)
        {
            var layerOrders = new Dictionary<Layer, int>(layers.Count, ReferenceEqualityComparer.Instance);
            for (var i = 0; i < layers.Count; i++)
                layerOrders.Add(layers[i], i);
            var chunkGeometry = new List<SceneGeometry>();
            foreach (var chunk in chunks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                chunkGeometry.Clear();
                foreach (var id in chunk.GeometryIds)
                {
                    var geometry = geometryById[id];
                    if (geometry.IsVisible && layerOrders.ContainsKey(layerByGeometryId[id]))
                        chunkGeometry.Add(geometry);
                }
                if (chunkGeometry.Count == 0)
                    continue;

                // Most spatial leaves of a tessellated model have just one batch. Preserve
                // leaf order and let AddBatch handle per-entity visibility and planar ranges.
                var first = chunkGeometry[0];
                var firstLayer = layerByGeometryId[first.Id];
                var firstKey = new DrawBatchKey(first.RenderState.CreateBatchKey(firstLayer), first.primitiveType, first.indexCount > 0);
                var uniform = !first.HasMeshEdges;
                for (var i = 1; uniform && i < chunkGeometry.Count; i++)
                {
                    var mesh = chunkGeometry[i];
                    uniform = !mesh.HasMeshEdges && ReferenceEquals(layerByGeometryId[mesh.Id], firstLayer) &&
                        mesh.primitiveType == firstKey.PrimitiveType && (mesh.indexCount > 0) == firstKey.UsesIndices &&
                        mesh.RenderState.CreateBatchKey(firstLayer) == firstKey.RenderKey;
                }
                if (uniform)
                {
                    chunk.AddBatch(firstLayer, layerOrders[firstLayer], firstKey, chunkGeometry);
                    continue;
                }

                for (var indexed = 0; indexed < 2; indexed++)
                for (var layerOrder = 0; layerOrder < layers.Count; layerOrder++)
                {
                    var usesIndices = indexed != 0;
                    var layer = layers[layerOrder];
                    var layerGeometry = chunkGeometry.Where(geometry => ReferenceEquals(layerByGeometryId[geometry.Id], layer));
                    var groups = layerGeometry
                        .Where(geometry => (geometry.indexCount > 0) == usesIndices)
                        .GroupBy(geometry => new DrawBatchKey(
                            geometry.RenderState.CreateBatchKey(layer),
                            geometry.primitiveType,
                            usesIndices))
                        .OrderBy(group => group.Key.RenderKey.LineType)
                        .ThenBy(group => group.Key.RenderKey.TextureIndex)
                        .ThenBy(group => group.Key.RenderKey.MaterialTextureIndex)
                        .ThenBy(group => group.Key.RenderKey.MaterialColor)
                        .ThenBy(group => group.Key.RenderKey.MaterialSpecularColor)
                        .ThenBy(group => group.Key.RenderKey.MaterialGloss)
                        .ThenBy(group => group.Key.PrimitiveType)
                        .ThenBy(group => group.Key.RenderKey.Role)
                        .ThenBy(group => group.Key.RenderKey.PointMarkerStyle)
                        .ThenBy(group => group.Key.RenderKey.HasMaterial)
                        .ThenBy(group => group.Key.RenderKey.MaterialHasTransparency)
                        .ThenBy(group => group.Key.RenderKey.HasTransparentInstance);
                    foreach (var group in groups)
                        chunk.AddBatch(layer, layerOrder, group.Key, group);

                    if (!usesIndices)
                        continue;

                    var edgeCandidates = new List<(DrawBatchKey Key, SceneGeometry Geometry)>();
                    foreach (var geometry in layerGeometry)
                    {
                        if (!geometry.HasMeshEdges ||
                            (!geometry.RenderState.IsFace3DFill && geometry.RenderState.EdgePolicy != GeometryEdgePolicy.Generate))
                            continue;

                        var baseKey = new DrawBatchKey(
                            geometry.RenderState.CreateBatchKey(layer) with
                            {
                                TextureIndex = -1,
                                MaterialTextureIndex = -1,
                                MaterialColor = 0,
                                MaterialSpecularColor = 0,
                                MaterialGloss = 0.5f,
                                HasMaterial = false,
                                MaterialHasTransparency = false,
                                Role = geometry.RenderState.IsFace3DFill ? GeometryRenderRole.Face3DOutline : GeometryRenderRole.Standard,
                                PointMarkerStyle = PointMarkerStyle.Native
                            },
                            GeometryPrimitive.Lines,
                            true,
                            DrawBatchKind.MeshEdges);
                        if (geometry.RenderState.Role == GeometryRenderRole.SurfaceMeshFill)
                        {
                            AddSurfaceEdgeCandidate(geometry, GeometryRenderRole.SurfaceMeshIsoline, geometry.edgeIndexCount);
                            AddSurfaceEdgeCandidate(geometry, GeometryRenderRole.SurfaceMeshFacetEdge, geometry.facetEdgeIndexCount);
                            AddSurfaceEdgeCandidate(geometry, GeometryRenderRole.SurfaceMeshSilhouetteEdge, geometry.silhouetteEdgeIndexCount);
                        }
                        else
                        {
                            edgeCandidates.Add((baseKey, geometry));
                        }

                        void AddSurfaceEdgeCandidate(SceneGeometry mesh, GeometryRenderRole role, uint indexCount)
                        {
                            if (indexCount < 2)
                                return;
                            var key = baseKey with
                            {
                                RenderKey = baseKey.RenderKey with { Role = role }
                            };
                            edgeCandidates.Add((key, mesh));
                        }
                    }

                    var edgeGroups = edgeCandidates
                        .GroupBy(item => item.Key)
                        .OrderBy(group => group.Key.RenderKey.LineType)
                        .ThenBy(group => group.Key.RenderKey.Role);
                    foreach (var group in edgeGroups)
                        chunk.AddBatch(layer, layerOrder, group.Key, group.Select(item => item.Geometry));
                }
            }

            sortedBatches.Clear();
            foreach (var chunk in chunks)
                sortedBatches.AddRange(chunk.Batches);
            sortedBatches.Sort(CompareBatches);
        }

        private static int CompareBatches(ChunkDrawBatch left, ChunkDrawBatch right)
        {
            var result = left.LayerOrder.CompareTo(right.LayerOrder);
            if (result == 0)
                result = ((byte)left.Key.Kind).CompareTo((byte)right.Key.Kind);
            if (result == 0)
                result = left.Key.UsesIndices.CompareTo(right.Key.UsesIndices);
            if (result == 0)
                result = ((int)left.Key.RenderKey.LineType).CompareTo((int)right.Key.RenderKey.LineType);
            if (result == 0)
                result = left.Key.RenderKey.TextureIndex.CompareTo(right.Key.RenderKey.TextureIndex);
            if (result == 0)
                result = left.Key.RenderKey.MaterialTextureIndex.CompareTo(right.Key.RenderKey.MaterialTextureIndex);
            if (result == 0)
                result = left.Key.RenderKey.MaterialColor.CompareTo(right.Key.RenderKey.MaterialColor);
            if (result == 0)
                result = left.Key.RenderKey.MaterialSpecularColor.CompareTo(right.Key.RenderKey.MaterialSpecularColor);
            if (result == 0)
                result = left.Key.RenderKey.MaterialGloss.CompareTo(right.Key.RenderKey.MaterialGloss);
            if (result == 0)
                result = ((int)left.Key.PrimitiveType).CompareTo((int)right.Key.PrimitiveType);
            if (result == 0)
                result = ((byte)left.Key.RenderKey.Role).CompareTo((byte)right.Key.RenderKey.Role);
            if (result == 0)
                result = ((byte)left.Key.RenderKey.PointMarkerStyle).CompareTo((byte)right.Key.RenderKey.PointMarkerStyle);
            if (result == 0)
                result = left.Key.RenderKey.HasMaterial.CompareTo(right.Key.RenderKey.HasMaterial);
            if (result == 0)
                result = left.Key.RenderKey.MaterialHasTransparency.CompareTo(right.Key.RenderKey.MaterialHasTransparency);
            if (result == 0)
                result = left.Key.RenderKey.HasTransparentInstance.CompareTo(right.Key.RenderKey.HasTransparentInstance);
            return result != 0 ? result : left.Chunk.Id.CompareTo(right.Chunk.Id);
        }

        private void Visit(int nodeIndex, ViewFrustum frustum, ref int visitedNodeCount)
        {
            var node = nodes[nodeIndex];
            visitedNodeCount++;
            if (!frustum.Intersects(node.Bounds))
                return;
            if (node.Chunk != null)
            {
                MarkVisible(node.Chunk);
                return;
            }
            Visit(node.Left, frustum, ref visitedNodeCount);
            Visit(node.Right, frustum, ref visitedNodeCount);
        }

        private void VisitRay(
            int nodeIndex,
            Vec3 rayOrigin,
            Vec3 rayDirection,
            Func<AABB, float> toleranceForBounds,
            List<SceneGeometry> output)
        {
            var node = nodes[nodeIndex];
            if (!RayIntersectsBounds(rayOrigin, rayDirection, node.Bounds, toleranceForBounds(node.Bounds)))
                return;

            if (node.Chunk != null)
            {
                foreach (var geometryId in node.Chunk.GeometryIds)
                    AddRayCandidate(geometryId, rayOrigin, rayDirection, toleranceForBounds, output);
                return;
            }

            VisitRay(node.Left, rayOrigin, rayDirection, toleranceForBounds, output);
            VisitRay(node.Right, rayOrigin, rayDirection, toleranceForBounds, output);
        }

        private void AddRayCandidate(
            int geometryId,
            Vec3 rayOrigin,
            Vec3 rayDirection,
            Func<AABB, float> toleranceForBounds,
            List<SceneGeometry> output)
        {
            if (!geometryById.TryGetValue(geometryId, out var geometry) ||
                !activeLayers.Contains(layerByGeometryId[geometryId]) ||
                !geometry.EntityRanges.Any(range => range.IsVisible))
                return;

            if (HasFiniteBounds(geometry.AABB) &&
                !RayIntersectsBounds(rayOrigin, rayDirection, geometry.AABB, toleranceForBounds(geometry.AABB)))
                return;

            output.Add(geometry);
        }

        private static bool RayIntersectsBounds(Vec3 origin, Vec3 direction, AABB bounds, float padding)
        {
            if (!HasFiniteBounds(bounds))
                return true;

            padding = float.IsFinite(padding) ? Math.Max(0f, padding) : 0f;
            var min = bounds.Min - new Vec3(padding);
            var max = bounds.Max + new Vec3(padding);
            var minimumDistance = 0f;
            var maximumDistance = float.PositiveInfinity;
            for (var axis = 0; axis < 3; axis++)
            {
                var originComponent = axis == 0 ? origin.X : axis == 1 ? origin.Y : origin.Z;
                var directionComponent = axis == 0 ? direction.X : axis == 1 ? direction.Y : direction.Z;
                var minComponent = axis == 0 ? min.X : axis == 1 ? min.Y : min.Z;
                var maxComponent = axis == 0 ? max.X : axis == 1 ? max.Y : max.Z;
                if (MathF.Abs(directionComponent) <= 1e-20f)
                {
                    if (originComponent < minComponent || originComponent > maxComponent)
                        return false;
                    continue;
                }

                var first = (minComponent - originComponent) / directionComponent;
                var second = (maxComponent - originComponent) / directionComponent;
                if (first > second)
                    (first, second) = (second, first);
                minimumDistance = Math.Max(minimumDistance, first);
                maximumDistance = Math.Min(maximumDistance, second);
                if (maximumDistance < minimumDistance)
                    return false;
            }

            return maximumDistance >= 0f;
        }

        private void MarkVisible(SpatialChunk chunk)
        {
            if (visibleChunkGeneration[chunk.Id] == generation)
                return;
            visibleChunkGeneration[chunk.Id] = generation;
            visibleChunks.Add(chunk);
        }

        private static float CenterComponent(AABB bounds, int axis)
        {
            var center = bounds.Center();
            return axis switch { 0 => center.X, 1 => center.Y, _ => center.Z };
        }

        internal static bool HasFiniteBounds(AABB bounds) =>
            bounds.IsValid &&
            float.IsFinite(bounds.Min.X) && float.IsFinite(bounds.Min.Y) && float.IsFinite(bounds.Min.Z) &&
            float.IsFinite(bounds.Max.X) && float.IsFinite(bounds.Max.Y) && float.IsFinite(bounds.Max.Z);

    }
}


