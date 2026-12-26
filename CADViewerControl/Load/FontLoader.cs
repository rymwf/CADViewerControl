// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Drawing.Text;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text;

using CadViewer3D.Mathematics;

namespace CadViewer3D.Load
{
    internal class FontLoader
    {
        public static bool HasFont(string font, FontCatalog? catalog = null)
        {
            if (catalog?.FindOutlineFamily(font) != null)
                return true;
            return FontCatalog.TryResolveInstalledFamilyName(font, out _);
        }

        public static Font GetFont(string font, float size, FontCatalog? catalog = null)
        {
            return GetFont(font, size, catalog?.FallbackCjk ?? "FangSong", catalog);
        }

        public static Font GetFont(string font, float size, string fallbackFont, FontCatalog? catalog = null)
        {
            if (TryAcquireFontFamily(font, catalog, out var family, out var ownsFamily) ||
                TryAcquireFontFamily(fallbackFont, catalog, out family, out ownsFamily) ||
                TryAcquireFontFamily(catalog?.FallbackCjk ?? "FangSong", catalog, out family, out ownsFamily))
            {
                try
                {
                    return new Font(family!, size, ResolveAvailableFontStyle(family!, FontStyle.Regular));
                }
                finally
                {
                    if (ownsFamily)
                        family!.Dispose();
                }
            }

            return new Font(FontFamily.GenericSansSerif, size);
        }

        private static bool TryAcquireFontFamily(
            string font,
            FontCatalog? catalog,
            out FontFamily? family,
            out bool ownsFamily)
        {
            var fromCatalog = catalog?.FindOutlineFamily(font);
            if (fromCatalog != null)
            {
                family = fromCatalog;
                ownsFamily = false;
                return true;
            }

            if (FontCatalog.TryResolveInstalledFamilyName(font, out var actualName))
            {
                try
                {
                    family = new FontFamily(actualName);
                    ownsFamily = true;
                    return true;
                }
                catch (ArgumentException)
                {
                }
            }

            family = null;
            ownsFamily = false;
            return false;
        }

        private static StrokeFont? GetShapeFont(string fontName, FontCatalog? catalog) =>
            catalog != null ? catalog.FindStrokeFont(fontName) : BundledStrokeFonts.Find(fontName);

        private readonly record struct StrokeFonts(StrokeFont? Primary, StrokeFont? Cjk)
        {
            internal StrokeFont? Select(Rune rune) => Primary?.HasGlyph(rune.Value) == true ? Primary
                : Cjk?.HasGlyph(rune.Value) == true && IsCjkRune(rune) ? Cjk
                : null;

            internal StrokeFont? SingleFace(string text)
            {
                StrokeFont? face = null;
                foreach (var rune in text.EnumerateRunes())
                {
                    var next = Select(rune);
                    if (next == null || (face != null && !ReferenceEquals(face, next)))
                        return null;
                    face = next;
                }
                return face;
            }
        }

        private static StrokeFonts GetStrokeFonts(string primary, string cjk, FontCatalog? catalog) =>
            new(GetShapeFont(primary, catalog), GetShapeFont(cjk, catalog));

        private static string LatinFallback(FontCatalog? catalog) => catalog?.FallbackLatin ?? "Arial";

        private static string CjkFallback(FontCatalog? catalog) => catalog?.FallbackCjk ?? "FangSong";

        private sealed class MeasureContext
        {
            private readonly Bitmap bitmap;
            internal Graphics Graphics { get; }
            internal StringFormat Format { get; }
            internal float DpiScale { get; }

            internal MeasureContext()
            {
                bitmap = new Bitmap(1, 1);
                Graphics = Graphics.FromImage(bitmap);
                Format = (StringFormat)StringFormat.GenericTypographic.Clone();
                Format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                DpiScale = 72f / Graphics.DpiX;
            }
        }

        [ThreadStatic]
        private static MeasureContext? threadMeasureContext;

        private static MeasureContext GetThreadMeasureContext() => threadMeasureContext ??= new MeasureContext();

        private static readonly Lazy<Encoding?> Win1252Encoding = new(() =>
        {
            try
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                return CodePagesEncodingProvider.Instance.GetEncoding(1252);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
            {
                return null;
            }
        });

        private static string MapOutlineText(string text)
        {
            var hasHighControl = false;
            foreach (var ch in text)
            {
                if (ch is >= '\u007F' and <= '\u009F')
                {
                    hasHighControl = true;
                    break;
                }
            }
            if (!hasHighControl)
                return text;

            var encoding = Win1252Encoding.Value;
            var builder = new StringBuilder(text.Length);
            var singleByte = new byte[1];
            foreach (var ch in text)
            {
                if (ch == '\u007F')
                {
                    builder.Append('\u00B0');
                }
                else if (ch is >= '\u0080' and <= '\u009F' && encoding != null)
                {
                    singleByte[0] = (byte)ch;
                    builder.Append(encoding.GetString(singleByte));
                }
                else
                {
                    builder.Append(ch);
                }
            }
            return builder.ToString();
        }


