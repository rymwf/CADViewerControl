using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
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
        private readonly Vector3 normal;
        private readonly float distance;
        private readonly bool isFinite;

        internal FrustumPlane(float x, float y, float z, float distance)
        {
            var length = MathF.Sqrt(x * x + y * y + z * z);
            if (!float.IsFinite(length) || length <= 1e-20f)
            {
                normal = Vector3.Zero;
                this.distance = 0;
                isFinite = false;
                return;
            }
            normal = new Vector3(x, y, z) / length;
            this.distance = distance / length;
            isFinite = float.IsFinite(normal.X) && float.IsFinite(normal.Y) && float.IsFinite(normal.Z) && float.IsFinite(this.distance);
        }

        internal bool IsFinite => isFinite;

        internal bool ClipLine(Vector3 origin, Vector3 direction, ref double low, ref double high)
        {
            var value = Vector3.Dot(normal, origin) + distance;
            var slope = Vector3.Dot(normal, direction);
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
            var positive = new Vector3(
                normal.X >= 0 ? bounds.Max.X : bounds.Min.X,
                normal.Y >= 0 ? bounds.Max.Y : bounds.Min.Y,
                normal.Z >= 0 ? bounds.Max.Z : bounds.Min.Z);
            var signedDistance = Vector3.Dot(normal, positive) + distance;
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

        internal ViewFrustum(Matrix4 viewProjection)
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

        /// <summary>Clips a ray or line to the six finite view planes.</summary>
        internal bool ClipLine(
            Vector3 origin,
            Vector3 direction,
            bool bothDirections,
            out Vector3 start,
            out Vector3 end)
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
        internal int CommandOffsetBytes { get; set; }
        internal int CommandCount { get; set; }
        internal int FirstCommand { get; set; }
    }

    internal readonly record struct DrawBatchKey(
        GeometryRenderKey RenderKey,
        PrimitiveType PrimitiveType,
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
            var commands = geometries.ToArray();
            if (commands.Length == 0)
                return;

            var offset = key.UsesIndices ? ElementCommands.Count : ArrayCommands.Count;
            foreach (var geometry in commands)
            {
                if (key.Kind == DrawBatchKind.MeshEdges)
                {
                    if (geometry.EntityRanges.Count > 0 &&
                        !geometry.EntityRanges.Any(range => range.IsVisible && !range.IsPlanar2D))
                        continue;
                    ElementCommands.Add(new ChunkDrawElementsCommand
                    {
                        IndexCount = geometry.edgeIndexCount,
                        InstanceCount = geometry.instanceCount,
                        FirstIndex = geometry.edgeFirstIndex,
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

            Batches.Add(new ChunkDrawBatch
            {
                Chunk = this,
                Layer = layer,
                LayerOrder = layerOrder,
                Key = key,
                CommandOffsetBytes = key.UsesIndices
                    ? ArrayCommands.Count * Unsafe.SizeOf<ChunkDrawArraysCommand>() + offset * Unsafe.SizeOf<ChunkDrawElementsCommand>()
                    : offset * Unsafe.SizeOf<ChunkDrawArraysCommand>(),
                CommandCount = (key.UsesIndices ? ElementCommands.Count : ArrayCommands.Count) - offset
            });
            if (Batches[^1].CommandCount == 0)
                Batches.RemoveAt(Batches.Count - 1);
        }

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
        private readonly HashSet<Layer> activeLayers = new(ReferenceEqualityComparer.Instance);
        private Dictionary<int, SceneGeometry> geometryById = [];
        private Dictionary<int, Layer> layerByGeometryId = [];
        private int[] visibleChunkGeneration = [];
        private int generation;
        private int root = -1;

        private SceneSpatialIndex() { }

        internal IReadOnlyList<SpatialChunk> Chunks => chunks;

        internal static SceneSpatialIndex Build(
            IReadOnlyList<Layer> layers,
            int maxGeometryPerChunk = DefaultMaxGeometryPerChunk,
            int maxElementsPerChunk = DefaultMaxElementsPerChunk)
        {
            if (maxGeometryPerChunk < 1)
                throw new ArgumentOutOfRangeException(nameof(maxGeometryPerChunk));
            if (maxElementsPerChunk < 1)
                throw new ArgumentOutOfRangeException(nameof(maxElementsPerChunk));

            var allGeometry = layers.SelectMany(layer => layer.Drawables).ToArray();
            var validGeometry = allGeometry.Where(geometry => HasFiniteBounds(geometry.AABB)).ToList();
            var invalidGeometry = allGeometry.Where(geometry => !HasFiniteBounds(geometry.AABB)).ToArray();
            var index = new SceneSpatialIndex();
            index.geometryById = allGeometry.ToDictionary(geometry => geometry.Id);
            index.layerByGeometryId = layers
                .SelectMany(layer => layer.Drawables.Select(geometry => (geometry.Id, Layer: layer)))
                .ToDictionary(pair => pair.Id, pair => pair.Layer);
            if (validGeometry.Count > 0)
                index.root = index.BuildNode(validGeometry, maxGeometryPerChunk, maxElementsPerChunk);

            if (invalidGeometry.Length > 0)
            {
                var fallback = index.CreateChunk(new AABB(), true);
                foreach (var geometry in invalidGeometry)
                    fallback.GeometryIds.Add(geometry.Id);
            }

            index.visibleChunkGeneration = new int[index.chunks.Count];
            index.BuildChunkBatches(layers);
            return index;
        }

        /// <summary>Rebuilds draw commands from entity visibility without rebuilding the BVH.</summary>
        internal void RebuildDrawBatches(IReadOnlyList<Layer> layers)
        {
            foreach (var chunk in chunks)
                chunk.ClearDrawData();
            BuildChunkBatches(layers);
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
            foreach (var layer in currentLayers)
                if (layer.Enable && !layer.Frozen)
                    activeLayers.Add(layer);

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
        /// </summary>
        internal void CollectVisibleOrderedBatches(
            ViewFrustum frustum,
            IReadOnlyList<Layer> currentLayers,
            List<OrderedDrawBatch> output,
            List<ChunkDrawArraysCommand> arrayCommands,
            List<ChunkDrawElementsCommand> elementCommands)
        {
            output.Clear();
            arrayCommands.Clear();
            elementCommands.Clear();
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

            var orderedRanges = new List<(SceneGeometry Geometry, Layer Layer, EntityGeometryRange Range, EntityDrawOrderKey Key, int RangeOrder)>();
            foreach (var chunk in visibleChunks)
            foreach (var geometryId in chunk.GeometryIds)
            {
                if (!geometryById.TryGetValue(geometryId, out var geometry) ||
                    !layerByGeometryId.TryGetValue(geometryId, out var layer) ||
                    !activeLayers.Contains(layer) || geometry.EntityRanges.Count == 0)
                    continue;

                for (var rangeIndex = 0; rangeIndex < geometry.EntityRanges.Count; rangeIndex++)
                {
                    var range = geometry.EntityRanges[rangeIndex];
                    if (!range.IsVisible || !range.IsPlanar2D || range.DrawOrderKey is not { } drawOrderKey)
                        continue;
                    if (frustum.IsValid && HasFiniteBounds(range.Bounds) && !frustum.Intersects(range.Bounds))
                        continue;
                    if (range.IndexCount == 0 && range.VertexCount == 0)
                        continue;

                    orderedRanges.Add((geometry, layer, range, drawOrderKey, rangeIndex));
                }
            }

            orderedRanges.Sort((left, right) =>
            {
                var compare = left.Key.CompareTo(right.Key);
                if (compare == 0)
                    compare = left.Geometry.Id.CompareTo(right.Geometry.Id);
                if (compare == 0)
                    compare = left.RangeOrder.CompareTo(right.RangeOrder);
                return compare;
            });

            OrderedDrawBatch? currentBatch = null;
            void AddOrderedCommand(DrawBatchKey key, Layer layer, Action appendCommand)
            {
                if (currentBatch == null || currentBatch.Key != key)
                {
                    currentBatch = new OrderedDrawBatch
                    {
                        Layer = layer,
                        Key = key,
                        FirstCommand = key.UsesIndices ? elementCommands.Count : arrayCommands.Count
                    };
                    output.Add(currentBatch);
                }

                appendCommand();
                currentBatch.CommandCount++;
            }

            foreach (var item in orderedRanges)
            {
                var usesIndices = item.Range.IndexCount > 0;
                var key = new DrawBatchKey(
                    item.Geometry.RenderState.CreateBatchKey(item.Layer),
                    item.Geometry.primitiveType,
                    usesIndices);

                if (usesIndices)
                {
                    AddOrderedCommand(key, item.Layer, () => elementCommands.Add(new ChunkDrawElementsCommand
                    {
                        IndexCount = item.Range.IndexCount,
                        InstanceCount = item.Geometry.instanceCount,
                        FirstIndex = item.Geometry.firstIndex + item.Range.FirstIndex,
                        VertexOffset = item.Geometry.vertexOffset,
                        FirstInstance = item.Geometry.firstInstance
                    }));
                }
                else
                {
                    AddOrderedCommand(key, item.Layer, () => arrayCommands.Add(new ChunkDrawArraysCommand
                    {
                        VertexCount = item.Range.VertexCount,
                        InstanceCount = item.Geometry.instanceCount,
                        FirstVertex = (uint)item.Geometry.vertexOffset + item.Range.FirstVertex,
                        FirstInstance = item.Geometry.firstInstance
                    }));
                }

                if (!item.Geometry.HasMeshEdges || item.Geometry.RenderState.EdgePolicy != GeometryEdgePolicy.Generate)
                    continue;

                var edgeKey = new DrawBatchKey(
                    item.Geometry.RenderState.CreateBatchKey(item.Layer) with
                    {
                        TextureIndex = -1,
                        Role = GeometryRenderRole.Standard,
                        PointMarkerStyle = PointMarkerStyle.Native
                    },
                    PrimitiveType.Lines,
                    true,
                    DrawBatchKind.MeshEdges);
                AddOrderedCommand(edgeKey, item.Layer, () => elementCommands.Add(new ChunkDrawElementsCommand
                {
                    IndexCount = item.Geometry.edgeIndexCount,
                    InstanceCount = item.Geometry.instanceCount,
                    FirstIndex = item.Geometry.edgeFirstIndex,
                    VertexOffset = item.Geometry.vertexOffset,
                    FirstInstance = item.Geometry.firstInstance
                }));
            }

            var arrayBytes = arrayCommands.Count * Unsafe.SizeOf<ChunkDrawArraysCommand>();
            foreach (var batch in output)
            {
                batch.CommandOffsetBytes = batch.Key.UsesIndices
                    ? arrayBytes + batch.FirstCommand * Unsafe.SizeOf<ChunkDrawElementsCommand>()
                    : batch.FirstCommand * Unsafe.SizeOf<ChunkDrawArraysCommand>();
            }
        }

        internal void CollectRayCandidates(
            Vector3 rayOrigin,
            Vector3 rayDirection,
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

        private int BuildNode(List<SceneGeometry> geometries, int maxGeometryPerChunk, int maxElementsPerChunk)
        {
            var bounds = BoundsOf(geometries);
            var elementCount = geometries.Sum(geometry => (long)(geometry.indexCount > 0 ? geometry.indexCount : geometry.vertexCount));
            if (geometries.Count <= maxGeometryPerChunk && elementCount <= maxElementsPerChunk || geometries.Count == 1)
            {
                var chunk = CreateChunk(bounds, false);
                foreach (var geometry in geometries)
                    chunk.GeometryIds.Add(geometry.Id);
                var leafIndex = nodes.Count;
                nodes.Add(new Node { Bounds = bounds, Chunk = chunk });
                return leafIndex;
            }

            var size = bounds.Size();
            var axis = size.X >= size.Y && size.X >= size.Z ? 0 : size.Y >= size.Z ? 1 : 2;
            geometries.Sort((left, right) =>
            {
                var compare = CenterComponent(left.AABB, axis).CompareTo(CenterComponent(right.AABB, axis));
                return compare != 0 ? compare : left.Id.CompareTo(right.Id);
            });

            // Median splitting remains balanced even when many entities share the same center.
            var middle = geometries.Count / 2;
            var leftIndex = BuildNode(geometries.GetRange(0, middle), maxGeometryPerChunk, maxElementsPerChunk);
            var rightIndex = BuildNode(geometries.GetRange(middle, geometries.Count - middle), maxGeometryPerChunk, maxElementsPerChunk);
            var nodeIndex = nodes.Count;
            nodes.Add(new Node { Bounds = bounds, Left = leftIndex, Right = rightIndex });
            return nodeIndex;
        }

        private SpatialChunk CreateChunk(AABB bounds, bool alwaysVisible)
        {
            var chunk = new SpatialChunk { Id = chunks.Count, Bounds = bounds, AlwaysVisible = alwaysVisible };
            chunks.Add(chunk);
            return chunk;
        }

        private void BuildChunkBatches(IReadOnlyList<Layer> layers)
        {
            foreach (var chunk in chunks)
            {
                var chunkGeometry = chunk.GeometryIds.Select(id => geometryById[id]).ToArray();
                for (var indexed = 0; indexed < 2; indexed++)
                for (var layerOrder = 0; layerOrder < layers.Count; layerOrder++)
                {
                    var usesIndices = indexed != 0;
                    var layer = layers[layerOrder];
                    var layerGeometry = chunkGeometry
                        .Where(geometry => geometry.IsVisible && ReferenceEquals(layerByGeometryId[geometry.Id], layer));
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
                        .ThenBy(group => group.Key.RenderKey.HasMaterial);
                    foreach (var group in groups)
                        chunk.AddBatch(layer, layerOrder, group.Key, group);

                    if (!usesIndices)
                        continue;

                    var edgeGroups = layerGeometry
                        .Where(geometry => geometry.HasMeshEdges && geometry.RenderState.EdgePolicy == GeometryEdgePolicy.Generate)
                        .GroupBy(geometry => new DrawBatchKey(
                            geometry.RenderState.CreateBatchKey(layer) with
                            {
                                TextureIndex = -1,
                                MaterialTextureIndex = -1,
                                MaterialColor = 0,
                                MaterialSpecularColor = 0,
                                MaterialGloss = 0.5f,
                                HasMaterial = false,
                                Role = GeometryRenderRole.Standard,
                                PointMarkerStyle = PointMarkerStyle.Native
                            },
                            PrimitiveType.Lines,
                            true,
                            DrawBatchKind.MeshEdges))
                        .OrderBy(group => group.Key.RenderKey.LineType);
                    foreach (var group in edgeGroups)
                        chunk.AddBatch(layer, layerOrder, group.Key, group);
                }
            }
        }

        private static int CompareBatches(ChunkDrawBatch left, ChunkDrawBatch right)
        {
            var result = left.LayerOrder.CompareTo(right.LayerOrder);
            if (result == 0)
                result = left.Key.Kind.CompareTo(right.Key.Kind);
            if (result == 0)
                result = left.Key.UsesIndices.CompareTo(right.Key.UsesIndices);
            if (result == 0)
                result = left.Key.RenderKey.LineType.CompareTo(right.Key.RenderKey.LineType);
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
                result = left.Key.PrimitiveType.CompareTo(right.Key.PrimitiveType);
            if (result == 0)
                result = left.Key.RenderKey.Role.CompareTo(right.Key.RenderKey.Role);
            if (result == 0)
                result = left.Key.RenderKey.PointMarkerStyle.CompareTo(right.Key.RenderKey.PointMarkerStyle);
            if (result == 0)
                result = left.Key.RenderKey.HasMaterial.CompareTo(right.Key.RenderKey.HasMaterial);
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
            Vector3 rayOrigin,
            Vector3 rayDirection,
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
            Vector3 rayOrigin,
            Vector3 rayDirection,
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

        private static bool RayIntersectsBounds(Vector3 origin, Vector3 direction, AABB bounds, float padding)
        {
            if (!HasFiniteBounds(bounds))
                return true;

            padding = float.IsFinite(padding) ? Math.Max(0f, padding) : 0f;
            var min = bounds.Min - new Vector3(padding);
            var max = bounds.Max + new Vector3(padding);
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

        private static AABB BoundsOf(IEnumerable<SceneGeometry> geometries)
        {
            var result = new AABB();
            foreach (var geometry in geometries)
                result.Merge(geometry.AABB);
            return result;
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


