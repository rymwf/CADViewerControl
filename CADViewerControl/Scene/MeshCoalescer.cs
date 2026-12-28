// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Threading;
using CadViewer3D.Mathematics;

namespace CadViewer3D.Scene
{
    /// <summary>
    /// Packs small line geometries into fewer drawables so spatial-index build and MultiDraw
    /// stay tractable on dense 2D drawings. LineStrip/LineLoop become Lines so strips are not
    /// incorrectly joined. Indexed, textured, and instanced geometries are copied unchanged.
    /// </summary>
    internal static class MeshCoalescer
    {
        /// <summary>Soft cap per coalesced geometry; keeps frustum chunks from becoming whole-layer blobs.</summary>
        internal const int DefaultMaxVerticesPerMesh = 16384;

        private readonly record struct StyleKey(
            LineType AssignedLineType,
            GeometryRenderRole Role,
            PointMarkerStyle PointMarkerStyle,
            GeometryEdgePolicy EdgePolicy,
            uint Color,
            float LineWidth);

        internal static void Coalesce(
            Scene scene,
            int maxVerticesPerMesh = DefaultMaxVerticesPerMesh,
            CancellationToken cancellationToken = default)
        {
            if (maxVerticesPerMesh < 2)
                throw new ArgumentOutOfRangeException(nameof(maxVerticesPerMesh));

            cancellationToken.ThrowIfCancellationRequested();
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
                var mergeGroups = new Dictionary<StyleKey, List<SceneGeometry>>();
                var groupOrder = new List<StyleKey>();
                // Compact passthrough references in the consumed list. Never write past
                // the current read position; packed groups keep their own source references.
                var passthroughCount = 0;
                for (var i = 0; i < layer.Drawables.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var geometry = layer.Drawables[i];
                    if (!IsMergeCandidate(geometry, sourceInstances))
                    {
                        layer.Drawables[passthroughCount++] = geometry;
                        continue;
                    }

                    var instance = sourceInstances[(int)geometry.firstInstance];
                    var renderState = geometry.RenderState;
                    var key = new StyleKey(
                        renderState.AssignedLineType,
                        renderState.Role,
                        renderState.PointMarkerStyle,
                        renderState.EdgePolicy,
                        instance.Color,
                        instance.LineWidth);
                    if (!mergeGroups.TryGetValue(key, out var list))
                    {
                        list = [];
                        mergeGroups[key] = list;
                        groupOrder.Add(key);
                    }
                    list.Add(geometry);
                }

                layer.Drawables.RemoveRange(passthroughCount, layer.Drawables.Count - passthroughCount);
                for (var i = 0; i < passthroughCount; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    CopyGeometryUnchanged(layer.Drawables[i], sourceVertices, sourceIndices, sourceInstances,
                        newVertices, newIndices, newInstances);
                }

                foreach (var key in groupOrder)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    PackGroup(
                        layer,
                        mergeGroups[key],
                        key,
                        maxVerticesPerMesh,
                        sourceVertices,
                        sourceIndices,
                        sourceInstances,
                        newVertices,
                        newIndices,
                        newInstances,
                        cancellationToken);
                }
            }

