// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Text;

namespace CadViewer3D.Load;

internal static class EmbeddedShxFont
{
    private enum SubshapeCodeMode
    {
        OneByte,
        TwoByte,
        BigFont
    }

    private readonly record struct EscapeRange(byte Start, byte End)
    {
        internal bool Contains(byte value) => value >= Start && value <= End;
    }

    internal static bool TryLoadFromFile(string path, out Unifont? font, out string? error, int preferredCodePage = 0)
    {
        try
        {
            var data = File.ReadAllBytes(path);
            font = ParseFont(data, Path.GetFileName(path), preferredCodePage);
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

    private static Unifont ParseFont(byte[] data, string key, int preferredCodePage)
    {
        var eofIndex = Array.IndexOf(data, (byte)0x1A, 0, Math.Min(data.Length, 40));
        if (eofIndex < 0)
            throw new InvalidDataException($"'{key}' is not a supported AutoCAD-86 SHX font file.");

        var signature = Encoding.ASCII.GetString(data, 0, eofIndex);
        if (signature.StartsWith("AutoCAD-86 unifont 1.0", StringComparison.Ordinal))
            return ParseUnifont(data, key, eofIndex + 1);

        if (signature.StartsWith("AutoCAD-86 shapes 1.0", StringComparison.Ordinal) ||
            signature.StartsWith("AutoCAD-86 shapes 1.1", StringComparison.Ordinal))
            return ParseShapesFont(data, key, eofIndex + 1);

        if (signature.StartsWith("AutoCAD-86 bigfont 1.0", StringComparison.Ordinal))
            return ParseBigFont(data, key, eofIndex + 1, preferredCodePage);

        throw new InvalidDataException($"'{key}' is not a supported AutoCAD-86 SHX font file.");
    }

    private static Unifont ParseUnifont(byte[] data, string key, int bodyOffset)
    {
        var reader = new ByteReader(data, bodyOffset);
        _ = reader.ReadUInt32(); // Symbol count.
        var headerLength = reader.ReadUInt16();

        var headerStart = reader.Position;
        int above;
        int below;
        int mode;
        if (headerLength > 0)
        {
            if (headerStart > data.Length - headerLength)
                throw new InvalidDataException($"'{key}' has a truncated unifont header.");

            var headerEnd = headerStart + headerLength;
            _ = reader.ReadNullTerminatedBytes(headerEnd);
            above = reader.Position < headerEnd ? reader.ReadByte() : 0;
            below = reader.Position < headerEnd ? reader.ReadByte() : 0;
            mode = reader.Position < headerEnd ? reader.ReadByte() : 0;
            reader.Position = headerEnd;
        }
        else
        {
            _ = reader.ReadNullTerminatedBytes();
            above = reader.ReadByte();
            below = reader.ReadByte();
            mode = reader.ReadByte();
            _ = reader.ReadByte(); // Character encoding.
            _ = reader.ReadByte(); // Embedding flag.
            reader.Skip(1);
        }

        if (above == 0)
            throw new InvalidDataException($"'{key}' has an invalid cap height.");

        var shapes = new Dictionary<int, int[]>();
        while (reader.HasData)
        {
            var codePoint = reader.ReadUInt16();
            var byteCount = reader.ReadUInt16();
            var recordStart = reader.Position;
            var name = reader.ReadNullTerminatedBytes();
            var dataLength = byteCount - name.Length - 1;
            if (dataLength < 0 || reader.Position > data.Length - dataLength)
                throw new InvalidDataException($"SHX glyph {codePoint} in '{key}' has an invalid record length.");
            var payload = reader.ReadBytes(dataLength);
            reader.Position = Math.Min(data.Length, recordStart + byteCount);
            shapes[codePoint] = ReadShapeCodes(payload, SubshapeCodeMode.TwoByte, []);
        }

        if (shapes.Count == 0)
            throw new InvalidDataException($"'{key}' contains no glyphs.");
        return new Unifont(key, new FontData(above, below, mode, shapes, BuildIdentityLookup(shapes.Keys, addShapeSpecials: false)));
    }

    private static Unifont ParseShapesFont(byte[] data, string key, int bodyOffset)
    {
        var reader = new ByteReader(data, bodyOffset);
        _ = reader.ReadUInt16(); // First shape number.
        _ = reader.ReadUInt16(); // Last shape number.
        var shapeCount = reader.ReadUInt16();
        if (shapeCount == 0)
            throw new InvalidDataException($"'{key}' contains no shapes.");

        var index = new (ushort ShapeNumber, ushort ByteCount)[shapeCount];
        for (var i = 0; i < shapeCount; i++)
            index[i] = (reader.ReadUInt16(), reader.ReadUInt16());

        var hasHeader = false;
        var above = 0;
        var below = 0;
        var mode = 0;
        var shapes = new Dictionary<int, int[]>();

        foreach (var (shapeNumber, byteCount) in index)
        {
            var recordBytes = reader.ReadBytes(byteCount);
            var nameEnd = Array.IndexOf(recordBytes, (byte)0);
            if (nameEnd < 0 || nameEnd + 1 > recordBytes.Length)
                throw new InvalidDataException($"SHX shape {shapeNumber} in '{key}' has a malformed name.");

            var payload = recordBytes[(nameEnd + 1)..];
            if (shapeNumber == 0)
            {
                if (payload.Length < 2)
                    throw new InvalidDataException($"SHX font header in '{key}' is truncated.");
                above = payload[0];
                below = payload[1];
                mode = payload.Length > 2 ? payload[2] : 0;
                hasHeader = true;
                continue;
            }

            shapes[shapeNumber] = ReadShapeCodes(payload, SubshapeCodeMode.OneByte, []);
        }

        if (!hasHeader || above == 0)
            throw new InvalidDataException($"'{key}' is a shape library without a text font header.");

        if (shapes.Count == 0)
            throw new InvalidDataException($"'{key}' contains no glyphs.");

        return new Unifont(key, new FontData(above, below, mode, shapes, BuildIdentityLookup(shapes.Keys, addShapeSpecials: true)));
    }

    private static Unifont ParseBigFont(byte[] data, string key, int bodyOffset, int preferredCodePage)
    {
        var reader = new ByteReader(data, bodyOffset);
        var entrySize = reader.ReadUInt16();
        if (entrySize == 0)
            throw new InvalidDataException($"'{key}' has an invalid bigfont entry size.");

        var itemCount = reader.ReadUInt16();
        var rangeCount = reader.ReadUInt16();
        if (itemCount == 0)
            throw new InvalidDataException($"'{key}' contains no bigfont items.");

        var ranges = new EscapeRange[rangeCount];
        for (var i = 0; i < rangeCount; i++)
        {
            var start = reader.ReadUInt16();
            var end = reader.ReadUInt16();
            ranges[i] = new EscapeRange((byte)Math.Clamp((int)start, 0, 255), (byte)Math.Clamp((int)end, 0, 255));
        }

        var entries = new (ushort Code, ushort ByteCount, uint Offset)[itemCount];
        for (var i = 0; i < itemCount; i++)
        {
            var entryStart = reader.Position;
            entries[i] = (reader.ReadUInt16(), reader.ReadUInt16(), reader.ReadUInt32());
            if (entrySize > 8)
                reader.Position = Math.Min(data.Length, entryStart + entrySize);
        }

        var hasHeader = false;
        var above = 0;
        var below = 0;
        var mode = 0;
        var charWidth = 0;
        var shapes = new Dictionary<int, int[]>();

        foreach (var (code, byteCount, offset) in entries)
        {
            if (byteCount == 0 || (code == 0 && offset == 0))
                continue;
            if (offset > int.MaxValue || (int)offset > data.Length - byteCount)
                throw new InvalidDataException($"SHX bigfont item {code} in '{key}' exceeds file bounds.");

            var record = data.AsSpan((int)offset, byteCount).ToArray();
            var nameEnd = Array.IndexOf(record, (byte)0);
            var payload = nameEnd >= 0 && nameEnd + 1 <= record.Length
                ? record[(nameEnd + 1)..]
                : record;
            if (code == 0)
            {
                if (payload.Length >= 5 && payload[0] != 0 && payload[1] == 0)
                {
                    // Extended bigfont header: height, 0, mode, width, 0
                    above = payload[0];
                    below = 0;
                    mode = payload[2];
                    charWidth = payload[3];
                }
                else if (payload.Length >= 4 && payload[0] == 0)
                {
                    // Leading-zero bigfont header (e.g. gbcbig.shx: 00 40 02 00)
                    above = payload[1];
                    below = 0;
                    mode = payload[2];
                    charWidth = above;
                }
                else if (payload.Length >= 1)
                {
                    above = payload[0];
                    below = payload.Length > 1 && payload[1] < payload[0] ? payload[1] : 0;
                    mode = payload.Length > 2 ? payload[2] : 0;
                    charWidth = above;
                }
                hasHeader = true;
                continue;
            }

            if (payload.Length == 0)
                continue;

            shapes[code] = ReadShapeCodes(payload, SubshapeCodeMode.BigFont, ranges);
        }

        if (!hasHeader || above == 0)
            throw new InvalidDataException($"'{key}' has an invalid bigfont header.");

        if (shapes.Count == 0)
            throw new InvalidDataException($"'{key}' contains no bigfont glyphs.");

        if (charWidth <= 0)
            charWidth = above;

        var unicodeLookup = BuildBigFontUnicodeLookup(shapes.Keys, ranges, preferredCodePage);
        return new Unifont(key, new FontData(above, below, mode, shapes, unicodeLookup, IsBigFont: true, CharWidth: charWidth));
    }

    private static Dictionary<int, int> BuildIdentityLookup(IEnumerable<int> rawCodes, bool addShapeSpecials)
    {
        var lookup = new Dictionary<int, int>();
        foreach (var code in rawCodes)
            lookup[code] = code;

        if (addShapeSpecials)
        {
            // shapes 1.1 fonts (e.g. amgdtans.shx, syastro.shx) store degree/plus-minus/diameter at 256/257/258,
            // while shapes 1.0 fonts store them at 127/128/129.
            if (!lookup.ContainsKey(0x00B0))
            {
                if (lookup.ContainsKey(256))
                    lookup[0x00B0] = 256;
                else if (lookup.ContainsKey(127))
                    lookup[0x00B0] = 127;
            }
            if (!lookup.ContainsKey(0x00B1))
            {
                if (lookup.ContainsKey(257))
                    lookup[0x00B1] = 257;
                else if (lookup.ContainsKey(128))
                    lookup[0x00B1] = 128;
            }
            if (!lookup.ContainsKey(0x2205))
            {
                if (lookup.ContainsKey(258))
                    lookup[0x2205] = 258;
                else if (lookup.ContainsKey(129))
                    lookup[0x2205] = 129;
            }
        }

        return lookup;
    }

    private static Dictionary<int, int> BuildBigFontUnicodeLookup(
        IEnumerable<int> rawCodes,
        EscapeRange[] escapeRanges,
        int preferredCodePage)
    {
        var lookup = new Dictionary<int, int>();
        var twoByteCodes = new List<int>();
        foreach (var rawCode in rawCodes)
        {
            if (rawCode <= 0xFF)
                lookup[rawCode] = rawCode;
            else
                twoByteCodes.Add(rawCode);
        }

        if (twoByteCodes.Count == 0)
            return lookup;

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var candidateCodePages = new List<int>(5);
        if (preferredCodePage > 0)
            candidateCodePages.Add(preferredCodePage);

        // Shift-JIS bigfonts (e.g. bigfont.shx, extfont.shx) typically declare a low escape range
        // starting in 0x80..0x9F (distinct from GBK/Big5/EUC-KR which start at 0xA1 when single-range).
        var looksLikeShiftJis = escapeRanges.Any(r => r.Start <= 0x81 && r.End is >= 0x9F and <= 0xA0);
        int[] defaults = looksLikeShiftJis
            ? [932, 936, 950, 949]
            : [936, 950, 932, 949];
        foreach (var cp in defaults)
        {
            if (!candidateCodePages.Contains(cp))
                candidateCodePages.Add(cp);
        }

        Encoding? bestEncoding = null;
        var bestScore = -1;
        var sampleCount = Math.Min(twoByteCodes.Count, 256);
        var buffer = new byte[2];
        foreach (var codePage in candidateCodePages)
        {
            Encoding? encoding;
            try
            {
                encoding = CodePagesEncodingProvider.Instance.GetEncoding(codePage);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
            {
                continue;
            }
            if (encoding == null)
                continue;

            var score = 0;
            for (var i = 0; i < sampleCount; i++)
            {
                var rawCode = twoByteCodes[i];
                buffer[0] = (byte)(rawCode >> 8);
                buffer[1] = (byte)(rawCode & 0xFF);
                var decoded = encoding.GetString(buffer);
                if (decoded.Length == 1 && decoded[0] != '\uFFFD')
                    score++;
                else if (Rune.DecodeFromUtf16(decoded, out var rune, out var consumed) == System.Buffers.OperationStatus.Done &&
                         consumed == decoded.Length && rune.Value != 0xFFFD)
                    score++;
            }

            if (score > bestScore)
            {
                bestScore = score;
                bestEncoding = encoding;
            }
        }

        if (bestEncoding != null)
        {
            foreach (var rawCode in twoByteCodes)
            {
                buffer[0] = (byte)(rawCode >> 8);
                buffer[1] = (byte)(rawCode & 0xFF);
                var decoded = bestEncoding.GetString(buffer);
                if (Rune.DecodeFromUtf16(decoded, out var rune, out var consumed) == System.Buffers.OperationStatus.Done &&
                    consumed == decoded.Length && rune.Value != 0xFFFD)
                {
                    lookup.TryAdd(rune.Value, rawCode);
                }
            }
        }

        return lookup;
    }

    internal sealed class Unifont(string key, FontData data) : StrokeFont
    {
        internal string Key { get; } = key;

        internal override bool HasGlyph(int codePoint) => data.TryResolveRawCode(codePoint, out _);

        internal override float GetBaselineAscent(float height) => height <= 0 ? 0 : height;

        internal override float GetLineSpacing(float height)
        {
            if (height <= 0)
                return 0;
            return data.Above == 0 ? height : height * (data.Above + data.Below) / data.Above;
        }

        internal override float GetBaselineDescent(float height)
        {
            if (height <= 0)
                return 0;
            return data.Above == 0 ? 0 : height * data.Below / data.Above;
        }

        internal override VerticalMetrics MeasureVerticalGlyph(string text, float height)
        {
            using var path = BuildCenterline(data, text, height, vertical: true, out _, out var advanceY);
            if (path.PointCount == 0)
                return new VerticalMetrics(advanceY, 0, 0, 0, 0);

            var bounds = path.GetBounds();
            return new VerticalMetrics(advanceY, bounds.Left, bounds.Right, bounds.Top, bounds.Bottom);
        }

        internal override GraphicsPath CreatePath(string text, float height, out float advanceWidth, bool vertical = false) =>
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

        var scale = height / font.Above;
        if (vertical && font.Mode == 0)
        {
            var penY = -(float)font.Above;
            var step = -(float)(font.Above + font.Below);
            var totalAdvanceY = 0f;
            foreach (var rune in text.EnumerateRunes())
            {
                if (!font.TryResolveRawCode(rune.Value, out var rawCode))
                    continue;

                using var glyphPath = new GraphicsPath(FillMode.Winding);
                var glyphRenderer = new ShapeRenderer(glyphPath, font.Shapes, vertical: false, font.IsBigFont);
                glyphRenderer.Render(rawCode);
                if (glyphPath.PointCount > 0)
                {
                    var xShift = glyphRenderer.CursorX > 1e-4f
                        ? -glyphRenderer.CursorX * 0.5f
                        : -(glyphPath.GetBounds().Left + glyphPath.GetBounds().Right) * 0.5f;
                    using var shift = new Matrix(1, 0, 0, 1, xShift, penY);
                    glyphPath.Transform(shift);
                    path.AddPath(glyphPath, false);
                }

                penY += step;
                totalAdvanceY += step;
            }

            if (path.PointCount > 0)
            {
                using var transform = new Matrix(scale, 0, 0, scale, 0, 0);
                path.Transform(transform);
            }

            advanceY = totalAdvanceY * scale;
            return path;
        }

        var renderer = new ShapeRenderer(path, font.Shapes, vertical, font.IsBigFont);
        foreach (var rune in text.EnumerateRunes())
        {
            if (font.TryResolveRawCode(rune.Value, out var rawCode))
                renderer.Render(rawCode);
        }

        if (path.PointCount > 0)
        {
            using var transform = new Matrix(scale, 0, 0, scale, 0, 0);
            path.Transform(transform);
        }

        advanceX = renderer.CursorX * scale;
        advanceY = renderer.CursorY * scale;
        return path;
    }

    private static bool IsInEscapeRanges(byte value, EscapeRange[] ranges)
    {
        for (var i = 0; i < ranges.Length; i++)
        {
            if (ranges[i].Contains(value))
                return true;
        }
        return false;
    }

    private static int[] ReadShapeCodes(byte[] data, SubshapeCodeMode subshapeMode, EscapeRange[] escapeRanges)
    {
        var reader = new ByteReader(data);
        var codes = new List<int>();
        while (reader.HasData)
        {
            var code = reader.ReadByte();
            if (code == 0)
            {
                codes.Add(0);
                return codes.ToArray();
            }

            if (code == 7 && subshapeMode == SubshapeCodeMode.BigFont)
            {
                var first = reader.ReadByte();
                if (first == 0)
                {
                    var subCode = reader.ReadUInt16BigEndian();
                    var offsetX = reader.ReadSByte();
                    var offsetY = reader.ReadSByte();
                    var width = reader.ReadByte();
                    var height = reader.ReadByte();
                    codes.Add(-7);
                    codes.Add(subCode);
                    codes.Add(offsetX);
                    codes.Add(offsetY);
                    codes.Add(width);
                    codes.Add(height);
                }
                else if (IsInEscapeRanges(first, escapeRanges))
                {
                    var second = reader.ReadByte();
                    codes.Add(7);
                    codes.Add((first << 8) | second);
                }
                else
                {
                    codes.Add(7);
                    codes.Add(first);
                }
                continue;
            }

            codes.Add(code);
            switch (code)
            {
                case 3:
                case 4:
                    codes.Add(reader.ReadByte());
                    break;
                case 7:
                    codes.Add(subshapeMode == SubshapeCodeMode.TwoByte ? reader.ReadUInt16BigEndian() : reader.ReadByte());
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
                    // The octant flags use bit 7 (0x80) for clockwise and bits 6..0 for start/span.
                    codes.Add(reader.ReadByte());
                    break;
                case 11:
                    codes.Add(reader.ReadByte());
                    codes.Add(reader.ReadByte());
                    codes.Add(reader.ReadByte());
                    codes.Add(reader.ReadByte());
                    codes.Add(reader.ReadByte());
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

    internal sealed record FontData(
        int Above,
        int Below,
        int Mode,
        Dictionary<int, int[]> Shapes,
        Dictionary<int, int> UnicodeToRawCode,
        bool IsBigFont = false,
        int CharWidth = 0)
    {
        internal bool TryResolveRawCode(int codePoint, out int rawCode)
        {
            if (UnicodeToRawCode.TryGetValue(codePoint, out rawCode) && Shapes.ContainsKey(rawCode))
                return true;
            // BigFont shape keys are raw MBCS byte pairs (0x8140..0xFEFE) that collide with
            // Unicode CJK code points (U+4E00..U+9FFF); only direct single-byte ASCII/lookup hits are valid.
            if (!IsBigFont && Shapes.ContainsKey(codePoint))
            {
                rawCode = codePoint;
                return true;
            }
            rawCode = 0;
            return false;
        }
    }

    private sealed class ByteReader(byte[] data, int offset = 0)
    {
        private int position = offset;
        internal int Position
        {
            get => position;
            set => position = Math.Clamp(value, 0, data.Length);
        }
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

        internal ushort ReadUInt16BigEndian()
        {
            EnsureAvailable(2);
            var value = (ushort)((data[position] << 8) | data[position + 1]);
            position += 2;
            return value;
        }

        internal uint ReadUInt32()
        {
            EnsureAvailable(4);
            var value = (uint)(data[position] |
                              (data[position + 1] << 8) |
                              (data[position + 2] << 16) |
                              (data[position + 3] << 24));
            position += 4;
            return value;
        }

        internal byte[] ReadNullTerminatedBytes(int maxEnd = -1)
        {
            var limit = maxEnd >= 0 ? Math.Min(maxEnd, data.Length) : data.Length;
            var start = position;
            while (position < limit)
            {
                if (data[position++] == 0)
                    return data.AsSpan(start, position - start - 1).ToArray();
            }
            if (maxEnd >= 0)
                return data.AsSpan(start, limit - start).ToArray();
            throw new InvalidDataException("The embedded SHX file is truncated.");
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

    private sealed class ShapeRenderer(
        GraphicsPath path,
        Dictionary<int, int[]> shapes,
        bool vertical = false,
        bool isBigFont = false)
    {
        private const float MaxVectorLength = 1e6f;
        private static readonly float[] VectorX = [1, 1, 1, 0.5f, 0, -0.5f, -1, -1, -1, -1, -1, -0.5f, 0, 0.5f, 1, 1];
        private static readonly float[] VectorY = [0, 0.5f, 1, 1, 1, 1, 1, 0.5f, 0, -0.5f, -1, -1, -1, -1, -1, -0.5f];
        private readonly Stack<PointF> positions = new();
        private readonly HashSet<int> activeShapes = new();
        private PointF cursor;
        private float vectorLength = 1;
        private float scaleX = 1;
        private float scaleY = 1;
        private PointF scaleOrigin;
        private bool penDown = true;
        private bool startFigure = true;

        internal float CursorX => cursor.X;

        internal float CursorY => cursor.Y;

        internal void Render(int rawCode) => Render(rawCode, 0);

        private void Render(int rawCode, int depth)
        {
            if (depth > 32 || !shapes.TryGetValue(rawCode, out var codes) || !activeShapes.Add(rawCode))
                return;

            if (depth == 0)
            {
                vectorLength = 1f;
                positions.Clear();
                penDown = true;
                startFigure = true;
            }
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
                    else if (code == -7)
                    {
                        if (index + 5 > codes.Length)
                            break;
                        var subCode = codes[index++];
                        var ox = codes[index++];
                        var oy = codes[index++];
                        var targetWidth = codes[index++];
                        var targetHeight = codes[index++];
                        if (!skipNext)
                        {
                            var savedCursor = cursor;
                            var savedVectorLength = vectorLength;
                            var savedPenDown = penDown;
                            var savedScaleX = scaleX;
                            var savedScaleY = scaleY;
                            var savedScaleOrigin = scaleOrigin;
                            var subOrigin = new PointF(
                                savedCursor.X + ox * savedVectorLength * savedScaleX,
                                savedCursor.Y + oy * savedVectorLength * savedScaleY);
                            var subMetrics = MeasureShapeExtents(shapes, subCode);
                            var ratioX = targetWidth > 0 && subMetrics.Width > 1e-6f ? targetWidth / subMetrics.Width : 1f;
                            var ratioY = targetHeight > 0 && subMetrics.Height > 1e-6f ? targetHeight / subMetrics.Height : 1f;
                            scaleOrigin = subOrigin;
                            scaleX = savedScaleX * ratioX;
                            scaleY = savedScaleY * ratioY;
                            cursor = PointF.Empty;
                            startFigure = true;
                            penDown = true;
                            Render(subCode, depth + 1);
                            scaleOrigin = savedScaleOrigin;
                            scaleX = savedScaleX;
                            scaleY = savedScaleY;
                            vectorLength = savedVectorLength;
                            penDown = savedPenDown;
                            MoveTo(savedCursor);
                        }
                    }
                    else if (code == 7 && isBigFont && index < codes.Length)
                    {
                        var subShape = codes[index++];
                        if (!skipNext)
                            Render(subShape, depth + 1);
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
                        if (index >= codes.Length)
                            break;
                        var factor = codes[index++];
                        if (!skipNext && factor != 0)
                        {
                            var nextLength = code == 3 ? vectorLength / factor : vectorLength * factor;
                            if (float.IsFinite(nextLength) && nextLength > 0f && nextLength <= MaxVectorLength)
                                vectorLength = nextLength;
                        }
                    }
                    else if (code == 5 && !skipNext)
                    {
                        positions.Push(cursor);
                    }
                    else if (code == 6 && !skipNext)
                    {
                        if (positions.Count > 0)
                            MoveTo(positions.Pop());
                    }
                    else if (code == 7)
                    {
                        if (index >= codes.Length)
                            break;
                        var subShape = codes[index++];
                        if (!skipNext)
                            Render(subShape, depth + 1);
                    }
                    else if (code == 8)
                    {
                        if (index + 2 > codes.Length)
                            break;
                        var x = codes[index++];
                        var y = codes[index++];
                        if (!skipNext)
                            DrawDisplacement(x, y);
                    }
                    else if (code == 9)
                    {
                        while (index + 1 < codes.Length)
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
                        if (index + 2 > codes.Length)
                            break;
                        var radius = codes[index++];
                        DecodeOctants(codes[index++], out var startOctant, out var span, out var counterClockwise);
                        if (span == 0)
                            span = 8;
                        if (!skipNext)
                        {
                            var sweep = (counterClockwise ? 1 : -1) * span * (Math.PI / 4.0);
                            DrawArcFromCursor(radius * vectorLength, startOctant * (Math.PI / 4.0), sweep);
                        }
                    }
                    else if (code == 11)
                    {
                        if (index + 5 > codes.Length)
                            break;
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
                            DrawArcFromCursor(radius * vectorLength, startAngle, endAngle - startAngle);
                    }
                    else if (code == 12)
                    {
                        if (index + 3 > codes.Length)
                            break;
                        var x = codes[index++];
                        var y = codes[index++];
                        var bulge = codes[index++];
                        if (!skipNext)
                            DrawBulge(x, y, bulge);
                    }
                    else if (code == 13)
                    {
                        while (index + 2 < codes.Length)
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
                // Subshapes invoked via Code 7 must preserve cursor.Y for the calling glyph.
                if (depth == 0 && !vertical && Math.Abs(cursor.Y) > 0.0001f)
                    MoveTo(new PointF(cursor.X, 0));
            }
            finally
            {
                activeShapes.Remove(rawCode);
            }
        }

        private static (float Width, float Height) MeasureShapeExtents(IReadOnlyList<int> codes)
        {
            var cursorX = 0f;
            var cursorY = 0f;
            var minX = 0f;
            var maxX = 0f;
            var minY = 0f;
            var maxY = 0f;
            var vectorLength = 1f;
            var index = 0;
            while (index < codes.Count)
            {
                var code = codes[index++];
                if (code == 0)
                    break;
                if (code > 15)
                {
                    var angle = code & 0xF;
                    var length = (code >> 4) & 0xF;
                    cursorX += VectorX[angle] * length * vectorLength;
                    cursorY += VectorY[angle] * length * vectorLength;
                    minX = Math.Min(minX, cursorX);
                    maxX = Math.Max(maxX, cursorX);
                    minY = Math.Min(minY, cursorY);
                    maxY = Math.Max(maxY, cursorY);
                    continue;
                }
                switch (code)
                {
                    case 3:
                    case 4:
                        if (index >= codes.Count) return (0, 0);
                        var factor = codes[index++];
                        if (factor != 0)
                            vectorLength = code == 3 ? vectorLength / factor : vectorLength * factor;
                        break;
                    case 8:
                        if (index + 1 >= codes.Count) return (0, 0);
                        cursorX += codes[index++] * vectorLength;
                        cursorY += codes[index++] * vectorLength;
                        minX = Math.Min(minX, cursorX);
                        maxX = Math.Max(maxX, cursorX);
                        minY = Math.Min(minY, cursorY);
                        maxY = Math.Max(maxY, cursorY);
                        break;
                    case 9:
                        while (index + 1 < codes.Count)
                        {
                            var x = codes[index++];
                            var y = codes[index++];
                            if (x == 0 && y == 0) break;
                            cursorX += x * vectorLength;
                            cursorY += y * vectorLength;
                            minX = Math.Min(minX, cursorX);
                            maxX = Math.Max(maxX, cursorX);
                            minY = Math.Min(minY, cursorY);
                            maxY = Math.Max(maxY, cursorY);
                        }
                        break;
                }
            }
            return (maxX - minX, maxY - minY);
        }

        private static (float Width, float Height) MeasureShapeExtents(Dictionary<int, int[]> shapes, int shapeCode, int depth = 0)
        {
            if (depth > 32 || !shapes.TryGetValue(shapeCode, out var codes))
                return (0, 0);
            var bounds = MeasureShapeExtents(codes);
            var width = bounds.Width;
            var height = bounds.Height;
            for (var index = 0; index + 1 < codes.Length; index++)
            {
                if (codes[index] != 7)
                    continue;
                var nested = MeasureShapeExtents(shapes, codes[index + 1], depth + 1);
                width = Math.Max(width, nested.Width);
                height = Math.Max(height, nested.Height);
                index++;
            }
            return (width, height);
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
            if (!penDown)
            {
                MoveTo(end);
                return;
            }

            var chordX = end.X - start.X;
            var chordY = end.Y - start.Y;
            var chordLength = MathF.Sqrt(chordX * chordX + chordY * chordY);
            var bulge = bulgeCode / 127.0;
            if (chordLength <= 0 || Math.Abs(bulge) <= 0)
            {
                MoveOrDraw(end);
                return;
            }

            var offset = chordLength * (1.0 - bulge * bulge) / (4.0 * bulge);
            var center = new PointF(
                (start.X + end.X) / 2 - chordY / chordLength * (float)offset,
                (start.Y + end.Y) / 2 + chordX / chordLength * (float)offset);
            var radius = MathF.Sqrt(
                (start.X - center.X) * (start.X - center.X) +
                (start.Y - center.Y) * (start.Y - center.Y));
            var startAngle = Math.Atan2(start.Y - center.Y, start.X - center.X);
            var signedSweep = 4.0 * Math.Atan(bulge);
            DrawArcFromCenter(center, radius, startAngle, signedSweep);
        }

        private void DrawArcFromCursor(float radius, double startAngle, double sweep)
        {
            if (radius <= 0 || !float.IsFinite(radius))
                return;

            var center = new PointF(
                cursor.X - (float)Math.Cos(startAngle) * radius,
                cursor.Y - (float)Math.Sin(startAngle) * radius);
            DrawArcFromCenter(center, radius, startAngle, sweep);
        }

        private void DrawArcFromCenter(
            PointF center,
            float radius,
            double startAngle,
            double sweep)
        {
            if (radius <= 0 || !float.IsFinite(radius))
                return;

            if (!penDown)
            {
                var endAngle = startAngle + sweep;
                MoveTo(new PointF(
                    center.X + (float)Math.Cos(endAngle) * radius,
                    center.Y + (float)Math.Sin(endAngle) * radius));
                return;
            }

            var steps = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 24)));
            for (var step = 1; step <= steps; step++)
            {
                var angle = startAngle + sweep * step / steps;
                var point = new PointF(
                    center.X + (float)Math.Cos(angle) * radius,
                    center.Y + (float)Math.Sin(angle) * radius);
                DrawTo(point);
            }
            var end = new PointF(
                center.X + (float)Math.Cos(startAngle + sweep) * radius,
                center.Y + (float)Math.Sin(startAngle + sweep) * radius);
            if (Math.Abs(end.X - cursor.X) > 0.0001f || Math.Abs(end.Y - cursor.Y) > 0.0001f)
                DrawTo(end);
        }

        private void MoveOrDraw(PointF target)
        {
            if (penDown)
                DrawTo(target);
            else
                MoveTo(target);
        }

        private PointF MapPoint(PointF local) =>
            new(scaleOrigin.X + local.X * scaleX, scaleOrigin.Y + local.Y * scaleY);

        private void DrawTo(PointF target)
        {
            if (Math.Abs(target.X - cursor.X) > 0.0001f || Math.Abs(target.Y - cursor.Y) > 0.0001f)
            {
                if (startFigure)
                    path.StartFigure();
                var mappedCursor = MapPoint(cursor);
                var mappedTarget = MapPoint(target);
                path.AddLine(mappedCursor, mappedTarget);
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
            counterClockwise = (specs & 0x80) == 0;
            var magnitude = specs & 0x7F;
            startOctant = (magnitude >> 4) & 0x7;
            span = magnitude & 0xF;
        }
    }
}
