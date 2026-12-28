// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.IO;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using CadViewer3D;
using CadViewer3D.Load;
using CadViewer3D.Mathematics;
using CadViewer3D.Render.VisualStyles;
using CadViewer3D.Scene;
using CSMath;
using Xunit;

namespace CADViewerControl.Tests;

public sealed class Face3DRenderingTests
{
    [Fact]
    public void MaskedOutlineSurvivesMirroredNestedInsertAndFollowsPickingStyle()
    {
        var document = new CadDocument();
        var inner = new ACadSharp.Tables.BlockRecord("InnerFace");
        var outer = new ACadSharp.Tables.BlockRecord("OuterFace");
        inner.Entities.Add(new Face3D
        {
            FirstCorner = new XYZ(0, 0, 0), SecondCorner = new XYZ(4, 0, 0),
            ThirdCorner = new XYZ(4, 2, 0), FourthCorner = new XYZ(0, 2, 0),
            Color = Color.ByBlock, Flags = InvisibleEdgeFlags.Second
        });
        outer.Entities.Add(new Insert(inner) { XScale = -1, Color = Color.ByBlock });
        document.Entities.Add(new Insert(outer) { InsertPoint = new XYZ(10, 3, 0), Color = new Color(3) });
        var path = Path.Combine(Path.GetTempPath(), $"face-mirror-{Guid.NewGuid():N}.dxf");
        try
        {
            DxfWriter.Write(path, document);
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<Scene>(outcome.Scene);
            Assert.Empty(outcome.Result.Issues);
            var fill = Assert.Single(scene.Layers.SelectMany(l => l.Drawables), m => m.RenderState.IsFace3DFill);
            Assert.Equal(2u, fill.edgeIndexCount);
            Assert.Equal(0xFF00FF00u, scene.InstanceAttributes[(int)fill.firstInstance].Color);
            // x' = 10 - x, y' = 3 + y: edge 11 -> 12 has midpoint (6,4).
            var origin = new Vec3(6, 4, 10);
            Assert.False(scene.TryPickEntity(origin, -Vec3.UnitZ, _ => 0.01f, out _, allowSurfaceTrianglePick: false));
            var hidden = StyleRenderPlan.From(VisualStyleCatalog.Get(VisualStyle.Hidden)).MeshEdgesFilter;
            Assert.True(scene.TryPickEntity(origin, -Vec3.UnitZ, _ => 0.01f, out var picked,
                allowSurfaceTrianglePick: false, face3DEdges: hidden));
            Assert.Equal(Assert.Single(scene.Entities).Id, picked);
            Assert.False(scene.TryPickEntity(new Vec3(8, 4, 10), -Vec3.UnitZ, _ => 0.01f, out _,
                allowSurfaceTrianglePick: false, face3DEdges: hidden));
        }
        finally { File.Delete(path); }
    }

