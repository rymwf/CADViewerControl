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
}
