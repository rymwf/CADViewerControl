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
        };

        private static readonly Dictionary<VisualStyle, VisualStyleDescriptor> Presets = new()
        {
            [VisualStyle.TwoDWireframe] = new VisualStyleDescriptor
            {
                FaceMode = FaceMode.Solid,
                LightingModel = LightingModel.Off,
                EdgeMode = EdgeMode.MeshEdges,
                ShowFace3DFill = false,
                ShowSurfaceMeshFill = false,
                ShowUcsIcon = false,
                ShowLineweightAndLinetype = true,
            },
            [VisualStyle.Wireframe] = new VisualStyleDescriptor
            {
                FaceMode = FaceMode.None,
                LightingModel = LightingModel.Off,
                EdgeMode = EdgeMode.MeshEdges,
                ShowUcsIcon = true,
                ShowLineweightAndLinetype = true,
            },
            [VisualStyle.Hidden] = new VisualStyleDescriptor
            {
                FaceMode = FaceMode.None,
                LightingModel = LightingModel.Off,
                EdgeMode = EdgeMode.HiddenLines,
                ShowUcsIcon = true,
            },
            [VisualStyle.Realistic] = new VisualStyleDescriptor
            {
                FaceMode = FaceMode.Solid,
                LightingModel = LightingModel.Material,
                EdgeMode = EdgeMode.Off,
            },
            [VisualStyle.Conceptual] = new VisualStyleDescriptor
            {
                FaceMode = FaceMode.Solid,
                LightingModel = LightingModel.Conceptual,
                EdgeMode = EdgeMode.Off,
            },
            [VisualStyle.Shaded] = ShadedPreset,
            [VisualStyle.ShadedWithEdges] = new VisualStyleDescriptor
            {
                FaceMode = FaceMode.Solid,
                LightingModel = LightingModel.Flat,
                EdgeMode = EdgeMode.MeshEdges,
            },
            [VisualStyle.Grayscale] = new VisualStyleDescriptor
            {
                FaceMode = FaceMode.Solid,
                LightingModel = LightingModel.Flat,
                EdgeMode = EdgeMode.Off,
                ColorMode = ColorMode.Grayscale,
            },
            [VisualStyle.Sketchy] = new VisualStyleDescriptor
            {
                FaceMode = FaceMode.Solid,
                LightingModel = LightingModel.Flat,
                EdgeMode = EdgeMode.MeshEdges,
                SketchyEnabled = true,
                SketchyAmount = 1.25f,
            },
            [VisualStyle.XRay] = new VisualStyleDescriptor
            {
                FaceMode = FaceMode.Solid,
                LightingModel = LightingModel.Flat,
                EdgeMode = EdgeMode.Off,
                FaceOpacity = 0.35f,
            },
        };

        public static VisualStyleDescriptor Get(VisualStyle style) =>
            Presets.TryGetValue(style, out var descriptor) ? descriptor : ShadedPreset;

        internal static VisualStyleDescriptor ForAnnotations(VisualStyleDescriptor descriptor) => new()
        {
            FaceMode = FaceMode.Solid,
            LightingModel = LightingModel.Off,
            EdgeMode = EdgeMode.Off,
            FaceOpacity = 1f,
            ShowFace3DFill = true,
            ShowSurfaceMeshFill = true,
            ColorMode = descriptor.ColorMode,
            SketchyEnabled = false,
            SketchyAmount = 0f,
            ShowUcsIcon = descriptor.ShowUcsIcon,
            ShowLineweightAndLinetype = descriptor.ShowLineweightAndLinetype,
        };
    }
}
