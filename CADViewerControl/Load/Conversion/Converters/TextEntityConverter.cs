// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using ACadSharp.Entities;
using ACadSharp.Tables;
using CSMath;
using SceneGraph = CadViewer3D.Scene.Scene;
using ViewerLayer = CadViewer3D.Scene.Layer;
using CadViewer3D.Mathematics;
using CadViewer3D;

namespace CadViewer3D.Load
{

    internal sealed class TextEntityConverter : IEntityConverter
    {

        public EntityConversionStatus TryConvert(SceneGraph scene, Entity entity, Entity sourceEntity, LoadContext context)
        {
            if (entity is AttributeEntity attr && IsMultiLineAttribute(attr))
                return MTextEntityConverter.ConvertMText(scene, CreateMTextFromAttribute(attr), context)
                    ? EntityConversionStatus.Converted
                    : EntityConversionStatus.NoGeometry;

            if (entity is TextEntity text)
                return ConvertTextEntity(scene, text, context)
                    ? EntityConversionStatus.Converted
                    : EntityConversionStatus.NoGeometry;

            return EntityConversionStatus.NotHandled;
        }

        internal static bool IsMultiLineAttribute(AttributeBase attribute) =>
            attribute.MText != null &&
            (attribute.AttributeType is AttributeType.MultiLine or AttributeType.ConstantMultiLine ||
             !string.IsNullOrEmpty(attribute.MText.Value));

        internal static MText CreateMTextFromAttribute(AttributeBase attribute)
        {
            var cloned = (MText)attribute.MText!.Clone();
            cloned.Layer = attribute.Layer;
            cloned.Color = attribute.Color;
            cloned.LineType = attribute.LineType;
            cloned.LineWeight = attribute.LineWeight;
            cloned.Transparency = attribute.Transparency;
            cloned.LineTypeScale = attribute.LineTypeScale;
            cloned.IsInvisible = attribute.IsInvisible;

            if (string.IsNullOrEmpty(cloned.Value) && !string.IsNullOrEmpty(attribute.Value))
                cloned.Value = attribute.Value;

            if ((cloned.Style == null || string.Equals(cloned.Style.Name, TextStyle.DefaultName, StringComparison.OrdinalIgnoreCase)) &&
                attribute.Style != null && !string.Equals(attribute.Style.Name, TextStyle.DefaultName, StringComparison.OrdinalIgnoreCase))
            {
                cloned.Style = attribute.Style;
            }

            if (cloned.Height <= 0 && attribute.Height > 0)
                cloned.Height = attribute.Height;

            return cloned;
        }

        internal static Entity CreateConstantAttributeEntity(AttributeDefinition definition) =>
            IsMultiLineAttribute(definition)
                ? CreateMTextFromAttribute(definition)
                : CreateConstantAttributeText(definition);
        private enum TextAlignment
        {
            BaselineLeft,
            BottomLeft,
            MiddleLeft,
            TopLeft,
            BaselineCenter,
            BottomCenter,
            MiddleCenter,
            TopCenter,
            BaselineRight,
            BottomRight,
            MiddleRight,
            TopRight,
            Aligned,
            Middle,
            Fit
        }
        private static bool TryGetTextAlignmentEndpoints(
            TextEntity text,
            out XYZ start,
            out XYZ end)
        {
            if (!HasAlignmentPoint(text))
            {
                start = default;
                end = default;
                return false;
            }

            start = TextEntityPointToWorld(text, text.InsertPoint);
            end = TextEntityPointToWorld(text, text.AlignmentPoint);
            if (DxfCoordinateMap.SamePoint(start, end))
            {
                start = default;
                end = default;
                return false;
            }

            return true;
        }

        private static bool HasAlignmentPoint(TextEntity text) =>
            TextPathGeometry.HasAlignmentPoint(text);

        private static XYZ TextEntityPointToWorld(TextEntity text, XYZ point) =>
            DxfGeometryTransform.OcsToWorld(point, text.Normal);

