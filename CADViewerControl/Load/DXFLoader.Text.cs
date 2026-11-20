using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Objects;
using ACadSharp.Tables;
using ACadSharp.XData;
using CSMath;
using CSMath.Extensions;
using GpuVector3 = OpenTK.Mathematics.Vector3;
using CadViewer3D.Mathematics;
using SceneGraph = CadViewer3D.Scene.Scene;
using ViewerLayer = CadViewer3D.Scene.Layer;
using ViewerMesh = CadViewer3D.Scene.SceneGeometry;
using ViewerVertex = CadViewer3D.Scene.Vertex;
using ViewerInstanceAttribute = CadViewer3D.Scene.InstanceAttribute;
using ViewerImageTexture = CadViewer3D.Scene.SceneImageTexture;
using CadViewer3D;

namespace CadViewer3D.Load
{
    internal static partial class DXFLoader
    {
        private const double MTextDefaultLinePitchScale = 5.0 / 3.0;

        private sealed record MTextColumnLayout(
            int ColumnCount,
            int ColumnType,
            double ColumnWidth,
            double GutterWidth,
            double DefinedHeight,
            IReadOnlyList<double> ColumnHeights,
            bool ReversedColumnFlow,
            bool AutomaticHeight);

        private enum MTextParagraphAlignment
        {
            Left,
            Center,
            Right,
            Justified
        }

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

        private sealed record MTextInlineStyle(
            uint Color,
            string FontName,
            double HeightScale,
            double WidthFactor,
            MTextParagraphAlignment Alignment,
            double FirstLineIndent,
            double LeftIndent,
            double RightIndent);

        private sealed record MTextInlineRun(string Text, uint Color, string FontName, double HeightScale, double WidthFactor);

        private sealed class MTextInlineParagraph(MTextInlineStyle style)
        {
            internal List<MTextInlineRun> Runs { get; } = [];
            internal MTextParagraphAlignment Alignment { get; set; } = style.Alignment;
            internal double FirstLineIndent { get; set; } = style.FirstLineIndent;
            internal double LeftIndent { get; set; } = style.LeftIndent;
            internal double RightIndent { get; set; } = style.RightIndent;
        }

        private sealed class MTextLayoutLine(MTextInlineParagraph paragraph, bool firstInParagraph)
        {
            internal List<MTextInlineRun> Runs { get; } = [];
            internal MTextParagraphAlignment Alignment { get; } = paragraph.Alignment;
            internal double FirstLineIndent { get; } = paragraph.FirstLineIndent;
            internal double LeftIndent { get; } = paragraph.LeftIndent;
            internal double RightIndent { get; } = paragraph.RightIndent;
            internal bool FirstInParagraph { get; } = firstInParagraph;
            internal bool LastInParagraph { get; set; }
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
            if (SamePoint(start, end))
            {
                start = default;
                end = default;
                return false;
            }

            return true;
        }

        private static bool HasAlignmentPoint(TextEntity text)
        {
            // ACadSharp leaves an omitted optional DXF group 11 at the default zero vector.
            // It no longer exposes the separate presence flag used by the previous dependency.
            return !text.AlignmentPoint.Equals(XYZ.Zero);
        }

        private static XYZ TextEntityPointToWorld(TextEntity text, XYZ point) =>
            text is AttributeEntity
                ? point
                : DxfGeometryTransform.OcsToWorld(point, text.Normal);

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

        private static bool AddEntity(SceneGraph scene, TextEntity text, LoadContext context)
        {
            var layer = GetLayer(scene, text.Layer?.Name);
            var fontName = GetFontName(text.Style);
            var cjkFontName = GetCjkFontName(text.Style);
            var value = RemoveNonPrintableCharacters(DecodeCaretEncoding(text.Value), preserveLineBreaks: false);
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
                if (Math.Abs(objectDirection.X) > Epsilon || Math.Abs(objectDirection.Y) > Epsilon)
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
                width = FontLoader.MeasureAdvanceWidth(value, fontName, cjkFontName, height) * widthFactor;
                if (alignmentWidth > 0 && width > Epsilon)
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
                ? FontLoader.MeasureWidth(value, fontName, cjkFontName, height) * widthFactor
                : width;

            var horizontalOffset = alignment switch
            {
                TextAlignment.TopCenter or TextAlignment.MiddleCenter or TextAlignment.BottomCenter or TextAlignment.BaselineCenter or TextAlignment.Middle => -justificationWidth / 2.0,
                TextAlignment.TopRight or TextAlignment.MiddleRight or TextAlignment.BottomRight or TextAlignment.BaselineRight => -justificationWidth,
                _ => 0.0
            };
            // Horizontal alignment uses the text span; font cell metrics keep glyph shape from shifting the vertical baseline anchor.
            var baselineAscent = FontLoader.GetBaselineAscent(value, fontName, cjkFontName, height);
            var baselineDescent = FontLoader.GetBaselineDescent(value, fontName, cjkFontName, height);
            var middleGlyphBounds = alignment == TextAlignment.Middle
                ? FontLoader.MeasureBounds(value, fontName, cjkFontName, height)
                : default;
            var verticalOffset = alignment switch
            {
                TextAlignment.TopLeft or TextAlignment.TopCenter or TextAlignment.TopRight => -baselineAscent,
                TextAlignment.MiddleLeft or TextAlignment.MiddleCenter or TextAlignment.MiddleRight => -baselineAscent / 2.0,
                TextAlignment.Middle => -(middleGlyphBounds.Top + middleGlyphBounds.Bottom) / 2.0,
                TextAlignment.BottomLeft or TextAlignment.BottomCenter or TextAlignment.BottomRight => baselineDescent,
                _ => 0.0
            };

            // TEXT's insertion point is its selected justification anchor; glyph tessellation uses a left baseline origin.
            var position = AddPlanarOffsetToWorld(insertionPoint, horizontalOffset, verticalOffset, rotation, text.Normal);
            return AddTextPath(scene, layer, value, position, height, rotation, widthFactor,
                GetColor(text.Color, text.Layer, text.Transparency), text.Style,
                mirrorX: mirrorX,
                mirrorY: mirrorY,
                mirrorOriginX: -horizontalOffset,
                mirrorOriginY: -verticalOffset,
                obliqueAngle: Common.Rad2Deg(text.ObliqueAngle),
                normal: text.Normal,
                styleEntity: text);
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
                if (Math.Abs(objectDirection.X) > Epsilon || Math.Abs(objectDirection.Y) > Epsilon)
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

            var characters = SplitVerticalMTextCharacters(value);
            if (characters.Length == 0)
                return false;

            var glyphs = MeasureStackedGlyphs(characters, fontName, cjkFontName, height);
            var travel = StackedTravel(glyphs);
            if (alignment == TextAlignment.Aligned && alignmentWidth > 0 && travel > Epsilon)
            {
                height *= (float)(alignmentWidth / travel);
                if (height <= 0)
                    return false;
                glyphs = MeasureStackedGlyphs(characters, fontName, cjkFontName, height);
                travel = StackedTravel(glyphs);
            }
            else if (alignment == TextAlignment.Fit && alignmentWidth > 0)
            {
                var columnWidth = StackedColumnWidth(characters, glyphs) * widthFactor;
                if (columnWidth > Epsilon)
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
            var color = GetColor(text.Color, text.Layer, text.Transparency);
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
                    var position = AddPlanarOffsetToWorld(insertionPoint, localX, localY, rotation, text.Normal);
                    loaded |= AddTextPath(
                        scene,
                        layer,
                        characters[index],
                        position,
                        height,
                        rotation,
                        widthFactor,
                        color,
                        text.Style,
                        mirrorX: mirrorX,
                        mirrorY: mirrorY,
                        vertical: true,
                        obliqueAngle: obliqueAngle,
                        normal: text.Normal,
                        styleEntity: text);
                }

                cursor += glyph.AdvanceY;
            }

            return loaded;
        }

        private static FontLoader.VerticalGlyphMetrics[] MeasureStackedGlyphs(
            string[] characters,
            string fontName,
            string cjkFontName,
            float height)
        {
            var glyphs = new FontLoader.VerticalGlyphMetrics[characters.Length];
            for (var index = 0; index < characters.Length; index++)
            {
                // Outline AddString rejects a whitespace-only run ("Parameter is not valid").
                // A space still occupies one em. A shape font keeps its own vertical space advance.
                if (string.IsNullOrWhiteSpace(characters[index]))
                {
                    var shapeSpace = FontLoader.UsesShapeFont(fontName) &&
                                     characters[index].Length == 1 &&
                                     EmbeddedShxFont.HasGlyph(characters[index][0]);
                    glyphs[index] = shapeSpace
                        ? FontLoader.MeasureVerticalGlyph(characters[index], fontName, cjkFontName, height)
                        : new FontLoader.VerticalGlyphMetrics(-height, 0, 0, -height, 0);
                    continue;
                }

                glyphs[index] = FontLoader.MeasureVerticalGlyph(characters[index], fontName, cjkFontName, height);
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

        private static TextEntity CreateAttributeText(AttributeDefinition definition)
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
                Style = definition.Style
            };

            text.AlignmentPoint = definition.AlignmentPoint;

            return text;
        }

