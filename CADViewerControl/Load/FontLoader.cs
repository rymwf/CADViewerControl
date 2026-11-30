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
            using var fonts = new InstalledFontCollection();
            return FindFontFamily(fonts, font) != null;
        }

        public static Font GetFont(string font, float size, FontCatalog? catalog = null)
        {
            return GetFont(font, size, catalog?.FallbackCjk ?? "FangSong", catalog);
        }

        public static Font GetFont(string font, float size, string fallbackFont, FontCatalog? catalog = null)
        {
            using var fonts = new InstalledFontCollection();
            var family = FindFontFamily(fonts, font, catalog)
                ?? FindFontFamily(fonts, fallbackFont, catalog)
                ?? FindFontFamily(fonts, catalog?.FallbackCjk ?? "FangSong", catalog);
            return family == null
                ? new Font(FontFamily.GenericSansSerif, size)
                : new Font(family, size);
        }

        private static FontFamily? FindFontFamily(InstalledFontCollection fonts, string font, FontCatalog? catalog = null)
        {
            var fromCatalog = catalog?.FindOutlineFamily(font);
            if (fromCatalog != null)
                return fromCatalog;

            foreach (var family in fonts.Families)
            {
                if (string.Equals(family.Name, font, StringComparison.OrdinalIgnoreCase))
                    return family;
            }

            foreach (var aliasGroup in FontFamilyAliases.Groups)
            {
                if (!aliasGroup.Any(alias => string.Equals(alias, font, StringComparison.OrdinalIgnoreCase)))
                    continue;

                foreach (var family in fonts.Families)
                {
                    if (aliasGroup.Any(alias => string.Equals(family.Name, alias, StringComparison.OrdinalIgnoreCase)))
                        return family;
                }
            }

            return null;
        }

        private static EmbeddedShxFont.Unifont? GetShapeFont(string latinFontName, FontCatalog? catalog)
        {
            if (catalog != null && catalog.TryGetUnifont(latinFontName, out var font))
                return font;
            return EmbeddedShxFont.CanRender(latinFontName) ? EmbeddedShxFont.Embedded : null;
        }

        private static string LatinFallback(FontCatalog? catalog) => catalog?.FallbackLatin ?? "Arial";

        private static string CjkFallback(FontCatalog? catalog) => catalog?.FallbackCjk ?? "FangSong";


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
            FontCatalog? fonts = null)
        {
            using var shapePath = new GraphicsPath();
            using var outlinePath = BuildMixedTextPath(text, latinFontName, cjkFontName, size, out _, vertical, shapePath, fonts);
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
            List<List<PointF>> subPaths = [];
            List<PointF> temp = [];
            for (int i = 0; i < path.PathPoints.Length; i++)
            {
                var p = path.PathPoints[i];
                temp.Add(p);
                if ((path.PathTypes[i] & (byte)PathPointType.CloseSubpath) != 0)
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

        public static float MeasureWidth(string text, string latinFontName, string cjkFontName, float size, FontCatalog? catalog = null)
        {
            if (string.IsNullOrEmpty(text) || size <= 0)
                return 0;

            var shapeFont = GetShapeFont(latinFontName, catalog);
            using var fonts = new InstalledFontCollection();
            var effectiveLatinFontName = shapeFont != null ? LatinFallback(catalog) : latinFontName;
            using var latinFont = CreateFont(fonts, effectiveLatinFontName, size, LatinFallback(catalog), scaleToCapHeight: true, catalog, faceKey: effectiveLatinFontName);
            using var cjkFont = CreateFont(fonts, cjkFontName, size, CjkFallback(catalog), scaleToCapHeight: false, catalog, faceKey: cjkFontName);
            using var bitmap = new Bitmap(1, 1);
            using var graphics = Graphics.FromImage(bitmap);
            using var format = (StringFormat)StringFormat.GenericTypographic.Clone();
            format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;

            var advanceWidth = 0f;
            var run = new StringBuilder();
            Font? runFont = null;
            string? runFontName = null;
            var runUsesShx = false;
            foreach (var rune in text.EnumerateRunes())
            {
                var isCjk = IsCjkRune(rune);
                // Unicode SHX may include CJK glyphs; prefer the shape font whenever it has the code point.
                var usesShx = shapeFont != null && shapeFont.HasGlyph(rune.Value);
                var font = usesShx ? latinFont : (isCjk ? cjkFont : latinFont);
                var selectedFontName = usesShx ? effectiveLatinFontName : isCjk ? cjkFontName : effectiveLatinFontName;
                if (run.Length > 0 && (runUsesShx != usesShx || !SameFont(runFont!, font, runFontName!, selectedFontName)))
                    FlushRun();
                runFont ??= font;
                runFontName ??= selectedFontName;
                runUsesShx = usesShx;
                run.Append(rune.ToString());
            }
            FlushRun();

            if (!TryMeasureLastVisibleGlyph(text.AsSpan(), latinFont, cjkFont, shapeFont, size, graphics, format,
                    out var lastGlyphAdvance, out var lastGlyphInkRight))
                return advanceWidth;

            // Retain advances after the final visible glyph while replacing that glyph's advance with its ink edge.
            return advanceWidth - lastGlyphAdvance + lastGlyphInkRight;

            void FlushRun()
            {
                if (run.Length == 0 || runFont == null)
                    return;

                var value = run.ToString();
                if (runUsesShx && shapeFont != null)
                {
                    using var shxPath = shapeFont.CreatePath(value, size, out var shxAdvance);
                    advanceWidth += shxAdvance;
                }
                else
                {
                    // Use the typographic pen advance, including trailing spaces, rather than constructing outline paths.
                    advanceWidth += graphics.MeasureString(value, runFont, PointF.Empty, format).Width * 72f / graphics.DpiX;
                }

                run.Clear();
                runFont = null;
                runFontName = null;
            }
        }

        internal static float MeasureAdvanceWidth(string text, string fontName, float size) =>
            MeasureAdvanceWidth(text, fontName, "FangSong", size);

        internal static float MeasureAdvanceWidth(string text, string latinFontName, string cjkFontName, float size, FontCatalog? catalog = null)
        {
            if (string.IsNullOrEmpty(text) || size <= 0)
                return 0;

            var shapeFont = GetShapeFont(latinFontName, catalog);
            if (shapeFont != null && UsesShapeGlyph(latinFontName, text, catalog))
            {
                using var shxPath = shapeFont.CreatePath(text, size, out var shxAdvance);
                return shxAdvance;
            }

            using var fonts = new InstalledFontCollection();
            var effectiveLatinFontName = shapeFont != null ? LatinFallback(catalog) : latinFontName;
            using var latinFont = CreateFont(fonts, effectiveLatinFontName, size, LatinFallback(catalog), scaleToCapHeight: true, catalog, faceKey: effectiveLatinFontName);
            using var cjkFont = CreateFont(fonts, cjkFontName, size, CjkFallback(catalog), scaleToCapHeight: false, catalog, faceKey: cjkFontName);
            using var bitmap = new Bitmap(1, 1);
            using var graphics = Graphics.FromImage(bitmap);
            using var format = (StringFormat)StringFormat.GenericTypographic.Clone();
            format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;

            var advanceWidth = 0f;
            var run = new StringBuilder();
            Font? runFont = null;
            string? runFontName = null;
            var runUsesShx = false;
            foreach (var rune in text.EnumerateRunes())
            {
                var isCjk = IsCjkRune(rune);
                var usesShx = shapeFont != null && shapeFont.HasGlyph(rune.Value);
                var font = usesShx ? latinFont : (isCjk ? cjkFont : latinFont);
                var selectedFontName = usesShx ? effectiveLatinFontName : isCjk ? cjkFontName : effectiveLatinFontName;
                if (run.Length > 0 && (runUsesShx != usesShx || !SameFont(runFont!, font, runFontName!, selectedFontName)))
                    FlushRun();
                runFont ??= font;
                runFontName ??= selectedFontName;
                runUsesShx = usesShx;
                run.Append(rune.ToString());
            }
            FlushRun();
            return advanceWidth;

            void FlushRun()
            {
                if (run.Length == 0 || runFont == null)
                    return;

                var value = run.ToString();
                if (runUsesShx && shapeFont != null)
                {
                    using var shxPath = shapeFont.CreatePath(value, size, out var shxAdvance);
                    advanceWidth += shxAdvance;
                }
                else
                {
                    // Use the typographic pen advance, including trailing spaces, rather than constructing outline paths.
                    advanceWidth += graphics.MeasureString(value, runFont, PointF.Empty, format).Width * 72f / graphics.DpiX;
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
            EmbeddedShxFont.Unifont? shapeFont,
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

                var isCjk = IsCjkRune(rune);
                var usesShx = shapeFont != null && shapeFont.HasGlyph(rune.Value);
                if (usesShx && shapeFont != null)
                {
                    using var path = shapeFont.CreatePath(rune.ToString(), size, out glyphAdvance);
                    if (path.PointCount == 0)
                        continue;

                    inkRight = path.GetBounds().Right;
                    return true;
                }

                var font = isCjk ? cjkFont : latinFont;
                using (var path = new GraphicsPath())
                {
                    path.AddString(
                        rune.ToString(),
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

                glyphAdvance = graphics.MeasureString(rune.ToString(), font, PointF.Empty, format).Width * 72f / graphics.DpiX;
                return true;
            }

            glyphAdvance = 0;
            inkRight = 0;
            return false;
        }

        internal static float MeasureHeight(string text, string latinFontName, string cjkFontName, float size, FontCatalog? catalog = null)
        {
            if (string.IsNullOrEmpty(text) || size <= 0)
                return 0;

            // Font cell metrics define line height; glyph bounds vary with the actual letters on a line.
            var usesShapeGlyphs = false;
            var usesLatinFont = false;
            var usesCjkFont = false;
            var shapeFont = GetShapeFont(latinFontName, catalog);
            var effectiveLatinFontName = shapeFont != null ? LatinFallback(catalog) : latinFontName;
            foreach (var rune in text.EnumerateRunes())
            {
                if (shapeFont != null && shapeFont.HasGlyph(rune.Value))
                    usesShapeGlyphs = true;
                else if (IsCjkRune(rune))
                    usesCjkFont = true;
                else
                    usesLatinFont = true;
            }

            var ascent = usesShapeGlyphs && shapeFont != null ? shapeFont.GetBaselineAscent(size) : 0;
            var descent = usesShapeGlyphs && shapeFont != null ? shapeFont.GetBaselineDescent(size) : 0;
            if (usesLatinFont)
            {
                ascent = Math.Max(ascent, size);
                using var fonts = new InstalledFontCollection();
                using var font = CreateFont(fonts, effectiveLatinFontName, size, LatinFallback(catalog), scaleToCapHeight: true, catalog, faceKey: effectiveLatinFontName);
                descent = Math.Max(descent, CellDescent(font));
            }

            if (usesCjkFont)
            {
                using var fonts = new InstalledFontCollection();
                using var font = CreateFont(fonts, cjkFontName, size, CjkFallback(catalog), scaleToCapHeight: false, catalog, faceKey: cjkFontName);
                ascent = Math.Max(ascent, GetFontBaselineAscent(font));
                descent = Math.Max(descent, CellDescent(font));
            }

            return ascent + descent;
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

        public static float GetBaselineAscent(string text, string latinFontName, string cjkFontName, float size, FontCatalog? catalog = null)
        {
            if (string.IsNullOrEmpty(text) || size <= 0)
                return 0;

            var shapeFont = GetShapeFont(latinFontName, catalog);
            var usesShapeGlyphs = false;
            var usesLatinFont = false;
            var usesCjkFont = false;
            foreach (var rune in text.EnumerateRunes())
            {
                if (shapeFont != null && shapeFont.HasGlyph(rune.Value))
                    usesShapeGlyphs = true;
                else if (IsCjkRune(rune))
                    usesCjkFont = true;
                else
                    usesLatinFont = true;
            }

            var ascent = usesShapeGlyphs && shapeFont != null ? shapeFont.GetBaselineAscent(size) : 0;
            if (!usesLatinFont && !usesCjkFont)
                return ascent;

            // TrueType text height is the capital height. Top attachment sits on that
            // cap line, so the baseline is one text height below the insertion point.
            if (usesLatinFont)
                ascent = Math.Max(ascent, size);

            using var fonts = new InstalledFontCollection();

            if (usesCjkFont)
            {
                using var font = CreateFont(fonts, cjkFontName, size, CjkFallback(catalog), scaleToCapHeight: false, catalog, faceKey: cjkFontName);
                ascent = Math.Max(ascent, GetFontBaselineAscent(font));
            }

            return ascent;
        }

        public readonly record struct VerticalGlyphMetrics(float AdvanceY, float MinX, float MaxX, float MinY, float MaxY);

        // True when this font is drawn by an SHX shape engine. Outline fonts stay on their own metrics.
        public static bool UsesShapeFont(string fontName, FontCatalog? catalog = null) =>
            GetShapeFont(fontName, catalog) != null;

        // Distance from the baseline down to the font's descender line.
        // Shape fonts use the SHX header below. Outline fonts use the cell descent at the
        // em size used to draw the glyphs (Latin capitals scaled to the text height, CJK at one em).
        public static float GetBaselineDescent(string text, string latinFontName, string cjkFontName, float size, FontCatalog? catalog = null)
        {
            if (size <= 0)
                return 0;

            var shapeFont = GetShapeFont(latinFontName, catalog);
            if (shapeFont != null)
                return shapeFont.GetBaselineDescent(size);

            var cjkOnly = !string.IsNullOrEmpty(text);
            if (cjkOnly)
            {
                foreach (var rune in text.EnumerateRunes())
                {
                    if (!IsCjkRune(rune))
                    {
                        cjkOnly = false;
                        break;
                    }
                }
            }

            using var fonts = new InstalledFontCollection();
            using var font = cjkOnly
                ? CreateFont(fonts, cjkFontName, size, CjkFallback(catalog), scaleToCapHeight: false, catalog, faceKey: cjkFontName)
                : CreateFont(fonts, latinFontName, size, LatinFallback(catalog), scaleToCapHeight: true, catalog, faceKey: latinFontName);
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
            if (UsesShapeGlyph(latinFontName, text, catalog))
            {
                var shapeFont = GetShapeFont(latinFontName, catalog)!;
                var shape = shapeFont.MeasureVerticalGlyph(text, size);
                return new VerticalGlyphMetrics(shape.AdvanceY, shape.MinX, shape.MaxX, shape.MinY, shape.MaxY);
            }

            using var path = BuildMixedTextPath(text, latinFontName, cjkFontName, size, out _, vertical: true, catalog: catalog);
            if (path.PointCount == 0)
                return new VerticalGlyphMetrics(-size, 0, 0, -size, 0);

            var bounds = path.GetBounds();
            return new VerticalGlyphMetrics(-size, bounds.Left, bounds.Right, bounds.Top, bounds.Bottom);
        }

        private static bool UsesShapeGlyph(string fontName, string text, FontCatalog? catalog = null)
        {
            var shapeFont = GetShapeFont(fontName, catalog);
            if (shapeFont == null || string.IsNullOrEmpty(text))
                return false;

            foreach (var rune in text.EnumerateRunes())
            {
                if (!shapeFont.HasGlyph(rune.Value))
                    return false;
            }

            return true;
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
            FontCatalog? catalog = null)
        {
            var path = new GraphicsPath();
            advanceWidth = 0;
            if (string.IsNullOrEmpty(text) || size <= 0)
                return path;

            using var fonts = new InstalledFontCollection();
            var shapeFont = GetShapeFont(latinFontName, catalog);
            var effectiveLatinFontName = shapeFont != null ? LatinFallback(catalog) : latinFontName;
            using var latinFont = CreateFont(fonts, effectiveLatinFontName, size, LatinFallback(catalog), scaleToCapHeight: true, catalog, faceKey: effectiveLatinFontName);
            using var cjkFont = CreateFont(fonts, cjkFontName, size, CjkFallback(catalog), scaleToCapHeight: false, catalog, faceKey: cjkFontName);
            using var bitmap = new Bitmap(1, 1);
            using var graphics = Graphics.FromImage(bitmap);
            using var format = (StringFormat)StringFormat.GenericTypographic.Clone();
            format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;

            var run = new StringBuilder();
            Font? runFont = null;
            string? runFontName = null;
            var runUsesShx = false;
            var offsetX = 0f;
            foreach (var rune in text.EnumerateRunes())
            {
                var isCjk = IsCjkRune(rune);
                var usesShx = shapeFont != null && shapeFont.HasGlyph(rune.Value);
                var font = usesShx ? latinFont : (isCjk ? cjkFont : latinFont);
                var selectedFontName = usesShx ? effectiveLatinFontName : isCjk ? cjkFontName : effectiveLatinFontName;
                if (run.Length > 0 && (runUsesShx != usesShx || !SameFont(runFont!, font, runFontName!, selectedFontName)))
                    FlushRun();
                runFont ??= font;
                runFontName ??= selectedFontName;
                runUsesShx = usesShx;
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
                if (runUsesShx && shapeFont != null)
                {
                    using var shxSegment = shapeFont.CreatePath(value, size, out var shxAdvance, vertical);
                    if (shxSegment.PointCount > 0)
                    {
                        using var transform = new Matrix();
                        transform.Translate(offsetX, 0);
                        shxSegment.Transform(transform);
                        (shapePath ?? path).AddPath(shxSegment, false);
                    }
                    offsetX += shxAdvance;
                    run.Clear();
                    runFont = null;
                    runFontName = null;
                    runUsesShx = false;
                    return;
                }

                using var systemFontSegment = new GraphicsPath();
                systemFontSegment.AddString(
                    value,
                    runFont.FontFamily,
                    (int)runFont.Style,
                    runFont.Size,
                    new PointF(offsetX, 0),
                    format);
                NormalizeToBaseline(systemFontSegment, runFont.FontFamily, runFont.Style, runFont.Size);
                if (vertical)
                {
                    // Shape fonts hang from the top center. Outline glyphs have no code 14,
                    // so the cap line (Latin) or cell top (CJK) is moved to y = 0 instead.
                    var ascent = ReferenceEquals(runFont, cjkFont) ? GetFontBaselineAscent(runFont) : size;
                    using var shift = new Matrix();
                    shift.Translate(0, -ascent);
                    systemFontSegment.Transform(shift);
                }

                // Whitespace runs have an advance but no outline; GDI+ rejects adding an empty path.
                if (systemFontSegment.PointCount > 0)
                    path.AddPath(systemFontSegment, false);
                // MeasureString returns device pixels; AddString path coordinates use 1/72-inch world units.
                offsetX += graphics.MeasureString(value, runFont, PointF.Empty, format).Width * 72f / graphics.DpiX;
                run.Clear();
                runFont = null;
                runFontName = null;
            }
        }

        private static Font CreateFont(
            InstalledFontCollection fonts,
            string fontName,
            float size,
            string fallbackFont,
            bool scaleToCapHeight,
            FontCatalog? catalog = null,
            string? faceKey = null)
        {
            var family = FindFontFamily(fonts, fontName, catalog)
                ?? FindFontFamily(fonts, fallbackFont, catalog)
                ?? FindFontFamily(fonts, CjkFallback(catalog), catalog);
            if (family == null)
                return new Font(FontFamily.GenericSansSerif, size);

            var emSize = scaleToCapHeight ? EmSizeForCapHeight(family, size, faceKey ?? fontName, catalog) : size;
            return new Font(family, emSize);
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
                using var format = (StringFormat)StringFormat.GenericTypographic.Clone();
                format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                path.AddString("H", family, (int)FontStyle.Regular, 100f, PointF.Empty, format);
                NormalizeToBaseline(path, family, FontStyle.Regular, 100f);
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