        //return 2d vertex positions
        public static float[] GetFontPath(string text, string fontName, float size)
        {
            using var font = GetFont(fontName, size);

            using GraphicsPath path = new GraphicsPath();
            path.AddString(
                text,                  // 文本
                font.FontFamily,              // 字体
                (int)font.Style,              // 字体样式
                font.Size,                    // 大小
                new Point(0, 0),              // 位置
                StringFormat.GenericDefault   // 格式
            );

            NormalizeToBaseline(path, font.FontFamily, font.Style, font.Size);
            return TriangulatePath(path);
        }

        public static float[] GetFontPath(string text, string latinFontName, string cjkFontName, float size, bool vertical = false, FontCatalog? fonts = null)
        {
            return GetFontGeometry(text, latinFontName, cjkFontName, size, vertical, fonts).OutlineTriangles;
        }

        internal readonly record struct FontGeometry(float[] OutlineTriangles, float[] ShapeLineSegments);

        internal static FontGeometry GetFontGeometry(
            string text,
            string latinFontName,
            string cjkFontName,
            float size,
            bool vertical = false,
            FontCatalog? fonts = null,
            FontStyle fontStyle = FontStyle.Regular,
            float tracking = 1f)
        {
            using var shapePath = new GraphicsPath();
            using var outlinePath = BuildMixedTextPath(text, latinFontName, cjkFontName, size, out _, vertical, shapePath, fonts, fontStyle, tracking);
            return new FontGeometry(TriangulatePath(outlinePath), GetLineSegments(shapePath));
        }

        private static float[] TriangulatePath(GraphicsPath path)
        {
            if (path.PointCount < 3)
                return [];

            // Round caps and TrueType outlines are cubics. PathPoints holds the control
            // polygon, so tessellating it directly pulls a cap toward a distant endpoint
            // (the SHX "p" bowl then meets the stem ends). Flatten samples the curve.
            path.Flatten(null, 0.05f);
            var points = path.PathPoints;
            var types = path.PathTypes;
            List<List<PointF>> subPaths = [];
            List<PointF> temp = [];
            for (int i = 0; i < points.Length; i++)
            {
                var p = points[i];
                temp.Add(p);
                if ((types[i] & (byte)PathPointType.CloseSubpath) != 0)
                {
                    subPaths.Add(temp);
                    temp = new List<PointF>();
                }
            }

            // Font outlines use both contour directions for glyphs and counters.
            Common.Triangulate(subPaths, LibTessDotNet.WindingRule.NonZero, out List<float> vertices);
            return vertices.ToArray();
        }

        private static float[] GetLineSegments(GraphicsPath path)
        {
            if (path.PointCount < 2)
                return [];

            path.Flatten(null, 0.05f);
            var points = path.PathPoints;
            var types = path.PathTypes;
            var vertices = new List<float>();
            PointF figureStart = default;
            PointF previous = default;
            var hasPrevious = false;

            for (var index = 0; index < points.Length; index++)
            {
                var point = points[index];
                var type = (PathPointType)(types[index] & (byte)PathPointType.PathTypeMask);
                if (type == PathPointType.Start)
                {
                    figureStart = previous = point;
                    hasPrevious = true;
                    continue;
                }

                if (!hasPrevious)
                    continue;

                vertices.Add(previous.X);
                vertices.Add(previous.Y);
                vertices.Add(point.X);
                vertices.Add(point.Y);
                previous = point;

                if ((types[index] & (byte)PathPointType.CloseSubpath) != 0)
                {
                    vertices.Add(point.X);
                    vertices.Add(point.Y);
                    vertices.Add(figureStart.X);
                    vertices.Add(figureStart.Y);
                    hasPrevious = false;
                }
            }

            return vertices.ToArray();
        }

        private static void NormalizeToBaseline(GraphicsPath path, FontFamily fontFamily, FontStyle style, float fontSize)
        {
            var emHeight = fontFamily.GetEmHeight(style);
            if (emHeight <= 0)
                return;

            var baseline = fontSize * fontFamily.GetCellAscent(style) / emHeight;
            using var transform = new Matrix(1, 0, 0, -1, 0, baseline);
            path.Transform(transform);
        }

        public static float MeasureWidth(string text, string fontName, float size)
        {
            return MeasureWidth(text, fontName, "FangSong", size);
        }

