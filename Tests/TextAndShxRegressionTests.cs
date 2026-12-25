// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.IO;
using System.Text;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CadViewer3D;
using CadViewer3D.Load;
using CadViewer3D.Mathematics;
using CadViewer3D.Scene;
using CSMath;
using Xunit;

namespace CADViewerControl.Tests;

public sealed class TextAndShxRegressionTests
{
    [Fact]
    public void EmbeddedShxFontDecodesClockwiseOctantArcUsingSignMagnitude()
    {
        // Code 10, radius 10, spec 0xA4 = CW (bit 7), start octant 2 (90 deg), span 4 (180 deg).
        // Starting at cursor (0, 0) on angle 90 deg => center is (0, -10).
        // Sweeping CW 180 deg goes through (10, -10) down to (0, -20).
        var fontBytes = BuildUnifont(
            above: 10,
            below: 2,
            glyphs: [('A', [10, 10, 0xA4, 0])]);
        using var tempDir = new TempDir();
        var shxPath = Path.Combine(tempDir.Path, "cw_octant.shx");
        File.WriteAllBytes(shxPath, fontBytes);

        Assert.True(EmbeddedShxFont.TryLoadFromFile(shxPath, out var font, out var error), error);
        using var path = font!.CreatePath("A", height: 10, out _);
        Assert.True(path.PointCount > 2);

        var points = path.PathPoints;
        Assert.Contains(points, p => Near(p.X, 10f, 0.25f) && Near(p.Y, -10f, 0.25f));
        Assert.Contains(points, p => Near(p.X, 0f, 0.25f) && Near(p.Y, -20f, 0.25f));
        Assert.DoesNotContain(points, p => p.X < -0.1f);
    }

    [Fact]
    public void EmbeddedShxFontCode11UsesSweepInsteadOfEndAngleForCcwAndCwArcs()
    {
        // Code 11: startOffset=0, endOffset=0 (=256), radius=10 (high=0, low=10).
        // CCW: spec = 0x22 (start octant 2 = 90 deg, span 2 = 90 deg => ends at 180 deg).
        // Start (0, 0) at 90 deg => center (0, -10), end (-10, -10), NOT sweeping 270 deg.
        // CW:  spec = 0x80 | 0x22 = 0xA2 (start octant 2 = 90 deg, span 2 = 90 deg => ends at 0 deg).
        // Start (0, 0) at 90 deg => center (0, -10), end (10, -10).
        var fontBytes = BuildUnifont(
            above: 10,
            below: 2,
            glyphs:
            [
                ('C', [11, 0, 0, 0, 10, 0x22, 0]),
                ('W', [11, 0, 0, 0, 10, 0xA2, 0])
            ]);
        using var tempDir = new TempDir();
        var shxPath = Path.Combine(tempDir.Path, "code11.shx");
        File.WriteAllBytes(shxPath, fontBytes);

        Assert.True(EmbeddedShxFont.TryLoadFromFile(shxPath, out var font, out var error), error);

        using var ccwPath = font!.CreatePath("C", height: 10, out _);
        var ccwPoints = ccwPath.PathPoints;
        Assert.Contains(ccwPoints, p => Near(p.X, -10f, 0.25f) && Near(p.Y, -10f, 0.25f));
        Assert.DoesNotContain(ccwPoints, p => p.Y < -10.5f);
        Assert.DoesNotContain(ccwPoints, p => p.X > 0.1f);

        using var cwPath = font.CreatePath("W", height: 10, out _);
        var cwPoints = cwPath.PathPoints;
        Assert.Contains(cwPoints, p => Near(p.X, 10f, 0.25f) && Near(p.Y, -10f, 0.25f));
        Assert.DoesNotContain(cwPoints, p => p.Y < -10.5f);
        Assert.DoesNotContain(cwPoints, p => p.X < -0.1f);
    }

