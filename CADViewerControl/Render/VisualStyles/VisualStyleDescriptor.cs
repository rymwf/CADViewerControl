// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
namespace CadViewer3D.Render.VisualStyles
{
    internal enum FaceMode
    {
        None,
        Solid,
    }

    internal enum LightingModel
    {
        Off = 0,
        Flat = 1,
        Lambert = 2,
        Conceptual = 3,
        Material = 4,
    }

    internal enum EdgeMode
    {
        Off,
        MeshEdges,
        HiddenLines,
    }

    /// <summary>
    /// AutoCAD VISUALSTYLE EdgeStyleModel (DXF group 74) for surface mesh edges.
    /// Isolines shows the mesh grid; FacetEdges suppresses smooth facet edges below
    /// the crease angle and keeps silhouette edges; None draws no model edges.
    /// </summary>
    internal enum EdgeStyleModel
    {
        None = 0,
        Isolines = 1,
        FacetEdges = 2,
    }

    internal enum ColorMode
    {
        Object = 0,
        Grayscale = 1,
    }

    /// <summary>Orthogonal rendering features composing an AutoCAD-like visual style.</summary>
    internal sealed class VisualStyleDescriptor
    {
        internal const float DefaultFacetCreaseAngleDegrees = 40f;

        public required FaceMode FaceMode { get; init; }
        public required LightingModel LightingModel { get; init; }
        public required EdgeMode EdgeMode { get; init; }
        public EdgeStyleModel EdgeStyleModel { get; init; } = EdgeStyleModel.Isolines;
        public float EdgeCreaseAngleDegrees { get; init; } = DefaultFacetCreaseAngleDegrees;
        public bool ShowSilhouetteEdges { get; init; } = true;
        public float FaceOpacity { get; init; } = 1f;

        /// <summary>
        /// Default-light face shading weights calibrated against AutoCAD 2026's two
        /// camera-following distant lights (VISUALSTYLE FaceLightingModel=Phong).
        /// </summary>
        public float LightingAmbient { get; init; } = 0.35f;
        public float LightingDiffusePrimary { get; init; } = 0.65f;
        public float LightingDiffuseSecondary { get; init; } = 0f;
        public float SpecularExponent { get; init; } = 24f;
        public float SpecularPrimary { get; init; } = 0f;
        public float SpecularSecondary { get; init; } = 0f;

        /// <summary>Fallback material specular used by Realistic when the entity has no explicit material.</summary>
        public uint DefaultMaterialSpecularColor { get; init; } = 0;
        public float DefaultMaterialGloss { get; init; } = 0.5f;
        public bool ShowFace3DFill { get; init; } = true;
        public bool ShowFace3DOutlines { get; init; }
        public bool ShowFace3DPoints { get; init; }
        public bool ShowFace3DMaskedPoints { get; init; }
        public bool ShowSurfaceMeshFill { get; init; } = true;

        /// <summary>
        /// When false, solid-fill 2D geometry (SOLID/TRACE fills, HATCH solid/gradient fills, and wide
        /// polyline ribbon fills) is hidden. AutoCAD Hidden and Sketchy visual styles render these
        /// fills with the background color. Wide polyline fills additionally require model faces
        /// (FaceMode.Solid), so plain Wireframe keeps only their outlines.
        /// </summary>
        public bool ShowFill2D { get; init; } = true;

        /// <summary>
        /// PDF underlay page content is viewable only in the 2D Wireframe visual style;
        /// other styles replace the content with a frame/placeholder according to their face mode.
        /// </summary>
        public bool ShowPdfUnderlayContent { get; init; } = true;

        /// <summary>
        /// Optional ARGB color for model/edge roles when the visual style overrides entity color.
        /// Null keeps the entity color (ByEntity).
        /// </summary>
        public uint? EdgeColorOverride { get; init; }
        public ColorMode ColorMode { get; init; } = ColorMode.Object;
        public bool SketchyEnabled { get; init; }

        /// <summary>World-space jitter magnitude when <see cref="SketchyEnabled"/> is true.</summary>
        public float SketchyAmount { get; init; } = 1.5f;

        public bool ShowUcsIcon { get; init; }

        /// <summary>
        /// When true, line primitives use each entity's DXF lineweight as zoom-invariant
        /// screen pixels. Overlay strokes stay on <c>GL.LineWidth</c>.
        /// </summary>
        public bool ShowLineweightAndLinetype { get; init; }
    }
}
