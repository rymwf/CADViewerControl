// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using CadViewer3D.Scene;
using SceneData = CadViewer3D.Scene.Scene;

namespace CadViewer3D.Render.VisualStyles
{
    /// <summary>
    /// Converts a visual style descriptor into per-pass draw decisions so entity roles
    /// (model faces, model edges, annotations, external resources) do not test style flags ad hoc.
    /// </summary>
    internal sealed class StyleRenderPlan
    {
        private StyleRenderPlan(VisualStyleDescriptor descriptor)
        {
            Descriptor = descriptor;
            AnnotationDescriptor = VisualStyleCatalog.ForAnnotations(descriptor);
        }

        internal VisualStyleDescriptor Descriptor { get; }
        internal VisualStyleDescriptor AnnotationDescriptor { get; }

        internal bool DrawModelFaces => Descriptor.FaceMode == FaceMode.Solid;
        internal bool DrawModelEdges => Descriptor.EdgeMode != EdgeMode.Off;
        internal bool DrawHiddenLineDepthPrepass => Descriptor.EdgeMode == EdgeMode.HiddenLines;
        internal bool ShowFace3DFill => Descriptor.ShowFace3DFill;
        internal bool ShowSurfaceMeshFill => Descriptor.ShowSurfaceMeshFill;
        internal bool IsSketchy => Descriptor.SketchyEnabled;

        internal SceneData.SceneDrawFilter DepthPrepassFilter =>
            SceneData.SceneDrawFilter.SolidFacesOnly with
            {
                ExcludeFace3DFill = !ShowFace3DFill,
                ExcludeSurfaceMeshFill = !ShowSurfaceMeshFill,
                ExcludeAnnotationFill = true
            };

        internal SceneData.SceneDrawFilter NativeLinesFilter => SceneData.SceneDrawFilter.NativeLinesOnly;
        internal SceneData.SceneDrawFilter FilledAnnotationsFilter => SceneData.SceneDrawFilter.FilledAnnotationsOnly;
        internal SceneData.SceneDrawFilter MeshEdgesFilter => SceneData.SceneDrawFilter.MeshEdgesOnly;

        internal SceneData.SceneDrawFilter FaceFilter(bool excludeMaterialFaces) =>
            SceneData.SceneDrawFilter.FacesAndNativeLinesWithoutAnnotations with
            {
                ExcludeFace3DFill = !ShowFace3DFill,
                ExcludeSurfaceMeshFill = !ShowSurfaceMeshFill,
                ExcludeMaterialFaces = excludeMaterialFaces,
                ExcludeAnnotationFill = true
            };

        internal VisualStyleDescriptor CreateSketchyEdgeDescriptor() => new()
        {
            FaceMode = Descriptor.FaceMode,
            LightingModel = Descriptor.LightingModel,
            EdgeMode = Descriptor.EdgeMode,
            FaceOpacity = Descriptor.FaceOpacity,
            ShowFace3DFill = Descriptor.ShowFace3DFill,
            ShowSurfaceMeshFill = Descriptor.ShowSurfaceMeshFill,
            ColorMode = Descriptor.ColorMode,
            SketchyEnabled = true,
            SketchyAmount = Descriptor.SketchyAmount * 2.2f,
            ShowUcsIcon = Descriptor.ShowUcsIcon,
            ShowLineweightAndLinetype = Descriptor.ShowLineweightAndLinetype,
        };

        internal static StyleRenderPlan From(VisualStyleDescriptor descriptor) => new(descriptor);
    }
}
