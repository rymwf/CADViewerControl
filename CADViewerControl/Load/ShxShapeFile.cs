// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using CadViewer3D.Mathematics;

namespace CadViewer3D.Load;

internal sealed class ShxShapeFile
{
    internal readonly record struct Stroke(IReadOnlyList<Vec2> Points);

    private static readonly float[] VectorX = [1, 1, 1, 0.5f, 0, -0.5f, -1, -1, -1, -1, -1, -0.5f, 0, 0.5f, 1, 1];
    private static readonly float[] VectorY = [0, 0.5f, 1, 1, 1, 1, 1, 0.5f, 0, -0.5f, -1, -1, -1, -1, -1, -0.5f];

    private readonly IReadOnlyDictionary<short, byte[]> shapes;
    private readonly IReadOnlyDictionary<string, short> shapeNumbersByName;

    private ShxShapeFile(
        IReadOnlyDictionary<short, byte[]> shapes,
        IReadOnlyDictionary<string, short> shapeNumbersByName)
    {
        this.shapes = shapes;
        this.shapeNumbersByName = shapeNumbersByName;
    }

    internal bool Contains(short shapeNumber) => shapes.ContainsKey(shapeNumber);

    internal bool TryGetShapeNumber(string shapeName, out short shapeNumber) =>
        shapeNumbersByName.TryGetValue(shapeName, out shapeNumber);

    internal static bool TryLoad(string path, out ShxShapeFile? shapeFile)
    {
        try
        {
            using var stream = File.OpenRead(path);
            shapeFile = Load(stream);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or OverflowException)
        {
            shapeFile = null;
            return false;
        }
    }

    internal static bool TryLoad(Stream stream, out ShxShapeFile? shapeFile)
    {
        try
        {
            shapeFile = Load(stream);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or OverflowException)
        {
            shapeFile = null;
            return false;
        }
    }

    internal bool TryRender(short shapeNumber, out IReadOnlyList<Stroke> strokes)
    {
        if (!shapes.ContainsKey(shapeNumber))
        {
            strokes = [];
            return false;
        }

        try
        {
            var state = new RenderState();
            RenderShape(shapeNumber, state, depth: 0);
            state.Flush();
            strokes = state.Strokes;
            return strokes.Count > 0;
        }
        catch (Exception exception) when (exception is InvalidDataException or OverflowException)
        {
            strokes = [];
            return false;
        }
    }

    private static ShxShapeFile Load(Stream stream)
    {
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        var data = memory.ToArray();
        if (data.Length < 32 || data.Length > 32 * 1024 * 1024)
            throw new InvalidDataException("SHX file size is invalid.");

        var signature = System.Text.Encoding.ASCII.GetString(data, 0, Math.Min(data.Length, 23));
        if (!signature.StartsWith("AutoCAD-86 shapes 1.0", StringComparison.Ordinal) &&
            !signature.StartsWith("AutoCAD-86 shapes 1.1", StringComparison.Ordinal))
            throw new InvalidDataException("Only AutoCAD-86 SHX shape files are supported.");

        var offset = 0x17;
        if (data[offset++] != 0x1A)
            throw new InvalidDataException("SHX shape table signature is invalid.");
        _ = ReadUInt16(data, ref offset); // first shape number
        _ = ReadUInt16(data, ref offset); // last shape number
        var shapeCount = ReadUInt16(data, ref offset);
        if (shapeCount == 0 || shapeCount > 4096)
            throw new InvalidDataException("SHX shape count is invalid.");

        var index = new (short ShapeNumber, ushort ByteCount)[shapeCount];
        for (var shapeIndex = 0; shapeIndex < shapeCount; shapeIndex++)
        {
            var rawShapeNumber = ReadUInt16(data, ref offset);
            if (rawShapeNumber > short.MaxValue)
                throw new InvalidDataException($"SHX shape number {rawShapeNumber} exceeds supported range.");
            index[shapeIndex] = ((short)rawShapeNumber, ReadUInt16(data, ref offset));
        }

        var shapes = new Dictionary<short, byte[]>();
        var shapeNumbersByName = new Dictionary<string, short>(StringComparer.OrdinalIgnoreCase);
        foreach (var (shapeNumber, byteCount) in index)
        {
            if (offset + byteCount > data.Length)
                throw new InvalidDataException("SHX shape record exceeds the file size.");
            var recordEnd = offset + byteCount;
            var nameEnd = Array.IndexOf(data, (byte)0, offset, byteCount);
            if (nameEnd < 0 || nameEnd + 1 > recordEnd)
                throw new InvalidDataException("SHX shape name is malformed.");

            var shapeName = System.Text.Encoding.ASCII.GetString(data, offset, nameEnd - offset);
            if (string.IsNullOrWhiteSpace(shapeName))
                throw new InvalidDataException("SHX shape name is empty.");

            var instructions = data[(nameEnd + 1)..recordEnd];
            if (instructions.Length == 0 || instructions[^1] != 0)
                throw new InvalidDataException("SHX shape instructions are not terminated.");
            shapes[shapeNumber] = instructions;
            shapeNumbersByName.TryAdd(shapeName, shapeNumber);
            offset = recordEnd;
        }

        return new ShxShapeFile(shapes, shapeNumbersByName);
    }

