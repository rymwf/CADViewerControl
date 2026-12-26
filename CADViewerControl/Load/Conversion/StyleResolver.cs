// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using ACadSharp;
using ACadSharp.Entities;
using CadViewer3D.Mathematics;

namespace CadViewer3D.Load
{
    /// <summary>Resolves effective DXF color, lineweight, linetype, and layer inheritance.</summary>
    internal static class StyleResolver
    {
        internal static uint GetColor(
            ACadSharp.Color color,
            ACadSharp.Tables.Layer? layer,
            Transparency? transparency = null)
        {
            var resolved = color;
            if (resolved.IsByLayer)
                resolved = layer != null ? layer.Color : ACadSharp.Color.Default;
            if (resolved.IsByBlock || resolved.IsByLayer)
                resolved = ACadSharp.Color.Default;

            var alpha = GetEffectiveAlpha(layer, transparency);
            return Common.PackUnorm4x8(resolved.R, resolved.G, resolved.B, alpha);
        }

        internal static uint GetEntityColor(Entity entity)
        {
            var color = entity.Color;
            if (color.IsByBlock && entity.Owner is ACadSharp.Tables.BlockRecord owner && owner.Layout != null)
            {
                // A layout-root entity has no INSERT color to inherit, so AutoCAD uses default ACI 7.
                color = ACadSharp.Color.Default;
            }

            return GetColor(color, entity.Layer, entity.Transparency);
        }

        internal static int GetAlpha(ACadSharp.Tables.Layer? layer, Transparency? transparency) =>
            GetEffectiveAlpha(layer, transparency);

        internal static int GetEffectiveAlpha(
            ACadSharp.Tables.Layer? layer,
            Transparency? transparency)
        {
            if (transparency.HasValue && !transparency.Value.IsByLayer && !transparency.Value.IsByBlock)
                return (int)Math.Round((100 - Math.Clamp((int)transparency.Value.Value, 0, 90)) * 255.0 / 100.0);

            if (transparency is null || transparency.Value.IsByLayer)
            {
                var layerTransparency = GetLayerTransparency(layer);
                if (!layerTransparency.IsByLayer && !layerTransparency.IsByBlock)
                    return (int)Math.Round((100 - Math.Clamp((int)layerTransparency.Value, 0, 90)) * 255.0 / 100.0);
            }

            return 255;
        }

        internal static Transparency GetLayerTransparency(ACadSharp.Tables.Layer? layer)
        {
            if (layer == null)
                return Transparency.Opaque;

            // DXF stores layer transparency as AcCmTransparency XData (1071), not group code 440.
            if (layer.ExtendedData.TryGet("AcCmTransparency", out var extendedData))
            {
                var record = extendedData.Records
                    .OfType<ACadSharp.XData.ExtendedDataInteger32>()
                    .LastOrDefault();
                if (record != null)
                    return Transparency.FromAlphaValue(record.Value);
            }

            return Transparency.Opaque;
        }

        internal static bool FollowsLayerTransparency(Transparency? transparency) =>
            !transparency.HasValue || transparency.Value.IsByLayer || transparency.Value.IsByBlock;