        public static float MeasureWidth(string text, string latinFontName, string cjkFontName, float size, FontCatalog? catalog = null, FontStyle fontStyle = FontStyle.Regular, float tracking = 1f) =>
            MeasureHorizontalWidth(text, latinFontName, cjkFontName, size, includeInkEdge: true, catalog, fontStyle, tracking);

        internal static float MeasureAdvanceWidth(string text, string fontName, float size) =>
            MeasureAdvanceWidth(text, fontName, "FangSong", size);

        internal static float MeasureAdvanceWidth(string text, string latinFontName, string cjkFontName, float size, FontCatalog? catalog = null, FontStyle fontStyle = FontStyle.Regular, float tracking = 1f) =>
            MeasureHorizontalWidth(text, latinFontName, cjkFontName, size, includeInkEdge: false, catalog, fontStyle, tracking);

        private static float MeasureHorizontalWidth(string text, string latinFontName, string cjkFontName, float size, bool includeInkEdge, FontCatalog? catalog, FontStyle fontStyle = FontStyle.Regular, float tracking = 1f)
        {
            if (string.IsNullOrEmpty(text) || size <= 0)
                return 0;

            var useTracking = Math.Abs(tracking - 1f) > 1e-6f;
            var strokeFonts = GetStrokeFonts(latinFontName, cjkFontName, catalog);
            if (!includeInkEdge && !useTracking && strokeFonts.SingleFace(text) is { } face)
                return face.MeasureAdvance(text, size);

            var effectiveLatinFontName = strokeFonts.Primary != null ? LatinFallback(catalog) : latinFontName;
            using var latinFont = CreateFont(effectiveLatinFontName, size, LatinFallback(catalog), scaleToCapHeight: true, catalog, faceKey: effectiveLatinFontName, fontStyle: fontStyle);
            using var cjkFont = CreateFont(cjkFontName, size, CjkFallback(catalog), scaleToCapHeight: false, catalog, faceKey: cjkFontName, fontStyle: fontStyle);
            var measure = GetThreadMeasureContext();
            var graphics = measure.Graphics;
            var format = measure.Format;

            if (useTracking)
            {
                var trackedAdvance = 0f;
                var hasLastVisible = false;
                var lastTrackedAdvance = 0f;
                var lastInkRight = 0f;
                foreach (var rune in text.EnumerateRunes())
                {
                    var isCjk = IsCjkRune(rune);
                    var strokeFont = strokeFonts.Select(rune);
                    var runeText = rune.ToString();
                    float runeAdvance;
                    float? runeInkRight = null;
                    if (strokeFont != null)
                    {
                        using var runePath = strokeFont.CreatePath(runeText, size, out runeAdvance);
                        if (!Rune.IsWhiteSpace(rune) && runePath.PointCount > 0)
                            runeInkRight = runePath.GetBounds().Right;
                    }
                    else
                    {
                        var outlineRuneText = MapOutlineText(runeText);
                        var font = isCjk ? cjkFont : latinFont;
                        runeAdvance = graphics.MeasureString(outlineRuneText, font, PointF.Empty, format).Width * measure.DpiScale;
                        if (!Rune.IsWhiteSpace(rune))
                        {
                            using var runePath = new GraphicsPath();
                            runePath.AddString(outlineRuneText, font.FontFamily, (int)font.Style, font.Size, PointF.Empty, format);
                            NormalizeToBaseline(runePath, font.FontFamily, font.Style, font.Size);
                            if (runePath.PointCount > 0)
                                runeInkRight = runePath.GetBounds().Right;
                        }
                    }

                    var scaledAdvance = runeAdvance * tracking;
                    trackedAdvance += scaledAdvance;
                    if (runeInkRight.HasValue)
                    {
                        hasLastVisible = true;
                        lastTrackedAdvance = scaledAdvance;
                        lastInkRight = runeInkRight.Value;
                    }
                }

                if (!includeInkEdge || !hasLastVisible)
                    return trackedAdvance;

                return trackedAdvance - lastTrackedAdvance + lastInkRight;
            }

            var advanceWidth = 0f;
            var run = new StringBuilder();
            Font? runFont = null;
            string? runFontName = null;
            StrokeFont? runStrokeFont = null;
            foreach (var rune in text.EnumerateRunes())
            {
                var isCjk = IsCjkRune(rune);
                var strokeFont = strokeFonts.Select(rune);
                var font = isCjk ? cjkFont : latinFont;
                var selectedFontName = isCjk ? cjkFontName : effectiveLatinFontName;
                if (run.Length > 0 && (!ReferenceEquals(runStrokeFont, strokeFont) ||
                    (strokeFont == null && !SameFont(runFont!, font, runFontName!, selectedFontName))))
                    FlushRun();
                runFont ??= font;
                runFontName ??= selectedFontName;
                runStrokeFont = strokeFont;
                run.Append(rune.ToString());
            }
            FlushRun();

            if (!includeInkEdge || !TryMeasureLastVisibleGlyph(text.AsSpan(), latinFont, cjkFont, strokeFonts, size, graphics, format,
                    out var lastGlyphAdvance, out var lastGlyphInkRight))
                return advanceWidth;

            // Retain advances after the final visible glyph while replacing that glyph's advance with its ink edge.
            return advanceWidth - lastGlyphAdvance + lastGlyphInkRight;

            void FlushRun()
            {
                if (run.Length == 0 || runFont == null)
                    return;

                var value = run.ToString();
                if (runStrokeFont != null)
                    advanceWidth += runStrokeFont.MeasureAdvance(value, size);
                else
                {
                    // Use the typographic pen advance, including trailing spaces, rather than constructing outline paths.
                    advanceWidth += graphics.MeasureString(MapOutlineText(value), runFont, PointF.Empty, format).Width * measure.DpiScale;
                }

                run.Clear();
                runFont = null;
                runFontName = null;
            }
        }