    private void RenderShape(short shapeNumber, RenderState state, int depth)
    {
        if (depth > 16 || !shapes.TryGetValue(shapeNumber, out var codes))
            return;

        if (depth == 0)
            state.PenDown = true;
        var index = 0;
        var skipNext = false;
        while (index < codes.Length)
        {
            var code = codes[index++];
            if (code > 15 && !skipNext)
            {
                var vectorLength = (code >> 4) & 0xF;
                var angle = code & 0xF;
                state.DrawTo(state.Current + new Vec2(VectorX[angle], VectorY[angle]) * (vectorLength * state.VectorLength));
            }
            else if (code == 0)
            {
                break;
            }
            else if (code == 1 && !skipNext)
            {
                state.PenDown = true;
            }
            else if (code == 2 && !skipNext)
            {
                state.PenDown = false;
                state.Flush();
            }
            else if (code == 3 || code == 4)
            {
                var factor = ReadOperand(codes, ref index);
                if (!skipNext && factor != 0)
                    state.VectorLength = code == 3 ? state.VectorLength / factor : state.VectorLength * factor;
            }
            else if (code == 5 && !skipNext)
            {
                state.LocationStack.Push(state.Current);
            }
            else if (code == 6 && !skipNext)
            {
                if (state.LocationStack.Count > 0)
                    state.MoveTo(state.LocationStack.Pop());
            }
            else if (code == 7)
            {
                var subShape = ReadOperand(codes, ref index);
                if (!skipNext)
                    RenderShape((short)subShape, state, depth + 1);
            }
            else if (code == 8)
            {
                var x = ReadSignedOperand(codes, ref index);
                var y = ReadSignedOperand(codes, ref index);
                if (!skipNext)
                    state.DrawTo(state.Current + new Vec2(x, y) * state.VectorLength);
            }
            else if (code == 9)
            {
                while (index + 1 < codes.Length)
                {
                    var x = ReadSignedOperand(codes, ref index);
                    var y = ReadSignedOperand(codes, ref index);
                    if (x == 0 && y == 0)
                        break;
                    if (!skipNext)
                        state.DrawTo(state.Current + new Vec2(x, y) * state.VectorLength);
                }
            }
            else if (code == 10)
            {
                var radius = ReadOperand(codes, ref index) * state.VectorLength;
                var specs = ReadOperand(codes, ref index);
                if (!skipNext)
                    RenderOctantArc(state, radius, specs, startOffset: 0, endOffset: 0);
            }
            else if (code == 11)
            {
                var startOffset = ReadOperand(codes, ref index);
                var endOffset = ReadOperand(codes, ref index);
                var radius = (ReadOperand(codes, ref index) << 8) | ReadOperand(codes, ref index);
                var specs = ReadOperand(codes, ref index);
                if (!skipNext)
                    RenderOctantArc(state, radius * state.VectorLength, specs, startOffset, endOffset);
            }
            else if (code == 12)
            {
                var x = ReadSignedOperand(codes, ref index);
                var y = ReadSignedOperand(codes, ref index);
                var bulge = unchecked((sbyte)ReadOperand(codes, ref index));
                if (!skipNext)
                    RenderBulge(state, x, y, bulge);
            }
            else if (code == 13)
            {
                while (index + 1 < codes.Length)
                {
                    var x = ReadSignedOperand(codes, ref index);
                    var y = ReadSignedOperand(codes, ref index);
                    if (x == 0 && y == 0)
                        break;
                    var bulge = unchecked((sbyte)ReadOperand(codes, ref index));
                    if (!skipNext)
                        RenderBulge(state, x, y, bulge);
                }
            }
            else if (code == 14 && !skipNext)
            {
                skipNext = true;
                continue;
            }

            skipNext = false;
        }
    }

