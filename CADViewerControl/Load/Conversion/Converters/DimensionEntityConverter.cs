// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Tables;
using CSMath;
using SceneGraph = CadViewer3D.Scene.Scene;
using CadViewer3D.Mathematics;
using CadViewer3D;

namespace CadViewer3D.Load
{

    internal sealed class DimensionEntityConverter : IEntityConverter
    {
        public bool TryConvert(SceneGraph scene, Entity entity, Entity sourceEntity, LoadContext context) =>
            entity is Dimension dimension && ConvertDimension(scene, dimension, context);
        private bool ConvertDimension(SceneGraph scene, Dimension dimension, LoadContext context)
        {
            if (dimension.Block != null && dimension.Block.Entities.Count > 0)
            {
                var loaded = false;
                foreach (var child in dimension.Block.Entities)
                {
                    // DimensionBlock keeps reference points on the non-plotting Defpoints layer;
                    // they are construction data and must not become visible POINT geometry.
                    if (child is ACadSharp.Entities.Point &&
                        child.Layer is { PlotFlag: false } pointLayer &&
                        string.Equals(pointLayer.Name, "Defpoints", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var dimensionChild = ApplyDimensionInheritance(child, dimension);
                    loaded |= DXFLoader.ConvertNestedEntity(scene, dimensionChild, dimension, context);
                }
                return loaded;
            }

            if (dimension.Text == " ")
            {
                GeometryWriter.AddIssue(context, dimension, dimension, DxfLoadIssueKind.StyleDegraded,
                    "Dimension block was unavailable and dimension text is suppressed.");
                return false;
            }

            var formattedMeasurement = FormatDimensionMeasurement(dimension);
            string rawText;
            if (string.IsNullOrEmpty(dimension.Text))
                rawText = formattedMeasurement;
            else if (dimension.Text.Contains("<>", StringComparison.Ordinal))
                rawText = dimension.Text.Replace("<>", formattedMeasurement, StringComparison.Ordinal);
            else
                rawText = dimension.Text;

            var text = TextEncoding.DecodeDxfText(rawText);
            GeometryWriter.AddIssue(context, dimension, dimension, DxfLoadIssueKind.StyleDegraded, "Dimension block was unavailable; only dimension text was rendered.");

            var baseTextHeight = dimension.Style?.TextHeight > 0 ? dimension.Style.TextHeight : 1.0;
            var dimScale = dimension.Style?.ScaleFactor > 0 ? dimension.Style.ScaleFactor : 1.0;
            var textHeight = baseTextHeight * dimScale;
            var textStyle = dimension.Style?.Style ?? TextStyle.Default;
            var widthFactor = textStyle.Width > 1e-8 ? textStyle.Width : 1.0;
            var fontName = context.Fonts.GetFontName(textStyle);
            var cjkFontName = context.Fonts.GetCjkFontName(textStyle);
            var textWidth = FontLoader.MeasureWidth(text, fontName, cjkFontName, (float)textHeight, context.Fonts) * widthFactor;
            var (ascent, descent) = FontLoader.MeasureLineMetrics(text, fontName, cjkFontName, (float)textHeight, context.Fonts);
            var attachment = dimension.AttachmentPoint == 0
                ? AttachmentPointType.MiddleCenter
                : dimension.AttachmentPoint;
            var anchor = attachment.ToString();
            var horizontalOffset = anchor.EndsWith("Center", StringComparison.Ordinal) ? -textWidth / 2.0
                : anchor.EndsWith("Right", StringComparison.Ordinal) ? -textWidth
                : 0.0;
            var verticalOffset = anchor.StartsWith("Top", StringComparison.Ordinal) ? -ascent
                : anchor.StartsWith("Middle", StringComparison.Ordinal) ? -ascent / 2.0
                : descent;
            var rotationDeg = Common.Rad2Deg(dimension.TextRotation);
            var anchorWorld = DxfGeometryTransform.OcsToWorld(dimension.TextMiddlePoint, dimension.Normal);
            var position = DxfCoordinateMap.AddPlanarOffsetToWorld(anchorWorld, horizontalOffset, verticalOffset, rotationDeg, dimension.Normal);

            return TextPathGeometry.AddTextPath(
                scene,
                GeometryWriter.GetLayer(scene, dimension.Layer?.Name),
                text,
                position,
                textHeight,
                rotationDeg,
                widthFactor,
                StyleResolver.GetColor(dimension.Color, dimension.Layer, dimension.Transparency),
                textStyle,
                context.Fonts,
                normal: dimension.Normal,
                styleEntity: dimension);
        }

        private static Entity ApplyDimensionInheritance(Entity child, Dimension dimension)
        {
            var needsLayerAdoption = StyleResolver.IsLayerZero(child.Layer?.Name) &&
                                     dimension.Layer != null && !StyleResolver.IsLayerZero(dimension.Layer.Name);
            var needsColor = child.Color.IsByBlock;
            var needsWeight = child.LineWeight == LineWeightType.ByBlock;
            var needsTransparency = child.Transparency.IsByBlock;
            var needsLineType = StyleResolver.IsByBlockLineType(child.LineType);
            if (!needsLayerAdoption && !needsColor && !needsWeight && !needsTransparency && !needsLineType)
                return child;

            // Anonymous dimension blocks store generated geometry as BYBLOCK / layer "0".
            // Resolve against the owning DIMENSION without mutating shared block entities.
            var dimensionChild = (Entity)child.Clone();
            if (needsLayerAdoption)
                dimensionChild.Layer = dimension.Layer;

            if (needsColor)
            {
                var resolvedColor = dimension.GetActiveColor();
                dimensionChild.Color = resolvedColor.IsByBlock ? ACadSharp.Color.Default : resolvedColor;
            }

            if (needsWeight)
            {
                dimensionChild.LineWeight = dimension.LineWeight switch
                {
                    LineWeightType.ByLayer => dimension.Layer?.LineWeight ?? LineWeightType.Default,
                    LineWeightType.ByBlock => LineWeightType.W25,
                    _ => dimension.LineWeight
                };
            }

            if (needsTransparency)
            {
                dimensionChild.Transparency = dimension.Transparency.IsByLayer
                    ? StyleResolver.GetLayerTransparency(dimension.Layer)
                    : dimension.Transparency.IsByBlock
                        ? ACadSharp.Transparency.Opaque
                        : dimension.Transparency;
            }

            if (needsLineType)
            {
                if (StyleResolver.IsByBlockLineType(dimension.LineType))
                    dimensionChild.LineType = ACadSharp.Tables.LineType.Continuous;
                else if (StyleResolver.IsByLayerLineType(dimension.LineType) && dimension.Layer?.LineType != null)
                    dimensionChild.LineType = dimension.Layer.LineType;
                else if (dimension.LineType != null)
                    dimensionChild.LineType = dimension.LineType;
            }

            return dimensionChild;
        }

        private static string FormatDimensionMeasurement(Dimension dimension)
        {
            var style = dimension.Style;
            if (dimension.IsAngular)
            {
                var degrees = Common.Rad2Deg(dimension.Measurement);
                var angularDecimals = Math.Clamp((int)(style?.AngularDecimalPlaces ?? 0), 0, 8);
                var formatted = degrees.ToString($"F{angularDecimals}", System.Globalization.CultureInfo.InvariantCulture);
                var suffix = style?.Suffix ?? string.Empty;
                if (!suffix.Contains('°', StringComparison.Ordinal))
                    formatted += "°";
                return $"{style?.Prefix}{formatted}{suffix}";
            }

            var linearScale = style?.LinearScaleFactor > 0 ? style.LinearScaleFactor : 1.0;
            var scaled = dimension.Measurement * linearScale;
            var decimals = Math.Clamp((int)(style?.DecimalPlaces ?? 2), 0, 8);
            var text = scaled.ToString($"F{decimals}", System.Globalization.CultureInfo.InvariantCulture);
            if (style != null && style.DecimalSeparator is not '\0' and not '.' && !char.IsControl(style.DecimalSeparator))
                text = text.Replace('.', style.DecimalSeparator);
            return $"{style?.Prefix}{text}{style?.Suffix}";
        }
    }
}
