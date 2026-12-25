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
            WidePolylineFillDescriptor = VisualStyleCatalog.ForWidePolylineFill(descriptor);
        }

        internal VisualStyleDescriptor Descriptor { get; }
        internal VisualStyleDescriptor AnnotationDescriptor { get; }
        internal VisualStyleDescriptor WidePolylineFillDescriptor { get; }

        internal bool DrawModelFaces => Descriptor.FaceMode == FaceMode.Solid;
        internal bool DrawModelEdges => Descriptor.EdgeMode != EdgeMode.Off;
        internal bool DrawHiddenLineDepthPrepass => Descriptor.EdgeMode == EdgeMode.HiddenLines;
        internal bool ShowFace3DFill => Descriptor.ShowFace3DFill;
        internal bool ShowSurfaceMeshFill => Descriptor.ShowSurfaceMeshFill;
        internal bool ShowFill2D => Descriptor.ShowFill2D;
        internal bool ShowWidePolylineFill => ShowFill2D && DrawModelFaces;
        /// <summary>
        /// Wide polyline boundaries are ribbon edges: AutoCAD renders them only when the visual
        /// style's Edge style model is not None (hidden by Shaded and Realistic).
        /// </summary>
        internal bool ShowWidePolylineOutline => DrawModelEdges;
        internal bool ShowPdfUnderlayContent => Descriptor.ShowPdfUnderlayContent;
        internal bool ShowPdfUnderlayPlaceholder => !ShowPdfUnderlayContent && DrawModelFaces;
        internal bool ShowPdfUnderlayFrame => true;
        internal bool ShowRasterImages => true;
        internal bool IsSketchy => Descriptor.SketchyEnabled;
        internal bool ShowSurfaceMeshIsolines =>
            DrawModelEdges && Descriptor.EdgeStyleModel == EdgeStyleModel.Isolines;
        internal bool ShowSurfaceMeshFacetEdges =>
            DrawModelEdges && Descriptor.EdgeStyleModel == EdgeStyleModel.FacetEdges;
        internal bool ShowSurfaceMeshSilhouettes =>
            ShowSurfaceMeshFacetEdges && Descriptor.ShowSilhouetteEdges;

        internal bool IsMeshEdgeRoleVisible(GeometryRenderRole role) => role switch
        {
            GeometryRenderRole.SurfaceMeshIsoline => ShowSurfaceMeshIsolines,
            GeometryRenderRole.SurfaceMeshFacetEdge => ShowSurfaceMeshFacetEdges,
            GeometryRenderRole.SurfaceMeshSilhouetteEdge => ShowSurfaceMeshSilhouettes,
            _ => DrawModelEdges,
        };

        internal SceneData.SceneDrawFilter DepthPrepassFilter =>
            SceneData.SceneDrawFilter.SolidFacesOnly with
            {
                ExcludeFace3DFill = !ShowFace3DFill,
                ExcludeSurfaceMeshFill = !ShowSurfaceMeshFill,
                ExcludeAnnotationFill = true
            };

        internal SceneData.SceneDrawFilter NativeLinesFilter =>
            SceneData.SceneDrawFilter.NativeLinesOnly with
            {
                ExcludeWidePolylineOutline = !ShowWidePolylineOutline
            };
        internal SceneData.SceneDrawFilter FilledAnnotationsFilter =>
            SceneData.SceneDrawFilter.FilledAnnotationsOnly with
            {
                ExcludeFill2D = !ShowFill2D,
                ExcludeWidePolylineFill = !ShowWidePolylineFill,
                ExcludePdfUnderlay = !ShowPdfUnderlayContent
            };
        internal SceneData.SceneDrawFilter WidePolylineFillFilter =>
            SceneData.SceneDrawFilter.FilledAnnotationsOnly with
            {
                OnlyWidePolylineFill = true,
                ExcludeWidePolylineFill = !ShowWidePolylineFill
            };
        internal SceneData.SceneDrawFilter WidePolylineOutlineFilter =>
            SceneData.SceneDrawFilter.NativeLinesOnly with
            {
                OnlyWidePolylineOutline = true,
                ExcludeWidePolylineOutline = !ShowWidePolylineOutline
            };
        internal SceneData.SceneDrawFilter MeshEdgesFilter => SceneData.SceneDrawFilter.MeshEdgesOnly with
            {
                IncludeSurfaceMeshIsolines = ShowSurfaceMeshIsolines,
                IncludeSurfaceMeshFacetEdges = ShowSurfaceMeshFacetEdges,
                IncludeSurfaceMeshSilhouettes = ShowSurfaceMeshSilhouettes,
            };

        internal SceneData.SceneDrawFilter FaceFilter(bool? transparentMaterialFilter = null) =>
            SceneData.SceneDrawFilter.FacesAndNativeLinesWithoutAnnotations with
            {
                ExcludeFace3DFill = !ShowFace3DFill,
                ExcludeSurfaceMeshFill = !ShowSurfaceMeshFill,
                TransparentMaterialFilter = transparentMaterialFilter,
                ExcludeAnnotationFill = true,
                ExcludeWidePolylineOutline = !ShowWidePolylineOutline,
                ExcludePdfUnderlayPlaceholder = !ShowPdfUnderlayPlaceholder
            };

        /// <summary>Whether an annotation/2D role batch should be drawn as part of the ordered annotation run.</summary>
        internal bool IsAnnotationRoleVisible(GeometryRenderRole role) => role switch
        {
            GeometryRenderRole.Fill2D => ShowFill2D,
            GeometryRenderRole.WidePolylineFill => ShowWidePolylineFill,
            GeometryRenderRole.PdfUnderlay => ShowPdfUnderlayContent,
            GeometryRenderRole.RasterImage => ShowRasterImages,
            _ => true,
        };

        internal VisualStyleDescriptor CreateSketchyEdgeDescriptor() => new()
        {
            FaceMode = Descriptor.FaceMode,
            LightingModel = Descriptor.LightingModel,
            EdgeMode = Descriptor.EdgeMode,
            FaceOpacity = Descriptor.FaceOpacity,
            LightingAmbient = Descriptor.LightingAmbient,
            LightingDiffusePrimary = Descriptor.LightingDiffusePrimary,
            LightingDiffuseSecondary = Descriptor.LightingDiffuseSecondary,
            SpecularExponent = Descriptor.SpecularExponent,
            SpecularPrimary = Descriptor.SpecularPrimary,
            SpecularSecondary = Descriptor.SpecularSecondary,
            DefaultMaterialSpecularColor = Descriptor.DefaultMaterialSpecularColor,
            DefaultMaterialGloss = Descriptor.DefaultMaterialGloss,
            ShowFace3DFill = Descriptor.ShowFace3DFill,
            ShowSurfaceMeshFill = Descriptor.ShowSurfaceMeshFill,
            ShowFill2D = Descriptor.ShowFill2D,
            ShowPdfUnderlayContent = Descriptor.ShowPdfUnderlayContent,
            EdgeStyleModel = Descriptor.EdgeStyleModel,
            EdgeCreaseAngleDegrees = Descriptor.EdgeCreaseAngleDegrees,
            ShowSilhouetteEdges = Descriptor.ShowSilhouetteEdges,
            EdgeColorOverride = Descriptor.EdgeColorOverride,
            ColorMode = Descriptor.ColorMode,
            SketchyEnabled = true,
            SketchyAmount = Descriptor.SketchyAmount * 2.2f,
            ShowUcsIcon = Descriptor.ShowUcsIcon,
            ShowLineweightAndLinetype = Descriptor.ShowLineweightAndLinetype,
        };

        internal static StyleRenderPlan From(VisualStyleDescriptor descriptor) => new(descriptor);
    }
}