    private static void RenderOctantArc(RenderState state, float radius, int specs, int startOffset, int endOffset)
    {
        if (radius <= 0 || !float.IsFinite(radius))
            return;

        var counterClockwise = (specs & 0x80) == 0;
        var octants = specs & 0x7F;
        var startOctant = (octants >> 4) & 0x7;
        var span = octants & 0xF;
        if (span == 0)
            span = 8;

        var startAngle = startOctant * Math.PI / 4.0;
        var endAngle = startAngle + (counterClockwise ? 1 : -1) * span * Math.PI / 4.0;
        if (startOffset != 0 || endOffset != 0)
        {
            if (endOffset == 0)
                endOffset = 256;
            var finalOctant = counterClockwise ? startOctant + span - 1 : startOctant - span + 1;
            var sign = counterClockwise ? 1 : -1;
            startAngle += sign * startOffset * Math.PI / (4.0 * 256.0);
            endAngle = finalOctant * Math.PI / 4.0 + sign * endOffset * Math.PI / (4.0 * 256.0);
        }

        var center = state.Current - new Vec2((float)Math.Cos(startAngle), (float)Math.Sin(startAngle)) * radius;
        var sweep = endAngle - startAngle;
        var samples = Math.Max(2, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 24.0)));
        for (var sample = 1; sample <= samples; sample++)
        {
            var angle = startAngle + sweep * sample / samples;
            state.DrawTo(center + new Vec2((float)Math.Cos(angle), (float)Math.Sin(angle)) * radius);
        }
    }

    private static void RenderBulge(RenderState state, int x, int y, sbyte bulge)
    {
        var end = state.Current + new Vec2(x, y) * state.VectorLength;
        if (bulge == 0)
        {
            state.DrawTo(end);
            return;
        }

        var chordVector = end - state.Current;
        var chordLength = chordVector.Length;
        var bulgeValue = Math.Abs(bulge) / 127.0;
        var sweep = 4.0 * Math.Atan(bulgeValue);
        if (chordLength <= 1e-6 || sweep <= 1e-6)
        {
            state.DrawTo(end);
            return;
        }

        var tangent = chordVector / chordLength;
        var normal = new Vec2(-tangent.Y, tangent.X) * Math.Sign(bulge);
        var centerDistance = chordLength / (2.0 * Math.Tan(sweep / 2.0));
        var center = (state.Current + end) / 2 + normal * (float)centerDistance;
        var startAngle = Math.Atan2(state.Current.Y - center.Y, state.Current.X - center.X);
        var radius = MathF.Sqrt((state.Current.X - center.X) * (state.Current.X - center.X) + (state.Current.Y - center.Y) * (state.Current.Y - center.Y));
        var signedSweep = Math.Sign(bulge) * sweep;
        var samples = Math.Max(2, (int)Math.Ceiling(sweep / (Math.PI / 24.0)));
        for (var sample = 1; sample <= samples; sample++)
        {
            var angle = startAngle + signedSweep * sample / samples;
            state.DrawTo(center + new Vec2((float)Math.Cos(angle), (float)Math.Sin(angle)) * radius);
        }
    }

    private static ushort ReadUInt16(byte[] data, ref int offset)
    {
        EnsureAvailable(data, offset, 2);
        var value = (ushort)(data[offset] | data[offset + 1] << 8);
        offset += 2;
        return value;
    }

    private static int ReadOperand(byte[] data, ref int offset)
    {
        EnsureAvailable(data, offset, 1);
        return data[offset++];
    }

    private static int ReadSignedOperand(byte[] data, ref int offset) => unchecked((sbyte)ReadOperand(data, ref offset));

    private static void EnsureAvailable(byte[] data, int offset, int length)
    {
        if (offset < 0 || length < 0 || offset > data.Length - length)
            throw new InvalidDataException("SHX shape instruction is truncated.");
    }

    private sealed class RenderState
    {
        private List<Vec2>? currentStroke;

        internal Vec2 Current { get; set; }
        internal float VectorLength { get; set; } = 1;
        internal bool PenDown { get; set; } = true;
        internal Stack<Vec2> LocationStack { get; } = new();
        internal List<Stroke> Strokes { get; } = [];

        internal void MoveTo(Vec2 point)
        {
            Flush();
            Current = point;
        }

        internal void DrawTo(Vec2 point)
        {
            if (PenDown)
            {
                currentStroke ??= [Current];
                if (currentStroke.Count == 0 || currentStroke[^1] != point)
                    currentStroke.Add(point);
            }
            else
            {
                Flush();
            }
            Current = point;
        }

        internal void Flush()
        {
            if (currentStroke is { Count: >= 2 })
                Strokes.Add(new Stroke(currentStroke.ToArray()));
            currentStroke = null;
        }
    }
}