        private static bool AddEntity(SceneGraph scene, MText mtext, LoadContext context)
        {
            var layer = GetLayer(scene, mtext.Layer?.Name);
            var columnValues = SplitMTextColumns(mtext.Value, out var hasColumnBreaks);
            var sourceColumnData = mtext.ColumnData;
            var columnLayout = sourceColumnData.ColumnType != ColumnType.NoColumns
                ? new MTextColumnLayout(
                    sourceColumnData.ColumnCount,
                    (int)sourceColumnData.ColumnType,
                    sourceColumnData.Width,
                    sourceColumnData.Gutter,
                    mtext.RectangleHeight,
                    sourceColumnData.Heights,
                    sourceColumnData.FlowReversed,
                    sourceColumnData.AutoHeight)
                : TryReadLegacyMTextColumnLayout(mtext);
            var hasColumnLayout = columnLayout is not null;
            var hasUsableColumnLayout = columnLayout is { ColumnCount: > 0, ColumnWidth: > Epsilon };
            var parsedColumnTexts = hasColumnBreaks || hasUsableColumnLayout
                ? columnValues.Select(value => new MText(value).PlainText).ToList()
                : [];
            var plainText = hasColumnBreaks || hasUsableColumnLayout
                ? string.Join("\n", parsedColumnTexts)
                : mtext.PlainText;
            var usedRawTextFallback = false;
            if (string.IsNullOrEmpty(plainText) && !string.IsNullOrEmpty(mtext.Value))
            {
                plainText = DecodeRawMText(DecodeCaretEncoding(mtext.Value), out var formattingWasReduced);
                usedRawTextFallback = true;
                if (formattingWasReduced)
                    AddIssue(context, mtext, mtext, DxfLoadIssueKind.StyleDegraded, "MTEXT formatting could not be fully interpreted; raw text was used.");
            }
            if (string.IsNullOrEmpty(plainText))
                return false;
            if (!usedRawTextFallback)
                plainText = DecodeCaretEncoding(plainText);
            plainText = RemoveNonPrintableCharacters(plainText, preserveLineBreaks: true);

            if (hasColumnBreaks)
            {
                var message = hasColumnLayout
                    ? "MTEXT column positions use the DXF column layout; column wrapping and automatic height flow are approximated."
                    : "MTEXT column breaks were preserved as line breaks because the embedded column layout was unavailable.";
                AddIssue(context, mtext, mtext, DxfLoadIssueKind.StyleDegraded,
                    message);
            }

            if (!usedRawTextFallback && HasUnsupportedMTextFormatting(mtext.Value))
                AddIssue(context, mtext, mtext, DxfLoadIssueKind.StyleDegraded, "Some MTEXT inline formatting is approximated by the viewer.");

            var fontName = GetFontName(mtext.Style);
            var cjkFontName = GetCjkFontName(mtext.Style);
            var linePitch = MeasureMTextLinePitch(mtext.Height, mtext.LineSpacing);
            var textColumns = hasUsableColumnLayout
                ? parsedColumnTexts
                : [plainText];
            // Column layouts wrap to the per-column width, not the overall MTEXT rectangle.
            var wrapWidth = hasUsableColumnLayout
                ? (float)columnLayout!.ColumnWidth
                : (float)mtext.RectangleWidth;
            var linesByColumn = textColumns
                .Select(column => WrapMText(column, fontName, cjkFontName, (float)mtext.Height, wrapWidth))
                .ToList();
            if (hasUsableColumnLayout)
                linesByColumn = DistributeMTextColumnLines(linesByColumn, columnLayout!, mtext.Height, linePitch);

            if (IsVerticalMText(mtext))
            {
                if (!hasColumnBreaks && !hasUsableColumnLayout && HasRichMTextFormatting(mtext.Value))
                    AddIssue(context, mtext, mtext, DxfLoadIssueKind.StyleDegraded, "Inline formatting in vertical MTEXT uses the base text style.");

                // Top-to-bottom MTEXT stacks characters in each paragraph; \P starts a new column.
                var verticalSource = hasUsableColumnLayout
                    ? string.Join("\n", parsedColumnTexts)
                    : plainText;
                var verticalParagraphs = verticalSource
                    .Replace("\r\n", "\n", StringComparison.Ordinal)
                    .Replace('\r', '\n')
                    .Split('\n')
                    .ToList();
                // Top-to-bottom: \P starts a column to the right. LineSpacingFactor scales the
                // column pitch reported by the font (shape-font body, or one em for outlines).
                var lineFactor = mtext.LineSpacing > 0 ? mtext.LineSpacing : 1.0;
                var verticalColumnPitch = FontLoader.GetVerticalColumnSpacing(fontName, (float)mtext.Height) * lineFactor;
                return AddVerticalMText(
                    scene,
                    layer,
                    mtext,
                    verticalParagraphs,
                    verticalColumnPitch,
                    fontName,
                    cjkFontName,
                    GetColor(mtext.Color, mtext.Layer, mtext.Transparency));
            }

            if (!hasColumnBreaks && !hasUsableColumnLayout && HasRichMTextFormatting(mtext.Value))
                return AddRichMText(scene, layer, mtext);

            var widthFactor = mtext.Style?.Width ?? 1.0;
            var anchor = mtext.AttachmentPoint.ToString();
            var orientation = GetMTextPlanarOrientation(mtext);
            var loaded = false;
            var columnPitch = hasUsableColumnLayout ? columnLayout!.ColumnWidth + columnLayout.GutterWidth : 0.0;
            for (var columnIndex = 0; columnIndex < linesByColumn.Count; columnIndex++)
            {
                var lines = linesByColumn[columnIndex];
                if (lines.Count == 0)
                    continue;

                var layoutColumn = hasUsableColumnLayout
                    ? Math.Min(columnIndex, columnLayout!.ColumnCount - 1)
                    : 0;
                if (hasUsableColumnLayout && columnLayout!.ReversedColumnFlow)
                    layoutColumn = columnLayout.ColumnCount - 1 - layoutColumn;

                var lineWidths = lines
                    .Select(line => FontLoader.MeasureWidth(line, fontName, cjkFontName, (float)mtext.Height) * widthFactor)
                    .ToArray();
                var glyphAscent = FontLoader.GetBaselineAscent(
                    string.Concat(lines), fontName, cjkFontName, (float)mtext.Height);
                var lineBoxBottom = glyphAscent - FontLoader.MeasureHeight(
                    string.Concat(lines), fontName, cjkFontName, (float)mtext.Height);
                var verticalOffset = anchor.StartsWith("Top", StringComparison.Ordinal) ? -glyphAscent
                    : anchor.StartsWith("Middle", StringComparison.Ordinal) ? -(
                        glyphAscent + lineBoxBottom - (lines.Count - 1) * linePitch) / 2.0
                    : (lines.Count - 1) * linePitch - lineBoxBottom;

                for (var lineIndex = 0; lineIndex < lines.Count; lineIndex++)
                {
                    // Apply the attachment point to each line so shorter lines remain centered or right-aligned.
                    var horizontalOffset = anchor.EndsWith("Center", StringComparison.Ordinal) ? -lineWidths[lineIndex] / 2.0
                        : anchor.EndsWith("Right", StringComparison.Ordinal) ? -lineWidths[lineIndex]
                        : 0.0;
                    var localX = horizontalOffset + layoutColumn * columnPitch;
                    var localY = verticalOffset - lineIndex * linePitch;
                    var position = GetMTextWorldPosition(mtext, localX, localY, orientation);
                    loaded |= AddTextPath(scene, layer, lines[lineIndex], position, mtext.Height, orientation.Rotation, widthFactor,
                        GetColor(mtext.Color, mtext.Layer, mtext.Transparency), mtext.Style,
                        mirrorY: orientation.MirrorY,
                        normal: GetMTextPathNormal(mtext),
                        styleEntity: mtext);
                }
            }
            return loaded;
        }

