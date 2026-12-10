// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Media = System.Windows.Media;

namespace CadViewer3D.Load;

internal static class BundledStrokeFonts
{
    internal const string Latin = "ReliefSingleLineSVG-Regular.svg";
    internal const string Cjk = "open-hei-stroke.psf";

    private static readonly Dictionary<string, Lazy<StrokeFont>> Fonts = new(StringComparer.OrdinalIgnoreCase)
    {
        [Latin] = new(() => Load(Latin, StrokeFontReaders.ReadSvg)),
        [Cjk] = new(() => Load(Cjk, StrokeFontReaders.ReadPsf))
    };

    internal static bool Contains(string name) => Fonts.ContainsKey(name);

    internal static StrokeFont? Find(string name) => Fonts.TryGetValue(name, out var font) ? font.Value : null;

    private static StrokeFont Load(string name, Func<Stream, StrokeFont> read)
    {
        using var stream = typeof(BundledStrokeFonts).Assembly.GetManifestResourceStream($"CadViewer3D.Fonts.{name}")
            ?? throw new InvalidDataException($"Bundled stroke font '{name}' was not found.");
        return read(stream);
    }
}

internal static class StrokeFontReaders
{
    internal static StrokeFont ReadSvg(Stream stream)
    {
        XNamespace svg = "http://www.w3.org/2000/svg";
        using var xml = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
        var font = XDocument.Load(xml).Descendants(svg + "font").Single();
        var face = font.Element(svg + "font-face") ?? throw new InvalidDataException("SVG font-face is missing.");
        var capHeight = ReadNumber((string?)face.Attribute("cap-height"));
        var em = ReadNumber((string?)face.Attribute("units-per-em"));
        var defaultAdvance = ReadNumber((string?)font.Attribute("horiz-adv-x"));
        var descent = MathF.Abs(ReadNumber((string?)face.Attribute("descent")));
        if (capHeight <= 0 || em <= 0)
            throw new InvalidDataException("SVG font metrics must be positive.");

        var glyphs = new Dictionary<int, StrokePathFont.Glyph>();
        foreach (var glyph in font.Elements(svg + "glyph"))
        {
            var text = (string?)glyph.Attribute("unicode");
            if (string.IsNullOrEmpty(text) || !Rune.TryGetRuneAt(text, 0, out var rune) || rune.Utf16SequenceLength != text.Length)
                continue;

            var advance = glyph.Attribute("horiz-adv-x") is { } width ? ReadNumber(width.Value) : defaultAdvance;
            var data = (string?)glyph.Attribute("d");
            var strokes = string.IsNullOrWhiteSpace(data) ? [] : ReadSvgStrokes(data, em / 2048.0);
            glyphs.TryAdd(rune.Value, new(advance, strokes));
        }
        return new StrokePathFont(glyphs, capHeight, descent);
    }

    internal static StrokeFont ReadPsf(Stream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        if (reader.ReadLine()?.Trim() != "#psf 1")
            throw new InvalidDataException("Stroke font must use PSF version 1.");

        var glyphs = new Dictionary<int, StrokePathFont.Glyph>();
        var strokes = new List<PointF[]>();
        var stroke = new List<PointF>();
        var referenceHeight = 0f;
        var descent = 0f;
        var codePoint = -1;
        var advance = 0f;
        while (reader.ReadLine() is { } line)
        {
            var remaining = line.AsSpan().Trim();
            if (remaining.IsEmpty || remaining[0] == '#')
                continue;

            var command = ReadToken(ref remaining);
            if (command.SequenceEqual("size"))
                referenceHeight = ReadNumber(ReadToken(ref remaining));
            else if (command.SequenceEqual("glyph"))
            {
                CompleteGlyph();
                var code = ReadToken(ref remaining);
                var width = ReadToken(ref remaining);
                if (!code.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ||
                    !int.TryParse(code[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out codePoint) ||
                    !Rune.IsValid(codePoint) || !width.StartsWith("adv=", StringComparison.Ordinal))
                    throw new InvalidDataException("Malformed PSF glyph or missing advance width.");
                advance = ReadNumber(width[4..]);
            }
            else if (command.SequenceEqual("m") || command.SequenceEqual("l"))
            {
                if (command.SequenceEqual("m"))
                    CompleteStroke();
                else if (stroke.Count == 0)
                    throw new InvalidDataException("PSF line is missing its move command.");

                var xPosition = ReadNumber(ReadToken(ref remaining));
                var yPosition = -ReadNumber(ReadToken(ref remaining));
                stroke.Add(new(xPosition, yPosition));
            }
            else if (codePoint >= 0)
                throw new InvalidDataException($"Unsupported PSF path command '{command.ToString()}'.");
        }
        CompleteGlyph();

        if (referenceHeight <= 0 || glyphs.Count == 0)
            throw new InvalidDataException("PSF font has no usable metrics or glyphs.");
        return new StrokePathFont(glyphs, referenceHeight, descent);

        void CompleteStroke()
        {
            if (stroke.Count >= 2)
            {
                foreach (var point in stroke)
                    descent = Math.Max(descent, -point.Y);
                strokes.Add(stroke.ToArray());
            }
            stroke.Clear();
        }

        void CompleteGlyph()
        {
            if (codePoint < 0)
                return;
            CompleteStroke();
            glyphs.Add(codePoint, new(advance, strokes.ToArray()));
            strokes.Clear();
        }
    }

    private static PointF[][] ReadSvgStrokes(string data, double tolerance)
    {
        var flat = Media.Geometry.Parse(data).GetFlattenedPathGeometry(tolerance, Media.ToleranceType.Absolute);
        var strokes = new List<PointF[]>();
        foreach (var figure in flat.Figures)
        {
            var points = new List<PointF> { ToPoint(figure.StartPoint) };
            foreach (var segment in figure.Segments)
            {
                switch (segment)
                {
                    case Media.LineSegment line:
                        points.Add(ToPoint(line.Point));
                        break;
                    case Media.PolyLineSegment polyline:
                        foreach (var point in polyline.Points)
                            points.Add(ToPoint(point));
                        break;
                    default:
                        throw new InvalidDataException("Flattened SVG glyph contains an unsupported segment.");
                }
            }
            if (figure.IsClosed && points[^1] != points[0])
                points.Add(points[0]);
            if (points.Count >= 2)
                strokes.Add(points.ToArray());
        }
        return strokes.ToArray();
    }

    private static PointF ToPoint(System.Windows.Point point) => new((float)point.X, (float)point.Y);

    private static float ReadNumber(ReadOnlySpan<char> value) =>
        float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && float.IsFinite(number)
            ? number
            : throw new InvalidDataException($"Invalid stroke font number '{value.ToString()}'.");

    private static ReadOnlySpan<char> ReadToken(ref ReadOnlySpan<char> remaining)
    {
        remaining = remaining.TrimStart();
        var end = remaining.IndexOfAny(' ', '\t');
        if (end < 0)
            end = remaining.Length;
        var token = remaining[..end];
        remaining = remaining[end..];
        return token;
    }
}