        private static TextAlignment GetTextAlignment(TextEntity text)
        {
            if (text.VerticalAlignment == TextVerticalAlignmentType.Baseline)
            {
                return text.HorizontalAlignment switch
                {
                    TextHorizontalAlignment.Center => TextAlignment.BaselineCenter,
                    TextHorizontalAlignment.Right => TextAlignment.BaselineRight,
                    TextHorizontalAlignment.Aligned => TextAlignment.Aligned,
                    TextHorizontalAlignment.Middle => TextAlignment.Middle,
                    TextHorizontalAlignment.Fit => TextAlignment.Fit,
                    _ => TextAlignment.BaselineLeft
                };
            }

            return (text.HorizontalAlignment, text.VerticalAlignment) switch
            {
                (TextHorizontalAlignment.Center, TextVerticalAlignmentType.Bottom) => TextAlignment.BottomCenter,
                (TextHorizontalAlignment.Center, TextVerticalAlignmentType.Middle) => TextAlignment.MiddleCenter,
                (TextHorizontalAlignment.Center, TextVerticalAlignmentType.Top) => TextAlignment.TopCenter,
                (TextHorizontalAlignment.Right, TextVerticalAlignmentType.Bottom) => TextAlignment.BottomRight,
                (TextHorizontalAlignment.Right, TextVerticalAlignmentType.Middle) => TextAlignment.MiddleRight,
                (TextHorizontalAlignment.Right, TextVerticalAlignmentType.Top) => TextAlignment.TopRight,
                (TextHorizontalAlignment.Left, TextVerticalAlignmentType.Bottom) => TextAlignment.BottomLeft,
                (TextHorizontalAlignment.Left, TextVerticalAlignmentType.Middle) => TextAlignment.MiddleLeft,
                (TextHorizontalAlignment.Left, TextVerticalAlignmentType.Top) => TextAlignment.TopLeft,
                _ => TextAlignment.BaselineLeft
            };
        }