        private static MTextColumnLayout? TryReadLegacyMTextColumnLayout(MText mtext)
        {
            if (!mtext.ExtendedData.TryGet("ACAD", out var acadData))
                return null;

            var inColumnInfo = false;
            var inDefinedHeight = false;
            var hasDefinedHeight = false;
            short? pendingInfoCode = null;
            var pendingColumnHeightCount = 0;
            var columnType = 0;
            var columnCount = 0;
            var columnWidth = 0.0;
            var gutterWidth = 0.0;
            var definedHeight = mtext.RectangleHeight;
            var reversedColumnFlow = false;
            var automaticHeight = false;
            var columnHeights = new List<double>();

            foreach (var record in acadData.Records)
            {
                if (record is ExtendedDataString marker)
                {
                    switch (marker.Value)
                    {
                        case "ACAD_MTEXT_COLUMN_INFO_BEGIN":
                            inColumnInfo = true;
                            inDefinedHeight = false;
                            pendingInfoCode = null;
                            pendingColumnHeightCount = 0;
                            break;
                        case "ACAD_MTEXT_COLUMN_INFO_END":
                            inColumnInfo = false;
                            pendingInfoCode = null;
                            pendingColumnHeightCount = 0;
                            break;
                        case "ACAD_MTEXT_DEFINED_HEIGHT_BEGIN":
                            inColumnInfo = false;
                            inDefinedHeight = true;
                            hasDefinedHeight = false;
                            break;
                        case "ACAD_MTEXT_DEFINED_HEIGHT_END":
                            inDefinedHeight = false;
                            hasDefinedHeight = false;
                            break;
                        case "ACAD_MTEXT_COLUMNS_BEGIN":
                        case "ACAD_MTEXT_COLUMNS_END":
                            inColumnInfo = false;
                            inDefinedHeight = false;
                            break;
                    }

                    continue;
                }

                if (inColumnInfo)
                {
                    if (record is ExtendedDataInteger16 integer)
                    {
                        if (pendingInfoCode is null)
                        {
                            pendingInfoCode = integer.Value;
                        }
                        else
                        {
                            var infoCode = pendingInfoCode.Value;
                            pendingInfoCode = null;
                            switch (infoCode)
                            {
                                case 75: columnType = integer.Value; break;
                                case 76: columnCount = integer.Value; break;
                                case 78: reversedColumnFlow = integer.Value != 0; break;
                                case 79: automaticHeight = integer.Value != 0; break;
                                case 50: pendingColumnHeightCount = Math.Max(0, (int)integer.Value); break;
                            }
                        }
                    }
                    else if (record is ExtendedDataReal real)
                    {
                        if (pendingColumnHeightCount > 0)
                        {
                            columnHeights.Add(real.Value);
                            pendingColumnHeightCount--;
                        }
                        else if (pendingInfoCode.HasValue)
                        {
                            switch (pendingInfoCode.Value)
                            {
                                case 48: columnWidth = real.Value; break;
                                case 49: gutterWidth = real.Value; break;
                            }

                            pendingInfoCode = null;
                        }
                    }

                    continue;
                }

                if (inDefinedHeight)
                {
                    if (record is ExtendedDataInteger16 integer)
                        hasDefinedHeight = integer.Value == 46;
                    else if (record is ExtendedDataReal real && hasDefinedHeight)
                    {
                        definedHeight = real.Value;
                        hasDefinedHeight = false;
                    }
                }
            }

            // Older DXF releases store MTEXT columns in ACAD XData; the embedded 101 fields take precedence.
            return columnType != 0 && columnCount > 0 && columnWidth > Epsilon
                ? new MTextColumnLayout(
                    columnCount,
                    columnType,
                    columnWidth,
                    gutterWidth,
                    definedHeight,
                    columnHeights,
                    reversedColumnFlow,
                    automaticHeight)
                : null;
        }

        private static bool IsVerticalMText(MText mtext) =>
            mtext.DrawingDirection == DrawingDirectionType.TopToBottom ||
            mtext.DrawingDirection == DrawingDirectionType.ByStyle && mtext.Style?.Flags.HasFlag(StyleFlags.VerticalText) == true;

        private static (double Rotation, bool MirrorY) GetMTextPlanarOrientation(MText mtext)
        {
            var normal = mtext.Normal;
            if (Math.Abs(normal.X) > Epsilon || Math.Abs(normal.Y) > Epsilon || normal.Z >= 0)
                return (Common.Rad2Deg(mtext.Rotation), false);

            // A -Z normal reverses the OCS frame's handedness in world XY; preserve that reflection with a local Y mirror.
            return (Common.Rad2Deg(mtext.Rotation), true);
        }

        private static bool UsesWorldXYPlane(XYZ normal) =>
            Math.Abs(normal.X) <= Epsilon && Math.Abs(normal.Y) <= Epsilon;

        // MTEXT already encodes its +/-Z mirroring in rotation and MirrorY; tilted normals need the OCS basis too.
        private static XYZ? GetMTextPathNormal(MText mtext) =>
            UsesWorldXYPlane(mtext.Normal) ? null : mtext.Normal;

        private static XYZ GetMTextWorldPosition(
            MText mtext,
            double localX,
            double localY,
            (double Rotation, bool MirrorY) orientation)
        {
            if (orientation.MirrorY)
                localY = -localY;

            // Keep the legacy +/-Z placement convention while mapping tilted planes through their actual normal.
            var normal = UsesWorldXYPlane(mtext.Normal) ? XYZ.AxisZ : mtext.Normal;
            return AddPlanarOffsetToWorld(mtext.InsertPoint, localX, localY, orientation.Rotation, normal);
        }

        private static bool AddVerticalMText(
            SceneGraph scene,
            ViewerLayer layer,
            MText mtext,
            IReadOnlyList<string> paragraphs,
            double columnPitch,
            string fontName,
            string cjkFontName,
            uint color)
        {
            if (paragraphs.Count == 0)
                return false;

            if (FontLoader.UsesShapeFont(fontName))
                return AddVerticalShapeMText(scene, layer, mtext, paragraphs, columnPitch, fontName, cjkFontName, color);

            var widthFactor = mtext.Style?.Width ?? 1.0;
            var anchor = mtext.AttachmentPoint.ToString();
            // Outline fonts have no vertical shape program. Stack one em per character.
            var charPitch = mtext.Height;
            var columns = paragraphs
                .Select(SplitVerticalMTextCharacters)
                .ToArray();
            var glyphAscent = FontLoader.GetBaselineAscent(
                string.Concat(columns.SelectMany(column => column)),
                fontName,
                cjkFontName,
                (float)mtext.Height);
            var blockWidth = Math.Max(0, columns.Length - 1) * columnPitch + mtext.Height;
            var blockHeight = columns.DefaultIfEmpty([])
                .Max(column => Math.Max(0, column.Length - 1) * charPitch) + glyphAscent;
            var horizontalOffset = anchor.EndsWith("Center", StringComparison.Ordinal) ? -blockWidth / 2.0
                : anchor.EndsWith("Right", StringComparison.Ordinal) ? -blockWidth
                : 0.0;
            // Keep glyphs upright; reading order is top-to-bottom, next paragraph to the right.
            var verticalOffset = anchor.StartsWith("Top", StringComparison.Ordinal) ? -glyphAscent
                : anchor.StartsWith("Middle", StringComparison.Ordinal) ? -(blockHeight - glyphAscent) / 2.0
                : blockHeight - glyphAscent;
            var orientation = GetMTextPlanarOrientation(mtext);
            var loaded = false;

            for (var columnIndex = 0; columnIndex < columns.Length; columnIndex++)
            {
                var characters = columns[columnIndex];
                if (characters.Length == 0)
                    continue;

                for (var charIndex = 0; charIndex < characters.Length; charIndex++)
                {
                    if (string.IsNullOrWhiteSpace(characters[charIndex]))
                        continue;

                    var bounds = FontLoader.MeasureBounds(
                        characters[charIndex], fontName, cjkFontName, (float)mtext.Height);
                    // Each upright glyph sits in a Height×Height em cell; center it in that cell.
                    // (Attachment TopLeft/etc. still positions the em-column block via horizontalOffset.)
                    var left = bounds.Left * widthFactor;
                    var right = bounds.Right * widthFactor;
                    var charOffset = mtext.Height / 2.0 - (left + right) / 2.0;
                    var localX = horizontalOffset + columnIndex * columnPitch + charOffset;
                    var localY = verticalOffset - charIndex * charPitch;
                    var position = GetMTextWorldPosition(mtext, localX, localY, orientation);
                    loaded |= AddTextPath(
                        scene,
                        layer,
                        characters[charIndex],
                        position,
                        mtext.Height,
                        orientation.Rotation,
                        widthFactor,
                        color,
                        mtext.Style,
                        mirrorY: orientation.MirrorY,
                        normal: GetMTextPathNormal(mtext),
                        styleEntity: mtext);
                }
            }

            return loaded;
        }