        internal static bool IsLayerZero(string? name) =>
            string.IsNullOrWhiteSpace(name) || name.Equals("0", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Entities drawn on layer 0 inside a block take the insert's layer.
        /// A nested insert that is also on layer 0 keeps the piece on layer 0 so the outer insert can adopt it.
        /// Named layers stay on those layers.
        /// </summary>
        internal static string EffectiveBlockLayerName(string? definitionLayerName, Insert insert)
        {
            if (!IsLayerZero(definitionLayerName))
                return definitionLayerName!;

            var insertLayer = insert.Layer?.Name;
            return string.IsNullOrWhiteSpace(insertLayer) ? "0" : insertLayer;
        }

        internal static bool AdoptsInsertLayer(string? definitionLayerName, string effectiveLayerName) =>
            IsLayerZero(definitionLayerName) && !IsLayerZero(effectiveLayerName);

        internal static uint InheritByLayerColor(uint bakedColor, bool transparencyFollowsLayer, ACadSharp.Tables.Layer? layer)
        {
            var inherited = GetColor(ACadSharp.Color.ByLayer, layer, Transparency.ByLayer);
            if (transparencyFollowsLayer)
                return inherited;

            return (bakedColor & 0xFF000000u) | (inherited & 0x00FFFFFFu);
        }

        internal static float GetLineWidth(LineWeightType lineweight, ACadSharp.Tables.Layer? layer) =>
            LineweightMapping.ToScreenPixels((int)ResolveLineweight(lineweight, layer));

        /// <summary>
        /// ByLayer uses the layer weight. Default, and a layer that itself has no explicit
        /// weight, follow AutoCAD's 0.25 mm default. ByBlock is resolved by the insert;
        /// an unresolved one falls back to that same default.
        /// </summary>
        internal static LineWeightType ResolveLineweight(LineWeightType lineweight, ACadSharp.Tables.Layer? layer)
        {
            if (lineweight == LineWeightType.ByLayer)
            {
                var layerWeight = layer?.LineWeight ?? LineWeightType.Default;
                if (IsExplicitLineweight(layerWeight))
                    return layerWeight;

                return LineWeightType.W25;
            }

            if (lineweight == LineWeightType.ByBlock || lineweight == LineWeightType.Default)
                return LineWeightType.W25;

            return lineweight;
        }

        internal static bool IsExplicitLineweight(LineWeightType lineweight) =>
            lineweight != LineWeightType.ByLayer &&
            lineweight != LineWeightType.ByBlock &&
            lineweight != LineWeightType.Default;

        internal static CadViewer3D.Mathematics.LineType MapLineType(ACadSharp.Tables.LineType? lineType)
        {
            if (lineType == null || lineType.Name.Equals(ACadSharp.Tables.LineType.ByLayerName, StringComparison.OrdinalIgnoreCase))
                return CadViewer3D.Mathematics.LineType.ByLayer;
            if (lineType.Name.Equals(ACadSharp.Tables.LineType.ByBlockName, StringComparison.OrdinalIgnoreCase))
                return CadViewer3D.Mathematics.LineType.ByBlock;

            return lineType.Name.ToUpperInvariant() switch
            {
                "CENTER" or "CENTERX2" or "CENTER2" => CadViewer3D.Mathematics.LineType.Center,
                "DASHDOT" or "DASHDOT2" or "DASHDOTX2" => CadViewer3D.Mathematics.LineType.DashDot,
                "DASHED" or "DASHED2" or "DASHEDX2" => CadViewer3D.Mathematics.LineType.Dashed,
                "DOT" or "DOT2" or "DOTX2" => CadViewer3D.Mathematics.LineType.Dot,
                "GAS_LINE" or "GASLINE" => CadViewer3D.Mathematics.LineType.GasLine,
                "FENCELINE1" or "FENCELINE2" or "FENCE" => CadViewer3D.Mathematics.LineType.Fence,
                "BATTMAN" or "BATTING" or "BATTING_LINE" => CadViewer3D.Mathematics.LineType.Batting,
                _ => CadViewer3D.Mathematics.LineType.Continuous
            };
        }

        internal static ACadSharp.Tables.LineType? ResolveLinetype(Entity entity)
        {
            if (entity.LineType == null || entity.LineType.Name.Equals(ACadSharp.Tables.LineType.ByLayerName, StringComparison.OrdinalIgnoreCase))
                return entity.Layer?.LineType;
            if (entity.LineType.Name.Equals(ACadSharp.Tables.LineType.ByBlockName, StringComparison.OrdinalIgnoreCase))
                return ACadSharp.Tables.LineType.Continuous;
            return entity.LineType;
        }

        /// <summary>
        /// True when an INSERT (or entity) still defers LTYPE to an outer block reference.
        /// Nested ByBlock children keep walking outward while this is true; a concrete or ByLayer
        /// INSERT stops the walk (ByLayer then resolves to that INSERT's layer LTYPE).
        /// </summary>
        internal static bool IsByBlockLineType(ACadSharp.Tables.LineType? lineType) =>
            lineType?.Name.Equals(ACadSharp.Tables.LineType.ByBlockName, StringComparison.OrdinalIgnoreCase) == true;

        internal static bool IsByLayerLineType(ACadSharp.Tables.LineType? lineType) =>
            lineType == null || lineType.Name.Equals(ACadSharp.Tables.LineType.ByLayerName, StringComparison.OrdinalIgnoreCase);

        internal static double EffectiveLineTypeScale(Scene.Scene scene, Entity entity) =>
            EffectiveLineTypeScale(scene, entity.LineTypeScale);

        /// <summary>Effective LTYPE scale from $LTSCALE and a captured child entity group 48.</summary>
        internal static double EffectiveLineTypeScale(Scene.Scene scene, double entityLineTypeScale)
        {
            var entityScale = Math.Max(Math.Abs(entityLineTypeScale), 1e-6);
            var globalScale = Math.Max(Math.Abs(scene.GlobalLineTypeScale), 1e-6);
            return entityScale * globalScale;
        }
    }
}