        private bool ConvertTextEntity(SceneGraph scene, TextEntity text, LoadContext context)
        {
            var layer = GeometryWriter.GetLayer(scene, text.Layer?.Name);
            var fonts = context.Fonts;
            var fontName = fonts.GetFontName(text.Style);
            var cjkFontName = fonts.GetCjkFontName(text.Style);
            var fontStyle = fonts.GetFontStyle(text.Style);
            // Standalone ATTDEF entities render their tag (DXF group 2), whereas TEXT and
            // instantiated ATTRIB entities render their text value (DXF group 1).
            var rawText = text is AttributeDefinition definition
                ? definition.Tag
                : text.Value;
            var value = TextEncoding.DecodeDxfText(rawText, out var decorations);
            // STYLE flag 4 stacks characters down the column. Horizontal TEXT keeps the baseline path below.
            if (text.Style?.Flags.HasFlag(StyleFlags.VerticalText) == true)
                return AddStackedText(scene, layer, text, context, value, fontName, cjkFontName);

            var height = (float)text.Height;
            var widthFactor = text.WidthFactor;
            // ACadSharp exposes DXF angular fields in radians; the layout helpers use degrees.
            var rotation = Common.Rad2Deg(text.Rotation);
            var mirrorX = text.Mirror.HasFlag(TextMirrorFlag.Backward) || text.Style?.MirrorFlag.HasFlag(TextMirrorFlag.Backward) == true;
            var mirrorY = text.Mirror.HasFlag(TextMirrorFlag.UpsideDown) || text.Style?.MirrorFlag.HasFlag(TextMirrorFlag.UpsideDown) == true;
            var alignment = GetTextAlignment(text);
            // Center/right and vertical justifications use DXF group 11 as their anchor;
            // Aligned/Fit need group 10 as the span start and group 11 as the span end.
            var rawInsertionPoint = HasAlignmentPoint(text) &&
                alignment is not (TextAlignment.BaselineLeft or TextAlignment.Aligned or TextAlignment.Fit)
                ? text.AlignmentPoint
                : text.InsertPoint;
            var insertionPoint = TextEntityPointToWorld(text, rawInsertionPoint);
            var alignmentWidth = 0.0;
            if ((alignment is TextAlignment.Aligned or TextAlignment.Fit) &&
                TryGetTextAlignmentEndpoints(text, out var alignmentStart, out var alignmentEnd))
            {
                var worldDirection = new XYZ(
                    alignmentEnd.X - alignmentStart.X,
                    alignmentEnd.Y - alignmentStart.Y,
                    alignmentEnd.Z - alignmentStart.Z);
                var objectDirection = DxfGeometryTransform.WorldToOcs(worldDirection, text.Normal);
                if (Math.Abs(objectDirection.X) > 1e-8 || Math.Abs(objectDirection.Y) > 1e-8)
                {
                    rotation = Math.Atan2(objectDirection.Y, objectDirection.X) * 180.0 / Math.PI;
                    alignmentWidth = Math.Sqrt(objectDirection.X * objectDirection.X + objectDirection.Y * objectDirection.Y);
                    // Aligned/Fit text mirrors between its two endpoints, so backward text starts at the second point.
                    if (mirrorX)
                        insertionPoint = alignmentEnd;
                }
            }

            var width = 0.0;
            // ACadSharp exposes the DXF alignment points directly; their distance is the authoritative pen span.
            if (alignment is TextAlignment.Fit or TextAlignment.Aligned)
            {
                width = FontLoader.MeasureAdvanceWidth(value, fontName, cjkFontName, height, fonts, fontStyle) * widthFactor;
                if (alignmentWidth > 0 && width > 1e-8)
                {
                    var scale = alignmentWidth / width;
                    if (alignment == TextAlignment.Aligned)
                        height *= (float)scale;
                    else
                        widthFactor *= scale;
                    width = alignmentWidth;
                }
            }

            var justificationWidth = alignment is TextAlignment.TopCenter or TextAlignment.MiddleCenter or
                TextAlignment.BottomCenter or TextAlignment.BaselineCenter or TextAlignment.Middle or
                TextAlignment.TopRight or TextAlignment.MiddleRight or TextAlignment.BottomRight or TextAlignment.BaselineRight
                ? FontLoader.MeasureWidth(value, fontName, cjkFontName, height, fonts, fontStyle) * widthFactor
                : width;

            var horizontalOffset = alignment switch
            {
                TextAlignment.TopCenter or TextAlignment.MiddleCenter or TextAlignment.BottomCenter or TextAlignment.BaselineCenter or TextAlignment.Middle => -justificationWidth / 2.0,
                TextAlignment.TopRight or TextAlignment.MiddleRight or TextAlignment.BottomRight or TextAlignment.BaselineRight => -justificationWidth,
                _ => 0.0
            };
            var verticalOffsets = text.VerticalAlignment == TextVerticalAlignmentType.Baseline
                ? default
                : CalculateVerticalAlignmentOffsets(value, fontName, cjkFontName, height, fonts, fontStyle);
            var middleGlyphBounds = alignment == TextAlignment.Middle
                ? FontLoader.MeasureBounds(value, fontName, cjkFontName, height, fonts)
                : default;
            var verticalOffset = alignment switch
            {
                TextAlignment.TopLeft or TextAlignment.TopCenter or TextAlignment.TopRight => verticalOffsets.Top,
                TextAlignment.MiddleLeft or TextAlignment.MiddleCenter or TextAlignment.MiddleRight => verticalOffsets.Middle,
                TextAlignment.Middle => -(middleGlyphBounds.Top + middleGlyphBounds.Bottom) / 2.0,
                TextAlignment.BottomLeft or TextAlignment.BottomCenter or TextAlignment.BottomRight => verticalOffsets.Bottom,
                _ => verticalOffsets.Baseline
            };

            // TEXT's insertion point is its selected justification anchor; glyph tessellation uses a left baseline origin.
            var position = DxfCoordinateMap.AddPlanarOffsetToWorld(insertionPoint, horizontalOffset, verticalOffset, rotation, text.Normal);
            var color = StyleResolver.GetEntityColor(text);
            var obliqueAngle = Common.Rad2Deg(text.ObliqueAngle);
            var loaded = TextPathGeometry.AddTextPath(scene, layer, value, position, height, rotation, widthFactor,
                color, text.Style, fonts,
                mirrorX: mirrorX,
                mirrorY: mirrorY,
                mirrorOriginX: -horizontalOffset,
                mirrorOriginY: -verticalOffset,
                obliqueAngle: obliqueAngle,
                normal: text.Normal,
                styleEntity: text,
                fontStyle: fontStyle);
            if (loaded && decorations.Count > 0 && !string.IsNullOrWhiteSpace(value) && height > 0)
            {
                loaded |= AddTextDecorations(
                    scene,
                    layer,
                    value,
                    decorations,
                    position,
                    height,
                    rotation,
                    widthFactor,
                    color,
                    fontName,
                    cjkFontName,
                    fonts,
                    mirrorX,
                    mirrorY,
                    -horizontalOffset,
                    -verticalOffset,
                    obliqueAngle,
                    text.Normal,
                    text,
                    fontStyle);
            }

            return loaded;
        }

