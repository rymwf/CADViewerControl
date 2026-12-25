// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Runtime.CompilerServices;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using CadViewer3D.Scene;
using GpuBuffer = CadViewer3D.Render.Buffer;
using SceneData = CadViewer3D.Scene.Scene;

namespace CadViewer3D.Render
{
    /// <summary>OpenGL allocations for one CPU scene. Must be used and disposed with its owning context current.</summary>
    internal sealed class SceneGpuResources : IDisposable
    {
        private int vertexBuffer;
        private int instanceBuffer;
        private int indexBuffer;
        private int lightingBuffer;
        private int lightingBufferSize;
        private Matrix4 lastLightingCameraWorld;
        private int lastLightingRevision = -1;
        private bool hasLightingCamera;
        private Vertex[] vertexUploadScratch = [];
        private ushort[] indexUploadScratch = [];
        private const int MaxOrderedViewCacheEntries = 8;
        private readonly GpuBuffer orderedDrawCommandBuffer = new();
        private readonly List<OrderedDrawViewCacheEntry> orderedViewCache = [];
        private long orderedViewCacheTick;
        private readonly int[] textureHandles;

        private sealed class OrderedDrawViewCacheEntry
        {
            internal ViewFrustum Frustum;
            internal int LayerGeneration;
            internal List<OrderedDrawBatch> Batches = [];
            internal GpuBuffer Buffer = new();
            internal int CommandCount;
            internal long LastUsedTick;
        }
        private readonly Dictionary<int, GpuBuffer> indirectCommandBuffers = [];
        private bool disposed;

        private SceneGpuResources(SceneData scene)
        {
            textureHandles = new int[scene.ImageTextures.Count];
        }

        internal static SceneGpuResources Upload(SceneData scene)
        {
            var resources = new SceneGpuResources(scene);
            try
            {
                resources.UploadBuffers(scene);
                resources.UploadTextures(scene);
                resources.UploadDrawCommands(scene);
                return resources;
            }
            catch
            {
                resources.Dispose();
                throw;
            }
        }

        internal int VertexBuffer => vertexBuffer;
        internal int InstanceBuffer => instanceBuffer;
        internal int IndexBuffer => indexBuffer;
        internal int LightingBuffer => lightingBuffer;
        internal int LightingBufferUpdateCount { get; private set; }
        internal int OrderedDrawCommandBuffer => orderedDrawCommandBuffer.Handle;
        internal int DrawCommandUploadCount { get; private set; }
        internal int VertexUploadCount { get; private set; }
        internal int IndexUploadCount { get; private set; }

        internal int GetTextureHandle(int textureIndex) =>
            textureIndex >= 0 && textureIndex < textureHandles.Length ? textureHandles[textureIndex] : 0;

        internal int GetIndirectCommandHandle(int chunkId) =>
            indirectCommandBuffers.TryGetValue(chunkId, out var buffer) ? buffer.Handle : 0;

        internal void UpdateLighting(SceneData scene, Matrix4 cameraWorld)
        {
            if (disposed)
                throw new ObjectDisposedException(nameof(SceneGpuResources));
            var lightingCameraWorld = scene.Lighting.DefaultLightingEnabled ? cameraWorld : Matrix4.Identity;
            if (hasLightingCamera && lastLightingRevision == scene.Lighting.Revision && lastLightingCameraWorld == lightingCameraWorld)
                return;

            var data = scene.Lighting.GetGpuData(lightingCameraWorld);
            if (data.IsEmpty)
                return;
            if (lightingBuffer == 0)
                lightingBuffer = GL.GenBuffer();

            var size = data.Length * Unsafe.SizeOf<Vector4>();
            GL.BindBuffer(BufferTarget.ShaderStorageBuffer, lightingBuffer);
            if (size != lightingBufferSize)
            {
                GL.BufferData(BufferTarget.ShaderStorageBuffer, size, ref System.Runtime.InteropServices.MemoryMarshal.GetReference(data), BufferUsageHint.DynamicDraw);
                lightingBufferSize = size;
            }
            else
            {
                GL.BufferSubData(BufferTarget.ShaderStorageBuffer, IntPtr.Zero, size, ref System.Runtime.InteropServices.MemoryMarshal.GetReference(data));
            }
            GL.BindBuffer(BufferTarget.ShaderStorageBuffer, 0);

            lastLightingCameraWorld = lightingCameraWorld;
            lastLightingRevision = scene.Lighting.Revision;
            hasLightingCamera = true;
            LightingBufferUpdateCount++;
        }

