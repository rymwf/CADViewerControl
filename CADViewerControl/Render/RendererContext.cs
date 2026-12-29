// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Runtime.CompilerServices;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using CadViewer3D.Camera;
using CadViewer3D.Mathematics;
using CadViewer3D.Render.Passes;
using CadViewer3D.Render.VisualStyles;
using CadViewer3D.Scene;
using CameraType = CadViewer3D.Camera.Camera;
using SceneData = CadViewer3D.Scene.Scene;

namespace CadViewer3D.Render
{
    /// <summary>Renderer-owned state and resources for one OpenGL context.</summary>
    internal sealed class RendererContext : IDisposable
    {
        private bool disposed;
        private NavigationCompassLabels? navigationCompassLabels;

        internal PipelineManager Pipelines { get; } = new();
        internal RenderStateTracker State { get; } = new();

        internal RenderScene UploadScene(SceneData scene)
        {
            ThrowIfDisposed();
            scene.PrepareForRendering();
            var resources = SceneGpuResources.Upload(scene);
            return new RenderScene(scene, resources);
        }

        internal void Draw(RenderScene scene, ViewFrustum frustum, SceneData.SceneDrawFilter filter)
        {
            ThrowIfDisposed();
            SceneRenderer.Draw(this, scene, frustum, filter);
        }

        internal void DrawNavigationCompassLabels(
            Matrix4 viewProjection,
            int viewportWidth,
            int viewportHeight,
            float dpiScaleX,
            float dpiScaleY,
            float axisTipDistance)
        {
            ThrowIfDisposed();
            navigationCompassLabels ??= new NavigationCompassLabels();
            navigationCompassLabels.Draw(
                viewProjection,
                viewportWidth,
                viewportHeight,
                dpiScaleX,
                dpiScaleY,
                axisTipDistance);
        }

        public void Dispose()
        {
            if (disposed)
                return;
            navigationCompassLabels?.Dispose();
            Pipelines.Dispose();
            disposed = true;
        }

        private void ThrowIfDisposed()
        {
            if (disposed)
                throw new ObjectDisposedException(nameof(RendererContext));
        }
    }

    /// <summary>A CPU scene uploaded into the owning renderer's OpenGL context.</summary>
    internal sealed class RenderScene : IDisposable
    {
        private readonly List<ChunkDrawBatch> visibleBatches = [];
        private readonly List<SceneGeometry> changedInfiniteLines = [];
        private readonly List<SceneGeometry> changedSilhouettes = [];
        private readonly List<OrderedDrawBatch> orderedDrawBatches = [];
        private readonly List<ChunkDrawArraysCommand> orderedArrayCommands = [];
        private readonly List<ChunkDrawElementsCommand> orderedElementCommands = [];
        private readonly int[] vboPair = new int[2];
        private bool hasCachedVisibleBatches;
        private ViewFrustum lastVisibleFrustum;
        private int lastVisibleLayerGeneration = int.MinValue;
        private bool disposed;

        internal SceneData Data { get; }
        internal SceneGpuResources Resources { get; }
        internal uint? WipeoutMaskColor { get; set; }
        /// <summary>Visible ordered array+element commands from the last ordered collect.</summary>
        internal int LastOrderedCommandCount { get; private set; }
        internal int ActiveOrderedCommandBufferHandle { get; private set; }

        internal int[] VertexAndInstanceBuffers
        {
            get
            {
                vboPair[0] = Resources.VertexBuffer;
                vboPair[1] = Resources.InstanceBuffer;
                return vboPair;
            }
        }

        internal RenderScene(SceneData data, SceneGpuResources resources)
        {
            Data = data;
            Resources = resources;
        }

        internal void RebuildDrawBatches()
        {
            ThrowIfDisposed();
            hasCachedVisibleBatches = false;
            lastVisibleFrustum = default;
            lastVisibleLayerGeneration = int.MinValue;
            Resources.ClearOrderedDrawCache();
            Data.RefreshRenderFeatureFlags();
            Data.RebuildDrawBatches();
            Resources.UploadDrawCommands(Data);
        }

        internal void Draw(RendererContext renderer, ViewFrustum frustum, SceneData.SceneDrawFilter filter) =>
            renderer.Draw(this, frustum, filter);

