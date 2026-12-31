// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.IO;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CadViewer3D;
using CadViewer3D.Load;
using CadViewer3D.Scene;
using CSMath;
using Xunit;

namespace CADViewerControl.Tests;

public sealed class EntityConversionDiagnosticRegressionTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("CADViewer_DiagReg_");
    private int nextId;

    [Fact]
    public void SupportedEntitiesWithoutGeometryDoNotEmitUnsupportedEntityIssues()
    {
        var path = Save(doc =>
        {
            // Visible anchor so the drawing has valid extents.
            doc.Entities.Add(new Line { StartPoint = XYZ.Zero, EndPoint = new XYZ(10, 0, 0) });

            // 1. Empty & whitespace-only TEXT (top-level).
            doc.Entities.Add(new TextEntity { Value = "", Height = 2.5, InsertPoint = new XYZ(0, 5, 0) });
            doc.Entities.Add(new TextEntity { Value = "   ", Height = 2.5, InsertPoint = new XYZ(0, 10, 0) });

            // 2. Empty & whitespace-only TEXT inside a BLOCK referenced by INSERT.
            var emptyTextBlock = new BlockRecord("BLK_EMPTY_TEXT");
            emptyTextBlock.Entities.Add(new TextEntity { Value = " ", Height = 2.5 });
            doc.BlockRecords.Add(emptyTextBlock);
            doc.Entities.Add(new Insert(emptyTextBlock) { InsertPoint = new XYZ(20, 0, 0) });

            // 3. Empty ATTRIB attached to an INSERT.
            var attrBlock = new BlockRecord("BLK_WITH_ATTR");
            attrBlock.Entities.Add(new AttributeDefinition { Tag = "NAME", Value = "", Height = 2.5 });
            doc.BlockRecords.Add(attrBlock);
            var attrInsert = new Insert(attrBlock) { InsertPoint = new XYZ(30, 0, 0) };
            attrInsert.Attributes.Add(new AttributeEntity { Tag = "NAME", Value = "", Height = 2.5 });
            doc.Entities.Add(attrInsert);

            // 4. Whitespace / format-only MTEXT.
            doc.Entities.Add(new MText { Value = @"{\W1; }", Height = 2.5, InsertPoint = new XYZ(40, 0, 0) });
            doc.Entities.Add(new MText { Value = "   ", Height = 2.5, InsertPoint = new XYZ(45, 0, 0) });

            // 5. Non-XRef INSERT referencing an empty BLOCK (0 entities).
            var emptyBlock = new BlockRecord("BLK_EMPTY");
            doc.BlockRecords.Add(emptyBlock);
            doc.Entities.Add(new Insert(emptyBlock) { InsertPoint = new XYZ(50, 0, 0) });

            // 6. HATCH with 0 boundary paths and degenerate 1-edge boundary path (<3 points).
            doc.Entities.Add(new Hatch { IsSolid = true });
            var degenerateHatch = new Hatch { IsSolid = true };
            var singleEdgePath = new Hatch.BoundaryPath();
            singleEdgePath.Edges.Add(new Hatch.BoundaryPath.Line { Start = new XY(0, 0), End = new XY(10, 0) });
            degenerateHatch.Paths.Add(singleEdgePath);
            doc.Entities.Add(degenerateHatch);

            // 7. LWPOLYLINE with 2 coincident vertices and ConstantWidth = 40.
            var degenerateWidePolyline = new LwPolyline { ConstantWidth = 40.0 };
            degenerateWidePolyline.Vertices.Add(new LwPolyline.Vertex(new XY(100, 100)));
            degenerateWidePolyline.Vertices.Add(new LwPolyline.Vertex(new XY(100, 100)));
            doc.Entities.Add(degenerateWidePolyline);

            // 8. PolyfaceMesh with vertices and 0 face records.
            var polyface = new ACadSharp.Entities.PolyfaceMesh();
            polyface.Vertices.Add(new VertexFaceMesh(new XYZ(0, 0, 0)));
            polyface.Vertices.Add(new VertexFaceMesh(new XYZ(1, 0, 0)));
            polyface.Vertices.Add(new VertexFaceMesh(new XYZ(1, 1, 0)));
            doc.Entities.Add(polyface);
        });

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);

        Assert.DoesNotContain(outcome.Result.Issues, i => i.Kind == DxfLoadIssueKind.UnsupportedEntity);
        Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
        Assert.Equal(1, outcome.Result.LoadedEntityCount);
        Assert.Equal(11, outcome.Result.SkippedEntityCount);
    }

    [Fact]
    public void TrulyUnsupportedEntitiesStillEmitUnsupportedEntityWithPerInsertHandles()
    {
        var path = Save(doc =>
        {
            doc.Entities.Add(new Line { StartPoint = XYZ.Zero, EndPoint = new XYZ(10, 0, 0) });
            doc.Entities.Add(new Ole2Frame { BinaryData = [] });

            var block = new BlockRecord("BLK_UNSUPPORTED");
            block.Entities.Add(new Ole2Frame { BinaryData = [] });
            doc.BlockRecords.Add(block);
            doc.Entities.Add(new Insert(block) { InsertPoint = new XYZ(20, 0, 0) });
            doc.Entities.Add(new Insert(block) { InsertPoint = new XYZ(40, 0, 0) });
        });

        var dxf = DxfReader.Read(path);
        var topOle = Assert.Single(dxf.Entities.OfType<Ole2Frame>());
        var inserts = dxf.Entities.OfType<Insert>().OrderBy(i => i.InsertPoint.X).ToArray();
        Assert.Equal(2, inserts.Length);

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);

        var unsupported = outcome.Result.Issues
            .Where(i => i.Kind == DxfLoadIssueKind.UnsupportedEntity)
            .ToArray();
        Assert.Equal(3, unsupported.Length);
        Assert.All(unsupported, issue =>
        {
            Assert.Equal("Entity type is not supported.", issue.Message);
            Assert.Equal("OLE2FRAME", issue.EntityType);
        });
        Assert.Contains(unsupported, i => i.EntityHandle == topOle.Handle.ToString("X"));
        Assert.Contains(unsupported, i => i.EntityHandle == inserts[0].Handle.ToString("X"));
        Assert.Contains(unsupported, i => i.EntityHandle == inserts[1].Handle.ToString("X"));
    }

    [Fact]
    public void ZeroRadiusCircleStillEmitsConversionFailed()
    {
        var path = Save(doc =>
        {
            doc.Entities.Add(new Circle { Center = XYZ.Zero, Radius = 12.345 });
        });
        // ACadSharp validates Radius > 0 on the setter; write 0.0 directly into the DXF payload
        // to mimic invalid source drawings.
        var dxfText = File.ReadAllText(path);
        var updated = dxfText.Replace("12.345", "0.0", StringComparison.Ordinal);
        Assert.NotEqual(dxfText, updated);
        File.WriteAllText(path, updated);

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);

        var issue = Assert.Single(outcome.Result.Issues);
        Assert.Equal(DxfLoadIssueKind.ConversionFailed, issue.Kind);
        Assert.Equal("CIRCLE", issue.EntityType);
        Assert.Contains("greater than zero", issue.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, outcome.Result.LoadedEntityCount);
        Assert.Equal(1, outcome.Result.SkippedEntityCount);
    }

    [Fact]
    public void MTextEscapedBracesDoNotEmitApproximationStyleDegraded()
    {
        var path = Save(doc =>
        {
            doc.Entities.Add(new MText
            {
                Value = @"\A1;{\W0.6;max\{600、PEC柱Hc或PEC墙端柱he\}}",
                Height = 3.0,
                InsertPoint = XYZ.Zero
            });
        });

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);

        Assert.Equal(1, outcome.Result.LoadedEntityCount);
        Assert.Equal(0, outcome.Result.SkippedEntityCount);
        Assert.DoesNotContain(
            outcome.Result.Issues,
            i => i.Kind == DxfLoadIssueKind.StyleDegraded &&
                 i.Message.Contains("inline formatting is approximated", StringComparison.OrdinalIgnoreCase));
        Assert.NotEmpty(scene.Vertices);
    }

    [Fact]
    public void InlineUppercaseFPrefersShxFallbackAndDeduplicatesWithStyle()
    {
        var path = Save(doc =>
        {
            var style = new TextStyle("SharedMissingShx")
            {
                Filename = "missing_eng_shx.shx",
                BigFontFilename = "missing_chn_shx.shx"
            };
            doc.TextStyles.Add(style);
            doc.Entities.Add(new TextEntity { Value = "A柱", Height = 3.0, Style = style });
            doc.Entities.Add(new MText
            {
                Value = @"{\Fmissing_eng_shx,missing_chn_shx|c134;A柱}",
                Height = 3.0,
                InsertPoint = new XYZ(0, 10, 0),
                Style = style
            });
            doc.Entities.Add(new MText
            {
                Value = @"{\FArial;Title}",
                Height = 3.0,
                InsertPoint = new XYZ(0, 20, 0)
            });
            doc.Entities.Add(new MText
            {
                Value = @"{\fCADViewer_Missing_Lowercase_Family;Fallback}",
                Height = 3.0,
                InsertPoint = new XYZ(0, 30, 0)
            });
        });

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);

        var primaryShxIssue = Assert.Single(
            outcome.Result.Issues,
            i => i.Kind == DxfLoadIssueKind.MissingExternalResource &&
                 i.Message.Contains("missing_eng_shx.shx", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(BundledStrokeFonts.Latin, primaryShxIssue.Message, StringComparison.Ordinal);

        var bigFontShxIssue = Assert.Single(
            outcome.Result.Issues,
            i => i.Kind == DxfLoadIssueKind.StyleDegraded &&
                 i.Message.Contains("missing_chn_shx.shx", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(BundledStrokeFonts.Cjk, bigFontShxIssue.Message, StringComparison.Ordinal);

        Assert.DoesNotContain(
            outcome.Result.Issues,
            i => i.Message.Contains("Outline font 'missing_eng_shx'", StringComparison.OrdinalIgnoreCase) ||
                 i.Message.Contains("Outline font 'missing_chn_shx'", StringComparison.OrdinalIgnoreCase) ||
                 i.Message.Contains("Arial.shx", StringComparison.OrdinalIgnoreCase));

        Assert.Single(
            outcome.Result.Issues,
            i => i.Kind == DxfLoadIssueKind.MissingExternalResource &&
                 i.Message.Contains("Outline font 'CADViewer_Missing_Lowercase_Family' was not found", StringComparison.Ordinal));
    }

    private string Save(Action<CadDocument> build)
    {
        var document = new CadDocument();
        build(document);
        var path = Path.Combine(directory.FullName, $"diag-{Interlocked.Increment(ref nextId)}.dxf");
        using var writer = new DxfWriter(path, document, binary: false);
        writer.Write();
        return path;
    }

    public void Dispose()
    {
        if (directory.Exists)
            directory.Delete(recursive: true);
    }
}
