// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Drawing;
using System.IO;
using System.Text;
using ACadSharp;
using ACadSharp.Blocks;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using ACadSharp.XData;
using CadViewer3D;
using CadViewer3D.Load;
using CadViewer3D.Mathematics;
using CadViewer3D.Scene;
using CSMath;
using Xunit;
using DxfColor = ACadSharp.Color;

namespace CADViewerControl.Tests;

public sealed class Batch3ATextAndFontsRegressionTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("CADViewer_Batch3A_");
    private int nextId;

    // --- B3-01: Multiline ATTRIB / ATTDEF ---

    [Fact]
    public void MultiLineAttributeAndConstantMultiLineAttDefRenderAndTranslateInMInsert()
    {
        var path = Save(doc =>
        {
            var style = new TextStyle("AttrStyle") { Filename = "simplex.shx" };
            doc.TextStyles.Add(style);

            var block = new BlockRecord("MultiAttrBlock");
            block.Entities.Add(new Line(XYZ.Zero, new XYZ(10, 0, 0)));
            var constDef = new AttributeDefinition
            {
                Tag = "CONST",
                Flags = AttributeFlags.Constant,
                AttributeType = AttributeType.ConstantMultiLine,
                InsertPoint = new XYZ(0, 40, 0),
                Height = 10,
                Style = style,
                MText = new MText
                {
                    Value = @"TOP\PBOT",
                    InsertPoint = new XYZ(0, 40, 0),
                    Height = 10,
                    Style = style,
                    AttachmentPoint = AttachmentPointType.TopLeft
                }
            };
            block.Entities.Add(constDef);
            doc.BlockRecords.Add(block);

            var insert = new Insert(block)
            {
                InsertPoint = new XYZ(10, 0, 0),
                ColumnCount = 2,
                ColumnSpacing = 100
            };
            var attr = new AttributeEntity
            {
                Tag = "NOTE",
                AttributeType = AttributeType.MultiLine,
                InsertPoint = new XYZ(10, 0, 0),
                Height = 10,
                Style = style,
                MText = new MText
                {
                    Value = @"L1\PL2",
                    InsertPoint = new XYZ(10, 0, 0),
                    Height = 10,
                    Style = style,
                    AttachmentPoint = AttachmentPointType.TopLeft
                }
            };
            insert.Attributes.Add(attr);
            doc.Entities.Add(insert);
        });

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        var pts = GetAllPoints(scene);
        Assert.NotEmpty(pts);

        // Two MINSERT cells spaced by 100 along X; both cells have multiline constant + dynamic ATTRIBs.
        Assert.True(pts.Any(p => p.X < 50 && p.Y < 0), "Expected first cell multiline ATTRIB below Y=0.");
        Assert.True(pts.Any(p => p.X > 105 && p.Y < 0), "Expected second MINSERT cell multiline ATTRIB translated along +X.");
        Assert.True(pts.Any(p => p.X < 50 && p.Y > 25), "Expected first cell constant multiline ATTDEF above Y=25.");
        Assert.True(pts.Any(p => p.X > 105 && p.Y > 25), "Expected second cell constant multiline ATTDEF above Y=25.");
    }

    // --- B3-02: EmbeddedShxFont shapes 1.0/1.1, bigfont 1.0, unifont headerLength, mode==0, safety, ShxShapeCatalog ---

    [Fact]
    public void EmbeddedShxFontLoadsShapes11TextFontWithOneByteSubshape()
    {
        var shxPath = Path.Combine(directory.FullName, "text_shapes11.shx");
        // Header shape 0: description + above=10, below=2, mode=0.
        // Shape 1 (subshape): horizontal stroke (4, 0).
        // Shape 'A' (65): invoke 1-byte subshape 1, then vertical stroke (0, 6).
        File.WriteAllBytes(shxPath, BuildShapesFont(
        [
            (0, "TestShapes", [10, 2, 0]),
            (1, "SUB", [8, 4, 0, 0]),
            ('A', "A", [7, 1, 8, 0, 6, 0])
        ]));

        Assert.True(EmbeddedShxFont.TryLoadFromFile(shxPath, out var font, out var error), error);
        Assert.True(font!.HasGlyph('A'));
        using var path = font.CreatePath("A", height: 10, out _);
        var pts = path.PathPoints;
        Assert.Contains(pts, p => Near(p.X, 4f, 0.05f) && Near(p.Y, 0f, 0.05f));
        Assert.Contains(pts, p => Near(p.X, 4f, 0.05f) && Near(p.Y, 6f, 0.05f));
    }

    [Fact]
    public void EmbeddedShxFontLoadsBigFont10AndComposesWithoutStyleDegraded()
    {
        const string bigFontName = "testbig_gbk.shx";
        var shxPath = Path.Combine(directory.FullName, bigFontName);
        // '中' in GBK (code page 936) is 0xD6 0xD0 => ushort 0xD6D0.
        File.WriteAllBytes(shxPath, BuildBigFont(
            escapeRanges: [(0xA1, 0xFE)],
            above: 10,
            below: 2,
            mode: 0,
            glyphs: [(0xD6D0, [8, 8, 0, 8, 0, 8, 0])]));

        Assert.True(EmbeddedShxFont.TryLoadFromFile(shxPath, out var font, out var error), error);
        Assert.True(font!.HasGlyph('中'));

        var dxfPath = Save(doc =>
        {
            var style = new TextStyle("BigFontStyle") { Filename = "simplex.shx", BigFontFilename = bigFontName };
            doc.TextStyles.Add(style);
            doc.Entities.Add(new TextEntity { Value = "中", Height = 10, Style = style });
        });

        var outcome = DXFLoader.Load(dxfPath);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.DoesNotContain(outcome.Result.Issues, i => i.Message.Contains("Bigfont SHX", StringComparison.Ordinal));
        var pts = GetAllPoints(scene);
        Assert.Contains(pts, p => Near(p.X, 8f, 0.1f) && Near(p.Y, 8f, 0.1f));
    }

    [Fact]
    public void EmbeddedShxFontReadsBigEndianTwoByteSubshapeAndExtendedBigFontSizing()
    {
        var unifontPath = Path.Combine(directory.FullName, "two_byte_subshape.shx");
        File.WriteAllBytes(unifontPath, BuildUnifontWithHeaderLength(
            headerLength: 4,
            above: 10,
            below: 0,
            mode: 0,
            glyphs:
            [
                (0x1234, [8, 2, 0, 2, 0, 0]),
                ('A', [7, 0x12, 0x34, 0, 0])
            ]));

        Assert.True(EmbeddedShxFont.TryLoadFromFile(unifontPath, out var unifont, out var error), error);
        using var unifontPathData = unifont!.CreatePath("A", 10, out _);
        Assert.Contains(unifontPathData.PathPoints, point => Near(point.X, 2f, 0.05f));

        var bigFontPath = Path.Combine(directory.FullName, "extended_bigfont.shx");
        File.WriteAllBytes(bigFontPath, BuildBigFont(
            escapeRanges: [(0xA1, 0xFE)],
            above: 10,
            below: 0,
            mode: 0,
            glyphs:
            [
                (0x1234, [8, 10, 0, 8, 0, 10, 0]),
                (0xD6D0, [7, 0, 0x12, 0x34, 1, 2, 5, 20, 0, 0])
            ],
            extendedHeader: true,
            charWidth: 10));
        Assert.True(EmbeddedShxFont.TryLoadFromFile(bigFontPath, out var bigFont, out error), error);
        using var bigFontGlyph = bigFont!.CreatePath("中", 10, out _);
        var bounds = bigFontGlyph.GetBounds();
        Assert.InRange(bounds.Width, 4.9f, 5.1f);
        Assert.InRange(bounds.Height, 19.9f, 20.1f);
    }

    [Fact]
    public void EmbeddedShxFontRespectsUnifontHeaderLengthModeZeroVerticalAndMalformedOpcodes()
    {
        // Unifont with explicit headerLength = 10 (extra trailing header bytes skipped cleanly), mode = 0.
        var unifontPath = Path.Combine(directory.FullName, "hdr_mode0.shx");
        File.WriteAllBytes(unifontPath, BuildUnifontWithHeaderLength(
            headerLength: 10,
            above: 10,
            below: 2,
            mode: 0,
            glyphs:
            [
                // Include code 3 zero-factor and code 6 unbalanced pop before normal stroke.
                ('A', [3, 0, 6, 8, 6, 0, 0]),
                ('B', [8, 0, 8, 0])
            ]));

        Assert.True(EmbeddedShxFont.TryLoadFromFile(unifontPath, out var font, out var error), error);
        Assert.True(font!.HasGlyph('A'));

        // Vertical mode == 0 must stack downward with negative AdvanceY = -(above + below) per glyph.
        var vMetrics = font.MeasureVerticalGlyph("AB", height: 10);
        Assert.InRange(vMetrics.AdvanceY, -24.1f, -23.9f);
        Assert.True(vMetrics.MinY < -12f);
    }

    [Fact]
    public void ShxShapeCatalogFallsBackToBaseDirectoryForMissingRootedPath()
    {
        var shxName = "rooted_fallback.shx";
        var localShx = Path.Combine(directory.FullName, shxName);
        File.WriteAllBytes(localShx, BuildShapeLibrary([(1, "DIAMOND", [8, 2, 0, 0])]));

        var nonexistentRooted = Path.Combine(@"Z:\NoSuchFolder_CADViewer", shxName);
        var style = new TextStyle("ShapeStyle")
        {
            Filename = nonexistentRooted,
            Flags = StyleFlags.IsShape
        };

        var catalog = new ShxShapeCatalog(directory.FullName, [style], FontOptions.Default);
        var resolution = catalog.Resolve("DIAMOND", nonexistentRooted);
        Assert.Equal(ShxShapeCatalog.ResolutionKind.Found, resolution.Kind);
        Assert.Equal(Path.GetFullPath(localShx), Path.GetFullPath(resolution.FilePath!));
    }

    // --- B3-03: MTEXT formatting and layout ---

    [Fact]
    public void MTextInlineFontCommaSplitAndStackEscapesParseCleanly()
    {
        const string bigFontName = "inline_big.shx";
        File.WriteAllBytes(Path.Combine(directory.FullName, bigFontName), BuildBigFont(
            escapeRanges: [(0xA1, 0xFE)],
            above: 10,
            below: 2,
            mode: 0,
            glyphs: [(0xD6D0, [8, 5, 5, 0])]));

        var path = Save(doc =>
        {
            var style = new TextStyle("Base") { Filename = "simplex.shx" };
            doc.TextStyles.Add(style);
            // \Fprimary,bigfont; must split on comma and resolve bigfont SHX without StyleDegraded.
            doc.Entities.Add(MakeMText(@"{\Fsimplex.shx,inline_big.shx;中}", XYZ.Zero, 10, style));
            // \S with \U+00B1 and escaped \/ must not truncate at backslash.
            doc.Entities.Add(MakeMText(@"{\S\U+00B10.05^0.02;}", new XYZ(0, 40, 0), 10, style));
            doc.Entities.Add(MakeMText(@"{\SA\/B/C;}", new XYZ(0, 80, 0), 10, style));
        });

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.DoesNotContain(outcome.Result.Issues, i => i.Message.Contains("Bigfont SHX", StringComparison.Ordinal));
        var entities = scene.Entities.Where(e => e.EntityType == "MText").ToArray();
        Assert.Equal(3, entities.Length);
        Assert.All(entities, e => Assert.NotEmpty(GetEntityPoints(scene, e)));
    }

    [Fact]
    public void PlainMTextCenterAndRightBackgroundMaskAnchorsToRectangleWidth()
    {
        var path = Save(doc =>
        {
            var style = new TextStyle("MaskAlign") { Filename = "simplex.shx" };
            doc.TextStyles.Add(style);

            var center = MakeMText("A", new XYZ(0, 0, 0), 10, style, AttachmentPointType.TopCenter, 100);
            center.BackgroundFillFlags = BackgroundFillFlags.UseBackgroundFillColor;
            center.BackgroundColor = new DxfColor(2);
            center.BackgroundScale = 1.0;
            doc.Entities.Add(center);

            var right = MakeMText("A", new XYZ(0, 50, 0), 10, style, AttachmentPointType.TopRight, 100);
            right.BackgroundFillFlags = BackgroundFillFlags.UseBackgroundFillColor;
            right.BackgroundColor = new DxfColor(3);
            right.BackgroundScale = 1.0;
            doc.Entities.Add(right);
        });

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        var entities = scene.Entities.Where(e => e.EntityType == "MText").ToArray();
        Assert.Equal(2, entities.Length);

        var centerMask = GetRolePoints(scene, entities[0], GeometryRenderRole.AnnotationFill);
        Assert.InRange(centerMask.Min(p => p.X), -50.5f, -49.5f);
        Assert.InRange(centerMask.Max(p => p.X), 49.5f, 50.5f);

        var rightMask = GetRolePoints(scene, entities[1], GeometryRenderRole.AnnotationFill);
        Assert.InRange(rightMask.Min(p => p.X), -100.5f, -99.5f);
        Assert.InRange(rightMask.Max(p => p.X), -0.5f, 0.5f);
    }

    [Fact]
    public void BlockByBlockMTextPreservesInlineColorOverrideAndResolvesC256ToLayerColor()
    {
        var path = Save(doc =>
        {
            var style = new TextStyle("Clr") { Filename = "simplex.shx" };
            doc.TextStyles.Add(style);

            var greenLayer = new ACadSharp.Tables.Layer("GreenLayer") { Color = new DxfColor(3) };
            doc.Layers.Add(greenLayer);

            var block = new BlockRecord("ColorBlock");
            var mtext = MakeMText(@"{\C1;RED} {\C0;BLK}", XYZ.Zero, 10, style);
            mtext.Color = DxfColor.ByBlock;
            block.Entities.Add(mtext);
            doc.BlockRecords.Add(block);

            var insert = new Insert(block) { Color = new DxfColor(5) }; // Blue INSERT.
            doc.Entities.Add(insert);

            // Explicit red MTEXT with inline \C256; should resolve inner run to green layer color.
            var byLayerReset = MakeMText(@"{\C256;GRN}", new XYZ(0, 40, 0), 10, style);
            byLayerReset.Layer = greenLayer;
            byLayerReset.Color = new DxfColor(1);
            doc.Entities.Add(byLayerReset);
        });

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        var red = Common.PackUnorm4x8(255, 0, 0, 255);
        var green = Common.PackUnorm4x8(0, 255, 0, 255);
        var blue = Common.PackUnorm4x8(0, 0, 255, 255);

        var insertEntity = Assert.Single(scene.Entities, e => e.EntityType == "Insert");
        var insertColors = GetEntityColors(scene, insertEntity);
        Assert.Contains(red, insertColors);
        Assert.Contains(blue, insertColors);

        var standaloneMText = Assert.Single(scene.Entities, e => e.EntityType == "MText");
        var standaloneColors = GetEntityColors(scene, standaloneMText);
        Assert.Contains(green, standaloneColors);
        Assert.DoesNotContain(red, standaloneColors);
    }

    [Fact]
    public void MTextInheritsStyleObliqueExactSpacingLiteralWhitespaceTabAlignAndDecorations()
    {
        var path = Save(doc =>
        {
            var oblique = new TextStyle("Obl") { Filename = "simplex.shx", ObliqueAngle = 30.0 * Math.PI / 180.0 };
            var plain = new TextStyle("Plain") { Filename = "simplex.shx" };
            doc.TextStyles.Add(oblique);
            doc.TextStyles.Add(plain);

            // Plain MTEXT inheriting Style.ObliqueAngle = 30 deg.
            doc.Entities.Add(MakeMText("I", new XYZ(0, 0, 0), 10, oblique));
            doc.Entities.Add(MakeMText("I", new XYZ(40, 0, 0), 10, plain));

            // LineSpacingStyle.Exact must keep pitch equal to defaultLinePitch even with \H2x;.
            var exact = MakeMText(@"{\H2x;A}\PB", new XYZ(0, 80, 0), 10, plain);
            exact.LineSpacingStyle = LineSpacingStyleType.Exact;
            exact.LineSpacing = 1.0;
            doc.Entities.Add(exact);

            var atLeast = MakeMText(@"{\H2x;A}\PB", new XYZ(80, 80, 0), 10, plain);
            atLeast.LineSpacingStyle = LineSpacingStyleType.AtLeast;
            atLeast.LineSpacing = 1.0;
            doc.Entities.Add(atLeast);

            // Literal \t and \n inside rich MTEXT.
            doc.Entities.Add(MakeMText("\\pxt10;{\\C1;A}\tB\nC", new XYZ(0, 160, 0), 10, plain));

            // Right-aligned tab stop at 10 * H = 100.
            doc.Entities.Add(MakeMText("\\pxtr10;A\tBB", new XYZ(0, 220, 0), 10, plain));

            // Underlined oblique run + underlined stack run must use AnnotationLine role.
            doc.Entities.Add(MakeMText(@"{\Q30;\LAA\l}", new XYZ(0, 260, 0), 10, plain));
            doc.Entities.Add(MakeMText(@"{\L\S1/2;\l}", new XYZ(0, 300, 0), 10, plain));

            // Non-split word across inline color change.
            doc.Entities.Add(MakeMText(@"A {\C1;WW}{\C2;WW}", new XYZ(0, 340, 0), 10, plain, AttachmentPointType.TopLeft, 45));

            // \A2; stack alongside taller \H2x; run aligns near top (~20), not baseHeight=10.
            doc.Entities.Add(MakeMText(@"{\H2x;H}{\A2;\H0.5x;\S1/2;}", new XYZ(0, 420, 0), 10, plain));
        });

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        var entities = scene.Entities.Where(e => e.EntityType == "MText").ToArray();
        Assert.Equal(10, entities.Length);

        var obliquePts = GetEntityPoints(scene, entities[0]);
        var uprightPts = GetEntityPoints(scene, entities[1]);
        var obliqueWidth = obliquePts.Max(p => p.X) - obliquePts.Min(p => p.X);
        var uprightWidth = uprightPts.Max(p => p.X) - uprightPts.Min(p => p.X);
        Assert.True(obliqueWidth > uprightWidth + 2f, $"Expected oblique MTEXT to shear wider (oblique={obliqueWidth}, upright={uprightWidth}).");

        var exactHeight = BoundsHeight(GetEntityPoints(scene, entities[2]));
        var atLeastHeight = BoundsHeight(GetEntityPoints(scene, entities[3]));
        Assert.True(atLeastHeight > exactHeight + 2f, $"Expected AtLeast ({atLeastHeight}) taller than Exact ({exactHeight}).");

        var literalPts = GetEntityPoints(scene, entities[4]);
        Assert.True(literalPts.Max(p => p.X) >= 99f, "Expected literal \\t to jump to tab stop 100.");
        Assert.True(BoundsHeight(literalPts) > 20f, "Expected literal \\n to start a second line.");

        var rightTabPts = GetEntityPoints(scene, entities[5]);
        Assert.InRange(rightTabPts.Max(p => p.X), 98f, 102f);

        // Underlined oblique run and underlined stack both emit AnnotationLine drawables.
        Assert.Contains(GetEntityDrawables(scene, entities[6]), d => d.RenderState.Role == GeometryRenderRole.AnnotationLine);
        var stackLinePts = GetRolePoints(scene, entities[7], GeometryRenderRole.AnnotationLine);
        Assert.NotEmpty(stackLinePts);
        Assert.True(stackLinePts.Min(p => p.Y) < 299f, "Expected underline below stacked run.");

        // Non-split cluster moves entire WWWW onto line 2 (2 lines total, height ~26.7, not split mid-word).
        var clusterPts = GetEntityPoints(scene, entities[8]);
        var line1MaxX = clusterPts.Where(p => p.Y > 328f).Max(p => p.X);
        Assert.True(line1MaxX < 15f, $"Expected only 'A' on line 1 without splitting WWWW (line1MaxX={line1MaxX}).");

        // Stack top aligned with \H2x; run (top Y near 420).
        var stackAlignPts = GetEntityPoints(scene, entities[9]);
        var rightStackPts = stackAlignPts.Where(p => p.X > 10f).ToArray();
        Assert.NotEmpty(rightStackPts);
        Assert.True(rightStackPts.Max(p => p.Y) > 416f, $"Expected \\A2; stack top near 420 (actual={rightStackPts.Max(p => p.Y)}).");
    }

    // --- B3-04: TextEncoding, FontCatalog, FontLoader ---

    [Fact]
    public void TextEncodingPreservesControlRange127To159()
    {
        var decoded = TextEncoding.DecodeDxfText("%%127%%128%%129%%159", out _);
        Assert.Equal("\u007F\u0080\u0081\u009F", decoded);
    }

    [Fact]
    public void FontCatalogReadsAcadXDataBoldAndItalicFlags()
    {
        var style = new TextStyle("BoldItalicStyle");
        var acad = new AppId("ACAD");
        style.ExtendedData.Add(acad,
        [
            new ExtendedDataString("Arial"),
            new ExtendedDataInteger32(0x02000000 | 0x01000000)
        ]);

        var issues = new List<DxfLoadIssue>();
        using var catalog = new FontCatalog(directory.FullName, FontOptions.Default, issues);
        Assert.Equal(System.Drawing.FontStyle.Bold | System.Drawing.FontStyle.Italic, catalog.GetFontStyle(style));
    }

    [Theory]
    [InlineData("ANSI_1252", 1252)]
    [InlineData("ansi936", 936)]
    [InlineData("DOS932", 932)]
    [InlineData("dos950", 950)]
    [InlineData("gb2312", 936)]
    [InlineData("big5", 950)]
    [InlineData("kcs5601", 949)]
    [InlineData("johab", 1361)]
    [InlineData("shift_jis", 932)]
    [InlineData("SHIFT-JIS", 932)]
    [InlineData("unknown", 0)]
    [InlineData("", 0)]
    public void FontCatalogParsesLegacyDxfCodePageAliases(string value, int expectedCodePage)
    {
        Assert.Equal(expectedCodePage, FontCatalog.ParseWindowsCodePage(value));
    }

    [Theory]
    [InlineData("big5", 0xA4A4)]
    [InlineData("DOS932", 0x9286)]
    public void FontCatalogUsesLegacyCodePageAliasesWhenMappingBigFontGlyphs(string headerCodePage, int glyphCode)
    {
        var bigFontName = $"legacy_{headerCodePage}.shx";
        File.WriteAllBytes(Path.Combine(directory.FullName, bigFontName), BuildBigFont(
            escapeRanges: [(0xA1, 0xFE)],
            above: 10,
            below: 2,
            mode: 0,
            glyphs: [((ushort)glyphCode, [8, 2, 0, 0])]));

        var style = new TextStyle("LegacyBigFont")
        {
            Filename = "simplex.shx",
            BigFontFilename = bigFontName
        };
        var issues = new List<DxfLoadIssue>();
        using var catalog = new FontCatalog(directory.FullName, FontOptions.Default, issues, headerCodePage);

        Assert.Equal(bigFontName, catalog.GetCjkFontName(style));
        Assert.True(catalog.HasGlyph(bigFontName, '中'));
    }

    [Fact]
    public void FontLoaderIncludesCjkDescentAndAdvancesVerticallyOnMixedRuns()
    {
        var mixedDescent = FontLoader.GetBaselineDescent("A中", "Arial", "FangSong", 10);
        var latinDescent = FontLoader.GetBaselineDescent("A", "Arial", "FangSong", 10);
        Assert.True(mixedDescent >= latinDescent);

        var vertical = FontLoader.MeasureVerticalGlyph("A中", BundledStrokeFonts.Latin, BundledStrokeFonts.Cjk, 10);
        Assert.True(vertical.AdvanceY < -18f, $"Expected mixed vertical AdvanceY < -18 (actual={vertical.AdvanceY}).");
    }

    [SkippableFact]
    public void FontLoaderAcceptsBoldOnlyPrivateFontWithoutGenericFallback()
    {
        var windowsFonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        var boldFile = Path.Combine(windowsFonts, "timesbd.ttf");
        Skip.If(!File.Exists(boldFile), "Requires installed timesbd.ttf.");

        var copyName = "boldonly_test.ttf";
        File.Copy(boldFile, Path.Combine(directory.FullName, copyName));
        var issues = new List<DxfLoadIssue>();
        using var catalog = new FontCatalog(directory.FullName, FontOptions.Default, issues);
        var faceKey = catalog.ResolvePrimaryFontName(copyName);
        using var font = FontLoader.GetFont(faceKey, 12, catalog);
        Assert.NotEqual(FontFamily.GenericSansSerif.Name, font.Name);
        Assert.True(font.Bold || font.Style == System.Drawing.FontStyle.Regular);
    }

    public void Dispose()
    {
        try
        {
            if (directory.Exists)
                directory.Delete(recursive: true);
        }
        catch
        {
        }
    }

    // --- Helpers ---

    private string Save(Action<CadDocument> build)
    {
        var document = new CadDocument();
        build(document);
        var path = Path.Combine(directory.FullName, $"test-{++nextId}.dxf");
        using var writer = new DxfWriter(path, document);
        writer.Write();
        return path;
    }

    private static MText MakeMText(
        string value,
        XYZ position,
        double height,
        TextStyle? style = null,
        AttachmentPointType attachment = AttachmentPointType.TopLeft,
        double rectangleWidth = 0)
    {
        return new MText
        {
            Value = value,
            InsertPoint = position,
            Height = height,
            Style = style ?? TextStyle.Default,
            AttachmentPoint = attachment,
            RectangleWidth = rectangleWidth
        };
    }

    private static Vec3[] GetAllPoints(Scene scene) =>
        scene.Vertices.Select(v => v.Position).ToArray();

    private static SceneGeometry[] GetEntityDrawables(Scene scene, SceneEntity entity) =>
        scene.Layers.SelectMany(l => l.Drawables)
            .Where(d => d.EntityRanges.Any(r => r.Entity.Id == entity.Id))
            .ToArray();

    private static Vec3[] GetEntityPoints(Scene scene, SceneEntity entity) =>
        scene.Layers.SelectMany(l => l.Drawables)
            .SelectMany(d => d.EntityRanges
                .Where(r => r.Entity.Id == entity.Id)
                .SelectMany(r => ReadRangePoints(scene, d, r)))
            .ToArray();

    private static Vec3[] GetRolePoints(Scene scene, SceneEntity entity, GeometryRenderRole role) =>
        scene.Layers.SelectMany(l => l.Drawables)
            .Where(d => d.RenderState.Role == role)
            .SelectMany(d => d.EntityRanges
                .Where(r => r.Entity.Id == entity.Id)
                .SelectMany(r => ReadRangePoints(scene, d, r)))
            .ToArray();

    private static IEnumerable<Vec3> ReadRangePoints(Scene scene, SceneGeometry d, EntityGeometryRange r)
    {
        if (r.IndexCount > 0)
        {
            for (var i = 0; i < (int)r.IndexCount; i++)
                yield return scene.Vertices[d.vertexOffset + scene.Indices[(int)(d.firstIndex + r.FirstIndex) + i]].Position;
        }
        else
        {
            for (var i = 0; i < (int)r.VertexCount; i++)
                yield return scene.Vertices[d.vertexOffset + (int)r.FirstVertex + i].Position;
        }
    }

    private static uint[] GetEntityColors(Scene scene, SceneEntity entity) =>
        GetEntityDrawables(scene, entity)
            .Select(d => scene.InstanceAttributes[(int)d.firstInstance].Color)
            .ToArray();

    private static float BoundsHeight(Vec3[] pts) =>
        pts.Length == 0 ? 0 : pts.Max(p => p.Y) - pts.Min(p => p.Y);

    private static bool Near(float actual, float expected, float tolerance) =>
        Math.Abs(actual - expected) <= tolerance;

    private static byte[] BuildShapesFont((ushort Number, string Name, byte[] Data)[] entries)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);
        bw.Write("AutoCAD-86 shapes 1.1\r\n"u8);
        bw.Write((byte)0x1A);
        bw.Write((ushort)0);
        bw.Write((ushort)(entries.Length - 1));
        bw.Write((ushort)entries.Length);
        var records = new byte[entries.Length][];
        for (var i = 0; i < entries.Length; i++)
        {
            var nameBytes = Encoding.ASCII.GetBytes(entries[i].Name);
            records[i] = [.. nameBytes, 0, .. entries[i].Data];
            bw.Write(entries[i].Number);
            bw.Write((ushort)records[i].Length);
        }
        foreach (var rec in records)
            bw.Write(rec);
        bw.Flush();
        return ms.ToArray();
    }

    private static byte[] BuildShapeLibrary((ushort Number, string Name, byte[] Data)[] entries) =>
        BuildShapesFont(entries);

    private static byte[] BuildBigFont(
        (byte Start, byte End)[] escapeRanges,
        byte above,
        byte below,
        byte mode,
        (ushort Code, byte[] Data)[] glyphs,
        bool extendedHeader = false,
        byte charWidth = 0)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);
        bw.Write("AutoCAD-86 bigfont 1.0\r\n"u8);
        bw.Write((byte)0x1A);
        bw.Write((ushort)8); // entrySize
        var itemCount = (ushort)(glyphs.Length + 1);
        bw.Write(itemCount);
        bw.Write((ushort)escapeRanges.Length);
        foreach (var (s, e) in escapeRanges)
        {
            bw.Write((ushort)s);
            bw.Write((ushort)e);
        }

        var headerPayload = extendedHeader
            ? new byte[] { above, 0, mode, charWidth, 0 }
            : [above, below, mode];
        var headerRecord = new byte[4 + headerPayload.Length];
        headerRecord[0] = (byte)'B';
        headerRecord[1] = (byte)'I';
        headerRecord[2] = (byte)'G';
        Array.Copy(headerPayload, 0, headerRecord, 4, headerPayload.Length);
        var dataOffset = (uint)(ms.Position + itemCount * 8);
        bw.Write((ushort)0);
        bw.Write((ushort)headerRecord.Length);
        bw.Write(dataOffset);
        dataOffset += (uint)headerRecord.Length;
        var glyphRecords = new byte[glyphs.Length][];
        for (var i = 0; i < glyphs.Length; i++)
        {
            var (code, data) = glyphs[i];
            var record = new byte[data.Length + 1];
            record[0] = 0; // empty null-terminated glyph name prefix
            Array.Copy(data, 0, record, 1, data.Length);
            glyphRecords[i] = record;
            bw.Write(code);
            bw.Write((ushort)record.Length);
            bw.Write(dataOffset);
            dataOffset += (uint)record.Length;
        }
        bw.Write(headerRecord);
        foreach (var record in glyphRecords)
            bw.Write(record);
        bw.Flush();
        return ms.ToArray();
    }

    private static byte[] BuildUnifontWithHeaderLength(
        ushort headerLength,
        byte above,
        byte below,
        byte mode,
        (ushort Code, byte[] Data)[] glyphs)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);
        bw.Write("AutoCAD-86 unifont 1.0\r\n"u8);
        bw.Write((byte)0x1A);
        bw.Write((uint)glyphs.Length);
        bw.Write(headerLength);
        var header = new byte[headerLength];
        header[0] = 0; // empty description
        header[1] = above;
        header[2] = below;
        header[3] = mode;
        bw.Write(header);
        foreach (var (code, data) in glyphs)
        {
            bw.Write(code);
            bw.Write((ushort)(data.Length + 1));
            bw.Write((byte)0);
            bw.Write(data);
        }
        bw.Flush();
        return ms.ToArray();
    }
}
