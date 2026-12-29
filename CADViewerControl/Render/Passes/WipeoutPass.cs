// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using OpenTK.Graphics.OpenGL;
using System.Runtime.CompilerServices;
using CadViewer3D.Render.VisualStyles;
using CadViewer3D.Scene;
using SceneData = CadViewer3D.Scene.Scene;

namespace CadViewer3D.Render.Passes
{
    internal static class WipeoutPass
    {
        private static readonly VisualStyleDescriptor MaskDescriptor = new()
        {
            FaceMode = FaceMode.Solid,
            LightingModel = LightingModel.Off,
            EdgeMode = EdgeMode.Off,
            FaceOpacity = 1f,
            ShowFace3DFill = true,
            ShowSurfaceMeshFill = true,
            ColorMode = ColorMode.Object,
            SketchyEnabled = false,
            ShowUcsIcon = false,
        };

        /// <summary>
        /// Writes depth only for opaque planar occluding surfaces in Hidden and Sketchy styles
        /// so edges and lines behind planar fills or 3DFACEs are occluded while preserving
        /// coplanar edge visibility via PolygonOffset.
        /// </summary>
        internal static void ExecuteDepthPrepass(
            RendererContext renderer,
            RenderScene scene,
            StyleRenderPlan plan,
            List<OrderedDrawBatch>? orderedBatches)
        {
            if (orderedBatches == null || orderedBatches.Count == 0 || !plan.DrawHiddenLineDepthPrepass)
                return;

            var state = renderer.State;
            var descriptor = plan.EffectiveDescriptor;
            var depthWasEnabled = state.DepthTest;
            var previousDepthFunction = state.DepthFunc;
            var previousDepthWriteMask = state.DepthMask;
            try
            {
                state.SetDepthTest(true);
                state.SetDepthFunc(DepthFunction.Lequal);
                state.SetDepthMask(true);
                state.SetPolygonOffset(true, 1f, 1f);
                GL.ColorMask(false, false, false, false);
                renderer.Pipelines.ApplyDescriptor(MaskDescriptor);

                for (var start = 0; start < orderedBatches.Count;)
                {
                    if (!IsPlanarDepthOccluder(orderedBatches[start], plan))
                    {
                        start++;
                        continue;
                    }

                    var end = start + 1;
                    while (end < orderedBatches.Count && IsPlanarDepthOccluder(orderedBatches[end], plan))
                        end++;
                    SceneRenderer.DrawOrdered2D(renderer, scene, orderedBatches, start, end);
                    start = end;
                }
            }
            finally
            {
                GL.ColorMask(true, true, true, true);
                state.SetPolygonOffset(false);
                renderer.Pipelines.ApplyDescriptor(descriptor);
                state.SetDepthFunc(previousDepthFunction);
                state.SetDepthMask(previousDepthWriteMask);
                state.SetDepthTest(depthWasEnabled);
            }
        }