        private static bool TryMeasureLastVisibleGlyph(
            ReadOnlySpan<char> remainingText,
            Font latinFont,
            Font cjkFont,
            StrokeFonts strokeFonts,
            float size,
            Graphics graphics,
            StringFormat format,
            out float glyphAdvance,
            out float inkRight)
        {
            while (!remainingText.IsEmpty)
            {
                Rune.DecodeLastFromUtf16(remainingText, out var rune, out var consumed);
                if (consumed <= 0)
                    break;
                remainingText = remainingText[..^consumed];

                if (Rune.IsWhiteSpace(rune))
                    continue;

                if (strokeFonts.Select(rune) is { } strokeFont)
                {
                    using var path = strokeFont.CreatePath(rune.ToString(), size, out glyphAdvance);
                    if (path.PointCount == 0)
                        continue;

                    inkRight = path.GetBounds().Right;
                    return true;
                }

                var font = IsCjkRune(rune) ? cjkFont : latinFont;
                var outlineRune = MapOutlineText(rune.ToString());
                using (var path = new GraphicsPath())
                {
                    path.AddString(
                        outlineRune,
                        font.FontFamily,
                        (int)font.Style,
                        font.Size,
                        PointF.Empty,
                        format);
                    NormalizeToBaseline(path, font.FontFamily, font.Style, font.Size);
                    if (path.PointCount == 0)
                        continue;

                    inkRight = path.GetBounds().Right;
                }

                glyphAdvance = graphics.MeasureString(outlineRune, font, PointF.Empty, format).Width * 72f / graphics.DpiX;
                return true;
            }

            glyphAdvance = 0;
            inkRight = 0;
            return false;
        }

        internal static float MeasureHeight(string text, string latinFontName, string cjkFontName, float size, FontCatalog? catalog = null)
        {
            var (ascent, descent) = MeasureLineMetrics(text, latinFontName, cjkFontName, size, catalog);
            return ascent + descent;
        }

        internal static (float Ascent, float Descent) MeasureLineMetrics(
            string text, string latinFontName, string cjkFontName, float size, FontCatalog? catalog, FontStyle fontStyle = FontStyle.Regular)
        {
            if (string.IsNullOrEmpty(text) || size <= 0)
                return default;

            // Font cell metrics define line height; glyph bounds vary with the actual letters on a line.
            var ascent = 0f;
            var descent = 0f;
            var usesLatinFont = false;
            var usesCjkFont = false;
            var strokeFonts = GetStrokeFonts(latinFontName, cjkFontName, catalog);
            foreach (var rune in text.EnumerateRunes())
            {
                if (strokeFonts.Select(rune) is { } strokeFont)
                {
                    ascent = Math.Max(ascent, strokeFont.GetBaselineAscent(size));
                    descent = Math.Max(descent, strokeFont.GetBaselineDescent(size));
                }
                else if (IsCjkRune(rune))
                    usesCjkFont = true;
                else
                    usesLatinFont = true;
            }

            if (usesLatinFont)
            {
                ascent = Math.Max(ascent, size);
                var effectiveLatinFontName = strokeFonts.Primary != null ? LatinFallback(catalog) : latinFontName;
                using var font = CreateFont(effectiveLatinFontName, size, LatinFallback(catalog), scaleToCapHeight: true, catalog, faceKey: effectiveLatinFontName, fontStyle: fontStyle);
                descent = Math.Max(descent, CellDescent(font));
            }

            if (usesCjkFont)
            {
                using var font = CreateFont(cjkFontName, size, CjkFallback(catalog), scaleToCapHeight: false, catalog, faceKey: cjkFontName, fontStyle: fontStyle);
                ascent = Math.Max(ascent, GetFontBaselineAscent(font));
                descent = Math.Max(descent, CellDescent(font));
            }

            return (ascent, descent);
        }