        private static bool AddVerticalShapeMText(
            SceneGraph scene,
            ViewerLayer layer,
            MText mtext,
            IReadOnlyList<string> paragraphs,
            double columnPitch,
            string fontName,
            string cjkFontName,
            uint color)
        {
            var widthFactor = mtext.Style?.Width ?? 1.0;
            var anchor = mtext.AttachmentPoint.ToString();
            var columns = paragraphs
                .Select(SplitVerticalMTextCharacters)
                .ToArray();
            var metrics = columns
                .Select(characters => characters
                    .Select(character => FontLoader.MeasureVerticalGlyph(character, fontName, cjkFontName, (float)mtext.Height))
                    .ToArray())
                .ToArray();
            // Code 14 centers each glyph on the column axis. Shift that axis so the first
            // column's leftmost centerline point sits on the left attachment edge.
            var firstColumn = metrics.FirstOrDefault(column => column.Length > 0);
            var firstOverhang = (firstColumn is { Length: > 0 } ? firstColumn.Min(glyph => glyph.MinX) : 0f) * widthFactor;
            var lastColumn = metrics.LastOrDefault(column => column.Length > 0);
            var lastMaxX = (lastColumn is { Length: > 0 } ? lastColumn.Max(glyph => glyph.MaxX) : 0f) * widthFactor;
            var blockWidth = -firstOverhang + Math.Max(0, metrics.Length - 1) * columnPitch + lastMaxX;
            var lowest = 0.0;
            foreach (var column in metrics)
            {
                var cursorY = 0.0;
                foreach (var glyph in column)
                {
                    lowest = Math.Min(lowest, cursorY + glyph.MinY);
                    cursorY += glyph.AdvanceY;
                }
            }

            var horizontalOffset = anchor.EndsWith("Center", StringComparison.Ordinal) ? -blockWidth / 2.0
                : anchor.EndsWith("Right", StringComparison.Ordinal) ? -blockWidth
                : 0.0;
            // The shape origin is the top center. Top attachment leaves it on the insertion;
            // middle and bottom move the ink block onto the insertion.
            var verticalOffset = anchor.StartsWith("Middle", StringComparison.Ordinal) ? -lowest / 2.0
                : anchor.StartsWith("Bottom", StringComparison.Ordinal) ? -lowest
                : 0.0;
            var orientation = GetMTextPlanarOrientation(mtext);
            var loaded = false;

            for (var columnIndex = 0; columnIndex < columns.Length; columnIndex++)
            {
                var characters = columns[columnIndex];
                if (characters.Length == 0)
                    continue;

                var localX = horizontalOffset - firstOverhang + columnIndex * columnPitch;
                var localY = verticalOffset;
                for (var charIndex = 0; charIndex < characters.Length; charIndex++)
                {
                    var glyph = metrics[columnIndex][charIndex];
                    if (!string.IsNullOrWhiteSpace(characters[charIndex]))
                    {
                        var position = GetMTextWorldPosition(mtext, localX, localY, orientation);
                        loaded |= AddTextPath(
                            scene,
                            layer,
                            characters[charIndex],
                            position,
                            mtext.Height,
                            orientation.Rotation,
                            widthFactor,
                            color,
                            mtext.Style,
                            vertical: true,
                            mirrorY: orientation.MirrorY,
                            normal: GetMTextPathNormal(mtext),
                            styleEntity: mtext);
                    }

                    localY += glyph.AdvanceY;
                }
            }

            return loaded;
        }

        private static string[] SplitVerticalMTextCharacters(string paragraph)
        {
            if (string.IsNullOrEmpty(paragraph))
                return [];

            var characters = new List<string>();
            var elements = StringInfo.GetTextElementEnumerator(paragraph);
            while (elements.MoveNext())
                characters.Add((string)elements.Current!);
            return characters.ToArray();
        }

        private static bool AddRichMText(SceneGraph scene, ViewerLayer layer, MText mtext)
        {
            var baseColor = GetColor(mtext.Color, mtext.Layer, mtext.Transparency);
            var paragraphs = ParseMTextInlineContent(mtext.Value, baseColor, GetFontName(mtext.Style), mtext);
            var cjkFontName = GetCjkFontName(mtext.Style);
            var baseWidthFactor = mtext.Style?.Width ?? 1.0;
            var rectangleWidth = (float)mtext.RectangleWidth;
            var linesByParagraph = paragraphs
                .Select(paragraph => WrapMTextParagraph(paragraph, rectangleWidth, mtext.Height, baseWidthFactor, cjkFontName))
                .ToList();
            var lines = linesByParagraph.SelectMany(paragraphLines => paragraphLines).ToList();
            for (var paragraphIndex = 0; paragraphIndex < linesByParagraph.Count; paragraphIndex++)
            {
                if (linesByParagraph[paragraphIndex].Count > 0)
                    linesByParagraph[paragraphIndex][^1].LastInParagraph = true;
            }

            if (lines.Count == 0)
                return false;

            var defaultLinePitch = MeasureMTextLinePitch(mtext.Height, mtext.LineSpacing);
            var lineAscent = lines.Select(line => line.Runs
                .Where(run => !string.IsNullOrWhiteSpace(run.Text))
                .Select(run => FontLoader.GetBaselineAscent(run.Text, run.FontName, cjkFontName,
                    (float)(mtext.Height * run.HeightScale)))
                .DefaultIfEmpty(0)
                .Max()).ToArray();
            var lineDescent = lines.Select(line => line.Runs
                .Where(run => !string.IsNullOrWhiteSpace(run.Text))
                .Select(run => -FontLoader.GetBaselineDescent(run.Text, run.FontName, cjkFontName,
                    (float)(mtext.Height * run.HeightScale)))
                .DefaultIfEmpty(0)
                .Min()).ToArray();
            var lineHeights = lines.Select(line => line.Runs
                .Where(run => !string.IsNullOrWhiteSpace(run.Text))
                .Select(run => FontLoader.MeasureHeight(run.Text, run.FontName, cjkFontName,
                    (float)(mtext.Height * run.HeightScale)))
                .DefaultIfEmpty(0)
                .Max())
                .ToArray();
            var linePitch = Enumerable.Range(0, Math.Max(0, lines.Count - 1))
                .Select(index => Math.Max(defaultLinePitch, Math.Max(lineHeights[index], lineHeights[index + 1])))
                .ToArray();
            var totalPitch = linePitch.Sum();
            var anchor = mtext.AttachmentPoint.ToString();
            var verticalOffset = anchor.StartsWith("Top", StringComparison.Ordinal) ? -lineAscent[0]
                : anchor.StartsWith("Middle", StringComparison.Ordinal)
                    ? -(lineAscent[0] + lineDescent[^1] - totalPitch) / 2.0
                    : totalPitch - lineDescent[^1];
            var horizontalAnchorOffset = anchor.EndsWith("Center", StringComparison.Ordinal) ? -mtext.RectangleWidth / 2.0
                : anchor.EndsWith("Right", StringComparison.Ordinal) ? -mtext.RectangleWidth
                : 0.0;
            var orientation = GetMTextPlanarOrientation(mtext);
            var loaded = false;

            for (var lineIndex = 0; lineIndex < lines.Count; lineIndex++)
            {
                var line = lines[lineIndex];
                var lineWidth = MeasureMTextLineWidth(line, mtext.Height, baseWidthFactor, cjkFontName);
                var leftIndent = line.LeftIndent * mtext.Height;
                var rightIndent = line.RightIndent * mtext.Height;
                var firstIndent = line.FirstInParagraph ? line.FirstLineIndent * mtext.Height : 0.0;
                var availableWidth = Math.Max(0, mtext.RectangleWidth - leftIndent - rightIndent);
                var paragraphOffset = line.Alignment switch
                {
                    MTextParagraphAlignment.Center => leftIndent + (availableWidth - lineWidth) / 2.0 + firstIndent,
                    MTextParagraphAlignment.Right => mtext.RectangleWidth - rightIndent - lineWidth,
                    _ => leftIndent + firstIndent
                };
                var spaces = line.Runs.Sum(run => run.Text.Count(character => character == ' '));
                var justificationGap = line.Alignment == MTextParagraphAlignment.Justified && !line.LastInParagraph && spaces > 0
                    ? Math.Max(0, availableWidth - lineWidth) / spaces
                    : 0;
                var localY = verticalOffset - linePitch.Take(lineIndex).Sum();
                var localX = horizontalAnchorOffset + paragraphOffset;
                var cursorX = 0.0;

                foreach (var run in line.Runs)
                {
                    foreach (var token in SplitMTextRunIntoWords(run))
                    {
                        var runHeight = mtext.Height * token.HeightScale;
                        var runWidthFactor = baseWidthFactor * token.WidthFactor;
                        var position = GetMTextWorldPosition(mtext, localX + cursorX, localY, orientation);
                        loaded |= AddTextPath(scene, layer, token.Text, position, runHeight, orientation.Rotation, runWidthFactor,
                            token.Color, mtext.Style, token.FontName,
                            mirrorY: orientation.MirrorY,
                            normal: GetMTextPathNormal(mtext));
                        cursorX += MeasureMTextRunAdvanceWidth(token, mtext.Height, baseWidthFactor, cjkFontName);
                        if (justificationGap > 0 && token.Text.All(char.IsWhiteSpace))
                            cursorX += justificationGap;
                    }
                }
            }

            return loaded;
        }

        private static List<MTextLayoutLine> WrapMTextParagraph(
            MTextInlineParagraph paragraph,
            float rectangleWidth,
            double textHeight,
            double baseWidthFactor,
            string cjkFontName)
        {
            var lines = new List<MTextLayoutLine>();
            var currentLine = new MTextLayoutLine(paragraph, firstInParagraph: true);
            lines.Add(currentLine);

            foreach (var run in paragraph.Runs)
            {
                foreach (var token in SplitMTextRunIntoWords(run))
                {
                    var isWhitespace = token.Text.All(char.IsWhiteSpace);
                    var availableWidth = Math.Max(0, rectangleWidth -
                        (currentLine.LeftIndent + (currentLine.FirstInParagraph ? currentLine.FirstLineIndent : 0) + currentLine.RightIndent) * textHeight);
                    var parts = isWhitespace
                        ? [token]
                        : SplitMTextTokenToFit(token, availableWidth, textHeight, baseWidthFactor, cjkFontName);
                    foreach (var part in parts)
                    {
                        var partIsWhitespace = part.Text.All(char.IsWhiteSpace);
                        var partWidth = MeasureMTextRunWidth(part, textHeight, baseWidthFactor, cjkFontName);
                        var currentAdvanceWidth = MeasureMTextLineAdvanceWidth(currentLine, textHeight, baseWidthFactor, cjkFontName);

                        if (!partIsWhitespace && currentLine.Runs.Count > 0 && rectangleWidth > 0 && currentAdvanceWidth + partWidth > availableWidth)
                        {
                            TrimMTextTrailingWhitespace(currentLine.Runs);
                            currentLine = new MTextLayoutLine(paragraph, firstInParagraph: false);
                            lines.Add(currentLine);
                        }

                        AppendMTextRun(currentLine.Runs, part);
                    }
                }
            }

            TrimMTextTrailingWhitespace(currentLine.Runs);
            return lines;
        }

