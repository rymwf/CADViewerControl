// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
namespace CadViewer3D
{
    /// <summary>Viewport display / shading style aligned with AutoCAD visual styles.</summary>
    public enum VisualStyle
    {
        /// <summary>2D linework with flat entity-color faces and boundaries.</summary>
        TwoDWireframe,

        /// <summary>3D wireframe: boundaries as lines/curves; UCS icon allowed.</summary>
        Wireframe,

        /// <summary>3D wireframe with back-facing edges hidden.</summary>
        Hidden,

        /// <summary>Smooth shaded surfaces with lighting (and textures when present).</summary>
        Realistic,

        /// <summary>Gooch cool/warm shading for model detail readability.</summary>
        Conceptual,

        /// <summary>Smooth shaded model without edge overlay.</summary>
        Shaded,

        /// <summary>Smooth shaded model with visible mesh edges.</summary>
        ShadedWithEdges,

        /// <summary>Monochrome gray face coloring.</summary>
        Grayscale,

        /// <summary>Hand-drawn look via edge jitter / overhang.</summary>
        Sketchy,

        /// <summary>Partial face transparency so the whole scene is see-through.</summary>
        XRay,

        /// <summary>Gooch cool/warm shading with visible surface mesh edges.</summary>
        ConceptualWithEdges,

        /// <summary>Monochrome gray faces with visible surface mesh edges.</summary>
        GrayscaleWithEdges,
    }
}
