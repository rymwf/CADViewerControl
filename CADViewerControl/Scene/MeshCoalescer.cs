using OpenTK.Graphics.OpenGL;
using System.Threading;
using CadViewer3D.Mathematics;

namespace CadViewer3D.Scene
{
    /// <summary>
    /// Packs many small line meshes into fewer drawables so spatial-index build and MultiDraw
    /// stay tractable on dense 2D drawings. LineStrip/LineLoop become Lines so strips are not
    /// incorrectly joined. Indexed/textured/instanced meshes are copied unchanged.
    /// </summary>
    internal static class MeshCoalescer
    {
        /// <summary>Soft cap per coalesced mesh; keeps frustum chunks from becoming whole-layer blobs.</summary>
        internal const int DefaultMaxVerticesPerMesh = 16384;

        private readonly record struct StyleKey(LineType LineType, uint Color, float LineWidth);

        internal static void Coalesce(
            Scene scene,
            int maxVerticesPerMesh = DefaultMaxVerticesPerMesh,
            CancellationToken cancellationToken = default)
        {
            if (maxVerticesPerMesh < 2)
                throw new ArgumentOutOfRangeException(nameof(maxVerticesPerMesh));

            var sourceVertices = scene.Vertices;
            var sourceIndices = scene.Indices;
            var sourceInstances = scene.InstanceAttributes;
            if (sourceVertices.Count == 0)
                return;

            var newVertices = new List<Vertex>(sourceVertices.Count);
            var newIndices = new List<ushort>(sourceIndices.Count);
            var newInstances = new List<InstanceAttribute>(Math.Max(16, sourceInstances.Count / 8));

            foreach (var layer in scene.Layers)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var originalMeshes = layer.Meshes.ToArray();
                layer.Meshes.Clear();

                var mergeGroups = new Dictionary<StyleKey, List<Mesh>>();
                var groupOrder = new List<StyleKey>();
                var passthrough = new List<Mesh>();

                foreach (var mesh in originalMeshes)
                {
                    if (!IsMergeCandidate(mesh, sourceInstances))
                    {
                        passthrough.Add(mesh);
                        continue;
                    }

                    var instance = sourceInstances[(int)mesh.firstInstance];
                    var key = new StyleKey(mesh.LineType, instance.Color, instance.LineWidth);
                    if (!mergeGroups.TryGetValue(key, out var list))
                    {
                        list = [];
                        mergeGroups[key] = list;
                        groupOrder.Add(key);
                    }
                    list.Add(mesh);
                }

                foreach (var mesh in passthrough)
                    CopyMeshUnchanged(layer, mesh, sourceVertices, sourceIndices, sourceInstances,
                        newVertices, newIndices, newInstances);

                foreach (var key in groupOrder)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    PackGroup(
                        layer,
                        mergeGroups[key],
                        key,
                        maxVerticesPerMesh,
                        sourceVertices,
                        sourceInstances,
                        newVertices,
                        newIndices,
                        newInstances);
                }
            }