        public static RectangleF MeasureBounds(string text, string fontName, float size)
        {
            if (string.IsNullOrEmpty(text) || size <= 0)
                return RectangleF.Empty;

            using var font = GetFont(fontName, size);
            using var path = new GraphicsPath();
            path.AddString(
                text,
                font.FontFamily,
                (int)font.Style,
                font.Size,
                new Point(0, 0),
                StringFormat.GenericDefault);
            NormalizeToBaseline(path, font.FontFamily, font.Style, font.Size);
            return path.GetBounds();
        }

        public static RectangleF MeasureBounds(string text, string latinFontName, string cjkFontName, float size, FontCatalog? catalog = null)
        {
            if (string.IsNullOrEmpty(text) || size <= 0)
                return RectangleF.Empty;

            using var path = BuildMixedTextPath(text, latinFontName, cjkFontName, size, out _, catalog: catalog);
            return path.GetBounds();
        }

        public static float GetBaselineAscent(string text, string latinFontName, string cjkFontName, float size, FontCatalog? catalog = null) =>
            MeasureLineMetrics(text, latinFontName, cjkFontName, size, catalog).Ascent;

        public readonly record struct VerticalGlyphMetrics(float AdvanceY, float MinX, float MaxX, float MinY, float MaxY);

        // True when the primary face uses strokes rather than filled outlines.
        public static bool UsesShapeFont(string fontName, FontCatalog? catalog = null) =>
            GetShapeFont(fontName, catalog) != null;

        // Distance from the baseline down to the font's descender line.
        // Shape fonts use the SHX header below. Outline fonts use the cell descent at the
        // em size used to draw the glyphs (Latin capitals scaled to the text height, CJK at one em).
        public static float GetBaselineDescent(string text, string latinFontName, string cjkFontName, float size, FontCatalog? catalog = null, FontStyle fontStyle = FontStyle.Regular)
        {
            if (size <= 0)
                return 0;

            if (!string.IsNullOrEmpty(text))
                return MeasureLineMetrics(text, latinFontName, cjkFontName, size, catalog, fontStyle).Descent;

            var shapeFont = GetShapeFont(latinFontName, catalog);
            if (shapeFont != null)
                return shapeFont.GetBaselineDescent(size);

            using var font = CreateFont(latinFontName, size, LatinFallback(catalog), scaleToCapHeight: true, catalog, faceKey: latinFontName, fontStyle: fontStyle);
            return CellDescent(font);
        }

        // Single spacing between top-to-bottom columns, before LineSpacingFactor.
        // Shape fonts use the SHX header body (above + below). Outline fonts use one text height.
        public static float GetVerticalColumnSpacing(string fontName, float size, FontCatalog? catalog = null)
        {
            if (size <= 0)
                return 0;

            var shapeFont = GetShapeFont(fontName, catalog);
            return shapeFont != null ? shapeFont.GetLineSpacing(size) : size;
        }

        // Origin is the point the glyph is drawn from. Shape glyphs put the top center there
        // and AdvanceY is the shape cursor. Outline glyphs keep a baseline origin; callers
        // that stack them one em at a time do not use this method.
        public static VerticalGlyphMetrics MeasureVerticalGlyph(string text, string latinFontName, string cjkFontName, float size, FontCatalog? catalog = null)
        {
            if (GetStrokeFonts(latinFontName, cjkFontName, catalog).SingleFace(text) is { } strokeFont)
            {
                var shape = strokeFont.MeasureVerticalGlyph(text, size);
                return new VerticalGlyphMetrics(shape.AdvanceY, shape.MinX, shape.MaxX, shape.MinY, shape.MaxY);
            }

            using var path = BuildMixedTextPath(text, latinFontName, cjkFontName, size, out _, out var advanceY, vertical: true, catalog: catalog);
            var stepY = advanceY != 0 ? advanceY : -size;
            if (path.PointCount == 0)
                return new VerticalGlyphMetrics(stepY, 0, 0, stepY, 0);

            var bounds = path.GetBounds();
            return new VerticalGlyphMetrics(stepY, bounds.Left, bounds.Right, bounds.Top, bounds.Bottom);
        }

        private static float GetFontBaselineAscent(Font font)
        {
            var emHeight = font.FontFamily.GetEmHeight(font.Style);
            return emHeight > 0
                ? font.Size * font.FontFamily.GetCellAscent(font.Style) / emHeight
                : 0;
        }

