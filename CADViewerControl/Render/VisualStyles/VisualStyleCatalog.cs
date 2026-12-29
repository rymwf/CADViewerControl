// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
namespace CadViewer3D.Render.VisualStyles
{
    internal static class VisualStyleCatalog
    {
        private static readonly VisualStyleDescriptor ShadedPreset = new()
        {
            FaceMode = FaceMode.Solid,
            LightingModel = LightingModel.Flat,
            EdgeMode = EdgeMode.Off,
            ShowPdfUnderlayContent = false,
        };

        private static readonly Dictionary<VisualStyle, VisualStyleDescriptor> Presets = new()
        {
            [VisualStyle.TwoDWireframe] = new VisualStyleDescriptor
            {
                ShowFace3DPoints = true,
                FaceMode = FaceMode.Solid,
                LightingModel = LightingModel.Off,
                EdgeMode = EdgeMode.MeshEdges,
                EdgeStyleModel = EdgeStyleModel.Isolines,
                ShowFace3DFill = false,
                ShowSurfaceMeshFill = false,
                ShowFill2D = true,
                ShowPdfUnderlayContent = true,
                ShowUcsIcon = false,
                ShowLineweightAndLinetype = true,
            },
            [VisualStyle.Wireframe] = new VisualStyleDescriptor
            {
                FaceMode = FaceMode.None,
                LightingModel = LightingModel.Off,
                EdgeMode = EdgeMode.MeshEdges,
                EdgeStyleModel = EdgeStyleModel.Isolines,
                ShowPdfUnderlayContent = false,
                ShowUcsIcon = true,
                ShowLineweightAndLinetype = true,
            },
            [VisualStyle.Hidden] = new VisualStyleDescriptor
            {
                ShowFace3DPoints = true,
                ShowFace3DMaskedPoints = true,
                ShowFace3DOutlines = true,
                FaceMode = FaceMode.None,
                LightingModel = LightingModel.Off,
                EdgeMode = EdgeMode.HiddenLines,
                EdgeStyleModel = EdgeStyleModel.FacetEdges,
                ShowFill2D = false,
                ShowPdfUnderlayContent = false,
                ShowUcsIcon = true,
            },
            [VisualStyle.Realistic] = new VisualStyleDescriptor
            {
                FaceMode = FaceMode.Solid,
                LightingModel = LightingModel.Material,
                EdgeMode = EdgeMode.Off,
                EdgeStyleModel = EdgeStyleModel.None,
                DefaultMaterialSpecularColor = 0xFFFFFFFFu,
                DefaultMaterialGloss = 16.5f / 124f,
                ShowPdfUnderlayContent = false,
            },
            [VisualStyle.Conceptual] = new VisualStyleDescriptor
            {
                ShowFace3DPoints = true,
                ShowFace3DMaskedPoints = true,
                ShowFace3DOutlines = true,
                FaceMode = FaceMode.Solid,
                LightingModel = LightingModel.Conceptual,
                // Drawing VISUALSTYLE EdgeStyleModel=2 (FacetEdges); AutoCAD 2026 keeps Conceptual
                // wide-polyline outlines in entity color despite VISUALSTYLE EdgeColor=7.
                EdgeMode = EdgeMode.MeshEdges,
                EdgeStyleModel = EdgeStyleModel.FacetEdges,
                ShowPdfUnderlayContent = false,
            },
            [VisualStyle.Shaded] = new VisualStyleDescriptor
            {
                FaceMode = FaceMode.Solid,
                LightingModel = LightingModel.Lambert,
                EdgeMode = EdgeMode.Off,
                EdgeStyleModel = EdgeStyleModel.None,
                LightingAmbient = 0.102f,
                LightingDiffusePrimary = 200f / 255f,
                LightingDiffuseSecondary = 112.2f / 255f,
                SpecularExponent = 25.05f,
                SpecularPrimary = 200f / 255f,
                SpecularSecondary = 112.2f / 255f,
                ShowPdfUnderlayContent = false,
            },
            [VisualStyle.ShadedWithEdges] = new VisualStyleDescriptor
            {
                ShowFace3DPoints = true,
                ShowFace3DMaskedPoints = true,
                ShowFace3DOutlines = true,
                FaceMode = FaceMode.Solid,
                LightingModel = LightingModel.Lambert,
                EdgeMode = EdgeMode.MeshEdges,
                EdgeStyleModel = EdgeStyleModel.Isolines,
                LightingAmbient = 0.102f,
                LightingDiffusePrimary = 200f / 255f,
                LightingDiffuseSecondary = 112.2f / 255f,
                SpecularExponent = 25.05f,
                SpecularPrimary = 200f / 255f,
                SpecularSecondary = 112.2f / 255f,
                ShowPdfUnderlayContent = false,
            },
            [VisualStyle.Grayscale] = new VisualStyleDescriptor
            {
                ShowFace3DOutlines = true,
                FaceMode = FaceMode.Solid,
                LightingModel = LightingModel.Lambert,
                // Drawing VISUALSTYLE EdgeStyleModel=2 (FacetEdges); EdgeColor=7 (white).
                EdgeMode = EdgeMode.MeshEdges,
                EdgeStyleModel = EdgeStyleModel.FacetEdges,
                EdgeColorOverride = 0xFFFFFFFFu,
                ColorMode = ColorMode.Grayscale,
                LightingAmbient = 0.00f,
                LightingDiffusePrimary = 0.79f,
                LightingDiffuseSecondary = 0.48f,
                ShowPdfUnderlayContent = false,
            },
            [VisualStyle.Sketchy] = new VisualStyleDescriptor
            {
                ShowFace3DPoints = true,
                ShowFace3DOutlines = true,
                FaceMode = FaceMode.None,
                LightingModel = LightingModel.Flat,
                EdgeMode = EdgeMode.HiddenLines,
                EdgeStyleModel = EdgeStyleModel.FacetEdges,
                EdgeColorOverride = 0xFFFFFFFFu,
                ShowFill2D = false,
                ShowPdfUnderlayContent = false,
                SketchyEnabled = true,
                SketchyAmount = 1.25f,
            },
            [VisualStyle.XRay] = new VisualStyleDescriptor
            {
                FaceMode = FaceMode.Solid,
                LightingModel = LightingModel.Lambert,
                // Drawing VISUALSTYLE EdgeStyleModel=1 (Isolines); EdgeColor=7 (white).
                EdgeMode = EdgeMode.MeshEdges,
                EdgeStyleModel = EdgeStyleModel.Isolines,
                EdgeColorOverride = 0xFFFFFFFFu,
                FaceOpacity = 0.5f,
                LightingAmbient = 0.2f,
                LightingDiffusePrimary = 147f / 255f,
                LightingDiffuseSecondary = 89f / 255f,
                ShowPdfUnderlayContent = false,
            },
        };