    [Fact]
    public void EmbeddedShxFontNegativeBulgeArcCurvesToRightOfChord()
    {
        // Chord from (0, 0) to (10, 0) with bulge = -127 (-1.0 semicircle, CW).
        // Right side of +X chord is +Y, so midpoint of the arc is (5, +5), never (5, -5).
        var fontBytes = BuildUnifont(
            above: 10,
            below: 2,
            glyphs: [('B', [12, 10, 0, unchecked((byte)(sbyte)-127), 0])]);
        using var tempDir = new TempDir();
        var shxPath = Path.Combine(tempDir.Path, "bulge_neg.shx");
        File.WriteAllBytes(shxPath, fontBytes);

        Assert.True(EmbeddedShxFont.TryLoadFromFile(shxPath, out var font, out var error), error);
        using var path = font!.CreatePath("B", height: 10, out _);
        var points = path.PathPoints;
        Assert.Contains(points, p => Near(p.X, 5f, 0.25f) && Near(p.Y, 5f, 0.25f));
        Assert.DoesNotContain(points, p => p.Y < -0.1f);
    }

    [Fact]
    public void EmbeddedShxFontArcHonorsPenUpAndSubshapePreservesState()
    {
        // Glyph 'P': pen up (2), CCW octant arc radius 5 start 4 span 4 (moves (0,0) -> (10,0)),
        // then pen down (1), line (0, 5). Only the vertical stroke at x=10 should be emitted.
        // Glyph 'S': move (0, 4) with pen up, call subshape 2 (draws (2, 0)), then draw (0, 2).
        // Subshape 2 must NOT snap cursor.Y to 0 mid-glyph, so the final stroke must end at (2, 6).
        // Glyph 'L': scale vectorLength x2 (4, 2) and push (5), draw (2, 0) -> width 4.
        // Following glyph 'R' draws (2, 0) -> must start fresh at vectorLength=1 (width 2).
        var fontBytes = BuildUnifont(
            above: 10,
            below: 2,
            glyphs:
            [
                (2, [8, 2, 0, 0]),
                ('P', [2, 10, 5, 0x44, 1, 8, 0, 5, 0]),
                ('S', [2, 8, 0, 4, 1, 7, 2, 0, 8, 0, 2, 0]),
                ('L', [4, 2, 5, 8, 2, 0, 0]),
                ('R', [8, 2, 0, 0])
            ]);
        using var tempDir = new TempDir();
        var shxPath = Path.Combine(tempDir.Path, "state.shx");
        File.WriteAllBytes(shxPath, fontBytes);

        Assert.True(EmbeddedShxFont.TryLoadFromFile(shxPath, out var font, out var error), error);

        using var penUpPath = font!.CreatePath("P", height: 10, out _);
        Assert.Equal(2, penUpPath.PointCount);
        Assert.All(penUpPath.PathPoints, p => Assert.True(Near(p.X, 10f, 0.05f)));

        using var subshapePath = font.CreatePath("S", height: 10, out _);
        var subPoints = subshapePath.PathPoints;
        Assert.Contains(subPoints, p => Near(p.X, 0f, 0.05f) && Near(p.Y, 4f, 0.05f));
        Assert.Contains(subPoints, p => Near(p.X, 2f, 0.05f) && Near(p.Y, 4f, 0.05f));
        Assert.Contains(subPoints, p => Near(p.X, 2f, 0.05f) && Near(p.Y, 6f, 0.05f));
        Assert.DoesNotContain(subPoints, p => p.Y < 3.9f);

        using var pairPath = font.CreatePath("LR", height: 10, out var pairAdvance);
        Assert.InRange(pairAdvance, 5.95f, 6.05f);
        Assert.Equal(6f, pairPath.PathPoints.Max(p => p.X), 2);
    }