        internal void BindLightingBuffer()
        {
            if (lightingBuffer > 0)
                GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 1, lightingBuffer);
        }

        internal void UploadDrawCommands(SceneData scene)
        {
            if (disposed)
                throw new ObjectDisposedException(nameof(SceneGpuResources));

            var chunks = scene.SpatialIndex?.Chunks ?? [];
            var activeChunkIds = chunks.Select(chunk => chunk.Id).ToHashSet();
            foreach (var staleChunkId in indirectCommandBuffers.Keys.Where(id => !activeChunkIds.Contains(id)).ToArray())
            {
                indirectCommandBuffers[staleChunkId].Dispose();
                indirectCommandBuffers.Remove(staleChunkId);
            }

            foreach (var chunk in chunks)
            {
                if (!indirectCommandBuffers.TryGetValue(chunk.Id, out var buffer))
                {
                    buffer = new GpuBuffer();
                    indirectCommandBuffers.Add(chunk.Id, buffer);
                }

                var elementOffset = chunk.ArrayCommands.Count * Unsafe.SizeOf<ChunkDrawArraysCommand>();
                var totalSize = elementOffset + chunk.ElementCommands.Count * Unsafe.SizeOf<ChunkDrawElementsCommand>();
                if (totalSize == 0)
                {
                    buffer.Dispose();
                    continue;
                }

                buffer.Allocate(totalSize);
                buffer.Update(chunk.ArrayCommands);
                buffer.Update(chunk.ElementCommands, elementOffset);
                DrawCommandUploadCount++;
            }
        }

        internal void UploadOrderedDrawCommands(
            List<ChunkDrawArraysCommand> arrayCommands,
            List<ChunkDrawElementsCommand> elementCommands)
        {
            if (disposed)
                throw new ObjectDisposedException(nameof(SceneGpuResources));
            if (arrayCommands.Count == 0 && elementCommands.Count == 0)
                return;

            var elementOffset = arrayCommands.Count * Unsafe.SizeOf<ChunkDrawArraysCommand>();
            var totalSize = elementOffset + elementCommands.Count * Unsafe.SizeOf<ChunkDrawElementsCommand>();
            if (totalSize > orderedDrawCommandBuffer.Size)
                orderedDrawCommandBuffer.Allocate(totalSize);
            orderedDrawCommandBuffer.Update(arrayCommands);
            orderedDrawCommandBuffer.Update(elementCommands, elementOffset);
            DrawCommandUploadCount++;
        }

        internal void ClearOrderedDrawCache()
        {
            foreach (var entry in orderedViewCache)
            {
                entry.Batches.Clear();
                entry.CommandCount = 0;
                entry.LayerGeneration = int.MinValue;
                entry.Frustum = default;
            }
        }

        internal bool TryGetCachedOrderedView(
            ViewFrustum frustum,
            int layerGeneration,
            out List<OrderedDrawBatch> batches,
            out int bufferHandle,
            out int commandCount)
        {
            if (disposed || !frustum.IsValid)
            {
                batches = null!;
                bufferHandle = 0;
                commandCount = 0;
                return false;
            }

            foreach (var entry in orderedViewCache)
            {
                if (entry.LayerGeneration == layerGeneration &&
                    entry.Frustum.IsValid &&
                    entry.Frustum.HasSamePlanes(frustum))
                {
                    entry.LastUsedTick = ++orderedViewCacheTick;
                    batches = entry.Batches;
                    bufferHandle = entry.Buffer.Handle;
                    commandCount = entry.CommandCount;
                    return true;
                }
            }

            batches = null!;
            bufferHandle = 0;
            commandCount = 0;
            return false;
        }

