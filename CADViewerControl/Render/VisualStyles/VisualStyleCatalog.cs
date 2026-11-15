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
                ShowCompass = false,
                ShowLineweightAndLinetype = true,
            },
            [VisualStyle.Wireframe] = new VisualStyleDescriptor
            {
                FaceMode = FaceMode.None,
                LightingModel = LightingModel.Off,
                EdgeMode = EdgeMode.MeshEdges,
                ShowUcsIcon = true,
                ShowCompass = true,
                ShowLineweightAndLinetype = true,
            },
            [VisualStyle.Hidden] = new VisualStyleDescriptor
            {
                FaceMode = FaceMode.None,
                LightingModel = LightingModel.Off,
                EdgeMode = EdgeMode.HiddenLines,
                ShowUcsIcon = true,
                ShowCompass = true,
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
            [VisualStyle.ConceptualWithEdges] = new VisualStyleDescriptor
            {
                FaceMode = FaceMode.Solid,
                LightingModel = LightingModel.Conceptual,
                EdgeMode = EdgeMode.MeshEdges,
            },
            [VisualStyle.GrayscaleWithEdges] = new VisualStyleDescriptor
            {
                FaceMode = FaceMode.Solid,
                LightingModel = LightingModel.Flat,
                EdgeMode = EdgeMode.MeshEdges,
                ColorMode = ColorMode.Grayscale,
            },
        };

        public static VisualStyleDescriptor Get(VisualStyle style) =>
            Presets.TryGetValue(style, out var descriptor) ? descriptor : ShadedPreset;
    }
}
