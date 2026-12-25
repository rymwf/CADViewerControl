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
        public static void Execute(
            RendererContext renderer,
            RenderScene scene,
            ViewFrustum frustum,
            StyleRenderPlan plan,
            uint maskColor,
            List<OrderedDrawBatch>? precollectedBatches = null)
        {
            var descriptor = plan.Descriptor;
            if (!scene.Data.HasWipeouts && !scene.HasOrderedPlanarEntities)
                return;

            var orderedBatches = precollectedBatches ?? scene.CollectVisibleOrderedBatches(frustum);
            if (orderedBatches.Count == 0)
                return;

            var depthWasEnabled = GL.IsEnabled(EnableCap.DepthTest);
            var blendWasEnabled = GL.IsEnabled(EnableCap.Blend);
            GL.GetInteger(GetPName.DepthFunc, out var previousDepthFunction);
            GL.GetInteger(GetPName.BlendSrcRgb, out var previousBlendSourceRgb);
            GL.GetInteger(GetPName.BlendDstRgb, out var previousBlendDestinationRgb);
            GL.GetInteger(GetPName.BlendSrcAlpha, out var previousBlendSourceAlpha);
            GL.GetInteger(GetPName.BlendDstAlpha, out var previousBlendDestinationAlpha);
            GL.GetBoolean(GetPName.DepthWritemask, out var previousDepthWriteMask);

            try
            {
                if (scene.WipeoutMaskColor != maskColor)
                {
                    var changedInstances = UpdateWipeoutInstanceColors(scene.Data, maskColor);
                    UploadMaskColorChanges(scene, changedInstances);
                    scene.WipeoutMaskColor = maskColor;
                }

                GL.Enable(EnableCap.DepthTest);
                // Keep 3D depth as the occlusion test, while preventing one ordered
                // planar entity from changing the depth seen by the next entity.
                GL.DepthFunc(DepthFunction.Lequal);
                GL.DepthMask(false);

                var maskDescriptor = new VisualStyleDescriptor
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
                var annotationDescriptor = plan.AnnotationDescriptor;
                var wideFillDescriptor = plan.WidePolylineFillDescriptor;
                var edgeDescriptor = plan.IsSketchy ? plan.CreateSketchyEdgeDescriptor() : descriptor;

                var hasTransparentMaterials = scene.Data.HasTransparentMaterials;
                for (var start = 0; start < orderedBatches.Count;)
                {
                    var lead = orderedBatches[start];
                    if (!TryClassifyBatch(lead, plan, hasTransparentMaterials, out var leadKind))
                    {
                        start++;
                        continue;
                    }

                    var end = start + 1;
                    while (end < orderedBatches.Count)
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
                        maskDescriptor,
                        annotationDescriptor,
                        wideFillDescriptor,
                        edgeDescriptor,
                        leadKind,
                        blendWasEnabled,
                        previousBlendSourceRgb,
                        previousBlendDestinationRgb,
                        previousBlendSourceAlpha,
                        previousBlendDestinationAlpha);

                    if (leadKind is OrderedRunKind.MeshEdges or OrderedRunKind.WidePolylineOutline)
                    {
                        // Sketchy passes are expanded to quads by GraphicsPipelineSketchyLine;
                        // native lines keep a hairline width in every visual style.
                        LineRasterState.SetWidth(1f);
                        try
                        {
                            if (descriptor.FaceOpacity >= 0.999f && !scene.Data.HasTransparentInstances)
                            {
                                var wasBlendEnabled = GL.IsEnabled(EnableCap.Blend);
                                if (wasBlendEnabled)
                                    GL.Disable(EnableCap.Blend);
                                try
                                {
                                    SceneRenderer.DrawOrdered2D(renderer, scene, orderedBatches, start, end);
                                }
                                finally
                                {
                                    if (wasBlendEnabled)
                                        GL.Enable(EnableCap.Blend);
                                }
                            }
                            else
                            {
                                SceneRenderer.DrawOrdered2D(renderer, scene, orderedBatches, start, end);
                            }
                        }
                        finally
                        {
                            LineRasterState.SetWidth(1f);
                        }
                    }
                    else
                    {
                        SceneRenderer.DrawOrdered2D(renderer, scene, orderedBatches, start, end);
                    }

                    start = end;
                }
            }
            finally
            {
                renderer.Pipelines.ApplyDescriptor(descriptor);
                GL.BlendFuncSeparate(
                    (BlendingFactorSrc)previousBlendSourceRgb,
                    (BlendingFactorDest)previousBlendDestinationRgb,
                    (BlendingFactorSrc)previousBlendSourceAlpha,
                    (BlendingFactorDest)previousBlendDestinationAlpha);
                GL.DepthFunc((DepthFunction)previousDepthFunction);
                GL.DepthMask(previousDepthWriteMask);
                if (!blendWasEnabled)
                    GL.Disable(EnableCap.Blend);
                if (!depthWasEnabled)
                    GL.Disable(EnableCap.DepthTest);
            }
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
            var descriptor = plan.Descriptor;
            var role = batch.Key.RenderKey.Role;
            var isMeshEdges = batch.Key.Kind == DrawBatchKind.MeshEdges ||
                              role is GeometryRenderRole.SurfaceMeshEdge or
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

            if (!plan.DrawModelFaces &&
                batch.Key.PrimitiveType is GeometryPrimitive.Triangles or GeometryPrimitive.TriangleStrip or GeometryPrimitive.TriangleFan)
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
            VisualStyleDescriptor maskDescriptor,
            VisualStyleDescriptor annotationDescriptor,
            VisualStyleDescriptor wideFillDescriptor,
            VisualStyleDescriptor edgeDescriptor,
            OrderedRunKind kind,
            bool blendWasEnabled,
            int previousBlendSourceRgb,
            int previousBlendDestinationRgb,
            int previousBlendSourceAlpha,
            int previousBlendDestinationAlpha)
        {
            switch (kind)
            {
                case OrderedRunKind.Wipeout:
                    renderer.Pipelines.ApplyDescriptor(maskDescriptor);
                    GL.Enable(EnableCap.Blend);
                    GL.BlendFuncSeparate(
                        BlendingFactorSrc.SrcAlpha,
                        BlendingFactorDest.OneMinusSrcAlpha,
                        BlendingFactorSrc.One,
                        BlendingFactorDest.OneMinusSrcAlpha);
                    break;

                case OrderedRunKind.MeshEdges:
                case OrderedRunKind.WidePolylineOutline:
                    renderer.Pipelines.ApplyDescriptor(edgeDescriptor);
                    if (scene.Data.HasTransparentInstances)
                    {
                        GL.BlendFuncSeparate(
                            BlendingFactorSrc.SrcAlpha,
                            BlendingFactorDest.OneMinusSrcAlpha,
                            BlendingFactorSrc.One,
                            BlendingFactorDest.OneMinusSrcAlpha);
                        GL.Enable(EnableCap.Blend);
                    }
                    else
                    {
                        RestoreBlend(
                            blendWasEnabled,
                            previousBlendSourceRgb,
                            previousBlendDestinationRgb,
                            previousBlendSourceAlpha,
                            previousBlendDestinationAlpha);
                    }
                    break;

                case OrderedRunKind.MaterialBlend:
                    renderer.Pipelines.ApplyDescriptor(descriptor);
                    if (scene.Data.HasTransparentMaterials)
                    {
                        GL.BlendFuncSeparate(
                            BlendingFactorSrc.SrcAlpha,
                            BlendingFactorDest.OneMinusSrcAlpha,
                            BlendingFactorSrc.One,
                            BlendingFactorDest.OneMinusSrcAlpha);
                        GL.Enable(EnableCap.Blend);
                    }
                    else
                    {
                        RestoreBlend(
                            blendWasEnabled,
                            previousBlendSourceRgb,
                            previousBlendDestinationRgb,
                            previousBlendSourceAlpha,
                            previousBlendDestinationAlpha);
                    }
                    break;

                case OrderedRunKind.Annotation:
                    renderer.Pipelines.ApplyDescriptor(annotationDescriptor);
                    if (scene.Data.HasTransparentInstances)
                    {
                        GL.BlendFuncSeparate(
                            BlendingFactorSrc.SrcAlpha,
                            BlendingFactorDest.OneMinusSrcAlpha,
                            BlendingFactorSrc.One,
                            BlendingFactorDest.OneMinusSrcAlpha);
                        GL.Enable(EnableCap.Blend);
                    }
                    else
                    {
                        RestoreBlend(
                            blendWasEnabled,
                            previousBlendSourceRgb,
                            previousBlendDestinationRgb,
                            previousBlendSourceAlpha,
                            previousBlendDestinationAlpha);
                    }
                    break;

                case OrderedRunKind.WidePolylineFill:
                    renderer.Pipelines.ApplyDescriptor(wideFillDescriptor);
                    if (wideFillDescriptor.FaceOpacity < 0.999f || scene.Data.HasTransparentInstances)
                    {
                        GL.BlendFuncSeparate(
                            BlendingFactorSrc.SrcAlpha,
                            BlendingFactorDest.OneMinusSrcAlpha,
                            BlendingFactorSrc.One,
                            BlendingFactorDest.OneMinusSrcAlpha);
                        GL.Enable(EnableCap.Blend);
                    }
                    else
                    {
                        RestoreBlend(
                            blendWasEnabled,
                            previousBlendSourceRgb,
                            previousBlendDestinationRgb,
                            previousBlendSourceAlpha,
                            previousBlendDestinationAlpha);
                    }
                    break;

                case OrderedRunKind.PdfUnderlayPlaceholder:
                    renderer.Pipelines.ApplyDescriptor(descriptor);
                    if (descriptor.FaceOpacity < 0.999f || scene.Data.HasTransparentInstances)
                    {
                        GL.BlendFuncSeparate(
                            BlendingFactorSrc.SrcAlpha,
                            BlendingFactorDest.OneMinusSrcAlpha,
                            BlendingFactorSrc.One,
                            BlendingFactorDest.OneMinusSrcAlpha);
                        GL.Enable(EnableCap.Blend);
                    }
                    else
                    {
                        RestoreBlend(
                            blendWasEnabled,
                            previousBlendSourceRgb,
                            previousBlendDestinationRgb,
                            previousBlendSourceAlpha,
                            previousBlendDestinationAlpha);
                    }
                    break;

                default:
                    renderer.Pipelines.ApplyDescriptor(descriptor);
                    if (scene.Data.HasTransparentInstances)
                    {
                        GL.BlendFuncSeparate(
                            BlendingFactorSrc.SrcAlpha,
                            BlendingFactorDest.OneMinusSrcAlpha,
                            BlendingFactorSrc.One,
                            BlendingFactorDest.OneMinusSrcAlpha);
                        GL.Enable(EnableCap.Blend);
                    }
                    else
                    {
                        RestoreBlend(
                            blendWasEnabled,
                            previousBlendSourceRgb,
                            previousBlendDestinationRgb,
                            previousBlendSourceAlpha,
                            previousBlendDestinationAlpha);
                    }
                    break;
            }
        }

        private static void RestoreBlend(
            bool blendWasEnabled,
            int previousBlendSourceRgb,
            int previousBlendDestinationRgb,
            int previousBlendSourceAlpha,
            int previousBlendDestinationAlpha)
        {
            GL.BlendFuncSeparate(
                (BlendingFactorSrc)previousBlendSourceRgb,
                (BlendingFactorDest)previousBlendDestinationRgb,
                (BlendingFactorSrc)previousBlendSourceAlpha,
                (BlendingFactorDest)previousBlendDestinationAlpha);
            if (blendWasEnabled)
                GL.Enable(EnableCap.Blend);
            else
                GL.Disable(EnableCap.Blend);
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
            GL.GetInteger(GetPName.ArrayBufferBinding, out var previousArrayBuffer);
            GL.BindBuffer(BufferTarget.ArrayBuffer, scene.Resources.InstanceBuffer);
            try
            {
                foreach (var instanceIndex in changedInstances)
                {
                    var attribute = scene.Data.InstanceAttributes[instanceIndex];
                    GL.BufferSubData(
                        BufferTarget.ArrayBuffer,
                        instanceIndex * instanceSize,
                        instanceSize,
                        new[] { attribute });
                }
            }
            finally
            {
                GL.BindBuffer(BufferTarget.ArrayBuffer, previousArrayBuffer);
            }
        }
    }
}
