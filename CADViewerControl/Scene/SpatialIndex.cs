using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using System.Runtime.CompilerServices;

using CadViewer3D.Mathematics;
using GpuBuffer = CadViewer3D.Render.Buffer;
using GraphicsPipeline = CadViewer3D.Render.GraphicsPipeline;
using PipelineManager = CadViewer3D.Render.PipelineManager;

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

    internal readonly record struct DrawBatchKey(
        LineType LineType,
        PrimitiveType PrimitiveType,
        int TextureIndex,
        bool UsesIndices,
        DrawBatchKind Kind = DrawBatchKind.Geometry,
        bool KeepFilledInWireframe = false);

    internal sealed class ChunkDrawBatch
    {
        internal required SpatialChunk Chunk { get; init; }
        internal required Layer Layer { get; init; }
        internal required int LayerOrder { get; init; }
        internal required DrawBatchKey Key { get; init; }
        internal int CommandOffsetBytes { get; init; }
        internal int CommandCount { get; init; }
    }

    internal sealed class SpatialChunk : IDisposable
    {
        private readonly List<ChunkDrawArraysCommand> arrayCommands = [];
        private readonly List<ChunkDrawElementsCommand> elementCommands = [];
        private readonly GpuBuffer indirectCommands = new();

        internal int Id { get; init; }
        internal AABB Bounds { get; init; }
        internal bool AlwaysVisible { get; init; }
        internal List<int> MeshIds { get; } = [];
        internal List<ChunkDrawBatch> Batches { get; } = [];
        internal int MeshCount => MeshIds.Count;

        internal void ClearDrawData()
        {
            Batches.Clear();
            arrayCommands.Clear();
            elementCommands.Clear();
        }

        internal void AddBatch(Layer layer, int layerOrder, DrawBatchKey key, IEnumerable<Mesh> meshes)
        {
            var commands = meshes.ToArray();
            if (commands.Length == 0)
                return;

            var offset = key.UsesIndices ? elementCommands.Count : arrayCommands.Count;
            foreach (var mesh in commands)
            {
                if (key.UsesIndices)
                {
                    var useEdges = key.Kind == DrawBatchKind.MeshEdges;
                    elementCommands.Add(new ChunkDrawElementsCommand
                    {
                        IndexCount = useEdges ? mesh.edgeIndexCount : mesh.indexCount,
                        InstanceCount = mesh.instanceCount,
                        FirstIndex = useEdges ? mesh.edgeFirstIndex : mesh.firstIndex,
                        VertexOffset = mesh.vertexOffset,
                        FirstInstance = mesh.firstInstance
                    });
                }
                else
                {
                    arrayCommands.Add(new ChunkDrawArraysCommand
                    {
                        VertexCount = mesh.vertexCount,
                        InstanceCount = mesh.instanceCount,
                        FirstVertex = (uint)mesh.vertexOffset,
                        FirstInstance = mesh.firstInstance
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
                    ? arrayCommands.Count * Unsafe.SizeOf<ChunkDrawArraysCommand>() + offset * Unsafe.SizeOf<ChunkDrawElementsCommand>()
                    : offset * Unsafe.SizeOf<ChunkDrawArraysCommand>(),
                CommandCount = commands.Length
            });
        }

        internal void UploadCommands()
        {
            var elementOffset = arrayCommands.Count * Unsafe.SizeOf<ChunkDrawArraysCommand>();
            var totalSize = elementOffset + elementCommands.Count * Unsafe.SizeOf<ChunkDrawElementsCommand>();
            if (totalSize == 0)
                return;

            indirectCommands.Allocate(totalSize);
            indirectCommands.Update(arrayCommands);
            indirectCommands.Update(elementCommands, elementOffset);
        }

        internal void Draw(ChunkDrawBatch batch, int[] vbos, int ibo, int textureHandle, ref GraphicsPipeline? boundPipeline)
        {
            var pipeline = PipelineManager.GetPipeline(batch.Key.LineType, batch.Key.PrimitiveType, textureHandle != 0);
            if (!ReferenceEquals(boundPipeline, pipeline))
            {
                boundPipeline = pipeline;
                pipeline.Bind(vbos);
            }

            GL.ActiveTexture(TextureUnit.Texture0);
            GL.BindTexture(TextureTarget.Texture2D, textureHandle);
            GL.BindBuffer(BufferTarget.DrawIndirectBuffer, indirectCommands.Handle);
            if (batch.Key.UsesIndices)
            {
                GL.BindBuffer(BufferTarget.ElementArrayBuffer, ibo);
                GL.MultiDrawElementsIndirect(batch.Key.PrimitiveType, DrawElementsType.UnsignedShort,
                    (IntPtr)batch.CommandOffsetBytes, batch.CommandCount, Unsafe.SizeOf<ChunkDrawElementsCommand>());
            }
            else
            {
                GL.MultiDrawArraysIndirect(batch.Key.PrimitiveType,
                    (IntPtr)batch.CommandOffsetBytes, batch.CommandCount, Unsafe.SizeOf<ChunkDrawArraysCommand>());
            }
        }

        public void Dispose()
        {
            indirectCommands.Dispose();
        }
    }

    internal sealed class SceneSpatialIndex : IDisposable
    {
        internal const int DefaultMaxMeshesPerChunk = 64;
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
        private int[] visibleChunkGeneration = [];
        private int generation;
        private int root = -1;

        private SceneSpatialIndex() { }

        internal IReadOnlyList<SpatialChunk> Chunks => chunks;

        internal static SceneSpatialIndex Build(
            IReadOnlyList<Layer> layers,
            int maxMeshesPerChunk = DefaultMaxMeshesPerChunk,
            int maxElementsPerChunk = DefaultMaxElementsPerChunk)
        {
            if (maxMeshesPerChunk < 1)
                throw new ArgumentOutOfRangeException(nameof(maxMeshesPerChunk));
            if (maxElementsPerChunk < 1)
                throw new ArgumentOutOfRangeException(nameof(maxElementsPerChunk));

            var allMeshes = layers.SelectMany(layer => layer.Meshes).ToArray();
            var validMeshes = allMeshes.Where(mesh => HasFiniteBounds(mesh.AABB)).ToList();
            var invalidMeshes = allMeshes.Where(mesh => !HasFiniteBounds(mesh.AABB)).ToArray();
            var index = new SceneSpatialIndex();
            if (validMeshes.Count > 0)
                index.root = index.BuildNode(validMeshes, maxMeshesPerChunk, maxElementsPerChunk);

            if (invalidMeshes.Length > 0)
            {
                var fallback = index.CreateChunk(new AABB(), true);
                foreach (var mesh in invalidMeshes)
                    fallback.MeshIds.Add(mesh.Id);
            }

            index.visibleChunkGeneration = new int[index.chunks.Count];
            index.BuildChunkBatches(layers, allMeshes);
            return index;
        }

        /// <summary>
        /// Rebuilds CPU-side indirect draw batches from current mesh Visible flags without rebuilding the BVH.
        /// Call <see cref="UploadAllChunkCommands"/> when a GL context is available.
        /// </summary>
        internal void RebuildDrawBatches(IReadOnlyList<Layer> layers)
        {
            var allMeshes = layers.SelectMany(layer => layer.Meshes).ToArray();
            foreach (var chunk in chunks)
                chunk.ClearDrawData();
            BuildChunkBatches(layers, allMeshes);
        }

        internal void UploadAllChunkCommands()
        {
            foreach (var chunk in chunks)
                chunk.UploadCommands();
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

        private int BuildNode(List<Mesh> meshes, int maxMeshesPerChunk, int maxElementsPerChunk)
        {
            var bounds = BoundsOf(meshes);
            var elementCount = meshes.Sum(mesh => (long)(mesh.indexCount > 0 ? mesh.indexCount : mesh.vertexCount));
            if (meshes.Count <= maxMeshesPerChunk && elementCount <= maxElementsPerChunk || meshes.Count == 1)
            {
                var chunk = CreateChunk(bounds, false);
                foreach (var mesh in meshes)
                    chunk.MeshIds.Add(mesh.Id);
                var leafIndex = nodes.Count;
                nodes.Add(new Node { Bounds = bounds, Chunk = chunk });
                return leafIndex;
            }

            var size = bounds.Size();
            var axis = size.X >= size.Y && size.X >= size.Z ? 0 : size.Y >= size.Z ? 1 : 2;
            meshes.Sort((left, right) =>
            {
                var compare = CenterComponent(left.AABB, axis).CompareTo(CenterComponent(right.AABB, axis));
                return compare != 0 ? compare : left.Id.CompareTo(right.Id);
            });

            // Median splitting remains balanced even when many entities share the same center.
            var middle = meshes.Count / 2;
            var leftIndex = BuildNode(meshes.GetRange(0, middle), maxMeshesPerChunk, maxElementsPerChunk);
            var rightIndex = BuildNode(meshes.GetRange(middle, meshes.Count - middle), maxMeshesPerChunk, maxElementsPerChunk);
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

        private void BuildChunkBatches(IReadOnlyList<Layer> layers, IReadOnlyList<Mesh> meshes)
        {
            var meshById = meshes.ToDictionary(mesh => mesh.Id);
            foreach (var chunk in chunks)
            {
                var chunkMeshes = chunk.MeshIds.Select(id => meshById[id]).ToArray();
                for (var indexed = 0; indexed < 2; indexed++)
                for (var layerOrder = 0; layerOrder < layers.Count; layerOrder++)
                {
                    var usesIndices = indexed != 0;
                    var layer = layers[layerOrder];
                    var layerMeshes = chunkMeshes
                        .Where(mesh => mesh.Visible && ReferenceEquals(mesh.Layer, layer));
                    var groups = layerMeshes
                        .Where(mesh => (mesh.indexCount > 0) == usesIndices)
                        .GroupBy(mesh => new DrawBatchKey(
                            mesh.LineType,
                            mesh.primitiveType,
                            mesh.TextureIndex,
                            usesIndices,
                            DrawBatchKind.Geometry,
                            mesh.KeepFilledInWireframe))
                        .OrderBy(group => group.Key.LineType)
                        .ThenBy(group => group.Key.TextureIndex)
                        .ThenBy(group => group.Key.PrimitiveType)
                        .ThenBy(group => group.Key.KeepFilledInWireframe);
                    foreach (var group in groups)
                        chunk.AddBatch(layer, layerOrder, group.Key, group);

                    if (!usesIndices)
                        continue;

                    var edgeGroups = layerMeshes
                        .Where(mesh => mesh.HasMeshEdges && !mesh.KeepFilledInWireframe)
                        .GroupBy(mesh => new DrawBatchKey(
                            mesh.LineType,
                            PrimitiveType.Lines,
                            -1,
                            true,
                            DrawBatchKind.MeshEdges))
                        .OrderBy(group => group.Key.LineType);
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
                result = left.Key.LineType.CompareTo(right.Key.LineType);
            if (result == 0)
                result = left.Key.TextureIndex.CompareTo(right.Key.TextureIndex);
            if (result == 0)
                result = left.Key.PrimitiveType.CompareTo(right.Key.PrimitiveType);
            if (result == 0)
                result = left.Key.KeepFilledInWireframe.CompareTo(right.Key.KeepFilledInWireframe);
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

        private void MarkVisible(SpatialChunk chunk)
        {
            if (visibleChunkGeneration[chunk.Id] == generation)
                return;
            visibleChunkGeneration[chunk.Id] = generation;
            visibleChunks.Add(chunk);
        }

        private static AABB BoundsOf(IEnumerable<Mesh> meshes)
        {
            var result = new AABB();
            foreach (var mesh in meshes)
                result.Merge(mesh.AABB);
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

        public void Dispose()
        {
            foreach (var chunk in chunks)
                chunk.Dispose();
        }
    }
}


