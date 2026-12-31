// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Globalization;
using System.Text;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Tables;
using ACadSharp.Text;
using ACadSharp.XData;
using CSMath;
using SceneGraph = CadViewer3D.Scene.Scene;
using ViewerLayer = CadViewer3D.Scene.Layer;
using CadViewer3D.Mathematics;
using CadViewer3D;

namespace CadViewer3D.Load
{

    internal sealed class MTextEntityConverter : IEntityConverter
    {
        private const double MTextDefaultLinePitchScale = 5.0 / 3.0;

        public EntityConversionStatus TryConvert(SceneGraph scene, Entity entity, Entity sourceEntity, LoadContext context) =>
            entity is MText mtext
                ? (ConvertMText(scene, mtext, context) ? EntityConversionStatus.Converted : EntityConversionStatus.NoGeometry)
                : EntityConversionStatus.NotHandled;

        internal static double MeasureMTextLinePitch(double textHeight, double lineSpacingFactor)
        {
            var spacingFactor = lineSpacingFactor > 0 ? lineSpacingFactor : 1.0;
            return textHeight * spacingFactor * MTextDefaultLinePitchScale;
        }

        internal static MTextLinkedColumnIndex BuildLinkedColumnIndex(IEnumerable<Entity?> entities)
        {
            Dictionary<ulong, MText>? mtextsByHandle = null;
            List<(MText Primary, List<ulong> ChildHandles)>? links = null;

            foreach (var entity in entities)
            {
                if (entity is not MText mtext || mtext.Handle == 0)
                    continue;

                var childHandles = TryReadLegacyLinkedColumnHandles(mtext);
                if (childHandles is { Count: > 0 })
                {
                    links ??= [];
                    links.Add((mtext, childHandles));
                }

                mtextsByHandle ??= [];
                mtextsByHandle.TryAdd(mtext.Handle, mtext);
            }

            if (links == null || mtextsByHandle == null)
                return MTextLinkedColumnIndex.Empty;

            var mergedByPrimary = new Dictionary<ulong, string>();
            var claimedChildren = new HashSet<ulong>();

            foreach (var (primary, childHandles) in links)
            {
                if (claimedChildren.Contains(primary.Handle))
                    continue;

                var seenForPrimary = new HashSet<ulong> { primary.Handle };
                var builder = new StringBuilder(primary.Value ?? string.Empty);
                var mergedAny = false;

                foreach (var childHandle in childHandles)
                {
                    if (childHandle == 0 ||
                        !seenForPrimary.Add(childHandle) ||
                        claimedChildren.Contains(childHandle) ||
                        !mtextsByHandle.TryGetValue(childHandle, out var childMText))
                    {
                        continue;
                    }

                    builder.Append(childMText.Value);
                    claimedChildren.Add(childHandle);
                    mergedAny = true;
                }

                if (mergedAny)
                    mergedByPrimary[primary.Handle] = builder.ToString();
            }

            return mergedByPrimary.Count == 0
                ? MTextLinkedColumnIndex.Empty
                : new MTextLinkedColumnIndex(mergedByPrimary, claimedChildren);
        }

        private static List<ulong>? TryReadLegacyLinkedColumnHandles(MText mtext)
        {
            if (!mtext.ExtendedData.TryGet("ACAD", out var acadData))
                return null;

            var inColumns = false;
            List<ulong>? handles = null;
            foreach (var record in acadData.Records)
            {
                if (record is ExtendedDataString marker)
                {
                    if (marker.Value == "ACAD_MTEXT_COLUMNS_BEGIN")
                        inColumns = true;
                    else if (marker.Value == "ACAD_MTEXT_COLUMNS_END")
                        inColumns = false;
                    continue;
                }

                if (inColumns && record is ExtendedDataHandle handleRef && handleRef.Value != 0)
                {
                    handles ??= [];
                    handles.Add(handleRef.Value);
                }
            }

            return handles;
        }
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

        private enum MTextInlineVerticalAlignment
        {
            Baseline,
            Center,
            Top
        }

        private sealed record MTextStack(string Top, string Bottom, char Separator);

        private readonly record struct MTextTabStop(double Position, char Alignment);

        private readonly record struct MTextStackLayout(
            double Width,
            double TopX,
            double TopY,
            double BottomX,
            double BottomY,
            double BarStartX,
            double BarStartY,
            double BarEndX,
            double BarEndY,
            bool HasBar);

        private sealed record MTextInlineStyle(
            uint Color,
            string FontName,
            string CjkFontName,
            double HeightScale,
            double WidthFactor,
            MTextInlineVerticalAlignment VerticalAlignment,
            MTextParagraphAlignment Alignment,
            double FirstLineIndent,
            double LeftIndent,
            double RightIndent,
            System.Drawing.FontStyle FontStyle,
            double ObliqueAngle,
            double Tracking,
            bool Underline,
            bool Overline,
            bool Strikethrough,
            IReadOnlyList<MTextTabStop> TabStops,
            bool HasColorOverride = false);

        private sealed record MTextInlineRun(
            string Text,
            uint Color,
            string FontName,
            string CjkFontName,
            double HeightScale,
            double WidthFactor,
            MTextInlineVerticalAlignment VerticalAlignment,
            System.Drawing.FontStyle FontStyle = System.Drawing.FontStyle.Regular,
            double ObliqueAngle = 0,
            double Tracking = 1,
            bool Underline = false,
            bool Overline = false,
            bool Strikethrough = false,
            MTextStack? Stack = null,
            bool IsTab = false,
            bool HasColorOverride = false);

        private readonly record struct MTextLineMetrics(
            float Top,
            float Bottom,
            float Height,
            float[]? RunVerticalOffsets,
            float StackReferenceTop);

        private sealed class MTextInlineParagraph(MTextInlineStyle style)
        {
            internal List<MTextInlineRun> Runs { get; } = [];
            internal MTextParagraphAlignment Alignment { get; set; } = style.Alignment;
            internal double FirstLineIndent { get; set; } = style.FirstLineIndent;
            internal double LeftIndent { get; set; } = style.LeftIndent;
            internal double RightIndent { get; set; } = style.RightIndent;
            internal IReadOnlyList<MTextTabStop> TabStops { get; set; } = style.TabStops;
        }

        private sealed class MTextLayoutLine(MTextInlineParagraph paragraph, bool firstInParagraph)
        {
            internal List<MTextInlineRun> Runs { get; } = [];
            internal MTextParagraphAlignment Alignment { get; } = paragraph.Alignment;
            internal double FirstLineIndent { get; } = paragraph.FirstLineIndent;
            internal double LeftIndent { get; } = paragraph.LeftIndent;
            internal double RightIndent { get; } = paragraph.RightIndent;
            internal IReadOnlyList<MTextTabStop> TabStops { get; } = paragraph.TabStops;
            internal bool FirstInParagraph { get; } = firstInParagraph;
            internal bool LastInParagraph { get; set; }
        }
        internal static bool ConvertMText(SceneGraph scene, MText mtext, LoadContext context)
        {
            if (mtext.Handle != 0 && context.MTextLinkedColumns.IsLinkedChild(mtext.Handle))
                return true;

            var sourceValue = mtext.Handle != 0 && context.MTextLinkedColumns.TryGetMergedValue(mtext.Handle, out var mergedValue)
                ? mergedValue
                : mtext.Value;
            var layer = GeometryWriter.GetLayer(scene, mtext.Layer?.Name);
            var plainTextSource = StripMTextVerticalAlignment(sourceValue, out var hasMalformedAlignment);
            var unicodeDecodedSource = DecodeMTextUnicodeEscapes(plainTextSource);
            var columnValues = SplitMTextColumns(unicodeDecodedSource, out var hasColumnBreaks);
            var sourceColumnData = mtext.ColumnData;
            var columnLayout = sourceColumnData.ColumnType != ColumnType.NoColumns && sourceColumnData.ColumnCount > 0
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
            var hasUsableColumnLayout = columnLayout is { ColumnCount: > 0, ColumnWidth: > 1e-8 };
            var usesColumnText = hasColumnBreaks || hasUsableColumnLayout;
            var isVertical = IsVerticalMText(mtext);
            var parsedColumnTexts = usesColumnText
                ? columnValues.Select(value => new MText(value).PlainText).ToList()
                : [];
            var plainText = usesColumnText
                ? string.Join("\n", parsedColumnTexts)
                : TextProcessor.Parse(unicodeDecodedSource, out _);
            var usedRawTextFallback = false;
            if (string.IsNullOrEmpty(plainText) && !string.IsNullOrEmpty(unicodeDecodedSource))
            {
                plainText = DecodeRawMText(TextEncoding.DecodeCaretEncoding(unicodeDecodedSource), out var formattingWasReduced);
                usedRawTextFallback = !string.IsNullOrEmpty(plainText);
                if (usedRawTextFallback && formattingWasReduced)
                    GeometryWriter.AddIssue(context, mtext, mtext, DxfLoadIssueKind.StyleDegraded, "MTEXT formatting could not be fully interpreted; raw text was used.");
            }
            if (!usedRawTextFallback)
                plainText = TextEncoding.DecodeCaretEncoding(plainText);
            plainText = TextEncoding.RemoveNonPrintableCharacters(plainText, preserveLineBreaks: true);

            if (hasColumnBreaks && !hasUsableColumnLayout && plainText.Length > 0)
            {
                GeometryWriter.AddIssue(context, mtext, mtext, DxfLoadIssueKind.StyleDegraded,
                    "MTEXT column breaks were preserved as line breaks because the embedded column layout was unavailable.");
            }

            if (hasMalformedAlignment || (!usedRawTextFallback && plainText.Length > 0 &&
                HasUnsupportedMTextFormatting(sourceValue, !isVertical)))
                GeometryWriter.AddIssue(context, mtext, mtext, DxfLoadIssueKind.StyleDegraded, "Some MTEXT inline formatting is approximated by the viewer.");
            if (plainText.Length == 0)
                return false;

            var fonts = context.Fonts;
            var fontName = fonts.GetFontName(mtext.Style);
            var cjkFontName = fonts.GetCjkFontName(mtext.Style);
            var baseFontStyle = fonts.GetFontStyle(mtext.Style);
            var baseObliqueAngle = GetStyleObliqueDegrees(mtext.Style);
            var widthFactor = mtext.Style?.Width > 1e-8 ? mtext.Style.Width : 1.0;
            var linePitch = MeasureMTextLinePitch(mtext.Height, mtext.LineSpacing);
            var textColumns = hasUsableColumnLayout
                ? parsedColumnTexts
                : [plainText];
            // Column layouts wrap to the per-column width, not the overall MTEXT rectangle.
            var wrapWidth = hasUsableColumnLayout
                ? (float)columnLayout!.ColumnWidth
                : (float)mtext.RectangleWidth;
            var linesByColumn = textColumns
                .Select(column => WrapMText(column, fontName, cjkFontName, (float)mtext.Height, wrapWidth, fonts, widthFactor, baseFontStyle))
                .ToList();
            if (hasUsableColumnLayout)
                linesByColumn = DistributeMTextColumnLines(linesByColumn, columnLayout!, mtext.Height, linePitch);

            if (isVertical)
            {
                if (!usesColumnText && HasRichMTextFormatting(sourceValue))
                    GeometryWriter.AddIssue(context, mtext, mtext, DxfLoadIssueKind.StyleDegraded, "Inline formatting in vertical MTEXT uses the base text style.");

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
                var verticalColumnPitch = FontLoader.GetVerticalColumnSpacing(fontName, (float)mtext.Height, fonts) * lineFactor;
                return AddVerticalMText(
                    scene,
                    layer,
                    mtext,
                    verticalParagraphs,
                    verticalColumnPitch,
                    fontName,
                    cjkFontName,
                    StyleResolver.GetEntityColor(mtext),
                    fonts,
                    context);
            }

            if (HasRichMTextFormatting(sourceValue))
                return AddRichMText(scene, layer, mtext, sourceValue, hasUsableColumnLayout ? columnLayout : null, fonts, context);

            var anchor = mtext.AttachmentPoint.ToString();
            var orientation = GetMTextPlanarOrientation(mtext);
            var loaded = false;
            var columnPitch = hasUsableColumnLayout ? columnLayout!.ColumnWidth + columnLayout.GutterWidth : 0.0;
            var hasBackgroundMask = mtext.BackgroundFillFlags != BackgroundFillFlags.None;
            var maskMinX = double.PositiveInfinity;
            var maskMaxX = double.NegativeInfinity;
            var maskMinY = double.PositiveInfinity;
            var maskMaxY = double.NegativeInfinity;
            var placements = new List<(string Text, double LocalX, double LocalY)>();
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
                    .Select(line => FontLoader.MeasureWidth(ToMeasurableMText(line), fontName, cjkFontName, (float)mtext.Height, fonts, baseFontStyle) * widthFactor)
                    .ToArray();
                var maxLineWidth = lineWidths.Length > 0 ? lineWidths.Max() : 0.0;
                var effectiveBoxWidth = hasUsableColumnLayout
                    ? columnLayout!.ColumnWidth
                    : (mtext.RectangleWidth > 1e-8 ? mtext.RectangleWidth : maxLineWidth);
                var boxLeft = (anchor.EndsWith("Center", StringComparison.Ordinal) ? -effectiveBoxWidth / 2.0
                    : anchor.EndsWith("Right", StringComparison.Ordinal) ? -effectiveBoxWidth
                    : 0.0) + layoutColumn * columnPitch;
                var boxRight = boxLeft + effectiveBoxWidth;
                var (glyphAscent, glyphDescent) = FontLoader.MeasureLineMetrics(
                    string.Concat(lines), fontName, cjkFontName, (float)mtext.Height, fonts, baseFontStyle);
                var lineBoxBottom = -glyphDescent;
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
                    placements.Add((ToMeasurableMText(lines[lineIndex]), localX, localY));
                    if (hasBackgroundMask)
                    {
                        maskMinX = Math.Min(maskMinX, Math.Min(boxLeft, localX));
                        maskMaxX = Math.Max(maskMaxX, Math.Max(boxRight, localX + lineWidths[lineIndex]));
                        maskMinY = Math.Min(maskMinY, localY + lineBoxBottom);
                        maskMaxY = Math.Max(maskMaxY, localY + glyphAscent);
                    }
                }
            }