    public static TheoryData<int, int> BoundaryCases
    {
        get
        {
            var data = new TheoryData<int, int>();
            for (var shape = 0; shape < 6; shape++)
                for (var flags = 0; flags < 16; flags++)
                    data.Add(shape, flags);
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(BoundaryCases))]
    public void BoundaryKeepsTheFourSourceEdgeFlagsForRepeatedCorners(int shape, int flags)
    {
        // Autodesk 3DFACE groups 10..13 retain four WCS corners. Group 70 masks
        // the four consecutive source edges, including an edge with equal ends.
        var first = new XYZ(1, 2, 3);
        var second = new XYZ(11, 2, 5);
        var third = new XYZ(11, 12, 7);
        var fourth = new XYZ(1, 12, 5);
        var corners = shape switch
        {
            0 => new[] { first, second, third, fourth },
            1 => new[] { first, second, third, third },
            2 => new[] { first, second, third, first },
            3 => new[] { first, second, second, first },
            4 => new[] { first, first, second, second },
            _ => new[] { first, first, first, first }
        };
        var document = new CadDocument();
        document.Header.PointDisplayMode = 1;
        document.Entities.Add(new Face3D
        {
            FirstCorner = corners[0], SecondCorner = corners[1],
            ThirdCorner = corners[2], FourthCorner = corners[3],
            Flags = (InvisibleEdgeFlags)flags
        });
        var path = Path.Combine(Path.GetTempPath(), $"face-boundary-{Guid.NewGuid():N}.dxf");

        try
        {
            DxfWriter.Write(path, document);
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<Scene>(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(1, outcome.Result.LoadedEntityCount);
            Assert.Equal(0, outcome.Result.SkippedEntityCount);
            Assert.Empty(outcome.Result.Issues);

            var segments = new HashSet<(Vec3 Start, Vec3 End)>();
            var points = new HashSet<Vec3>();
            for (var edge = 0; edge < 4; edge++)
            {
                if ((flags & (1 << edge)) != 0)
                    continue;
                var start = Map(corners[edge]);
                var end = Map(corners[(edge + 1) % 4]);
                if (start == end)
                    points.Add(start);
                else if (!segments.Contains((end, start)))
                    segments.Add((start, end));
            }
            // A point already covered by a visible segment needs no extra draw.
            points.ExceptWith(segments.SelectMany(edge => new[] { edge.Start, edge.End }));
            if (shape == 5 && flags == 15)
            {
                // AutoCAD preserves an outline-only point for fully masked coincident corners.
                var masked = Assert.Single(scene.Layers.SelectMany(l => l.Drawables));
                Assert.Equal(GeometryRenderRole.Face3DMaskedPoint, masked.RenderState.Role);
                points.Add(Map(first));
            }

            var actualSegments = ReadPositions(scene, GeometryPrimitive.Lines).Chunk(2).ToArray();
            Assert.Equal(segments.Count, actualSegments.Length);
            Assert.All(segments, expected => Assert.Contains(actualSegments, actual =>
                actual[0] == expected.Start && actual[1] == expected.End ||
                actual[1] == expected.Start && actual[0] == expected.End));
            var actualPoints = ReadPositions(scene, GeometryPrimitive.Points);
            Assert.Equal(points.Count, actualPoints.Length);
            Assert.True(points.SetEquals(actualPoints));
            Assert.All(scene.Layers.SelectMany(layer => layer.Drawables)
                    .Where(mesh => mesh.primitiveType == GeometryPrimitive.Points),
                mesh => Assert.Equal(PointMarkerStyle.Native, mesh.RenderState.PointMarkerStyle));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ThreeDFaceFixturePreservesEightIsolatedBoundaryPoints()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "3dface.dxf");
        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
        Assert.Equal(71, outcome.Result.LoadedEntityCount);
        Assert.Equal(0, outcome.Result.SkippedEntityCount);
        Assert.Empty(outcome.Result.Issues);

        // Source groups 10..13 and 70 identify two visible collapsed edges per face.
        var expected = new Dictionary<string, Vec3[]>
        {
            ["361"] = [new(1929.846738695623f, 2094.380450068328f, 0),
                       new(1929.846738695623f, 1719.436845718917f, 0)],
            ["3E7"] = [new(4357.187167194719f, 1806.561617150974f, 0),
                       new(4013.32146367608f, 1806.561617150974f, 0)],
            ["3FD"] = [new(1441.8830315893f, 923.0644964802582f, 0),
                       new(1441.8830315893f, 595.7420610025775f, 0)],
            ["41F"] = [new(3478.672625466028f, 788.5933400557888f, 0),
                       new(3805.995060943708f, 788.5933400557888f, 0)]
        };
        foreach (var (handle, positions) in expected)
        {
            Assert.True(scene.TryGetSceneEntityId(handle, out _));
            var meshes = scene.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.EntityRanges.Any(range => range.Entity.Handle == handle)).ToArray();
            Assert.DoesNotContain(meshes, mesh => mesh.primitiveType == GeometryPrimitive.Lines);
            var pointMesh = Assert.Single(meshes, mesh => mesh.primitiveType == GeometryPrimitive.Points);
            Assert.Equal(PointMarkerStyle.Native, pointMesh.RenderState.PointMarkerStyle);
            Assert.Equal(2u, pointMesh.vertexCount);
            Assert.True(positions.ToHashSet().SetEquals(scene.Vertices.Skip(pointMesh.vertexOffset)
                .Take((int)pointMesh.vertexCount).Select(vertex => vertex.Position)));
        }
        Assert.Equal(8, ReadPositions(scene, GeometryPrimitive.Points).Length);

        foreach (var handle in new[] { "3C2", "3C3", "3CA", "3EE", "40B", "42D", "47F", "492", "4A3", "4A7" })
        {
            Assert.DoesNotContain(scene.Layers.SelectMany(layer => layer.Drawables), mesh =>
                mesh.EntityRanges.Any(range => range.Entity.Handle == handle) &&
                mesh.primitiveType is GeometryPrimitive.Points or GeometryPrimitive.Lines);
        }
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 1)]
    [InlineData(0, 2)]
    [InlineData(1, 0)]
    [InlineData(1, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    [InlineData(2, 2)]
    public void BoundaryPointsPreserveExplicitLayerAndNestedBlockStyles(int styleSource, int blockDepth)
    {
        var document = new CadDocument();
        document.Header.PointDisplayMode = 34;
        document.Header.PointDisplaySize = 50;
        var dashed = new DxfTestLineType("DASHED", [new(2), new(-1)]);
        document.LineTypes.Add(dashed);
        var layer = new ACadSharp.Tables.Layer("FaceStyle")
        {
            Color = new Color(20, 200, 40),
            LineWeight = LineWeightType.W50,
            LineType = dashed
        };
        document.Layers.Add(layer);
        Entity entity = new Face3D
        {
            FirstCorner = new XYZ(1, 2, 3), SecondCorner = new XYZ(11, 2, 5),
            ThirdCorner = new XYZ(11, 2, 5), FourthCorner = new XYZ(1, 2, 3),
            Flags = InvisibleEdgeFlags.First | InvisibleEdgeFlags.Third,
            Layer = blockDepth == 0 ? layer : document.Layers["0"],
            Color = styleSource switch { 0 => new Color(240, 50, 10), 1 => Color.ByLayer, _ => Color.ByBlock },
            LineWeight = styleSource switch { 0 => LineWeightType.W30, 1 => LineWeightType.ByLayer, _ => LineWeightType.ByBlock },
            LineType = styleSource switch
            {
                0 => dashed,
                1 => ACadSharp.Tables.LineType.ByLayer,
                _ => ACadSharp.Tables.LineType.ByBlock
            }
        };
        for (var depth = 0; depth < blockDepth; depth++)
        {
            var block = new ACadSharp.Tables.BlockRecord($"FaceLevel{depth}");
            block.Entities.Add(entity);
            var insert = new Insert(block)
            {
                InsertPoint = new XYZ(20, 30, 5),
                Color = Color.ByBlock,
                LineWeight = LineWeightType.ByBlock,
                LineType = ACadSharp.Tables.LineType.ByBlock
            };
            if (depth == blockDepth - 1)
            {
                insert.Layer = layer;
                insert.Color = new Color(60, 80, 220);
                insert.LineWeight = LineWeightType.W70;
                insert.LineType = dashed;
            }
            entity = insert;
        }
        document.Entities.Add(entity);
        var path = Path.Combine(Path.GetTempPath(), $"face-style-{Guid.NewGuid():N}.dxf");

        try
        {
            DxfWriter.Write(path, document);
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<Scene>(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Empty(outcome.Result.Issues);
            var drawables = scene.Layers.SelectMany(item => item.Drawables).ToArray();
            var mesh = Assert.Single(drawables, item => item.primitiveType == GeometryPrimitive.Points);
            var outline = Assert.Single(drawables, item => item.RenderState.Role == GeometryRenderRole.Face3DOutline);
            Assert.Equal(2, drawables.Length);
            Assert.Equal(2u, outline.vertexCount);
            Assert.Equal(GeometryPrimitive.LineStrip, outline.primitiveType);
            Assert.Equal(GeometryPrimitive.Points, mesh.primitiveType);
            Assert.Equal(PointMarkerStyle.Native, mesh.RenderState.PointMarkerStyle);
            Assert.Equal(CadViewer3D.Mathematics.LineType.Dashed,
                mesh.RenderState.ResolveLineType(scene.GetLayer("FaceStyle")!));
            var instance = scene.InstanceAttributes[(int)mesh.firstInstance];
            Assert.Equal(instance.Color, scene.InstanceAttributes[(int)outline.firstInstance].Color);
            Assert.Equal(instance.LineWidth, scene.InstanceAttributes[(int)outline.firstInstance].LineWidth);
            Assert.Equal(ReadPositions(scene, GeometryPrimitive.Points).ToHashSet(),
                ReadPositions(scene, GeometryPrimitive.LineStrip).ToHashSet());
            Assert.Equal(styleSource switch { 0 => 0xFF0A32F0u, 1 => 0xFF28C814u, _ => 0xFFDC503Cu }, instance.Color);
            var expectedWeight = styleSource switch { 0 => 30, 1 => 50, _ => 70 };
            Assert.Equal(LineweightMapping.ToScreenPixels(expectedWeight), instance.LineWidth);
            Assert.True(new HashSet<Vec3>
            {
                new(1 + blockDepth * 20, 2 + blockDepth * 30, 3 + blockDepth * 5),
                new(11 + blockDepth * 20, 2 + blockDepth * 30, 5 + blockDepth * 5)
            }.SetEquals(ReadPositions(scene, GeometryPrimitive.Points)));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static Vec3 Map(XYZ point) => new((float)point.X, (float)point.Y, (float)point.Z);

    private static Vec3[] ReadPositions(Scene scene, GeometryPrimitive primitive) =>
        scene.Layers.SelectMany(layer => layer.Drawables)
            .Where(mesh => mesh.primitiveType == primitive)
            .SelectMany(mesh => scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount))
            .Select(vertex => vertex.Position).ToArray();
}
