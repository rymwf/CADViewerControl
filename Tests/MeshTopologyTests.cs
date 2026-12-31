// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Entities.ProxyGraphics;
using ACadSharp.IO;
using CSMath;
using System.IO;
using System.Text;
using CadViewer3D;
using CadViewer3D.Load;
using CadViewer3D.Mathematics;
using CadViewer3D.Render.VisualStyles;
using CadViewer3D.Scene;
using OpenTK.Graphics.OpenGL;
using Xunit;
using Material = ACadSharp.Objects.Material;
using ColorMethod = ACadSharp.Objects.ColorMethod;

using CadViewer3D.Render;

namespace CADViewerControl.Tests;

public sealed class MeshTopologyTests
{
    [Fact]
    public void TwoDimensionalWireframeHidesMeshFacesButKeepsMeshEdgeBatches()
    {
        var style = VisualStyleCatalog.Get(VisualStyle.TwoDWireframe);
        var face = CreateBatch(GeometryPrimitive.Triangles, GeometryRenderRole.SurfaceMeshFill);
        var edge = CreateBatch(GeometryPrimitive.Lines, GeometryRenderRole.SurfaceMeshEdge);

        var faceFilter = Scene.SceneDrawFilter.FacesAndNativeLinesWithoutAnnotations with
        {
            ExcludeSurfaceMeshFill = !style.ShowSurfaceMeshFill
        };

        Assert.False(faceFilter.Accepts(face));
        Assert.True(Scene.SceneDrawFilter.MeshEdgesOnly.Accepts(edge));
    }

    [Theory]
    [InlineData((int)GeometryRenderRole.Standard, 10u)]
    [InlineData((int)GeometryRenderRole.AnnotationFill, 0u)]
    [InlineData((int)GeometryRenderRole.AnnotationLine, 0u)]
    [InlineData((int)GeometryRenderRole.Fill2D, 0u)]
    [InlineData((int)GeometryRenderRole.RasterImage, 0u)]
    [InlineData((int)GeometryRenderRole.PdfUnderlay, 0u)]
    [InlineData((int)GeometryRenderRole.WidePolylineFill, 0u)]
    [InlineData((int)GeometryRenderRole.Face3DFill, 0u)]
    [InlineData((int)GeometryRenderRole.Wipeout, 0u)]
    public void MeshEdgeExtractionSkipsFillAndAnnotationRoles(int role, uint expectedEdgeIndexCount)
    {
        var scene = new Scene();
        var layer = new Layer("0");
        scene.Layers.Add(layer);
        scene.Vertices.AddRange([
            new CadViewer3D.Scene.Vertex(new Vec3(0, 0, 0)),
            new CadViewer3D.Scene.Vertex(new Vec3(10, 0, 0)),
            new CadViewer3D.Scene.Vertex(new Vec3(10, 10, 0)),
            new CadViewer3D.Scene.Vertex(new Vec3(0, 10, 0)),
        ]);
        scene.Indices.AddRange([0, 1, 2, 0, 2, 3]);
        scene.InstanceAttributes.Add(new InstanceAttribute
        {
            Color = 0xffffffff,
            primitiveType = (int)GeometryPrimitive.Triangles,
        });
        var geometry = new SceneGeometry
        {
            Id = 0,
            vertexOffset = 0,
            firstIndex = 0,
            indexCount = 6,
            vertexCount = 4,
            firstInstance = 0,
            primitiveType = GeometryPrimitive.Triangles,
            RenderState = new GeometryRenderState
            {
                Role = (GeometryRenderRole)role,
                EdgePolicy = GeometryEdgePolicy.Generate,
            },
        };
        layer.Drawables.Add(geometry);

        scene.PrepareForRendering();
        Assert.Equal(expectedEdgeIndexCount, geometry.edgeIndexCount);
        Assert.Equal(expectedEdgeIndexCount, (uint)scene.Indices.Count - 6u);
        var spatialIndex = scene.SpatialIndex;
        Assert.NotNull(spatialIndex);

        // Suppressed roles must not report missing mesh edges as a rebuild reason on every frame.
        scene.PrepareForRendering();
        Assert.Same(spatialIndex, scene.SpatialIndex);
        scene.Dispose();
    }

    [Fact]
    public void IndexedQuadUsesSourcePerimeterWithoutDrawingItsTriangulationDiagonal()
    {
        var mesh = new ACadSharp.Entities.Mesh();
        mesh.Vertices.AddRange([
            new XYZ(0, 0, 0), new XYZ(10, 0, 0), new XYZ(10, 10, 0), new XYZ(0, 10, 0)
        ]);
        mesh.Faces.Add([0, 1, 2, 3]);
        var path = Save(document => document.Entities.Add(mesh));

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<Scene>(outcome.Scene);
            var modelerGeometry = scene.Layers.SelectMany(layer => layer.Drawables)
                .Where(item => item.RenderState.Role == GeometryRenderRole.SurfaceMeshFill)
                .ToArray();
            Assert.True(modelerGeometry.Length > 0,
                $"status={outcome.Result.Status}; skipped={outcome.Result.SkippedEntityCount}; " +
                string.Join(" | ", outcome.Result.Issues.Select(issue => $"{issue.EntityType}:{issue.Kind}:{issue.Message}")));
            var geometry = Assert.Single(modelerGeometry);

            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(4u, geometry.vertexCount);
            Assert.Equal(6u, geometry.indexCount);
            Assert.Equal(8u, geometry.edgeIndexCount);
            Assert.DoesNotContain(ReadMeshEdges(scene, geometry), edge => IsDiagonal(edge));
            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void PolygonMeshKeepsGridRowsAndColumnsWithoutCellDiagonals()
    {
        var mesh = new PolygonMesh(
            2,
            2,
            [new XYZ(0, 0, 0), new XYZ(10, 0, 0), new XYZ(0, 10, 0), new XYZ(10, 10, 0)]);
        var path = Save(document => document.Entities.Add(mesh));

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<Scene>(outcome.Scene);
            var geometry = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                item => item.RenderState.Role == GeometryRenderRole.SurfaceMeshFill);

            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(8u, geometry.edgeIndexCount);
            Assert.DoesNotContain(ReadMeshEdges(scene, geometry), edge => IsDiagonal(edge));
            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(90.0, 2u)]
    [InlineData(10.0, 0u)]
    public void SurfaceMeshFacetEdgesFollowTheCreaseAngle(double foldAngleDegrees, uint expectedFacetIndexCount)
    {
        var radians = foldAngleDegrees * Math.PI / 180.0;
        var mesh = new ACadSharp.Entities.Mesh();
        mesh.Vertices.AddRange([
            new XYZ(0, 0, 0),
            new XYZ(10, 0, 0),
            new XYZ(0, 10, 0),
            new XYZ(0, 10 * Math.Cos(radians), 10 * Math.Sin(radians))
        ]);
        mesh.Faces.Add([0, 1, 2]);
        mesh.Faces.Add([1, 3, 0]);
        var path = Save(document => document.Entities.Add(mesh));

        try
        {
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<Scene>(outcome.Scene);
            var geometry = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                item => item.RenderState.Role == GeometryRenderRole.SurfaceMeshFill);

            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(expectedFacetIndexCount, geometry.facetEdgeIndexCount);
            Assert.True(geometry.silhouetteEdgeIndexCount >= 8);
            var changed = new List<SceneGeometry>();
            scene.UpdateSurfaceSilhouetteGeometry(new Vec3(0, 0, 1000), new Vec3(0, 0, -1), true, changed);
            Assert.Single(changed);
            Assert.Equal(4, CountActiveSilhouetteEdges(scene, geometry));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SampleCurvesAndTableGeometryStayOutsideSketchyEdgeModifiers()
    {
        TestAssets.SkipUnlessSampleAvailable();
        var outcome = DXFLoader.Load(TestAssets.SampleDxfPath!);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        var geometries = scene.Layers.SelectMany(layer => layer.Drawables).ToArray();

        foreach (var handle in new[] { "229", "22A", "23A", "28E" })
        {
            Assert.Contains(geometries, geometry =>
                geometry.RenderState.Role == GeometryRenderRole.CurveStroke &&
                geometry.EntityRanges.Any(range => range.Entity.Handle == handle));
        }

        var tableLines = geometries
            .Where(geometry => geometry.EntityRanges.Any(range => range.Entity.Handle == "1787") &&
                               geometry.primitiveType is GeometryPrimitive.Lines or GeometryPrimitive.LineStrip or GeometryPrimitive.LineLoop)
            .ToArray();
        Assert.NotEmpty(tableLines);
        Assert.All(tableLines, geometry => Assert.Equal(GeometryRenderRole.AnnotationLine, geometry.RenderState.Role));

        var hatchPatternLines = Assert.Single(geometries, geometry =>
            geometry.EntityRanges.Any(range => range.Entity.Handle == "240") &&
            geometry.primitiveType == GeometryPrimitive.Lines);
        Assert.Equal(GeometryRenderRole.Standard, hatchPatternLines.RenderState.Role);
        var faceEdges = Assert.Single(geometries, geometry =>
            geometry.EntityRanges.Any(range => range.Entity.Handle == "23B") &&
            geometry.primitiveType == GeometryPrimitive.Lines);
        Assert.Equal(GeometryRenderRole.SurfaceMeshEdge, faceEdges.RenderState.Role);
    }

    [Fact]
    public void SampleSmoothMeshesUseAutoCadFacetEdgeAndSilhouetteSemantics()
    {
        TestAssets.SkipUnlessSampleAvailable();
        var outcome = DXFLoader.Load(TestAssets.SampleDxfPath!);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        var polygonMesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
            item => item.EntityRanges.Any(range => range.Entity.Handle == "1A66") &&
                    item.RenderState.Role == GeometryRenderRole.SurfaceMeshFill);
        var sphereMesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
            item => item.EntityRanges.Any(range => range.Entity.Handle == "504") &&
                    item.RenderState.Role == GeometryRenderRole.SurfaceMeshFill);