            if (hasBackgroundMask && maskMaxX > maskMinX + 1e-8 && maskMaxY > maskMinY + 1e-8)
                loaded |= AddMTextBackgroundMask(scene, layer, mtext, maskMinX, maskMaxX, maskMinY, maskMaxY, orientation, context);

            foreach (var (text, localX, localY) in placements)
            {
                var position = GetMTextWorldPosition(mtext, localX, localY, orientation);
                loaded |= TextPathGeometry.AddTextPath(scene, layer, text, position, mtext.Height, orientation.Rotation, widthFactor,
                    StyleResolver.GetEntityColor(mtext), mtext.Style, fonts,
                    mirrorY: orientation.MirrorY,
                    obliqueAngle: baseObliqueAngle,
                    normal: GetMTextPathNormal(mtext),
                    styleEntity: mtext,
                    fontStyle: baseFontStyle);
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
            return columnType != 0 && columnCount > 0 && columnWidth > 1e-8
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

        private static double GetStyleObliqueDegrees(TextStyle? style)
        {
            var radians = style?.ObliqueAngle ?? 0.0;
            if (!double.IsFinite(radians))
                return 0.0;
            if (radians > Math.PI)
                radians -= 2.0 * Math.PI;
            return Math.Clamp(Common.Rad2Deg(radians), -85.0, 85.0);
        }

        private static bool IsVerticalMText(MText mtext) =>
            mtext.DrawingDirection == DrawingDirectionType.TopToBottom ||
            mtext.DrawingDirection == DrawingDirectionType.ByStyle && mtext.Style?.Flags.HasFlag(StyleFlags.VerticalText) == true;

        private static (double Rotation, bool MirrorY) GetMTextPlanarOrientation(MText mtext)
        {
            var normal = mtext.Normal;
            if (UsesWorldXYPlane(normal))
            {
                // A -Z normal reverses the OCS frame's handedness in world XY; preserve that reflection with a local Y mirror.
                return (Common.Rad2Deg(mtext.Rotation), normal.Z < 0);
            }

            // For tilted planes, DXF group 11/21/31 (AlignmentPoint) is the WCS X-axis direction.
            // Project it into the MTEXT's OCS plane rather than using WCS XY arctangent.
            var ocsDirection = DxfGeometryTransform.WorldToOcs(mtext.AlignmentPoint, normal);
            var lengthSquared = ocsDirection.X * ocsDirection.X + ocsDirection.Y * ocsDirection.Y;
            var rotation = lengthSquared > 1e-16
                ? Math.Atan2(ocsDirection.Y, ocsDirection.X) * 180.0 / Math.PI
                : 0.0;
            return (rotation, false);
        }

        private static bool AddMTextBackgroundMask(
            SceneGraph scene,
            ViewerLayer layer,
            MText mtext,
            double minX,
            double maxX,
            double minY,
            double maxY,
            (double Rotation, bool MirrorY) orientation,
            LoadContext context)
        {
            var flags = mtext.BackgroundFillFlags;
            if (flags == BackgroundFillFlags.None || maxX <= minX + 1e-8 || maxY <= minY + 1e-8)
                return false;

            // DXF group 45: Border offset factor in [1.0, 5.0]; margin = (factor - 1.0) * textHeight.
            var borderFactor = double.IsFinite(mtext.BackgroundScale) && mtext.BackgroundScale >= 1.0
                ? Math.Min(mtext.BackgroundScale, 5.0)
                : 1.5;
            var margin = (borderFactor - 1.0) * Math.Max(mtext.Height, 0.0);
            var p0 = DxfCoordinateMap.Map(GetMTextWorldPosition(mtext, minX - margin, minY - margin, orientation));
            var p1 = DxfCoordinateMap.Map(GetMTextWorldPosition(mtext, maxX + margin, minY - margin, orientation));
            var p2 = DxfCoordinateMap.Map(GetMTextWorldPosition(mtext, maxX + margin, maxY + margin, orientation));
            var p3 = DxfCoordinateMap.Map(GetMTextWorldPosition(mtext, minX - margin, maxY + margin, orientation));

            var loaded = false;
            var useWindowColor = flags.HasFlag(BackgroundFillFlags.UseDrawingWindowColor);
            var useFillColor = flags.HasFlag(BackgroundFillFlags.UseBackgroundFillColor);
            if (useWindowColor || useFillColor)
            {
                var fillColor = useWindowColor
                    ? CadViewer3D.Render.ViewportBackground.DefaultPackedColor
                    : StyleResolver.GetColor(mtext.BackgroundColor, mtext.Layer, mtext.BackgroundTransparency);
                loaded |= GeometryWriter.AddTriangles(
                    scene,
                    layer,
                    [p0, p1, p2, p0, p2, p3],
                    mtext,
                    fillColor,
                    keepFilledInWireframe: !useWindowColor,
                    generateMeshEdges: false,
                    styleEntity: mtext,
                    context: context,
                    isWipeout: useWindowColor);
            }

            if (flags.HasFlag(BackgroundFillFlags.TextFrame))
            {
                loaded |= GeometryWriter.AddLineSegments(
                    scene,
                    layer,
                    [p0, p1, p1, p2, p2, p3, p3, p0],
                    mtext,
                    CadViewer3D.Scene.GeometryRenderRole.AnnotationLine,
                    StyleResolver.GetEntityColor(mtext));
            }

            return loaded;
        }

        private static bool IsBreakableMTextWhitespace(char character) =>
            char.IsWhiteSpace(character) && character != '\u00A0';

        private static string ToMeasurableMText(string text) =>
            text.Contains('\u00A0') ? text.Replace('\u00A0', ' ') : text;

        private static bool UsesWorldXYPlane(XYZ normal) =>
            Math.Abs(normal.X) <= 1e-8 && Math.Abs(normal.Y) <= 1e-8;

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
            return DxfCoordinateMap.AddPlanarOffsetToWorld(mtext.InsertPoint, localX, localY, orientation.Rotation, normal);
        }

