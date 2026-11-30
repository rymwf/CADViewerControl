// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Text;

namespace CadViewer3D.Load;

internal static class EmbeddedShxFont
{
    internal const string FontName = "Embedded SHX";

    private const string ResourceName = "CadViewer3D.Load.simplex.shx";
    private static readonly Lazy<Unifont> EmbeddedFont = new(
        () => LoadFromResource() ?? throw new InvalidDataException($"Embedded SHX font resource '{ResourceName}' was not found."),
        LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>The bundled simplex unifont used when a STYLE SHX file is unavailable.</summary>
    internal static Unifont Embedded => EmbeddedFont.Value;

    // The bundled SHX resource is a generic fallback for drawing styles whose fonts are unavailable.
    internal static bool CanRender(string? fontName) =>
        !string.IsNullOrEmpty(fontName) &&
        string.Equals(fontName, FontName, StringComparison.OrdinalIgnoreCase);

    internal static bool HasGlyph(int codePoint) => Embedded.HasGlyph(codePoint);

    internal static float GetBaselineAscent(float height) => Embedded.GetBaselineAscent(height);

    // MTEXT single spacing for an SHX font is the header body (above + below), scaled so
    // Above equals the text height. The caller multiplies by LineSpacingFactor. This is
    // the side-by-side column pitch for top-to-bottom MTEXT. The shape file's line-feed
    // character is a TEXT cursor move and is not this distance.
    internal static float GetLineSpacing(float height) => Embedded.GetLineSpacing(height);

    // Distance from the baseline down to the SHX header's below line, in text-height units.
    // TEXT Bottom alignment sits on that line, so the baseline is this far above the alignment point.
    internal static float GetBaselineDescent(float height) => Embedded.GetBaselineDescent(height);

    internal readonly record struct VerticalGlyphMetrics(float AdvanceY, float MinX, float MaxX, float MinY, float MaxY);

    // Vertical orientation executes code 14. The origin is the top center; AdvanceY is the
    // pen-up move to the next character's top center (negative, in text-height units).
    internal static VerticalGlyphMetrics MeasureVerticalGlyph(string text, float height) =>
        Embedded.MeasureVerticalGlyph(text, height);

    internal static GraphicsPath CreatePath(string text, float height, out float advanceWidth, bool vertical = false) =>
        Embedded.CreatePath(text, height, out advanceWidth, vertical);

    internal static bool TryLoadFromFile(string path, out Unifont? font, out string? error)
    {
        try
        {
            var data = File.ReadAllBytes(path);
            font = ParseUnifont(data, Path.GetFileName(path));
            error = null;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            font = null;
            error = exception.Message;
            return false;
        }
    }

    internal static byte[]? GetEmbeddedBytes()
    {
        using var stream = typeof(EmbeddedShxFont).Assembly.GetManifestResourceStream(ResourceName);
        if (stream == null)
            return null;
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static Unifont? LoadFromResource()
    {
        var data = GetEmbeddedBytes();
        return data == null ? null : ParseUnifont(data, FontName);
    }

    private static Unifont ParseUnifont(byte[] data, string key)
    {
        var signature = Encoding.ASCII.GetBytes("AutoCAD-86 unifont 1.0");
        if (data.Length < 0x18 || !data.AsSpan(0, signature.Length).SequenceEqual(signature))
            throw new InvalidDataException($"'{key}' is not a supported AutoCAD-86 unifont file.");

        var reader = new ByteReader(data, 0x18);
        if (reader.ReadByte() != 0x1A)
            throw new InvalidDataException($"'{key}' has an invalid unifont signature byte.");

        reader.Skip(6);
        _ = reader.ReadNullTerminatedBytes();
        var above = reader.ReadByte();
        var below = reader.ReadByte();
        _ = reader.ReadByte(); // Font mode.
        _ = reader.ReadByte(); // Character encoding.
        _ = reader.ReadByte(); // Embedding flag.
        reader.Skip(1);
        if (above == 0)
            throw new InvalidDataException($"'{key}' has an invalid cap height.");

        var shapes = new Dictionary<int, int[]>();
        while (reader.HasData)
        {
            var codePoint = reader.ReadUInt16();
            var byteCount = reader.ReadUInt16();
            var name = reader.ReadNullTerminatedBytes();
            var dataLength = byteCount - name.Length - 1;
            if (dataLength < 0)
                throw new InvalidDataException($"SHX glyph {codePoint} in '{key}' has an invalid record length.");
            shapes[codePoint] = ReadShapeCodes(reader.ReadBytes(dataLength));
        }

        if (shapes.Count == 0)
            throw new InvalidDataException($"'{key}' contains no glyphs.");
        return new Unifont(key, new FontData(above, below, shapes));
    }

    /// <summary>A loaded AutoCAD-86 unifont (embedded or from a search-path file).</summary>
    internal sealed class Unifont(string key, FontData data)
    {
        internal string Key { get; } = key;

        internal bool HasGlyph(int codePoint) => data.Shapes.ContainsKey(codePoint);

        internal float GetBaselineAscent(float height) => height <= 0 ? 0 : height;

        internal float GetLineSpacing(float height)
        {
            if (height <= 0)
                return 0;
            return data.Above == 0 ? height : height * (data.Above + data.Below) / data.Above;
        }

        internal float GetBaselineDescent(float height)
        {
            if (height <= 0)
                return 0;
            return data.Above == 0 ? 0 : height * data.Below / data.Above;
        }

        internal VerticalGlyphMetrics MeasureVerticalGlyph(string text, float height)
        {
            using var path = BuildCenterline(data, text, height, vertical: true, out _, out var advanceY);
            if (path.PointCount == 0)
                return new VerticalGlyphMetrics(advanceY, 0, 0, 0, 0);

            var bounds = path.GetBounds();
            return new VerticalGlyphMetrics(advanceY, bounds.Left, bounds.Right, bounds.Top, bounds.Bottom);
        }

        internal GraphicsPath CreatePath(string text, float height, out float advanceWidth, bool vertical = false) =>
            BuildCenterline(data, text, height, vertical, out advanceWidth, out _);
    }

    private static GraphicsPath BuildCenterline(
        FontData font,
        string text,
        float height,
        bool vertical,
        out float advanceX,
        out float advanceY)
    {
        var path = new GraphicsPath(FillMode.Winding);
        advanceX = 0;
        advanceY = 0;
        if (string.IsNullOrEmpty(text) || height <= 0)
            return path;

        var renderer = new ShapeRenderer(path, font.Shapes, vertical);
        foreach (var rune in text.EnumerateRunes())
        {
            if (font.Shapes.ContainsKey(rune.Value))
                renderer.Render(rune.Value);
        }

        var scale = height / font.Above;
        if (path.PointCount > 0)
        {
            using var transform = new Matrix(scale, 0, 0, scale, 0, 0);
            path.Transform(transform);
        }

        advanceX = renderer.CursorX * scale;
        advanceY = renderer.CursorY * scale;
        return path;
    }

    private static int[] ReadShapeCodes(byte[] data)
    {
        var reader = new ByteReader(data);
        var codes = new List<int>();
        while (reader.HasData)
        {
            var code = reader.ReadByte();
            codes.Add(code);
            if (code == 0)
                return codes.ToArray();

            switch (code)
            {
                case 3:
                case 4:
                    codes.Add(reader.ReadByte());
                    break;
                case 7:
                    codes.Add(reader.ReadUInt16());
                    break;
                case 8:
                    codes.Add(reader.ReadSByte());
                    codes.Add(reader.ReadSByte());
                    break;
                case 9:
                    ReadDisplacements(reader, codes);
                    break;
                case 10:
                    codes.Add(reader.ReadByte());
                    // The octant flags use the sign bit to select clockwise versus counterclockwise.
                    codes.Add(reader.ReadSByte());
                    break;
                case 11:
                    codes.Add(reader.ReadByte());
                    codes.Add(reader.ReadByte());
                    codes.Add(reader.ReadByte());
                    codes.Add(reader.ReadByte());
                    codes.Add(reader.ReadSByte());
                    break;
                case 12:
                    codes.Add(reader.ReadSByte());
                    codes.Add(reader.ReadSByte());
                    codes.Add(reader.ReadSByte());
                    break;
                case 13:
                    ReadBulges(reader, codes);
                    break;
            }
        }

        throw new InvalidDataException("An SHX glyph record is missing its terminator.");
    }

    private static void ReadDisplacements(ByteReader reader, List<int> codes)
    {
        while (true)
        {
            var x = reader.ReadSByte();
            var y = reader.ReadSByte();
            codes.Add(x);
            codes.Add(y);
            if (x == 0 && y == 0)
                return;
        }
    }

    private static void ReadBulges(ByteReader reader, List<int> codes)
    {
        while (true)
        {
            var x = reader.ReadSByte();
            var y = reader.ReadSByte();
            codes.Add(x);
            codes.Add(y);
            if (x == 0 && y == 0)
                return;
            codes.Add(reader.ReadSByte());
        }
    }

    internal sealed record FontData(int Above, int Below, Dictionary<int, int[]> Shapes);

    private sealed class ByteReader(byte[] data, int offset = 0)
    {
        private int position = offset;
        internal bool HasData => position < data.Length;

        internal byte ReadByte()
        {
            EnsureAvailable(1);
            return data[position++];
        }

        internal sbyte ReadSByte() => unchecked((sbyte)ReadByte());

        internal ushort ReadUInt16()
        {
            EnsureAvailable(2);
            var value = (ushort)(data[position] | (data[position + 1] << 8));
            position += 2;
            return value;
        }

        internal byte[] ReadNullTerminatedBytes()
        {
            var start = position;
            while (ReadByte() != 0) { }
            return data.AsSpan(start, position - start - 1).ToArray();
        }

        internal byte[] ReadBytes(int count)
        {
            EnsureAvailable(count);
            var result = data.AsSpan(position, count).ToArray();
            position += count;
            return result;
        }

        internal void Skip(int count)
        {
            EnsureAvailable(count);
            position += count;
        }

        private void EnsureAvailable(int count)
        {
            if (count < 0 || position > data.Length - count)
                throw new InvalidDataException("The embedded SHX file is truncated.");
        }
    }

    private sealed class ShapeRenderer(GraphicsPath path, Dictionary<int, int[]> shapes, bool vertical = false)
    {
        private static readonly float[] VectorX = [1, 1, 1, 0.5f, 0, -0.5f, -1, -1, -1, -1, -1, -0.5f, 0, 0.5f, 1, 1];
        private static readonly float[] VectorY = [0, 0.5f, 1, 1, 1, 1, 1, 0.5f, 0, -0.5f, -1, -1, -1, -1, -1, -0.5f];
        private readonly Stack<PointF> positions = new();
        private readonly HashSet<int> activeShapes = new();
        private PointF cursor;
        private float vectorLength = 1;
        private bool penDown = true;
        private bool startFigure = true;

        internal float CursorX => cursor.X;

        internal float CursorY => cursor.Y;

        internal void Render(int codePoint) => Render(codePoint, 0);

        private void Render(int codePoint, int depth)
        {
            if (depth > 32 || !shapes.TryGetValue(codePoint, out var codes) || !activeShapes.Add(codePoint))
                return;

            penDown = true;
            var skipNext = false;
            var index = 0;
            try
            {
                while (index < codes.Length)
                {
                    var code = codes[index++];
                    if (code > 15 && !skipNext)
                    {
                        DrawVector(code);
                    }
                    else if (code == 0)
                    {
                        break;
                    }
                    else if (code == 1 && !skipNext)
                    {
                        penDown = true;
                    }
                    else if (code == 2 && !skipNext)
                    {
                        penDown = false;
                        startFigure = true;
                    }
                    else if (code is 3 or 4)
                    {
                        var factor = codes[index++];
                        if (!skipNext)
                        {
                            if (factor == 0)
                                throw new InvalidDataException("An SHX glyph contains a zero scale factor.");
                            vectorLength = code == 3 ? vectorLength / factor : vectorLength * factor;
                        }
                    }
                    else if (code == 5 && !skipNext)
                    {
                        positions.Push(cursor);
                    }
                    else if (code == 6 && !skipNext)
                    {
                        if (positions.Count == 0)
                            throw new InvalidDataException("An SHX glyph has an unbalanced position stack.");
                        MoveTo(positions.Pop());
                    }
                    else if (code == 7)
                    {
                        var subShape = codes[index++];
                        if (!skipNext)
                            Render(subShape, depth + 1);
                    }
                    else if (code == 8)
                    {
                        var x = codes[index++];
                        var y = codes[index++];
                        if (!skipNext)
                            DrawDisplacement(x, y);
                    }
                    else if (code == 9)
                    {
                        while (true)
                        {
                            var x = codes[index++];
                            var y = codes[index++];
                            if (x == 0 && y == 0)
                                break;
                            if (!skipNext)
                                DrawDisplacement(x, y);
                        }
                    }
                    else if (code == 10)
                    {
                        var radius = codes[index++];
                        DecodeOctants(codes[index++], out var startOctant, out var span, out var counterClockwise);
                        if (span == 0)
                            span = 8;
                        if (!skipNext)
                            DrawArc(radius * vectorLength, startOctant * Math.PI / 4, span * Math.PI / 4, counterClockwise);
                    }
                    else if (code == 11)
                    {
                        var startOffset = codes[index++];
                        var endOffset = codes[index++];
                        var radius = (codes[index++] << 8) + codes[index++];
                        DecodeOctants(codes[index++], out var startOctant, out var span, out var counterClockwise);
                        if (span == 0)
                            span = 8;
                        if (endOffset == 0)
                            endOffset = 256;

                        var binaryDegree = Math.PI / 4 / 256;
                        double startAngle;
                        double endAngle;
                        if (counterClockwise)
                        {
                            var endOctant = startOctant + span - 1;
                            startAngle = startOctant * Math.PI / 4 + startOffset * binaryDegree;
                            endAngle = endOctant * Math.PI / 4 + endOffset * binaryDegree;
                        }
                        else
                        {
                            var endOctant = startOctant - span + 1;
                            startAngle = startOctant * Math.PI / 4 - startOffset * binaryDegree;
                            endAngle = endOctant * Math.PI / 4 - endOffset * binaryDegree;
                        }

                        if (!skipNext)
                            DrawArc(radius * vectorLength, startAngle, endAngle, counterClockwise);
                    }
                    else if (code == 12)
                    {
                        var x = codes[index++];
                        var y = codes[index++];
                        var bulge = codes[index++];
                        if (!skipNext)
                            DrawBulge(x, y, bulge);
                    }
                    else if (code == 13)
                    {
                        while (true)
                        {
                            var x = codes[index++];
                            var y = codes[index++];
                            if (x == 0 && y == 0)
                                break;
                            var bulge = codes[index++];
                            if (!skipNext)
                                DrawBulge(x, y, bulge);
                        }
                    }
                    else if (code == 14 && !vertical)
                    {
                        // Code 14 marks the next command as vertical-only (the top-center
                        // shift and the move down to the next character). Horizontal text skips it.
                        skipNext = true;
                        continue;
                    }

                    skipNext = false;
                }

                // Horizontal glyphs must finish on the baseline. Vertical text ends at the
                // next character's top center, and that cursor is the in-column advance.
                if (!vertical && Math.Abs(cursor.Y) > 0.0001f)
                    MoveTo(new PointF(cursor.X, 0));
            }
            finally
            {
                activeShapes.Remove(codePoint);
            }
        }

        private void DrawVector(int code)
        {
            var angle = code & 0xF;
            var length = (code >> 4) & 0xF;
            DrawDisplacement(VectorX[angle] * length, VectorY[angle] * length);
        }

        private void DrawDisplacement(float x, float y) =>
            MoveOrDraw(new PointF(cursor.X + x * vectorLength, cursor.Y + y * vectorLength));

        private void DrawBulge(float x, float y, float bulgeCode)
        {
            if (bulgeCode == 0)
            {
                DrawDisplacement(x, y);
                return;
            }

            var start = cursor;
            var end = new PointF(start.X + x * vectorLength, start.Y + y * vectorLength);
            var chordX = end.X - start.X;
            var chordY = end.Y - start.Y;
            var chordLength = MathF.Sqrt(chordX * chordX + chordY * chordY);
            var bulge = Math.Abs(bulgeCode) / 127.0;
            if (chordLength <= 0 || bulge <= 0)
            {
                MoveOrDraw(end);
                return;
            }

            var offset = chordLength * (1 - bulge * bulge) / (4 * bulge);
            var center = new PointF(
                (start.X + end.X) / 2 - chordY / chordLength * (float)offset,
                (start.Y + end.Y) / 2 + chordX / chordLength * (float)offset);
            var radius = MathF.Sqrt(
                (start.X - center.X) * (start.X - center.X) +
                (start.Y - center.Y) * (start.Y - center.Y));
            var startAngle = Math.Atan2(start.Y - center.Y, start.X - center.X);
            var endAngle = Math.Atan2(end.Y - center.Y, end.X - center.X);
            DrawArcFromCenter(center, radius, startAngle, endAngle, bulgeCode > 0);
        }

        private void DrawArc(float radius, double startAngle, double spanAngle, bool counterClockwise)
        {
            var endAngle = startAngle + (counterClockwise ? spanAngle : -spanAngle);
            DrawArcFromCenter(cursor, radius, startAngle, endAngle, counterClockwise, currentIsArcStart: false);
        }

        private void DrawArcFromCenter(
            PointF center,
            float radius,
            double startAngle,
            double endAngle,
            bool counterClockwise,
            bool currentIsArcStart = true)
        {
            if (radius <= 0)
                return;

            var firstAngle = currentIsArcStart
                ? startAngle
                : counterClockwise ? startAngle : endAngle;
            var lastAngle = currentIsArcStart
                ? endAngle
                : counterClockwise ? endAngle : startAngle;
            var actualCenter = currentIsArcStart
                ? center
                : new PointF(
                    cursor.X - (float)Math.Cos(firstAngle) * radius,
                    cursor.Y - (float)Math.Sin(firstAngle) * radius);
            var sweep = lastAngle - firstAngle;
            if (counterClockwise)
            {
                while (sweep < 0)
                    sweep += Math.PI * 2;
                if (Math.Abs(sweep) < 1e-9 && Math.Abs(endAngle - startAngle) > 1e-9)
                    sweep = Math.PI * 2;
            }
            else
            {
                while (sweep > 0)
                    sweep -= Math.PI * 2;
                if (Math.Abs(sweep) < 1e-9 && Math.Abs(endAngle - startAngle) > 1e-9)
                    sweep = -Math.PI * 2;
            }

            var steps = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 24)));
            for (var step = 1; step <= steps; step++)
            {
                var angle = firstAngle + sweep * step / steps;
                var point = new PointF(
                    actualCenter.X + (float)Math.Cos(angle) * radius,
                    actualCenter.Y + (float)Math.Sin(angle) * radius);
                DrawTo(point);
            }
        }

        private void MoveOrDraw(PointF target)
        {
            if (penDown)
                DrawTo(target);
            else
                MoveTo(target);
        }

        private void DrawTo(PointF target)
        {
            if (Math.Abs(target.X - cursor.X) > 0.0001f || Math.Abs(target.Y - cursor.Y) > 0.0001f)
            {
                if (startFigure)
                    path.StartFigure();
                path.AddLine(cursor, target);
                startFigure = false;
            }
            cursor = target;
        }

        private void MoveTo(PointF target)
        {
            cursor = target;
            startFigure = true;
        }

        private static void DecodeOctants(int specs, out int startOctant, out int span, out bool counterClockwise)
        {
            counterClockwise = specs >= 0;
            var absolute = Math.Abs(specs);
            startOctant = (absolute >> 4) & 0xF;
            span = absolute & 0xF;
        }
    }
}
