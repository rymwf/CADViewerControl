// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using OpenTK.Graphics.OpenGL;
using CadViewer3D.Render.VisualStyles;
using CadViewer3D.Scene;
using SceneData = CadViewer3D.Scene.Scene;

namespace CadViewer3D.Render.Passes
{
    internal static class EdgePass
    {
        public static void Execute(RendererContext renderer, RenderScene scene, ViewFrustum frustum, StyleRenderPlan plan)
        {
            var descriptor = plan.Descriptor;
            if (!plan.DrawModelEdges)
                return;

            // Shown DXF weights and Sketchy pencil passes are expanded to quads by their
            // pipelines; hardware width stays a hairline.
            var offsetFill = descriptor.FaceMode == FaceMode.Solid && descriptor.ShowLineweightAndLinetype;
            var offsetLine = descriptor.FaceMode == FaceMode.Solid && !descriptor.ShowLineweightAndLinetype;
            var depthWasEnabled = GL.IsEnabled(EnableCap.DepthTest);
            var blendWasEnabled = GL.IsEnabled(EnableCap.Blend);
            GL.GetInteger(GetPName.BlendSrcRgb, out var previousBlendSourceRgb);
            GL.GetInteger(GetPName.BlendDstRgb, out var previousBlendDestinationRgb);
            GL.GetInteger(GetPName.BlendSrcAlpha, out var previousBlendSourceAlpha);
            GL.GetInteger(GetPName.BlendDstAlpha, out var previousBlendDestinationAlpha);
            var enableAlphaBlend = descriptor.FaceOpacity < 0.999f || scene.Data.HasTransparentInstances;

            try
            {
                LineRasterState.SetWidth(1f);
                // Keep edges slightly in front of shaded faces when both are drawn.
                // Wide edges are triangles, so they need fill offset rather than line offset.
                if (offsetFill || offsetLine)
                {
                    GL.Enable(offsetFill ? EnableCap.PolygonOffsetFill : EnableCap.PolygonOffsetLine);
                    GL.PolygonOffset(-1f, -1f);
                }

                if (descriptor.EdgeMode == EdgeMode.HiddenLines)
                    GL.Enable(EnableCap.DepthTest);

                // Sketchy: exaggerate edge jitter / overhang relative to faces.
                if (plan.IsSketchy)
                    renderer.Pipelines.ApplyDescriptor(plan.CreateSketchyEdgeDescriptor());

                // Opaque wireframe/edges: avoid SrcAlpha blend darkening into black clear.
                // X-ray and transparent instances keep blend so translucent colors composite.
                GL.GetInteger(GetPName.DepthFunc, out var previousDepthFunc);
                GL.DepthFunc(DepthFunction.Lequal);
                try
                {
                    if (!enableAlphaBlend)
                    {
                        if (blendWasEnabled)
                            GL.Disable(EnableCap.Blend);
                        scene.Draw(renderer, frustum, plan.MeshEdgesFilter);
                    }
                    else
                    {
                        GL.Enable(EnableCap.Blend);
                        GL.BlendFuncSeparate(
                            BlendingFactorSrc.SrcAlpha,
                            BlendingFactorDest.OneMinusSrcAlpha,
                            BlendingFactorSrc.One,
                            BlendingFactorDest.OneMinusSrcAlpha);
                        scene.Draw(renderer, frustum, plan.MeshEdgesFilter);
                    }
                }
                finally
                {
                    GL.DepthFunc((DepthFunction)previousDepthFunc);
                }
            }
            finally
            {
                if (plan.IsSketchy)
                    renderer.Pipelines.ApplyDescriptor(descriptor);

                if (offsetFill || offsetLine)
                {
                    GL.PolygonOffset(0f, 0f);
                    GL.Disable(offsetFill ? EnableCap.PolygonOffsetFill : EnableCap.PolygonOffsetLine);
                }

                GL.BlendFuncSeparate(
                    (BlendingFactorSrc)previousBlendSourceRgb,
                    (BlendingFactorDest)previousBlendDestinationRgb,
                    (BlendingFactorSrc)previousBlendSourceAlpha,
                    (BlendingFactorDest)previousBlendDestinationAlpha);
                if (!blendWasEnabled)
                    GL.Disable(EnableCap.Blend);

                LineRasterState.SetWidth(1f);

                if (!depthWasEnabled)
                    GL.Disable(EnableCap.DepthTest);
            }
        }
    }
}