        internal void StoreOrderedView(
            ViewFrustum frustum,
            int layerGeneration,
            List<OrderedDrawBatch> sourceBatches,
            List<ChunkDrawArraysCommand> arrayCommands,
            List<ChunkDrawElementsCommand> elementCommands,
            out List<OrderedDrawBatch> cachedBatches,
            out int bufferHandle,
            out int commandCount)
        {
            if (disposed)
                throw new ObjectDisposedException(nameof(SceneGpuResources));

            var totalCommands = arrayCommands.Count + elementCommands.Count;
            if (!frustum.IsValid || totalCommands == 0)
            {
                if (totalCommands > 0)
                    UploadOrderedDrawCommands(arrayCommands, elementCommands);
                cachedBatches = sourceBatches;
                bufferHandle = totalCommands > 0 ? orderedDrawCommandBuffer.Handle : 0;
                commandCount = totalCommands;
                return;
            }

            OrderedDrawViewCacheEntry? target = null;
            foreach (var entry in orderedViewCache)
            {
                if (entry.LayerGeneration == layerGeneration &&
                    entry.Frustum.IsValid &&
                    entry.Frustum.HasSamePlanes(frustum))
                {
                    target = entry;
                    break;
                }
            }

            if (target == null)
            {
                if (orderedViewCache.Count < MaxOrderedViewCacheEntries)
                {
                    target = new OrderedDrawViewCacheEntry();
                    orderedViewCache.Add(target);
                }
                else
                {
                    target = orderedViewCache[0];
                    for (var i = 1; i < orderedViewCache.Count; i++)
                    {
                        if (orderedViewCache[i].LastUsedTick < target.LastUsedTick)
                            target = orderedViewCache[i];
                    }
                }
            }

            target.Frustum = frustum;
            target.LayerGeneration = layerGeneration;
            target.Batches.Clear();
            target.Batches.AddRange(sourceBatches);
            target.CommandCount = totalCommands;
            target.LastUsedTick = ++orderedViewCacheTick;

            var elementOffset = arrayCommands.Count * Unsafe.SizeOf<ChunkDrawArraysCommand>();
            var totalSize = elementOffset + elementCommands.Count * Unsafe.SizeOf<ChunkDrawElementsCommand>();
            if (totalSize > target.Buffer.Size)
                target.Buffer.Allocate(totalSize);
            target.Buffer.Update(arrayCommands);
            target.Buffer.Update(elementCommands, elementOffset);
            DrawCommandUploadCount++;

            cachedBatches = target.Batches;
            bufferHandle = target.Buffer.Handle;
            commandCount = target.CommandCount;
        }

        internal void UpdateVertices(SceneData scene, IReadOnlyList<SceneGeometry> geometryRanges)
        {
            if (disposed || vertexBuffer == 0 || geometryRanges.Count == 0)
                return;

            GL.BindBuffer(BufferTarget.ArrayBuffer, vertexBuffer);
            try
            {
                var vertexSize = Unsafe.SizeOf<Vertex>();
                foreach (var geometry in geometryRanges)
                {
                    var count = (int)geometry.vertexCount;
                    if (count <= 0 || geometry.vertexOffset < 0 ||
                        geometry.vertexOffset + count > scene.Vertices.Count)
                        continue;

                    EnsureVertexUploadScratch(count);
                    scene.Vertices.CopyTo(geometry.vertexOffset, vertexUploadScratch, 0, count);
                    GL.BufferSubData(
                        BufferTarget.ArrayBuffer,
                        geometry.vertexOffset * vertexSize,
                        count * vertexSize,
                        vertexUploadScratch);
                    VertexUploadCount++;
                }
            }
            finally
            {
                GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
            }
        }

        /// <summary>
        /// Reuploads the full vertex VBO after capacity growth. Called only when the CPU vertex
        /// buffer outgrew the previously uploaded GPU allocation.
        /// </summary>
        internal void ReuploadVertices(SceneData scene)
        {
            if (disposed || scene.Vertices.Count == 0)
                return;

            if (vertexBuffer == 0)
                vertexBuffer = GL.GenBuffer();

            UploadArrayBuffer(vertexBuffer, scene.Vertices);
            VertexUploadCount++;
        }

        internal void UpdateIndexRanges(SceneData scene, IReadOnlyList<SceneGeometry> geometries)
        {
            if (disposed || indexBuffer == 0 || geometries.Count == 0)
                return;

            // Upload via ArrayBuffer so we do not require a bound VAO or clobber its EBO binding
            // in OpenGL 4.5 Core Profile.
            GL.BindBuffer(BufferTarget.ArrayBuffer, indexBuffer);
            try
            {
                foreach (var geometry in geometries)
                {
                    var count = (int)geometry.silhouetteEdgeIndexCount;
                    var first = (int)geometry.silhouetteEdgeFirstIndex;
                    if (count <= 0 || first < 0 || first + count > scene.Indices.Count)
                        continue;

                    EnsureIndexUploadScratch(count);
                    scene.Indices.CopyTo(first, indexUploadScratch, 0, count);
                    GL.BufferSubData(
                        BufferTarget.ArrayBuffer,
                        (IntPtr)(first * sizeof(ushort)),
                        count * sizeof(ushort),
                        indexUploadScratch);
                    IndexUploadCount++;
                }
            }
            finally
            {
                GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
            }
        }