        private static float CellDescent(Font font)
        {
            var emHeight = font.FontFamily.GetEmHeight(font.Style);
            return emHeight > 0
                ? font.Size * font.FontFamily.GetCellDescent(font.Style) / emHeight
                : 0;
        }

        private static GraphicsPath BuildMixedTextPath(
            string text,
            string latinFontName,
            string cjkFontName,
            float size,
            out float advanceWidth,
            bool vertical = false,
            GraphicsPath? shapePath = null,
            FontCatalog? catalog = null,
            FontStyle fontStyle = FontStyle.Regular,
            float tracking = 1f) =>
            BuildMixedTextPath(text, latinFontName, cjkFontName, size, out advanceWidth, out _, vertical, shapePath, catalog, fontStyle, tracking);

        private static GraphicsPath BuildMixedTextPath(
            string text,
            string latinFontName,
            string cjkFontName,
            float size,
            out float advanceWidth,
            out float advanceY,
            bool vertical = false,
            GraphicsPath? shapePath = null,
            FontCatalog? catalog = null,
            FontStyle fontStyle = FontStyle.Regular,
            float tracking = 1f)
        {
            var path = new GraphicsPath();
            advanceWidth = 0;
            advanceY = 0;
            if (string.IsNullOrEmpty(text) || size <= 0)
                return path;

            var useTracking = Math.Abs(tracking - 1f) > 1e-6f;
            var strokeFonts = GetStrokeFonts(latinFontName, cjkFontName, catalog);
            if (!useTracking && strokeFonts.SingleFace(text) is { } strokeFace)
            {
                using var stroke = strokeFace.CreatePath(text, size, out advanceWidth, vertical);
                if (stroke.PointCount > 0)
                    (shapePath ?? path).AddPath(stroke, false);
                if (vertical)
                    advanceY = strokeFace.MeasureVerticalGlyph(text, size).AdvanceY;
                return path;
            }

            var effectiveLatinFontName = strokeFonts.Primary != null ? LatinFallback(catalog) : latinFontName;
            using var latinFont = CreateFont(effectiveLatinFontName, size, LatinFallback(catalog), scaleToCapHeight: true, catalog, faceKey: effectiveLatinFontName, fontStyle: fontStyle);
            using var cjkFont = CreateFont(cjkFontName, size, CjkFallback(catalog), scaleToCapHeight: false, catalog, faceKey: cjkFontName, fontStyle: fontStyle);
            var measure = GetThreadMeasureContext();
            var graphics = measure.Graphics;
            var format = measure.Format;

            if (vertical)
            {
                var offsetY = 0f;
                foreach (var rune in text.EnumerateRunes())
                {
                    var isCjk = IsCjkRune(rune);
                    var strokeFont = strokeFonts.Select(rune);
                    var runeText = rune.ToString();
                    if (strokeFont != null)
                    {
                        using var strokeSegment = strokeFont.CreatePath(runeText, size, out _, vertical: true);
                        var segAdvanceY = strokeFont.MeasureVerticalGlyph(runeText, size).AdvanceY;
                        if (strokeSegment.PointCount > 0)
                        {
                            using var transform = new Matrix();
                            transform.Translate(0, offsetY);
                            strokeSegment.Transform(transform);
                            (shapePath ?? path).AddPath(strokeSegment, false);
                        }
                        offsetY += segAdvanceY;
                        continue;
                    }

                    if (Rune.IsWhiteSpace(rune))
                    {
                        offsetY -= size;
                        continue;
                    }

                    var runeFont = isCjk ? cjkFont : latinFont;
                    var outlineRune = MapOutlineText(runeText);
                    using var runeSegment = new GraphicsPath();
                    runeSegment.AddString(
                        outlineRune,
                        runeFont.FontFamily,
                        (int)runeFont.Style,
                        runeFont.Size,
                        PointF.Empty,
                        format);
                    NormalizeToBaseline(runeSegment, runeFont.FontFamily, runeFont.Style, runeFont.Size);
                    if (runeSegment.PointCount > 0)
                    {
                        var bounds = runeSegment.GetBounds();
                        var centerShiftX = -(bounds.Left + bounds.Right) * 0.5f;
                        var ascent = ReferenceEquals(runeFont, cjkFont) ? GetFontBaselineAscent(runeFont) : size;
                        using var shift = new Matrix();
                        shift.Translate(centerShiftX, offsetY - ascent);
                        runeSegment.Transform(shift);
                        path.AddPath(runeSegment, false);
                    }
                    offsetY -= size;
                }

                advanceY = offsetY;
                return path;
            }

            if (useTracking)
            {
                var trackedOffsetX = 0f;
                foreach (var rune in text.EnumerateRunes())
                {
                    var isCjk = IsCjkRune(rune);
                    var strokeFont = strokeFonts.Select(rune);
                    var runeText = rune.ToString();
                    if (strokeFont != null)
                    {
                        using var strokeSegment = strokeFont.CreatePath(runeText, size, out var strokeAdvance, vertical: false);
                        if (strokeSegment.PointCount > 0)
                        {
                            using var transform = new Matrix();
                            transform.Translate(trackedOffsetX, 0);
                            strokeSegment.Transform(transform);
                            (shapePath ?? path).AddPath(strokeSegment, false);
                        }
                        trackedOffsetX += strokeAdvance * tracking;
                        continue;
                    }

                    var trackedFont = isCjk ? cjkFont : latinFont;
                    var outlineRune = MapOutlineText(runeText);
                    using var systemFontSegment = new GraphicsPath();
                    systemFontSegment.AddString(
                        outlineRune,
                        trackedFont.FontFamily,
                        (int)trackedFont.Style,
                        trackedFont.Size,
                        new PointF(trackedOffsetX, 0),
                        format);
                    NormalizeToBaseline(systemFontSegment, trackedFont.FontFamily, trackedFont.Style, trackedFont.Size);

                    if (systemFontSegment.PointCount > 0)
                        path.AddPath(systemFontSegment, false);
                    trackedOffsetX += graphics.MeasureString(outlineRune, trackedFont, PointF.Empty, format).Width * measure.DpiScale * tracking;
                }

                advanceWidth = trackedOffsetX;
                return path;
            }

            var run = new StringBuilder();
            Font? runFont = null;
            string? runFontName = null;
            StrokeFont? runStrokeFont = null;
            var offsetX = 0f;
            foreach (var rune in text.EnumerateRunes())
            {
                var isCjk = IsCjkRune(rune);
                var strokeFont = strokeFonts.Select(rune);
                var font = isCjk ? cjkFont : latinFont;
                var selectedFontName = isCjk ? cjkFontName : effectiveLatinFontName;
                if (run.Length > 0 && (!ReferenceEquals(runStrokeFont, strokeFont) ||
                    (strokeFont == null && !SameFont(runFont!, font, runFontName!, selectedFontName))))
                    FlushRun();
                runFont ??= font;
                runFontName ??= selectedFontName;
                runStrokeFont = strokeFont;
                run.Append(rune.ToString());
            }
            FlushRun();
            advanceWidth = offsetX;
            return path;

            void FlushRun()
            {
                if (run.Length == 0 || runFont == null)
                    return;

                var value = run.ToString();
                if (runStrokeFont != null)
                {
                    using var strokeSegment = runStrokeFont.CreatePath(value, size, out var strokeAdvance, vertical: false);
                    if (strokeSegment.PointCount > 0)
                    {
                        using var transform = new Matrix();
                        transform.Translate(offsetX, 0);
                        strokeSegment.Transform(transform);
                        (shapePath ?? path).AddPath(strokeSegment, false);
                    }
                    offsetX += strokeAdvance;
                    run.Clear();
                    runFont = null;
                    runFontName = null;
                    runStrokeFont = null;
                    return;
                }

                var outlineValue = MapOutlineText(value);
                using var systemFontSegment = new GraphicsPath();
                systemFontSegment.AddString(
                    outlineValue,
                    runFont.FontFamily,
                    (int)runFont.Style,
                    runFont.Size,
                    new PointF(offsetX, 0),
                    format);
                NormalizeToBaseline(systemFontSegment, runFont.FontFamily, runFont.Style, runFont.Size);

                // Whitespace runs have an advance but no outline; GDI+ rejects adding an empty path.
                if (systemFontSegment.PointCount > 0)
                    path.AddPath(systemFontSegment, false);
                // MeasureString returns device pixels; AddString path coordinates use 1/72-inch world units.
                offsetX += graphics.MeasureString(outlineValue, runFont, PointF.Empty, format).Width * measure.DpiScale;
                run.Clear();
                runFont = null;
                runFontName = null;
            }
        }

