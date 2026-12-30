// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.IO;
using CadViewer3D;
using CadViewer3D.Load;
using CadViewer3D.Mathematics;
using CadViewer3D.Scene;
using Xunit;

namespace CADViewerControl.Tests;

public sealed class LegacyDxfTests
{
    // R12 files can omit handles, subclass markers, block records and layouts.
    private static Scene Load(string body, int expectedCount)
    {
        var path = Path.Combine(Path.GetTempPath(), $"r12-{Guid.NewGuid():N}.dxf");
        try
        {
            File.WriteAllText(path, "0\nSECTION\n2\nHEADER\n9\n$ACADVER\n1\nAC1009\n0\nENDSEC\n" + body + "0\nEOF\n");
            var outcome = DXFLoader.Load(path);
            Assert.True(outcome.Result.Status == DxfLoadStatus.Success, outcome.Result.ErrorMessage);
            Assert.Empty(outcome.Result.Issues);
            Assert.Equal(expectedCount, outcome.Result.LoadedEntityCount);
            Assert.Equal(0, outcome.Result.SkippedEntityCount);
            Assert.Empty(outcome.Layouts!);
            return Assert.IsType<Scene>(outcome.Scene);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void HandlelessFaceAndLineKeepWcsCornersHiddenEdgeAndPickIdentity()
    {
        // 3DFACE groups 10..13 are WCS corners; flag 2 hides only edge 11 -> 12.
        using var scene = Load("0\nSECTION\n2\nENTITIES\n" +
            "0\n3DFACE\n8\n0\n10\n1\n20\n2\n30\n3\n11\n5\n21\n2\n31\n3\n" +
            "12\n5\n22\n6\n32\n3\n13\n1\n23\n6\n33\n3\n70\n2\n" +
            "0\nLINE\n8\n0\n10\n0\n20\n0\n11\n2\n21\n0\n0\nENDSEC\n", 2);

        Assert.Equal(2, scene.EntityMappings.Count);
        foreach (var entity in scene.Entities)
        {
            Assert.NotNull(entity.Handle);
            Assert.True(scene.TryGetSceneEntityId(entity.Handle, out var id));
            Assert.Equal(entity.Id, id);
        }
        var meshes = scene.Layers.SelectMany(l => l.Drawables).ToArray();
        var segment = Assert.Single(meshes, m => m.primitiveType == GeometryPrimitive.LineStrip);
        Assert.Equal(2u, segment.vertexCount);
        Assert.Equal(Vec3.Zero, scene.Vertices[segment.vertexOffset].Position);
        Assert.Equal(new Vec3(2, 0, 0), scene.Vertices[segment.vertexOffset + 1].Position);
        var edges = meshes
            .Where(m => m.primitiveType == GeometryPrimitive.Lines)
            .SelectMany(m => scene.Vertices.Skip(m.vertexOffset).Take((int)m.vertexCount))
            .Select(v => v.Position).Chunk(2).ToArray();
        var a = new Vec3(1, 2, 3);
        var b = new Vec3(5, 2, 3);
        var c = new Vec3(5, 6, 3);
        var d = new Vec3(1, 6, 3);
        Assert.Equal(3, edges.Length);
        foreach (var (start, end) in new[] { (a, b), (c, d), (d, a) })
            Assert.Contains(edges, edge => (edge[0] == start && edge[1] == end) || (edge[0] == end && edge[1] == start));

        Assert.True(scene.TryPickEntity(new Vec3(1, 0, 10), -Vec3.UnitZ, _ => 0.01f, out var picked));
        Assert.Equal(1, picked);
        Assert.True(scene.RemoveLayer(scene.GetLayer("0")));
        Assert.Empty(scene.EntityMappings);
        Assert.Equal(0, scene.RegisterSceneEntity(null));
    }

    [Fact]
    public void DegenerateFaceKeepsExistingFillAndItsOwnBoundary()
    {
        // The second face collapses to a segment. Its triangle has zero cross product,
        // but the two distinct WCS corners still define a visible edge.
        using var scene = Load("0\nSECTION\n2\nENTITIES\n" +
            "0\n3DFACE\n8\n0\n62\n1\n10\n0\n20\n0\n30\n0\n11\n3\n21\n0\n31\n0\n" +
            "12\n0\n22\n3\n32\n0\n13\n0\n23\n3\n33\n0\n" +
            "0\n3DFACE\n8\n0\n62\n3\n10\n5\n20\n0\n30\n0\n11\n7\n21\n0\n31\n0\n" +
            "12\n7\n22\n0\n32\n0\n13\n5\n23\n0\n33\n0\n0\nENDSEC\n", 2);
        var meshes = scene.GetLayer("0").Drawables;
        var fill = Assert.Single(meshes, m => m.primitiveType == GeometryPrimitive.Triangles);
        Assert.Equal(3u, fill.vertexCount);
        Assert.Equal(0xFF0000FFu, scene.InstanceAttributes[(int)fill.firstInstance].Color);
        Assert.Equal(0, Assert.Single(fill.EntityRanges).Entity.Id);
        var edge = Assert.Single(meshes, m => m.EntityRanges.Any(r => r.Entity.Id == 1));
        Assert.Equal(GeometryPrimitive.Lines, edge.primitiveType);
        Assert.Equal(0xFF00FF00u, scene.InstanceAttributes[(int)edge.firstInstance].Color);
        Assert.Equal(new Vec3(5, 0, 0), edge.AABB.Min);
        Assert.Equal(new Vec3(7, 0, 0), edge.AABB.Max);
    }

    [Fact]
    public void NestedLegacyInsertUsesBlockOffsetsAndByBlockColor()
    {
        // Two untranslated base points, unit scale, and insertion offsets (3,0) + (0,4).
        using var scene = Load("0\nSECTION\n2\nBLOCKS\n" +
            "0\nBLOCK\n8\n0\n2\nINNER\n70\n0\n10\n0\n20\n0\n30\n0\n" +
            "0\nLINE\n8\n0\n62\n0\n10\n0\n20\n0\n11\n2\n21\n0\n0\nENDBLK\n8\n0\n" +
            "0\nBLOCK\n8\n0\n2\nOUTER\n70\n0\n10\n0\n20\n0\n30\n0\n" +
            "0\nINSERT\n8\n0\n62\n0\n2\nINNER\n10\n3\n20\n0\n0\nENDBLK\n8\n0\n0\nENDSEC\n" +
            "0\nSECTION\n2\nENTITIES\n0\nINSERT\n8\n0\n62\n1\n2\nOUTER\n10\n0\n20\n4\n0\nENDSEC\n", 1);
        var line = Assert.Single(scene.Layers.SelectMany(l => l.Drawables));
        Assert.Equal(GeometryPrimitive.LineStrip, line.primitiveType);
        Assert.Equal(0xFF0000FFu, scene.InstanceAttributes[(int)line.firstInstance].Color);
        Assert.Equal(new Vec3(3, 4, 0), line.AABB.Min);
        Assert.Equal(new Vec3(5, 4, 0), line.AABB.Max);
    }

    [Theory]
    [InlineData("AC1009")]
    [InlineData("AC1012")]
    [InlineData("AC1014")]
    public void Group67PaperSpaceEntitiesWithoutOwnerRouteToFallbackLayout(string version)
    {
        var body =
            "0\nSECTION\n2\nHEADER\n9\n$ACADVER\n1\n" + version + "\n9\n$TILEMODE\n70\n0\n0\nENDSEC\n" +
            "0\nSECTION\n2\nENTITIES\n" +
            "0\nLINE\n8\n0\n10\n0\n20\n0\n30\n0\n11\n10\n21\n0\n31\n0\n" +
            "0\nLINE\n8\n0\n67\n1\n10\n100\n20\n200\n30\n0\n11\n120\n21\n200\n31\n0\n" +
            "0\nENDSEC\n0\nEOF\n";

        using var stream = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(body));
        var outcome = DXFLoader.Load(stream, displayName: $"ps-{version}.dxf");
        try
        {
            Assert.True(outcome.Scene != null, $"Status={outcome.Result.Status}, Code={outcome.Result.ErrorCode}, Error={outcome.Result.ErrorMessage}");
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            // Only model-space line is counted in LoadedEntityCount; paper-space line must NOT pollute model space.
            Assert.Equal(1, outcome.Result.LoadedEntityCount);
            Assert.Equal(0, outcome.Result.SkippedEntityCount);
            Assert.InRange(outcome.Scene!.AABB.Max.X, 9.9f, 10.1f);

            var layout = Assert.Single(outcome.Layouts!);
            Assert.Equal("Layout1", layout.Name);
            Assert.True(layout.IsInitiallyActive);
            Assert.InRange(layout.PaperScene.AABB.Min.X, 99.9f, 100.1f);
            Assert.InRange(layout.PaperScene.AABB.Max.X, 119.9f, 120.1f);
        }
        finally
        {
            DisposeOutcome(outcome);
        }
    }

    [Fact]
    public void Group67FallbackLayoutRespectsTileModeOne()
    {
        var body =
            "0\nSECTION\n2\nHEADER\n9\n$ACADVER\n1\nAC1014\n9\n$TILEMODE\n70\n1\n0\nENDSEC\n" +
            "0\nSECTION\n2\nENTITIES\n" +
            "0\nLINE\n8\n0\n10\n0\n20\n0\n11\n5\n21\n0\n" +
            "0\nLINE\n8\n0\n67\n1\n10\n50\n20\n50\n11\n60\n21\n50\n" +
            "0\nENDSEC\n0\nEOF\n";

        using var stream = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(body));
        var outcome = DXFLoader.Load(stream, displayName: "tilemode1-ac1014.dxf");
        try
        {
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(1, outcome.Result.LoadedEntityCount);
            var layout = Assert.Single(outcome.Layouts!);
            Assert.False(layout.IsInitiallyActive);
        }
        finally
        {
            DisposeOutcome(outcome);
        }
    }

