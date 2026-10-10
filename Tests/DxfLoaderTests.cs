using System.IO;
using netDxf;
using netDxf.Blocks;
using netDxf.Entities;
using OpenTK.Wpf;
using Xunit;
using DxfVector3 = netDxf.Vector3;
using GpuMesh = OpenTK.Wpf.Mesh;
using GpuVector3 = OpenTK.Mathematics.Vector3;

namespace CADViewerControl.Tests;

public sealed class DxfLoaderTests
{
    [Fact]
    public void LoadResetsAndComputesSceneBounds()
    {
        var path = Save(document =>
        {
            document.Entities.Add(new Line(new DxfVector3(10, 20, 0), new DxfVector3(30, 40, 0)));
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(1, outcome.Result.LoadedEntityCount);
            Assert.Equal(0, outcome.Result.SkippedEntityCount);
            Assert.Equal(new OpenTK.Mathematics.Vector3(10, 20, 0), outcome.Scene!.AABB.Min);
            Assert.Equal(new OpenTK.Mathematics.Vector3(30, 40, 0), outcome.Scene.AABB.Max);

            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void UnsupportedEntityProducesPartialResultAndKeepsSupportedGeometry()
    {
        var path = Save(document =>
        {
            document.Entities.Add(new Line(new DxfVector3(0, 0, 0), new DxfVector3(1, 0, 0)));
            document.Entities.Add(new Ray(new DxfVector3(5, 5, 0), new DxfVector3(1, 0, 0)));
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.PartialSuccess, outcome.Result.Status);
            Assert.Equal(1, outcome.Result.LoadedEntityCount);
            Assert.Equal(1, outcome.Result.SkippedEntityCount);
            var issue = Assert.Single(outcome.Result.Issues);
            Assert.Equal(DxfLoadIssueKind.UnsupportedEntity, issue.Kind);
            Assert.Equal("RAY", issue.EntityType);
            Assert.Equal(2, outcome.Scene!.Vertices.Count);

            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void InsertIsExplodedExactlyOnceWithItsTransform()
    {
        var block = new Block("SingleLineBlock");
        block.Entities.Add(new Line(new DxfVector3(0, 0, 0), new DxfVector3(1, 0, 0)));
        var path = Save(document =>
        {
            document.Entities.Add(new Insert(block, new DxfVector3(10, 20, 0)));
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(1, outcome.Result.LoadedEntityCount);
            Assert.Equal(2, outcome.Scene!.Vertices.Count);
            Assert.Equal(10, outcome.Scene.Vertices[0].Position.X);
            Assert.Equal(20, outcome.Scene.Vertices[0].Position.Y);
            Assert.Equal(11, outcome.Scene.Vertices[1].Position.X);
            Assert.Equal(20, outcome.Scene.Vertices[1].Position.Y);

            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void PolyfaceBoundsUseTheMeshVertexOffset()
    {
        var polyface = new PolyfaceMesh(
            new[]
            {
                new DxfVector3(100, 100, 0),
                new DxfVector3(110, 100, 0),
                new DxfVector3(110, 110, 0)
            },
            new[] { new short[] { 1, 2, 3 } });
        var path = Save(document =>
        {
            document.Entities.Add(new Line(new DxfVector3(-100, -100, 0), new DxfVector3(-90, -100, 0)));
            document.Entities.Add(polyface);
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(new OpenTK.Mathematics.Vector3(-100, -100, 0), outcome.Scene!.AABB.Min);
            Assert.Equal(new OpenTK.Mathematics.Vector3(110, 110, 0), outcome.Scene.AABB.Max);

            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void PolyfaceSkipsInvisibleEdges()
    {
        var polyface = new PolyfaceMesh(
            new[]
            {
                new DxfVector3(0, 0, 0),
                new DxfVector3(10, 0, 0),
                new DxfVector3(10, 10, 0)
            },
            new[] { new short[] { -1, 2, 3 } });
        var path = Save(document => document.Entities.Add(polyface));

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(4, outcome.Scene!.Indices.Count);
            Assert.Equal(new ushort[] { 1, 2, 2, 0 }, outcome.Scene.Indices);
            Assert.Equal(2, outcome.Scene.Layers.Single(layer => layer.Name == "0").Meshes.Count);

            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TextGeometryIsAddedToItsOwnLayer()
    {
        var path = Save(document =>
        {
            var textLayer = document.Layers.Add(new netDxf.Tables.Layer("TextLayer"));
            var background = new Line(new DxfVector3(0, 0, 0), new DxfVector3(10, 0, 0));
            document.Entities.Add(background);
            document.Entities.Add(new Text("A", new netDxf.Vector2(0, 0), 10) { Layer = textLayer });
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            var textLayer = outcome.Scene!.Layers.Single(layer => layer.Name == "TextLayer");
            var defaultLayer = outcome.Scene.Layers.Single(layer => layer.Name == "0");
            Assert.Contains(textLayer.Meshes, mesh => mesh.primitiveType == OpenTK.Graphics.OpenGL.PrimitiveType.Triangles);
            Assert.DoesNotContain(defaultLayer.Meshes, mesh => mesh.primitiveType == OpenTK.Graphics.OpenGL.PrimitiveType.Triangles);

            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void EmptyDocumentLoadsAsAnEmptyScene()
    {
        var path = Save(_ => { });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(0, outcome.Result.LoadedEntityCount);
            Assert.False(outcome.Scene!.AABB.IsValid);

            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void InvalidFileFailsWithoutCreatingAUsableScene()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cadviewer-{Guid.NewGuid():N}.dxf");
        File.WriteAllText(path, "not a dxf file");

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.Null(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Failed, outcome.Result.Status);
            Assert.NotEmpty(outcome.Result.ErrorMessage ?? string.Empty);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string Save(Action<DxfDocument> configure)
    {
        var document = new DxfDocument();
        configure(document);
        var path = Path.Combine(Path.GetTempPath(), $"cadviewer-{Guid.NewGuid():N}.dxf");
        document.Save(path);
        return path;
    }
}

public sealed class SceneTests
{
    [Fact]
    public void UpdateAabbRecomputesAfterSceneContentsChange()
    {
        var scene = new Scene();
        var firstLayer = new Layer("first");
        scene.Layers.Add(firstLayer);
        scene.Vertices.Add(new Vertex(100, 100, 0));
        var firstMesh = new GpuMesh(firstLayer) { vertexOffset = 0, vertexCount = 1 };
        firstLayer.Meshes.Add(firstMesh);
        scene.UpdateAABB();

        scene.Reset();
        var secondLayer = new Layer("second");
        scene.Layers.Add(secondLayer);
        scene.Vertices.Add(new Vertex(-5, -6, 0));
        var secondMesh = new GpuMesh(secondLayer) { vertexOffset = 0, vertexCount = 1 };
        secondLayer.Meshes.Add(secondMesh);
        scene.UpdateAABB();

        Assert.Equal(new OpenTK.Mathematics.Vector3(-5, -6, 0), scene.AABB.Min);
        Assert.Equal(new OpenTK.Mathematics.Vector3(-5, -6, 0), scene.AABB.Max);
        scene.Dispose();
    }
}
