// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text;

namespace CadViewer3D.Load;

internal abstract class StrokeFont
{
    internal readonly record struct VerticalMetrics(float AdvanceY, float MinX, float MaxX, float MinY, float MaxY);

    internal abstract bool HasGlyph(int codePoint);
    internal abstract float GetBaselineAscent(float height);
    internal abstract float GetBaselineDescent(float height);
    internal abstract float GetLineSpacing(float height);
    internal abstract VerticalMetrics MeasureVerticalGlyph(string text, float height);
    internal abstract GraphicsPath CreatePath(string text, float height, out float advanceWidth, bool vertical = false);

    internal virtual float MeasureAdvance(string text, float height)
    {
        using var path = CreatePath(text, height, out var advance);
        return advance;
    }
}

internal sealed class StrokePathFont(
    IReadOnlyDictionary<int, StrokePathFont.Glyph> glyphs,
    float referenceHeight,
    float descent) : StrokeFont
{
    internal sealed record Glyph(float Advance, PointF[][] Strokes);

    internal override bool HasGlyph(int codePoint) => glyphs.ContainsKey(codePoint);
    internal override float GetBaselineAscent(float height) => Math.Max(height, 0);
    internal override float GetBaselineDescent(float height) => Math.Max(height, 0) * (descent / referenceHeight);
    internal override float GetLineSpacing(float height) => GetBaselineAscent(height) + GetBaselineDescent(height);

    internal override float MeasureAdvance(string text, float height)
    {
        var advance = 0f;
        foreach (var rune in text.EnumerateRunes())
        {
            if (glyphs.TryGetValue(rune.Value, out var glyph))
                advance += glyph.Advance;
        }
        return advance * (Math.Max(height, 0) / referenceHeight);
    }

    internal override VerticalMetrics MeasureVerticalGlyph(string text, float height)
    {
        using var path = CreatePath(text, height, out _, vertical: true);
        var bounds = path.PointCount == 0 ? RectangleF.Empty : path.GetBounds();
        var count = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (HasGlyph(rune.Value))
                count++;
        }
        return new(-count * GetLineSpacing(height), bounds.Left, bounds.Right, bounds.Top, bounds.Bottom);
    }

    internal override GraphicsPath CreatePath(string text, float height, out float advanceWidth, bool vertical = false)
    {
        var path = new GraphicsPath();
        advanceWidth = 0;
        if (height <= 0)
            return path;

        var scale = height / referenceHeight;
        var penX = 0f;
        var penY = -referenceHeight;
        foreach (var rune in text.EnumerateRunes())
        {
            if (!glyphs.TryGetValue(rune.Value, out var glyph))
                continue;

            var xOffset = vertical ? -glyph.Advance / 2f : penX;
            var yOffset = vertical ? penY : 0f;
            foreach (var stroke in glyph.Strokes)
            {
                var points = new PointF[stroke.Length];
                for (var index = 0; index < stroke.Length; index++)
                    points[index] = new((stroke[index].X + xOffset) * scale, (stroke[index].Y + yOffset) * scale);
                path.StartFigure();
                path.AddLines(points);
            }

            if (vertical)
                penY -= referenceHeight + descent;
            else
                penX += glyph.Advance;
        }
        advanceWidth = penX * scale;
        return path;
    }
}