        // Both smooth surfaces have interior fold angles below the sample VISUALSTYLE
        // FacetEdges crease angle (40 degrees), so AutoCAD shows only silhouettes.
        Assert.Equal(0u, polygonMesh.facetEdgeIndexCount);
        Assert.Equal(0u, sphereMesh.facetEdgeIndexCount);
        Assert.True(polygonMesh.silhouetteEdgeIndexCount > 0);
        Assert.True(sphereMesh.silhouetteEdgeIndexCount > 0);
        // MESH 504 stores subdivision level 2 (DXF group 91); AutoCAD displays the
        // Catmull-Clark surface rather than the 62-vertex level-0 control cage.
        Assert.True(sphereMesh.vertexCount > 1000,
            $"MESH 504 must display the subdivided surface (vertices={sphereMesh.vertexCount}).");
        // 132 level-0 source edges become limit-curve chains of 4 segments each
        // (2 * level + 1 vertices per chain) for isolines in Wireframe/Isolines styles.
        Assert.Equal(1056u, sphereMesh.edgeIndexCount);

        var changed = new List<SceneGeometry>();
        scene.UpdateSurfaceSilhouetteGeometry(new Vec3(0, 0, 1000), new Vec3(0, 0, -1), true, changed);
        Assert.Contains(polygonMesh, changed);
        Assert.Contains(sphereMesh, changed);
        Assert.Equal(56, CountActiveSilhouetteEdges(scene, polygonMesh));
        // The level-2 surface yields a 48-edge equator ring for the top view.
        Assert.Equal(48, CountActiveSilhouetteEdges(scene, sphereMesh));

        var passes = scene.SurfaceSilhouetteUpdatePassCount;
        changed.Clear();
        scene.UpdateSurfaceSilhouetteGeometry(new Vec3(0, 0, 1000), new Vec3(0, 0, -1), true, changed);
        Assert.Equal(passes, scene.SurfaceSilhouetteUpdatePassCount);
        Assert.Empty(changed);

        scene.UpdateSurfaceSilhouetteGeometry(new Vec3(1000, 0, 0), new Vec3(-1, 0, 0), true, changed);
        Assert.Equal(passes + 1, scene.SurfaceSilhouetteUpdatePassCount);
        Assert.Contains(sphereMesh, changed);