        public static VisualStyleDescriptor Get(VisualStyle style) =>
            Presets.TryGetValue(style, out var descriptor) ? descriptor : ShadedPreset;

        internal static VisualStyleDescriptor WithEdgeColorOverride(
            VisualStyleDescriptor descriptor,
            uint? edgeColorOverride) =>
            descriptor.EdgeColorOverride == edgeColorOverride
                ? descriptor
                : new VisualStyleDescriptor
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
                    EdgeColorOverride = edgeColorOverride,
                    ColorMode = descriptor.ColorMode,
                    SketchyEnabled = descriptor.SketchyEnabled,
                    SketchyAmount = descriptor.SketchyAmount,
                    ShowUcsIcon = descriptor.ShowUcsIcon,
                    ShowLineweightAndLinetype = descriptor.ShowLineweightAndLinetype,
                };

        internal static VisualStyleDescriptor ForAnnotations(VisualStyleDescriptor descriptor) => new()
        {
            FaceMode = FaceMode.Solid,
            LightingModel = LightingModel.Off,
            EdgeMode = EdgeMode.Off,
            FaceOpacity = 1f,
            ShowFace3DFill = true,
            ShowSurfaceMeshFill = true,
            ShowFill2D = descriptor.ShowFill2D,
            ShowPdfUnderlayContent = descriptor.ShowPdfUnderlayContent,
            ColorMode = descriptor.ColorMode,
            SketchyEnabled = false,
            SketchyAmount = 0f,
            ShowUcsIcon = descriptor.ShowUcsIcon,
            ShowLineweightAndLinetype = descriptor.ShowLineweightAndLinetype,
        };

        internal static VisualStyleDescriptor ForWidePolylineFill(VisualStyleDescriptor descriptor) => new()
        {
            FaceMode = FaceMode.Solid,
            LightingModel = LightingModel.Off,
            EdgeMode = EdgeMode.Off,
            FaceOpacity = descriptor.FaceOpacity,
            ShowFace3DFill = true,
            ShowSurfaceMeshFill = true,
            ShowFill2D = descriptor.ShowFill2D,
            ShowPdfUnderlayContent = descriptor.ShowPdfUnderlayContent,
            ColorMode = descriptor.ColorMode,
            SketchyEnabled = false,
            SketchyAmount = 0f,
            ShowUcsIcon = descriptor.ShowUcsIcon,
            ShowLineweightAndLinetype = descriptor.ShowLineweightAndLinetype,
        };
    }
}