            scene.Vertices = newVertices;
            scene.Indices = newIndices;
            scene.InstanceAttributes = newInstances;
        }

        private static bool IsMergeCandidate(SceneGeometry geometry, List<InstanceAttribute> instances)
        {
            if (geometry.InfiniteLine.HasValue || geometry.RenderState.TextureIndex >= 0 ||
                geometry.RenderState.Role == GeometryRenderRole.Face3DOutline ||
                geometry.HasMeshEdges || geometry.instanceCount != 1 || geometry.indexCount > 0)
                return false;
            if (geometry.firstInstance >= (uint)instances.Count)
                return false;

            return geometry.primitiveType is GeometryPrimitive.Lines or GeometryPrimitive.LineStrip or GeometryPrimitive.LineLoop;
        }

        private static int EstimatePackedVertexCount(SceneGeometry geometry)
        {
            var count = (int)geometry.vertexCount;
            if (count <= 0)
                return 0;

            return geometry.primitiveType switch
            {
                GeometryPrimitive.Lines => count & ~1,
                GeometryPrimitive.LineStrip => count < 2 ? 0 : (count - 1) * 2,
                GeometryPrimitive.LineLoop => count < 2 ? 0 : count * 2,
                _ => 0
            };
        }

        private static void PackGroup(
            Layer layer,
            List<SceneGeometry> geometries,
            StyleKey key,
            int maxVerticesPerMesh,
            List<Vertex> sourceVertices,
            List<ushort> sourceIndices,
            List<InstanceAttribute> sourceInstances,
            List<Vertex> newVertices,
            List<ushort> newIndices,
            List<InstanceAttribute> newInstances,
            CancellationToken cancellationToken)
        {
            if (geometries.Count > 1)
            {
                long totalPacked = 0;
                for (var i = 0; i < geometries.Count; i++)
                    totalPacked += EstimatePackedVertexCount(geometries[i]);
                if (totalPacked > maxVerticesPerMesh)
                    SortByMortonOrder(geometries, sourceVertices, cancellationToken);
            }

            var run = new List<SceneGeometry>();
            var runVerts = 0;

            void FlushRun()
            {
                if (run.Count == 0)
                    return;

                if (run.Count == 1)
                {
                    // Keep a lone drawable intact so its entity range and primitive type stay simple.
                    CopyGeometryUnchanged(run[0], sourceVertices, sourceIndices, sourceInstances,
                        newVertices, newIndices, newInstances);
                    layer.Drawables.Add(run[0]);
                }
                else
                {
                    // Each source entity remains a separate range after line vertices are packed together.
                    EmitPackedLines(layer, run, key, sourceVertices, newVertices, newInstances);
                }

                run.Clear();
                runVerts = 0;
            }

            foreach (var geometry in geometries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var packed = EstimatePackedVertexCount(geometry);
                if (packed == 0)
                    continue;

                if (run.Count > 0 && runVerts + packed > maxVerticesPerMesh)
                    FlushRun();

                if (packed > maxVerticesPerMesh)
                {
                    // Oversized single geometry: emit it alone and allow it to exceed the soft cap.
                    run.Add(geometry);
                    FlushRun();
                    continue;
                }

                run.Add(geometry);
                runVerts += packed;
            }

            FlushRun();
        }

        private static void CopyGeometryUnchanged(
            SceneGeometry geometry,
            List<Vertex> sourceVertices,
            List<ushort> sourceIndices,
            List<InstanceAttribute> sourceInstances,
            List<Vertex> newVertices,
            List<ushort> newIndices,
            List<InstanceAttribute> newInstances)
        {
            var vertexOffset = newVertices.Count;
            var indexOffset = newIndices.Count;
            var instanceOffset = newInstances.Count;

            for (var i = 0; i < geometry.vertexCount; i++)
                newVertices.Add(sourceVertices[geometry.vertexOffset + i]);
            if (geometry.InfiniteLine is { } infiniteLine)
            {
                var reserved = Math.Max((int)geometry.vertexCount, infiniteLine.ReservedVertexCount);
                for (var i = (int)geometry.vertexCount; i < reserved; i++)
                    newVertices.Add(default);
            }

            if (geometry.indexCount > 0)
            {
                for (var i = 0; i < geometry.indexCount; i++)
                    newIndices.Add(sourceIndices[(int)geometry.firstIndex + i]);
            }

            var firstInstance = (int)geometry.firstInstance;
            for (var i = 0; i < geometry.instanceCount; i++)
                newInstances.Add(sourceInstances[firstInstance + (int)i]);

            // Coalesce consumes the layer's drawables before edge extraction and indexing.
            // Ranges and explicit topology are mesh-relative, so only buffer offsets move.
            geometry.vertexOffset = vertexOffset;
            geometry.firstIndex = (uint)indexOffset;
            geometry.firstInstance = (uint)instanceOffset;
        }

        private static void EmitPackedLines(
            Layer layer,
            List<SceneGeometry> geometries,
            StyleKey key,
            List<Vertex> sourceVertices,
            List<Vertex> newVertices,
            List<InstanceAttribute> newInstances)
        {
            var firstState = geometries[0].RenderState;
            var packed = new SceneGeometry
            {
                primitiveType = GeometryPrimitive.Lines,
                RenderState = new GeometryRenderState
                {
                    AssignedLineType = firstState.AssignedLineType,
                    Role = firstState.Role,
                    PointMarkerStyle = firstState.PointMarkerStyle,
                    EdgePolicy = firstState.EdgePolicy
                },
                vertexOffset = newVertices.Count,
                firstInstance = (uint)newInstances.Count,
                instanceCount = 1,
                IsPlanar2D = geometries.All(geometry => geometry.IsPlanar2D)
            };

            foreach (var geometry in geometries)
            {
                if (geometry.EntityRanges.Count == 0)
                {
                    var bounds = new AABB();
                    AppendAsLines(geometry, sourceVertices, 0, geometry.vertexCount, newVertices, ref bounds);
                    packed.AABB.Merge(bounds);
                    continue;
                }

                foreach (var sourceRange in geometry.EntityRanges)
                {
                    var firstVertex = (uint)(newVertices.Count - packed.vertexOffset);
                    var bounds = new AABB();
                    AppendAsLines(geometry, sourceVertices, sourceRange.FirstVertex, sourceRange.VertexCount, newVertices, ref bounds);
                    var vertexCount = (uint)(newVertices.Count - packed.vertexOffset) - firstVertex;
                    packed.AABB.Merge(bounds);
                    if (vertexCount > 0)
                        packed.EntityRanges.Add(new EntityGeometryRange(
                            sourceRange.Entity,
                            firstVertex,
                            vertexCount,
                            0,
                            0,
                            bounds,
                            sourceRange.DrawOrderKey,
                            sourceRange.IsPlanar2D));
                }
            }

            packed.vertexCount = (uint)(newVertices.Count - packed.vertexOffset);
            if (packed.vertexCount < 2)
                return;

            newInstances.Add(new InstanceAttribute
            {
                Color = key.Color,
                LineWidth = key.LineWidth,
                primitiveType = (int)GeometryPrimitive.Lines
            });
            layer.Drawables.Add(packed);
        }

        private static void AppendAsLines(
            SceneGeometry geometry,
            List<Vertex> sourceVertices,
            uint firstVertex,
            uint vertexCount,
            List<Vertex> destination,
            ref AABB bounds)
        {
            var offset = geometry.vertexOffset + (int)firstVertex;
            var count = (int)vertexCount;
            if (count <= 0)
                return;

            switch (geometry.primitiveType)
            {
                case GeometryPrimitive.Lines:
                    count &= ~1;
                    for (var i = 0; i < count; i++)
                        AppendVertex(sourceVertices[offset + i], destination, ref bounds);
                    break;

                case GeometryPrimitive.LineStrip:
                    for (var i = 1; i < count; i++)
                    {
                        AppendVertex(sourceVertices[offset + i - 1], destination, ref bounds);
                        AppendVertex(sourceVertices[offset + i], destination, ref bounds);
                    }
                    break;

                case GeometryPrimitive.LineLoop:
                    if (count < 2)
                        return;
                    for (var i = 0; i < count; i++)
                    {
                        AppendVertex(sourceVertices[offset + i], destination, ref bounds);
                        AppendVertex(sourceVertices[offset + (i + 1) % count], destination, ref bounds);
                    }
                    break;
            }
        }

        private static void SortByMortonOrder(List<SceneGeometry> geometries, List<Vertex> sourceVertices, CancellationToken cancellationToken)
        {
            var count = geometries.Count;
            var centroids = new Vec3[count];
            var hasCentroid = new bool[count];
            var entityAnchor = new Dictionary<SceneEntity, Vec3>(count, ReferenceEqualityComparer.Instance);
            var bounds = new AABB();

            for (var i = 0; i < count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var geometry = geometries[i];
                if (geometry.vertexCount == 0 || geometry.vertexOffset < 0 ||
                    geometry.vertexOffset + (int)geometry.vertexCount > sourceVertices.Count)
                    continue;

                var first = sourceVertices[geometry.vertexOffset].Position;
                var last = sourceVertices[geometry.vertexOffset + (int)geometry.vertexCount - 1].Position;
                var c = new Vec3(
                    (first.X + last.X) * 0.5f,
                    (first.Y + last.Y) * 0.5f,
                    (first.Z + last.Z) * 0.5f);
                if (!float.IsFinite(c.X) || !float.IsFinite(c.Y) || !float.IsFinite(c.Z))
                    continue;

                // Keep all sub-meshes belonging to the same logical entity (e.g., MTEXT lines/paragraphs)
                // contiguous in their original order by assigning one shared anchor per owning entity.
                if (geometry.EntityRanges.Count == 1)
                {
                    var owner = geometry.EntityRanges[0].Entity;
                    if (!entityAnchor.TryGetValue(owner, out var shared))
                    {
                        shared = c;
                        entityAnchor[owner] = shared;
                    }
                    c = shared;
                }

                centroids[i] = c;
                hasCentroid[i] = true;
                bounds.Merge(c);
            }

            if (!bounds.IsValid)
                return;

            var size = bounds.Size();
            var invX = size.X > 1e-6f ? 1023.0 / size.X : 0.0;
            var invY = size.Y > 1e-6f ? 1023.0 / size.Y : 0.0;
            var invZ = size.Z > 1e-6f ? 1023.0 / size.Z : 0.0;
            var keys = new (uint Morton, int OriginalIndex, SceneGeometry Geometry)[count];
            for (var i = 0; i < count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                uint morton = uint.MaxValue;
                if (hasCentroid[i])
                {
                    var x = (uint)Math.Clamp((int)((centroids[i].X - bounds.Min.X) * invX), 0, 1023);
                    var y = (uint)Math.Clamp((int)((centroids[i].Y - bounds.Min.Y) * invY), 0, 1023);
                    var z = (uint)Math.Clamp((int)((centroids[i].Z - bounds.Min.Z) * invZ), 0, 1023);
                    morton = ExpandBits(x) | (ExpandBits(y) << 1) | (ExpandBits(z) << 2);
                }
                keys[i] = (morton, i, geometries[i]);
            }

            cancellationToken.ThrowIfCancellationRequested();
            Array.Sort(keys, static (a, b) =>
            {
                var cmp = a.Morton.CompareTo(b.Morton);
                return cmp != 0 ? cmp : a.OriginalIndex.CompareTo(b.OriginalIndex);
            });
            cancellationToken.ThrowIfCancellationRequested();
            for (var i = 0; i < count; i++)
                geometries[i] = keys[i].Geometry;
        }

        private static uint ExpandBits(uint v)
        {
            v = (v | (v << 16)) & 0x030000FFu;
            v = (v | (v << 8)) & 0x0300F00Fu;
            v = (v | (v << 4)) & 0x030C30C3u;
            v = (v | (v << 2)) & 0x09249249u;
            return v;
        }

        private static void AppendVertex(Vertex vertex, List<Vertex> destination, ref AABB bounds)
        {
            destination.Add(vertex);
            bounds.Merge(vertex.Position);
        }
    }
}