        // A rotated side view traces the smooth silhouette over polygon face edges only
        // (no quad triangulation diagonals) and forms a closed loop.
        var activeSideEdges = ReadActiveSilhouetteEdges(scene, sphereMesh);
        var polygonEdges = ReadSurfaceFaceEdges(sphereMesh);
        Assert.NotEmpty(activeSideEdges);
        Assert.All(activeSideEdges, edge => Assert.Contains(NormalizeEdge(edge.A, edge.B), polygonEdges));
        var vertexDegrees = new Dictionary<ushort, int>();
        foreach (var (a, b) in activeSideEdges)
        {
            vertexDegrees[a] = vertexDegrees.GetValueOrDefault(a) + 1;
            vertexDegrees[b] = vertexDegrees.GetValueOrDefault(b) + 1;
        }
        Assert.All(vertexDegrees.Values, degree => Assert.True(degree >= 2 && degree % 2 == 0,
            $"Expected closed silhouette loop, found vertex degree {degree}."));
        // Polygon-edge silhouette drops the 8 quad triangulation diagonals (72 vs 80).
        Assert.Equal(72, activeSideEdges.Count);
        Assert.True(CountActiveSilhouetteEdges(scene, polygonMesh) > 0);
    }

    [Fact]
    public void WarpedQuadDoesNotPromoteTriangulationDiagonalToFacetOrSilhouetteEdge()
    {
        var mesh = new ACadSharp.Entities.Mesh();
        mesh.Vertices.AddRange([
            new XYZ(0, 0, 0), new XYZ(10, 0, 0), new XYZ(10, 10, 0), new XYZ(0, 10, 20)
        ]);
        mesh.Faces.Add([0, 1, 2, 3]);

        var polygonMesh = new PolygonMesh(
            2,
            2,
            [new XYZ(0, 0, 0), new XYZ(10, 0, 0), new XYZ(0, 10, 20), new XYZ(10, 10, 0)]);

        foreach (var (name, entity) in new (string Name, Entity Entity)[] { ("MESH", mesh), ("PolygonMesh", polygonMesh) })
        {
            var path = Save(document => document.Entities.Add(entity));
            try
            {
                var outcome = DXFLoader.Load(path);
                using var scene = Assert.IsType<Scene>(outcome.Scene);
                var geometry = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                    item => item.RenderState.Role == GeometryRenderRole.SurfaceMeshFill);

                Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
                Assert.True(geometry.facetEdgeIndexCount == 0u, $"{name} promoted a triangulation diagonal to a facet edge.");
                Assert.Equal(8u, geometry.edgeIndexCount);
                Assert.Equal(8u, geometry.silhouetteEdgeIndexCount);
                Assert.NotNull(geometry.SurfaceFaces);
                var polygonEdges = ReadSurfaceFaceEdges(geometry);
                Assert.Equal(4, polygonEdges.Count);
                Assert.DoesNotContain(ReadMeshEdges(scene, geometry), IsDiagonal);
            }
            finally
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void MeshSubdivisionBudgetCapsBeforeSixteenBitVertexLimit()
    {
        const int cells = 16;
        const int stride = cells + 1;
        var mesh = new ACadSharp.Entities.Mesh { SubdivisionLevel = 5 };
        for (var row = 0; row < stride; row++)
        {
            for (var col = 0; col < stride; col++)
                mesh.Vertices.Add(new XYZ(col, row, 0));
        }
        for (var row = 0; row < cells; row++)
        {
            for (var col = 0; col < cells; col++)
            {
                var a = row * stride + col;
                mesh.Faces.Add([a, a + 1, a + stride + 1, a + stride]);
            }
        }

        // Level 3 yields 16,641 vertices / 32,768 triangles. Level 4 would require
        // 66,049 vertices (> 65,536 16-bit cap) even though 131,072 <= 250,000 triangles.
        var path = Save(document => document.Entities.Add(mesh));
        try
        {
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<Scene>(outcome.Scene);
            var geometry = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                item => item.RenderState.Role == GeometryRenderRole.SurfaceMeshFill);

            Assert.Equal(DxfLoadStatus.PartialSuccess, outcome.Result.Status);
            Assert.Equal(0, outcome.Result.SkippedEntityCount);
            Assert.Equal(16_641u, geometry.vertexCount);
            Assert.Equal(32_768u * 3u, geometry.indexCount);
            Assert.Contains(outcome.Result.Issues, issue =>
                issue.Kind == DxfLoadIssueKind.StyleDegraded &&
                issue.Message.Contains("level 3", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(-1.0)]
    public void MeshSubdivisionSkipsAndReportsDegradedForPositiveAndInfiniteCrease(double creaseValue)
    {
        var mesh = CreateCubeDxfMesh(subdivisionLevel: 2, includeExplicitEdges: true);
        var creasedEdge = mesh.Edges[0];
        creasedEdge.Crease = creaseValue;
        mesh.Edges[0] = creasedEdge;

        var path = Save(document => document.Entities.Add(mesh));
        try
        {
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<Scene>(outcome.Scene);
            var geometry = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                item => item.RenderState.Role == GeometryRenderRole.SurfaceMeshFill);

            Assert.Equal(DxfLoadStatus.PartialSuccess, outcome.Result.Status);
            Assert.Equal(0, outcome.Result.SkippedEntityCount);
            Assert.Equal(8u, geometry.vertexCount);
            Assert.Contains(outcome.Result.Issues, issue =>
                issue.Kind == DxfLoadIssueKind.StyleDegraded &&
                issue.Message.Contains("crease", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MeshSubdivisionSkipsAndReportsDegradedForTextureCoordinates()
    {
        var mesh = CreateCubeDxfMesh(subdivisionLevel: 1, includeExplicitEdges: true);
        foreach (var vertex in mesh.Vertices)
            mesh.AddTextureCoordinate(new XYZ(vertex.X, vertex.Y, 0));

        var path = Save(document => document.Entities.Add(mesh));
        try
        {
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<Scene>(outcome.Scene);
            var geometry = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                item => item.RenderState.Role == GeometryRenderRole.SurfaceMeshFill);

            Assert.Equal(DxfLoadStatus.PartialSuccess, outcome.Result.Status);
            Assert.Equal(0, outcome.Result.SkippedEntityCount);
            Assert.Equal(8u, geometry.vertexCount);
            Assert.Contains(outcome.Result.Issues, issue =>
                issue.Kind == DxfLoadIssueKind.StyleDegraded &&
                issue.Message.Contains("texture coordinates", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MeshSubdivisionFallsBackCleanlyForNonFaceSourceEdges()
    {
        var quadVertices = new Vec3[] { new(0, 0, 0), new(10, 0, 0), new(10, 10, 0), new(0, 10, 0) };
        var quadFaces = new[] { new[] { 0, 1, 2, 3 } };
        Assert.False(MeshSubdivision.TrySubdivide(quadVertices, quadFaces, [(0, 2)], 1, out _, out _, out _, out _));

        var mesh = new ACadSharp.Entities.Mesh { SubdivisionLevel = 2 };
        mesh.Vertices.AddRange([new XYZ(0, 0, 0), new XYZ(10, 0, 0), new XYZ(10, 10, 0), new XYZ(0, 10, 0)]);
        mesh.Faces.Add([0, 1, 2, 3]);
        mesh.Edges.AddRange([
            new ACadSharp.Entities.Mesh.Edge(0, 1),
            new ACadSharp.Entities.Mesh.Edge(1, 2),
            new ACadSharp.Entities.Mesh.Edge(2, 3),
            new ACadSharp.Entities.Mesh.Edge(3, 0),
            new ACadSharp.Entities.Mesh.Edge(0, 2),
        ]);

        var path = Save(document => document.Entities.Add(mesh));
        try
        {
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<Scene>(outcome.Scene);
            var geometry = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                item => item.RenderState.Role == GeometryRenderRole.SurfaceMeshFill);

            Assert.Equal(DxfLoadStatus.PartialSuccess, outcome.Result.Status);
            Assert.Equal(0, outcome.Result.SkippedEntityCount);
            Assert.Equal(4u, geometry.vertexCount);
            Assert.Contains(outcome.Result.Issues, issue =>
                issue.Kind == DxfLoadIssueKind.StyleDegraded &&
                issue.Message.Contains("could not be evaluated", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MeshSubdivisionHandlesEmptyExplicitEdgesAndBlockInsert()
    {
        var cubeNoEdges = CreateCubeDxfMesh(subdivisionLevel: 1, includeExplicitEdges: false);
        var noEdgesPath = Save(document => document.Entities.Add(cubeNoEdges));
        try
        {
            var outcome = DXFLoader.Load(noEdgesPath);
            using var scene = Assert.IsType<Scene>(outcome.Scene);
            var geometry = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                item => item.RenderState.Role == GeometryRenderRole.SurfaceMeshFill);

            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(26u, geometry.vertexCount);
            // 12 deduplicated cube edges * 2 segments at level 1 * 2 indices per segment.
            Assert.Equal(48u, geometry.edgeIndexCount);
        }
        finally
        {
            File.Delete(noEdgesPath);
        }

        var blockPath = Save(document =>
        {
            var block = new ACadSharp.Tables.BlockRecord("SubdCube");
            block.Entities.Add(CreateCubeDxfMesh(subdivisionLevel: 2, includeExplicitEdges: true));
            document.BlockRecords.Add(block);
            document.Entities.Add(new Insert(block)
            {
                InsertPoint = new XYZ(50, 0, 0),
                XScale = 2,
                YScale = 2,
                ZScale = 2,
            });
        });
        try
        {
            var outcome = DXFLoader.Load(blockPath);
            using var scene = Assert.IsType<Scene>(outcome.Scene);
            var geometry = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                item => item.RenderState.Role == GeometryRenderRole.SurfaceMeshFill);

            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(98u, geometry.vertexCount);
            Assert.NotNull(geometry.SurfaceFaces);
            Assert.Equal(96, geometry.SurfaceFaces!.FaceVertexCounts.Length);
            Assert.Equal(0u, geometry.facetEdgeIndexCount);

            var changed = new List<SceneGeometry>();
            scene.UpdateSurfaceSilhouetteGeometry(new Vec3(50, 0, 1000), new Vec3(0, 0, -1), true, changed);
            Assert.Contains(geometry, changed);
            var activeEdges = ReadActiveSilhouetteEdges(scene, geometry);
            var polygonEdges = ReadSurfaceFaceEdges(geometry);
            Assert.NotEmpty(activeEdges);
            Assert.All(activeEdges, edge => Assert.Contains(NormalizeEdge(edge.A, edge.B), polygonEdges));
        }
        finally
        {
            File.Delete(blockPath);
        }
    }

    [Fact]
    public void MeshSubdivisionRejectsDuplicateFaceVerticesAndKeepsNonManifoldInteriorFixed()
    {
        var triVertices = new Vec3[] { new(0, 0, 0), new(1, 0, 0), new(0, 1, 0) };
        Assert.False(MeshSubdivision.TrySubdivide(triVertices, [[0, 1, 0, 2]], 1, out _, out _, out _));

        var nanVertices = new Vec3[] { new(float.NaN, 0, 0), new(1, 0, 0), new(0, 1, 0) };
        Assert.False(MeshSubdivision.TrySubdivide(nanVertices, [[0, 1, 2]], 1, out _, out _, out _));

        // Zero subdivision preserves valid source edges.
        Assert.True(MeshSubdivision.TrySubdivide(triVertices, [[0, 1, 2]], [(0, 1), (1, 2)], 0, out _, out _, out var unchangedEdges, out var zeroLevels));
        Assert.Equal(0, zeroLevels);
        Assert.Equal([(0, 1), (1, 2)], unchangedEdges);

        // Three triangles sharing interior edge (0, 1): both endpoints are non-manifold
        // and must stay fixed rather than being pulled by valence-based smoothing.
        var fanVertices = new Vec3[]
        {
            new(0, 0, 0),
            new(0, 1, 0),
            new(1, 0.5f, 0),
            new(-1, 0.5f, 0),
            new(0, 0.5f, 1),
        };
        var fanFaces = new[] { new[] { 0, 1, 2 }, new[] { 0, 1, 3 }, new[] { 0, 1, 4 } };
        Assert.True(MeshSubdivision.TrySubdivide(fanVertices, fanFaces, 1, out var subdivided, out _, out var appliedLevels));
        Assert.Equal(1, appliedLevels);
        Assert.Equal(fanVertices[0], subdivided[0]);
        Assert.Equal(fanVertices[1], subdivided[1]);
    }

    [Fact]
    public void MeshSubdivisionFollowsCatmullClarkRules()
    {
        var vertices = new Vec3[]
        {
            new(-1, -1, -1), new(1, -1, -1), new(1, 1, -1), new(-1, 1, -1),
            new(-1, -1, 1), new(1, -1, 1), new(1, 1, 1), new(-1, 1, 1)
        };
        var faces = new[]
        {
            new[] { 0, 3, 2, 1 }, // -Z
            new[] { 4, 5, 6, 7 }, // +Z
            new[] { 0, 1, 5, 4 }, // -Y
            new[] { 1, 2, 6, 5 }, // +X
            new[] { 2, 3, 7, 6 }, // +Y
            new[] { 3, 0, 4, 7 }, // -X
        };

        Assert.True(MeshSubdivision.TrySubdivide(vertices, faces, 1, out var subdividedVertices, out var subdividedFaces, out var appliedLevels));
        Assert.Equal(1, appliedLevels);
        Assert.Equal(26, subdividedVertices.Count);
        Assert.Equal(24, subdividedFaces.Count);

        // Catmull-Clark vertex rule for a valence-3 interior corner:
        // P' = (F + 2R + (n - 3)P) / n = 5/9 on each axis.
        var corner = subdividedVertices[6];
        Assert.InRange(corner.X, 5f / 9f - 1e-5f, 5f / 9f + 1e-5f);
        Assert.InRange(corner.Y, 5f / 9f - 1e-5f, 5f / 9f + 1e-5f);
        Assert.InRange(corner.Z, 5f / 9f - 1e-5f, 5f / 9f + 1e-5f);

        // Face point of the +X face is its centroid (1, 0, 0); the edge point on the
        // shared +X/+Y edge joins (1,1,-1), (1,1,1) and both face points:
        // E = ((1,1,-1) + (1,1,1) + (1,0,0) + (0,1,0)) / 4 = (3/4, 3/4, 0).
        var facePoint = new Vec3(1, 0, 0);
        var edgePoint = new Vec3(3f / 4f, 3f / 4f, 0f);
        Assert.Contains(subdividedVertices, v => (v - facePoint).LengthSquared < 1e-10f);
        Assert.Contains(subdividedVertices, v => (v - edgePoint).LengthSquared < 1e-10f);
    }

    [Fact]
    public void MeshSubdivisionKeepsOpenBoundaryOnLimitCurve()
    {
        var vertices = new Vec3[]
        {
            new(0, 0, 0), new(1, 0, 0), new(1, 1, 0), new(0, 1, 0)
        };
        var faces = new[] { new[] { 0, 1, 2, 3 } };

        Assert.True(MeshSubdivision.TrySubdivide(vertices, faces, 1, out var subdividedVertices, out var subdividedFaces, out var appliedLevels));
        Assert.Equal(1, appliedLevels);
        Assert.Equal(9, subdividedVertices.Count);
        Assert.Equal(4, subdividedFaces.Count);

        // Open boundary rule: corner P' = (6P + v_next + v_prev) / 8 = (1/8, 1/8, 0).
        var corner = subdividedVertices[0];
        Assert.InRange(corner.X, 1f / 8f - 1e-6f, 1f / 8f + 1e-6f);
        Assert.InRange(corner.Y, 1f / 8f - 1e-6f, 1f / 8f + 1e-6f);
        // Boundary edge point stays at the edge midpoint (0.5, 0, 0).
        Assert.Contains(subdividedVertices, v => (v - new Vec3(0.5f, 0f, 0f)).LengthSquared < 1e-10f);
    }

    [Fact]
    public void ProxyModelerProviderConvertsSolidShellFacesAndWires()
    {
        var solid = new Solid3D();
        var shell = new ProxyShell();
        shell.Vertices.AddRange([
            new XYZ(0, 0, 0), new XYZ(10, 0, 0), new XYZ(10, 10, 0), new XYZ(0, 10, 0)
        ]);
        shell.Faces.Add([0, 1, 2, 3]);
        solid.ProxyGeometries.Add(shell);

        var provider = new ProxyModelerGeometryProvider();
        Assert.True(provider.TryGetGeometry(solid, out var geometry));
        Assert.Equal(4, geometry.Vertices.Count);
        Assert.Equal(new[] { 0, 1, 2, 3 }, Assert.Single(geometry.Faces));
    }

    [Fact]
    public void ModelerSolidLoadsProxyShellDataFromDxf()
    {
        var path = Save(document => document.Entities.Add(new Solid3D()));
        try
        {
            InjectProxyShell(path);
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<Scene>(outcome.Scene);
            var geometry = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                item => item.RenderState.Role == GeometryRenderRole.SurfaceMeshFill);

            Assert.Equal(DxfLoadStatus.PartialSuccess, outcome.Result.Status);
            Assert.Equal(4u, geometry.vertexCount);
            Assert.Equal(8u, geometry.edgeIndexCount);
            Assert.DoesNotContain(ReadMeshEdges(scene, geometry), IsDiagonal);
            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ModelerSolidWithoutProxyReportsDegradedGeometry()
    {
        var path = Save(document => document.Entities.Add(new Solid3D()));

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<Scene>(outcome.Scene);
            Assert.Equal(DxfLoadStatus.PartialSuccess, outcome.Result.Status);
            Assert.Equal(1, outcome.Result.SkippedEntityCount);
            Assert.Contains(outcome.Result.Issues, issue => issue.Kind == DxfLoadIssueKind.StyleDegraded);
            Assert.Empty(scene.Layers.SelectMany(layer => layer.Drawables));
            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RealisticMaterialColorAndOpacityArePreservedInSceneBatches()
    {
        var material = new Material("WarmPaint")
        {
            DiffuseColorMethod = ColorMethod.Override,
            DiffuseColor = new Color(200, 100, 50),
            DiffuseColorFactor = 1,
            Opacity = 0.5
        };
        var mesh = CreateQuadMesh();
        mesh.Material = material;
        var (scene, layer, geometry, issues) = CreateMaterialScene();
        MaterialSceneBinder.Apply(scene, geometry, mesh, null, Path.GetTempPath(), issues);

        var color = geometry.RenderState.MaterialColor;
        Assert.True(geometry.RenderState.HasMaterial);
        Assert.True(geometry.RenderState.MaterialHasTransparency);
        Assert.Equal(200u, color & 0xFF);
        Assert.Equal(100u, (color >> 8) & 0xFF);
        Assert.Equal(50u, (color >> 16) & 0xFF);
        Assert.Equal(128u, (color >> 24) & 0xFF);
        Assert.Equal(LightingModel.Material, VisualStyleCatalog.Get(VisualStyle.Realistic).LightingModel);
        scene.Dispose();
    }

    [Fact]
    public void MissingDiffuseTextureFallsBackToMaterialColorWithIssue()
    {
        var material = new Material("MissingTexture")
        {
            DiffuseColorMethod = ColorMethod.Override,
            DiffuseColor = new Color(40, 80, 120),
            DiffuseColorFactor = 1,
            DiffuseMapFileName = "missing-material-texture.png"
        };
        var mesh = CreateQuadMesh();
        mesh.Material = material;
        var (scene, layer, geometry, issues) = CreateMaterialScene();
        MaterialSceneBinder.Apply(scene, geometry, mesh, null, Path.GetTempPath(), issues);

        Assert.True(geometry.RenderState.HasMaterial);
        Assert.Equal(-1, geometry.RenderState.MaterialTextureIndex);
        Assert.Contains(issues, issue => issue.Kind == DxfLoadIssueKind.MissingExternalResource);
        scene.Dispose();
    }

    [Fact]
    public void ByLayerMaterialResolvesFromTheEntityLayer()
    {
        var layerMaterial = SolidMaterial("LayerPaint", 20, 60, 100);
        var layer = new ACadSharp.Tables.Layer("MaterialLayer") { Material = layerMaterial };
        var entity = CreateQuadMesh();
        entity.Layer = layer;
        entity.Material = new Material("ByLayer");
        var (scene, sceneLayer, geometry, issues) = CreateMaterialScene();

        MaterialSceneBinder.Apply(scene, geometry, entity, null, Path.GetTempPath(), issues);

        Assert.True(geometry.RenderState.HasMaterial);
        Assert.Equal(20u, geometry.RenderState.MaterialColor & 0xFF);
        Assert.Equal(60u, (geometry.RenderState.MaterialColor >> 8) & 0xFF);
        Assert.Equal(100u, (geometry.RenderState.MaterialColor >> 16) & 0xFF);
        scene.Dispose();
    }

    [Fact]
    public void ByBlockMaterialResolvesFromTheInsertSource()
    {
        var source = CreateQuadMesh();
        source.Material = SolidMaterial("InsertPaint", 15, 35, 55);
        var entity = CreateQuadMesh();
        entity.Material = new Material("ByBlock");
        var (scene, sceneLayer, geometry, issues) = CreateMaterialScene();

        MaterialSceneBinder.Apply(scene, geometry, entity, source, Path.GetTempPath(), issues);

        Assert.True(geometry.RenderState.HasMaterial);
        Assert.Equal(15u, geometry.RenderState.MaterialColor & 0xFF);
        Assert.Equal(35u, (geometry.RenderState.MaterialColor >> 8) & 0xFF);
        Assert.Equal(55u, (geometry.RenderState.MaterialColor >> 16) & 0xFF);
        scene.Dispose();
    }

    [Fact]
    public void RealisticMaterialLoadsDiffuseAndOpacityImagesIntoSceneResources()
    {
        var diffusePath = Path.Combine(Path.GetTempPath(), $"cadviewer-diffuse-{Guid.NewGuid():N}.png");
        var opacityPath = Path.Combine(Path.GetTempPath(), $"cadviewer-opacity-{Guid.NewGuid():N}.png");
        WritePixel(diffusePath, System.Drawing.Color.FromArgb(255, 40, 80, 120));
        WritePixel(opacityPath, System.Drawing.Color.FromArgb(255, 128, 128, 128));
        try
        {
            var material = new Material("TexturedPaint")
            {
                DiffuseMapFileName = diffusePath,
                OpacityMapFileName = opacityPath,
                ChannelFlags = ACadSharp.Objects.MaterialChannelFlags.UseDiffuse |
                               ACadSharp.Objects.MaterialChannelFlags.UseOpacity,
                DiffuseColorMethod = ColorMethod.Override,
                DiffuseColor = new Color(255, 255, 255),
                DiffuseColorFactor = 1,
                Opacity = 0.5
            };
            var entity = CreateQuadMesh();
            entity.Material = material;
            var (scene, layer, geometry, issues) = CreateMaterialScene();
            MaterialSceneBinder.Apply(scene, geometry, entity, null, Path.GetTempPath(), issues);

            Assert.True(geometry.RenderState.HasMaterial);
            Assert.True(geometry.RenderState.MaterialHasTransparency);
            Assert.Equal(0, geometry.RenderState.MaterialTextureIndex);
            var texture = Assert.Single(scene.ImageTextures);
            Assert.Equal(40, texture.Pixels[0]);
            Assert.Equal(80, texture.Pixels[1]);
            Assert.Equal(120, texture.Pixels[2]);
            Assert.InRange(texture.Pixels[3], (byte)127, (byte)129);
            scene.Dispose();
        }
        finally
        {
            File.Delete(diffusePath);
            File.Delete(opacityPath);
        }
    }

    [Fact]
    public void NonIndexedTriangleStripAndFanGenerateEdges()
    {
        var stripScene = new Scene();
        var stripLayer = new Layer("strip");
        stripScene.Layers.Add(stripLayer);
        var strip = new SceneGeometry
        {
            primitiveType = GeometryPrimitive.TriangleStrip,
            vertexOffset = 0,
            vertexCount = 4,
            firstInstance = 0,
            instanceCount = 1,
        };
        stripScene.Vertices.AddRange([
            new CadViewer3D.Scene.Vertex(new Vec3(0, 0, 0), Vec3.UnitZ),
            new CadViewer3D.Scene.Vertex(new Vec3(1, 0, 0), Vec3.UnitZ),
            new CadViewer3D.Scene.Vertex(new Vec3(0, 1, 0), Vec3.UnitZ),
            new CadViewer3D.Scene.Vertex(new Vec3(1, 1, 0), Vec3.UnitZ),
        ]);
        stripLayer.Drawables.Add(strip);
        MeshEdgeBuilder.BuildAll(stripScene);
        Assert.Equal(10u, strip.edgeIndexCount); // 5 unique edges

        var fanScene = new Scene();
        var fanLayer = new Layer("fan");
        fanScene.Layers.Add(fanLayer);
        var fan = new SceneGeometry
        {
            primitiveType = GeometryPrimitive.TriangleFan,
            vertexOffset = 0,
            vertexCount = 4,
            firstInstance = 0,
            instanceCount = 1,
        };
        fanScene.Vertices.AddRange([
            new CadViewer3D.Scene.Vertex(new Vec3(0, 0, 0), Vec3.UnitZ),
            new CadViewer3D.Scene.Vertex(new Vec3(1, 0, 0), Vec3.UnitZ),
            new CadViewer3D.Scene.Vertex(new Vec3(1, 1, 0), Vec3.UnitZ),
            new CadViewer3D.Scene.Vertex(new Vec3(0, 1, 0), Vec3.UnitZ),
        ]);
        fanLayer.Drawables.Add(fan);
        MeshEdgeBuilder.BuildAll(fanScene);
        Assert.Equal(10u, fan.edgeIndexCount); // 5 unique edges
    }

    [Fact]
    public void NonIndexedSurfaceMeshSuppressesCoplanarInteriorDiagonalAndKeepsOuterBoundary()
    {
        var scene = new Scene();
        var layer = new Layer("surface");
        scene.Layers.Add(layer);
        // Unindexed 2-triangle coplanar quad (mirrors an XCLIPped MESH where SurfaceFaces is null).
        var mesh = new SceneGeometry
        {
            primitiveType = GeometryPrimitive.Triangles,
            vertexOffset = 0,
            vertexCount = 6,
            firstInstance = 0,
            instanceCount = 1,
            RenderState = new GeometryRenderState
            {
                Role = GeometryRenderRole.SurfaceMeshFill,
                EdgePolicy = GeometryEdgePolicy.Generate,
            },
        };
        scene.Vertices.AddRange([
            new CadViewer3D.Scene.Vertex(new Vec3(0, 0, 0), Vec3.UnitZ),
            new CadViewer3D.Scene.Vertex(new Vec3(2, 0, 0), Vec3.UnitZ),
            new CadViewer3D.Scene.Vertex(new Vec3(2, 2, 0), Vec3.UnitZ),
            new CadViewer3D.Scene.Vertex(new Vec3(0, 0, 0), Vec3.UnitZ),
            new CadViewer3D.Scene.Vertex(new Vec3(2, 2, 0), Vec3.UnitZ),
            new CadViewer3D.Scene.Vertex(new Vec3(0, 2, 0), Vec3.UnitZ),
        ]);
        layer.Drawables.Add(mesh);
        MeshEdgeBuilder.BuildAll(scene);

        Assert.Equal(0u, mesh.facetEdgeIndexCount);
        Assert.NotNull(mesh.SurfaceSilhouette);
        // Only the 4 outer boundary edges remain silhouette candidates (shared diagonal suppressed).
        Assert.Equal(4, mesh.SurfaceSilhouette!.EdgeCount);
    }

    [Fact]
    public void NonIndexedLargeTriangleMeshDoesNotWrapIndicesPastUInt16()
    {
        const int triangleCount = 22000; // 66,000 vertices > 65,536
        var scene = new Scene();
        var layer = new Layer("huge");
        scene.Layers.Add(layer);
        var mesh = new SceneGeometry
        {
            primitiveType = GeometryPrimitive.Triangles,
            vertexOffset = 0,
            vertexCount = triangleCount * 3,
            firstInstance = 0,
            instanceCount = 1,
        };
        for (var t = 0; t < triangleCount; t++)
        {
            var x = t * 2f;
            scene.Vertices.Add(new CadViewer3D.Scene.Vertex(new Vec3(x, 0, 0), Vec3.UnitZ));
            scene.Vertices.Add(new CadViewer3D.Scene.Vertex(new Vec3(x + 1, 0, 0), Vec3.UnitZ));
            scene.Vertices.Add(new CadViewer3D.Scene.Vertex(new Vec3(x, 1, 0), Vec3.UnitZ));
        }
        layer.Drawables.Add(mesh);
        MeshEdgeBuilder.BuildAll(scene);

        Assert.True(mesh.edgeIndexCount > 0);
        // Last emitted triangle index must stay <= ushort.MaxValue and never connect back to vertex 0.
        for (var i = (int)mesh.edgeFirstIndex; i + 1 < (int)(mesh.edgeFirstIndex + mesh.edgeIndexCount); i += 2)
        {
            var a = scene.Indices[i];
            var b = scene.Indices[i + 1];
            Assert.True(Math.Abs(a - b) <= 2, $"Detected wrapped edge ({a}, {b}).");
        }
    }

    private static ChunkDrawBatch CreateBatch(GeometryPrimitive primitiveType, GeometryRenderRole role)
    {
        var kind = role == GeometryRenderRole.SurfaceMeshEdge ? DrawBatchKind.MeshEdges : DrawBatchKind.Geometry;
        return new ChunkDrawBatch
        {
            Chunk = new SpatialChunk(),
            Layer = new Layer("test"),
            LayerOrder = 0,
            Key = new DrawBatchKey(
                new GeometryRenderKey(LineType.ByLayer, -1, role, PointMarkerStyle.Native),
                primitiveType,
                UsesIndices: kind == DrawBatchKind.MeshEdges,
                kind)
        };
    }

    private static List<(ushort A, ushort B)> ReadActiveSilhouetteEdges(Scene scene, SceneGeometry geometry)
    {
        var result = new List<(ushort A, ushort B)>();
        for (var index = 0u; index + 1 < geometry.silhouetteEdgeIndexCount; index += 2)
        {
            var first = scene.Indices[(int)geometry.silhouetteEdgeFirstIndex + (int)index];
            var second = scene.Indices[(int)geometry.silhouetteEdgeFirstIndex + (int)index + 1];
            if (first != second)
                result.Add((first, second));
        }
        return result;
    }

    private static HashSet<(ushort Low, ushort High)> ReadSurfaceFaceEdges(SceneGeometry geometry)
    {
        var edges = new HashSet<(ushort Low, ushort High)>();
        if (geometry.SurfaceFaces is not { } surfaceFaces)
            return edges;

        var cursor = 0;
        foreach (var count in surfaceFaces.FaceVertexCounts)
        {
            for (var i = 0; i < count; i++)
            {
                var a = surfaceFaces.VertexIndices[cursor + i];
                var b = surfaceFaces.VertexIndices[cursor + (i + 1) % count];
                if (a != b)
                    edges.Add(NormalizeEdge(a, b));
            }
            cursor += count;
        }
        return edges;
    }

    private static (ushort Low, ushort High) NormalizeEdge(ushort a, ushort b) =>
        a < b ? (a, b) : (b, a);

    private static ACadSharp.Entities.Mesh CreateCubeDxfMesh(int subdivisionLevel, bool includeExplicitEdges)
    {
        var mesh = new ACadSharp.Entities.Mesh { SubdivisionLevel = subdivisionLevel };
        mesh.Vertices.AddRange([
            new XYZ(-1, -1, -1), new XYZ(1, -1, -1), new XYZ(1, 1, -1), new XYZ(-1, 1, -1),
            new XYZ(-1, -1, 1), new XYZ(1, -1, 1), new XYZ(1, 1, 1), new XYZ(-1, 1, 1),
        ]);
        mesh.Faces.AddRange([
            [0, 3, 2, 1],
            [4, 5, 6, 7],
            [0, 1, 5, 4],
            [1, 2, 6, 5],
            [2, 3, 7, 6],
            [3, 0, 4, 7],
        ]);
        if (includeExplicitEdges)
        {
            mesh.Edges.AddRange([
                new ACadSharp.Entities.Mesh.Edge(0, 1), new ACadSharp.Entities.Mesh.Edge(1, 2),
                new ACadSharp.Entities.Mesh.Edge(2, 3), new ACadSharp.Entities.Mesh.Edge(3, 0),
                new ACadSharp.Entities.Mesh.Edge(4, 5), new ACadSharp.Entities.Mesh.Edge(5, 6),
                new ACadSharp.Entities.Mesh.Edge(6, 7), new ACadSharp.Entities.Mesh.Edge(7, 4),
                new ACadSharp.Entities.Mesh.Edge(0, 4), new ACadSharp.Entities.Mesh.Edge(1, 5),
                new ACadSharp.Entities.Mesh.Edge(2, 6), new ACadSharp.Entities.Mesh.Edge(3, 7),
            ]);
        }
        return mesh;
    }

    private static int CountActiveSilhouetteEdges(Scene scene, SceneGeometry geometry)
    {
        var count = 0;
        for (var index = 0u; index + 1 < geometry.silhouetteEdgeIndexCount; index += 2)
        {
            var first = scene.Indices[(int)geometry.silhouetteEdgeFirstIndex + (int)index];
            var second = scene.Indices[(int)geometry.silhouetteEdgeFirstIndex + (int)index + 1];
            if (first != second)
                count++;
        }
        return count;
    }

    private static IEnumerable<(Vec3 Start, Vec3 End)> ReadMeshEdges(
        Scene scene,
        SceneGeometry geometry)
    {
        for (var index = 0u; index + 1 < geometry.edgeIndexCount; index += 2)
        {
            var first = scene.Indices[(int)(geometry.edgeFirstIndex + index)];
            var second = scene.Indices[(int)(geometry.edgeFirstIndex + index + 1)];
            yield return (
                scene.Vertices[geometry.vertexOffset + first].Position,
                scene.Vertices[geometry.vertexOffset + second].Position);
        }
    }

    private static bool IsDiagonal((Vec3 Start, Vec3 End) edge) =>
        Math.Abs(edge.Start.X - edge.End.X) > 0.001f &&
        Math.Abs(edge.Start.Y - edge.End.Y) > 0.001f;

    private static ACadSharp.Entities.Mesh CreateQuadMesh()
    {
        var mesh = new ACadSharp.Entities.Mesh();
        mesh.Vertices.AddRange([
            new XYZ(0, 0, 0), new XYZ(10, 0, 0), new XYZ(10, 10, 0), new XYZ(0, 10, 0)
        ]);
        mesh.Faces.Add([0, 1, 2, 3]);
        return mesh;
    }

    private static Material SolidMaterial(string name, byte red, byte green, byte blue) => new(name)
    {
        DiffuseColorMethod = ColorMethod.Override,
        DiffuseColor = new Color(red, green, blue),
        DiffuseColorFactor = 1
    };

    private static (Scene Scene, Layer Layer, SceneGeometry Geometry, List<DxfLoadIssue> Issues) CreateMaterialScene()
    {
        var scene = new Scene();
        var layer = new Layer("0");
        scene.Layers.Add(layer);
        scene.InstanceAttributes.Add(new InstanceAttribute
        {
            Color = Common.PackUnorm4x8(255, 255, 255, 255)
        });
        var geometry = new SceneGeometry { firstInstance = 0 };
        layer.Drawables.Add(geometry);
        return (scene, layer, geometry, []);
    }

    private static void WritePixel(string path, System.Drawing.Color color)
    {
        using var bitmap = new System.Drawing.Bitmap(1, 1);
        bitmap.SetPixel(0, 0, color);
        bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
    }

    private static string Save(Action<CadDocument> configure)
    {
        var path = Path.Combine(Path.GetTempPath(), $"cadviewer-mesh-{Guid.NewGuid():N}.dxf");
        DxfWriter.Write(path, CreateDocument(configure));
        return path;
    }

    private static void InjectProxyShell(string path)
    {
        var lines = File.ReadAllLines(path).ToList();
        var solidStart = -1;
        for (var index = 0; index + 1 < lines.Count; index++)
        {
            if (lines[index].Trim() == "0" && lines[index + 1].Trim() == "3DSOLID")
            {
                solidStart = index;
                break;
            }
        }
        Assert.True(solidStart >= 0, "DXF writer did not emit the test 3DSOLID.");

        var insertAt = -1;
        for (var index = solidStart + 2; index + 1 < lines.Count && lines[index].Trim() != "0"; index += 2)
        {
            if (lines[index].Trim() == "100" && lines[index + 1].Trim() == "AcDbEntity")
            {
                insertAt = index + 2;
                break;
            }
        }
        Assert.True(insertAt >= 0, "DXF writer did not emit the AcDbEntity subclass marker.");

        var proxyBytes = EncodeProxyShell();
        var proxyGroups = new List<string> { "92", proxyBytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        for (var offset = 0; offset < proxyBytes.Length; offset += 127)
        {
            var count = Math.Min(127, proxyBytes.Length - offset);
            proxyGroups.Add("310");
            proxyGroups.Add(Convert.ToHexString(proxyBytes, offset, count));
        }
        lines.InsertRange(insertAt, proxyGroups);
        File.WriteAllLines(path, lines, Encoding.ASCII);
    }

    private static byte[] EncodeProxyShell()
    {
        using var shellStream = new MemoryStream();
        using (var writer = new BinaryWriter(shellStream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(4);
            WritePoint(writer, 0, 0, 0);
            WritePoint(writer, 10, 0, 0);
            WritePoint(writer, 10, 10, 0);
            WritePoint(writer, 0, 10, 0);
            writer.Write(5);
            writer.Write(4);
            writer.Write(0);
            writer.Write(1);
            writer.Write(2);
            writer.Write(3);
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);
        }

        using var geometryStream = new MemoryStream();
        using (var writer = new BinaryWriter(geometryStream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write((int)GraphicsType.Shell);
            writer.Write(shellStream.ToArray());
        }
        var geometryBytes = geometryStream.ToArray();

        using var proxyStream = new MemoryStream();
        using (var writer = new BinaryWriter(proxyStream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(8 + geometryBytes.Length + 4);
            writer.Write(1);
            writer.Write(geometryBytes.Length + 4);
            writer.Write(geometryBytes);
        }
        return proxyStream.ToArray();
    }

    private static void WritePoint(BinaryWriter writer, double x, double y, double z)
    {
        writer.Write(x);
        writer.Write(y);
        writer.Write(z);
    }

    [Fact]
    public void ProxyShellWithHoleSubtractsHoleAreaAndKeepsBothBoundaryLoops()
    {
        var solid = new Solid3D();
        var shell = new ProxyShell();
        shell.Vertices.AddRange([
            new XYZ(0, 0, 0), new XYZ(10, 0, 0), new XYZ(10, 10, 0), new XYZ(0, 10, 0),
            new XYZ(3, 3, 0), new XYZ(7, 3, 0), new XYZ(7, 7, 0), new XYZ(3, 7, 0)
        ]);
        shell.Faces.Add([0, 1, 2, 3]);
        shell.Faces.Add([4, 5, 6, 7]);
        shell.Holes.Add(1);
        solid.ProxyGeometries.Add(shell);

        var tempDir = Directory.CreateTempSubdirectory("cadviewer-proxy-hole-");
        try
        {
            using var scene = new Scene();
            var issues = new List<DxfLoadIssue>();
            using var fonts = new FontCatalog(tempDir.FullName, FontOptions.Default, issues);
            var context = new LoadContext(
                tempDir.FullName,
                issues,
                new HatchPatternCatalog(tempDir.FullName, [], CancellationToken.None),
                fonts);

            Assert.Equal(EntityConversionStatus.Converted, EntityConverterRegistry.Default.TryConvert(scene, solid, solid, context));
            var mesh = Assert.Single(scene.Layers.SelectMany(l => l.Drawables),
                m => m.RenderState.Role == GeometryRenderRole.SurfaceMeshFill);

            var area = 0.0;
            for (var i = 0; i + 2 < (int)mesh.indexCount; i += 3)
            {
                var a = scene.Vertices[mesh.vertexOffset + scene.Indices[(int)mesh.firstIndex + i]].Position;
                var b = scene.Vertices[mesh.vertexOffset + scene.Indices[(int)mesh.firstIndex + i + 1]].Position;
                var c = scene.Vertices[mesh.vertexOffset + scene.Indices[(int)mesh.firstIndex + i + 2]].Position;
                area += Math.Abs((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) / 2.0;
            }
            Assert.InRange(Math.Abs(area - 84.0), 0, 0.05);
            Assert.NotNull(mesh.ExplicitEdgeIndices);
            // 4 outer edges + 4 hole edges = 8 edges = 16 indices.
            Assert.Equal(16, mesh.ExplicitEdgeIndices!.Count);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void ConcaveMeshPolygonAndLargeIndexedMeshChunkingWorkWithoutOverflow()
    {
        // Concave L-shape: 10x10 outer square minus 5x5 top-right quadrant => area = 75.
        var lMesh = new ACadSharp.Entities.Mesh();
        lMesh.Vertices.AddRange([
            new XYZ(0, 0, 0), new XYZ(10, 0, 0), new XYZ(10, 5, 0),
            new XYZ(5, 5, 0), new XYZ(5, 10, 0), new XYZ(0, 10, 0)
        ]);
        lMesh.Faces.Add([0, 1, 2, 3, 4, 5]);

        // Large mesh exceeding 65,536 vertices (70,000 vertices = 17,500 disjoint quads).
        const int quadCount = 17_500;
        var bigMesh = new ACadSharp.Entities.Mesh();
        for (var q = 0; q < quadCount; q++)
        {
            var x = q * 2.0;
            var baseIdx = q * 4;
            bigMesh.Vertices.Add(new XYZ(x, 0, 0));
            bigMesh.Vertices.Add(new XYZ(x + 1, 0, 0));
            bigMesh.Vertices.Add(new XYZ(x + 1, 1, 0));
            bigMesh.Vertices.Add(new XYZ(x, 1, 0));
            bigMesh.Faces.Add([baseIdx, baseIdx + 1, baseIdx + 2, baseIdx + 3]);
        }

        var tempDir = Directory.CreateTempSubdirectory("cadviewer-mesh-chunk-");
        try
        {
            using var scene = new Scene();
            var issues = new List<DxfLoadIssue>();
            using var fonts = new FontCatalog(tempDir.FullName, FontOptions.Default, issues);
            var context = new LoadContext(
                tempDir.FullName,
                issues,
                new HatchPatternCatalog(tempDir.FullName, [], CancellationToken.None),
                fonts);

            Assert.Equal(EntityConversionStatus.Converted, EntityConverterRegistry.Default.TryConvert(scene, lMesh, lMesh, context));
            var lDrawable = Assert.Single(scene.Layers.SelectMany(l => l.Drawables),
                m => m.RenderState.Role == GeometryRenderRole.SurfaceMeshFill);
            var lArea = 0.0;
            for (var i = 0; i + 2 < (int)lDrawable.indexCount; i += 3)
            {
                var a = scene.Vertices[lDrawable.vertexOffset + scene.Indices[(int)lDrawable.firstIndex + i]].Position;
                var b = scene.Vertices[lDrawable.vertexOffset + scene.Indices[(int)lDrawable.firstIndex + i + 1]].Position;
                var c = scene.Vertices[lDrawable.vertexOffset + scene.Indices[(int)lDrawable.firstIndex + i + 2]].Position;
                lArea += Math.Abs((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) / 2.0;
            }
            Assert.InRange(Math.Abs(lArea - 75.0), 0, 0.05);

            var beforeBig = scene.Layers.SelectMany(l => l.Drawables).Count();
            Assert.Equal(EntityConversionStatus.Converted, EntityConverterRegistry.Default.TryConvert(scene, bigMesh, bigMesh, context));
            var bigDrawables = scene.Layers.SelectMany(l => l.Drawables).Skip(beforeBig)
                .Where(m => m.RenderState.Role == GeometryRenderRole.SurfaceMeshFill)
                .ToArray();
            Assert.True(bigDrawables.Length >= 2, $"Expected multiple 16-bit chunks, got {bigDrawables.Length}");
            Assert.All(bigDrawables, m => Assert.True(m.vertexCount <= ushort.MaxValue + 1));
            Assert.Equal((uint)(quadCount * 6), (uint)bigDrawables.Sum(m => (long)m.indexCount));
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    private static CadDocument CreateDocument(Action<CadDocument> configure)
    {
        var document = new CadDocument();
        configure(document);
        return document;
    }
}