        private static bool AddTextDecorations(
            SceneGraph scene,
            ViewerLayer layer,
            string value,
            IReadOnlyList<TextDecorationSpan> decorations,
            XYZ position,
            float height,
            double rotation,
            double widthFactor,
            uint color,
            string fontName,
            string cjkFontName,
            FontCatalog fonts,
            bool mirrorX,
            bool mirrorY,
            double mirrorOriginX,
            double mirrorOriginY,
            double obliqueAngle,
            XYZ normal,
            Entity styleEntity,
            System.Drawing.FontStyle fontStyle = System.Drawing.FontStyle.Regular)
        {
            var angle = Common.Deg2Rad(rotation);
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);
            var obliqueShear = Math.Tan(Common.Deg2Rad(obliqueAngle));

            Vec3 MapLocalPoint(double x, double y)
            {
                var shearedX = x + y * obliqueShear;
                if (mirrorX)
                    shearedX = 2 * mirrorOriginX - shearedX;
                if (mirrorY)
                    y = 2 * mirrorOriginY - y;
                var rotatedX = shearedX * cos - y * sin;
                var rotatedY = shearedX * sin + y * cos;
                var offset = DxfCoordinateMap.TransformOcsOffsetToWorld(rotatedX, rotatedY, normal);
                return DxfCoordinateMap.Map(new XYZ(
                    position.X + offset.X,
                    position.Y + offset.Y,
                    position.Z + offset.Z));
            }

            var segments = new List<Vec3>(decorations.Count * 6);
            foreach (var span in decorations)
            {
                if (span.Length <= 0 || span.Start >= value.Length)
                    continue;
                var endIndex = Math.Min(value.Length, span.Start + span.Length);
                if (endIndex <= span.Start)
                    continue;

                var startX = span.Start == 0
                    ? 0.0
                    : FontLoader.MeasureAdvanceWidth(value[..span.Start], fontName, cjkFontName, height, fonts, fontStyle) * widthFactor;
                var endX = FontLoader.MeasureAdvanceWidth(value[..endIndex], fontName, cjkFontName, height, fonts, fontStyle) * widthFactor;
                if (endX <= startX + 1e-6)
                    continue;

                // Matches AutoCAD 2026 ratios verified for MTEXT decorations.
                if (span.Overline)
                {
                    segments.Add(MapLocalPoint(startX, 1.25 * height));
                    segments.Add(MapLocalPoint(endX, 1.25 * height));
                }
                if (span.Strikethrough)
                {
                    segments.Add(MapLocalPoint(startX, 0.50 * height));
                    segments.Add(MapLocalPoint(endX, 0.50 * height));
                }
                if (span.Underline)
                {
                    segments.Add(MapLocalPoint(startX, -0.25 * height));
                    segments.Add(MapLocalPoint(endX, -0.25 * height));
                }
            }