        private static List<MTextInlineRun> SplitMTextTokenToFit(
            MTextInlineRun token,
            double availableWidth,
            double textHeight,
            double baseWidthFactor,
            string cjkFontName)
        {
            if (availableWidth <= 0 || MeasureMTextRunForWrapping(token, textHeight, baseWidthFactor, cjkFontName) <= availableWidth)
                return [token];

            var parts = new List<MTextInlineRun>();
            var current = new StringBuilder();
            var elements = StringInfo.GetTextElementEnumerator(token.Text);
            while (elements.MoveNext())
            {
                var element = (string)elements.Current!;
                var candidate = current + element;
                if (current.Length > 0 && MeasureMTextRunForWrapping(token with { Text = candidate }, textHeight, baseWidthFactor, cjkFontName) > availableWidth)
                {
                    parts.Add(token with { Text = current.ToString() });
                    current.Clear();
                }
                current.Append(element);
            }

            if (current.Length > 0)
                parts.Add(token with { Text = current.ToString() });
            return parts;
        }

        private static IEnumerable<MTextInlineRun> SplitMTextRunIntoWords(MTextInlineRun run)
        {
            var start = 0;
            var whitespace = false;
            for (var index = 0; index < run.Text.Length; index++)
            {
                var currentWhitespace = char.IsWhiteSpace(run.Text[index]);
                if (index > start && currentWhitespace != whitespace)
                {
                    yield return run with { Text = run.Text[start..index] };
                    start = index;
                }
                whitespace = currentWhitespace;
            }

            if (start < run.Text.Length)
                yield return run with { Text = run.Text[start..] };
        }

        private static void TrimMTextTrailingWhitespace(List<MTextInlineRun> runs)
        {
            while (runs.Count > 0 && string.IsNullOrWhiteSpace(runs[^1].Text))
                runs.RemoveAt(runs.Count - 1);

            if (runs.Count == 0)
                return;

            var last = runs[^1];
            var trimmed = last.Text.TrimEnd();
            if (trimmed.Length == 0)
                runs.RemoveAt(runs.Count - 1);
            else if (trimmed.Length != last.Text.Length)
                runs[^1] = last with { Text = trimmed };
        }

        private static double MeasureMTextLineWidth(
            MTextLayoutLine line,
            double textHeight,
            double baseWidthFactor,
            string cjkFontName)
        {
            if (line.Runs.Count == 0)
                return 0;

            var finalRunIndex = line.Runs.Count - 1;
            var precedingAdvance = line.Runs.Take(finalRunIndex)
                .Sum(run => MeasureMTextRunAdvanceWidth(run, textHeight, baseWidthFactor, cjkFontName));
            return precedingAdvance + MeasureMTextRunWidth(line.Runs[finalRunIndex], textHeight, baseWidthFactor, cjkFontName);
        }

        private static double MeasureMTextLineAdvanceWidth(
            MTextLayoutLine line,
            double textHeight,
            double baseWidthFactor,
            string cjkFontName) =>
            line.Runs.Sum(run => MeasureMTextRunAdvanceWidth(run, textHeight, baseWidthFactor, cjkFontName));

        private static double MeasureMTextRunWidth(
            MTextInlineRun run,
            double textHeight,
            double baseWidthFactor,
            string cjkFontName)
        {
            var runHeight = (float)(textHeight * run.HeightScale);
            var width = FontLoader.MeasureWidth(run.Text, run.FontName, cjkFontName, runHeight);
            return width * baseWidthFactor * run.WidthFactor;
        }

        private static double MeasureMTextRunAdvanceWidth(
            MTextInlineRun run,
            double textHeight,
            double baseWidthFactor,
            string cjkFontName)
        {
            var runHeight = (float)(textHeight * run.HeightScale);
            var width = FontLoader.MeasureAdvanceWidth(run.Text, run.FontName, cjkFontName, runHeight);
            return width * baseWidthFactor * run.WidthFactor;
        }

        private static double MeasureMTextRunForWrapping(
            MTextInlineRun run,
            double textHeight,
            double baseWidthFactor,
            string cjkFontName)
        {
            return MeasureMTextRunWidth(run, textHeight, baseWidthFactor, cjkFontName);
        }

        private static List<MTextInlineParagraph> ParseMTextInlineContent(
            string value,
            uint defaultColor,
            string defaultFontName,
            MText mtext)
        {
            var style = new MTextInlineStyle(defaultColor, defaultFontName, 1, 1, MTextParagraphAlignment.Left, 0, 0, 0);
            var stack = new Stack<MTextInlineStyle>();
            var paragraphs = new List<MTextInlineParagraph> { new(style) };
            var index = 0;

            void BeginParagraph()
            {
                paragraphs.Add(new MTextInlineParagraph(style));
            }

            void Append(string text)
            {
                if (string.IsNullOrEmpty(text))
                    return;

                var paragraph = paragraphs[^1];
                paragraph.Alignment = style.Alignment;
                paragraph.FirstLineIndent = style.FirstLineIndent;
                paragraph.LeftIndent = style.LeftIndent;
                paragraph.RightIndent = style.RightIndent;
                AppendMTextRun(paragraph.Runs, new MTextInlineRun(text, style.Color, style.FontName, style.HeightScale, style.WidthFactor));
            }

            while (index < value.Length)
            {
                var current = value[index];
                if (current == '{')
                {
                    stack.Push(style);
                    index++;
                    continue;
                }
                if (current == '}')
                {
                    if (stack.Count > 0)
                        style = stack.Pop();
                    index++;
                    continue;
                }
                if (current == '^' && index + 1 < value.Length && value[index + 1] == 'I')
                {
                    Append(" ");
                    index += 2;
                    continue;
                }
                if (current != '\\' || index + 1 >= value.Length)
                {
                    if (!char.IsControl(current))
                        Append(current.ToString());
                    index++;
                    continue;
                }

                var command = value[index + 1];
                index += 2;
                switch (command)
                {
                    case '\\':
                    case '{':
                    case '}':
                        Append(command.ToString());
                        break;
                    case '~':
                        Append("\u00A0");
                        break;
                    case 'P':
                    case 'N':
                        BeginParagraph();
                        break;
                    case 'C':
                    case 'c':
                        if (TryReadMTextInteger(value, ref index, out var colorValue))
                        {
                            if (command == 'C')
                            {
                                style = style with
                                {
                                    Color = colorValue is 0 or 256
                                        ? defaultColor
                                        : GetColor(new ACadSharp.Color((short)Math.Clamp(colorValue, 1, 255)), mtext.Layer, mtext.Transparency)
                                };
                            }
                            else
                            {
                                var trueColor = ACadSharp.Color.FromTrueColor((uint)colorValue);
                                var rgb = trueColor.GetRgb();
                                style = style with
                                {
                                    Color = PackMTextTrueColor(
                                        System.Drawing.Color.FromArgb(rgb[0], rgb[1], rgb[2]),
                                        GetAlpha(mtext.Layer, mtext.Transparency))
                                };
                            }
                        }
                        ConsumeOptionalMTextTerminator(value, ref index);
                        break;
                    case 'H':
                        if (TryReadMTextNumber(value, ref index, out var heightValue, out var relativeHeight))
                            style = style with { HeightScale = relativeHeight ? style.HeightScale * heightValue : heightValue };
                        ConsumeOptionalMTextTerminator(value, ref index);
                        break;
                    case 'W':
                        if (TryReadMTextNumber(value, ref index, out var widthValue, out var relativeWidth))
                            style = style with { WidthFactor = relativeWidth ? style.WidthFactor * widthValue : widthValue };
                        ConsumeOptionalMTextTerminator(value, ref index);
                        break;
                    case 'A':
                        while (index < value.Length && char.IsDigit(value[index]))
                            index++;
                        ConsumeOptionalMTextTerminator(value, ref index);
                        break;
                    case 'f':
                    case 'F':
                        var fontExpression = ReadMTextExpression(value, ref index);
                        var fontName = fontExpression.Split('|')[0];
                        if (!string.IsNullOrWhiteSpace(fontName))
                            style = style with { FontName = fontName };
                        break;
                    case 'p':
                        style = ApplyMTextParagraphProperties(style, ReadMTextExpression(value, ref index));
                        break;
                    case 'S':
                        Append(FlattenMTextStacking(ReadMTextExpression(value, ref index)));
                        break;
                    case 'L':
                    case 'l':
                    case 'O':
                    case 'o':
                    case 'K':
                    case 'k':
                        break;
                    default:
                        if (TryReadMTextNumber(value, ref index, out _, out _))
                            ConsumeOptionalMTextTerminator(value, ref index);
                        else if (index < value.Length && value[index] != '{' && value[index] != '}')
                            Append(value[index++].ToString());
                        break;
                }
            }

            return paragraphs;
        }