        private static Font CreateFont(
            string fontName,
            float size,
            string fallbackFont,
            bool scaleToCapHeight,
            FontCatalog? catalog = null,
            string? faceKey = null,
            FontStyle fontStyle = FontStyle.Regular)
        {
            if (!TryAcquireFontFamily(fontName, catalog, out var family, out var ownsFamily) &&
                !TryAcquireFontFamily(fallbackFont, catalog, out family, out ownsFamily) &&
                !TryAcquireFontFamily(CjkFallback(catalog), catalog, out family, out ownsFamily))
            {
                return new Font(FontFamily.GenericSansSerif, size, ResolveAvailableFontStyle(FontFamily.GenericSansSerif, fontStyle));
            }

            try
            {
                var emSize = scaleToCapHeight ? EmSizeForCapHeight(family!, size, faceKey ?? fontName, catalog) : size;
                var resolvedStyle = ResolveAvailableFontStyle(family!, fontStyle);
                if (!family!.IsStyleAvailable(resolvedStyle))
                    return new Font(FontFamily.GenericSansSerif, size, ResolveAvailableFontStyle(FontFamily.GenericSansSerif, fontStyle));
                return new Font(family, emSize, resolvedStyle);
            }
            finally
            {
                if (ownsFamily)
                    family!.Dispose();
            }
        }