            return segments.Count >= 2 && TextPathGeometry.AddTextDecorationLines(
                scene,
                layer,
                segments,
                color,
                styleEntity);
        }

        private static (double Baseline, double Bottom, double Middle, double Top) CalculateVerticalAlignmentOffsets(
            string value, string fontName, string cjkFontName, float height, FontCatalog fonts,
            System.Drawing.FontStyle fontStyle = System.Drawing.FontStyle.Regular)
        {
            var (ascent, descent) = FontLoader.MeasureLineMetrics(value, fontName, cjkFontName, height, fonts, fontStyle);
            return (0.0, descent, -ascent / 2.0, -ascent);
        }

        private static bool AddStackedText(
            SceneGraph scene,
            ViewerLayer layer,
            TextEntity text,
            LoadContext context,
            string value,
            string fontName,
            string cjkFontName)
        {
            if (string.IsNullOrWhiteSpace(value) || text.Height <= 0)
                return false;

            var height = (float)text.Height;
            var widthFactor = text.WidthFactor;
            var rotation = Common.Rad2Deg(text.Rotation);
            var mirrorX = text.Mirror.HasFlag(TextMirrorFlag.Backward) || text.Style?.MirrorFlag.HasFlag(TextMirrorFlag.Backward) == true;
            var mirrorY = text.Mirror.HasFlag(TextMirrorFlag.UpsideDown) || text.Style?.MirrorFlag.HasFlag(TextMirrorFlag.UpsideDown) == true;
            var alignment = GetTextAlignment(text);
            var rawInsertionPoint = HasAlignmentPoint(text) &&
                alignment is not (TextAlignment.BaselineLeft or TextAlignment.Aligned or TextAlignment.Fit)
                ? text.AlignmentPoint
                : text.InsertPoint;
            var insertionPoint = TextEntityPointToWorld(text, rawInsertionPoint);
            var alignmentWidth = 0.0;
            if ((alignment is TextAlignment.Aligned or TextAlignment.Fit) &&
                TryGetTextAlignmentEndpoints(text, out var alignmentStart, out var alignmentEnd))
            {
                var worldDirection = new XYZ(
                    alignmentEnd.X - alignmentStart.X,
                    alignmentEnd.Y - alignmentStart.Y,
                    alignmentEnd.Z - alignmentStart.Z);
                var objectDirection = DxfGeometryTransform.WorldToOcs(worldDirection, text.Normal);
                if (Math.Abs(objectDirection.X) > 1e-8 || Math.Abs(objectDirection.Y) > 1e-8)
                {
                    alignmentWidth = Math.Sqrt(objectDirection.X * objectDirection.X + objectDirection.Y * objectDirection.Y);
                    // Local -Y runs from the first point toward the second. The angle is counterclockwise
                    // from OCS +X. Backward mirrors local X before that rotation and, on an aligned
                    // column, also turns the frame 180 degrees, which is the group 50 value in the sample.
                    rotation = Math.Atan2(objectDirection.Y, objectDirection.X) * 180.0 / Math.PI + 90.0;
                    if (mirrorX)
                        rotation += 180.0;
                    var placedAngle = Common.Deg2Rad(rotation);
                    // The pen steps in local -Y. Upside down mirrors Y first, so that step flips.
                    var penX = mirrorY ? -Math.Sin(placedAngle) : Math.Sin(placedAngle);
                    var penY = mirrorY ? Math.Cos(placedAngle) : -Math.Cos(placedAngle);
                    if (penX * objectDirection.X + penY * objectDirection.Y < 0)
                        insertionPoint = alignmentEnd;
                }
            }

            var characters = MTextEntityConverter.SplitVerticalMTextCharacters(value);
            if (characters.Length == 0)
                return false;

            var fonts = context.Fonts;
            var glyphs = MeasureStackedGlyphs(characters, fontName, cjkFontName, height, fonts);
            var travel = StackedTravel(glyphs);
            if (alignment == TextAlignment.Aligned && alignmentWidth > 0 && travel > 1e-8)
            {
                height *= (float)(alignmentWidth / travel);
                if (height <= 0)
                    return false;
                glyphs = MeasureStackedGlyphs(characters, fontName, cjkFontName, height, fonts);
                travel = StackedTravel(glyphs);
            }
            else if (alignment == TextAlignment.Fit && alignmentWidth > 0)
            {
                var columnWidth = StackedColumnWidth(characters, glyphs) * widthFactor;
                if (columnWidth > 1e-8)
                    widthFactor *= alignmentWidth / columnWidth;
            }

            // Glyphs are centered on the column axis, and that axis stays on the anchor.
            // In the stacked samples, group 10 and group 11 differ in Y only: left keeps the
            // first character's top on the anchor, center lifts the column by half its travel,
            // and right lifts it by the full travel so the pen end sits on the anchor.
            var hasInk = TryStackedInkBounds(characters, glyphs, widthFactor, out var inkLeft, out var inkRight, out var inkTop, out var inkBottom);
            var xShift = alignment == TextAlignment.Middle && hasInk ? -(inkLeft + inkRight) / 2.0 : 0.0;
            var yShift = alignment switch
            {
                TextAlignment.Middle => hasInk ? -(inkTop + inkBottom) / 2.0 : 0.0,
                TextAlignment.BaselineCenter or TextAlignment.TopCenter or TextAlignment.MiddleCenter or TextAlignment.BottomCenter => travel / 2.0,
                TextAlignment.BaselineRight or TextAlignment.TopRight or TextAlignment.MiddleRight or TextAlignment.BottomRight => travel,
                _ => 0.0
            };

            // Glyph shear inside AddTextPath uses that glyph's own y, which starts at 0.
            // The column still has to lean: a lower character's origin moves by its column y.
            var obliqueAngle = Common.Rad2Deg(text.ObliqueAngle);
            var obliqueShear = Math.Tan(Common.Deg2Rad(obliqueAngle));
            var color = StyleResolver.GetEntityColor(text);
            var loaded = false;
            var cursor = 0.0;
            for (var index = 0; index < characters.Length; index++)
            {
                var glyph = glyphs[index];
                var midX = (glyph.MinX + glyph.MaxX) / 2.0;
                var localX = xShift - midX * widthFactor;
                var localY = yShift + cursor;
                localX += localY * obliqueShear;
                // Mirror the origin around the anchor, then let AddTextPath mirror the outline the same way.
                if (mirrorX)
                    localX = -localX;
                if (mirrorY)
                    localY = -localY;

                if (!string.IsNullOrWhiteSpace(characters[index]))
                {
                    var position = DxfCoordinateMap.AddPlanarOffsetToWorld(insertionPoint, localX, localY, rotation, text.Normal);
                    loaded |= TextPathGeometry.AddTextPath(
                        scene,
                        layer,
                        characters[index],
                        position,
                        height,
                        rotation,
                        widthFactor,
                        color,
                        text.Style,
                        fonts,
                        mirrorX: mirrorX,
                        mirrorY: mirrorY,
                        vertical: true,
                        obliqueAngle: obliqueAngle,
                        normal: text.Normal,
                        styleEntity: text,
                        fontStyle: fonts.GetFontStyle(text.Style));
                }

                cursor += glyph.AdvanceY;
            }

            return loaded;
        }

