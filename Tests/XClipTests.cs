// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Globalization;
using System.IO;
using System.Text;
using ACadSharp.Entities;
using ACadSharp.IO;
using CSMath;
using CadViewer3D.Load;
using CadViewer3D.Mathematics;
using CadViewer3D.Scene;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using Xunit;

namespace CADViewerControl.Tests;

[Collection(nameof(ExternalAssetsCollection))]
public sealed class XClipTests
{
    [Fact]
    public void SpatialFiltersClipInsertGeometryAndRespectDisabledFilters()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "xclip.dxf");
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
    public void XClipFrameHeaderDisplaysTheActiveBoundary()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "xclip.dxf");
        var outcome = DXFLoader.Load(path);

        try
        {
            var scene = Assert.IsType<Scene>(outcome.Scene);
            const float minX = 7.0755005f;
            const float minY = 2.9227509f;
            const float maxX = 10.129191f;
            const float maxY = 13.412526f;
            Assert.Contains(scene.Vertices, vertex => Near(vertex.Position, minX, minY));
            Assert.Contains(scene.Vertices, vertex => Near(vertex.Position, minX, maxY));
            Assert.Contains(scene.Vertices, vertex => Near(vertex.Position, maxX, minY));
            Assert.Contains(scene.Vertices, vertex => Near(vertex.Position, maxX, maxY));
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void XClipFrameHeaderZeroHidesTheBoundary()
    {
        var sourcePath = Path.Combine(TestAssets.ExamplesDxfDirectory!, "xclip.dxf");
        var path = Path.Combine(Path.GetTempPath(), $"xclip-frame-{Guid.NewGuid():N}.dxf");
        var text = File.ReadAllText(sourcePath, Encoding.ASCII)
            .Replace("$XCLIPFRAME\r\n280\r\n     2", "$XCLIPFRAME\r\n280\r\n     0", StringComparison.Ordinal);
        File.WriteAllText(path, text, Encoding.ASCII);
        var outcome = DXFLoader.Load(path);

        try
        {
            var scene = Assert.IsType<Scene>(outcome.Scene);
            const float minX = 7.0755005f;
            const float minY = 2.9227509f;
            const float maxX = 10.129191f;
            const float maxY = 13.412526f;
            Assert.DoesNotContain(scene.Vertices, vertex => Near(vertex.Position, minX, minY));
            Assert.DoesNotContain(scene.Vertices, vertex => Near(vertex.Position, minX, maxY));
            Assert.DoesNotContain(scene.Vertices, vertex => Near(vertex.Position, maxX, minY));
            Assert.DoesNotContain(scene.Vertices, vertex => Near(vertex.Position, maxX, maxY));
        }
        finally
        {
            outcome.Scene?.Dispose();
            File.Delete(path);
        }
    }

    private static bool Near(Vec3 point, float x, float y) =>
        Math.Abs(point.X - x) <= 1e-4f && Math.Abs(point.Y - y) <= 1e-4f;

    [Fact]
    public void SpatialFilterClipsInheritedWideLinetypeAfterPatterningTheWholePath()
    {
        var path = CreateFixtureWithWideInheritedLinetypeUnderXClip();
        var outcome = DXFLoader.Load(path);

        try
        {
            var scene = Assert.IsType<Scene>(outcome.Scene);
            var points = EntityPoints(scene, "B9");
            Assert.NotEmpty(points);

            // B9's clip begins at world X=7.0755. The block-local centerline is X=0.5
            // (world X=5.5), outside the clip, while its width-4 ribbon reaches X=7.5.
            Assert.Contains(points, point => point.X > 7.1f && point.X < 7.5f);
            Assert.All(points, point =>
            {
                Assert.InRange(point.X, 7.0755005f - 1e-4f, 10.129191f + 1e-4f);
                Assert.InRange(point.Y, 2.9227509f - 1e-4f, 13.412526f + 1e-4f);
            });
        }
        finally
        {
            outcome.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void ConcaveSpatialFilterDoesNotEmitPointsOutsideItsBoundary()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "xclip.dxf");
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
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "xclip.dxf");
        var source = DxfReader.Read(path);
        Assert.NotNull(source);
        var insert = Assert.Single(source.Entities.OfType<Insert>(), entity => entity.Handle == ulong.Parse("F0", NumberStyles.HexNumber));
        var transform = insert.GetTransform();
        XYZ[] localBoundary =
        [
            new(18.544187849168 - 20, 7.045665322252 - 5, 0),
            new(28.068237430091 - 20, 7.045665322252 - 5, 0),
            new(28.068237430091 - 20, 9.959491680052 - 5, 0),
            new(18.544187849168 - 20, 9.959491680052 - 5, 0)
        ];
        var boundary = localBoundary
            .Select(point => transform.ApplyTransform(point))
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
    public void InvertedConcaveSpatialFilterExcludesItsOriginalClipPath()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "xclip.dxf");
        var outcome = DXFLoader.Load(path);
        const float insertOffsetY = -9.458689f;
        Vector2[] originalClip =
        [
            new(34.938399f, 13.236809f + insertOffsetY),
            new(42.313863f, 13.236809f + insertOffsetY),
            new(42.313863f, 6.820809f + insertOffsetY),
            new(34.940098f, 6.820809f + insertOffsetY),
            new(34.940098f, 8.711822f + insertOffsetY),
            new(40.922362f, 8.711822f + insertOffsetY),
            new(40.922362f, 11.875405f + insertOffsetY),
            new(34.940098f, 11.875405f + insertOffsetY)
        ];

        try
        {
            var scene = Assert.IsType<Scene>(outcome.Scene);
            var points = EntityPoints(scene, "822");
            Assert.NotEmpty(points);
            Assert.Contains(points, point =>
                point.X >= 35.50f && point.X <= 43.39f &&
                point.Y >= -3.25f && point.Y <= 4.46f &&
                !IsStrictlyInside(new Vector2(point.X, point.Y), originalClip));
            Assert.DoesNotContain(points, point =>
                IsStrictlyInside(new Vector2(point.X, point.Y), originalClip));
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void InvertedConcaveXClipDisplaysTheExclusionContourWithoutItsSyntheticOuterPath()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "xclip.dxf");
        var outcome = DXFLoader.Load(path);
        const float offsetY = -9.458689f;
        Vector2[] originalClip =
        [
            new(34.938399f, 13.236809f + offsetY),
            new(42.313863f, 13.236809f + offsetY),
            new(42.313863f, 6.820809f + offsetY),
            new(34.940098f, 6.820809f + offsetY),
            new(34.940098f, 8.711822f + offsetY),
            new(40.922362f, 8.711822f + offsetY),
            new(40.922362f, 11.875405f + offsetY),
            new(34.940098f, 11.875405f + offsetY)
        ];

        try
        {
            var scene = Assert.IsType<Scene>(outcome.Scene);
            foreach (var point in originalClip)
                Assert.Contains(scene.Vertices, vertex => Near(vertex.Position, point.X, point.Y));
            Assert.DoesNotContain(scene.Vertices, vertex => Near(vertex.Position, 34.560173f, 4.453064f));
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void InvertedConcaveFilterDoesNotDisplaySyntheticOuterBoundary()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "xclip.dxf");
        var outcome = DXFLoader.Load(path);

        try
        {
            var scene = Assert.IsType<Scene>(outcome.Scene);
            Assert.Contains(scene.Vertices, vertex => Near(vertex.Position, 27.565762f, 8.838387f));
            Assert.Contains(scene.Vertices, vertex => Near(vertex.Position, 31.012402f, 11.385904f));
            Assert.DoesNotContain(scene.Vertices, vertex => Near(vertex.Position, 33.094048f, 13.847336f));
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void InvertedRectangularSpatialFilterExcludesItsOriginalClipPath()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "xclip.dxf");
        var outcome = DXFLoader.Load(path);
        Vector2[] originalClip =
        [
            new(27.565762f, 8.838387f),
            new(31.012402f, 8.838387f),
            new(31.012402f, 11.385904f),
            new(27.565762f, 11.385904f)
        ];

        try
        {
            var scene = Assert.IsType<Scene>(outcome.Scene);
            var points = EntityPoints(scene, "809");
            Assert.NotEmpty(points);
            Assert.Contains(points, point => !IsStrictlyInside(new Vector2(point.X, point.Y), originalClip));
            Assert.DoesNotContain(points, point => IsStrictlyInside(new Vector2(point.X, point.Y), originalClip));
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
            var mesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables), mesh =>
                mesh.EntityRanges.Any(range => range.Entity.Id == entityId) && mesh.primitiveType == GeometryPrimitive.Triangles);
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
            var concaveMesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables), candidate =>
                candidate.EntityRanges.Any(range => range.Entity.Id == concaveEntityId) && candidate.primitiveType == GeometryPrimitive.Triangles);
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

            Assert.True(scene.TryGetSceneEntityId("822", out var invertedEntityId));
            var invertedMesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables), candidate =>
                candidate.EntityRanges.Any(range => range.Entity.Id == invertedEntityId) && candidate.primitiveType == GeometryPrimitive.Triangles);
            Assert.True(invertedMesh.vertexCount >= 3);
            const float invertedY = -9.458689f;
            Vector2[] invertedBoundary =
            [
                new(34.938399f, 13.236809f + invertedY),
                new(42.313863f, 13.236809f + invertedY),
                new(42.313863f, 6.820809f + invertedY),
                new(34.940098f, 6.820809f + invertedY),
                new(34.940098f, 8.711822f + invertedY),
                new(40.922362f, 8.711822f + invertedY),
                new(40.922362f, 11.875405f + invertedY),
                new(34.940098f, 11.875405f + invertedY)
            ];
            for (var index = invertedMesh.vertexOffset; index < invertedMesh.vertexOffset + invertedMesh.vertexCount; index++)
            {
                var point = scene.Vertices[index].Position;
                Assert.False(IsStrictlyInside(new Vector2(point.X, point.Y), invertedBoundary));
            }
        }
        finally
        {
            outcome.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void InvertedSpatialFilterClipsFilledTrianglesOutsideItsOriginalPath()
    {
        var path = CreateFixtureWithTriangle("A901", 5, 1, 7, 1, 5, 5);
        var outcome = DXFLoader.Load(path);
        const float invertedY = -9.458689f;
        Vector2[] originalClip =
        [
            new(34.938399f, 13.236809f + invertedY),
            new(42.313863f, 13.236809f + invertedY),
            new(42.313863f, 6.820809f + invertedY),
            new(34.940098f, 6.820809f + invertedY),
            new(34.940098f, 8.711822f + invertedY),
            new(40.922362f, 8.711822f + invertedY),
            new(40.922362f, 11.875405f + invertedY),
            new(34.940098f, 11.875405f + invertedY)
        ];

        try
        {
            var scene = Assert.IsType<Scene>(outcome.Scene);
            Assert.True(scene.TryGetSceneEntityId("822", out var entityId));
            var mesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables), candidate =>
                candidate.EntityRanges.Any(range => range.Entity.Id == entityId) && candidate.primitiveType == GeometryPrimitive.Triangles);
            Assert.True(mesh.vertexCount >= 3);
            for (var index = mesh.vertexOffset; index < mesh.vertexOffset + mesh.vertexCount; index += 3)
            {
                var a = scene.Vertices[index].Position;
                var b = scene.Vertices[index + 1].Position;
                var c = scene.Vertices[index + 2].Position;
                Assert.False(IsStrictlyInside(new Vector2(a.X, a.Y), originalClip));
                Assert.False(IsStrictlyInside(new Vector2(b.X, b.Y), originalClip));
                Assert.False(IsStrictlyInside(new Vector2(c.X, c.Y), originalClip));
                var centroid = (a + b + c) / 3;
                Assert.False(IsStrictlyInside(new Vector2(centroid.X, centroid.Y), originalClip));
            }
        }
        finally
        {
            outcome.Scene?.Dispose();
            File.Delete(path);
        }
    }

    private static string CreateFixtureWithTriangle()
        => CreateFixtureWithTriangle("A900", 0, 0, 7, 0, 0, 7);

    private static string CreateFixtureWithTriangle(
        string handle,
        float firstX,
        float firstY,
        float secondX,
        float secondY,
        float thirdX,
        float thirdY)
    {
        var fixture = Path.Combine(TestAssets.ExamplesDxfDirectory!, "xclip.dxf");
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
            "  0", "3DFACE", "  5", handle, "330", "A0", "100", "AcDbEntity", "  8", "0",
            "100", "AcDbFace", " 10", firstX.ToString(CultureInfo.InvariantCulture), " 20", firstY.ToString(CultureInfo.InvariantCulture), " 30", "0.0",
            " 11", secondX.ToString(CultureInfo.InvariantCulture), " 21", secondY.ToString(CultureInfo.InvariantCulture), " 31", "0.0",
            " 12", thirdX.ToString(CultureInfo.InvariantCulture), " 22", thirdY.ToString(CultureInfo.InvariantCulture), " 32", "0.0",
            " 13", thirdX.ToString(CultureInfo.InvariantCulture), " 23", thirdY.ToString(CultureInfo.InvariantCulture), " 33", "0.0"
        ]);

        var path = Path.Combine(Path.GetTempPath(), $"xclip-triangle-{Guid.NewGuid():N}.dxf");
        File.WriteAllText(path, string.Join("\r\n", lines), new UTF8Encoding(false));
        return path;
    }

    private static string CreateFixtureWithWideInheritedLinetypeUnderXClip()
    {
        var fixture = Path.Combine(TestAssets.ExamplesDxfDirectory!, "xclip.dxf");
        var lines = File.ReadAllLines(fixture).ToList();

        var lineTypeTable = -1;
        for (var i = 0; i + 3 < lines.Count; i++)
        {
            if (lines[i].Trim() == "0" && lines[i + 1].Trim() == "TABLE" &&
                lines[i + 2].Trim() == "2" && lines[i + 3].Trim() == "LTYPE")
            {
                lineTypeTable = i;
                break;
            }
        }
        Assert.True(lineTypeTable >= 0);
        var lineTypeTableEnd = -1;
        for (var i = lineTypeTable + 4; i + 1 < lines.Count; i++)
        {
            if (lines[i].Trim() == "0" && lines[i + 1].Trim() == "ENDTAB")
            {
                lineTypeTableEnd = i;
                break;
            }
        }
        Assert.True(lineTypeTableEnd >= 0);
        lines.InsertRange(lineTypeTableEnd,
        [
            "  0", "LTYPE", "  5", "100", "330", "5", "100", "AcDbSymbolTableRecord",
            "100", "AcDbLinetypeTableRecord", "  2", "XCLIP_DASH", " 70", "0", "  3", "Dash crossing clip",
            " 72", "65", " 73", "2", " 40", "20", " 49", "15", " 74", "0", " 49", "-5", " 74", "0"
        ]);

        var insertStart = -1;
        for (var i = 0; i + 3 < lines.Count; i++)
        {
            if (lines[i].Trim() == "0" && lines[i + 1].Trim() == "INSERT" &&
                lines[i + 2].Trim() == "5" && lines[i + 3].Trim() == "B9")
            {
                insertStart = i;
                break;
            }
        }
        Assert.True(insertStart >= 0);
        var insertLayer = -1;
        for (var i = insertStart; i + 1 < lines.Count; i++)
        {
            if (i > insertStart && lines[i].Trim() == "0")
                break;
            if (lines[i].Trim() == "8")
            {
                insertLayer = i;
                break;
            }
        }
        Assert.True(insertLayer >= 0);
        lines.InsertRange(insertLayer + 2, ["  6", "XCLIP_DASH"]);

        var blockPolyline = -1;
        for (var i = 0; i + 3 < lines.Count; i++)
        {
            if (lines[i].Trim() == "0" && lines[i + 1].Trim() == "LWPOLYLINE" &&
                lines[i + 2].Trim() == "5" && lines[i + 3].Trim() == "A1")
            {
                blockPolyline = i;
                break;
            }
        }
        Assert.True(blockPolyline >= 0);
        var nextBlockEntity = -1;
        for (var i = blockPolyline + 4; i + 1 < lines.Count; i += 2)
        {
            if (lines[i].Trim() == "0")
            {
                nextBlockEntity = i;
                break;
            }
        }
        Assert.True(nextBlockEntity >= 0);
        lines.InsertRange(nextBlockEntity,
        [
            "  0", "LWPOLYLINE", "  5", "101", "330", "A0", "100", "AcDbEntity", "  8", "0",
            "  6", "ByBlock", "100", "AcDbPolyline", " 90", "2", " 70", "0", " 43", "0.0",
            " 10", "0.5", " 20", "0.0", " 40", "4.0", " 41", "4.0",
            " 10", "0.5", " 20", "7.0", " 40", "4.0", " 41", "4.0"
        ]);

        var path = Path.Combine(Path.GetTempPath(), $"xclip-wide-linetype-{Guid.NewGuid():N}.dxf");
        File.WriteAllText(path, string.Join("\r\n", lines), new UTF8Encoding(false));
        return path;
    }

    [Fact]
    public void XClipClearsExplicitEdgeIndicesClipsVerticalTriangleAndInfiniteLines()
    {
        var path = CreateSyntheticXClipDxf(
            includeFrontClip: false,
            clipNormal: new XYZ(0, 0, 1),
            clipOrigin: XYZ.Zero,
            configureBlock: (block, _) =>
            {
                block.Entities.Add(new Face3D
                {
                    FirstCorner = new XYZ(-2, 2, 0),
                    SecondCorner = new XYZ(12, 2, 0),
                    ThirdCorner = new XYZ(12, 8, 0),
                    FourthCorner = new XYZ(-2, 8, 0)
                });
                block.Entities.Add(new Face3D
                {
                    FirstCorner = new XYZ(-2, 5, 0),
                    SecondCorner = new XYZ(12, 5, 0),
                    ThirdCorner = new XYZ(12, 5, 6),
                    FourthCorner = new XYZ(-2, 5, 6)
                });
                block.Entities.Add(new XLine(new XYZ(5, 4, 0), new XYZ(1, 0, 0)));
                block.Entities.Add(new Ray(new XYZ(5, 6, 0), new XYZ(1, 0, 0)));
                block.Entities.Add(new Ray(new XYZ(5, 20, 0), new XYZ(1, 0, 0)));
            },
            clipMin: new XY(0, 0),
            clipMax: new XY(10, 10),
            out var insertHandle);

        try
        {
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<Scene>(outcome.Scene);
            Assert.Empty(outcome.Result.Issues);

            var insertMeshes = scene.Layers.SelectMany(l => l.Drawables)
                .Where(m => m.EntityRanges.Any(r => r.Entity.Handle == insertHandle))
                .ToArray();

            Assert.All(insertMeshes, m => Assert.Null(m.ExplicitEdgeIndices));
            Assert.DoesNotContain(insertMeshes, m => m.InfiniteLine.HasValue);

            var points = EntityPoints(scene, insertHandle);
            Assert.NotEmpty(points);
            Assert.All(points, p =>
            {
                Assert.InRange(p.X, -1e-3f, 10.001f);
                Assert.InRange(p.Y, -1e-3f, 10.001f);
            });

            Assert.Contains(points, p => Math.Abs(p.Y - 5f) < 1e-3f && p.Z > 5.9f);
            Assert.Contains(points, p => Math.Abs(p.Y - 4f) < 1e-3f && Math.Abs(p.X - 0f) < 1e-3f);
            Assert.Contains(points, p => Math.Abs(p.Y - 4f) < 1e-3f && Math.Abs(p.X - 10f) < 1e-3f);
            Assert.Contains(points, p => Math.Abs(p.Y - 6f) < 1e-3f && Math.Abs(p.X - 5f) < 1e-3f);
            Assert.Contains(points, p => Math.Abs(p.Y - 6f) < 1e-3f && Math.Abs(p.X - 10f) < 1e-3f);
            Assert.DoesNotContain(points, p => Math.Abs(p.Y - 20f) < 1e-3f);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void XClipByBlockDashedPolylineDoesNotEmitPhantomDashesAcrossClippedGap()
    {
        var path = CreateSyntheticXClipDxf(
            includeFrontClip: false,
            clipNormal: new XYZ(0, 0, 1),
            clipOrigin: XYZ.Zero,
            configureBlock: (block, doc) =>
            {
                var poly = new LwPolyline { LineType = doc.LineTypes[ACadSharp.Tables.LineType.ByBlockName] };
                poly.Vertices.Add(new LwPolyline.Vertex(new XY(-5, 5)));
                poly.Vertices.Add(new LwPolyline.Vertex(new XY(15, 5)));
                block.Entities.Add(poly);
            },
            clipMin: new XY(0, 0),
            clipMax: new XY(10, 10),
            out var insertHandle,
            insertLineType: "CLIP_DASH");

        try
        {
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<Scene>(outcome.Scene);
            Assert.Empty(outcome.Result.Issues);

            var lineSegments = new List<(Vec3 A, Vec3 B)>();
            foreach (var mesh in scene.Layers.SelectMany(l => l.Drawables)
                         .Where(m => m.primitiveType == GeometryPrimitive.Lines &&
                                     m.EntityRanges.Any(r => r.Entity.Handle == insertHandle)))
            {
                foreach (var range in mesh.EntityRanges.Where(r => r.Entity.Handle == insertHandle))
                {
                    var first = mesh.vertexOffset + (int)range.FirstVertex;
                    for (var i = first; i + 1 < first + (int)range.VertexCount; i += 2)
                        lineSegments.Add((scene.Vertices[i].Position, scene.Vertices[i + 1].Position));
                }
            }

            var y5Segments = lineSegments.Where(s => Math.Abs(s.A.Y - 5f) < 1e-3f && Math.Abs(s.B.Y - 5f) < 1e-3f).ToArray();
            Assert.NotEmpty(y5Segments);
            Assert.All(y5Segments, s =>
            {
                Assert.InRange(s.A.X, -1e-3f, 10.001f);
                Assert.InRange(s.B.X, -1e-3f, 10.001f);
                Assert.True(Math.Abs(s.B.X - s.A.X) <= 2.01f, $"Phantom segment length={Math.Abs(s.B.X - s.A.X)}");
            });
            Assert.Contains(y5Segments, s => Math.Abs(Math.Min(s.A.X, s.B.X) - 0f) < 1e-2f && Math.Abs(Math.Max(s.A.X, s.B.X) - 1f) < 1e-2f);
            Assert.Contains(y5Segments, s => Math.Abs(Math.Min(s.A.X, s.B.X) - 3f) < 1e-2f && Math.Abs(Math.Max(s.A.X, s.B.X) - 5f) < 1e-2f);
            Assert.Contains(y5Segments, s => Math.Abs(Math.Min(s.A.X, s.B.X) - 7f) < 1e-2f && Math.Abs(Math.Max(s.A.X, s.B.X) - 9f) < 1e-2f);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void XClipAttributedBlockClipsExplodedEntities()
    {
        var path = CreateSyntheticXClipDxf(
            includeFrontClip: false,
            clipNormal: new XYZ(0, 0, 1),
            clipOrigin: XYZ.Zero,
            configureBlock: (block, _) =>
            {
                block.Entities.Add(new Line(new XYZ(-5, 5, 0), new XYZ(15, 5, 0)));
                block.Entities.Add(new AttributeDefinition { Tag = "TAG", Value = "VAL", Height = 1, InsertPoint = new XYZ(5, 5, 0) });
            },
            clipMin: new XY(0, 0),
            clipMax: new XY(10, 10),
            out var insertHandle);

        try
        {
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<Scene>(outcome.Scene);
            Assert.Empty(outcome.Result.Issues);

            var points = EntityPoints(scene, insertHandle);
            Assert.NotEmpty(points);
            Assert.All(points, p =>
            {
                Assert.InRange(p.X, -1e-3f, 10.001f);
                Assert.InRange(p.Y, -1e-3f, 10.001f);
            });
            Assert.Contains(points, p => Math.Abs(p.Y - 5f) < 1e-3f && Math.Abs(p.X - 0f) < 1e-3f);
            Assert.Contains(points, p => Math.Abs(p.Y - 5f) < 1e-3f && Math.Abs(p.X - 10f) < 1e-3f);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SpatialFilterWithFrontClipAndOriginOffsetParsesTransformWithoutShift()
    {
        var path = CreateSyntheticXClipDxf(
            includeFrontClip: true,
            clipNormal: new XYZ(0, 0, 1),
            clipOrigin: new XYZ(2, 3, 0),
            configureBlock: (block, _) =>
            {
                block.Entities.Add(new Line(new XYZ(-5, 5, 0), new XYZ(15, 5, 0)));
            },
            clipMin: new XY(0, 0),
            clipMax: new XY(4, 6),
            out var insertHandle);

        try
        {
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<Scene>(outcome.Scene);
            Assert.Empty(outcome.Result.Issues);

            var points = EntityPoints(scene, insertHandle);
            Assert.NotEmpty(points);
            Assert.All(points, p =>
            {
                Assert.InRange(p.X, 2f - 1e-3f, 6f + 1e-3f);
                Assert.InRange(p.Y, 3f - 1e-3f, 9f + 1e-3f);
            });
            Assert.Contains(points, p => Math.Abs(p.X - 2f) < 1e-3f && Math.Abs(p.Y - 5f) < 1e-3f);
            Assert.Contains(points, p => Math.Abs(p.X - 6f) < 1e-3f && Math.Abs(p.Y - 5f) < 1e-3f);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string CreateSyntheticXClipDxf(
        bool includeFrontClip,
        XYZ clipNormal,
        XYZ clipOrigin,
        Action<ACadSharp.Tables.BlockRecord, ACadSharp.CadDocument> configureBlock,
        XY clipMin,
        XY clipMax,
        out string insertHandle,
        string? insertLineType = null)
    {
        var doc = new ACadSharp.CadDocument(ACadSharp.ACadVersion.AC1032);
        var dash = new DxfTestLineType("CLIP_DASH", [new DxfTestLineTypeSegment(2.0), new DxfTestLineTypeSegment(-2.0)]);
        doc.LineTypes.Add(dash);
        var block = new ACadSharp.Tables.BlockRecord("CLIP_BLK");
        doc.BlockRecords.Add(block);
        configureBlock(block, doc);

        var insert = new Insert(block) { InsertPoint = XYZ.Zero };
        if (insertLineType != null)
            insert.LineType = doc.LineTypes[insertLineType];
        doc.Entities.Add(insert);

        var path = Path.Combine(Path.GetTempPath(), $"xclip-synth-{Guid.NewGuid():N}.dxf");
        DxfWriter.Write(path, doc, binary: false);
        insertHandle = insert.Handle.ToString("X", CultureInfo.InvariantCulture);

        var rawLines = File.ReadAllLines(path).ToList();
        // Inject $XCLIPFRAME = 1 into HEADER.
        var headerEnd = rawLines.FindIndex(l => l.Trim() == "ENDSEC");
        Assert.True(headerEnd > 0);
        rawLines.InsertRange(headerEnd - 1, ["  9", "$XCLIPFRAME", "280", "1"]);

        // Attach {ACAD_XDICTIONARY -> F000} onto our INSERT in ENTITIES.
        var insertIdx = -1;
        for (var i = 0; i + 3 < rawLines.Count; i++)
        {
            if (rawLines[i].Trim() == "0" && rawLines[i + 1].Trim() == "INSERT" &&
                rawLines[i + 2].Trim() == "5" && rawLines[i + 3].Trim().Equals(insertHandle, StringComparison.OrdinalIgnoreCase))
            {
                insertIdx = i;
                break;
            }
        }
        Assert.True(insertIdx >= 0);
        rawLines.InsertRange(insertIdx + 4, ["102", "{ACAD_XDICTIONARY", "360", "F000", "102", "}"]);

        // Append DICTIONARY -> ACAD_FILTER -> SPATIAL_FILTER at the end of OBJECTS.
        var objectsEnd = rawLines.FindLastIndex(l => l.Trim() == "ENDSEC");
        Assert.True(objectsEnd > 0);
        var filterRecords = new List<string>
        {
            "  0", "DICTIONARY", "  5", "F000", "330", insertHandle, "100", "AcDbDictionary", "281", "1", "  3", "ACAD_FILTER", "360", "F001",
            "  0", "DICTIONARY", "  5", "F001", "330", "F000", "100", "AcDbDictionary", "281", "1", "  3", "SPATIAL", "360", "F002",
            "  0", "SPATIAL_FILTER", "  5", "F002", "330", "F001", "100", "AcDbFilter", "100", "AcDbSpatialFilter",
            " 70", "2",
            " 10", clipMin.X.ToString(CultureInfo.InvariantCulture), " 20", clipMin.Y.ToString(CultureInfo.InvariantCulture),
            " 10", clipMax.X.ToString(CultureInfo.InvariantCulture), " 20", clipMax.Y.ToString(CultureInfo.InvariantCulture),
            "210", clipNormal.X.ToString(CultureInfo.InvariantCulture),
            "220", clipNormal.Y.ToString(CultureInfo.InvariantCulture),
            "230", clipNormal.Z.ToString(CultureInfo.InvariantCulture),
            " 11", clipOrigin.X.ToString(CultureInfo.InvariantCulture),
            " 21", clipOrigin.Y.ToString(CultureInfo.InvariantCulture),
            " 31", clipOrigin.Z.ToString(CultureInfo.InvariantCulture),
            " 71", "1",
            " 72", includeFrontClip ? "1" : "0"
        };
        if (includeFrontClip)
            filterRecords.AddRange([" 40", "999.0"]);
        filterRecords.AddRange(
        [
            " 73", "0",
            " 40", "1", " 40", "0", " 40", "0", " 40", "0",
            " 40", "0", " 40", "1", " 40", "0", " 40", "0",
            " 40", "0", " 40", "0", " 40", "1", " 40", "0",
            " 40", "1", " 40", "0", " 40", "0", " 40", "0",
            " 40", "0", " 40", "1", " 40", "0", " 40", "0",
            " 40", "0", " 40", "0", " 40", "1", " 40", "0"
        ]);
        rawLines.InsertRange(objectsEnd - 1, filterRecords);
        File.WriteAllText(path, string.Join("\r\n", rawLines), new UTF8Encoding(false));
        return path;
    }

    private static List<Vec3> EntityPoints(Scene scene, string handle)
    {
        Assert.True(scene.TryGetSceneEntityId(handle, out var entityId));
        var points = new List<Vec3>();
        foreach (var mesh in scene.Layers.SelectMany(layer => layer.Drawables))
        {
            foreach (var range in mesh.EntityRanges.Where(range => range.Entity.Id == entityId))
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

    private static bool IsStrictlyInside(Vector2 point, IReadOnlyList<Vector2> boundary)
    {
        for (var i = 0; i < boundary.Count; i++)
        {
            if (IsOnSegment(point, boundary[i], boundary[(i + 1) % boundary.Count]))
                return false;
        }

        return IsInside(point, boundary);
    }

    private static bool IsOnSegment(Vector2 point, Vector2 first, Vector2 second)
    {
        var edge = second - first;
        var offset = point - first;
        var cross = edge.X * offset.Y - edge.Y * offset.X;
        var dot = offset.X * edge.X + offset.Y * edge.Y;
        return Math.Abs(cross) <= 1e-4f && dot >= -1e-4f && dot <= edge.LengthSquared + 1e-4f;
    }
}