        private static FontStyle ResolveAvailableFontStyle(FontFamily family, FontStyle requested)
        {
            if (family.IsStyleAvailable(requested))
                return requested;
            if ((requested & FontStyle.Bold) != 0 && family.IsStyleAvailable(FontStyle.Bold))
                return FontStyle.Bold;
            if ((requested & FontStyle.Italic) != 0 && family.IsStyleAvailable(FontStyle.Italic))
                return FontStyle.Italic;
            if (family.IsStyleAvailable(FontStyle.Regular))
                return FontStyle.Regular;
            if (family.IsStyleAvailable(FontStyle.Bold))
                return FontStyle.Bold;
            if (family.IsStyleAvailable(FontStyle.Italic))
                return FontStyle.Italic;
            if (family.IsStyleAvailable(FontStyle.Bold | FontStyle.Italic))
                return FontStyle.Bold | FontStyle.Italic;
            return FontStyle.Regular;
        }

        // DXF text height is the capital height. GDI font size is the em square, so Latin
        // TrueType glyphs are scaled until "H" is one text height tall.
        private static float EmSizeForCapHeight(FontFamily family, float capHeight, string faceKey, FontCatalog? catalog)
        {
            var fraction = CapHeightFraction(family, faceKey, catalog);
            return fraction > 0 ? capHeight / fraction : capHeight;
        }

        private static readonly Dictionary<string, float> CapHeightFractions = new(StringComparer.OrdinalIgnoreCase);
        private static readonly object CapHeightFractionLock = new();

        private static float CapHeightFraction(FontFamily family, string faceKey, FontCatalog? catalog)
        {
            var isPrivateFont = catalog?.IsPrivateFont(faceKey) == true;
            if (isPrivateFont && catalog!.TryGetPrivateFontCapHeightFraction(faceKey, out var privateCached))
                return privateCached;

            var cacheKey = family.Name;
            lock (CapHeightFractionLock)
            {
                if (!isPrivateFont && CapHeightFractions.TryGetValue(cacheKey, out var cached))
                    return cached;

                using var path = new GraphicsPath();
                var format = GetThreadMeasureContext().Format;
                var style = ResolveAvailableFontStyle(family, FontStyle.Regular);
                path.AddString("H", family, (int)style, 100f, PointF.Empty, format);
                NormalizeToBaseline(path, family, style, 100f);
                var fraction = path.PointCount == 0 ? 0f : path.GetBounds().Bottom / 100f;
                if (fraction < 0.2f || fraction > 1.2f)
                    fraction = 0.7f;
                if (isPrivateFont)
                    catalog!.CachePrivateFontCapHeightFraction(faceKey, fraction);
                else
                    CapHeightFractions[cacheKey] = fraction;
                return fraction;
            }
        }

        private static bool SameFont(Font left, Font right, string leftFaceKey, string rightFaceKey) =>
            string.Equals(leftFaceKey, rightFaceKey, StringComparison.OrdinalIgnoreCase) &&
            left.Style == right.Style;

        private static bool IsCjkRune(Rune rune)
        {
            var value = rune.Value;
            return value is >= 0x2E80 and <= 0x2EFF or
                   >= 0x2F00 and <= 0x2FDF or
                   >= 0x3000 and <= 0x303F or
                   >= 0x3040 and <= 0x30FF or
                   >= 0x3100 and <= 0x312F or
                   >= 0x3130 and <= 0x318F or
                   >= 0x31A0 and <= 0x31BF or
                   >= 0x31F0 and <= 0x31FF or
                   >= 0x3200 and <= 0x33FF or
                   >= 0x3400 and <= 0x4DBF or
                   >= 0x4E00 and <= 0x9FFF or
                   >= 0xA960 and <= 0xA97F or
                   >= 0xAC00 and <= 0xD7FF or
                   >= 0xF900 and <= 0xFAFF or
                   >= 0xFE30 and <= 0xFE4F or
                   >= 0xFF01 and <= 0xFF60 or
                   >= 0xFF66 and <= 0xFF9D or
                   >= 0xFFE0 and <= 0xFFE6 or
                   >= 0x20000 and <= 0x3134F;
        }
    }
}