        public static void Execute(
            RendererContext renderer,
            RenderScene scene,
            ViewFrustum frustum,
            StyleRenderPlan plan,
            uint maskColor,
            List<OrderedDrawBatch>? precollectedBatches = null,
            bool descendingPlanes = false)
        {
            var descriptor = plan.EffectiveDescriptor;
            if (!scene.Data.HasWipeouts && !scene.HasOrderedPlanarEntities)
                return;

            var orderedBatches = precollectedBatches ?? scene.CollectVisibleOrderedBatches(frustum);
            if (orderedBatches.Count == 0)
                return;

            var state = renderer.State;
            var depthWasEnabled = state.DepthTest;
            var previousBlend = state.CaptureBlend();
            var previousDepthFunction = state.DepthFunc;
            var previousDepthWriteMask = state.DepthMask;

            try
            {
                if (scene.WipeoutMaskColor != maskColor)
                {
                    var changedInstances = UpdateWipeoutInstanceColors(scene.Data, maskColor);
                    UploadMaskColorChanges(scene, changedInstances);
                    scene.WipeoutMaskColor = maskColor;
                }

                state.SetDepthTest(true);
                // Keep 3D depth as the occlusion test, while preventing one ordered
                // planar entity from changing the depth seen by the next entity.
                state.SetDepthFunc(DepthFunction.Lequal);
                state.SetDepthMask(false);

                var annotationDescriptor = plan.AnnotationDescriptor;
                var wideFillDescriptor = plan.WidePolylineFillDescriptor;
                var edgeDescriptor = plan.IsSketchy ? plan.SketchyEdgeDescriptor : descriptor;
                var hasTransparentMaterials = scene.Data.HasTransparentMaterials;
                var splitByPlaneZ = scene.Data.SpatialIndex?.HasMultiplePlanarZPlanes == true;

                if (!splitByPlaneZ)
                {
                    DrawOrderedSlice(
                        renderer, scene, orderedBatches, 0, orderedBatches.Count,
                        plan, descriptor, annotationDescriptor, wideFillDescriptor, edgeDescriptor,
                        hasTransparentMaterials, previousBlend);
                }
                else if (!descendingPlanes)
                {
                    for (var planeStart = 0; planeStart < orderedBatches.Count;)
                    {
                        var planeZ = orderedBatches[planeStart].PlaneZ;
                        var planeEnd = planeStart + 1;
                        while (planeEnd < orderedBatches.Count && orderedBatches[planeEnd].PlaneZ == planeZ)
                            planeEnd++;

                        state.SetDepthMask(false);
                        DrawOrderedSlice(
                            renderer, scene, orderedBatches, planeStart, planeEnd,
                            plan, descriptor, annotationDescriptor, wideFillDescriptor, edgeDescriptor,
                            hasTransparentMaterials, previousBlend);

                        if (planeEnd < orderedBatches.Count)
                        {
                            WritePlaneDepth(
                                renderer, scene, orderedBatches, planeStart, planeEnd,
                                plan, hasTransparentMaterials);
                        }

                        planeStart = planeEnd;
                    }
                }
                else
                {
                    // Viewing from -Z toward +Z: draw highest (farthest) Z planes first and write
                    // their opaque depth so closer lower-Z lines/transparent fills survive GL_LEQUAL.
                    for (var planeEnd = orderedBatches.Count; planeEnd > 0;)
                    {
                        var planeZ = orderedBatches[planeEnd - 1].PlaneZ;
                        var planeStart = planeEnd - 1;
                        while (planeStart > 0 && orderedBatches[planeStart - 1].PlaneZ == planeZ)
                            planeStart--;

                        state.SetDepthMask(false);
                        DrawOrderedSlice(
                            renderer, scene, orderedBatches, planeStart, planeEnd,
                            plan, descriptor, annotationDescriptor, wideFillDescriptor, edgeDescriptor,
                            hasTransparentMaterials, previousBlend);

                        if (planeStart > 0)
                        {
                            WritePlaneDepth(
                                renderer, scene, orderedBatches, planeStart, planeEnd,
                                plan, hasTransparentMaterials);
                        }

                        planeEnd = planeStart;
                    }
                }
            }
            finally
            {
                renderer.Pipelines.ApplyDescriptor(descriptor);
                state.RestoreBlend(previousBlend);
                state.SetDepthFunc(previousDepthFunction);
                state.SetDepthMask(previousDepthWriteMask);
                state.SetDepthTest(depthWasEnabled);
            }
        }