        private static FontLoader.VerticalGlyphMetrics[] MeasureStackedGlyphs(
            string[] characters,
            string fontName,
            string cjkFontName,
            float height,
            FontCatalog fonts)
        {
            var glyphs = new FontLoader.VerticalGlyphMetrics[characters.Length];
            for (var index = 0; index < characters.Length; index++)
            {
                // Outline AddString rejects a whitespace-only run ("Parameter is not valid").
                // A space still occupies one em. A shape font keeps its own vertical space advance.
                if (string.IsNullOrWhiteSpace(characters[index]))
                {
                    var shapeSpace = FontLoader.UsesShapeFont(fontName, fonts) &&
                                     characters[index].Length == 1 &&
                                     fonts.HasGlyph(fontName, characters[index][0]);
                    glyphs[index] = shapeSpace
                        ? FontLoader.MeasureVerticalGlyph(characters[index], fontName, cjkFontName, height, fonts)
                        : new FontLoader.VerticalGlyphMetrics(-height, 0, 0, -height, 0);
                    continue;
                }

                glyphs[index] = FontLoader.MeasureVerticalGlyph(characters[index], fontName, cjkFontName, height, fonts);
            }
            return glyphs;
        }

        // AdvanceY is negative. The returned travel is the positive distance from the first top to the pen after the last character.
        private static double StackedTravel(FontLoader.VerticalGlyphMetrics[] glyphs)
        {
            var travel = 0.0;
            foreach (var glyph in glyphs)
                travel += glyph.AdvanceY;
            return -travel;
        }

