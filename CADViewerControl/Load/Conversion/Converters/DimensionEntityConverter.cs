// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Tables;
using CSMath;
using CSMath.Extensions;
using SceneGraph = CadViewer3D.Scene.Scene;
using ViewerLayer = CadViewer3D.Scene.Layer;
using CadViewer3D.Mathematics;
using CadViewer3D.Scene;
using CadViewer3D;

namespace CadViewer3D.Load
{

    internal sealed class DimensionEntityConverter : IEntityConverter
    {
        public EntityConversionStatus TryConvert(SceneGraph scene, Entity entity, Entity sourceEntity, LoadContext context) =>
            entity is Dimension dimension
                ? (ConvertDimension(scene, dimension, context) ? EntityConversionStatus.Converted : EntityConversionStatus.NoGeometry)
                : EntityConversionStatus.NotHandled;

        private bool ConvertDimension(SceneGraph scene, Dimension dimension, LoadContext context)
        {
            if (dimension.Block != null && dimension.Block.Entities.Count > 0)
            {
                var loaded = false;
                var isTopLevel = !context.CaptureBlockStyleInheritance;
                var hasInsertionOffset = !dimension.InsertionPoint.Equals(XYZ.Zero);
                var orderedChildren = BlockInstancing.GetBlockEntitiesInDrawOrder(dimension.Block, excludeAttributeDefinitions: false);
                foreach (var child in orderedChildren)
                {
                    // DimensionBlock keeps reference points on the non-plotting Defpoints layer;
                    // they are construction data and must not become visible POINT geometry.
                    if (child is ACadSharp.Entities.Point &&
                        child.Layer is { PlotFlag: false } pointLayer &&
                        string.Equals(pointLayer.Name, "Defpoints", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var dimensionChild = ApplyDimensionInheritance(child, dimension, isTopLevel, hasInsertionOffset);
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

            GeometryWriter.AddIssue(context, dimension, dimension, DxfLoadIssueKind.StyleDegraded,
                "Dimension block was unavailable; fallback dimension geometry and text were rendered.");

            var layer = GeometryWriter.GetLayer(scene, dimension.Layer?.Name);
            var loadedFallback = AddFallbackDimensionGeometry(scene, layer, dimension, context);

            var formattedMeasurement = FormatDimensionMeasurement(dimension);
            string rawText;
            if (string.IsNullOrEmpty(dimension.Text))
                rawText = formattedMeasurement;
            else if (dimension.Text.Contains("<>", StringComparison.Ordinal))
                rawText = dimension.Text.Replace("<>", formattedMeasurement, StringComparison.Ordinal);
            else
                rawText = dimension.Text;

            var baseTextHeight = dimension.Style?.TextHeight > 0 ? dimension.Style.TextHeight : 1.0;
            var dimScale = dimension.Style?.ScaleFactor > 0 ? dimension.Style.ScaleFactor : 1.0;
            var textHeight = baseTextHeight * dimScale;
            var textStyle = dimension.Style?.Style ?? TextStyle.Default;
            var widthFactor = textStyle.Width > 1e-8 ? textStyle.Width : 1.0;
            var attachment = dimension.AttachmentPoint == 0
                ? AttachmentPointType.MiddleCenter
                : dimension.AttachmentPoint;
            var rotationDeg = Common.Rad2Deg(dimension.TextRotation);
            var anchorWorld = DxfGeometryTransform.OcsToWorld(dimension.TextMiddlePoint, dimension.Normal);
            var dimTextColor = dimension.Style != null && !dimension.Style.TextColor.IsByBlock
                ? dimension.Style.TextColor
                : dimension.Color;

            if (ContainsMTextFormatting(rawText))
            {
                var mtext = new MText(rawText)
                {
                    InsertPoint = anchorWorld,
                    AlignmentPoint = DxfGeometryTransform.OcsToWorld(
                        new XYZ(Math.Cos(dimension.TextRotation), Math.Sin(dimension.TextRotation), 0),
                        dimension.Normal),
                    Height = textHeight,
                    AttachmentPoint = attachment,
                    Normal = dimension.Normal,
                    Style = textStyle,
                    Color = dimTextColor,
                    Layer = dimension.Layer,
                    Transparency = dimension.Transparency,
                    LineType = dimension.LineType,
                    LineWeight = dimension.LineWeight
                };
                loadedFallback |= MTextEntityConverter.ConvertMText(scene, mtext, context);
                return loadedFallback;
            }

            var text = TextEncoding.DecodeDxfText(rawText);
            var fontName = context.Fonts.GetFontName(textStyle);
            var cjkFontName = context.Fonts.GetCjkFontName(textStyle);
            var fontStyle = context.Fonts.GetFontStyle(textStyle);
            var textWidth = FontLoader.MeasureWidth(text, fontName, cjkFontName, (float)textHeight, context.Fonts, fontStyle) * widthFactor;
            var (ascent, descent) = FontLoader.MeasureLineMetrics(text, fontName, cjkFontName, (float)textHeight, context.Fonts, fontStyle);
            var anchor = attachment.ToString();
            var horizontalOffset = anchor.EndsWith("Center", StringComparison.Ordinal) ? -textWidth / 2.0
                : anchor.EndsWith("Right", StringComparison.Ordinal) ? -textWidth
                : 0.0;
            var verticalOffset = anchor.StartsWith("Top", StringComparison.Ordinal) ? -ascent
                : anchor.StartsWith("Middle", StringComparison.Ordinal) ? -ascent / 2.0
                : descent;
            var position = DxfCoordinateMap.AddPlanarOffsetToWorld(anchorWorld, horizontalOffset, verticalOffset, rotationDeg, dimension.Normal);
            var resolvedTextColor = StyleResolver.GetColor(dimTextColor, dimension.Layer, dimension.Transparency);

            loadedFallback |= TextPathGeometry.AddTextPath(
                scene,
                layer,
                text,
                position,
                textHeight,
                rotationDeg,
                widthFactor,
                resolvedTextColor,
                textStyle,
                context.Fonts,
                normal: dimension.Normal,
                styleEntity: dimension,
                fontStyle: fontStyle);
            return loadedFallback;
        }

        private static bool AddFallbackDimensionGeometry(
            SceneGraph scene,
            ViewerLayer layer,
            Dimension dimension,
            LoadContext context)
        {
            var style = dimension.Style;
            var dimScale = style?.ScaleFactor > 0 ? style.ScaleFactor : 1.0;
            var arrowSize = (float)((style?.ArrowSize > 0 ? style.ArrowSize : 0.18) * dimScale);
            var extOffset = (style?.ExtensionLineOffset ?? 0.625) * dimScale;
            var extExtend = (style?.ExtensionLineExtension ?? 1.25) * dimScale;
            var dimLineColor = style != null && !style.DimensionLineColor.IsByBlock
                ? StyleResolver.GetColor(style.DimensionLineColor, dimension.Layer, dimension.Transparency)
                : StyleResolver.GetColor(dimension.Color, dimension.Layer, dimension.Transparency);

            var normal = dimension.Normal.GetLengthSquared() > 1e-12 ? dimension.Normal.Normalize() : XYZ.AxisZ;
            var mappedNormal = DxfCoordinateMap.MapVector(normal);
            var loaded = false;

            void AddLine(XYZ a, XYZ b)
            {
                if (a.DistanceFrom(b) <= 1e-8)
                    return;
                loaded |= GeometryWriter.AddLineSegments(
                    scene,
                    layer,
                    [DxfCoordinateMap.Map(a), DxfCoordinateMap.Map(b)],
                    dimension,
                    GeometryRenderRole.Standard,
                    dimLineColor,
                    context);
            }

            void AddArrow(XYZ tipWorld, XYZ dirWorld)
            {
                if (arrowSize <= 1e-6f)
                    return;
                var tip = DxfCoordinateMap.Map(tipWorld);
                var dir = DxfCoordinateMap.MapVector(dirWorld);
                if (dir.LengthSquared <= 1e-12f)
                    return;
                dir = dir.Normalized();
                var side = Vec3.Cross(dir, mappedNormal);
                if (side.LengthSquared <= 1e-12f)
                {
                    var fallbackAxis = Math.Abs(dir.Z) < 0.9f ? Vec3.UnitZ : Vec3.UnitX;
                    side = Vec3.Cross(dir, fallbackAxis);
                }
                side = side.Normalized();
                // Standard AutoCAD closed filled arrow has a 3:1 length-to-width ratio.
                var halfWidth = arrowSize / 6f;
                loaded |= GeometryWriter.AddTriangles(
                    scene,
                    layer,
                    [tip, tip - dir * arrowSize + side * halfWidth, tip - dir * arrowSize - side * halfWidth],
                    dimension,
                    dimLineColor,
                    keepFilledInWireframe: true,
                    context: context);
            }

            void AddExtensionLine(XYZ origin, XYZ target)
            {
                var delta = target - origin;
                var length = delta.GetLength();
                if (length <= 1e-8)
                    return;
                var dir = delta / length;
                var start = length > extOffset ? origin + dir * extOffset : origin;
                var end = target + dir * extExtend;
                AddLine(start, end);
            }

            switch (dimension)
            {
                case DimensionLinear linear:
                {
                    var axisOcs = new XYZ(Math.Cos(linear.Rotation), Math.Sin(linear.Rotation), 0);
                    var axis = DxfGeometryTransform.OcsToWorld(axisOcs, normal);
                    if (axis.GetLengthSquared() <= 1e-12)
                        break;
                    axis = axis.Normalize();
                    var p1 = linear.FirstPoint;
                    var p2 = linear.SecondPoint;
                    var def = linear.DefinitionPoint;
                    var d1 = def + axis * (p1 - def).Dot(axis);
                    var d2 = def + axis * (p2 - def).Dot(axis);
                    AddExtensionLine(p1, d1);
                    AddExtensionLine(p2, d2);
                    AddLine(d1, d2);
                    if (d1.DistanceFrom(d2) > 1e-8)
                    {
                        var spanDir = (d2 - d1).Normalize();
                        AddArrow(d1, -spanDir);
                        AddArrow(d2, spanDir);
                    }
                    break;
                }
                case DimensionAligned aligned:
                {
                    var p1 = aligned.FirstPoint;
                    var p2 = aligned.SecondPoint;
                    var span = p2 - p1;
                    if (span.GetLengthSquared() <= 1e-12)
                        break;
                    var axis = span.Normalize();
                    var def = aligned.DefinitionPoint;
                    var d1 = def + axis * (p1 - def).Dot(axis);
                    var d2 = def + axis * (p2 - def).Dot(axis);
                    AddExtensionLine(p1, d1);
                    AddExtensionLine(p2, d2);
                    AddLine(d1, d2);
                    if (d1.DistanceFrom(d2) > 1e-8)
                    {
                        var spanDir = (d2 - d1).Normalize();
                        AddArrow(d1, -spanDir);
                        AddArrow(d2, spanDir);
                    }
                    break;
                }
                case DimensionRadius radius:
                {
                    var start = radius.DefinitionPoint;
                    var tip = radius.AngleVertex;
                    AddLine(start, tip);
                    if (start.DistanceFrom(tip) > 1e-8)
                        AddArrow(tip, (tip - start).Normalize());
                    break;
                }
                case DimensionDiameter diameter:
                {
                    var start = diameter.DefinitionPoint;
                    var end = diameter.AngleVertex;
                    AddLine(start, end);
                    if (start.DistanceFrom(end) > 1e-8)
                    {
                        var dir = (end - start).Normalize();
                        AddArrow(start, -dir);
                        AddArrow(end, dir);
                    }
                    break;
                }
                case DimensionOrdinate ordinate:
                {
                    AddLine(ordinate.FeatureLocation, ordinate.LeaderEndpoint);
                    break;
                }
                case DimensionAngular2Line ang2:
                {
                    var center = ang2.Center;
                    if (double.IsFinite(center.X) && double.IsFinite(center.Y) && double.IsFinite(center.Z))
                    {
                        var arcRadius = center.DistanceFrom(ang2.DimensionArc);
                        if (arcRadius > 1e-6)
                        {
                            loaded |= AddFallbackArc(scene, layer, dimension, center, arcRadius,
                                ang2.FirstPoint - center, ang2.DefinitionPoint - center, ang2.DimensionArc - center,
                                normal, dimLineColor, context, AddArrow);
                        }
                    }
                    break;
                }
                case DimensionAngular3Pt ang3:
                {
                    var center = ang3.AngleVertex;
                    var arcRadius = center.DistanceFrom(ang3.DefinitionPoint);
                    if (arcRadius > 1e-6)
                    {
                        AddExtensionLine(ang3.FirstPoint, center + (ang3.FirstPoint - center).Normalize() * arcRadius);
                        AddExtensionLine(ang3.SecondPoint, center + (ang3.SecondPoint - center).Normalize() * arcRadius);
                        loaded |= AddFallbackArc(scene, layer, dimension, center, arcRadius,
                            ang3.FirstPoint - center, ang3.SecondPoint - center, ang3.DefinitionPoint - center,
                            normal, dimLineColor, context, AddArrow);
                    }
                    break;
                }
                case DimensionArc arcDim:
                {
                    var center = arcDim.Center;
                    var arcRadius = center.DistanceFrom(arcDim.DefinitionPoint);
                    if (arcRadius > 1e-6)
                    {
                        loaded |= AddFallbackArc(scene, layer, dimension, center, arcRadius,
                            arcDim.FirstPoint - center, arcDim.SecondPoint - center, arcDim.DefinitionPoint - center,
                            normal, dimLineColor, context, AddArrow);
                    }
                    break;
                }
            }

            return loaded;
        }

        private static bool AddFallbackArc(
            SceneGraph scene,
            ViewerLayer layer,
            Dimension dimension,
            XYZ center,
            double radius,
            XYZ v1,
            XYZ v2,
            XYZ vArc,
            XYZ normal,
            uint color,
            LoadContext context,
            Action<XYZ, XYZ> addArrow)
        {
            var ocs1 = DxfGeometryTransform.WorldToOcs(v1, normal);
            var ocs2 = DxfGeometryTransform.WorldToOcs(v2, normal);
            var ocsArc = DxfGeometryTransform.WorldToOcs(vArc, normal);
            if (ocs1.X * ocs1.X + ocs1.Y * ocs1.Y <= 1e-12 ||
                ocs2.X * ocs2.X + ocs2.Y * ocs2.Y <= 1e-12)
                return false;

            var a1 = Math.Atan2(ocs1.Y, ocs1.X);
            var a2 = Math.Atan2(ocs2.Y, ocs2.X);
            var aMid = Math.Atan2(ocsArc.Y, ocsArc.X);
            var sweep = NormalizePositiveAngle(a2 - a1);
            var midOffset = NormalizePositiveAngle(aMid - a1);
            if (midOffset > sweep)
                sweep -= Math.PI * 2.0;

            var steps = Math.Max(8, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 16.0)));
            var pts = new List<Vec3>(steps + 1);
            XYZ startPt = center;
            XYZ endPt = center;
            for (var i = 0; i <= steps; i++)
            {
                var angle = a1 + sweep * i / steps;
                var worldPt = center + DxfGeometryTransform.OcsToWorld(
                    new XYZ(Math.Cos(angle) * radius, Math.Sin(angle) * radius, 0), normal);
                if (i == 0) startPt = worldPt;
                if (i == steps) endPt = worldPt;
                pts.Add(DxfCoordinateMap.Map(worldPt));
            }

            var loaded = GeometryWriter.AddLineStrip(scene, layer, pts, dimension, false, color, context: context, role: GeometryRenderRole.Standard);
            var sign = sweep >= 0 ? 1.0 : -1.0;
            var t1 = DxfGeometryTransform.OcsToWorld(new XYZ(Math.Sin(a1) * sign, -Math.Cos(a1) * sign, 0), normal);
            var t2 = DxfGeometryTransform.OcsToWorld(new XYZ(-Math.Sin(a1 + sweep) * sign, Math.Cos(a1 + sweep) * sign, 0), normal);
            addArrow(startPt, t1);
            addArrow(endPt, t2);
            return loaded;
        }

        private static double NormalizePositiveAngle(double angle)
        {
            var twoPi = Math.PI * 2.0;
            var wrapped = angle % twoPi;
            return wrapped < 0 ? wrapped + twoPi : wrapped;
        }

        private static bool ContainsMTextFormatting(string value)
        {
            if (string.IsNullOrEmpty(value))
                return false;
            if (value.Contains('{', StringComparison.Ordinal) || value.Contains('}', StringComparison.Ordinal))
                return true;
            for (var i = 0; i + 1 < value.Length; i++)
            {
                if (value[i] != '\\')
                    continue;
                if (value[i + 1] is 'P' or 'S' or 'C' or 'c' or 'H' or 'W' or 'f' or 'F' or 'A' or 'Q' or 'T' or 'L' or 'l' or 'O' or 'o' or 'K' or 'k')
                    return true;
                i++;
            }
            return false;
        }

        private static Entity ApplyDimensionInheritance(Entity child, Dimension dimension, bool isTopLevel, bool hasInsertionOffset)
        {
            var needsLayerAdoption = StyleResolver.IsLayerZero(child.Layer?.Name) &&
                                     dimension.Layer != null && !StyleResolver.IsLayerZero(dimension.Layer.Name);
            var needsColor = child.Color.IsByBlock;
            var needsWeight = child.LineWeight == LineWeightType.ByBlock;
            var needsTransparency = child.Transparency.IsByBlock;
            var needsLineType = StyleResolver.IsByBlockLineType(child.LineType);
            if (!needsLayerAdoption && !needsColor && !needsWeight && !needsTransparency && !needsLineType && !hasInsertionOffset)
                return child;

            // Anonymous dimension blocks store generated geometry as BYBLOCK / layer "0".
            // Resolve against the owning DIMENSION without mutating shared block entities.
            var dimensionChild = (Entity)child.Clone();
            if (hasInsertionOffset)
                dimensionChild.ApplyTransform(CSMath.Transform.CreateTranslation(dimension.InsertionPoint));

            if (needsLayerAdoption)
                dimensionChild.Layer = dimension.Layer;

            if (needsColor)
            {
                if (dimension.Color.IsByBlock)
                    dimensionChild.Color = isTopLevel ? ACadSharp.Color.Default : ACadSharp.Color.ByBlock;
                else
                    dimensionChild.Color = dimension.GetActiveColor();
            }

            if (needsWeight)
            {
                dimensionChild.LineWeight = dimension.LineWeight switch
                {
                    LineWeightType.ByLayer => dimension.Layer?.LineWeight ?? LineWeightType.Default,
                    LineWeightType.ByBlock => isTopLevel ? LineWeightType.W25 : LineWeightType.ByBlock,
                    _ => dimension.LineWeight
                };
            }

            if (needsTransparency)
            {
                dimensionChild.Transparency = dimension.Transparency.IsByLayer
                    ? StyleResolver.GetLayerTransparency(dimension.Layer)
                    : dimension.Transparency.IsByBlock
                        ? (isTopLevel ? ACadSharp.Transparency.Opaque : ACadSharp.Transparency.ByBlock)
                        : dimension.Transparency;
            }

            if (needsLineType)
            {
                if (StyleResolver.IsByBlockLineType(dimension.LineType))
                    dimensionChild.LineType = isTopLevel ? ACadSharp.Tables.LineType.Continuous : ACadSharp.Tables.LineType.ByBlock;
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
            var prefix = style?.Prefix ?? string.Empty;
            if (string.IsNullOrEmpty(prefix))
            {
                prefix = dimension switch
                {
                    DimensionRadius => "R",
                    DimensionDiameter => "\u2205",
                    DimensionArc => "\u2312",
                    _ => string.Empty
                };
            }

            if (dimension.IsAngular)
            {
                var degrees = Common.Rad2Deg(dimension.Measurement);
                var angularDecimals = Math.Clamp((int)(style?.AngularDecimalPlaces ?? 0), 0, 8);
                var formatted = degrees.ToString($"F{angularDecimals}", System.Globalization.CultureInfo.InvariantCulture);
                var suffix = style?.Suffix ?? string.Empty;
                if (!suffix.Contains('°', StringComparison.Ordinal))
                    formatted += "°";
                return $"{prefix}{formatted}{suffix}";
            }

            var linearScale = style?.LinearScaleFactor > 0 ? style.LinearScaleFactor : 1.0;
            var scaled = dimension.Measurement * linearScale;
            var decimals = Math.Clamp((int)(style?.DecimalPlaces ?? 2), 0, 8);
            var text = scaled.ToString($"F{decimals}", System.Globalization.CultureInfo.InvariantCulture);
            if (style != null && style.DecimalSeparator is not '\0' and not '.' && !char.IsControl(style.DecimalSeparator))
                text = text.Replace('.', style.DecimalSeparator);
            return $"{prefix}{text}{style?.Suffix}";
        }
    }
}