        private static void DrawOrderedSlice(
            RendererContext renderer,
            RenderScene scene,
            List<OrderedDrawBatch> orderedBatches,
            int sliceStart,
            int sliceEnd,
            StyleRenderPlan plan,
            VisualStyleDescriptor descriptor,
            VisualStyleDescriptor annotationDescriptor,
            VisualStyleDescriptor wideFillDescriptor,
            VisualStyleDescriptor edgeDescriptor,
            bool hasTransparentMaterials,
            RenderStateTracker.BlendSnapshot previousBlend)
        {
            var state = renderer.State;
            for (var start = sliceStart; start < sliceEnd;)
            {
                var lead = orderedBatches[start];
                if (!TryClassifyBatch(lead, plan, hasTransparentMaterials, out var leadKind))
                {
                    start++;
                    continue;
                }

                var end = start + 1;
                while (end < sliceEnd)
                {
                    var next = orderedBatches[end];
                    if (!TryClassifyBatch(next, plan, hasTransparentMaterials, out var nextKind) ||
                        nextKind != leadKind)
                        break;
                    end++;
                }

                ApplyRunState(
                    renderer,
                    scene,
                    descriptor,
                    annotationDescriptor,
                    wideFillDescriptor,
                    edgeDescriptor,
                    leadKind,
                    previousBlend);

                if (leadKind is OrderedRunKind.MeshEdges or OrderedRunKind.WidePolylineOutline)
                {
                    // Sketchy passes are expanded to quads by GraphicsPipelineSketchyLine;
                    // native lines keep a hairline width in every visual style.
                    state.SetLineWidth(1f);
                    try
                    {
                        if (descriptor.FaceOpacity >= 0.999f && !scene.Data.HasTransparentInstances)
                        {
                            var edgePrevBlend = state.CaptureBlend();
                            state.SetBlend(false);
                            try
                            {
                                SceneRenderer.DrawOrdered2D(renderer, scene, orderedBatches, start, end);
                            }
                            finally
                            {
                                state.RestoreBlend(edgePrevBlend);
                            }
                        }
                        else
                        {
                            SceneRenderer.DrawOrdered2D(renderer, scene, orderedBatches, start, end);
                        }
                    }
                    finally
                    {
                        state.SetLineWidth(1f);
                    }
                }
                else
                {
                    SceneRenderer.DrawOrdered2D(renderer, scene, orderedBatches, start, end);
                }

                start = end;
            }
        }

        private static void WritePlaneDepth(
            RendererContext renderer,
            RenderScene scene,
            List<OrderedDrawBatch> orderedBatches,
            int sliceStart,
            int sliceEnd,
            StyleRenderPlan plan,
            bool hasTransparentMaterials)
        {
            var state = renderer.State;
            try
            {
                GL.ColorMask(false, false, false, false);
                state.SetDepthMask(true);
                state.SetPolygonOffset(true, 1f, 1f);
                renderer.Pipelines.ApplyDescriptor(MaskDescriptor);

                for (var start = sliceStart; start < sliceEnd;)
                {
                    if (!IsPlaneDepthWriter(orderedBatches[start], plan, hasTransparentMaterials))
                    {
                        start++;
                        continue;
                    }

                    var end = start + 1;
                    while (end < sliceEnd && IsPlaneDepthWriter(orderedBatches[end], plan, hasTransparentMaterials))
                        end++;
                    SceneRenderer.DrawOrdered2D(renderer, scene, orderedBatches, start, end);
                    start = end;
                }
            }
            finally
            {
                state.SetPolygonOffset(false);
                state.SetDepthMask(false);
                GL.ColorMask(true, true, true, true);
            }
        }

        private static bool IsTrianglePrimitive(GeometryPrimitive primitive) =>
            primitive is GeometryPrimitive.Triangles or GeometryPrimitive.TriangleStrip or GeometryPrimitive.TriangleFan;

        private static bool IsPlanarDepthOccluder(OrderedDrawBatch batch, StyleRenderPlan plan)
        {
            if (!IsTrianglePrimitive(batch.Key.PrimitiveType))
                return false;
            if (batch.Key.RenderKey.HasTransparentInstance)
                return false;
            if (batch.Key.Kind == DrawBatchKind.MeshEdges)
                return false;

            return batch.Key.RenderKey.Role switch
            {
                GeometryRenderRole.Fill2D => true,
                GeometryRenderRole.WidePolylineFill => true,
                GeometryRenderRole.SurfaceMeshFill => plan.ShowSurfaceMeshFill,
                GeometryRenderRole.Face3DFill => plan.ShowFace3DFill,
                GeometryRenderRole.PdfUnderlayPlaceholder => plan.ShowPdfUnderlayPlaceholder,
                GeometryRenderRole.Standard => true,
                _ => false,
            };
        }

        private static bool IsPlaneDepthWriter(OrderedDrawBatch batch, StyleRenderPlan plan, bool hasTransparentMaterials)
        {
            if (!IsTrianglePrimitive(batch.Key.PrimitiveType))
                return false;
            if (batch.Key.RenderKey.HasTransparentInstance)
                return false;
            if (plan.EffectiveDescriptor.FaceOpacity < 0.999f)
                return false;
            if (!TryClassifyBatch(batch, plan, hasTransparentMaterials, out var kind))
                return false;
            return kind is not (OrderedRunKind.MaterialBlend or OrderedRunKind.MeshEdges or OrderedRunKind.WidePolylineOutline);
        }

