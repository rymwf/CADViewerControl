// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using ACadSharp;
using CadVisualStyle = CadViewer3D.VisualStyle;
using DxfVisualStyle = ACadSharp.Objects.VisualStyle;

namespace CadViewer3D.Load
{
    /// <summary>
    /// Resolves DXF VISUALSTYLE records to the viewer's visual style presets.
    /// Group 70 uses AcGiVisualStyle::Type values; names are the ACAD_VISUALSTYLE dictionary keys.
    /// </summary>
    internal static class DxfVisualStyleResolver
    {
        internal static CadVisualStyle? Resolve(DxfVisualStyle? style)
        {
            if (style == null)
                return null;

            // AcGiVisualStyle::Type (DXF VISUALSTYLE group 70).
            return style.Type switch
            {
                4 => CadVisualStyle.TwoDWireframe,
                5 => CadVisualStyle.Wireframe,
                6 => CadVisualStyle.Hidden,
                8 => CadVisualStyle.Realistic,
                9 => CadVisualStyle.Conceptual,
                23 => CadVisualStyle.Grayscale,
                24 => CadVisualStyle.Sketchy,
                25 => CadVisualStyle.XRay,
                26 => CadVisualStyle.ShadedWithEdges,
                27 => CadVisualStyle.Shaded,
                _ => ResolveByName(style.Name),
            };
        }

        internal static CadVisualStyle? Resolve(CadDocument document)
        {
            var vport = document.VPorts.FirstOrDefault(candidate =>
                candidate.Name.Equals(ACadSharp.Tables.VPort.DefaultName, StringComparison.OrdinalIgnoreCase));
            return Resolve(vport?.VisualStyle);
        }

        private static CadVisualStyle? ResolveByName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return null;

            return name.Trim().ToUpperInvariant() switch
            {
                "2DWIREFRAME" => CadVisualStyle.TwoDWireframe,
                "WIREFRAME" => CadVisualStyle.Wireframe,
                "HIDDEN" => CadVisualStyle.Hidden,
                "REALISTIC" => CadVisualStyle.Realistic,
                "CONCEPTUAL" => CadVisualStyle.Conceptual,
                "SHADED" => CadVisualStyle.Shaded,
                "SHADED WITH EDGES" => CadVisualStyle.ShadedWithEdges,
                "SHADES OF GRAY" => CadVisualStyle.Grayscale,
                "SKETCHY" => CadVisualStyle.Sketchy,
                "X-RAY" or "XRAY" => CadVisualStyle.XRay,
                _ => null,
            };
        }
    }
}
