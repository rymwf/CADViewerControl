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

        var changed = new List<SceneGeometry>();
        scene.UpdateSurfaceSilhouetteGeometry(new Vec3(0, 0, 1000), new Vec3(0, 0, -1), true, changed);
        Assert.Contains(polygonMesh, changed);
        Assert.Contains(sphereMesh, changed);
        Assert.Equal(56, CountActiveSilhouetteEdges(scene, polygonMesh));
        Assert.Equal(12, CountActiveSilhouetteEdges(scene, sphereMesh));

        var passes = scene.SurfaceSilhouetteUpdatePassCount;
        changed.Clear();
        scene.UpdateSurfaceSilhouetteGeometry(new Vec3(0, 0, 1000), new Vec3(0, 0, -1), true, changed);
        Assert.Equal(passes, scene.SurfaceSilhouetteUpdatePassCount);
        Assert.Empty(changed);

        scene.UpdateSurfaceSilhouetteGeometry(new Vec3(1000, 0, 0), new Vec3(-1, 0, 0), true, changed);
        Assert.Equal(passes + 1, scene.SurfaceSilhouetteUpdatePassCount);
        Assert.Contains(sphereMesh, changed);

        // A rotated side view changes which edges are silhouettes, but a closed
        // sphere still has the equator ring selected for the view direction.
        Assert.Equal(12, CountActiveSilhouetteEdges(scene, sphereMesh));
        Assert.True(CountActiveSilhouetteEdges(scene, polygonMesh) > 0);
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

    private static CadDocument CreateDocument(Action<CadDocument> configure)
    {
        var document = new CadDocument();
        configure(document);
        return document;
    }
}
