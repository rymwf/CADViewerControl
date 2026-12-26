// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.IO;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using ACadSharp.XData;
using CadViewer3D;
using CadViewer3D.Load;
using CadViewer3D.Mathematics;
using CadViewer3D.Render;
using CadViewer3D.Scene;
using CSMath;
using Xunit;

namespace CADViewerControl.Tests;

public sealed class MTextAndFontCatalogRegressionTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("CADViewer_MTextFont_");
    private int nextId;

    [Fact]
    public void MTextAbsoluteHeightAndWidthOverrideBaseStyleInsteadOfMultiplying()
    {
        var path = Save(document =>
        {
            var style = new TextStyle("NarrowBase") { Filename = "simplex.shx", Width = 0.5 };
            document.TextStyles.Add(style);
            document.Entities.Add(MakeMText(@"{\H5;H}", new XYZ(0, 0, 0), 10, style));
            document.Entities.Add(MakeMText(@"{\H2x;H}", new XYZ(40, 0, 0), 10, style));
            document.Entities.Add(MakeMText(@"{\W1.0;H}", new XYZ(80, 0, 0), 10, style));
            document.Entities.Add(MakeMText(@"{\W0.5;H}", new XYZ(120, 0, 0), 10, style));
        });

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        var entities = scene.Entities.Where(e => e.EntityType == "MText").ToArray();
        Assert.Equal(4, entities.Length);

        var absHeight = Bounds(GetEntityPoints(scene, entities[0]));
        var relHeight = Bounds(GetEntityPoints(scene, entities[1]));
        var absWidth1 = Bounds(GetEntityPoints(scene, entities[2]));
        var absWidthHalf = Bounds(GetEntityPoints(scene, entities[3]));

        // \H5; on H=10 must render height ~5 (NOT 50); \H2x; must render height ~20.
        Assert.InRange(absHeight.Height, 4.0f, 6.0f);
        Assert.InRange(relHeight.Height, 18.0f, 22.0f);
        // \W1.0; must be ~2x wider than \W0.5; on a Style.Width=0.5 base style.
        Assert.InRange(absWidth1.Width / absWidthHalf.Width, 1.85f, 2.15f);
    }

    [Fact]
    public void RichMTextHonorsAttachmentHorizontalAlignmentWithAndWithoutRectangleWidth()
    {
        var path = Save(document =>
        {
            var style = new TextStyle("AlignStyle") { Filename = "simplex.shx" };
            document.TextStyles.Add(style);
            document.Entities.Add(MakeMText(@"{\C1;CENTER}", new XYZ(0, 0, 0), 10, style, AttachmentPointType.MiddleCenter, 0));
            document.Entities.Add(MakeMText(@"{\C1;CENTER}", new XYZ(0, 30, 0), 10, style, AttachmentPointType.MiddleCenter, 100));
            document.Entities.Add(MakeMText(@"{\C1;RIGHT}", new XYZ(0, 60, 0), 10, style, AttachmentPointType.TopRight, 0));
        });

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        var entities = scene.Entities.Where(e => e.EntityType == "MText").ToArray();
        Assert.Equal(3, entities.Length);

        var centerZeroWidth = Bounds(GetEntityPoints(scene, entities[0]));
        var centerFixedWidth = Bounds(GetEntityPoints(scene, entities[1]));
        var rightZeroWidth = Bounds(GetEntityPoints(scene, entities[2]));

        Assert.InRange((centerZeroWidth.MinX + centerZeroWidth.MaxX) * 0.5f, -2f, 2f);
        Assert.InRange((centerFixedWidth.MinX + centerFixedWidth.MaxX) * 0.5f, -2f, 2f);
        Assert.InRange(rightZeroWidth.MaxX, -1f, 1f);
        Assert.True(rightZeroWidth.MinX < -10f);
    }

    [Fact]
    public void MTextWithTiltedNormalUsesWcsAlignmentDirectionInOcsPlane()
    {
        var path = Save(document =>
        {
            var style = new TextStyle("TiltedStyle") { Filename = "simplex.shx" };
            document.TextStyles.Add(style);
            // Normal = (0, 1, 0), X-direction = (0, 0, 1) -> text runs along WCS +Z, upright inside Y=0 plane.
            var mtext = MakeMText("ABCD", XYZ.Zero, 10, style);
            mtext.Normal = new XYZ(0, 1, 0);
            mtext.AlignmentPoint = new XYZ(0, 0, 1);
            document.Entities.Add(mtext);
        });

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        var entity = Assert.Single(scene.Entities, e => e.EntityType == "MText");
        var pts = GetEntityPoints(scene, entity);
        Assert.NotEmpty(pts);
        Assert.All(pts, p => Assert.InRange(Math.Abs(p.Y), 0f, 1e-2f));
        var zSpan = pts.Max(p => p.Z) - pts.Min(p => p.Z);
        var xSpan = pts.Max(p => p.X) - pts.Min(p => p.X);
        Assert.True(zSpan > xSpan * 1.5f, $"Expected text to advance along +Z (zSpan={zSpan}, xSpan={xSpan}).");
    }

    [Fact]
    public void MTextBackgroundMaskEmitsWipeoutBehindTextAndOptionalFrame()
    {
        var path = Save(document =>
        {
            var style = new TextStyle("MaskStyle") { Filename = "simplex.shx" };
            document.TextStyles.Add(style);
            var filled = MakeMText("MASK", new XYZ(10, 20, 0), 10, style, AttachmentPointType.TopLeft, 50);
            filled.BackgroundFillFlags = BackgroundFillFlags.UseBackgroundFillColor | BackgroundFillFlags.TextFrame;
            filled.BackgroundColor = new Color(1);
            filled.BackgroundScale = 1.5;
            document.Entities.Add(filled);

            var windowMask = MakeMText("WIN", new XYZ(100, 20, 0), 10, style, AttachmentPointType.TopLeft, 40);
            windowMask.BackgroundFillFlags = BackgroundFillFlags.UseDrawingWindowColor;
            windowMask.BackgroundScale = 1.5;
            document.Entities.Add(windowMask);
        });

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        var entities = scene.Entities.Where(e => e.EntityType == "MText").ToArray();
        Assert.Equal(2, entities.Length);

        var layerDrawables = scene.Layers.SelectMany(l => l.Drawables).ToList();
        var maskWipeoutIndex = layerDrawables.FindIndex(m =>
            m.RenderState.Role == GeometryRenderRole.AnnotationFill &&
            m.EntityRanges.Any(r => r.Entity.Id == entities[0].Id));
        var maskTextIndex = layerDrawables.FindIndex(m =>
            m.RenderState.Role == GeometryRenderRole.AnnotationLine &&
            m.EntityRanges.Any(r => r.Entity.Id == entities[0].Id));
        Assert.True(maskWipeoutIndex >= 0, "Expected an AnnotationFill background mask mesh for the custom-color MTEXT.");
        Assert.True(maskTextIndex > maskWipeoutIndex, "Background mask must be emitted before text geometry.");

        var maskMesh = layerDrawables[maskWipeoutIndex];
        var maskPts = Enumerable.Range(maskMesh.vertexOffset, (int)maskMesh.vertexCount)
            .Select(i => scene.Vertices[i].Position)
            .ToArray();
        var maskBounds = Bounds(maskPts);
        // Margin = (1.5 - 1.0) * 10 = 5.0 around [10, 60] x [10, 20] -> X=[5, 65], Y max = 25.
        Assert.InRange(maskBounds.MinX, 4.5f, 5.5f);
        Assert.InRange(maskBounds.MaxX, 64.5f, 65.5f);
        Assert.InRange(maskBounds.MaxY, 24.5f, 25.5f);

        var expectedRed = Common.PackUnorm4x8(255, 0, 0, 255);
        Assert.Equal(expectedRed, scene.InstanceAttributes[(int)maskMesh.firstInstance].Color);

        var winWipeout = Assert.Single(layerDrawables, m =>
            m.RenderState.Role == GeometryRenderRole.Wipeout &&
            m.EntityRanges.Any(r => r.Entity.Id == entities[1].Id));
        Assert.Equal(ViewportBackground.DefaultPackedColor, scene.InstanceAttributes[(int)winWipeout.firstInstance].Color);
    }

    [Fact]
    public void PlainMTextWrapUsesStyleWidthAndNonBreakingSpace()
    {
        var path = Save(document =>
        {
            var narrow = new TextStyle("W1") { Filename = "simplex.shx", Width = 1.0 };
            var wide = new TextStyle("W2") { Filename = "simplex.shx", Width = 2.0 };
            document.TextStyles.Add(narrow);
            document.TextStyles.Add(wide);
            document.Entities.Add(MakeMText("AAA BBB CCC", new XYZ(0, 0, 0), 10, narrow, AttachmentPointType.TopLeft, 80));
            document.Entities.Add(MakeMText("AAA BBB CCC", new XYZ(0, 50, 0), 10, wide, AttachmentPointType.TopLeft, 80));
            document.Entities.Add(MakeMText(@"A\~B C", new XYZ(0, 120, 0), 10, narrow, AttachmentPointType.TopLeft, 30));
        });

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        var entities = scene.Entities.Where(e => e.EntityType == "MText").ToArray();
        Assert.Equal(3, entities.Length);

        var narrowBounds = Bounds(GetEntityPoints(scene, entities[0]));
        var wideBounds = Bounds(GetEntityPoints(scene, entities[1]));
        Assert.True(wideBounds.Height > narrowBounds.Height + 10f,
            $"Style.Width=2.0 should wrap into more lines than Style.Width=1.0 (wideH={wideBounds.Height}, narrowH={narrowBounds.Height}).");

        var nbspPts = GetEntityPoints(scene, entities[2]);
        // Line 1 is "A\u00A0B" (kept together), line 2 is "C" -> 2 lines total (~26.7 tall, not 3 lines ~43.3).
        Assert.InRange(Bounds(nbspPts).Height, 20f, 35f);
    }

    [Fact]
    public void RichMTextHandlesCaretEscapesOutOfRangeTrueColorAndTabOrJustifiedUnderline()
    {
        var path = Save(document =>
        {
            var style = new TextStyle("EdgeStyle") { Filename = "simplex.shx" };
            document.TextStyles.Add(style);
            document.Entities.Add(MakeMText(@"{\C1;First^JSecond}", new XYZ(0, 0, 0), 10, style));
            document.Entities.Add(MakeMText(@"{\c16777216;SAFE}", new XYZ(0, 50, 0), 10, style));
            document.Entities.Add(MakeMText(@"\pxt10;{\LAA^IBB\l}", new XYZ(0, 100, 0), 10, style, AttachmentPointType.TopLeft, 200));
            document.Entities.Add(MakeMText(@"\pxqj;{\LAA BB CC DD EE\l}", new XYZ(0, 150, 0), 10, style, AttachmentPointType.TopLeft, 65));
        });

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.NotEqual(DxfLoadStatus.Failed, outcome.Result.Status);

        var entities = scene.Entities.Where(e => e.EntityType == "MText").ToArray();
        Assert.Equal(4, entities.Length);

        var caretBounds = Bounds(GetEntityPoints(scene, entities[0]));
        Assert.True(caretBounds.Height > 20f, "Rich MTEXT ^J should start a second line.");

        var safePts = GetEntityPoints(scene, entities[1]);
        Assert.NotEmpty(safePts);

        // Underlined tab line sits near y = 100 - ascent - 2.5 and spans across tab stop x = 100.
        var tabPts = GetEntityPoints(scene, entities[2]);
        var tabUnderlineY = tabPts.Min(p => p.Y);
        var tabUnderlinePts = tabPts.Where(p => Math.Abs(p.Y - tabUnderlineY) < 0.2f).ToArray();
        Assert.True(tabUnderlinePts.Max(p => p.X) > 95f,
            $"Underlined tab should span past tab stop (maxX={tabUnderlinePts.Max(p => p.X)}).");

        // Justified first wrapped line underline spans close to RectangleWidth (65).
        var justPts = GetEntityPoints(scene, entities[3]);
        var topLineUnderlineXMax = justPts.Where(p => p.Y > 130f).Max(p => p.X);
        Assert.True(topLineUnderlineXMax > 58f,
            $"Justified underline should reach right edge (maxX={topLineUnderlineXMax}).");
    }

    [Fact]
    public void FontCatalogReportsMissingExplicitAndInlineTrueTypeFamiliesAndIsThreadSafe()
    {
        var path = Save(document =>
        {
            var xdataStyle = new TextStyle("XDataMissingTtf");
            if (!document.AppIds.TryGetValue("ACAD", out var acadApp))
            {
                acadApp = new AppId("ACAD");
                document.AppIds.Add(acadApp);
            }
            xdataStyle.ExtendedData.Add(acadApp,
            [
                new ExtendedDataString("CADViewer_NoSuchFamily_XData"),
                new ExtendedDataInteger32(0)
            ]);
            document.TextStyles.Add(xdataStyle);

            document.Entities.Add(new TextEntity { Value = "X", Height = 10, Style = xdataStyle });
            document.Entities.Add(MakeMText(@"{\fCADViewer_NoSuchFamily_Inline;Y}", new XYZ(0, 20, 0), 10));
        });

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.Contains(outcome.Result.Issues, i =>
            i.Kind == DxfLoadIssueKind.MissingExternalResource &&
            i.Message.Contains("CADViewer_NoSuchFamily_XData"));
        Assert.Contains(outcome.Result.Issues, i =>
            i.Kind == DxfLoadIssueKind.MissingExternalResource &&
            i.Message.Contains("CADViewer_NoSuchFamily_Inline"));

        // Verify thread-safe ReportOnce and clean disposal.
        var issues = new List<DxfLoadIssue>();
        using (var catalog = new FontCatalog(directory.FullName, FontOptions.Default, issues))
        {
            Parallel.For(0, 32, i =>
            {
                _ = catalog.ResolveInlineFontName($"CADViewer_ParallelMissing_{i % 4}");
                _ = catalog.FindOutlineFamily("Arial");
            });
        }
        Assert.Equal(4, issues.Count(i => i.Message.Contains("CADViewer_ParallelMissing_")));

        // FontLoader works cleanly with catalog: null (temporary FontFamily disposed safely).
        Assert.True(FontLoader.MeasureAdvanceWidth("ABC", "Arial", "FangSong", 10f) > 0f);
    }

    private static MText MakeMText(
        string value,
        XYZ insertPoint,
        double height,
        TextStyle? style = null,
        AttachmentPointType attachmentPoint = AttachmentPointType.TopLeft,
        double rectangleWidth = 0)
    {
        var mtext = new MText
        {
            Value = value,
            InsertPoint = insertPoint,
            Height = height,
            AttachmentPoint = attachmentPoint,
            RectangleWidth = rectangleWidth
        };
        if (style != null)
            mtext.Style = style;
        return mtext;
    }

    private string Save(Action<CadDocument> build)
    {
        var document = new CadDocument();
        build(document);
        var path = Path.Combine(directory.FullName, $"mtext-{++nextId}.dxf");
        using var writer = new DxfWriter(path, document);
        writer.Write();
        return path;
    }

    private static Vec3[] GetEntityPoints(Scene scene, SceneEntity entity) =>
        scene.Layers
            .SelectMany(layer => layer.Drawables)
            .SelectMany(mesh => mesh.EntityRanges
                .Where(range => range.Entity.Id == entity.Id)
                .SelectMany(range => Enumerable.Range((int)(mesh.vertexOffset + range.FirstVertex), (int)range.VertexCount)
                    .Select(index => scene.Vertices[index].Position)))
            .ToArray();

    private static (float MinX, float MaxX, float MinY, float MaxY, float Width, float Height) Bounds(Vec3[] points)
    {
        Assert.NotEmpty(points);
        var minX = points.Min(p => p.X);
        var maxX = points.Max(p => p.X);
        var minY = points.Min(p => p.Y);
        var maxY = points.Max(p => p.Y);
        return (minX, maxX, minY, maxY, maxX - minX, maxY - minY);
    }

    public void Dispose() => directory.Delete(recursive: true);
}