        private static bool AddVerticalMText(
            SceneGraph scene,
            ViewerLayer layer,
            MText mtext,
            IReadOnlyList<string> paragraphs,
            double columnPitch,
            string fontName,
            string cjkFontName,
            uint color,
            FontCatalog fonts,
            LoadContext context)
        {
            if (paragraphs.Count == 0)
                return false;

            if (FontLoader.UsesShapeFont(fontName, fonts))
                return AddVerticalShapeMText(scene, layer, mtext, paragraphs, columnPitch, fontName, cjkFontName, color, fonts, context);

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
                (float)mtext.Height,
                fonts);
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
            if (mtext.BackgroundFillFlags != BackgroundFillFlags.None)
                loaded |= AddMTextBackgroundMask(scene, layer, mtext, horizontalOffset, horizontalOffset + blockWidth, verticalOffset + glyphAscent - blockHeight, verticalOffset + glyphAscent, orientation, context);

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
                        characters[charIndex], fontName, cjkFontName, (float)mtext.Height, fonts);
                    // Each upright glyph sits in a Height×Height em cell; center it in that cell.
                    // (Attachment TopLeft/etc. still positions the em-column block via horizontalOffset.)
                    var left = bounds.Left * widthFactor;
                    var right = bounds.Right * widthFactor;
                    var charOffset = mtext.Height / 2.0 - (left + right) / 2.0;
                    var localX = horizontalOffset + columnIndex * columnPitch + charOffset;
                    var localY = verticalOffset - charIndex * charPitch;
                    var position = GetMTextWorldPosition(mtext, localX, localY, orientation);
                    loaded |= TextPathGeometry.AddTextPath(
                        scene,
                        layer,
                        characters[charIndex],
                        position,
                        mtext.Height,
                        orientation.Rotation,
                        widthFactor,
                        color,
                        mtext.Style,
                        fonts,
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
            uint color,
            FontCatalog fonts,
            LoadContext context)
        {
            var widthFactor = mtext.Style?.Width ?? 1.0;
            var anchor = mtext.AttachmentPoint.ToString();
            var columns = paragraphs
                .Select(SplitVerticalMTextCharacters)
                .ToArray();
            var metrics = columns
                .Select(characters => characters
                    .Select(character => FontLoader.MeasureVerticalGlyph(character, fontName, cjkFontName, (float)mtext.Height, fonts))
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
            if (mtext.BackgroundFillFlags != BackgroundFillFlags.None)
                loaded |= AddMTextBackgroundMask(scene, layer, mtext, horizontalOffset, horizontalOffset + blockWidth, verticalOffset + lowest, verticalOffset, orientation, context);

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
                        loaded |= TextPathGeometry.AddTextPath(
                            scene,
                            layer,
                            characters[charIndex],
                            position,
                            mtext.Height,
                            orientation.Rotation,
                            widthFactor,
                            color,
                            mtext.Style,
                            fonts,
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

        internal static string[] SplitVerticalMTextCharacters(string paragraph)
        {
            if (string.IsNullOrEmpty(paragraph))
                return [];

            var characters = new List<string>();
            var elements = StringInfo.GetTextElementEnumerator(paragraph);
            while (elements.MoveNext())
                characters.Add((string)elements.Current!);
            return characters.ToArray();
        }

        private static bool AddRichMText(
            SceneGraph scene,
            ViewerLayer layer,
            MText mtext,
            string sourceValue,
            MTextColumnLayout? columnLayout,
            FontCatalog fonts,
            LoadContext context)
        {
            var baseColor = StyleResolver.GetEntityColor(mtext);
            var hasUsableColumnLayout = columnLayout is { ColumnCount: > 0, ColumnWidth: > 1e-8 };
            var anchor = mtext.AttachmentPoint.ToString();
            var defaultAlignment = anchor.EndsWith("Center", StringComparison.Ordinal) ? MTextParagraphAlignment.Center
                : anchor.EndsWith("Right", StringComparison.Ordinal) ? MTextParagraphAlignment.Right
                : MTextParagraphAlignment.Left;
            var baseWidthFactor = mtext.Style?.Width > 1e-8 ? mtext.Style.Width : 1.0;
            var baseFontName = fonts.GetFontName(mtext.Style);
            var baseCjkFontName = fonts.GetCjkFontName(mtext.Style);
            var baseFontStyle = fonts.GetFontStyle(mtext.Style);
            var baseObliqueAngle = GetStyleObliqueDegrees(mtext.Style);
            var exactSpacing = mtext.LineSpacingStyle == LineSpacingStyleType.Exact;
            var sourceColumns = ParseMTextInlineContent(
                sourceValue,
                baseColor,
                baseFontName,
                baseCjkFontName,
                baseFontStyle,
                baseObliqueAngle,
                mtext,
                fonts,
                splitColumnsOnBreak: hasUsableColumnLayout,
                defaultAlignment: defaultAlignment,
                baseWidthFactor: baseWidthFactor);
            var alignmentWidth = hasUsableColumnLayout ? columnLayout!.ColumnWidth : mtext.RectangleWidth;
            var wrapWidth = (float)alignmentWidth;
            var wrappedSourceColumns = new List<List<MTextLayoutLine>>(sourceColumns.Count);
            foreach (var sourceColumn in sourceColumns)
            {
                var columnLines = new List<MTextLayoutLine>();
                foreach (var paragraph in sourceColumn)
                {
                    var paragraphLines = WrapMTextParagraph(paragraph, wrapWidth, mtext.Height, baseWidthFactor, fonts);
                    if (paragraphLines.Count > 0)
                        paragraphLines[^1].LastInParagraph = true;
                    columnLines.AddRange(paragraphLines);
                }
                wrappedSourceColumns.Add(columnLines);
            }

            var defaultLinePitch = MeasureMTextLinePitch(mtext.Height, mtext.LineSpacing);
            var columnsToRender = hasUsableColumnLayout
                ? DistributeRichMTextColumnLines(wrappedSourceColumns, columnLayout!, mtext.Height, defaultLinePitch, exactSpacing, fonts)
                : [wrappedSourceColumns.SelectMany(column => column).ToList()];
            var columnPitch = hasUsableColumnLayout ? columnLayout!.ColumnWidth + columnLayout.GutterWidth : 0.0;
            var orientation = GetMTextPlanarOrientation(mtext);
            var loaded = false;

            var hasBackgroundMask = mtext.BackgroundFillFlags != BackgroundFillFlags.None;
            if (hasBackgroundMask)
            {
                var maskMinX = double.PositiveInfinity;
                var maskMaxX = double.NegativeInfinity;
                var maskMinY = double.PositiveInfinity;
                var maskMaxY = double.NegativeInfinity;
                for (var columnIndex = 0; columnIndex < columnsToRender.Count; columnIndex++)
                {
                    var lines = columnsToRender[columnIndex];
                    if (lines.Count == 0)
                        continue;

                    var layoutColumn = hasUsableColumnLayout
                        ? Math.Min(columnIndex, columnLayout!.ColumnCount - 1)
                        : 0;
                    if (hasUsableColumnLayout && columnLayout!.ReversedColumnFlow)
                        layoutColumn = columnLayout.ColumnCount - 1 - layoutColumn;

                    var lineWidths = lines
                        .Select(line => MeasureMTextLineWidth(line, mtext.Height, baseWidthFactor, fonts))
                        .ToArray();
                    var effectiveAlignmentWidth = alignmentWidth > 1e-8
                        ? alignmentWidth
                        : lineWidths.Length > 0 ? lineWidths.Max() : 0.0;
                    var horizontalAnchorOffset = anchor.EndsWith("Center", StringComparison.Ordinal) ? -effectiveAlignmentWidth / 2.0
                        : anchor.EndsWith("Right", StringComparison.Ordinal) ? -effectiveAlignmentWidth
                        : 0.0;
                    var lineMetrics = lines.Select(line => MeasureMTextLineMetrics(line, mtext.Height, fonts)).ToArray();
                    var linePitch = Enumerable.Range(0, Math.Max(0, lines.Count - 1))
                        .Select(index => exactSpacing
                            ? defaultLinePitch
                            : Math.Max(defaultLinePitch, Math.Max(lineMetrics[index].Height, lineMetrics[index + 1].Height)))
                        .ToArray();
                    var totalPitch = linePitch.Sum();
                    var verticalOffset = anchor.StartsWith("Top", StringComparison.Ordinal) ? -lineMetrics[0].Top
                        : anchor.StartsWith("Middle", StringComparison.Ordinal)
                            ? -(lineMetrics[0].Top + lineMetrics[^1].Bottom - totalPitch) / 2.0
                            : totalPitch - lineMetrics[^1].Bottom;

                    var colLeft = horizontalAnchorOffset + layoutColumn * columnPitch;
                    var colRight = colLeft + Math.Max(effectiveAlignmentWidth, lineWidths.Length > 0 ? lineWidths.Max() : 0.0);
                    maskMinX = Math.Min(maskMinX, colLeft);
                    maskMaxX = Math.Max(maskMaxX, colRight);
                    maskMinY = Math.Min(maskMinY, verticalOffset - totalPitch + lineMetrics[^1].Bottom);
                    maskMaxY = Math.Max(maskMaxY, verticalOffset + lineMetrics[0].Top);
                }

                if (maskMaxX > maskMinX + 1e-8 && maskMaxY > maskMinY + 1e-8)
                    loaded |= AddMTextBackgroundMask(scene, layer, mtext, maskMinX, maskMaxX, maskMinY, maskMaxY, orientation, context);
            }

            for (var columnIndex = 0; columnIndex < columnsToRender.Count; columnIndex++)
            {
                var lines = columnsToRender[columnIndex];
                if (lines.Count == 0)
                    continue;

                var layoutColumn = hasUsableColumnLayout
                    ? Math.Min(columnIndex, columnLayout!.ColumnCount - 1)
                    : 0;
                if (hasUsableColumnLayout && columnLayout!.ReversedColumnFlow)
                    layoutColumn = columnLayout.ColumnCount - 1 - layoutColumn;

                var lineWidths = lines
                    .Select(line => MeasureMTextLineWidth(line, mtext.Height, baseWidthFactor, fonts))
                    .ToArray();
                var effectiveAlignmentWidth = alignmentWidth > 1e-8
                    ? alignmentWidth
                    : lineWidths.Length > 0 ? lineWidths.Max() : 0.0;
                var horizontalAnchorOffset = anchor.EndsWith("Center", StringComparison.Ordinal) ? -effectiveAlignmentWidth / 2.0
                    : anchor.EndsWith("Right", StringComparison.Ordinal) ? -effectiveAlignmentWidth
                    : 0.0;
                var lineMetrics = lines.Select(line => MeasureMTextLineMetrics(line, mtext.Height, fonts)).ToArray();
                var linePitch = Enumerable.Range(0, Math.Max(0, lines.Count - 1))
                    .Select(index => exactSpacing
                        ? defaultLinePitch
                        : Math.Max(defaultLinePitch, Math.Max(lineMetrics[index].Height, lineMetrics[index + 1].Height)))
                    .ToArray();
                var totalPitch = linePitch.Sum();
                var verticalOffset = anchor.StartsWith("Top", StringComparison.Ordinal) ? -lineMetrics[0].Top
                    : anchor.StartsWith("Middle", StringComparison.Ordinal)
                        ? -(lineMetrics[0].Top + lineMetrics[^1].Bottom - totalPitch) / 2.0
                        : totalPitch - lineMetrics[^1].Bottom;

                for (var lineIndex = 0; lineIndex < lines.Count; lineIndex++)
                {
                    var line = lines[lineIndex];
                    var lineWidth = lineWidths[lineIndex];
                    var leftIndent = line.LeftIndent * mtext.Height;
                    var rightIndent = line.RightIndent * mtext.Height;
                    var firstIndent = line.FirstInParagraph ? line.FirstLineIndent * mtext.Height : 0.0;
                    var lineAvailableWidth = Math.Max(0, effectiveAlignmentWidth - leftIndent - firstIndent - rightIndent);
                    var paragraphOffset = line.Alignment switch
                    {
                        MTextParagraphAlignment.Center => leftIndent + firstIndent + (lineAvailableWidth - lineWidth) / 2.0,
                        MTextParagraphAlignment.Right => effectiveAlignmentWidth - rightIndent - lineWidth,
                        _ => leftIndent + firstIndent
                    };
                    var spaces = line.Runs.Sum(run => run.Text.Count(character => character == ' '));
                    var justificationGap = line.Alignment == MTextParagraphAlignment.Justified && !line.LastInParagraph && spaces > 0
                        ? Math.Max(0, lineAvailableWidth - lineWidth) / spaces
                        : 0;
                    var localY = verticalOffset - linePitch.Take(lineIndex).Sum();
                    var localX = horizontalAnchorOffset + paragraphOffset + layoutColumn * columnPitch;
                    var cursorX = 0.0;
                    var stackBaseHeight = lineMetrics[lineIndex].StackReferenceTop;

                    var runOffsets = lineMetrics[lineIndex].RunVerticalOffsets;
                    for (var runIndex = 0; runIndex < line.Runs.Count; runIndex++)
                    {
                        var run = line.Runs[runIndex];
                        var runHeight = mtext.Height * run.HeightScale;
                        var runWidthFactor = baseWidthFactor * run.WidthFactor;
                        var runY = run.Stack != null ? localY : localY + (runOffsets?[runIndex] ?? 0);
                        var runStartX = cursorX;
                        var runDecorationEndX = runStartX;
                        foreach (var token in SplitMTextRunIntoWords(run))
                        {
                            if (token.IsTab)
                            {
                                cursorX += GetNextMTextTabAdvance(line, runIndex, cursorX, mtext.Height, token, baseWidthFactor, fonts);
                                runDecorationEndX = cursorX;
                                continue;
                            }

                            if (token.Stack is { } stack)
                            {
                                var stackLayout = ComputeMTextStackLayout(
                                    stack,
                                    stackBaseHeight,
                                    runHeight,
                                    baseWidthFactor,
                                    token.WidthFactor,
                                    token.FontName,
                                    token.CjkFontName,
                                    fonts,
                                    token.FontStyle,
                                    token.Tracking,
                                    token.VerticalAlignment);
                                var topPosition = GetMTextWorldPosition(mtext, localX + cursorX + stackLayout.TopX, localY + stackLayout.TopY, orientation);
                                loaded |= TextPathGeometry.AddTextPath(scene, layer, stack.Top, topPosition, runHeight, orientation.Rotation, runWidthFactor,
                                    token.Color, mtext.Style, fonts, token.FontName,
                                    mirrorY: orientation.MirrorY,
                                    obliqueAngle: token.ObliqueAngle,
                                    styleEntity: mtext,
                                    normal: GetMTextPathNormal(mtext),
                                    fontStyle: token.FontStyle,
                                    tracking: (float)token.Tracking,
                                    cjkFontNameOverride: token.CjkFontName,
                                    context: context,
                                    hasColorOverride: token.HasColorOverride);
                                var bottomPosition = GetMTextWorldPosition(mtext, localX + cursorX + stackLayout.BottomX, localY + stackLayout.BottomY, orientation);
                                loaded |= TextPathGeometry.AddTextPath(scene, layer, stack.Bottom, bottomPosition, runHeight, orientation.Rotation, runWidthFactor,
                                    token.Color, mtext.Style, fonts, token.FontName,
                                    mirrorY: orientation.MirrorY,
                                    obliqueAngle: token.ObliqueAngle,
                                    styleEntity: mtext,
                                    normal: GetMTextPathNormal(mtext),
                                    fontStyle: token.FontStyle,
                                    tracking: (float)token.Tracking,
                                    cjkFontNameOverride: token.CjkFontName,
                                    context: context,
                                    hasColorOverride: token.HasColorOverride);
                                if (stackLayout.HasBar)
                                {
                                    var barStart = GetMTextWorldPosition(mtext, localX + cursorX + stackLayout.BarStartX, localY + stackLayout.BarStartY, orientation);
                                    var barEnd = GetMTextWorldPosition(mtext, localX + cursorX + stackLayout.BarEndX, localY + stackLayout.BarEndY, orientation);
                                    loaded |= AddMTextLineSegment(scene, layer, mtext, barStart, barEnd, token.Color, context, token.HasColorOverride);
                                }

                                cursorX += stackLayout.Width;
                                runDecorationEndX = cursorX;
                                continue;
                            }

                            var renderText = ToMeasurableMText(token.Text);
                            var position = GetMTextWorldPosition(mtext, localX + cursorX, runY, orientation);
                            loaded |= TextPathGeometry.AddTextPath(scene, layer, renderText, position, runHeight, orientation.Rotation, runWidthFactor,
                                token.Color, mtext.Style, fonts, token.FontName,
                                mirrorY: orientation.MirrorY,
                                obliqueAngle: token.ObliqueAngle,
                                styleEntity: mtext,
                                normal: GetMTextPathNormal(mtext),
                                fontStyle: token.FontStyle,
                                tracking: (float)token.Tracking,
                                cjkFontNameOverride: token.CjkFontName,
                                context: context,
                                hasColorOverride: token.HasColorOverride);
                            var isBreakableSpace = token.Text.All(IsBreakableMTextWhitespace);
                            var tokenAdvance = MeasureMTextRunAdvanceWidth(token, mtext.Height, baseWidthFactor, fonts);
                            if (!isBreakableSpace)
                                runDecorationEndX = cursorX + MeasureMTextRunWidth(token, mtext.Height, baseWidthFactor, fonts);
                            cursorX += tokenAdvance;
                            if (justificationGap > 0 && isBreakableSpace)
                                cursorX += justificationGap;
                        }

                        if (runDecorationEndX <= runStartX + 1e-6 && cursorX > runStartX + 1e-6)
                            runDecorationEndX = cursorX;

                        if ((run.Underline || run.Overline || run.Strikethrough) && runDecorationEndX > runStartX + 1e-6)
                        {
                            var shear = Math.Tan(Common.Deg2Rad(run.ObliqueAngle));
                            double DecoTopY = 1.25 * runHeight;
                            double DecoMidY = 0.50 * runHeight;
                            double DecoBotY = -0.25 * runHeight;
                            if (run.Stack is { } decoStack)
                            {
                                var decoLayout = ComputeMTextStackLayout(
                                    decoStack,
                                    stackBaseHeight,
                                    runHeight,
                                    baseWidthFactor,
                                    run.WidthFactor,
                                    run.FontName,
                                    run.CjkFontName,
                                    fonts,
                                    run.FontStyle,
                                    run.Tracking,
                                    run.VerticalAlignment);
                                DecoTopY = decoLayout.TopY + 1.25 * runHeight;
                                DecoMidY = (decoLayout.TopY + runHeight + decoLayout.BottomY) * 0.5;
                                DecoBotY = decoLayout.BottomY - 0.25 * runHeight;
                            }
                            // Verified against AutoCAD 2026 (acad_9A.png): overline +1.29H, strike +0.49H, underline -0.26H.
                            if (run.Overline)
                                loaded |= AddMTextLineSegment(scene, layer, mtext,
                                    GetMTextWorldPosition(mtext, localX + runStartX + DecoTopY * shear, runY + DecoTopY, orientation),
                                    GetMTextWorldPosition(mtext, localX + runDecorationEndX + DecoTopY * shear, runY + DecoTopY, orientation),
                                    run.Color, context, run.HasColorOverride);
                            if (run.Strikethrough)
                                loaded |= AddMTextLineSegment(scene, layer, mtext,
                                    GetMTextWorldPosition(mtext, localX + runStartX + DecoMidY * shear, runY + DecoMidY, orientation),
                                    GetMTextWorldPosition(mtext, localX + runDecorationEndX + DecoMidY * shear, runY + DecoMidY, orientation),
                                    run.Color, context, run.HasColorOverride);
                            if (run.Underline)
                                loaded |= AddMTextLineSegment(scene, layer, mtext,
                                    GetMTextWorldPosition(mtext, localX + runStartX + DecoBotY * shear, runY + DecoBotY, orientation),
                                    GetMTextWorldPosition(mtext, localX + runDecorationEndX + DecoBotY * shear, runY + DecoBotY, orientation),
                                    run.Color, context, run.HasColorOverride);
                        }
                    }
                }
            }

            return loaded;
        }

        private static List<List<MTextLayoutLine>> DistributeRichMTextColumnLines(
            IReadOnlyList<List<MTextLayoutLine>> sourceColumns,
            MTextColumnLayout layout,
            double textHeight,
            double defaultLinePitch,
            bool exactSpacing,
            FontCatalog fonts)
        {
            var columns = Enumerable.Range(0, layout.ColumnCount)
                .Select(_ => new List<MTextLayoutLine>())
                .ToList();
            var columnIndex = 0;
            var currentSpan = 0.0;
            var previousHeight = 0.0;

            double GetColumnHeight(int index) =>
                layout.ColumnType == 2 && !layout.AutomaticHeight &&
                index < layout.ColumnHeights.Count && layout.ColumnHeights[index] > 0
                    ? layout.ColumnHeights[index]
                    : layout.DefinedHeight;

            for (var sourceColumnIndex = 0; sourceColumnIndex < sourceColumns.Count; sourceColumnIndex++)
            {
                foreach (var line in sourceColumns[sourceColumnIndex])
                {
                    var metrics = MeasureMTextLineMetrics(line, textHeight, fonts);
                    var effectiveLineHeight = Math.Max(textHeight > 0 ? textHeight : 0.0, metrics.Height);
                    var columnHeight = GetColumnHeight(columnIndex);
                    if (columnIndex < layout.ColumnCount - 1 &&
                        columnHeight > 0 &&
                        columns[columnIndex].Count > 0)
                    {
                        var step = exactSpacing
                            ? defaultLinePitch
                            : Math.Max(defaultLinePitch, Math.Max(previousHeight, metrics.Height));
                        if (currentSpan + step > columnHeight + 1e-8)
                        {
                            columnIndex++;
                            currentSpan = 0.0;
                            previousHeight = 0.0;
                        }
                    }

                    if (columns[columnIndex].Count == 0)
                        currentSpan = effectiveLineHeight;
                    else
                        currentSpan += exactSpacing
                            ? defaultLinePitch
                            : Math.Max(defaultLinePitch, Math.Max(previousHeight, metrics.Height));

                    columns[columnIndex].Add(line);
                    previousHeight = metrics.Height;
                }

                if (sourceColumnIndex + 1 < sourceColumns.Count && columnIndex < layout.ColumnCount - 1)
                {
                    columnIndex++;
                    currentSpan = 0.0;
                    previousHeight = 0.0;
                }
            }

            return columns;
        }

        private static MTextLineMetrics MeasureMTextLineMetrics(MTextLayoutLine line, double textHeight, FontCatalog fonts)
        {
            var alignRuns = line.Runs.Count > 1 &&
                line.Runs.Exists(run => run.Stack == null && run.VerticalAlignment != MTextInlineVerticalAlignment.Baseline);
            var runMetrics = alignRuns ? new (float Ascent, float Descent)[line.Runs.Count] : null;
            var lineTop = 0f;
            var lineBottom = 0f;
            var lineHeight = 0f;

            for (var runIndex = 0; runIndex < line.Runs.Count; runIndex++)
            {
                var run = line.Runs[runIndex];
                if (run.IsTab || run.Stack != null || string.IsNullOrWhiteSpace(run.Text))
                    continue;

                var height = (float)(textHeight * run.HeightScale);
                var (ascent, measuredDescent) = FontLoader.MeasureLineMetrics(run.Text, run.FontName, run.CjkFontName, height, fonts, run.FontStyle);
                var descent = FontLoader.GetBaselineDescent(run.Text, run.FontName, run.CjkFontName, height, fonts, run.FontStyle);
                lineTop = Math.Max(lineTop, ascent);
                lineHeight = Math.Max(lineHeight, ascent + measuredDescent);
                if (runMetrics is null)
                    lineBottom = Math.Min(lineBottom, -descent);
                else
                    runMetrics[runIndex] = (ascent, descent);
            }

            var stackReferenceTop = (float)Math.Max(textHeight, lineTop);
            for (var runIndex = 0; runIndex < line.Runs.Count; runIndex++)
            {
                var run = line.Runs[runIndex];
                if (run.Stack is not { } stack)
                    continue;

                var height = (float)(textHeight * run.HeightScale);
                var stackLayout = ComputeMTextStackLayout(
                    stack,
                    stackReferenceTop,
                    height,
                    1.0,
                    run.WidthFactor,
                    run.FontName,
                    run.CjkFontName,
                    fonts,
                    run.FontStyle,
                    run.Tracking,
                    run.VerticalAlignment);
                var stackTop = (float)(stackLayout.TopY + height);
                var stackBottom = (float)stackLayout.BottomY;
                lineTop = Math.Max(lineTop, stackTop);
                lineBottom = Math.Min(lineBottom, stackBottom);
                lineHeight = Math.Max(lineHeight, stackTop - stackBottom);
            }

            if (runMetrics is null)
                return new MTextLineMetrics(lineTop, lineBottom, lineHeight, null, stackReferenceTop);

            var offsets = new float[line.Runs.Count];
            for (var runIndex = 0; runIndex < line.Runs.Count; runIndex++)
            {
                var run = line.Runs[runIndex];
                if (run.IsTab || run.Stack != null || string.IsNullOrWhiteSpace(run.Text))
                    continue;

                var (ascent, descent) = runMetrics[runIndex];
                var ascentDifference = lineTop - ascent;
                var offset = run.VerticalAlignment switch
                {
                    MTextInlineVerticalAlignment.Center => ascentDifference * 0.5f,
                    MTextInlineVerticalAlignment.Top => ascentDifference,
                    _ => 0f
                };
                offsets[runIndex] = offset;
                lineBottom = Math.Min(lineBottom, offset - descent);
            }

            return new MTextLineMetrics(lineTop, lineBottom, lineHeight, offsets, stackReferenceTop);
        }

        private static List<MTextLayoutLine> WrapMTextParagraph(
            MTextInlineParagraph paragraph,
            float rectangleWidth,
            double textHeight,
            double baseWidthFactor,
            FontCatalog fonts)
        {
            var lines = new List<MTextLayoutLine>();
            var currentLine = new MTextLayoutLine(paragraph, firstInParagraph: true);
            lines.Add(currentLine);

            double GetAvailableWidth(MTextLayoutLine line) => Math.Max(0, rectangleWidth -
                (line.LeftIndent + (line.FirstInParagraph ? line.FirstLineIndent : 0) + line.RightIndent) * textHeight);

            var allTokens = new List<MTextInlineRun>();
            foreach (var run in paragraph.Runs)
                allTokens.AddRange(SplitMTextRunIntoWords(run));

            for (var index = 0; index < allTokens.Count;)
            {
                var token = allTokens[index];
                var isWhitespaceOrTab = token.IsTab || (token.Stack == null && token.Text.All(IsBreakableMTextWhitespace));
                if (isWhitespaceOrTab)
                {
                    AppendMTextRun(currentLine.Runs, token);
                    index++;
                    continue;
                }

                // Group contiguous non-whitespace runs so inline color/style changes don't split a single word.
                var cluster = new List<MTextInlineRun> { token };
                index++;
                while (index < allTokens.Count)
                {
                    var next = allTokens[index];
                    var nextIsBreak = next.IsTab || (next.Stack == null && next.Text.All(IsBreakableMTextWhitespace));
                    if (nextIsBreak)
                        break;
                    cluster.Add(next);
                    index++;
                }

                var availableWidth = GetAvailableWidth(currentLine);
                var projectedWidth = MeasureMTextLineWidthWithPending(
                    currentLine,
                    cluster,
                    textHeight,
                    baseWidthFactor,
                    fonts);
                if (currentLine.Runs.Count > 0 && rectangleWidth > 0 && projectedWidth > availableWidth)
                {
                    TrimMTextTrailingWhitespace(currentLine.Runs);
                    currentLine = new MTextLayoutLine(paragraph, firstInParagraph: false);
                    lines.Add(currentLine);
                }

                foreach (var segment in cluster)
                {
                    var segAvailable = GetAvailableWidth(currentLine);
                    var parts = segment.Stack != null
                        ? [segment]
                        : SplitMTextTokenToFit(segment, segAvailable, textHeight, baseWidthFactor, fonts);
                    foreach (var part in parts)
                    {
                        var projectedPartWidth = MeasureMTextLineWidthWithPending(
                            currentLine,
                            part,
                            textHeight,
                            baseWidthFactor,
                            fonts);
                        if (currentLine.Runs.Count > 0 && rectangleWidth > 0 && projectedPartWidth > segAvailable)
                        {
                            TrimMTextTrailingWhitespace(currentLine.Runs);
                            currentLine = new MTextLayoutLine(paragraph, firstInParagraph: false);
                            lines.Add(currentLine);
                            segAvailable = GetAvailableWidth(currentLine);
                        }
                        AppendMTextRun(currentLine.Runs, part);
                    }
                }
            }

            TrimMTextTrailingWhitespace(currentLine.Runs);
            return lines;
        }

        private static double MeasureMTextLineWidthWithPending(
            MTextLayoutLine line,
            MTextInlineRun pending,
            double textHeight,
            double baseWidthFactor,
            FontCatalog fonts)
        {
            line.Runs.Add(pending);
            try
            {
                return MeasureMTextLineWidth(line, textHeight, baseWidthFactor, fonts);
            }
            finally
            {
                line.Runs.RemoveAt(line.Runs.Count - 1);
            }
        }

        private static double MeasureMTextLineWidthWithPending(
            MTextLayoutLine line,
            IReadOnlyList<MTextInlineRun> pending,
            double textHeight,
            double baseWidthFactor,
            FontCatalog fonts)
        {
            if (pending.Count == 0)
                return MeasureMTextLineWidth(line, textHeight, baseWidthFactor, fonts);

            var start = line.Runs.Count;
            for (var i = 0; i < pending.Count; i++)
                line.Runs.Add(pending[i]);
            try
            {
                return MeasureMTextLineWidth(line, textHeight, baseWidthFactor, fonts);
            }
            finally
            {
                line.Runs.RemoveRange(start, line.Runs.Count - start);
            }
        }

        private static List<MTextInlineRun> SplitMTextTokenToFit(
            MTextInlineRun token,
            double availableWidth,
            double textHeight,
            double baseWidthFactor,
            FontCatalog fonts)
        {
            if (availableWidth <= 0 || MeasureMTextRunForWrapping(token, textHeight, baseWidthFactor, fonts) <= availableWidth)
                return [token];

            var parts = new List<MTextInlineRun>();
            var current = new StringBuilder();
            var elements = StringInfo.GetTextElementEnumerator(token.Text);
            while (elements.MoveNext())
            {
                var element = (string)elements.Current!;
                var candidate = current + element;
                if (current.Length > 0 && MeasureMTextRunForWrapping(token with { Text = candidate }, textHeight, baseWidthFactor, fonts) > availableWidth)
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
            if (run.Stack != null || run.IsTab)
            {
                yield return run;
                yield break;
            }

            var start = 0;
            var whitespace = false;
            for (var index = 0; index < run.Text.Length; index++)
            {
                var currentWhitespace = IsBreakableMTextWhitespace(run.Text[index]);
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
            while (runs.Count > 0 && runs[^1].Stack == null && (runs[^1].IsTab || string.IsNullOrWhiteSpace(runs[^1].Text)))
                runs.RemoveAt(runs.Count - 1);

            if (runs.Count == 0)
                return;

            var last = runs[^1];
            if (last.Stack != null || last.IsTab)
                return;

            var trimEnd = last.Text.Length;
            while (trimEnd > 0 && IsBreakableMTextWhitespace(last.Text[trimEnd - 1]))
                trimEnd--;
            var trimmed = trimEnd == last.Text.Length ? last.Text : last.Text[..trimEnd];
            if (trimmed.Length == 0)
                runs.RemoveAt(runs.Count - 1);
            else if (trimmed.Length != last.Text.Length)
                runs[^1] = last with { Text = trimmed };
        }

        private static double MeasureMTextLineWidth(
            MTextLayoutLine line,
            double textHeight,
            double baseWidthFactor,
            FontCatalog fonts)
        {
            if (line.Runs.Count == 0)
                return 0;

            var cursorX = 0.0;
            for (var index = 0; index < line.Runs.Count - 1; index++)
            {
                var run = line.Runs[index];
                cursorX += run.IsTab
                    ? GetNextMTextTabAdvance(line, index, cursorX, textHeight, run, baseWidthFactor, fonts)
                    : MeasureMTextRunAdvanceWidth(run, textHeight, baseWidthFactor, fonts);
            }

            var finalRun = line.Runs[^1];
            return cursorX + (finalRun.IsTab
                ? GetNextMTextTabAdvance(line, line.Runs.Count - 1, cursorX, textHeight, finalRun, baseWidthFactor, fonts)
                : MeasureMTextRunWidth(finalRun, textHeight, baseWidthFactor, fonts));
        }

        private static double MeasureMTextLineAdvanceWidth(
            MTextLayoutLine line,
            double textHeight,
            double baseWidthFactor,
            FontCatalog fonts)
        {
            var cursorX = 0.0;
            for (var index = 0; index < line.Runs.Count; index++)
            {
                var run = line.Runs[index];
                cursorX += run.IsTab
                    ? GetNextMTextTabAdvance(line, index, cursorX, textHeight, run, baseWidthFactor, fonts)
                    : MeasureMTextRunAdvanceWidth(run, textHeight, baseWidthFactor, fonts);
            }

            return cursorX;
        }

        private static double GetNextMTextTabAdvance(
            MTextLayoutLine line,
            int tabRunIndex,
            double cursorX,
            double textHeight,
            MTextInlineRun tabRun,
            double baseWidthFactor,
            FontCatalog fonts)
        {
            var baseOffset = (line.LeftIndent + (line.FirstInParagraph ? line.FirstLineIndent : 0.0)) * textHeight;
            var currentX = baseOffset + cursorX;
            var runHeight = (float)(textHeight * tabRun.HeightScale);
            var spaceAdvance = FontLoader.MeasureAdvanceWidth(" ", tabRun.FontName, tabRun.CjkFontName, runHeight, fonts, tabRun.FontStyle, (float)tabRun.Tracking)
                               * baseWidthFactor * tabRun.WidthFactor;
            foreach (var tab in line.TabStops)
            {
                var targetX = tab.Position * textHeight;
                if (targetX <= currentX + 1e-6)
                    continue;

                if (tab.Alignment is 'c' or 'r')
                {
                    var segmentWidth = 0.0;
                    for (var nextIndex = tabRunIndex + 1; nextIndex < line.Runs.Count && !line.Runs[nextIndex].IsTab; nextIndex++)
                    {
                        var isLast = nextIndex + 1 >= line.Runs.Count || line.Runs[nextIndex + 1].IsTab;
                        segmentWidth += isLast
                            ? MeasureMTextRunWidth(line.Runs[nextIndex], textHeight, baseWidthFactor, fonts)
                            : MeasureMTextRunAdvanceWidth(line.Runs[nextIndex], textHeight, baseWidthFactor, fonts);
                    }

                    var desiredX = tab.Alignment == 'c'
                        ? targetX - segmentWidth * 0.5
                        : targetX - segmentWidth;
                    return Math.Max(spaceAdvance, desiredX - currentX);
                }

                return targetX - currentX;
            }

            return spaceAdvance;
        }

        private static MTextStackLayout ComputeMTextStackLayout(
            MTextStack stack,
            double baseHeight,
            double runHeight,
            double baseWidthFactor,
            double runWidthFactor,
            string fontName,
            string cjkFontName,
            FontCatalog fonts,
            System.Drawing.FontStyle fontStyle,
            double tracking,
            MTextInlineVerticalAlignment verticalAlignment)
        {
            var h = runHeight;
            var scale = baseWidthFactor * runWidthFactor;
            var wTop = FontLoader.MeasureWidth(stack.Top, fontName, cjkFontName, (float)h, fonts, fontStyle, (float)tracking) * scale;
            var wBot = FontLoader.MeasureWidth(stack.Bottom, fontName, cjkFontName, (float)h, fonts, fontStyle, (float)tracking) * scale;

            if (stack.Separator == '#')
            {
                // Verified against AutoCAD 2026 (exploded_9A.dxf): diagonal gap 0.25h, slash dx=1.10h, dy=1.60h.
                var slashGap = 0.25 * h;
                var width = wTop + slashGap + wBot;
                var midY = verticalAlignment switch
                {
                    MTextInlineVerticalAlignment.Baseline => h,
                    MTextInlineVerticalAlignment.Top => baseHeight - h,
                    _ => baseHeight * 0.5
                };
                var topY = midY;
                var botY = midY - h;
                var centerX = wTop + slashGap * 0.5;
                return new MTextStackLayout(
                    width,
                    0,
                    topY,
                    wTop + slashGap,
                    botY,
                    centerX - 0.55 * h,
                    midY - 0.80 * h,
                    centerX + 0.55 * h,
                    midY + 0.80 * h,
                    HasBar: true);
            }

            // Verified against AutoCAD 2026 (exploded_9A.dxf): horizontal bar gap = h/6.
            var gap = h / 6.0;
            double barY;
            double horizTopY;
            double horizBotY;
            switch (verticalAlignment)
            {
                case MTextInlineVerticalAlignment.Baseline:
                    horizBotY = 0;
                    barY = h + gap;
                    horizTopY = barY + gap;
                    break;
                case MTextInlineVerticalAlignment.Top:
                    horizTopY = baseHeight - h;
                    barY = horizTopY - gap;
                    horizBotY = barY - h - gap;
                    break;
                default:
                    barY = baseHeight * 0.5;
                    horizTopY = barY + gap;
                    horizBotY = barY - h - gap;
                    break;
            }

            var horizWidth = Math.Max(wTop, wBot);
            return new MTextStackLayout(
                horizWidth,
                (horizWidth - wTop) * 0.5,
                horizTopY,
                (horizWidth - wBot) * 0.5,
                horizBotY,
                0,
                barY,
                horizWidth,
                barY,
                HasBar: stack.Separator == '/');
        }

        private static bool AddMTextLineSegment(
            SceneGraph scene,
            ViewerLayer layer,
            MText mtext,
            XYZ start,
            XYZ end,
            uint color,
            LoadContext? context = null,
            bool hasColorOverride = false)
        {
            var mesh = GeometryWriter.BeginMesh(scene, layer, mtext, CadViewer3D.Scene.GeometryPrimitive.Lines, color);
            mesh.RenderState.Role = CadViewer3D.Scene.GeometryRenderRole.AnnotationLine;
            mesh.RenderState.AssignedLineType = CadViewer3D.Mathematics.LineType.Continuous;
            if (context?.CaptureBlockStyleInheritance == true && hasColorOverride)
            {
                context.BlockStyleByGeometry[mesh] = BlockStyleInheritance.FromEntity(
                    mtext,
                    hasColorOverride: true);
            }
            scene.Vertices.Add(new CadViewer3D.Scene.Vertex(DxfCoordinateMap.Map(start)));
            scene.Vertices.Add(new CadViewer3D.Scene.Vertex(DxfCoordinateMap.Map(end)));
            mesh.vertexCount = 2;
            return true;
        }

        private static double MeasureMTextRunWidth(
            MTextInlineRun run,
            double textHeight,
            double baseWidthFactor,
            FontCatalog fonts)
        {
            var runHeight = (float)(textHeight * run.HeightScale);
            if (run.Stack is { } stack)
                return ComputeMTextStackLayout(stack, textHeight, runHeight, baseWidthFactor, run.WidthFactor,
                    run.FontName, run.CjkFontName, fonts, run.FontStyle, run.Tracking, run.VerticalAlignment).Width;
            if (run.IsTab)
                return FontLoader.MeasureAdvanceWidth(" ", run.FontName, run.CjkFontName, runHeight, fonts, run.FontStyle, (float)run.Tracking)
                       * baseWidthFactor * run.WidthFactor;
            var width = FontLoader.MeasureWidth(ToMeasurableMText(run.Text), run.FontName, run.CjkFontName, runHeight, fonts, run.FontStyle, (float)run.Tracking);
            return width * baseWidthFactor * run.WidthFactor;
        }

        private static double MeasureMTextRunAdvanceWidth(
            MTextInlineRun run,
            double textHeight,
            double baseWidthFactor,
            FontCatalog fonts)
        {
            var runHeight = (float)(textHeight * run.HeightScale);
            if (run.Stack is { } stack)
                return ComputeMTextStackLayout(stack, textHeight, runHeight, baseWidthFactor, run.WidthFactor,
                    run.FontName, run.CjkFontName, fonts, run.FontStyle, run.Tracking, run.VerticalAlignment).Width;
            if (run.IsTab)
                return FontLoader.MeasureAdvanceWidth(" ", run.FontName, run.CjkFontName, runHeight, fonts, run.FontStyle, (float)run.Tracking)
                       * baseWidthFactor * run.WidthFactor;
            var width = FontLoader.MeasureAdvanceWidth(ToMeasurableMText(run.Text), run.FontName, run.CjkFontName, runHeight, fonts, run.FontStyle, (float)run.Tracking);
            return width * baseWidthFactor * run.WidthFactor;
        }

        private static double MeasureMTextRunForWrapping(
            MTextInlineRun run,
            double textHeight,
            double baseWidthFactor,
            FontCatalog fonts)
        {
            return MeasureMTextRunWidth(run, textHeight, baseWidthFactor, fonts);
        }

        private static List<List<MTextInlineParagraph>> ParseMTextInlineContent(
            string value,
            uint defaultColor,
            string defaultFontName,
            string defaultCjkFontName,
            System.Drawing.FontStyle defaultFontStyle,
            double defaultObliqueAngle,
            MText mtext,
            FontCatalog fonts,
            bool splitColumnsOnBreak,
            MTextParagraphAlignment defaultAlignment = MTextParagraphAlignment.Left,
            double baseWidthFactor = 1.0)
        {
            var style = new MTextInlineStyle(defaultColor, defaultFontName, defaultCjkFontName, 1, 1,
                MTextInlineVerticalAlignment.Baseline, defaultAlignment, 0, 0, 0,
                defaultFontStyle, defaultObliqueAngle, 1, false, false, false, [], HasColorOverride: false);
            var stack = new Stack<MTextInlineStyle>();
            var paragraphs = new List<MTextInlineParagraph> { new(style) };
            var sourceColumns = new List<List<MTextInlineParagraph>> { paragraphs };
            var index = 0;

            void BeginParagraph()
            {
                paragraphs.Add(new MTextInlineParagraph(style));
            }

            void BeginColumn()
            {
                paragraphs = [new MTextInlineParagraph(style)];
                sourceColumns.Add(paragraphs);
            }

            void SyncParagraphStyle(MTextInlineParagraph paragraph)
            {
                paragraph.Alignment = style.Alignment;
                paragraph.FirstLineIndent = style.FirstLineIndent;
                paragraph.LeftIndent = style.LeftIndent;
                paragraph.RightIndent = style.RightIndent;
                paragraph.TabStops = style.TabStops;
            }

            void Append(string text)
            {
                if (string.IsNullOrEmpty(text))
                    return;

                var paragraph = paragraphs[^1];
                SyncParagraphStyle(paragraph);
                AppendMTextRun(paragraph.Runs, new MTextInlineRun(
                    text, style.Color, style.FontName, style.CjkFontName, style.HeightScale, style.WidthFactor, style.VerticalAlignment,
                    style.FontStyle, style.ObliqueAngle, style.Tracking,
                    style.Underline, style.Overline, style.Strikethrough,
                    HasColorOverride: style.HasColorOverride));
            }

            void AppendTab()
            {
                var paragraph = paragraphs[^1];
                SyncParagraphStyle(paragraph);
                AppendMTextRun(paragraph.Runs, new MTextInlineRun(
                    "\t", style.Color, style.FontName, style.CjkFontName, style.HeightScale, style.WidthFactor, style.VerticalAlignment,
                    style.FontStyle, style.ObliqueAngle, style.Tracking,
                    style.Underline, style.Overline, style.Strikethrough,
                    IsTab: true,
                    HasColorOverride: style.HasColorOverride));
            }

            void AppendStack(MTextStack fraction)
            {
                var paragraph = paragraphs[^1];
                SyncParagraphStyle(paragraph);
                AppendMTextRun(paragraph.Runs, new MTextInlineRun(
                    $"{fraction.Top}{fraction.Separator}{fraction.Bottom}",
                    style.Color, style.FontName, style.CjkFontName, style.HeightScale, style.WidthFactor, style.VerticalAlignment,
                    style.FontStyle, style.ObliqueAngle, style.Tracking,
                    style.Underline, style.Overline, style.Strikethrough,
                    Stack: fraction,
                    HasColorOverride: style.HasColorOverride));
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
                if (current == '^' && index + 1 < value.Length)
                {
                    var caretNext = value[index + 1];
                    if (caretNext == 'I')
                    {
                        AppendTab();
                        index += 2;
                        continue;
                    }
                    if (caretNext == 'J')
                    {
                        BeginParagraph();
                        index += 2;
                        continue;
                    }
                    if (caretNext is 'M' or '?')
                    {
                        index += 2;
                        continue;
                    }
                    if (IsMTextCaretEscapedAlignment(value, index))
                    {
                        index += 2;
                        continue;
                    }
                    if (caretNext is ' ' or '^')
                    {
                        Append("^");
                        index += 2;
                        continue;
                    }
                    if (caretNext is >= '@' and <= '~')
                    {
                        var decodedCaret = (char)(caretNext - 64);
                        if (!char.IsControl(decodedCaret))
                            Append(decodedCaret.ToString());
                        index += 2;
                        continue;
                    }
                }
                if (current != '\\' || index + 1 >= value.Length)
                {
                    if (current == '\t')
                        AppendTab();
                    else if (current == '\n')
                        BeginParagraph();
                    else if (current == '\r')
                    {
                        if (index + 1 < value.Length && value[index + 1] == '\n')
                            index++;
                        BeginParagraph();
                    }
                    else if (!char.IsControl(current))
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
                        BeginParagraph();
                        break;
                    case 'N':
                        if (splitColumnsOnBreak)
                            BeginColumn();
                        else
                            BeginParagraph();
                        break;
                    case 'C':
                    case 'c':
                        if (TryReadMTextInteger(value, ref index, out var colorValue))
                        {
                            if (command == 'C')
                            {
                                if (colorValue == 0)
                                {
                                    style = style with { Color = defaultColor, HasColorOverride = false };
                                }
                                else if (colorValue == 256)
                                {
                                    style = style with
                                    {
                                        Color = StyleResolver.GetColor(ACadSharp.Color.ByLayer, mtext.Layer, mtext.Transparency),
                                        HasColorOverride = mtext.Color.IsByBlock
                                    };
                                }
                                else
                                {
                                    style = style with
                                    {
                                        Color = StyleResolver.GetColor(new ACadSharp.Color((short)Math.Clamp(colorValue, 1, 255)), mtext.Layer, mtext.Transparency),
                                        HasColorOverride = true
                                    };
                                }
                            }
                            else if (colorValue is >= 0 and <= 0xFFFFFF)
                            {
                                var red = colorValue & 0xFF;
                                var green = (colorValue >> 8) & 0xFF;
                                var blue = (colorValue >> 16) & 0xFF;
                                style = style with
                                {
                                    Color = PackMTextTrueColor(
                                        System.Drawing.Color.FromArgb(red, green, blue),
                                        StyleResolver.GetAlpha(mtext.Layer, mtext.Transparency)),
                                    HasColorOverride = true
                                };
                            }
                        }
                        ConsumeOptionalMTextTerminator(value, ref index);
                        break;
                    case 'H':
                        if (TryReadMTextNumber(value, ref index, out var heightValue, out var relativeHeight) &&
                            double.IsFinite(heightValue) && heightValue > 0)
                        {
                            var nextHeightScale = relativeHeight
                                ? style.HeightScale * heightValue
                                : (mtext.Height > 1e-8 ? heightValue / mtext.Height : heightValue);
                            style = style with { HeightScale = nextHeightScale };
                        }
                        ConsumeOptionalMTextTerminator(value, ref index);
                        break;
                    case 'W':
                        if (TryReadMTextNumber(value, ref index, out var widthValue, out var relativeWidth) &&
                            double.IsFinite(widthValue) && widthValue > 0)
                        {
                            var nextWidthFactor = relativeWidth
                                ? style.WidthFactor * widthValue
                                : (baseWidthFactor > 1e-8 ? widthValue / baseWidthFactor : widthValue);
                            style = style with { WidthFactor = nextWidthFactor };
                        }
                        ConsumeOptionalMTextTerminator(value, ref index);
                        break;
                    case 'Q':
                        if (TryReadMTextNumber(value, ref index, out var obliqueValue, out _) && double.IsFinite(obliqueValue))
                            style = style with { ObliqueAngle = Math.Clamp(obliqueValue, -85.0, 85.0) };
                        ConsumeOptionalMTextTerminator(value, ref index);
                        break;
                    case 'T':
                        if (TryReadMTextNumber(value, ref index, out var trackingValue, out _) && double.IsFinite(trackingValue) && trackingValue > 0)
                            style = style with { Tracking = Math.Clamp(trackingValue, 0.75, 4.0) };
                        ConsumeOptionalMTextTerminator(value, ref index);
                        break;
                    case 'U':
                    case 'u':
                        if (TryDecodeUnicodeEscape(value, index - 1, out var decodedChar, out var consumed))
                        {
                            Append(decodedChar.ToString());
                            index += consumed - 1;
                        }
                        break;
                    case 'M':
                    case 'm':
                        if (TextEncoding.TryDecodeMifEscape(value, index - 1, out var decodedMif, out var mifConsumed))
                        {
                            Append(decodedMif);
                            index += mifConsumed - 1;
                        }
                        break;
                    case 'A':
                        if (TryReadMTextVerticalAlignment(value, ref index, out var alignment))
                            style = style with { VerticalAlignment = alignment };
                        break;
                    case 'f':
                    case 'F':
                        var fontExpression = ReadMTextExpression(value, ref index);
                        var fontParts = fontExpression.Split('|');
                        var rawFontSpec = fontParts[0];
                        var specParts = rawFontSpec.Split(',', 2);
                        var primarySpec = specParts[0].Trim();
                        var bigFontSpec = specParts.Length > 1 ? specParts[1].Trim() : null;
                        var isShxFontCode = command == 'F';
                        var nextFontName = !string.IsNullOrWhiteSpace(primarySpec)
                            ? fonts.ResolveInlineFontName(primarySpec, preferShx: isShxFontCode)
                            : style.FontName;
                        string nextCjkFontName;
                        if (!string.IsNullOrWhiteSpace(bigFontSpec))
                            nextCjkFontName = fonts.ResolveInlineCjkFontName(bigFontSpec, preferShx: isShxFontCode);
                        else if (!string.IsNullOrWhiteSpace(primarySpec))
                            nextCjkFontName = !fonts.IsShapeFont(nextFontName) ? nextFontName : fonts.ResolveInlineCjkFontName(null);
                        else
                            nextCjkFontName = style.CjkFontName;
                        var fontStyle = ParseMTextFontStyle(fontParts);
                        style = style with
                        {
                            FontName = nextFontName,
                            CjkFontName = nextCjkFontName,
                            FontStyle = fontStyle
                        };
                        break;
                    case 'p':
                        style = ApplyMTextParagraphProperties(style, ReadMTextExpression(value, ref index), defaultAlignment);
                        SyncParagraphStyle(paragraphs[^1]);
                        break;
                    case 'S':
                        if (TryReadMTextStack(value, ref index, out var parsedStack, out var flattenedStack))
                            AppendStack(parsedStack);
                        else
                            Append(flattenedStack);
                        break;
                    case 'L':
                        style = style with { Underline = true };
                        break;
                    case 'l':
                        style = style with { Underline = false };
                        break;
                    case 'O':
                        style = style with { Overline = true };
                        break;
                    case 'o':
                        style = style with { Overline = false };
                        break;
                    case 'K':
                        style = style with { Strikethrough = true };
                        break;
                    case 'k':
                        style = style with { Strikethrough = false };
                        break;
                    default:
                        if (TryReadMTextNumber(value, ref index, out _, out _))
                            ConsumeOptionalMTextTerminator(value, ref index);
                        else if (index < value.Length && value[index] != '{' && value[index] != '}')
                            Append(value[index++].ToString());
                        break;
                }
            }

            return sourceColumns;
        }

        private static bool HasRichMTextFormatting(string value)
        {
            for (var index = 0; index + 1 < value.Length; index++)
            {

                if (value[index] == '^' && value[index + 1] == 'I')
                    return true;

                if (value[index] != '\\')
                    continue;

                if (value[index + 1] is 'C' or 'c' or 'H' or 'W' or 'f' or 'F' or 'p' or 'Q' or 'T' or 'L' or 'l' or 'O' or 'o' or 'K' or 'k' or 'S' or '~')
                    return true;
                index++;
            }

            return false;
        }

        private static void AppendMTextRun(List<MTextInlineRun> runs, MTextInlineRun run)
        {
            if (run.Text.Length == 0)
                return;

            if (runs.Count > 0 && run.Stack == null && !run.IsTab)
            {
                var previous = runs[^1];
                if (previous.Stack == null && !previous.IsTab &&
                    previous.Color == run.Color &&
                    previous.HasColorOverride == run.HasColorOverride &&
                    previous.FontName == run.FontName &&
                    previous.CjkFontName == run.CjkFontName &&
                    Math.Abs(previous.HeightScale - run.HeightScale) <= 1e-8 &&
                    Math.Abs(previous.WidthFactor - run.WidthFactor) <= 1e-8 &&
                    previous.VerticalAlignment == run.VerticalAlignment &&
                    previous.FontStyle == run.FontStyle &&
                    Math.Abs(previous.ObliqueAngle - run.ObliqueAngle) <= 1e-8 &&
                    Math.Abs(previous.Tracking - run.Tracking) <= 1e-8 &&
                    previous.Underline == run.Underline &&
                    previous.Overline == run.Overline &&
                    previous.Strikethrough == run.Strikethrough)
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
            var builder = new StringBuilder();
            while (index < value.Length && value[index] != ';' && value[index] is not ('{' or '}'))
            {
                if (value[index] == '\\' && index + 1 < value.Length &&
                    (value[index + 1] is 'U' or 'u') &&
                    TryDecodeUnicodeEscape(value, index + 1, out var decodedChar, out var consumed))
                {
                    builder.Append(decodedChar);
                    index += 1 + consumed;
                    continue;
                }
                if (value[index] == '\\' && index + 1 < value.Length &&
                    (value[index + 1] is 'M' or 'm') &&
                    TextEncoding.TryDecodeMifEscape(value, index + 1, out var decodedMif, out var mifConsumed))
                {
                    builder.Append(decodedMif);
                    index += 1 + mifConsumed;
                    continue;
                }

                builder.Append(value[index++]);
            }
            var expression = builder.Length == 0 && index == start ? value[start..index] : builder.ToString();
            ConsumeOptionalMTextTerminator(value, ref index);
            return expression;
        }

        private static void ConsumeOptionalMTextTerminator(string value, ref int index)
        {
            if (index < value.Length && value[index] == ';')
                index++;
        }

        private static MTextInlineStyle ApplyMTextParagraphProperties(MTextInlineStyle style, string expression, MTextParagraphAlignment defaultAlignment = MTextParagraphAlignment.Left)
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
                if (property == 't')
                {
                    var tabStops = ParseMTextTabStops(expression[index..]);
                    style = style with { TabStops = tabStops };
                    break;
                }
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
                                '*' => defaultAlignment,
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

        private static System.Drawing.FontStyle ParseMTextFontStyle(string[] fontParts)
        {
            var fontStyle = System.Drawing.FontStyle.Regular;
            for (var partIndex = 1; partIndex < fontParts.Length; partIndex++)
            {
                var part = fontParts[partIndex];
                if (part.Length < 2)
                    continue;

                var key = char.ToLowerInvariant(part[0]);
                if (key is not ('b' or 'i'))
                    continue;

                if (int.TryParse(part.AsSpan(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var flag) && flag != 0)
                    fontStyle |= key == 'b' ? System.Drawing.FontStyle.Bold : System.Drawing.FontStyle.Italic;
            }

            return fontStyle;
        }

        private static IReadOnlyList<MTextTabStop> ParseMTextTabStops(string expression)
        {
            var trimmed = expression.Trim();
            if (trimmed.Length == 0 || trimmed == "*")
                return [];

            var stops = new List<MTextTabStop>();
            foreach (var rawStop in trimmed.Split(','))
            {
                var entry = rawStop.Trim();
                if (entry.Length == 0 || entry == "*")
                    continue;

                var alignment = 'l';
                if (entry[0] is 'l' or 'c' or 'r' or 'L' or 'C' or 'R')
                {
                    alignment = char.ToLowerInvariant(entry[0]);
                    entry = entry[1..];
                }

                if (double.TryParse(entry, NumberStyles.Float, CultureInfo.InvariantCulture, out var position) &&
                    double.IsFinite(position) && position > 0)
                {
                    stops.Add(new MTextTabStop(position, alignment));
                }
            }

            stops.Sort((left, right) => left.Position.CompareTo(right.Position));
            return stops;
        }

        private static bool TryReadMTextStack(string value, ref int index, out MTextStack stack, out string flattened)
        {
            var top = new StringBuilder();
            var bottom = new StringBuilder();
            var current = top;
            char separator = '\0';

            while (index < value.Length)
            {
                var ch = value[index];
                if (ch == ';')
                {
                    index++;
                    break;
                }
                if (ch == '}')
                    break;

                if (ch == '\\' && index + 1 < value.Length)
                {
                    var next = value[index + 1];
                    if (next is 'U' or 'u' && TryDecodeUnicodeEscape(value, index + 1, out var unicodeChar, out var unicodeConsumed))
                    {
                        current.Append(unicodeChar);
                        index += 1 + unicodeConsumed;
                        continue;
                    }
                    if (next is 'M' or 'm' && TextEncoding.TryDecodeMifEscape(value, index + 1, out var mifText, out var mifConsumed))
                    {
                        current.Append(mifText);
                        index += 1 + mifConsumed;
                        continue;
                    }
                    if (next == '~')
                    {
                        current.Append('\u00A0');
                        index += 2;
                        continue;
                    }
                    if (next is '\\' or '{' or '}' or '/' or '#' or '^' or ';')
                    {
                        current.Append(next);
                        index += 2;
                        continue;
                    }

                    current.Append(next);
                    index += 2;
                    continue;
                }

                if (separator == '\0' && ch is '/' or '#' or '^')
                {
                    separator = ch;
                    current = bottom;
                    index++;
                    continue;
                }

                current.Append(ch);
                index++;
            }

            if (separator == '\0')
            {
                stack = default!;
                flattened = top.ToString();
                return false;
            }

            var topText = top.ToString();
            var bottomText = bottom.ToString();
            if (separator == '^')
            {
                topText = topText.Trim();
                bottomText = bottomText.Trim();
            }

            stack = new MTextStack(topText, bottomText, separator);
            flattened = separator == '^' ? $"{topText} {bottomText}" : $"{topText}/{bottomText}";
            return true;
        }

        private static bool TryParseMTextStack(string expression, out MTextStack stack)
        {
            var separatorIndex = expression.IndexOfAny(['/', '#', '^']);
            if (separatorIndex < 0)
            {
                stack = default!;
                return false;
            }

            var separator = expression[separatorIndex];
            var top = expression[..separatorIndex].Replace("\\", string.Empty, StringComparison.Ordinal);
            var bottom = expression[(separatorIndex + 1)..].Replace("\\", string.Empty, StringComparison.Ordinal);
            if (separator == '^')
            {
                top = top.Trim();
                bottom = bottom.Trim();
            }

            stack = new MTextStack(top, bottom, separator);
            return true;
        }

        private static bool TryDecodeUnicodeEscape(string value, int indexAfterBackslash, out char decoded, out int consumedChars) =>
            TextEncoding.TryDecodeUnicodeEscape(value, indexAfterBackslash, out decoded, out consumedChars);

        private static string DecodeMTextUnicodeEscapes(string value) =>
            TextEncoding.DecodeUnicodeAndMifEscapes(value, preserveEscapedBackslash: true);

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

            var effectiveTextHeight = textHeight > 0 ? textHeight : 0.0;
            if (columnHeight + 1e-8 < effectiveTextHeight)
                return 1;

            // N lines span (N - 1) * linePitch + textHeight (the final line does not need trailing spacing).
            return 1 + (int)Math.Floor((columnHeight - effectiveTextHeight + 1e-8) / Math.Max(linePitch, 1e-8));
        }

        private static float MeasureMTextWrappingWidth(string value, string fontName, string cjkFontName, float height, FontCatalog fonts, double widthFactor = 1.0, System.Drawing.FontStyle fontStyle = System.Drawing.FontStyle.Regular)
        {
            return FontLoader.MeasureWidth(ToMeasurableMText(value), fontName, cjkFontName, height, fonts, fontStyle) * (float)widthFactor;
        }

        private static List<string> WrapMText(string value, string fontName, string cjkFontName, float height, float rectangleWidth, FontCatalog fonts, double widthFactor = 1.0, System.Drawing.FontStyle fontStyle = System.Drawing.FontStyle.Regular)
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
                    var isWhitespace = IsBreakableMTextWhitespace(paragraph[index]);
                    var end = index + 1;
                    while (end < paragraph.Length && IsBreakableMTextWhitespace(paragraph[end]) == isWhitespace)
                        end++;
                    var token = paragraph[index..end];

                    if (isWhitespace)
                    {
                        pendingWhitespace.Append(token);
                    }
                    else
                    {
                        var candidateWidth = MeasureMTextWrappingWidth(
                            current.ToString() + pendingWhitespace + token, fontName, cjkFontName, height, fonts, widthFactor, fontStyle);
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

        private static bool TryReadMTextVerticalAlignment(
            string value,
            ref int index,
            out MTextInlineVerticalAlignment alignment)
        {
            var start = index;
            while (index < value.Length && char.IsAsciiDigit(value[index]))
                index++;

            var terminated = index < value.Length && value[index] == ';';
            if (!terminated)
            {
                index = start;
                alignment = MTextInlineVerticalAlignment.Baseline;
                return false;
            }

            var valid = index - start == 1 && value[start] is '0' or '1' or '2';
            index++;

            alignment = valid ? (MTextInlineVerticalAlignment)(value[start] - '0') : MTextInlineVerticalAlignment.Baseline;
            return valid;
        }

        private static bool IsMTextCaretEscapedAlignment(string value, int index) =>
            index + 2 < value.Length && value[index] == '^' && value[index + 1] == '\\' && value[index + 2] == 'A';

        private static string StripMTextVerticalAlignment(string value, out bool hasMalformedAlignment)
        {
            hasMalformedAlignment = false;
            if (!value.Contains(@"\A", StringComparison.Ordinal))
                return value;

            StringBuilder? result = null;
            var segmentStart = 0;
            for (var index = 0; index + 1 < value.Length; index++)
            {
                if (IsMTextCaretEscapedAlignment(value, index))
                {
                    result ??= new StringBuilder(value.Length);
                    result.Append(value, segmentStart, index - segmentStart);
                    segmentStart = index + 2;
                    index++;
                    continue;
                }

                if (value[index] == '^')
                {
                    index++;
                    continue;
                }

                if (value[index] != '\\')
                    continue;

                if (value[index + 1] != 'A')
                {
                    index++;
                    continue;
                }

                var end = index + 2;
                hasMalformedAlignment |= !TryReadMTextVerticalAlignment(value, ref end, out _);
                result ??= new StringBuilder(value.Length);
                result.Append(value, segmentStart, index - segmentStart);
                segmentStart = end;
                index = end - 1;
            }

            return result?.Append(value, segmentStart, value.Length - segmentStart).ToString() ?? value;
        }

        private static bool HasUnsupportedMTextFormatting(string value, bool allowVerticalAlignment)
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
                {
                    if (!allowVerticalAlignment)
                        return true;
                    continue;
                }

                if (value[index] != '\\' || index + 1 >= value.Length)
                    continue;

                var next = value[index + 1];
                if (next is '\\' or '{' or '}' or 'P' or 'p' or 'N' or ':' or '~' or 'C' or 'c' or 'H' or 'W' or 'f' or 'F')
                {
                    index++;
                    continue;
                }

                if (TryDecodeUnicodeEscape(value, index + 1, out _, out var unicodeConsumed))
                {
                    index += unicodeConsumed;
                    continue;
                }

                if (TextEncoding.TryDecodeMifEscape(value, index + 1, out _, out var mifConsumed))
                {
                    index += mifConsumed;
                    continue;
                }

                if (allowVerticalAlignment)
                {
                    if (next is 'Q' or 'T' or 'L' or 'l' or 'O' or 'o' or 'K' or 'k')
                    {
                        index++;
                        continue;
                    }

                    if (next == 'S')
                    {
                        var end = index + 2;
                        if (TryReadMTextStack(value, ref end, out _, out _))
                        {
                            index = end - 1;
                            continue;
                        }
                    }

                    if (next == 'A')
                    {
                        var end = index + 2;
                        if (TryReadMTextVerticalAlignment(value, ref end, out _))
                        {
                            index = end - 1;
                            continue;
                        }
                    }
                }

                return true;
            }

            return false;
        }
    }
}
