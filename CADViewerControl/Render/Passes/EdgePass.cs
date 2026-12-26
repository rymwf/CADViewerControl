// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using OpenTK.Graphics.OpenGL;
using CadViewer3D.Render.VisualStyles;
using CadViewer3D.Scene;

namespace CadViewer3D.Render.Passes
{
    internal static class EdgePass
    {
        public static void Execute(RendererContext renderer, RenderScene scene, ViewFrustum frustum, StyleRenderPlan plan)
        {
            var descriptor = plan.EffectiveDescriptor;
            if (!plan.DrawModelEdges)
                return;

            // Shown DXF weights and Sketchy pencil passes are expanded to quads by their
            // pipelines; hardware width stays a hairline.
            // PolygonOffsetFill only affects triangle/quad-expanded edges (shown lineweights or Sketchy).
            // OpenGL §14.6.5 specifies GL_POLYGON_OFFSET_LINE does not affect GL_LINES; FacePass already
            // pushes solid faces back via PolygonOffsetFill(1f, 1f).
            var state = renderer.State;
            var offsetFill = descriptor.FaceMode == FaceMode.Solid && (descriptor.ShowLineweightAndLinetype || plan.IsSketchy);
            var depthWasEnabled = state.DepthTest;
            var previousBlend = state.CaptureBlend();
            var previousDepthFunc = state.DepthFunc;
            var enableAlphaBlend = descriptor.FaceOpacity < 0.999f || scene.Data.HasTransparentInstances;

            try
            {
                state.SetLineWidth(1f);
                if (offsetFill)
                    state.SetPolygonOffset(true, -1f, -1f);

                if (descriptor.EdgeMode == EdgeMode.HiddenLines)
                    state.SetDepthTest(true);

                // Sketchy: exaggerate edge jitter / overhang relative to faces.
                if (plan.IsSketchy)
                    renderer.Pipelines.ApplyDescriptor(plan.SketchyEdgeDescriptor);

                // Opaque wireframe/edges: avoid SrcAlpha blend darkening into black clear.
                // X-ray and transparent instances keep blend so translucent colors composite.
                state.SetDepthFunc(DepthFunction.Lequal);
                if (!enableAlphaBlend)
                {
                    state.SetBlend(false);
                    scene.Draw(renderer, frustum, plan.MeshEdgesFilter);
                }
                else
                {
                    state.SetBlend(true);
                    state.SetBlendFuncStandard();
                    scene.Draw(renderer, frustum, plan.MeshEdgesFilter);
                }
            }
            finally
            {
                state.SetDepthFunc(previousDepthFunc);
                if (plan.IsSketchy)
                    renderer.Pipelines.ApplyDescriptor(descriptor);
                if (offsetFill)
                    state.SetPolygonOffset(false);
                state.RestoreBlend(previousBlend);
                state.SetLineWidth(1f);
                state.SetDepthTest(depthWasEnabled);
            }
        }
    }
}