        private static bool HasRichMTextFormatting(string value)
        {
            for (var index = 0; index + 1 < value.Length; index++)
            {
                if (value[index] != '\\')
                    continue;

                if (value[index + 1] is 'C' or 'c' or 'H' or 'W' or 'f' or 'F' or 'p' or 'Q' or 'T')
                    return true;
                index++;
            }

            return false;
        }

        private static void AppendMTextRun(List<MTextInlineRun> runs, MTextInlineRun run)
        {
            if (run.Text.Length == 0)
                return;

            if (runs.Count > 0)
            {
                var previous = runs[^1];
                if (previous.Color == run.Color && previous.FontName == run.FontName &&
                    Math.Abs(previous.HeightScale - run.HeightScale) <= Epsilon &&
                    Math.Abs(previous.WidthFactor - run.WidthFactor) <= Epsilon)
                {
                    runs[^1] = previous with { Text = previous.Text + run.Text };
                    return;
                }
            }

            runs.Add(run);
        }

        private static uint PackMTextTrueColor(System.Drawing.Color color, int alpha) =>
            Common.PackUnorm4x8(color.R, color.G, color.B, alpha);

        private static bool TryReadMTextInteger(string value, ref int index, out int result)
        {
            var start = index;
            while (index < value.Length && char.IsDigit(value[index]))
                index++;
            return int.TryParse(value.AsSpan(start, index - start), NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
        }

        private static bool TryReadMTextNumber(string value, ref int index, out double result, out bool relative)
        {
            var start = index;
            if (index < value.Length && value[index] is '+' or '-')
                index++;
            while (index < value.Length && (char.IsDigit(value[index]) || value[index] == '.'))
                index++;
            relative = index < value.Length && (value[index] is 'x' or 'X');
            if (relative)
                index++;
            return double.TryParse(value.AsSpan(start, index - start - (relative ? 1 : 0)), NumberStyles.Float, CultureInfo.InvariantCulture, out result);
        }

        private static string ReadMTextExpression(string value, ref int index)
        {
            var start = index;
            while (index < value.Length && value[index] != ';' && value[index] != '\\' && value[index] is not ('{' or '}'))
                index++;
            var expression = value[start..index];
            ConsumeOptionalMTextTerminator(value, ref index);
            return expression;
        }

        private static void ConsumeOptionalMTextTerminator(string value, ref int index)
        {
            if (index < value.Length && value[index] == ';')
                index++;
        }

        private static MTextInlineStyle ApplyMTextParagraphProperties(MTextInlineStyle style, string expression)
        {
            var index = 0;
            while (index < expression.Length)
            {
                while (index < expression.Length && (expression[index] == ',' || char.IsWhiteSpace(expression[index])))
                    index++;
                if (index >= expression.Length)
                    break;

                var property = expression[index++];
                if (property == 'x')
                    continue;
                if (property == 'q')
                {
                    if (index < expression.Length)
                    {
                        var alignment = expression[index++];
                        style = style with
                        {
                            Alignment = alignment switch
                            {
                                'c' => MTextParagraphAlignment.Center,
                                'r' => MTextParagraphAlignment.Right,
                                'j' or 'd' => MTextParagraphAlignment.Justified,
                                _ => MTextParagraphAlignment.Left
                            }
                        };
                    }
                    continue;
                }

                var numberStart = index;
                if (index < expression.Length && expression[index] is '+' or '-')
                    index++;
                while (index < expression.Length && (char.IsDigit(expression[index]) || expression[index] == '.'))
                    index++;
                var hasValue = double.TryParse(expression.AsSpan(numberStart, index - numberStart), NumberStyles.Float, CultureInfo.InvariantCulture, out var number);
                var reset = !hasValue && index < expression.Length && expression[index] == '*';
                if (reset)
                    index++;

                if (!hasValue && !reset)
                    continue;

                style = property switch
                {
                    'i' => style with { FirstLineIndent = reset ? 0 : number },
                    'l' => style with { LeftIndent = reset ? 0 : number },
                    'r' => style with { RightIndent = reset ? 0 : number },
                    _ => style
                };
            }

            return style;
        }

        private static string FlattenMTextStacking(string expression)
        {
            var separatorIndex = expression.IndexOfAny(['/', '#', '^']);
            if (separatorIndex < 0)
                return expression.Replace("\\", string.Empty, StringComparison.Ordinal);

            var separator = expression[separatorIndex];
            var numerator = expression[..separatorIndex].Replace("\\", string.Empty, StringComparison.Ordinal);
            var denominator = expression[(separatorIndex + 1)..].Replace("\\", string.Empty, StringComparison.Ordinal).Trim();
            return separator == '^' ? $"{numerator} {denominator}" : $"{numerator}/{denominator}";
        }

        private static List<List<string>> DistributeMTextColumnLines(
            IReadOnlyList<List<string>> sourceColumns,
            MTextColumnLayout layout,
            double textHeight,
            double lineSpacing)
        {
            var columns = Enumerable.Range(0, layout.ColumnCount)
                .Select(_ => new List<string>())
                .ToList();
            var columnIndex = 0;

            for (var sourceColumnIndex = 0; sourceColumnIndex < sourceColumns.Count; sourceColumnIndex++)
            {
                foreach (var line in sourceColumns[sourceColumnIndex])
                {
                    while (columnIndex < layout.ColumnCount - 1 &&
                           columns[columnIndex].Count >= GetMTextColumnLineCapacity(layout, columnIndex, textHeight, lineSpacing))
                    {
                        columnIndex++;
                    }

                    columns[columnIndex].Add(line);
                }

                // \N starts the next column. Once the last physical column is reached,
                // extra breaks stay there, matching linked-column MTEXT in older DXF files.
                if (sourceColumnIndex + 1 < sourceColumns.Count && columnIndex < layout.ColumnCount - 1)
                    columnIndex++;
            }

            return columns;
        }

        private static int GetMTextColumnLineCapacity(
            MTextColumnLayout layout,
            int columnIndex,
            double textHeight,
            double linePitch)
        {
            var columnHeight = layout.ColumnType == 2 && !layout.AutomaticHeight &&
                               columnIndex < layout.ColumnHeights.Count && layout.ColumnHeights[columnIndex] > 0
                ? layout.ColumnHeights[columnIndex]
                : layout.DefinedHeight;
            if (columnHeight <= 0)
                return int.MaxValue;

            return Math.Max(1, (int)Math.Floor((columnHeight + Epsilon) / Math.Max(linePitch, Epsilon)));
        }

        internal static double MeasureMTextLinePitch(double textHeight, double lineSpacingFactor)
        {
            var spacingFactor = lineSpacingFactor > 0 ? lineSpacingFactor : 1.0;
            // MTEXT line pitch is a layout distance; it is independent of the glyph outline height.
            return textHeight * spacingFactor * MTextDefaultLinePitchScale;
        }

        private static float MeasureMTextWrappingWidth(string value, string fontName, string cjkFontName, float height)
        {
            return FontLoader.MeasureWidth(value, fontName, cjkFontName, height);
        }

        private static List<string> WrapMText(string value, string fontName, string cjkFontName, float height, float rectangleWidth)
        {
            var wrapped = new List<string>();
            foreach (var paragraph in value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n'))
            {
                if (rectangleWidth <= 0 || string.IsNullOrEmpty(paragraph))
                {
                    wrapped.Add(paragraph);
                    continue;
                }

                var current = new StringBuilder();
                var pendingWhitespace = new StringBuilder();
                for (var index = 0; index < paragraph.Length;)
                {
                    var isWhitespace = char.IsWhiteSpace(paragraph[index]);
                    var end = index + 1;
                    while (end < paragraph.Length && char.IsWhiteSpace(paragraph[end]) == isWhitespace)
                        end++;
                    var token = paragraph[index..end];

                    if (isWhitespace)
                    {
                        pendingWhitespace.Append(token);
                    }
                    else
                    {
                        var candidateWidth = MeasureMTextWrappingWidth(
                            current.ToString() + pendingWhitespace + token,
                            fontName,
                            cjkFontName,
                            height);
                        // Wrap on word boundaries. An overlong word starts a new line by itself and may
                        // overflow the defined width (AutoCAD does not break Latin words mid-glyph).
                        if ((current.Length > 0 || pendingWhitespace.Length > 0) && candidateWidth > rectangleWidth)
                        {
                            // A separator that caused a wrap belongs to neither visible line. Keep
                            // paragraph-leading spaces on their own line, matching explicit MTEXT breaks.
                            wrapped.Add(current.Length > 0 ? current.ToString() : pendingWhitespace.ToString());
                            current.Clear();
                            pendingWhitespace.Clear();
                        }

                        current.Append(pendingWhitespace);
                        pendingWhitespace.Clear();
                        current.Append(token);
                    }

                    index = end;
                }

                current.Append(pendingWhitespace);
                if (current.Length > 0 || wrapped.Count == 0)
                    wrapped.Add(current.ToString());
            }
            return wrapped;
        }

        private static bool AddTextPath(
            SceneGraph scene,
            ViewerLayer layer,
            string value,
            XYZ position,
            double height,
            double rotation,
            double widthFactor,
            uint color,
            TextStyle? style,
            string? fontNameOverride = null,
            bool mirrorX = false,
            bool mirrorY = false,
            double mirrorOriginX = 0,
            double mirrorOriginY = 0,
            bool vertical = false,
            double obliqueAngle = 0,
            Entity? styleEntity = null,
            XYZ? normal = null,
            bool forceContinuousLineType = false,
            Func<GpuVector3, GpuVector3>? transformPoint = null,
            CadViewer3D.Scene.EntityDrawOrderKey? drawOrderKey = null,
            bool isPlanar2D = false,
            float? lineWidthOverride = null)
        {
            if (string.IsNullOrWhiteSpace(value) || height <= 0)
                return false;

            var geometry = FontLoader.GetFontGeometry(
                value,
                fontNameOverride ?? GetFontName(style),
                GetCjkFontName(style),
                (float)height,
                vertical);
            if (geometry.OutlineTriangles.Length < 6 && geometry.ShapeLineSegments.Length < 4)
                return false;

            var angle = Common.Deg2Rad(rotation);
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);
            var textNormal = normal ?? XYZ.AxisZ;
            // Positive oblique leans +Y toward +X. Width factor scales x first; the shear
            // offset stays in unscaled font space, and y = 0 (the baseline) does not move.
            var obliqueShear = (float)Math.Tan(Common.Deg2Rad(obliqueAngle));
            List<GpuVector3> TransformVertices(float[] vertices)
            {
                var points = new List<GpuVector3>(vertices.Length / 2);
                for (var i = 0; i < vertices.Length; i += 2)
                {
                    var x = vertices[i] * (float)widthFactor;
                    var y = vertices[i + 1];
                    x += y * obliqueShear;
                    // TEXT alignment moves the glyph origin away from the DXF insertion anchor.
                    if (mirrorX)
                        x = (float)(2 * mirrorOriginX - x);
                    if (mirrorY)
                        y = (float)(2 * mirrorOriginY - y);
                    var rotatedX = x * cos - y * sin;
                    var rotatedY = x * sin + y * cos;
                    var offset = TransformOcsOffsetToWorld(rotatedX, rotatedY, textNormal);
                    var mapped = Map(new XYZ(
                        position.X + offset.X,
                        position.Y + offset.Y,
                        position.Z + offset.Z));
                    points.Add(transformPoint?.Invoke(mapped) ?? mapped);
                }

                return points;
            }

            var loaded = false;
            if (geometry.OutlineTriangles.Length >= 6)
            {
                loaded |= AddTriangles(
                    scene,
                    layer,
                    TransformVertices(geometry.OutlineTriangles),
                    new Line(),
                    color,
                    keepFilledInWireframe: true,
                    styleEntity: styleEntity,
                    inheritLayerStyle: styleEntity != null);
            }

            if (geometry.ShapeLineSegments.Length >= 4)
            {
                loaded |= AddTextLineSegments(
                    scene,
                    layer,
                    TransformVertices(geometry.ShapeLineSegments),
                    color,
                    styleEntity,
                    forceContinuousLineType,
                    drawOrderKey,
                    isPlanar2D,
                    lineWidthOverride);
            }

            return loaded;
        }

        private static bool AddTextLineSegments(
            SceneGraph scene,
            ViewerLayer layer,
            IReadOnlyList<GpuVector3> points,
            uint color,
            Entity? styleEntity,
            bool forceContinuousLineType,
            CadViewer3D.Scene.EntityDrawOrderKey? drawOrderKey = null,
            bool isPlanar2D = false,
            float? lineWidthOverride = null)
        {
            if (points.Count < 2)
                return false;

            var mesh = BeginMesh(scene, layer, styleEntity ?? new Line(), PrimitiveType.Lines, color, lineWidthOverride);
            if (forceContinuousLineType)
                mesh.RenderState.AssignedLineType = CadViewer3D.Mathematics.LineType.Continuous;
            mesh.DrawOrderKey = drawOrderKey;
            mesh.IsPlanar2D = isPlanar2D;

            foreach (var point in points)
                scene.Vertices.Add(new ViewerVertex(point));
            mesh.vertexCount = (uint)points.Count;
            return true;
        }

        private static string GetFontName(TextStyle? style)
        {
            const string defaultFontFileName = "simplex.shx";
            var font = string.IsNullOrWhiteSpace(style?.Filename) ? defaultFontFileName : style.Filename;
            if (string.Equals(Path.GetExtension(font), ".shx", StringComparison.OrdinalIgnoreCase))
                return EmbeddedShxFont.FontName;

            var fontFamily = Path.GetFileNameWithoutExtension(font);
            return string.IsNullOrWhiteSpace(fontFamily) ? "Arial" : fontFamily;
        }

        private static string GetCjkFontName(TextStyle? style)
        {
            var bigFont = style?.BigFontFilename;
            if (!string.IsNullOrWhiteSpace(bigFont))
            {
                if (string.Equals(Path.GetExtension(bigFont), ".shx", StringComparison.OrdinalIgnoreCase))
                    return "FangSong";

                var bigFontFamily = Path.GetFileNameWithoutExtension(bigFont);
                if (!string.IsNullOrWhiteSpace(bigFontFamily))
                    return bigFontFamily;
            }

            var font = style?.Filename;
            if (!string.IsNullOrWhiteSpace(font) &&
                !string.Equals(Path.GetExtension(font), ".shx", StringComparison.OrdinalIgnoreCase))
                return Path.GetFileNameWithoutExtension(font);

            return "FangSong";
        }

        private static string DecodeCaretEncoding(string value)
        {
            var decoded = new StringBuilder(value.Length);
            for (var index = 0; index < value.Length; index++)
            {
                var current = value[index];
                if (current != '^' || index + 1 >= value.Length || value[index + 1] == '\n')
                {
                    decoded.Append(current);
                    continue;
                }

                var encodedCharacter = value[++index];
                // Offset from '@' and wrap to preserve DXF's caret mapping for control and punctuation characters.
                decoded.Append((char)((encodedCharacter - 64 + 126) % 126));
            }

            return decoded.ToString();
        }

        private static string RemoveNonPrintableCharacters(string value, bool preserveLineBreaks)
        {
            var cleaned = new StringBuilder(value.Length);
            foreach (var character in value)
            {
                if (character is '\r' or '\n')
                {
                    if (preserveLineBreaks)
                        cleaned.Append(character);
                    continue;
                }

                if (character == '\t')
                {
                    cleaned.Append(' ');
                    continue;
                }

                if (!char.IsControl(character))
                    cleaned.Append(character);
            }

            return cleaned.ToString();
        }

        private static string DecodeRawMText(string value, out bool formattingWasReduced)
        {
            var plainText = new StringBuilder(value.Length);
            formattingWasReduced = false;
            for (var index = 0; index < value.Length; index++)
            {
                var current = value[index];
                if (current == '\\' && index + 1 < value.Length)
                {
                    var next = value[index + 1];
                    if (next == '\\')
                    {
                        plainText.Append('\\');
                        index++;
                        continue;
                    }

                    if (next is 'P' or 'p')
                    {
                        plainText.Append('\n');
                        index++;
                        continue;
                    }

                    if (next == ':')
                    {
                        plainText.Append("\\:");
                        index++;
                        continue;
                    }

                    formattingWasReduced = true;
                    plainText.Append(next);
                    index++;
                    continue;
                }

                if (current is '{' or '}')
                    formattingWasReduced = true;
                else
                    plainText.Append(current);
            }

            return plainText.ToString();
        }

        private static List<string> SplitMTextColumns(string value, out bool foundColumnBreak)
        {
            var columns = new List<string>();
            var currentColumn = new StringBuilder(value.Length);
            foundColumnBreak = false;
            for (var index = 0; index < value.Length; index++)
            {
                if (value[index] != '\\' || index + 1 >= value.Length)
                {
                    currentColumn.Append(value[index]);
                    continue;
                }

                var next = value[index + 1];
                if (next == '\\')
                {
                    currentColumn.Append("\\\\");
                    index++;
                }
                else if (next == 'N')
                {
                    columns.Add(currentColumn.ToString());
                    currentColumn.Clear();
                    foundColumnBreak = true;
                    index++;
                }
                else
                {
                    currentColumn.Append(value[index]);
                }
            }

            columns.Add(currentColumn.ToString());
            return columns;
        }

        private static bool HasUnsupportedMTextFormatting(string value)
        {
            for (var index = 0; index < value.Length; index++)
            {
                if (value[index] == '^' && index + 1 < value.Length)
                {
                    // Caret escapes may consume a backslash that is not an MTEXT formatting command.
                    index++;
                    continue;
                }

                if (value[index] is '{' or '}')
                    return true;

                if (value[index] != '\\' || index + 1 >= value.Length)
                    continue;

                var next = value[index + 1];
                if (next is '\\' or 'P' or 'p' or 'N' or ':')
                {
                    index++;
                    continue;
                }

                return true;
            }

            return false;
        }


        private static bool AddEntity(SceneGraph scene, Leader leader, LoadContext context)
        {
            var layer = GetLayer(scene, leader.Layer?.Name);
            var points = leader.Vertices.Select(Map).ToList();
            var color = GetColor(leader.Color, leader.Layer, leader.Transparency);
            var loaded = AddLineStrip(scene, layer, points, leader, false, color);
            if (loaded && leader.ArrowHeadEnabled && points.Count >= 2)
            {
                var tip = points[0];
                var basePoint = points[1];
                var direction = tip - basePoint;
                if (direction.LengthSquared > 1e-12f)
                {
                    direction.Normalize();
                    var side = GpuVector3.Cross(direction, Map(leader.Normal));
                    if (side.LengthSquared < 1e-12f)
                        side = GpuVector3.UnitY;
                    side.Normalize();
                    var size = (float)(leader.Style?.ArrowSize ?? 1.0);
                    if (size > 1e-6f)
                        AddTriangles(scene, layer, [tip, tip - direction * size + side * size * 0.4f, tip - direction * size - side * size * 0.4f], leader, color, context: context);
                }
            }
            if (leader.AssociatedAnnotation != null)
                loaded |= AddEntity(scene, leader.AssociatedAnnotation, leader, context);
            return loaded;
        }

        private static bool AddEntity(SceneGraph scene, MultiLeader multiLeader, LoadContext context)
        {
            var layer = GetLayer(scene, multiLeader.Layer?.Name);
            var data = multiLeader.ContextData;
            var color = GetColor(multiLeader.LineColor.IsByBlock ? multiLeader.Color : multiLeader.LineColor,
                multiLeader.Layer, multiLeader.Transparency);
            var arrowhead = multiLeader.Arrowhead ?? multiLeader.Style?.Arrowhead;
            var drawsDefaultFilledArrowhead = arrowhead == null ||
                string.Equals(arrowhead.Name, "_CLOSED_FILLED", StringComparison.OrdinalIgnoreCase);
            var hasCustomArrowhead = arrowhead != null && !drawsDefaultFilledArrowhead;
            if (hasCustomArrowhead)
                AddIssue(context, multiLeader, multiLeader, DxfLoadIssueKind.StyleDegraded,
                    "Custom MULTILEADER arrowhead blocks are not rendered.");
            var loaded = false;
            foreach (var root in data.LeaderRoots)
            {
                foreach (var leaderLine in root.Lines)
                {
                    var points = leaderLine.Points.Select(Map).ToList();
                    if (points.Count == 0)
                        continue;

                    var connection = Map(root.ConnectionPoint);
                    if ((points[^1] - connection).LengthSquared > 1e-12f)
                        points.Add(connection);

                    // DXF stores the MLeader dogleg direction and length on the leader root, separately from its line points.
                    if (root.LandingDistance > 1e-9 && root.Direction.GetLength() > 1e-9)
                    {
                        var doglegEnd = Map(root.ConnectionPoint + root.Direction * root.LandingDistance);
                        if ((points[^1] - doglegEnd).LengthSquared > 1e-12f)
                            points.Add(doglegEnd);
                    }

                    var lineLoaded = AddLineStrip(scene, layer, points, multiLeader, false, color);
                    loaded |= lineLoaded;
                    if (lineLoaded && !hasCustomArrowhead && points.Count >= 2)
                    {
                        var tip = points[0];
                        var basePoint = points[1];
                        var direction = tip - basePoint;
                        if (direction.LengthSquared > 1e-12f)
                        {
                            direction.Normalize();
                            var side = GpuVector3.Cross(direction, Map(data.TextNormal));
                            if (side.LengthSquared < 1e-12f)
                                side = GpuVector3.UnitY;
                            side.Normalize();
                            var size = (float)(leaderLine.ArrowheadSize > 0 ? leaderLine.ArrowheadSize : data.ArrowheadSize);
                            loaded |= AddTriangles(
                                scene,
                                layer,
                                [tip, tip - direction * size + side * size * 0.4f, tip - direction * size - side * size * 0.4f],
                                multiLeader,
                                color,
                                context: context);
                        }
                    }
                }
            }

            if (multiLeader.ContentType == LeaderContentType.MText && !string.IsNullOrWhiteSpace(data.TextLabel))
            {
                var radians = data.TextRotation;
                var textColor = multiLeader.PropertyOverrideFlags.HasFlag(MultiLeaderPropertyOverrideFlags.TextColor)
                    ? data.TextColor
                    : multiLeader.Style?.TextColor ?? multiLeader.TextColor;
                if (textColor.IsByBlock)
                    textColor = multiLeader.Color;

                var annotation = new MText(data.TextLabel)
                {
                    InsertPoint = data.TextLocation,
                    AlignmentPoint = new XYZ(Math.Cos(radians), Math.Sin(radians), 0),
                    Height = data.TextHeight > 0 ? data.TextHeight : multiLeader.Style?.TextHeight ?? 1,
                    RectangleWidth = data.BoundaryWidth,
                    AttachmentPoint = data.TextAttachmentPoint switch
                    {
                        TextAttachmentPointType.Center => AttachmentPointType.MiddleCenter,
                        TextAttachmentPointType.Right => AttachmentPointType.MiddleRight,
                        _ => AttachmentPointType.MiddleLeft
                    },
                    Normal = data.TextNormal.X * data.TextNormal.X + data.TextNormal.Y * data.TextNormal.Y + data.TextNormal.Z * data.TextNormal.Z > Epsilon
                        ? data.TextNormal
                        : XYZ.AxisZ,
                    Style = data.TextStyle ?? multiLeader.TextStyle,
                    Color = textColor,
                    Layer = multiLeader.Layer,
                    Transparency = multiLeader.Transparency
                };
                // Embedded MTEXT belongs to this entity; the outer conversion assigns its pick ranges once.
                loaded |= AddEntity(scene, annotation, context);
            }

            return loaded;
        }

        private static bool AddEntity(SceneGraph scene, Tolerance tolerance)
        {
            var value = RemoveNonPrintableCharacters(DecodeCaretEncoding(tolerance.Text), preserveLineBreaks: false);
            var direction = tolerance.Direction;
            var rotation = Math.Abs(direction.X) > Epsilon || Math.Abs(direction.Y) > Epsilon
                ? Math.Atan2(direction.Y, direction.X) * 180.0 / Math.PI
                : 0.0;
            return AddTextPath(
                scene,
                GetLayer(scene, tolerance.Layer?.Name),
                value,
                tolerance.InsertionPoint,
                tolerance.Style?.TextHeight ?? 1.0,
                rotation,
                1.0,
                GetColor(tolerance.Color, tolerance.Layer, tolerance.Transparency),
                tolerance.Style?.Style ?? TextStyle.Default,
                normal: tolerance.Normal,
                styleEntity: tolerance);
        }

        private static bool AddEntity(SceneGraph scene, Dimension dimension, LoadContext context)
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

                    var dimensionChild = child;
                    if (child.Color.IsByBlock)
                    {
                        // Anonymous dimension blocks store their generated geometry as BYBLOCK.
                        // Resolve it against the owning DIMENSION before rendering, without mutating
                        // the document's shared block entities.
                        dimensionChild = (Entity)child.Clone();
                        dimensionChild.Color = dimension.GetActiveColor();
                    }

                    loaded |= AddEntity(scene, dimensionChild, dimension, context);
                }
                return loaded;
            }

            var text = string.IsNullOrWhiteSpace(dimension.Text)
                ? dimension.Measurement.ToString("G", System.Globalization.CultureInfo.InvariantCulture)
                : dimension.Text;
            text = RemoveNonPrintableCharacters(DecodeCaretEncoding(text), preserveLineBreaks: false);
            AddIssue(context, dimension, dimension, DxfLoadIssueKind.StyleDegraded, "Dimension block was unavailable; only dimension text was rendered.");
            return AddTextPath(
                scene,
                GetLayer(scene, dimension.Layer?.Name),
                text,
                DxfGeometryTransform.OcsToWorld(dimension.TextMiddlePoint, dimension.Normal),
                dimension.Style?.TextHeight > 0 ? dimension.Style.TextHeight : 1,
                Common.Rad2Deg(dimension.TextRotation),
                1.0,
                GetColor(dimension.Color, dimension.Layer, dimension.Transparency),
                dimension.Style?.Style ?? TextStyle.Default,
                normal: dimension.Normal,
                styleEntity: dimension);
        }


        private static bool AddEntity(SceneGraph scene, Shape shape, LoadContext context)
        {
            var shapeFile = shape.ShapeStyle?.Filename;
            if (string.IsNullOrWhiteSpace(shapeFile) || !File.Exists(ResolvePath(context.BaseDirectory, shapeFile)))
                AddIssue(context, shape, shape, DxfLoadIssueKind.MissingExternalResource, $"SHX shape file '{shapeFile}' is unavailable; SHAPE geometry was omitted.");
            else
                AddIssue(context, shape, shape, DxfLoadIssueKind.StyleDegraded, "SHX shape geometry is not supported; SHAPE geometry was omitted.");
            return false;
        }


    }
}