        private static double StackedColumnWidth(string[] characters, FontLoader.VerticalGlyphMetrics[] glyphs)
        {
            var width = 0.0;
            for (var index = 0; index < characters.Length; index++)
            {
                if (string.IsNullOrWhiteSpace(characters[index]))
                    continue;
                width = Math.Max(width, glyphs[index].MaxX - glyphs[index].MinX);
            }

            return width;
        }

        private static bool TryStackedInkBounds(
            string[] characters,
            FontLoader.VerticalGlyphMetrics[] glyphs,
            double widthFactor,
            out double left,
            out double right,
            out double top,
            out double bottom)
        {
            left = 0;
            right = 0;
            top = 0;
            bottom = 0;
            var hasInk = false;
            var cursor = 0.0;
            for (var index = 0; index < characters.Length; index++)
            {
                var glyph = glyphs[index];
                if (!string.IsNullOrWhiteSpace(characters[index]))
                {
                    var midX = (glyph.MinX + glyph.MaxX) / 2.0;
                    var glyphLeft = (glyph.MinX - midX) * widthFactor;
                    var glyphRight = (glyph.MaxX - midX) * widthFactor;
                    var glyphTop = cursor + glyph.MaxY;
                    var glyphBottom = cursor + glyph.MinY;
                    if (!hasInk)
                    {
                        left = glyphLeft;
                        right = glyphRight;
                        top = glyphTop;
                        bottom = glyphBottom;
                        hasInk = true;
                    }
                    else
                    {
                        left = Math.Min(left, glyphLeft);
                        right = Math.Max(right, glyphRight);
                        top = Math.Max(top, glyphTop);
                        bottom = Math.Min(bottom, glyphBottom);
                    }
                }

                cursor += glyph.AdvanceY;
            }

            return hasInk;
        }

        internal static TextEntity CreateConstantAttributeText(AttributeDefinition definition)
        {
            var text = new TextEntity
            {
                Value = definition.Value,
                InsertPoint = definition.InsertPoint,
                Height = definition.Height,
                WidthFactor = definition.WidthFactor,
                ObliqueAngle = definition.ObliqueAngle,
                Rotation = definition.Rotation,
                HorizontalAlignment = definition.HorizontalAlignment,
                VerticalAlignment = definition.VerticalAlignment,
                Mirror = definition.Mirror,
                Color = definition.Color,
                Layer = definition.Layer,
                LineType = definition.LineType,
                LineWeight = definition.LineWeight,
                Transparency = definition.Transparency,
                LineTypeScale = definition.LineTypeScale,
                Normal = definition.Normal,
                Style = definition.Style,
                IsInvisible = definition.IsInvisible,
                Thickness = definition.Thickness
            };

            text.AlignmentPoint = definition.AlignmentPoint;

            return text;
        }
    }
}
