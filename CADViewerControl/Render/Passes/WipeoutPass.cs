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
                // Keep the mask equal to the viewport background regardless of visual-style shading or color mode.
                renderer.Pipelines.ApplyDescriptor(new VisualStyleDescriptor
                {
                    FaceMode = FaceMode.Solid,
                    LightingModel = LightingModel.Off,
                    EdgeMode = EdgeMode.Off,
                    FaceOpacity = 1f,
                    ColorMode = ColorMode.Object,
                    SketchyEnabled = false,
                    ShowUcsIcon = false,
                    ShowCompass = false,
                });
                GL.Enable(EnableCap.Blend);
                GL.BlendFuncSeparate(
                    BlendingFactorSrc.SrcAlpha,
                    BlendingFactorDest.OneMinusSrcAlpha,
                    BlendingFactorSrc.One,
                    BlendingFactorDest.OneMinusSrcAlpha);
                GL.Enable(EnableCap.DepthTest);
                // Draw the mask at its DXF draw-order depth; foreground entities fail this test.
                GL.DepthFunc(DepthFunction.Lequal);
                GL.DepthMask(true);
                scene.Draw(renderer, frustum, SceneData.SceneDrawFilter.WipeoutsOnly);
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