        private void EnsureIndexUploadScratch(int count)
        {
            if (indexUploadScratch.Length >= count)
                return;
            if (count <= 0 || count > Array.MaxLength)
                throw new ArgumentOutOfRangeException(nameof(count));

            var size = indexUploadScratch.Length == 0 ? 64 : indexUploadScratch.Length;
            while (size < count)
            {
                if (size > Array.MaxLength / 2)
                {
                    size = count;
                    break;
                }
                size *= 2;
            }
            indexUploadScratch = new ushort[size];
        }

        private void EnsureVertexUploadScratch(int count)
        {
            if (vertexUploadScratch.Length >= count)
                return;

            if (count <= 0 || count > Array.MaxLength)
                throw new ArgumentOutOfRangeException(nameof(count));

            var size = vertexUploadScratch.Length == 0 ? 64 : vertexUploadScratch.Length;
            while (size < count)
            {
                if (size > Array.MaxLength / 2)
                {
                    size = count;
                    break;
                }

                size *= 2;
            }
            vertexUploadScratch = new Vertex[size];
        }

        private void UploadBuffers(SceneData scene)
        {
            if (scene.Vertices.Count > 0)
            {
                vertexBuffer = GL.GenBuffer();
                UploadArrayBuffer(vertexBuffer, scene.Vertices);
                VertexUploadCount++;
            }

            if (scene.InstanceAttributes.Count > 0)
            {
                instanceBuffer = GL.GenBuffer();
                UploadArrayBuffer(instanceBuffer, scene.InstanceAttributes);
            }

            if (scene.Indices.Count > 0)
            {
                indexBuffer = GL.GenBuffer();
                UploadArrayBuffer(indexBuffer, scene.Indices);
            }

            GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
        }

        private static void UploadArrayBuffer<T>(int handle, List<T> data) where T : struct
        {
            GL.BindBuffer(BufferTarget.ArrayBuffer, handle);
            GL.BufferData(BufferTarget.ArrayBuffer, data.Count * Unsafe.SizeOf<T>(), data.ToArray(), BufferUsageHint.StaticDraw);
        }

        private void UploadTextures(SceneData scene)
        {
            for (var i = 0; i < scene.ImageTextures.Count; i++)
            {
                var image = scene.ImageTextures[i];
                var handle = GL.GenTexture();
                textureHandles[i] = handle;
                GL.BindTexture(TextureTarget.Texture2D, handle);
                GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
                GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
                GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
                GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
                GL.PixelStore(PixelStoreParameter.UnpackAlignment, 1);
                GL.TexImage2D(
                    TextureTarget.Texture2D,
                    0,
                    PixelInternalFormat.Rgba8,
                    image.Width,
                    image.Height,
                    0,
                    PixelFormat.Rgba,
                    PixelType.UnsignedByte,
                    image.Pixels);
            }

            GL.BindTexture(TextureTarget.Texture2D, 0);
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;

            foreach (var buffer in indirectCommandBuffers.Values)
                buffer.Dispose();
            indirectCommandBuffers.Clear();
            orderedDrawCommandBuffer.Dispose();
            foreach (var entry in orderedViewCache)
                entry.Buffer.Dispose();
            orderedViewCache.Clear();

            foreach (var handle in textureHandles)
                if (handle > 0)
                    GL.DeleteTexture(handle);

            if (vertexBuffer > 0) GL.DeleteBuffer(vertexBuffer);
            if (instanceBuffer > 0) GL.DeleteBuffer(instanceBuffer);
            if (indexBuffer > 0) GL.DeleteBuffer(indexBuffer);
            if (lightingBuffer > 0) GL.DeleteBuffer(lightingBuffer);
            vertexBuffer = 0;
            instanceBuffer = 0;
            indexBuffer = 0;
            lightingBuffer = 0;
            lightingBufferSize = 0;
        }
    }
}