            scene.Vertices = newVertices;
            scene.Indices = newIndices;
            scene.InstanceAttributes = newInstances;
        }

        private static bool IsMergeCandidate(Mesh mesh, List<InstanceAttribute> instances)
        {
            if (mesh.IsInfiniteLine || mesh.TextureIndex >= 0 || mesh.HasMeshEdges || mesh.instanceCount != 1 || mesh.indexCount > 0)
                return false;
            if (mesh.firstInstance >= (uint)instances.Count)
                return false;

            return mesh.primitiveType is PrimitiveType.Lines or PrimitiveType.LineStrip or PrimitiveType.LineLoop;
        }

        private static int EstimatePackedVertexCount(Mesh mesh)
        {
            var count = (int)mesh.vertexCount;
            if (count <= 0)
                return 0;

            return mesh.primitiveType switch
            {
                PrimitiveType.Lines => count & ~1,
                PrimitiveType.LineStrip => count < 2 ? 0 : (count - 1) * 2,
                PrimitiveType.LineLoop => count < 2 ? 0 : count * 2,
                _ => 0
            };
        }

        private static void PackGroup(
            Layer layer,
            List<Mesh> meshes,
            StyleKey key,
            int maxVerticesPerMesh,
            List<Vertex> sourceVertices,
            List<InstanceAttribute> sourceInstances,
            List<Vertex> newVertices,
            List<ushort> newIndices,
            List<InstanceAttribute> newInstances)
        {
            var run = new List<Mesh>();
            var runVerts = 0;

            void FlushRun()
            {
                if (run.Count == 0)
                    return;

                if (run.Count == 1)
                {
                    // Keep a lone mesh so single-entity SceneEntity mapping survives.
                    CopyMeshUnchanged(layer, run[0], sourceVertices, sourceIndices: null, sourceInstances,
                        newVertices, newIndices, newInstances);
                }
                else
                {
                    // Keep per-entity vertex spans so coalescing retains picking and visibility behavior.
                    EmitPackedLines(layer, run, key, sourceVertices, newVertices, newInstances);
                }

                run.Clear();
                runVerts = 0;
            }

            foreach (var mesh in meshes)
            {
                var packed = EstimatePackedVertexCount(mesh);
                if (packed == 0)
                    continue;

                if (run.Count > 0 && runVerts + packed > maxVerticesPerMesh)
                    FlushRun();

                if (packed > maxVerticesPerMesh)
                {
                    // Oversized single mesh: emit alone (may exceed soft cap).
                    run.Add(mesh);
                    FlushRun();
                    continue;
                }

                run.Add(mesh);
                runVerts += packed;
            }

            FlushRun();
        }

        private static void CopyMeshUnchanged(
            Layer layer,
            Mesh mesh,
            List<Vertex> sourceVertices,
            List<ushort>? sourceIndices,
            List<InstanceAttribute> sourceInstances,
            List<Vertex> newVertices,
            List<ushort> newIndices,
            List<InstanceAttribute> newInstances)
        {
            var instance = sourceInstances[(int)mesh.firstInstance];
            var copy = new Mesh(layer)
            {
                SceneEntityId = mesh.SceneEntityId,
                EntityHandle = mesh.EntityHandle,
                primitiveType = mesh.primitiveType,
                TextureIndex = mesh.TextureIndex,
                LineType = mesh.AssignedLineType,
                ColorIsByBlock = mesh.ColorIsByBlock,
                ColorIsByLayer = mesh.ColorIsByLayer,
                LineWidthIsByBlock = mesh.LineWidthIsByBlock,
                LineWidthIsByLayer = mesh.LineWidthIsByLayer,
                LineTypeIsByBlock = mesh.LineTypeIsByBlock,
                TransparencyFollowsLayer = mesh.TransparencyFollowsLayer,
                KeepFilledInWireframe = mesh.KeepFilledInWireframe,
                IsWipeout = mesh.IsWipeout,
                IsFace3DFill = mesh.IsFace3DFill,
                UsesAutoCadPointStyle = mesh.UsesAutoCadPointStyle,
                GenerateMeshEdges = mesh.GenerateMeshEdges,
                IsInfiniteLine = mesh.IsInfiniteLine,
                InfiniteLineOrigin = mesh.InfiniteLineOrigin,
                InfiniteLineDirection = mesh.InfiniteLineDirection,
                InfiniteLineBothDirections = mesh.InfiniteLineBothDirections,
                vertexOffset = newVertices.Count,
                firstIndex = (uint)newIndices.Count,
                firstInstance = (uint)newInstances.Count,
                instanceCount = mesh.instanceCount,
                AABB = mesh.AABB
            };

            foreach (var range in mesh.PickRanges)
                copy.PickRanges.Add(new MeshPickRange(range.SceneEntityId, range.FirstVertex, range.VertexCount, range.Bounds)
                {
                    Visible = range.Visible
                });

            for (var i = 0; i < mesh.vertexCount; i++)
                newVertices.Add(sourceVertices[mesh.vertexOffset + i]);
            copy.vertexCount = mesh.vertexCount;

            if (mesh.indexCount > 0)
            {
                if (sourceIndices == null)
                    throw new InvalidOperationException("Indexed mesh copy requires source index buffer.");
                for (var i = 0; i < mesh.indexCount; i++)
                    newIndices.Add(sourceIndices[(int)mesh.firstIndex + i]);
                copy.indexCount = mesh.indexCount;
            }

            newInstances.Add(instance);
            layer.Meshes.Add(copy);
        }

        private static void EmitPackedLines(
            Layer layer,
            List<Mesh> meshes,
            StyleKey key,
            List<Vertex> sourceVertices,
            List<Vertex> newVertices,
            List<InstanceAttribute> newInstances)
        {
            var packed = new Mesh(layer)
            {
                SceneEntityId = -1,
                EntityHandle = null,
                primitiveType = PrimitiveType.Lines,
                TextureIndex = -1,
                LineType = key.LineType,
                vertexOffset = newVertices.Count,
                firstInstance = (uint)newInstances.Count,
                instanceCount = 1
            };

            foreach (var mesh in meshes)
            {
                var firstVertex = (uint)(newVertices.Count - packed.vertexOffset);
                var bounds = new AABB();
                AppendAsLines(mesh, sourceVertices, newVertices, ref bounds);
                var vertexCount = (uint)(newVertices.Count - packed.vertexOffset) - firstVertex;
                packed.AABB.Merge(bounds);
                if (mesh.SceneEntityId >= 0 && vertexCount > 0)
                    packed.PickRanges.Add(new MeshPickRange(mesh.SceneEntityId, firstVertex, vertexCount, bounds));
            }

            packed.vertexCount = (uint)(newVertices.Count - packed.vertexOffset);
            if (packed.vertexCount < 2)
                return;

            newInstances.Add(new InstanceAttribute
            {
                Color = key.Color,
                LineWidth = key.LineWidth,
                primitiveType = (int)PrimitiveType.Lines
            });
            layer.Meshes.Add(packed);
        }

        private static void AppendAsLines(Mesh mesh, List<Vertex> sourceVertices, List<Vertex> destination, ref AABB bounds)
        {
            var offset = mesh.vertexOffset;
            var count = (int)mesh.vertexCount;
            if (count <= 0)
                return;

            switch (mesh.primitiveType)
            {
                case PrimitiveType.Lines:
                    count &= ~1;
                    for (var i = 0; i < count; i++)
                    {
                        var vertex = sourceVertices[offset + i];
                        destination.Add(vertex);
                        bounds.Merge(vertex.Position);
                    }
                    break;

                case PrimitiveType.LineStrip:
                    for (var i = 1; i < count; i++)
                    {
                        var a = sourceVertices[offset + i - 1];
                        var b = sourceVertices[offset + i];
                        destination.Add(a);
                        destination.Add(b);
                        bounds.Merge(a.Position);
                        bounds.Merge(b.Position);
                    }
                    break;

                case PrimitiveType.LineLoop:
                    if (count < 2)
                        return;
                    for (var i = 0; i < count; i++)
                    {
                        var a = sourceVertices[offset + i];
                        var b = sourceVertices[offset + (i + 1) % count];
                        destination.Add(a);
                        destination.Add(b);
                        bounds.Merge(a.Position);
                        bounds.Merge(b.Position);
                    }
                    break;
            }
        }
    }
}
