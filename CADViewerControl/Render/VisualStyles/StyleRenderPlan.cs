// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Runtime.CompilerServices;
using CadViewer3D.Scene;
using MediaColor = System.Windows.Media.Color;
using SceneData = CadViewer3D.Scene.Scene;

namespace CadViewer3D.Render.VisualStyles
{
    /// <summary>
    /// Converts a visual style descriptor into per-pass draw decisions so entity roles
    /// (model faces, model edges, annotations, external resources) do not test style flags ad hoc.
    /// </summary>
    internal sealed class StyleRenderPlan
    {
        private sealed class CachedStylePlans
        {
            internal StyleRenderPlan? DarkPlan;
            internal StyleRenderPlan? LightPlan;
        }

        private static readonly ConditionalWeakTable<VisualStyleDescriptor, CachedStylePlans> PlanCache = new();

        private StyleRenderPlan(VisualStyleDescriptor descriptor, bool isLightBackground)
        {
            Descriptor = descriptor;
            IsLightBackground = isLightBackground;
            var resolvedEdgeOverride = ViewportBackground.ResolveEdgeColorOverride(descriptor.EdgeColorOverride, isLightBackground);
            EffectiveDescriptor = VisualStyleCatalog.WithEdgeColorOverride(descriptor, resolvedEdgeOverride);
            AnnotationDescriptor = VisualStyleCatalog.ForAnnotations(EffectiveDescriptor);
            WidePolylineFillDescriptor = VisualStyleCatalog.ForWidePolylineFill(EffectiveDescriptor);
            SketchyEdgeDescriptor = BuildSketchyEdgeDescriptor(EffectiveDescriptor);
        }

        internal VisualStyleDescriptor Descriptor { get; }
        internal VisualStyleDescriptor EffectiveDescriptor { get; }
        internal VisualStyleDescriptor AnnotationDescriptor { get; }
        internal VisualStyleDescriptor WidePolylineFillDescriptor { get; }
        internal VisualStyleDescriptor SketchyEdgeDescriptor { get; }
        internal bool IsLightBackground { get; }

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
            GeometryRenderRole.Face3DOutline => Descriptor.ShowFace3DOutlines && DrawModelEdges,
            GeometryRenderRole.Face3DPoint => Descriptor.ShowFace3DPoints && DrawModelEdges,
            GeometryRenderRole.Face3DMaskedPoint => Descriptor.ShowFace3DMaskedPoints && DrawModelEdges,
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
                ExcludeAnnotationFill = true,
                AnyTransparentFilter = false,
                IncludeMaterialTransparencyInFilter = Descriptor.LightingModel == LightingModel.Material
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
                IncludeFace3DOutlines = Descriptor.ShowFace3DOutlines && DrawModelEdges,
                IncludeFace3DPoints = Descriptor.ShowFace3DPoints && DrawModelEdges,
                IncludeFace3DMaskedPoints = Descriptor.ShowFace3DMaskedPoints && DrawModelEdges,
            };

        internal SceneData.SceneDrawFilter FaceFilter(
            bool? transparentMaterialFilter = null,
            bool? transparentEntityFilter = null) =>
            SceneData.SceneDrawFilter.FacesAndNativeLinesWithoutAnnotations with
            {
                ExcludeFace3DFill = !ShowFace3DFill,
                ExcludeSurfaceMeshFill = !ShowSurfaceMeshFill,
                TransparentMaterialFilter = transparentMaterialFilter,
                TransparentEntityFilter = transparentEntityFilter,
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

        internal VisualStyleDescriptor CreateSketchyEdgeDescriptor() => SketchyEdgeDescriptor;

        private static VisualStyleDescriptor BuildSketchyEdgeDescriptor(VisualStyleDescriptor descriptor) => new()
        {
            FaceMode = descriptor.FaceMode,
            LightingModel = descriptor.LightingModel,
            EdgeMode = descriptor.EdgeMode,
            FaceOpacity = descriptor.FaceOpacity,
            LightingAmbient = descriptor.LightingAmbient,
            LightingDiffusePrimary = descriptor.LightingDiffusePrimary,
            LightingDiffuseSecondary = descriptor.LightingDiffuseSecondary,
            SpecularExponent = descriptor.SpecularExponent,
            SpecularPrimary = descriptor.SpecularPrimary,
            SpecularSecondary = descriptor.SpecularSecondary,
            DefaultMaterialSpecularColor = descriptor.DefaultMaterialSpecularColor,
            DefaultMaterialGloss = descriptor.DefaultMaterialGloss,
            ShowFace3DFill = descriptor.ShowFace3DFill,
            ShowFace3DOutlines = descriptor.ShowFace3DOutlines,
            ShowFace3DPoints = descriptor.ShowFace3DPoints,
            ShowFace3DMaskedPoints = descriptor.ShowFace3DMaskedPoints,
            ShowSurfaceMeshFill = descriptor.ShowSurfaceMeshFill,
            ShowFill2D = descriptor.ShowFill2D,
            ShowPdfUnderlayContent = descriptor.ShowPdfUnderlayContent,
            EdgeStyleModel = descriptor.EdgeStyleModel,
            EdgeCreaseAngleDegrees = descriptor.EdgeCreaseAngleDegrees,
            ShowSilhouetteEdges = descriptor.ShowSilhouetteEdges,
            EdgeColorOverride = descriptor.EdgeColorOverride,
            ColorMode = descriptor.ColorMode,
            SketchyEnabled = true,
            SketchyAmount = descriptor.SketchyAmount * 2.2f,
            ShowUcsIcon = descriptor.ShowUcsIcon,
            ShowLineweightAndLinetype = descriptor.ShowLineweightAndLinetype,
        };

        internal static StyleRenderPlan From(VisualStyleDescriptor descriptor) =>
            From(descriptor, isLightBackground: false);

        internal static StyleRenderPlan From(VisualStyleDescriptor descriptor, MediaColor backgroundColor) =>
            From(descriptor, ViewportBackground.IsLightBackground(backgroundColor));

        internal static StyleRenderPlan From(VisualStyleDescriptor descriptor, bool isLightBackground)
        {
            var entry = PlanCache.GetOrCreateValue(descriptor);
            if (isLightBackground)
                return entry.LightPlan ??= new StyleRenderPlan(descriptor, isLightBackground: true);
            return entry.DarkPlan ??= new StyleRenderPlan(descriptor, isLightBackground: false);
        }
    }
}