        internal List<ChunkDrawBatch> CollectVisibleBatches(ViewFrustum frustum)
        {
            if (Data.SpatialIndex is { } spatialIndex && frustum.IsValid)
            {
                var layerGeneration = spatialIndex.ComputeLayerVisibilityGeneration(Data.Layers);
                if (hasCachedVisibleBatches &&
                    lastVisibleLayerGeneration == layerGeneration &&
                    lastVisibleFrustum.IsValid &&
                    lastVisibleFrustum.HasSamePlanes(frustum))
                {
                    return visibleBatches;
                }

                Data.CollectVisibleBatches(frustum, visibleBatches);
                lastVisibleFrustum = frustum;
                lastVisibleLayerGeneration = layerGeneration;
                hasCachedVisibleBatches = true;
                return visibleBatches;
            }

            hasCachedVisibleBatches = false;
            return Data.CollectVisibleBatches(frustum, visibleBatches);
        }

        internal List<OrderedDrawBatch> CollectVisibleOrderedBatches(ViewFrustum frustum)
        {
            if (Data.SpatialIndex is { } spatialIndex)
            {
                var layerGeneration = spatialIndex.ComputeLayerVisibilityGeneration(Data.Layers);
                if (Resources.TryGetCachedOrderedView(frustum, layerGeneration, out var cached, out var bufferHandle, out var commandCount))
                {
                    ActiveOrderedCommandBufferHandle = bufferHandle;
                    LastOrderedCommandCount = commandCount;
                    return cached;
                }

                spatialIndex.CollectVisibleOrderedBatches(
                    frustum,
                    Data.Layers,
                    orderedDrawBatches,
                    orderedArrayCommands,
                    orderedElementCommands);
                Resources.StoreOrderedView(
                    frustum,
                    layerGeneration,
                    orderedDrawBatches,
                    orderedArrayCommands,
                    orderedElementCommands,
                    out var storedBatches,
                    out var storedHandle,
                    out var storedCount);
                ActiveOrderedCommandBufferHandle = storedHandle;
                LastOrderedCommandCount = storedCount;
                return storedBatches;
            }

            orderedDrawBatches.Clear();
            orderedArrayCommands.Clear();
            orderedElementCommands.Clear();
            ActiveOrderedCommandBufferHandle = 0;
            LastOrderedCommandCount = 0;
            return orderedDrawBatches;
        }

        internal bool HasOrderedPlanarEntities =>
            Data.SpatialIndex?.HasOrderedPlanarEntities == true;

        internal void UpdateInfiniteLineGeometry(ViewFrustum frustum)
        {
            if (!Data.HasInfiniteLines)
                return;

            var update = Data.UpdateInfiniteLineGeometry(frustum, changedInfiniteLines);
            if (update.CapacityGrew)
                Resources.ReuploadVertices(Data);
            else if (changedInfiniteLines.Count > 0)
                Resources.UpdateVertices(Data, changedInfiniteLines);

            if (update.DrawCommandsChanged)
                RebuildDrawBatches();
        }

        internal void UpdateSurfaceSilhouetteGeometry(CameraType camera)
        {
            if (!Data.HasSurfaceSilhouettes)
                return;

            Data.UpdateSurfaceSilhouetteGeometry(
                camera.EyePosition,
                camera.ForwardDirection,
                camera.IsOrtho,
                changedSilhouettes);
            if (changedSilhouettes.Count > 0)
                Resources.UpdateIndexRanges(Data, changedSilhouettes);
        }

        internal void RecordSubmittedBatchCount(int count) => Data.RecordSubmittedBatchCount(count);

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            Resources.Dispose();
            Data.Dispose();
        }

