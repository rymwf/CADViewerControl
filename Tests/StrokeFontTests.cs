// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.IO;
using System.Text;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using CadViewer3D;
using CadViewer3D.Load;
using CadViewer3D.Scene;
using CSMath;
using Xunit;

namespace CADViewerControl.Tests;

public sealed class StrokeFontTests
{
    [Fact]
    public void ReliefUsesSvgStrokeBreaksAndDeclaredFontMetrics()
    {
        var geometry = FontLoader.GetFontGeometry("A", BundledStrokeFonts.Latin, BundledStrokeFonts.Cjk, 680);
        Assert.Empty(geometry.OutlineTriangles);
        Assert.Equal(new float[] { 155, 213, 522, 213, 606, 0, 342, 675, 342, 675, 338, 675, 338, 675, 70, 0 },
            geometry.ShapeLineSegments);
        Assert.Equal(996, FontLoader.MeasureAdvanceWidth("A ", BundledStrokeFonts.Latin, BundledStrokeFonts.Cjk, 680));
        Assert.Equal(926, FontLoader.MeasureWidth("A ", BundledStrokeFonts.Latin, BundledStrokeFonts.Cjk, 680));
        Assert.Equal(880, FontLoader.GetVerticalColumnSpacing(BundledStrokeFonts.Latin, 680));
    }

    [Fact]
    public void MixedStrokesUseReliefAdvanceAndHeiBaseline()
    {
        const float height = 10;
        var geometry = FontLoader.GetFontGeometry("A 中", BundledStrokeFonts.Latin, BundledStrokeFonts.Cjk, height);
        Assert.Empty(geometry.OutlineTriangles);
        var advance = 996f * height / 680;
        var heiScale = height / 208;
        var points = geometry.ShapeLineSegments;
        AssertClose(advance + 79.5f * heiScale, points[16]);
        AssertClose(101.5f * heiScale, points[17]);
        AssertClose(advance + 80.5f * heiScale, points[18]);
        AssertClose(129.5f * heiScale, points[19]);
        AssertClose(advance + 160 * heiScale,
            FontLoader.MeasureAdvanceWidth("A 中", BundledStrokeFonts.Latin, BundledStrokeFonts.Cjk, height));
    }

    [Fact]
    public void HeiVerticalGeometryAndMeasurementUseTheSameGlyphOrigin()
    {
        const float height = 208;
        var metrics = FontLoader.MeasureVerticalGlyph("中", BundledStrokeFonts.Latin, BundledStrokeFonts.Cjk, height);
        var geometry = FontLoader.GetFontGeometry("中", BundledStrokeFonts.Latin, BundledStrokeFonts.Cjk, height, vertical: true);
        Assert.Empty(geometry.OutlineTriangles);
        AssertClose(-0.5f, geometry.ShapeLineSegments[0]);
        AssertClose(101.5f - height, geometry.ShapeLineSegments[1]);
        AssertClose(129.5f - height, metrics.MaxY);
        Assert.True(metrics.AdvanceY <= -height);
    }

    [Fact]
    public void HeiOutsideItsCoverageUsesTheExistingCjkOutlinePath()
    {
        const string text = "𠮷";
        Assert.False(BundledStrokeFonts.Find(BundledStrokeFonts.Cjk)!.HasGlyph(0x20BB7));
        var expected = FontLoader.GetFontGeometry(text, "Arial", "FangSong", 10);
        var actual = FontLoader.GetFontGeometry(text, BundledStrokeFonts.Latin, BundledStrokeFonts.Cjk, 10);
        Assert.Empty(actual.ShapeLineSegments);
        Assert.Equal(expected.OutlineTriangles, actual.OutlineTriangles);
        AssertClose(FontLoader.MeasureAdvanceWidth(text, "Arial", "FangSong", 10),
            FontLoader.MeasureAdvanceWidth(text, BundledStrokeFonts.Latin, BundledStrokeFonts.Cjk, 10));
    }

    [Theory]
    [InlineData("", false, DxfLoadStatus.Success)]
    [InlineData("simplex.shx", false, DxfLoadStatus.PartialSuccess)]
    [InlineData("missing-font.shx", true, DxfLoadStatus.PartialSuccess)]
    public void TextAndMTextUseTheSameBundledFallback(string file, bool invalid, DxfLoadStatus status)
    {
        const float height = 10;
        var directory = Directory.CreateTempSubdirectory("CADViewer_StrokeFonts_");
        var path = Path.Combine(directory.FullName, "mixed.dxf");
        var shx = Path.Combine(directory.FullName, "missing-font.shx");
        try
        {
            if (invalid)
                File.WriteAllText(shx, "invalid font");
            var drawing = new CadDocument();
            var style = new DxfTestTextStyle("MissingStroke", file);
            drawing.TextStyles.Add(style);
            drawing.Entities.Add(new TextEntity { Value = "A 中", Height = height, Style = style });
            drawing.Entities.Add(new MText { Value = @"A {\H1.25x;中}", Height = height, Style = style, InsertPoint = new XYZ(0, 30, 0) });
            using (var writer = new DxfWriter(path, drawing))
                writer.Write();

            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<CadViewer3D.Scene.Scene>(outcome.Scene);
            Assert.Equal(status, outcome.Result.Status);
            if (status == DxfLoadStatus.Success)
                Assert.Empty(outcome.Result.Issues);
            else
            {
                var issue = Assert.Single(outcome.Result.Issues);
                Assert.Equal(invalid ? DxfLoadIssueKind.StyleDegraded : DxfLoadIssueKind.MissingExternalResource, issue.Kind);
                Assert.Contains(BundledStrokeFonts.Latin, issue.Message);
            }

            var drawables = scene.Layers.SelectMany(layer => layer.Drawables).ToArray();
            Assert.NotEmpty(drawables);
            Assert.All(drawables, drawable => Assert.Equal(GeometryPrimitive.Lines, drawable.primitiveType));
            Assert.Contains(scene.Vertices, point => point.Position.Y > 20 && point.Position.X > 8);
            Assert.Contains(scene.Vertices, point => point.Position.Y < 10 && point.Position.X > 8);
        }
        finally
        {
            File.Delete(path);
            File.Delete(shx);
            directory.Delete();
        }
    }

    [Fact]
    public void FontAssemblyContainsUpstreamLicensesButNoSimplexFont()
    {
        var resources = typeof(StrokeFont).Assembly.GetManifestResourceNames();
        Assert.Contains("CadViewer3D.Fonts.Licenses.Relief-SingleLine-OFL.txt", resources);
        Assert.Contains("CadViewer3D.Fonts.Licenses.Hei-Stroke-OFL.txt", resources);
        Assert.DoesNotContain("CadViewer3D.Load.simplex.shx", resources);
    }

    internal static byte[] MakeUnifont(int codePoint)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write("AutoCAD-86 unifont 1.0\r\n"u8);
        writer.Write(new byte[] { 0x1A, 0, 0, 0, 0, 0, 0, 0, 10, 2, 0, 0, 0, 0 });
        writer.Write((ushort)codePoint);
        byte[] commands = [8, 8, 10, 2, 8, 248, 0, 1, 8, 8, 246, 2, 8, 2, 0, 0];
        writer.Write((ushort)(commands.Length + 1));
        writer.Write((byte)0);
        writer.Write(commands);
        writer.Flush();
        return stream.ToArray();
    }

    private static void AssertClose(float expected, float actual) =>
        Assert.InRange(actual, expected - 1e-4f, expected + 1e-4f);
}
