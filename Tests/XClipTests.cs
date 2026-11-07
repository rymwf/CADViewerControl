using System.IO;
using System.Text;
using CadViewer3D.Load;
using CadViewer3D.Scene;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using Xunit;

namespace CADViewerControl.Tests;

public sealed class XClipTests
{
    [Fact]
    public void SpatialFiltersClipInsertGeometryAndRespectDisabledFilters()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "examples_dxf", "xclip.dxf");
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.True(outcome.Scene is Scene, outcome.Result.ErrorMessage);
            var scene = outcome.Scene!;
            var clipped = EntityPoints(scene, "B9");
            var unfiltered = EntityPoints(scene, "7F7");

            Assert.NotEmpty(clipped);
            Assert.NotEmpty(unfiltered);
            Assert.True(clipped.Count < unfiltered.Count);

            const float minX = 7.0755005f;
            const float minY = 2.9227509f;
            const float maxX = 10.129191f;
            const float maxY = 13.412526f;
            Assert.All(clipped, point =>
            {
                Assert.InRange(point.X, minX - 1e-4f, maxX + 1e-4f);
                Assert.InRange(point.Y, minY - 1e-4f, maxY + 1e-4f);
            });
            Assert.Contains(unfiltered, point =>
                point.X < minX - 1e-3f || point.X > maxX + 1e-3f ||
                point.Y < minY - 1e-3f || point.Y > maxY + 1e-3f);
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void ConcaveSpatialFilterDoesNotEmitPointsOutsideItsBoundary()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "examples_dxf", "xclip.dxf");
        var outcome = DXFLoader.Load(path);
        Vector2[] boundary =
        [
            new(34.9384f, 13.236809f),
            new(42.313862f, 13.236809f),
            new(42.313862f, 6.8208084f),
            new(34.940098f, 6.8208084f),
            new(34.940098f, 8.7118225f),
            new(40.922363f, 8.7118225f),
            new(40.922363f, 11.875405f),
            new(34.940098f, 11.875405f)
        ];

        try
        {
            var scene = Assert.IsType<Scene>(outcome.Scene);
            var points = EntityPoints(scene, "819");
            Assert.NotEmpty(points);
            Assert.All(points, point => Assert.True(IsInside(new Vector2(point.X, point.Y), boundary)));
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void RotatedSpatialFilterIsTransformedWithItsInsert()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "examples_dxf", "xclip.dxf");
        var source = netDxf.DxfDocument.Load(path)!;
        var insert = source.Entities.Inserts.Single(entity => entity.Handle == "F0");
        var transform = insert.GetTransformation();
        netDxf.Vector3[] localBoundary =
        [
            new(18.544187849168 - 20, 7.045665322252 - 5, 0),
            new(28.068237430091 - 20, 7.045665322252 - 5, 0),
            new(28.068237430091 - 20, 9.959491680052 - 5, 0),
            new(18.544187849168 - 20, 9.959491680052 - 5, 0)
        ];
        var boundary = localBoundary
            .Select(point => transform * point + insert.Position)
            .Select(point => new Vector2((float)point.X, (float)point.Y))
            .ToArray();
        var outcome = DXFLoader.Load(path);

        try
        {
            var scene = Assert.IsType<Scene>(outcome.Scene);
            var points = EntityPoints(scene, "F0");
            Assert.NotEmpty(points);
            Assert.All(points, point => Assert.True(IsInside(new Vector2(point.X, point.Y), boundary)));
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void SpatialFilterClipsFilledTrianglesAtTheBoundary()
    {
        var path = CreateFixtureWithTriangle();
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.True(outcome.Scene is Scene, outcome.Result.ErrorMessage);
            var scene = outcome.Scene!;
            Assert.True(scene.TryGetSceneEntityId("B9", out var entityId));
            var mesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Meshes), mesh =>
                mesh.SceneEntityId == entityId && mesh.primitiveType == PrimitiveType.Triangles);
            Assert.True(mesh.vertexCount >= 3);

            var area = 0.0;
            for (var index = mesh.vertexOffset; index < mesh.vertexOffset + mesh.vertexCount; index += 3)
            {
                var a = scene.Vertices[index].Position;
                var b = scene.Vertices[index + 1].Position;
                var c = scene.Vertices[index + 2].Position;
                Assert.InRange(a.X, 7.0755005f - 1e-4f, 10.129191f + 1e-4f);
                Assert.InRange(b.X, 7.0755005f - 1e-4f, 10.129191f + 1e-4f);
                Assert.InRange(c.X, 7.0755005f - 1e-4f, 10.129191f + 1e-4f);
                Assert.InRange(a.Y, 5f - 1e-4f, 12f + 1e-4f);
                Assert.InRange(b.Y, 5f - 1e-4f, 12f + 1e-4f);
                Assert.InRange(c.Y, 5f - 1e-4f, 12f + 1e-4f);
                area += Math.Abs((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) / 2.0;
            }

            var localMinX = 7.0755005 - 5.0;
            var localMaxX = 10.129191 - 5.0;
            var expectedArea = (7 * localMaxX - localMaxX * localMaxX / 2) -
                               (7 * localMinX - localMinX * localMinX / 2);
            Assert.InRange(Math.Abs(area - expectedArea), 0, 0.01);

            Assert.True(scene.TryGetSceneEntityId("819", out var concaveEntityId));
            var concaveMesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Meshes), candidate =>
                candidate.SceneEntityId == concaveEntityId && candidate.primitiveType == PrimitiveType.Triangles);
            Assert.True(concaveMesh.vertexCount >= 3);
            Vector2[] concaveBoundary =
            [
                new(34.9384f, 13.236809f),
                new(42.313862f, 13.236809f),
                new(42.313862f, 6.8208084f),
                new(34.940098f, 6.8208084f),
                new(34.940098f, 8.7118225f),
                new(40.922363f, 8.7118225f),
                new(40.922363f, 11.875405f),
                new(34.940098f, 11.875405f)
            ];
            for (var index = concaveMesh.vertexOffset; index < concaveMesh.vertexOffset + concaveMesh.vertexCount; index++)
            {
                var point = scene.Vertices[index].Position;
                Assert.True(IsInside(new Vector2(point.X, point.Y), concaveBoundary));
            }
        }
        finally
        {
            outcome.Scene?.Dispose();
            File.Delete(path);
        }
    }

    private static string CreateFixtureWithTriangle()
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "examples_dxf", "xclip.dxf");
        var lines = File.ReadAllLines(fixture).ToList();
        var endBlock = -1;
        for (var i = 0; i + 3 < lines.Count; i++)
        {
            if (lines[i].Trim() == "0" && lines[i + 1].Trim() == "ENDBLK" &&
                lines[i + 2].Trim() == "5" && lines[i + 3].Trim() == "A6")
            {
                endBlock = i;
                break;
            }
        }

        Assert.True(endBlock >= 0);
        lines.InsertRange(endBlock,
        [
            "  0", "3DFACE", "  5", "A900", "330", "A0", "100", "AcDbEntity", "  8", "0",
            "100", "AcDbFace", " 10", "0.0", " 20", "0.0", " 30", "0.0",
            " 11", "7.0", " 21", "0.0", " 31", "0.0",
            " 12", "0.0", " 22", "7.0", " 32", "0.0",
            " 13", "0.0", " 23", "7.0", " 33", "0.0"
        ]);

        var path = Path.Combine(Path.GetTempPath(), $"xclip-triangle-{Guid.NewGuid():N}.dxf");
        File.WriteAllText(path, string.Join("\r\n", lines), new UTF8Encoding(false));
        return path;
    }

    private static List<Vector3> EntityPoints(Scene scene, string handle)
    {
        Assert.True(scene.TryGetSceneEntityId(handle, out var entityId));
        var points = new List<Vector3>();
        foreach (var mesh in scene.Layers.SelectMany(layer => layer.Meshes))
        {
            if (mesh.SceneEntityId == entityId)
            {
                for (var i = 0; i < mesh.vertexCount; i++)
                    points.Add(scene.Vertices[mesh.vertexOffset + i].Position);
                continue;
            }

            foreach (var range in mesh.PickRanges.Where(range => range.SceneEntityId == entityId))
            {
                for (var i = 0; i < range.VertexCount; i++)
                    points.Add(scene.Vertices[mesh.vertexOffset + (int)range.FirstVertex + i].Position);
            }
        }

        return points;
    }

    private static bool IsInside(Vector2 point, IReadOnlyList<Vector2> boundary)
    {
        var inside = false;
        for (int i = 0, j = boundary.Count - 1; i < boundary.Count; j = i++)
        {
            var a = boundary[i];
            var b = boundary[j];
            var edge = b - a;
            var offset = point - a;
            var cross = edge.X * offset.Y - edge.Y * offset.X;
            var dot = offset.X * edge.X + offset.Y * edge.Y;
            if (Math.Abs(cross) <= 1e-4f && dot >= -1e-4f && dot <= edge.LengthSquared + 1e-4f)
                return true;
            if ((a.Y > point.Y) != (b.Y > point.Y) &&
                point.X < (b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X)
                inside = !inside;
        }

        return inside;
    }
}