        private void ThrowIfDisposed()
        {
            if (disposed)
                throw new ObjectDisposedException(nameof(RenderScene));
        }
    }

    internal static class SceneRenderer
    {
        /// <summary>
        /// Above this many visible ordered commands, skip screen-space WideLine expansion for the
        /// frame so dense overview draws stay interactive. Zoomed views fall back under the budget.
        /// </summary>
        internal const int WideLineCommandBudget = 50_000;

        internal static void Draw(
            RendererContext renderer,
            RenderScene renderScene,
            ViewFrustum frustum,
            SceneData.SceneDrawFilter filter)
        {
            var scene = renderScene.Data;
            var resources = renderScene.Resources;
            var batches = renderScene.CollectVisibleBatches(frustum);
            var vbos = renderScene.VertexAndInstanceBuffers;
            var pipelines = renderer.Pipelines;
            GraphicsPipeline? boundPipeline = null;
            (ShadingRole Role, uint? ColorOverride) activeRoleStyle = default;
            var lastTextureHandle = -1;
            var lastIndirectBuffer = -1;
            var lastElementBuffer = -1;
            var vboToken = resources.VboBindingToken;
            var submitted = 0;
            var widenLines = AllowWideLines(
                pipelines.ActiveDescriptor,
                renderScene.LastOrderedCommandCount,
                renderScene.Data.DisplayLineWeight);

            foreach (var batch in batches)
            {
                if (!filter.Accepts(batch))
                    continue;

                var hasMaterial = IsMaterialBatch(batch.Key, pipelines.ActiveDescriptor);
                var textureIndex = hasMaterial && batch.Key.RenderKey.MaterialTextureIndex >= 0
                    ? batch.Key.RenderKey.MaterialTextureIndex
                    : batch.Key.RenderKey.TextureIndex;
                var textureHandle = resources.GetTextureHandle(textureIndex);
                var glPrimitive = OpenTkAdapter.ToOpenTk(batch.Key.PrimitiveType);
                var sketchyLine = ShouldUseSketchyLine(pipelines.ActiveDescriptor, batch.Key);
                var pipeline = pipelines.GetPipeline(
                    batch.Key.RenderKey.LineType,
                    glPrimitive,
                    textureHandle != 0,
                    widenLines && !sketchyLine,
                    batch.Key.RenderKey.PointMarkerStyle == PointMarkerStyle.AutoCad,
                    sketchyLine);
                var roleStyle = RoleStyleFor(pipelines.ActiveDescriptor, batch.Key);
                var sketchySmooth = sketchyLine &&
                                    batch.Key.RenderKey.Role == GeometryRenderRole.SurfaceMeshSilhouetteEdge;
                if (!ReferenceEquals(boundPipeline, pipeline))
                {
                    boundPipeline = pipeline;
                    lastElementBuffer = -1;
                    pipeline.Bind(vbos, pipelines.ActiveDescriptor, vboToken);
                    pipeline.ApplyEdgeStyle(roleStyle.Role, roleStyle.ColorOverride);
                    activeRoleStyle = roleStyle;
                }
                else if (roleStyle != activeRoleStyle)
                {
                    pipeline.ApplyEdgeStyle(roleStyle.Role, roleStyle.ColorOverride);
                    activeRoleStyle = roleStyle;
                }
                pipeline.ApplySketchyStyle(sketchySmooth);
                if (batch.Key.RenderKey.PointMarkerStyle == PointMarkerStyle.AutoCad)
                    pipeline.ApplyPointStyle(scene.PointDisplayMode, scene.PointDisplaySize);
                pipeline.ApplyMaterial(
                    hasMaterial,
                    batch.Key.RenderKey.MaterialColor,
                    hasMaterial ? batch.Key.RenderKey.MaterialSpecularColor : pipelines.ActiveDescriptor?.DefaultMaterialSpecularColor ?? 0u,
                    hasMaterial ? batch.Key.RenderKey.MaterialGloss : pipelines.ActiveDescriptor?.DefaultMaterialGloss ?? 0.5f,
                    twoSided: batch.Key.RenderKey.Role == GeometryRenderRole.Face3DFill);

                if (textureHandle != lastTextureHandle)
                {
                    GL.ActiveTexture(TextureUnit.Texture0);
                    GL.BindTexture(TextureTarget.Texture2D, textureHandle);
                    lastTextureHandle = textureHandle;
                }
                var indirectBuffer = resources.GetIndirectCommandHandle(batch.Chunk.Id);
                if (indirectBuffer != lastIndirectBuffer)
                {
                    GL.BindBuffer(BufferTarget.DrawIndirectBuffer, indirectBuffer);
                    lastIndirectBuffer = indirectBuffer;
                }
                if (batch.Key.UsesIndices)
                {
                    if (resources.IndexBuffer != lastElementBuffer)
                    {
                        GL.BindBuffer(BufferTarget.ElementArrayBuffer, resources.IndexBuffer);
                        lastElementBuffer = resources.IndexBuffer;
                    }
                    GL.MultiDrawElementsIndirect(
                        glPrimitive,
                        DrawElementsType.UnsignedShort,
                        (IntPtr)batch.CommandOffsetBytes,
                        batch.CommandCount,
                        Unsafe.SizeOf<ChunkDrawElementsCommand>());
                }
                else
                {
                    GL.MultiDrawArraysIndirect(
                        glPrimitive,
                        (IntPtr)batch.CommandOffsetBytes,
                        batch.CommandCount,
                        Unsafe.SizeOf<ChunkDrawArraysCommand>());
                }
                submitted++;
            }

            scene.RecordSubmittedBatchCount(submitted);
        }

        internal static void DrawOrdered2D(
            RendererContext renderer,
            RenderScene renderScene,
            List<OrderedDrawBatch> batches,
            int start,
            int end)
        {
            var scene = renderScene.Data;
            var resources = renderScene.Resources;
            var pipelines = renderer.Pipelines;
            var vbos = renderScene.VertexAndInstanceBuffers;
            GraphicsPipeline? boundPipeline = null;
            (ShadingRole Role, uint? ColorOverride) activeRoleStyle = default;
            var lastTextureHandle = -1;
            var lastIndirectBuffer = -1;
            var lastElementBuffer = -1;
            var vboToken = resources.VboBindingToken;
            var orderedHandle = renderScene.ActiveOrderedCommandBufferHandle != 0
                ? renderScene.ActiveOrderedCommandBufferHandle
                : resources.OrderedDrawCommandBuffer;
            var submitted = 0;
            var widenLines = AllowWideLines(
                pipelines.ActiveDescriptor,
                renderScene.LastOrderedCommandCount,
                renderScene.Data.DisplayLineWeight);

            for (var batchIndex = start; batchIndex < end; batchIndex++)
            {
                var batch = batches[batchIndex];
                var hasMaterial = IsMaterialBatch(batch.Key, pipelines.ActiveDescriptor);
                var textureIndex = hasMaterial && batch.Key.RenderKey.MaterialTextureIndex >= 0
                    ? batch.Key.RenderKey.MaterialTextureIndex
                    : batch.Key.RenderKey.TextureIndex;
                var textureHandle = resources.GetTextureHandle(textureIndex);
                var glPrimitive = OpenTkAdapter.ToOpenTk(batch.Key.PrimitiveType);
                var sketchyLine = ShouldUseSketchyLine(pipelines.ActiveDescriptor, batch.Key);
                var pipeline = pipelines.GetPipeline(
                    batch.Key.RenderKey.LineType,
                    glPrimitive,
                    textureHandle != 0,
                    widenLines && !sketchyLine,
                    batch.Key.RenderKey.PointMarkerStyle == PointMarkerStyle.AutoCad,
                    sketchyLine);
                var roleStyle = RoleStyleFor(pipelines.ActiveDescriptor, batch.Key);
                var sketchySmooth = sketchyLine &&
                                    batch.Key.RenderKey.Role == GeometryRenderRole.SurfaceMeshSilhouetteEdge;
                if (!ReferenceEquals(boundPipeline, pipeline))
                {
                    boundPipeline = pipeline;
                    lastElementBuffer = -1;
                    pipeline.Bind(vbos, pipelines.ActiveDescriptor, vboToken);
                    pipeline.ApplyEdgeStyle(roleStyle.Role, roleStyle.ColorOverride);
                    activeRoleStyle = roleStyle;
                }
                else if (roleStyle != activeRoleStyle)
                {
                    pipeline.ApplyEdgeStyle(roleStyle.Role, roleStyle.ColorOverride);
                    activeRoleStyle = roleStyle;
                }
                pipeline.ApplySketchyStyle(sketchySmooth);
                if (batch.Key.RenderKey.PointMarkerStyle == PointMarkerStyle.AutoCad)
                    pipeline.ApplyPointStyle(scene.PointDisplayMode, scene.PointDisplaySize);
                pipeline.ApplyMaterial(
                    hasMaterial,
                    batch.Key.RenderKey.MaterialColor,
                    hasMaterial ? batch.Key.RenderKey.MaterialSpecularColor : pipelines.ActiveDescriptor?.DefaultMaterialSpecularColor ?? 0u,
                    hasMaterial ? batch.Key.RenderKey.MaterialGloss : pipelines.ActiveDescriptor?.DefaultMaterialGloss ?? 0.5f,
                    twoSided: batch.Key.RenderKey.Role == GeometryRenderRole.Face3DFill);

                if (textureHandle != lastTextureHandle)
                {
                    GL.ActiveTexture(TextureUnit.Texture0);
                    GL.BindTexture(TextureTarget.Texture2D, textureHandle);
                    lastTextureHandle = textureHandle;
                }
                if (orderedHandle != lastIndirectBuffer)
                {
                    GL.BindBuffer(BufferTarget.DrawIndirectBuffer, orderedHandle);
                    lastIndirectBuffer = orderedHandle;
                }
                if (batch.Key.UsesIndices)
                {
                    if (resources.IndexBuffer != lastElementBuffer)
                    {
                        GL.BindBuffer(BufferTarget.ElementArrayBuffer, resources.IndexBuffer);
                        lastElementBuffer = resources.IndexBuffer;
                    }
                    GL.MultiDrawElementsIndirect(
                        glPrimitive,
                        DrawElementsType.UnsignedShort,
                        (IntPtr)batch.CommandOffsetBytes,
                        batch.CommandCount,
                        Unsafe.SizeOf<ChunkDrawElementsCommand>());
                }
                else
                {
                    GL.MultiDrawArraysIndirect(
                        glPrimitive,
                        (IntPtr)batch.CommandOffsetBytes,
                        batch.CommandCount,
                        Unsafe.SizeOf<ChunkDrawArraysCommand>());
                }
                submitted++;
            }

            scene.RecordSubmittedBatchCount(submitted);
        }

        private static bool AllowWideLines(
            VisualStyleDescriptor? descriptor,
            int orderedCommandCount,
            bool displayLineWeight) =>
            descriptor?.ShowLineweightAndLinetype == true &&
            displayLineWeight &&
            orderedCommandCount <= WideLineCommandBudget;

        private static bool ShouldUseSketchyLine(VisualStyleDescriptor? descriptor, DrawBatchKey key) =>
            descriptor is { SketchyEnabled: true } &&
            key.PrimitiveType is GeometryPrimitive.Lines or GeometryPrimitive.LineStrip or GeometryPrimitive.LineLoop &&
            key.RenderKey.Role is not (GeometryRenderRole.CurveStroke or
                GeometryRenderRole.AnnotationLine or GeometryRenderRole.AnnotationFill or
                GeometryRenderRole.Fill2D or GeometryRenderRole.Wipeout or
                GeometryRenderRole.PdfUnderlay or GeometryRenderRole.PdfUnderlayPlaceholder or
                GeometryRenderRole.WidePolylineFill or GeometryRenderRole.RasterImage);

        private static (ShadingRole Role, uint? ColorOverride) RoleStyleFor(
            VisualStyleDescriptor? descriptor,
            DrawBatchKey key)
        {
            var isEdgeRole = key.Kind == DrawBatchKind.MeshEdges ||
                             key.RenderKey.Role is GeometryRenderRole.WidePolylineOutline or
                                 GeometryRenderRole.Face3DOutline or
                                 GeometryRenderRole.Face3DPoint or GeometryRenderRole.Face3DMaskedPoint or
                                 GeometryRenderRole.SurfaceMeshEdge or
                                 GeometryRenderRole.SurfaceMeshIsoline or
                                 GeometryRenderRole.SurfaceMeshFacetEdge or
                                 GeometryRenderRole.SurfaceMeshSilhouetteEdge;
            if (isEdgeRole)
                return (ShadingRole.ModelEdge, descriptor?.EdgeColorOverride);

            // Standard is used for both native lines and triangle faces. The primitive
            // must participate in the cached role even when neither has an edge override.
            if (descriptor?.LightingModel is LightingModel.Lambert or LightingModel.Conceptual or LightingModel.Material)
            {
                if (key.RenderKey.Role is GeometryRenderRole.Standard or GeometryRenderRole.CurveStroke &&
                    key.PrimitiveType is GeometryPrimitive.Lines or GeometryPrimitive.LineStrip or GeometryPrimitive.LineLoop)
                    return (ShadingRole.NativeStroke, null);
                if (key.RenderKey.Role is GeometryRenderRole.Standard or GeometryRenderRole.Face3DFill or GeometryRenderRole.SurfaceMeshFill &&
                    key.PrimitiveType is GeometryPrimitive.Triangles or GeometryPrimitive.TriangleStrip or GeometryPrimitive.TriangleFan)
                    return (ShadingRole.ModelFace, null);
            }
            return (ShadingRole.Default, null);
        }

        private static bool IsMaterialBatch(DrawBatchKey key, VisualStyleDescriptor? descriptor) =>
            key.Kind == DrawBatchKind.Geometry &&
            descriptor?.LightingModel == LightingModel.Material &&
            key.RenderKey.HasMaterial &&
            key.RenderKey.Role is not (GeometryRenderRole.SurfaceMeshEdge or GeometryRenderRole.Wipeout) &&
            key.PrimitiveType is GeometryPrimitive.Triangles or GeometryPrimitive.TriangleStrip or GeometryPrimitive.TriangleFan;
    }
}