        private enum OrderedRunKind : byte
        {
            Geometry = 0,
            Wipeout = 1,
            MeshEdges = 2,
            MaterialBlend = 3,
            Annotation = 4,
            WidePolylineFill = 5,
            WidePolylineOutline = 6,
            PdfUnderlayPlaceholder = 7,
        }

        private static bool TryClassifyBatch(
            OrderedDrawBatch batch,
            StyleRenderPlan plan,
            bool hasTransparentMaterials,
            out OrderedRunKind kind)
        {
            var descriptor = plan.EffectiveDescriptor;
            var role = batch.Key.RenderKey.Role;
            var isMeshEdges = batch.Key.Kind == DrawBatchKind.MeshEdges ||
                              role is GeometryRenderRole.SurfaceMeshEdge or GeometryRenderRole.Face3DOutline or
                                  GeometryRenderRole.Face3DPoint or GeometryRenderRole.Face3DMaskedPoint or
                                  GeometryRenderRole.SurfaceMeshIsoline or
                                  GeometryRenderRole.SurfaceMeshFacetEdge or
                                  GeometryRenderRole.SurfaceMeshSilhouetteEdge;
            if (isMeshEdges)
            {
                if (!plan.IsMeshEdgeRoleVisible(role))
                {
                    kind = default;
                    return false;
                }

                kind = OrderedRunKind.MeshEdges;
                return true;
            }

            if (role == GeometryRenderRole.Wipeout)
            {
                kind = OrderedRunKind.Wipeout;
                return true;
            }

            if (SceneData.SceneDrawFilter.IsAnnotationFamilyRole(role))
            {
                if (!plan.IsAnnotationRoleVisible(role))
                {
                    kind = default;
                    return false;
                }

                kind = role == GeometryRenderRole.WidePolylineFill
                    ? OrderedRunKind.WidePolylineFill
                    : OrderedRunKind.Annotation;
                return true;
            }

            if (role == GeometryRenderRole.WidePolylineOutline)
            {
                if (!plan.ShowWidePolylineOutline)
                {
                    kind = default;
                    return false;
                }

                kind = OrderedRunKind.WidePolylineOutline;
                return true;
            }

            if (role == GeometryRenderRole.PdfUnderlayPlaceholder)
            {
                if (!plan.ShowPdfUnderlayPlaceholder)
                {
                    kind = default;
                    return false;
                }

                kind = OrderedRunKind.PdfUnderlayPlaceholder;
                return true;
            }

            if (role == GeometryRenderRole.Face3DFill && !plan.ShowFace3DFill)
            {
                kind = default;
                return false;
            }

            if (role == GeometryRenderRole.SurfaceMeshFill && !plan.ShowSurfaceMeshFill)
            {
                kind = default;
                return false;
            }

            if (!plan.DrawModelFaces && IsTrianglePrimitive(batch.Key.PrimitiveType))
            {
                kind = default;
                return false;
            }

            var blendMaterial = hasTransparentMaterials &&
                                descriptor.LightingModel == LightingModel.Material &&
                                descriptor.FaceOpacity >= 0.999f &&
                                batch.Key.RenderKey.HasMaterial &&
                                batch.Key.RenderKey.MaterialHasTransparency;
            kind = blendMaterial ? OrderedRunKind.MaterialBlend : OrderedRunKind.Geometry;
            return true;
        }

