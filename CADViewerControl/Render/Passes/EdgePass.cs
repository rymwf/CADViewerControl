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
        public static void Execute(RendererContext renderer, RenderScene scene, ViewFrustum frustum, VisualStyleDescriptor descriptor)
        {
            if (descriptor.EdgeMode == EdgeMode.Off)
                return;

            // Shown DXF weights are expanded to quads. Hardware width remains for styles
            // that still rasterize lines, including the sketchy exaggeration.
            var width = descriptor.ShowLineweightAndLinetype
                ? 1f
                : descriptor.SketchyEnabled ? 2f : 1f;
            LineRasterState.SetWidth(width);

            // Keep edges slightly in front of shaded faces when both are drawn.
            // Wide edges are triangles, so they need fill offset rather than line offset.
            var offsetFill = descriptor.FaceMode == FaceMode.Solid && descriptor.ShowLineweightAndLinetype;
            var offsetLine = descriptor.FaceMode == FaceMode.Solid && !descriptor.ShowLineweightAndLinetype;
            if (offsetFill || offsetLine)
            {
                GL.Enable(offsetFill ? EnableCap.PolygonOffsetFill : EnableCap.PolygonOffsetLine);
                GL.PolygonOffset(-1f, -1f);
            }

            var depthWasEnabled = GL.IsEnabled(EnableCap.DepthTest);
            if (descriptor.EdgeMode == EdgeMode.HiddenLines)
                GL.Enable(EnableCap.DepthTest);

            // Sketchy: exaggerate edge jitter / overhang relative to faces.
            if (descriptor.SketchyEnabled)
            {
                renderer.Pipelines.ApplyDescriptor(new VisualStyleDescriptor
                {
                    FaceMode = descriptor.FaceMode,
                    LightingModel = descriptor.LightingModel,
                    EdgeMode = descriptor.EdgeMode,
                    FaceOpacity = descriptor.FaceOpacity,
                    ShowFace3DFill = descriptor.ShowFace3DFill,
                    ShowSurfaceMeshFill = descriptor.ShowSurfaceMeshFill,
                    ColorMode = descriptor.ColorMode,
                    SketchyEnabled = true,
                    SketchyAmount = descriptor.SketchyAmount * 2.2f,
                    ShowUcsIcon = descriptor.ShowUcsIcon,
                    ShowLineweightAndLinetype = descriptor.ShowLineweightAndLinetype,
                });
            }

            // Opaque wireframe/edges: avoid SrcAlpha blend darkening into black clear.
            // X-ray keeps blend so translucent faces behind edges still composite.
            if (descriptor.FaceOpacity >= 0.999f)
            {
                LineRasterState.DrawWithLequalDepth(() =>
                    LineRasterState.DrawOpaque(() =>
                        scene.Draw(renderer, frustum, SceneData.SceneDrawFilter.MeshEdgesOnly)));
            }
            else
            {
                LineRasterState.DrawWithLequalDepth(() =>
                    scene.Draw(renderer, frustum, SceneData.SceneDrawFilter.MeshEdgesOnly));
            }

            if (descriptor.SketchyEnabled)
                renderer.Pipelines.ApplyDescriptor(descriptor);

            if (offsetFill || offsetLine)
            {
                GL.PolygonOffset(0f, 0f);
                GL.Disable(offsetFill ? EnableCap.PolygonOffsetFill : EnableCap.PolygonOffsetLine);
            }

            LineRasterState.SetWidth(1f);

            if (!depthWasEnabled)
                GL.Disable(EnableCap.DepthTest);
        }
    }
}
