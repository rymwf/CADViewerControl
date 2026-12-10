// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Globalization;
using System.IO;
using CadViewer3D.Mathematics;

namespace CadViewer3D.Load;

internal static class CxfLinetypeShapes
{
    private static readonly Lazy<Dictionary<string, List<ShxShapeFile.Stroke>>> Shapes = new(Load);

    internal static bool TryGet(short shapeNumber, out IReadOnlyList<ShxShapeFile.Stroke> strokes)
    {
        var name = shapeNumber switch
        {
            130 => "TRACK1",
            131 => "ZIG",
            132 => "BOX",
            133 => "CIRC1",
            134 => "BAT",
            _ => null
        };

        if (name != null && Shapes.Value.TryGetValue(name, out var shape) && shape.Count > 0)
        {
            strokes = shape;
            return true;
        }

        strokes = [];
        return false;
    }

    private static Dictionary<string, List<ShxShapeFile.Stroke>> Load()
    {
        var shapes = new Dictionary<string, List<ShxShapeFile.Stroke>>(StringComparer.OrdinalIgnoreCase);
        using var stream = typeof(CxfLinetypeShapes).Assembly.GetManifestResourceStream("CadViewer3D.Load.ltypeshp.cxf");
        if (stream == null)
            return shapes;

        using var reader = new StreamReader(stream);
        List<ShxShapeFile.Stroke>? shape = null;
        while (reader.ReadLine()?.Trim() is { } line)
        {
            if (line.Length == 0 || line[0] == '#')
                continue;

            if (line[0] == '[')
            {
                var nameStart = line.IndexOf(']');
                var name = nameStart >= 0 ? line[(nameStart + 1)..].Trim() : string.Empty;
                shape = name.Length != 0 && shapes.TryAdd(name, []) ? shapes[name] : null;
                continue;
            }

            if (shape != null)
                shape.Add(ParseStroke(line));
        }

        return shapes;
    }

    private static ShxShapeFile.Stroke ParseStroke(string line)
    {
        var separator = line.IndexOf(' ');
        if (separator <= 0)
            throw new InvalidDataException($"Invalid bundled CXF stroke: '{line}'.");

        var command = line[..separator];
        var coordinates = line[(separator + 1)..].Split(',');
        var values = new double[coordinates.Length];
        for (var index = 0; index < coordinates.Length; index++)
        {
            if (!double.TryParse(coordinates[index], NumberStyles.Float, CultureInfo.InvariantCulture, out values[index]) ||
                !double.IsFinite(values[index]))
                throw new InvalidDataException($"Invalid bundled CXF coordinate: '{coordinates[index]}'.");
        }

        if (command == "L" && values.Length == 4)
            return new ShxShapeFile.Stroke([ReadPoint(0), ReadPoint(2)]);
        if (command is not ("PL" or "PLC") || values.Length < 6 || values.Length % 3 != 0)
            throw new InvalidDataException($"Unsupported bundled CXF stroke: '{line}'.");

        var points = new List<Vec2> { ReadPoint(0) };
        for (var index = 3; index < values.Length; index += 3)
            AppendSegment(points, ReadPoint(index), values[index - 1]);
        if (command == "PLC")
            AppendSegment(points, points[0], values[^1]);
        return new ShxShapeFile.Stroke(points);

        Vec2 ReadPoint(int index) => new((float)values[index], (float)values[index + 1]);
    }

    private static void AppendSegment(List<Vec2> points, Vec2 end, double bulge)
    {
        var start = points[^1];
        var chord = end - start;
        if (Math.Abs(bulge) > 1e-8 && chord.Length > 1e-8f)
        {
            var sweep = 4 * Math.Atan(bulge);
            var centerFactor = (1 - bulge * bulge) / (4 * bulge);
            var centerX = ((double)start.X + end.X) / 2 - chord.Y * centerFactor;
            var centerY = ((double)start.Y + end.Y) / 2 + chord.X * centerFactor;
            var offsetX = start.X - centerX;
            var offsetY = start.Y - centerY;
            var sampleCount = Math.Max(2, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 24)));
            for (var sample = 1; sample < sampleCount; sample++)
            {
                var (sin, cos) = Math.SinCos(sweep * sample / sampleCount);
                points.Add(new Vec2((float)(centerX + offsetX * cos - offsetY * sin),
                    (float)(centerY + offsetX * sin + offsetY * cos)));
            }
        }

        points.Add(end);
    }
}