    [Theory]
    [InlineData("AC1012")]
    [InlineData("AC1014")]
    public void SubclasslessPolylinesAndDimensionsLoadCleanlyInR13AndR14(string version)
    {
        var body =
            "0\nSECTION\n2\nHEADER\n9\n$ACADVER\n1\n" + version + "\n0\nENDSEC\n" +
            "0\nSECTION\n2\nENTITIES\n" +
            // 2D POLYLINE (no 100 subclass marker, group 70 omitted => default 2D open)
            "0\nPOLYLINE\n8\n0\n66\n1\n10\n0\n20\n0\n30\n0\n" +
            "0\nVERTEX\n8\n0\n10\n0\n20\n0\n30\n0\n" +
            "0\nVERTEX\n8\n0\n10\n5\n20\n0\n30\n0\n" +
            "0\nSEQEND\n8\n0\n" +
            // 3D POLYLINE (flag 8)
            "0\nPOLYLINE\n8\n0\n66\n1\n10\n0\n20\n0\n30\n0\n70\n8\n" +
            "0\nVERTEX\n8\n0\n10\n0\n20\n1\n30\n0\n70\n32\n" +
            "0\nVERTEX\n8\n0\n10\n0\n20\n1\n30\n4\n70\n32\n" +
            "0\nSEQEND\n8\n0\n" +
            // PolyfaceMesh (flag 64) with 3 vertices (64+128=192) and 1 face record (128)
            "0\nPOLYLINE\n8\n0\n66\n1\n10\n0\n20\n0\n30\n0\n70\n64\n71\n3\n72\n1\n" +
            "0\nVERTEX\n8\n0\n10\n10\n20\n0\n30\n0\n70\n192\n" +
            "0\nVERTEX\n8\n0\n10\n12\n20\n0\n30\n0\n70\n192\n" +
            "0\nVERTEX\n8\n0\n10\n10\n20\n2\n30\n0\n70\n192\n" +
            "0\nVERTEX\n8\n0\n10\n0\n20\n0\n30\n0\n70\n128\n71\n1\n72\n2\n73\n3\n" +
            "0\nSEQEND\n8\n0\n" +
            // Dimension (Aligned = 1, no 100 subclass marker, no anonymous block => text fallback OK)
            "0\nDIMENSION\n8\n0\n10\n0\n20\n5\n30\n0\n11\n5\n21\n5\n31\n0\n70\n1\n1\n10\n13\n0\n23\n0\n33\n0\n14\n10\n24\n0\n34\n0\n" +
            "0\nENDSEC\n0\nEOF\n";

        using var stream = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(body));
        var outcome = DXFLoader.Load(stream, displayName: $"nosub-{version}.dxf");
        try
        {
            Assert.True(outcome.Scene != null, $"Status={outcome.Result.Status}, Code={outcome.Result.ErrorCode}, Error={outcome.Result.ErrorMessage}");
            Assert.True(outcome.Result.IsSuccess, outcome.Result.ErrorMessage);
            Assert.Equal(4, outcome.Result.LoadedEntityCount);
            Assert.Equal(0, outcome.Result.SkippedEntityCount);
            Assert.Contains(outcome.Scene!.Entities, e => e.EntityType == "Polyline2D");
            Assert.Contains(outcome.Scene.Entities, e => e.EntityType == "Polyline3D");
            Assert.Contains(outcome.Scene.Entities, e => e.EntityType == "PolyfaceMesh");
            Assert.Contains(outcome.Scene.Entities, e => e.EntityType == "DimensionAligned");
        }
        finally
        {
            DisposeOutcome(outcome);
        }
    }

    [Theory]
    [InlineData("AC1009")]
    [InlineData("AC1012")]
    [InlineData("AC1014")]
    public void LegacyMviewViewportEmitsStyleDegradedAndPreservesPaperBorder(string version)
    {
        var body =
            "0\nSECTION\n2\nHEADER\n9\n$ACADVER\n1\n" + version + "\n9\n$TILEMODE\n70\n0\n0\nENDSEC\n" +
            "0\nSECTION\n2\nENTITIES\n" +
            "0\nLINE\n8\n0\n10\n0\n20\n0\n11\n5\n21\n0\n" +
            // Legacy paper viewport (id 1) + active model viewport (id 2) with zero view height / direction (MVIEW XDATA).
            "0\nVIEWPORT\n8\n0\n67\n1\n10\n50\n20\n50\n30\n0\n40\n200\n41\n150\n68\n1\n69\n1\n" +
            "0\nVIEWPORT\n8\n0\n67\n1\n10\n50\n20\n50\n30\n0\n40\n100\n41\n80\n68\n2\n69\n2\n1001\nACAD\n1000\nMVIEW\n" +
            "0\nENDSEC\n0\nEOF\n";

        using var stream = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(body));
        var outcome = DXFLoader.Load(stream, displayName: $"mview-{version}.dxf");
        try
        {
            Assert.True(outcome.Scene != null, $"Status={outcome.Result.Status}, Code={outcome.Result.ErrorCode}, Error={outcome.Result.ErrorMessage}");
            Assert.Equal(DxfLoadStatus.PartialSuccess, outcome.Result.Status);
            Assert.Contains(outcome.Result.Issues, i =>
                i.EntityType == "VIEWPORT" &&
                i.Kind == DxfLoadIssueKind.StyleDegraded &&
                i.Message.Contains("MVIEW XDATA", StringComparison.OrdinalIgnoreCase));

            var layout = Assert.Single(outcome.Layouts!);
            Assert.Empty(layout.Viewports);
            Assert.True(layout.ViewportBorderScene.AABB.IsValid);
            Assert.Equal(100f, layout.ViewportBorderScene.AABB.Size().X, 2);
            Assert.Equal(80f, layout.ViewportBorderScene.AABB.Size().Y, 2);
        }
        finally
        {
            DisposeOutcome(outcome);
        }
    }

    [Theory]
    [InlineData(ACadSharp.ACadVersion.AC1012, false)]
    [InlineData(ACadSharp.ACadVersion.AC1014, false)]
    [InlineData(ACadSharp.ACadVersion.AC1014, true)]
    public void ACadSharpWrittenR13AndR14DrawingsLoadAcrossFormats(ACadSharp.ACadVersion version, bool binary)
    {
        var doc = new ACadSharp.CadDocument(version);
        doc.Entities.Add(new ACadSharp.Entities.Line(new CSMath.XYZ(0, 0, 0), new CSMath.XYZ(12, 5, 0)));
        if (version >= ACadSharp.ACadVersion.AC1014)
        {
            var lw = new ACadSharp.Entities.LwPolyline { IsClosed = true };
            lw.Vertices.Add(new ACadSharp.Entities.LwPolyline.Vertex(new CSMath.XY(0, 0)));
            lw.Vertices.Add(new ACadSharp.Entities.LwPolyline.Vertex(new CSMath.XY(4, 0)));
            lw.Vertices.Add(new ACadSharp.Entities.LwPolyline.Vertex(new CSMath.XY(4, 3)));
            doc.Entities.Add(lw);
        }

        byte[] bytes;
        using (var writerStream = new MemoryStream())
        {
            ACadSharp.IO.DxfWriter.Write(writerStream, doc, binary: binary);
            bytes = writerStream.ToArray();
        }
        using var stream = new MemoryStream(bytes);
        var outcome = DXFLoader.Load(stream, displayName: $"{version}-{(binary ? "bin" : "asc")}.dxf");
        try
        {
            Assert.True(outcome.Scene != null, $"Status={outcome.Result.Status}, Code={outcome.Result.ErrorCode}, Error={outcome.Result.ErrorMessage}");
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(version >= ACadSharp.ACadVersion.AC1014 ? 2 : 1, outcome.Result.LoadedEntityCount);
            Assert.Equal(0, outcome.Result.SkippedEntityCount);
        }
        finally
        {
            DisposeOutcome(outcome);
        }
    }

    private static void DisposeOutcome(DxfLoadOutcome outcome)
    {
        outcome.Scene?.Dispose();
        foreach (var layout in outcome.Layouts ?? [])
        {
            layout.PaperScene.Dispose();
            layout.PaperSheetScene?.Dispose();
            layout.ViewportBorderScene.Dispose();
        }
    }
}