    [Fact]
    public void ShxShapeFileReadsOneByteCode7SubshapeAndRejectsOverflowShapeNumber()
    {
        // shapes 1.1: shape 1 draws (5, 0); shape 2 invokes Code 7 with 1-byte subshape 1 then draws (0, 5).
        byte[] validShx = BuildShapeFile(
        [
            (1, "SUB", [8, 5, 0, 0]),
            (2, "MAIN", [7, 1, 8, 0, 5, 0])
        ]);
        using (var stream = new MemoryStream(validShx))
        {
            Assert.True(ShxShapeFile.TryLoad(stream, out var shapeFile));
            Assert.True(shapeFile!.TryRender(2, out var strokes));
            var points = strokes.SelectMany(s => s.Points).ToArray();
            Assert.Contains(points, p => Near(p.X, 5f, 0.05f) && Near(p.Y, 0f, 0.05f));
            Assert.Contains(points, p => Near(p.X, 5f, 0.05f) && Near(p.Y, 5f, 0.05f));
        }

        // Shape number 0x8000 (> short.MaxValue) must fail TryLoad cleanly without OverflowException.
        byte[] overflowShx = BuildShapeFile([(0x8000, "BIG", [8, 1, 0, 0])]);
        using (var stream = new MemoryStream(overflowShx))
        {
            Assert.False(ShxShapeFile.TryLoad(stream, out var loaded));
            Assert.Null(loaded);
        }
    }

    [Fact]
    public void TextAlignedAtWorldOriginDoesNotDoubleOffset()
    {
        using var tempDir = new TempDir();
        var path = Path.Combine(tempDir.Path, "origin_align.dxf");
        var document = new CadDocument();
        var style = new TextStyle("OriginStyle") { Filename = "simplex.shx" };
        document.TextStyles.Add(style);

        document.Entities.Add(new TextEntity
        {
            Value = "CENTER",
            Height = 10,
            Style = style,
            HorizontalAlignment = TextHorizontalAlignment.Center,
            VerticalAlignment = TextVerticalAlignmentType.Baseline,
            InsertPoint = new XYZ(-30, 0, 0),
            AlignmentPoint = XYZ.Zero
        });

        document.Entities.Add(new TextEntity
        {
            Value = "SPAN",
            Height = 10,
            Style = style,
            HorizontalAlignment = TextHorizontalAlignment.Aligned,
            VerticalAlignment = TextVerticalAlignmentType.Baseline,
            InsertPoint = new XYZ(-40, 30, 0),
            AlignmentPoint = new XYZ(0, 30, 0)
        });

        using (var writer = new DxfWriter(path, document))
            writer.Write();

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);

        var centerEntity = scene.Entities.First(e => e.EntityType == "Text");
        var alignedEntity = scene.Entities.Last(e => e.EntityType == "Text");

        var centerPts = GetEntityPoints(scene, centerEntity);
        Assert.NotEmpty(centerPts);
        var centerMidX = (centerPts.Min(p => p.X) + centerPts.Max(p => p.X)) * 0.5f;
        Assert.InRange(centerMidX, -2f, 2f);

