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
            VisualStyleDescriptor descriptor,
            uint maskColor)
        {
            var hasOrderedEntities = scene.Data.Layers
                .SelectMany(layer => layer.Drawables)
                .Any(mesh => mesh.EntityRanges.Any(range =>
                    range.IsVisible && range.IsPlanar2D && range.DrawOrderKey != null));
            if (!scene.Data.HasWipeouts && !hasOrderedEntities)
                return;

            var orderedBatches = scene.CollectVisibleOrderedBatches(frustum);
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
                    ShowCompass = false,
                };
                var maskDescriptorActive = false;
                foreach (var batch in orderedBatches)
                {
                    var isMeshEdges = batch.Key.Kind == DrawBatchKind.MeshEdges ||
                                      batch.Key.RenderKey.Role == GeometryRenderRole.SurfaceMeshEdge;
                    if (isMeshEdges && descriptor.EdgeMode == EdgeMode.Off)
                        continue;

                    var isWipeout = batch.Key.RenderKey.Role == GeometryRenderRole.Wipeout;
                    if (isWipeout != maskDescriptorActive)
                    {
                        renderer.Pipelines.ApplyDescriptor(isWipeout ? maskDescriptor : descriptor);
                        maskDescriptorActive = isWipeout;
                    }

                    if (!isWipeout && !isMeshEdges && descriptor.FaceMode == FaceMode.None &&
                        (batch.Key.PrimitiveType is PrimitiveType.Triangles or PrimitiveType.TriangleStrip or PrimitiveType.TriangleFan) &&
                        batch.Key.RenderKey.Role != GeometryRenderRole.AnnotationFill)
                        continue;

                    if (isWipeout)
                    {
                        GL.Enable(EnableCap.Blend);
                        GL.BlendFuncSeparate(
                            BlendingFactorSrc.SrcAlpha,
                            BlendingFactorDest.OneMinusSrcAlpha,
                            BlendingFactorSrc.One,
                            BlendingFactorDest.OneMinusSrcAlpha);
                    }
                    else
                    {
                        var blendMaterial = !isMeshEdges && descriptor.LightingModel == LightingModel.Material &&
                                            descriptor.FaceOpacity >= 0.999f && scene.Data.HasTransparentMaterials &&
                                            batch.Key.RenderKey.HasMaterial;
                        if (blendMaterial)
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
                    }

                    if (isMeshEdges)
                    {
                        var width = descriptor.ShowLineweightAndLinetype ? 1f : descriptor.SketchyEnabled ? 2f : 1f;
                        LineRasterState.SetWidth(width);
                        try
                        {
                            if (descriptor.FaceOpacity >= 0.999f)
                                LineRasterState.DrawOpaque(() => SceneRenderer.DrawOrdered2D(renderer, scene, new[] { batch }));
                            else
                                SceneRenderer.DrawOrdered2D(renderer, scene, new[] { batch });
                        }
                        finally
                        {
                            LineRasterState.SetWidth(1f);
                        }
                    }
                    else
                    {
                        SceneRenderer.DrawOrdered2D(renderer, scene, new[] { batch });
                    }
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