        private static void ApplyRunState(
            RendererContext renderer,
            RenderScene scene,
            VisualStyleDescriptor descriptor,
            VisualStyleDescriptor annotationDescriptor,
            VisualStyleDescriptor wideFillDescriptor,
            VisualStyleDescriptor edgeDescriptor,
            OrderedRunKind kind,
            RenderStateTracker.BlendSnapshot previousBlend)
        {
            var state = renderer.State;
            switch (kind)
            {
                case OrderedRunKind.Wipeout:
                    renderer.Pipelines.ApplyDescriptor(MaskDescriptor);
                    state.SetBlend(true);
                    state.SetBlendFuncStandard();
                    break;

                case OrderedRunKind.MeshEdges:
                case OrderedRunKind.WidePolylineOutline:
                    renderer.Pipelines.ApplyDescriptor(edgeDescriptor);
                    if (scene.Data.HasTransparentInstances)
                    {
                        state.SetBlendFuncStandard();
                        state.SetBlend(true);
                    }
                    else
                    {
                        state.RestoreBlend(previousBlend);
                    }
                    break;

                case OrderedRunKind.MaterialBlend:
                    renderer.Pipelines.ApplyDescriptor(descriptor);
                    if (scene.Data.HasTransparentMaterials)
                    {
                        state.SetBlendFuncStandard();
                        state.SetBlend(true);
                    }
                    else
                    {
                        state.RestoreBlend(previousBlend);
                    }
                    break;

                case OrderedRunKind.Annotation:
                    renderer.Pipelines.ApplyDescriptor(annotationDescriptor);
                    if (scene.Data.HasTransparentInstances || scene.Data.ImageTextures.Count > 0)
                    {
                        state.SetBlendFuncStandard();
                        state.SetBlend(true);
                    }
                    else
                    {
                        state.RestoreBlend(previousBlend);
                    }
                    break;

                case OrderedRunKind.WidePolylineFill:
                    renderer.Pipelines.ApplyDescriptor(wideFillDescriptor);
                    if (wideFillDescriptor.FaceOpacity < 0.999f || scene.Data.HasTransparentInstances)
                    {
                        state.SetBlendFuncStandard();
                        state.SetBlend(true);
                    }
                    else
                    {
                        state.RestoreBlend(previousBlend);
                    }
                    break;

                case OrderedRunKind.PdfUnderlayPlaceholder:
                    renderer.Pipelines.ApplyDescriptor(descriptor);
                    if (descriptor.FaceOpacity < 0.999f || scene.Data.HasTransparentInstances)
                    {
                        state.SetBlendFuncStandard();
                        state.SetBlend(true);
                    }
                    else
                    {
                        state.RestoreBlend(previousBlend);
                    }
                    break;

                default:
                    renderer.Pipelines.ApplyDescriptor(descriptor);
                    if (descriptor.FaceOpacity < 0.999f || scene.Data.HasTransparentInstances)
                    {
                        state.SetBlendFuncStandard();
                        state.SetBlend(true);
                    }
                    else
                    {
                        state.RestoreBlend(previousBlend);
                    }
                    break;
            }
        }

        internal static int[] UpdateWipeoutInstanceColors(SceneData scene, uint maskColor)
        {
            var changedInstances = new List<int>();
            foreach (var layer in scene.Layers)
            foreach (var geometry in layer.Drawables)
            {
                if (!geometry.RenderState.IsWipeout)
                    continue;

                var firstInstance = checked((int)geometry.firstInstance);
                var instanceCount = checked((int)geometry.instanceCount);
                for (var offset = 0; offset < instanceCount; offset++)
                {
                    var instanceIndex = checked(firstInstance + offset);
                    if ((uint)instanceIndex >= (uint)scene.InstanceAttributes.Count)
                        continue;

                    var attribute = scene.InstanceAttributes[instanceIndex];
                    if (attribute.Color == maskColor)
                        continue;

                    attribute.Color = maskColor;
                    scene.InstanceAttributes[instanceIndex] = attribute;
                    changedInstances.Add(instanceIndex);
                }
            }

            return changedInstances.ToArray();
        }

        private static void UploadMaskColorChanges(RenderScene scene, IReadOnlyList<int> changedInstances)
        {
            if (changedInstances.Count == 0 || scene.Resources.InstanceBuffer == 0)
                return;

            var instanceSize = Unsafe.SizeOf<InstanceAttribute>();
            GL.BindBuffer(BufferTarget.ArrayBuffer, scene.Resources.InstanceBuffer);
            try
            {
                foreach (var instanceIndex in changedInstances)
                {
                    var attribute = scene.Data.InstanceAttributes[instanceIndex];
                    GL.BufferSubData(
                        BufferTarget.ArrayBuffer,
                        SceneGpuResources.ByteCount<InstanceAttribute>(instanceIndex),
                        instanceSize,
                        ref attribute);
                }
            }
            finally
            {
                GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
            }
        }
    }
}