        var alignedPts = GetEntityPoints(scene, alignedEntity);
        Assert.NotEmpty(alignedPts);
        // For ALIGNED text, the advance width is scaled to span [-40, 0].
        // The rightmost ink sits at x = -40 + 40 * (inkWidth / advanceWidth).
        var expectedInkWidth = FontLoader.MeasureWidth("SPAN", BundledStrokeFonts.Latin, BundledStrokeFonts.Cjk, 10);
        var expectedAdvanceWidth = FontLoader.MeasureAdvanceWidth("SPAN", BundledStrokeFonts.Latin, BundledStrokeFonts.Cjk, 10);
        var expectedMaxX = -40f + 40f * (expectedInkWidth / expectedAdvanceWidth);
        Assert.InRange(alignedPts.Min(p => p.X), -42f, -38f);
        Assert.InRange(alignedPts.Max(p => p.X), expectedMaxX - 1f, expectedMaxX + 1f);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AcAdSharpPreservesHatchStyleAndTextAlignmentPresenceInAsciiAndBinaryDxf(bool binary)
    {
        using var tempDir = new TempDir();
        var hatchPath = Path.Combine(tempDir.Path, $"hatch_style_{(binary ? "bin" : "ascii")}.dxf");
        var hatchDoc = new CadDocument();
        static ACadSharp.Entities.Hatch MakeRectHatch(HatchStyleType style)
        {
            var hatch = new ACadSharp.Entities.Hatch { Style = style, IsSolid = true };
            var path = new ACadSharp.Entities.Hatch.BoundaryPath();
            var pts = new[] { new XY(0, 0), new XY(10, 0), new XY(10, 10), new XY(0, 10) };
            for (var i = 0; i < pts.Length; i++)
                path.Edges.Add(new ACadSharp.Entities.Hatch.BoundaryPath.Line { Start = pts[i], End = pts[(i + 1) % pts.Length] });
            hatch.Paths.Add(path);
            return hatch;
        }
        hatchDoc.Entities.Add(MakeRectHatch(HatchStyleType.Outer));
        hatchDoc.Entities.Add(MakeRectHatch(HatchStyleType.Ignore));
        DxfWriter.Write(hatchPath, hatchDoc, binary: binary);

        var loadedHatches = DxfReader.Read(hatchPath).Entities.OfType<ACadSharp.Entities.Hatch>().ToArray();
        Assert.Equal(2, loadedHatches.Length);
        Assert.Equal(HatchStyleType.Outer, loadedHatches[0].Style);
        Assert.Equal(HatchStyleType.Ignore, loadedHatches[1].Style);

        var textWithOriginPath = Path.Combine(tempDir.Path, $"text_origin_{(binary ? "bin" : "ascii")}.dxf");
        var textDoc = new CadDocument();
        textDoc.Entities.Add(new TextEntity
        {
            Value = "EXPLICIT",
            Height = 10,
            HorizontalAlignment = TextHorizontalAlignment.Center,
            InsertPoint = new XYZ(-30, 0, 0),
            AlignmentPoint = XYZ.Zero
        });
        DxfWriter.Write(textWithOriginPath, textDoc, binary: binary);

        var readExplicit = Assert.Single(DxfReader.Read(textWithOriginPath).Entities.OfType<TextEntity>());
        Assert.True(readExplicit.HasAlignmentPoint);
        Assert.Equal(XYZ.Zero, readExplicit.AlignmentPoint);

        var textOmittedPath = Path.Combine(tempDir.Path, $"text_omitted_{(binary ? "bin" : "ascii")}.dxf");
        var omittedDoc = new CadDocument();
        omittedDoc.Entities.Add(new TextEntity
        {
            Value = "OMITTED",
            Height = 10,
            HorizontalAlignment = TextHorizontalAlignment.Center,
            InsertPoint = new XYZ(-30, 0, 0)
        });
        DxfWriter.Write(textOmittedPath, omittedDoc, binary: binary, new DxfWriterConfiguration { WriteOptionalValues = false });

        var readOmitted = Assert.Single(DxfReader.Read(textOmittedPath).Entities.OfType<TextEntity>());
        Assert.False(readOmitted.HasAlignmentPoint);

        var loadedOmitted = DXFLoader.Load(textOmittedPath);
        using var scene = Assert.IsType<Scene>(loadedOmitted.Scene);
        var entity = Assert.Single(scene.Entities, e => e.EntityType == "Text");
        var pts = GetEntityPoints(scene, entity);
        Assert.NotEmpty(pts);
        var midX = (pts.Min(p => p.X) + pts.Max(p => p.X)) * 0.5f;
        Assert.InRange(midX, -32f, -28f);
    }

    [Fact]
    public void TextEncodingDecodesCaretUnicodeMifAndControlCodesWithoutCorruptingLiterals()
    {
        Assert.Equal("m^2", TextEncoding.DecodeCaretEncoding("m^2"));
        Assert.Equal("a^b", TextEncoding.DecodeCaretEncoding("a^^b"));
        Assert.Equal("^中", TextEncoding.DecodeCaretEncoding("^中"));
        Assert.Equal("A^B", TextEncoding.DecodeCaretEncoding("A^ B"));
        Assert.Equal("A\tB", TextEncoding.DecodeCaretEncoding("A^IB"));
        Assert.Equal("A\nB", TextEncoding.DecodeCaretEncoding("A^JB"));

        Assert.Equal("\u220550 \u00B0 \u00B10.1 A %", TextEncoding.DecodeDxfText("%%c50 %%d %%p0.1 %%065 %%%"));
        Assert.Equal("\u00B0 中", TextEncoding.DecodeDxfText(@"\U+00B0 \M+5D6D0"));
        Assert.Equal("あ", TextEncoding.DecodeDxfText(@"\M+182A0"));
        Assert.Equal("中", TextEncoding.DecodeDxfText(@"\M+2A4A4"));

        var plain = TextEncoding.DecodeDxfText("A%%uBC%%uD %%oEF%%o", out var spans);
        Assert.Equal("ABCD EF", plain);
        Assert.Equal(2, spans.Count);
        Assert.Equal(new TextDecorationSpan(1, 2, true, false, false), spans[0]);
        Assert.Equal(new TextDecorationSpan(5, 2, false, true, false), spans[1]);
    }

    [Fact]
    public void TextEntityRendersUnderlineAndOverlineDecorationLines()
    {
        using var tempDir = new TempDir();
        var path = Path.Combine(tempDir.Path, "decor.dxf");
        var document = new CadDocument();
        var style = new TextStyle("DecorStyle") { Filename = "simplex.shx" };
        document.TextStyles.Add(style);

        document.Entities.Add(new TextEntity
        {
            Value = "%%uAB%%u %%oCD%%o",
            Height = 10,
            Style = style,
            InsertPoint = XYZ.Zero
        });

        using (var writer = new DxfWriter(path, document))
            writer.Write();

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        var entity = Assert.Single(scene.Entities, e => e.EntityType == "Text");
        var points = GetEntityPoints(scene, entity);
        Assert.NotEmpty(points);

        Assert.Contains(points, p => Near(p.Y, -2.5f, 0.1f));
        Assert.Contains(points, p => Near(p.Y, 12.5f, 0.1f));
    }

    private static Vec3[] GetEntityPoints(Scene scene, SceneEntity entity) =>
        scene.Layers
            .SelectMany(layer => layer.Drawables)
            .SelectMany(mesh => mesh.EntityRanges
                .Where(range => range.Entity.Id == entity.Id)
                .SelectMany(range => Enumerable.Range((int)(mesh.vertexOffset + range.FirstVertex), (int)range.VertexCount)
                    .Select(index => scene.Vertices[index].Position)))
            .ToArray();

    private static bool Near(float actual, float expected, float tolerance) =>
        Math.Abs(actual - expected) <= tolerance;

    private static byte[] BuildUnifont(byte above, byte below, (int CodePoint, byte[] Commands)[] glyphs)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write("AutoCAD-86 unifont 1.0\r\n"u8);
        writer.Write(new byte[] { 0x1A, 0, 0, 0, 0, 0, 0, 0, above, below, 0, 0, 0, 0 });
        foreach (var (codePoint, commands) in glyphs)
        {
            writer.Write((ushort)codePoint);
            writer.Write((ushort)(commands.Length + 1));
            writer.Write((byte)0);
            writer.Write(commands);
        }
        writer.Flush();
        return stream.ToArray();
    }

    private static byte[] BuildShapeFile((ushort ShapeNumber, string Name, byte[] Commands)[] shapes)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write("AutoCAD-86 shapes 1.1\r\n\x1A"u8);
        writer.Write(shapes.Min(s => s.ShapeNumber));
        writer.Write(shapes.Max(s => s.ShapeNumber));
        writer.Write((ushort)shapes.Length);
        foreach (var (number, name, commands) in shapes)
        {
            writer.Write(number);
            writer.Write((ushort)(name.Length + 1 + commands.Length));
        }
        foreach (var (_, name, commands) in shapes)
        {
            writer.Write(Encoding.ASCII.GetBytes(name));
            writer.Write((byte)0);
            writer.Write(commands);
        }
        writer.Flush();
        return stream.ToArray();
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("CADViewer_TextShx_").FullName;

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch { }
        }
    }
}
