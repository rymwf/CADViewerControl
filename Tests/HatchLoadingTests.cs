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
using GeometryEdgePolicy = CadViewer3D.Scene.GeometryEdgePolicy;
using CSMath;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using Xunit;
using DxfHatch = ACadSharp.Entities.Hatch;
using DxfPattern = ACadSharp.Entities.HatchPattern;
using GpuMatrix4 = OpenTK.Mathematics.Matrix4;
using HatchBoundaryPath = ACadSharp.Entities.Hatch.BoundaryPath;
using DxfTestPolyline2D = CADViewerControl.Tests.DxfTestPolyline2D;
using Scene = CadViewer3D.Scene.Scene;
using SceneGeometry = CadViewer3D.Scene.SceneGeometry;
using ViewFrustum = CadViewer3D.Scene.ViewFrustum;

namespace CADViewerControl.Tests;

public sealed class HatchLoadingTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("cadviewer-hatch-").FullName;

    [Theory]
    [InlineData(HatchPatternType.UserDefined, 0)]
    [InlineData(HatchPatternType.Predefined, 1)]
    [InlineData(HatchPatternType.Custom, 2)]
    public void EmbeddedHatchLinesTakePrecedenceAndPreservePatternType(HatchPatternType type, int code)
    {
        var hatch = MakeHatch("SHARED", type);
        hatch.Color = new Color(21, 42, 84);
        hatch.PatternAngle = Math.PI / 2;
        hatch.PatternScale = 2;
        hatch.Pattern.Lines.Add(new DxfPattern.Line { BasePoint = new XY(0, 2), Offset = new XY(0, 4) });
        hatch.IsDouble = type == HatchPatternType.UserDefined;
        if (hatch.IsDouble)
            hatch.Pattern.Lines.Add(new DxfPattern.Line { Angle = Math.PI / 2, BasePoint = new XY(2, 0), Offset = new XY(-4, 0) });
        var drawing = Save(hatch);
        File.WriteAllText(Path.Combine(directory, "conflict.pat"), "*SHARED\n0,0,3,0,50\n");

        var readHatch = Assert.Single(DxfReader.Read(drawing).Entities.OfType<DxfHatch>());
        Assert.Equal(code, (int)readHatch.PatternType);
        Assert.Equal(hatch.IsDouble, readHatch.IsDouble);
        Assert.False(readHatch.IsSolid);

        var result = DXFLoader.Load(drawing, hatchPatternFiles: ["conflict.pat"]);
        using var scene = Assert.IsType<Scene>(result.Scene);
        Assert.Empty(result.Result.Issues);
        var segments = HatchSegments(scene);
        var color = Common.PackUnorm4x8(21, 42, 84, 255);
        Assert.Contains(segments, s => SegmentMatches(s, 0, 2, 20, 2) && s.Color == color);
        Assert.DoesNotContain(segments, s => s.Start.Y == 3 && s.End.Y == 3);
        Assert.Equal(hatch.IsDouble, segments.Any(s => SegmentMatches(s, 2, 0, 2, 24)));
    }

    [Theory]
    [InlineData(HatchPatternType.Predefined)]
    [InlineData(HatchPatternType.Custom)]
    public void PatHatchTransformsDefinitionsOnceAndPreservesDashPhaseThroughAHole(HatchPatternType type)
    {
        var hatch = MakeHatch("pAt_Test", type);
        hatch.Paths.Add(Rectangle(6, 10, 10, 12));
        hatch.PatternAngle = Math.PI / 2;
        hatch.PatternScale = 2;
        var origin = new ExtendedData([new ExtendedDataCoordinate(new XYZ(16, 0, 0))]);
        origin.AddControlStrings();
        hatch.ExtendedData.Add("ACAD", origin);
        var drawing = Save(hatch);
        File.WriteAllText(Path.Combine(directory, "primary.pat"),
            "; First library\n*PAT_TEST\n0,2,0,2,4,3,-2 ; vertical after rotation\n90,0,1,1,7,2,-2\n");
        var second = Path.Combine(directory, "secondary.pat");
        File.WriteAllText(second, "*PAT_TEST, conflicting definition\n0,0,0,0,40\n");

        var result = DXFLoader.Load(drawing, hatchPatternFiles: ["primary.pat", second]);
        using var scene = Assert.IsType<Scene>(result.Scene);
        Assert.Empty(result.Result.Issues);
        var segments = HatchSegments(scene);

        // Rotate and scale (2, 0) to (0, 4) and the repeat vector (2, 4) to (-8, 4).
        // With pattern origin (16, 0), the second line starts at (8, 8); its 6-unit dash
        // is cut by the hole at y=10 and y=12, and its 10-unit period resumes at y=18.
        Assert.Contains(segments, s => SegmentMatches(s, 8, 8, 8, 10));
        Assert.Contains(segments, s => SegmentMatches(s, 8, 12, 8, 14));
        Assert.Contains(segments, s => SegmentMatches(s, 8, 18, 8, 24));
        Assert.DoesNotContain(segments, s => Math.Abs(s.Start.X - 8) < 1e-4 && Math.Abs(s.End.X - 8) < 1e-4 &&
            Math.Min(s.Start.Y, s.End.Y) < 12 - 1e-4 && Math.Max(s.Start.Y, s.End.Y) > 10 + 1e-4);
        Assert.Contains(segments, s => SegmentMatches(s, 12, 14, 16, 14));
    }

    [Theory]
    [InlineData(HatchPatternType.UserDefined, "valid.pat", "embedded line definitions are unavailable")]
    [InlineData(HatchPatternType.Predefined, "missing.pat", "was not found")]
    [InlineData(HatchPatternType.Custom, "invalid.pat", "invalid number in column 3")]
    public void UnresolvedHatchReportsItsCauseAndDoesNotDrawAnOutline(HatchPatternType type, string patFile, string reason)
    {
        var hatch = MakeHatch("NEEDED", type);
        var drawing = Save(hatch);
        File.WriteAllText(Path.Combine(directory, "valid.pat"), "*NEEDED\n0,0,0,0,5\n");
        File.WriteAllText(Path.Combine(directory, "invalid.pat"), "*NEEDED\n0,0,NaN,0,5\n");
        var result = DXFLoader.Load(drawing, hatchPatternFiles: [patFile]);
        using var scene = Assert.IsType<Scene>(result.Scene);

        var issue = Assert.Single(result.Result.Issues);
        Assert.Equal(DxfLoadIssueKind.StyleDegraded, issue.Kind);
        Assert.Equal(hatch.Handle.ToString("X"), issue.EntityHandle);
        Assert.Contains("NEEDED", issue.Message);
        Assert.Contains(reason, issue.Message);
        Assert.Empty(scene.Vertices);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PatHatchInNestedInsertUsesLocalGeometryAndInheritedColors(bool withAttribute)
    {
        var byBlock = MakeHatch("GRID", HatchPatternType.Custom);
        byBlock.Color = Color.ByBlock;
        var cyan = new ACadSharp.Tables.Layer("PAT_CYAN") { Color = new Color(24, 156, 180) };
        var byLayer = MakeHatch("GRID", HatchPatternType.Predefined);
        byLayer.Layer = cyan;
        byLayer.Color = Color.ByLayer;
        var inner = new BlockRecord("InnerHatch");
        inner.Entities.Add(byBlock);
        inner.Entities.Add(byLayer);
        if (withAttribute)
        {
            inner.Entities.Add(new ACadSharp.Entities.AttributeDefinition
            {
                Tag = "PAT_LABEL",
                Value = "Hatch",
                Height = 1,
            });
        }
        var outer = new BlockRecord("OuterHatch");
        outer.Entities.Add(new Insert(inner) { InsertPoint = new XYZ(3, 4, 0), Color = Color.ByBlock });
        var insert = new Insert(outer)
        {
            InsertPoint = new XYZ(30, 5, 0),
            Rotation = Math.PI / 2,
            Color = new Color(220, 90, 30)
        };
        var drawing = Save(insert);
        File.WriteAllText(Path.Combine(directory, "grid.pat"), "*GRID\n0,0,0,0,5\n");

        var result = DXFLoader.Load(drawing, hatchPatternFiles: ["grid.pat"]);
        using var scene = Assert.IsType<Scene>(result.Scene);
        Assert.DoesNotContain(result.Result.Issues, issue => issue.EntityType == "HATCH");
        var segments = HatchSegments(scene);
        // Local y=5 followed by the nested translation, then a 90-degree rotation
        // and the outer translation: (x,5) -> (x+3,9) -> (21,x+8).
        Assert.Contains(segments, s => SegmentMatches(s, 21, 8, 21, 28) &&
            s.Color == Common.PackUnorm4x8(220, 90, 30, 255));
        Assert.Contains(segments, s => SegmentMatches(s, 21, 8, 21, 28) &&
            s.Color == Common.PackUnorm4x8(24, 156, 180, 255));
    }

    [SkippableFact]
    public void SampleLineHatchRetainsItsDirectionAndSpacing()
    {
        TestAssets.SkipUnlessSampleAvailable();
        var result = DXFLoader.Load(SamplePath);
        using var scene = Assert.IsType<Scene>(result.Scene);
        var segments = HatchSegments(scene, "240");
        Assert.True(segments.Count >= 2);
        Assert.All(segments, s =>
        {
            var delta = s.End - s.Start;
            Assert.InRange(Math.Abs(delta.Y - delta.X), 0f, 0.001f);
        });

        // DXF 53 is 45 degrees and offsets 45/46 are (-2.245064..., 2.245064...).
        // Their projection on the unit normal (-1, 1) / sqrt(2) is 3.175.
        var stations = segments.Select(s => (s.Start.Y - s.Start.X) / Math.Sqrt(2))
            .DistinctBy(s => Math.Round(s, 3)).Order().ToArray();
        Assert.True(stations.Length >= 2);
        Assert.All(stations.Zip(stations.Skip(1), (a, b) => b - a),
            spacing => Assert.InRange(spacing, 3.174, 3.176));
        Assert.DoesNotContain(result.Result.Issues, issue => issue.EntityHandle == "240");
    }

    [Fact]
    public void ViewportChangesOnlyUpdateTheRayInADrawingWithAPatHatch()
    {
        var hatch = MakeHatch("GRID", HatchPatternType.Custom);
        var ray = new Ray(new XYZ(1, 1, 0), XYZ.AxisX);
        var drawing = Save(hatch, ray);
        var pat = Path.Combine(directory, "grid.pat");
        File.WriteAllText(pat, "*GRID\n0,0,0,0,5\n");
        var result = DXFLoader.Load(drawing, hatchPatternFiles: ["grid.pat"]);
        using var scene = Assert.IsType<Scene>(result.Scene);
        var hatchHandle = hatch.Handle.ToString("X");
        var expected = HatchSegments(scene, hatchHandle).ToArray();
        Assert.NotEmpty(expected);
        File.Delete(pat);

        var changed = new List<SceneGeometry>();
        var wide = new ViewFrustum(OpenTkAdapter.FromOpenTk(GpuMatrix4.CreateOrthographicOffCenter(-5, 25, -5, 25, -20, 20)));
        var moved = new ViewFrustum(OpenTkAdapter.FromOpenTk(GpuMatrix4.CreateOrthographicOffCenter(5, 15, -5, 15, -20, 20)));
        Assert.False(scene.UpdateInfiniteLineGeometry(wide, changed).CapacityGrew);
        Assert.True(Assert.Single(changed).InfiniteLine.HasValue);
        scene.UpdateInfiniteLineGeometry(wide, changed);
        Assert.Empty(changed);
        Assert.False(scene.UpdateInfiniteLineGeometry(moved, changed).CapacityGrew);
        Assert.True(Assert.Single(changed).InfiniteLine.HasValue);
        Assert.Equal(expected, HatchSegments(scene, hatchHandle).ToArray());
    }

    [SkippableTheory]
    [InlineData("BD9", "INVSPHERICAL", 0xF4D143, 0.0, 1.0, false)]
    [InlineData("BDA", "HEMISPHERICAL", 0xB0BAD8, Math.PI / 4, 0.0, true)]
    public void SampleHatchGradientPreservesExplicitStopsAndReportsSolidDisplay(
        string handle, string name, int secondColor, double angle, double shift, bool singleColor)
    {
        TestAssets.SkipUnlessSampleAvailable();
        var original = Assert.Single(DxfReader.Read(SamplePath).Entities.OfType<DxfHatch>(),
            h => h.Handle.ToString("X") == handle);
        var clone = Assert.IsType<DxfHatch>(original.Clone());
        var drawing = Save(clone);
        var roundTripped = Assert.Single(DxfReader.Read(drawing).Entities.OfType<DxfHatch>());

        foreach (var hatch in new[] { original, clone, roundTripped })
        {
            var gradient = hatch.GradientColor;
            Assert.True(hatch.IsSolid);
            Assert.True(gradient.Enabled);
            Assert.Equal(name, gradient.Name);
            Assert.Equal(angle, gradient.Angle, 10);
            Assert.Equal(shift, gradient.Shift);
            Assert.Equal(singleColor, gradient.IsSingleColorGradient);
            Assert.Collection(gradient.Colors,
                color => AssertGradientStop(color, 0, 0x4C5F99),
                color => AssertGradientStop(color, 1, secondColor));
        }

        var result = DXFLoader.Load(drawing);
        using var scene = Assert.IsType<Scene>(result.Scene);
        Assert.Empty(result.Result.Issues);

        var gradientMesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
            mesh => mesh.primitiveType == GeometryPrimitive.Triangles &&
                    mesh.EntityRanges.Any(range => range.Entity.Handle == clone.Handle.ToString("X")));
        Assert.Equal(GeometryRenderRole.Fill2D, gradientMesh.RenderState.Role);
        Assert.Equal(GeometryEdgePolicy.Suppress, gradientMesh.RenderState.EdgePolicy);
        Assert.InRange(gradientMesh.RenderState.TextureIndex, 0, scene.ImageTextures.Count - 1);
        var texture = scene.ImageTextures[gradientMesh.RenderState.TextureIndex];
        Assert.Equal(256, texture.Width);
        Assert.Equal(256, texture.Height);
        var center = Pixel(texture.Pixels, texture.Width, 128, 128);
        var outer = Pixel(texture.Pixels, texture.Width, 255, 128);
        if (name == "INVSPHERICAL")
        {
            var shiftedCenter = Pixel(texture.Pixels, texture.Width, 64, 192);
            var topLeftCorner = Pixel(texture.Pixels, texture.Width, 0, 255);
            AssertColorNear(shiftedCenter, 0x4C5F99, 3);
            Assert.True((topLeftCorner >> 16 & 255) > (shiftedCenter >> 16 & 255) + 40,
                "The top-left corner must already fade away from the (0.25, 0.75) shifted focal center.");
            Assert.InRange((int)(center >> 16 & 255), 140, 190);
            AssertColorNear(outer, secondColor, 3);
        }
        else
        {
            var bottomPole = Pixel(texture.Pixels, texture.Width, 128, 0);
            var topEdge = Pixel(texture.Pixels, texture.Width, 128, 255);
            AssertColorNear(bottomPole, secondColor, 3);
            AssertColorNear(topEdge, 0x4C5F99, 3);
            Assert.True((center >> 16 & 255) > ((0x4C + (secondColor >> 16 & 255)) / 2),
                "HEMISPHERICAL center must curve toward the bright pole rather than fading linearly.");
            var vertices = Enumerable.Range(gradientMesh.vertexOffset, (int)gradientMesh.vertexCount)
                .Select(index => scene.Vertices[index])
                .ToArray();
            var bottomRight = vertices.OrderByDescending(v => v.Position.X - v.Position.Y).First();
            var topLeft = vertices.OrderByDescending(v => v.Position.Y - v.Position.X).First();
            Assert.InRange(bottomRight.TexCoord.X, 0.49f, 0.51f);
            Assert.InRange(bottomRight.TexCoord.Y, 0.0f, 0.01f);
            Assert.InRange(topLeft.TexCoord.X, 0.49f, 0.51f);
            Assert.InRange(topLeft.TexCoord.Y, 0.99f, 1.0f);
        }
    }

    [Fact]
    public void GradientAngleRotatesHatchUvsWithoutDuplicatingTextures()
    {
        var unrotated = GradientHatch("HEMISPHERICAL", centered: true);
        unrotated.GradientColor.Angle = 0;
        var rotated = GradientHatch("HEMISPHERICAL", centered: true);
        rotated.GradientColor.Angle = Math.PI / 2;
        var drawing = Save(unrotated, rotated);

        var outcome = DXFLoader.Load(drawing);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.Single(scene.ImageTextures);

        var rotatedMesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
            mesh => mesh.primitiveType == GeometryPrimitive.Triangles &&
                    mesh.EntityRanges.Any(range => range.Entity.Handle == rotated.Handle.ToString("X")));
        var vertices = Enumerable.Range(rotatedMesh.vertexOffset, (int)rotatedMesh.vertexCount)
            .Select(index => scene.Vertices[index])
            .ToArray();
        // Rotating a bottom-pole (0.5, 0) hemisphere by +90 degrees CCW places the pole along the right edge (max X).
        var rightEdge = vertices.Where(v => v.Position.X > 19.9f).ToArray();
        var leftEdge = vertices.Where(v => v.Position.X < 0.1f).ToArray();
        Assert.NotEmpty(rightEdge);
        Assert.NotEmpty(leftEdge);
        Assert.All(rightEdge, v => Assert.InRange(v.TexCoord.Y, 0.0f, 0.01f));
        Assert.All(leftEdge, v => Assert.InRange(v.TexCoord.Y, 0.99f, 1.0f));
    }

    [Fact]
    public void GradientHatchOnNonDefaultOcsNormalProjectsUvsInOcsPlane()
    {
        var hatch = GradientHatch("HEMISPHERICAL", centered: true);
        hatch.Normal = new XYZ(0, 1, 0);
        var drawing = Save(hatch);

        var outcome = DXFLoader.Load(drawing);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        var mesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
            candidate => candidate.primitiveType == GeometryPrimitive.Triangles &&
                         candidate.RenderState.TextureIndex >= 0);
        var uvs = Enumerable.Range(mesh.vertexOffset, (int)mesh.vertexCount)
            .Select(index => scene.Vertices[index].TexCoord)
            .ToArray();
        Assert.Equal(0f, uvs.Min(uv => uv.X), 3);
        Assert.Equal(1f, uvs.Max(uv => uv.X), 3);
        Assert.Equal(0f, uvs.Min(uv => uv.Y), 3);
        Assert.Equal(1f, uvs.Max(uv => uv.Y), 3);
    }

    [Fact]
    public void GradientHatchTessellationPreservesSubMillimeterRtcGeometry()
    {
        var hatch = GradientHatch("LINEAR", centered: true);
        var left = 50_000_000.0;
        var bottom = 30_000_000.0;
        var pathVertices = new[]
        {
            new Vertex2D(new XYZ(left, bottom, 0)),
            new Vertex2D(new XYZ(left + 0.25, bottom, 0)),
            new Vertex2D(new XYZ(left + 0.25, bottom + 0.25, 0)),
            new Vertex2D(new XYZ(left, bottom + 0.25, 0))
        };
        hatch.Paths =
        [
            new HatchBoundaryPath([new DxfTestPolyline2D(pathVertices, true)])
        ];
        var drawing = Save(hatch);
        var outcome = DXFLoader.Load(drawing);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.True(scene.HasOriginOffset);
        Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
        Assert.Empty(outcome.Result.Issues);
        var mesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
            candidate => candidate.primitiveType == GeometryPrimitive.Triangles);
        Assert.Equal(0.25f, mesh.AABB.Size().X, 4);
        Assert.Equal(0.25f, mesh.AABB.Size().Y, 4);
        Assert.All(scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount), vertex =>
        {
            Assert.InRange(vertex.Position.X, -1e-4f, 0.2501f);
            Assert.InRange(vertex.Position.Y, -1e-4f, 0.2501f);
        });
    }

    [Fact]
    public void HatchGradientShiftOptionsConfigureTheOffsetAndSeparateTextureCacheEntries()
    {
        var shifted = GradientHatch("INVSPHERICAL", centered: false);
        var centered = GradientHatch("INVSPHERICAL", centered: true);
        var drawing = Save(shifted, centered);
        var options = new HatchGradientShiftOptions(centeredPosition: 0.5, maximumOffsetFraction: 0.25);

        var outcome = DXFLoader.Load(drawing, gradientShiftOptions: options);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.Empty(outcome.Result.Issues);
        Assert.Equal(2, scene.ImageTextures.Count);
        var meshes = scene.Layers.SelectMany(layer => layer.Drawables)
            .Where(mesh => mesh.RenderState.TextureIndex >= 0 && mesh.primitiveType == GeometryPrimitive.Triangles)
            .ToArray();
        Assert.Equal(2, meshes.Length);
        var shiftedMesh = Assert.Single(meshes,
            mesh => mesh.EntityRanges.Any(range => range.Entity.Handle == shifted.Handle.ToString("X")));
        var centeredMesh = Assert.Single(meshes,
            mesh => mesh.EntityRanges.Any(range => range.Entity.Handle == centered.Handle.ToString("X")));
        Assert.NotEqual(shiftedMesh.RenderState.TextureIndex, centeredMesh.RenderState.TextureIndex);

        var shiftedTexture = scene.ImageTextures[shiftedMesh.RenderState.TextureIndex];
        var centeredTexture = scene.ImageTextures[centeredMesh.RenderState.TextureIndex];
        AssertColorNear(Pixel(shiftedTexture.Pixels, shiftedTexture.Width, 64, 192), 0x4C5F99, 3);
        AssertColorNear(Pixel(shiftedTexture.Pixels, shiftedTexture.Width, 192, 64), 0xB0BAD8, 20);
        AssertColorNear(Pixel(centeredTexture.Pixels, centeredTexture.Width, 128, 128), 0x4C5F99, 3);
    }

    [Fact]
    public void InvertedSphericalGradientUsesConfiguredHermiteTangentsForRadialColorProgress()
    {
        Assert.NotNull(typeof(HatchGradientShiftOptions).GetConstructor([typeof(double), typeof(double)]));
        var hatch = GradientHatch("INVSPHERICAL", centered: true);
        var drawing = Save(hatch);
        var custom = DXFLoader.Load(
            drawing,
            gradientShiftOptions: new HatchGradientShiftOptions(
                centeredPosition: 0.5,
                maximumOffsetFraction: 0.25,
                radialStartTangent: 0.2,
                radialEndTangent: 2.0));
        var autoCadDefault = DXFLoader.Load(drawing);
        using var customScene = Assert.IsType<Scene>(custom.Scene);
        using var defaultScene = Assert.IsType<Scene>(autoCadDefault.Scene);
        var customTexture = Assert.Single(customScene.ImageTextures);
        var defaultTexture = Assert.Single(defaultScene.ImageTextures);

        const int sampleX = 192;
        const int sampleY = 128;
        var r = Math.Sqrt(
            Math.Pow((sampleX + 0.5) / defaultTexture.Width - 0.5, 2) +
            Math.Pow((sampleY + 0.5) / defaultTexture.Height - 0.5, 2)) / 0.5;
        var expectedAmount = 1.0 - Math.Cos(Math.PI * 0.5 * Math.Clamp(r, 0.0, 1.0));
        var expectedRed = (int)Math.Round(76 + (176 - 76) * expectedAmount, MidpointRounding.AwayFromZero);
        var customRed = (byte)(Pixel(customTexture.Pixels, customTexture.Width, sampleX, sampleY) >> 16);
        var defaultRed = (byte)(Pixel(defaultTexture.Pixels, defaultTexture.Width, sampleX, sampleY) >> 16);
        Assert.Equal(expectedRed, defaultRed);
        Assert.NotEqual(defaultRed, customRed);
        Assert.InRange((byte)(Pixel(defaultTexture.Pixels, defaultTexture.Width, 128, 128) >> 16), (byte)76, (byte)78);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new HatchGradientShiftOptions(
                centeredPosition: 0.5,
                maximumOffsetFraction: 0.45,
                radialStartTangent: 2,
                radialEndTangent: 1.1));
    }

    private static uint Pixel(byte[] rgba, int width, int x, int y)
    {
        var index = (y * width + x) * 4;
        return (uint)(rgba[index] << 16 | rgba[index + 1] << 8 | rgba[index + 2]);
    }

    private static void AssertColorNear(uint actual, int expected, int tolerance)
    {
        Assert.InRange(Math.Abs((int)(actual >> 16 & 255) - (expected >> 16 & 255)), 0, tolerance);
        Assert.InRange(Math.Abs((int)(actual >> 8 & 255) - (expected >> 8 & 255)), 0, tolerance);
        Assert.InRange(Math.Abs((int)(actual & 255) - (expected & 255)), 0, tolerance);
    }

    [Fact]
    public void HatchGradientUsesAciForAStopWithoutTrueColor()
    {
        var hatch = MakeHatch("SOLID", HatchPatternType.Predefined);
        hatch.IsSolid = true;
        hatch.GradientColor = new HatchGradientPattern("LINEAR")
        {
            Enabled = true,
            Colors =
            [
                new GradientColor { Value = 0, Color = new Color(5) },
                new GradientColor { Value = 1, Color = new Color(17, 34, 51) }
            ]
        };
        var read = Assert.Single(DxfReader.Read(Save(hatch)).Entities.OfType<DxfHatch>());
        Assert.Collection(read.GradientColor.Colors,
            stop =>
            {
                Assert.False(stop.Color.IsTrueColor);
                Assert.Equal(5, stop.Color.Index);
            },
            stop => AssertGradientStop(stop, 1, 0x112233));
    }

    [Fact]
    public void GradientInAnExplodedAttributedBlockKeepsItsTextureInTheDrawingScene()
    {
        var blockGradient = GradientHatch("HEMISPHERICAL", centered: false);
        blockGradient.IsSolid = false;
        var nestedBlock = new BlockRecord("GradientNestedBlock");
        nestedBlock.Entities.Add(blockGradient);
        var block = new BlockRecord("GradientAttributeBlock");
        block.Entities.Add(new Insert(nestedBlock) { InsertPoint = new XYZ(5, 0, 0) });
        block.Entities.Add(new DxfTestAttributeDefinition("LABEL"));
        var insert = new Insert(block) { InsertPoint = new XYZ(25, 10, 0) };
        var modelSpaceGradient = GradientHatch("HEMISPHERICAL", centered: false);
        var drawing = Save(document =>
        {
            document.BlockRecords.Add(nestedBlock);
            document.BlockRecords.Add(block);
            document.Entities.Add(insert);
            document.Entities.Add(modelSpaceGradient);
        });
        var readDocument = DxfReader.Read(drawing);
        var readBlock = Assert.Single(readDocument.BlockRecords, item => item.Name == "GradientAttributeBlock");
        var readNestedBlock = Assert.Single(readDocument.BlockRecords, item => item.Name == "GradientNestedBlock");
        Assert.Single(readNestedBlock.Entities.OfType<DxfHatch>());
        Assert.Single(readBlock.Entities.OfType<Insert>());
        Assert.Single(readBlock.AttributeDefinitions);

        var outcome = DXFLoader.Load(
            drawing,
            gradientShiftOptions: new HatchGradientShiftOptions(centeredPosition: 0.5, maximumOffsetFraction: 0.25));
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.Single(scene.ImageTextures);
        var texture = scene.ImageTextures[0];
        // AutoCAD 2026 places the shifted HEMISPHERICAL pole at the bottom-left corner (0, 0).
        AssertColorNear(Pixel(texture.Pixels, texture.Width, 0, 0), 0xB0BAD8, 3);
        AssertColorNear(Pixel(texture.Pixels, texture.Width, 255, 255), 0x4C5F99, 3);
        var meshes = scene.Layers.SelectMany(layer => layer.Drawables)
            .Where(mesh => mesh.primitiveType == GeometryPrimitive.Triangles &&
                           mesh.RenderState.TextureIndex >= 0 &&
                           mesh.EntityRanges.Count > 0)
            .ToArray();
        Assert.Equal(2, meshes.Length);
        Assert.All(meshes, mesh => Assert.Equal(0, mesh.RenderState.TextureIndex));
    }

    [Fact]
    public void UnsupportedGradientFamilyUsesItsFirstColorAndReportsDegradation()
    {
        var hatch = GradientHatch("UNKNOWN_PROFILE", centered: true);
        var drawing = Save(hatch);
        var result = DXFLoader.Load(drawing);
        using var scene = Assert.IsType<Scene>(result.Scene);

        var issue = Assert.Single(result.Result.Issues);
        Assert.Equal(DxfLoadIssueKind.StyleDegraded, issue.Kind);
        Assert.Equal(hatch.Handle.ToString("X"), issue.EntityHandle);
        Assert.Contains("UNKNOWN_PROFILE", issue.Message);
        Assert.Contains("solid color", issue.Message);
        var mesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
            candidate => candidate.primitiveType == GeometryPrimitive.Triangles &&
                         candidate.EntityRanges.Any(range => range.Entity.Handle == hatch.Handle.ToString("X")));
        Assert.Equal(-1, mesh.RenderState.TextureIndex);
        Assert.Equal(Common.PackUnorm4x8(76, 95, 153, 255),
            scene.InstanceAttributes[(int)mesh.firstInstance].Color);
    }

    [Theory]
    [InlineData("LINEAR", 0.0)]
    [InlineData("LINEAR", 1.0)]
    [InlineData("CYLINDER", 0.0)]
    [InlineData("CYLINDER", 1.0)]
    [InlineData("INVCYLINDER", 0.0)]
    [InlineData("INVCYLINDER", 1.0)]
    [InlineData("SPHERICAL", 0.0)]
    [InlineData("SPHERICAL", 1.0)]
    [InlineData("INVSPHERICAL", 0.0)]
    [InlineData("INVSPHERICAL", 1.0)]
    [InlineData("HEMISPHERICAL", 0.0)]
    [InlineData("HEMISPHERICAL", 1.0)]
    [InlineData("INVHEMISPHERICAL", 0.0)]
    [InlineData("INVHEMISPHERICAL", 1.0)]
    [InlineData("CURVED", 0.0)]
    [InlineData("CURVED", 1.0)]
    [InlineData("INVCURVED", 0.0)]
    [InlineData("INVCURVED", 1.0)]
    public void AllNineAutoCadGradientProfilesRenderWithoutDegradation(string profile, double shift)
    {
        var hatch = new DxfHatch
        {
            Pattern = new DxfPattern("SOLID"),
            PatternType = HatchPatternType.Predefined,
            IsSolid = true,
            Paths = [Rectangle(0, 0, 100, 100)],
            GradientColor = new HatchGradientPattern(profile)
            {
                Enabled = true,
                Shift = shift,
                Colors =
                [
                    new GradientColor { Value = 0, Color = new Color(255, 0, 0) },
                    new GradientColor { Value = 1, Color = new Color(0, 0, 255) }
                ]
            }
        };
        var outcome = DXFLoader.Load(Save(hatch));
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
        Assert.Empty(outcome.Result.Issues);
        var texture = Assert.Single(scene.ImageTextures);
        Assert.Equal(256, texture.Width);
        Assert.Equal(256, texture.Height);

        var center = Pixel(texture.Pixels, texture.Width, 128, 128);
        var left = Pixel(texture.Pixels, texture.Width, 0, 128);
        var right = Pixel(texture.Pixels, texture.Width, 255, 128);
        switch (profile)
        {
            case "LINEAR":
                AssertColorNear(left, 0xFF0000, 3);
                AssertColorNear(right, 0x0000FF, 3);
                if (shift == 0)
                    AssertColorNear(center, 0x7F0080, 3);
                else
                    AssertColorNear(Pixel(texture.Pixels, texture.Width, 77, 128), 0x7F0080, 6);
                break;
            case "CYLINDER":
                AssertColorNear(left, 0xFF0000, 6);
                AssertColorNear(right, 0xFF0000, 6);
                AssertColorNear(Pixel(texture.Pixels, texture.Width, shift == 0 ? 128 : 77, 128), 0x0000FF, 4);
                break;
            case "INVCYLINDER":
                AssertColorNear(left, 0x0000FF, 6);
                AssertColorNear(right, 0x0000FF, 6);
                AssertColorNear(Pixel(texture.Pixels, texture.Width, shift == 0 ? 128 : 77, 128), 0xFF0000, 4);
                break;
            case "SPHERICAL":
                AssertColorNear(Pixel(texture.Pixels, texture.Width, shift == 0 ? 128 : 64, shift == 0 ? 128 : 192), 0x0000FF, 4);
                break;
            case "INVSPHERICAL":
                AssertColorNear(Pixel(texture.Pixels, texture.Width, shift == 0 ? 128 : 64, shift == 0 ? 128 : 192), 0xFF0000, 4);
                break;
            case "HEMISPHERICAL":
                AssertColorNear(Pixel(texture.Pixels, texture.Width, shift == 0 ? 128 : 0, 0), 0x0000FF, 4);
                break;
            case "INVHEMISPHERICAL":
                AssertColorNear(Pixel(texture.Pixels, texture.Width, shift == 0 ? 128 : 0, 0), 0xFF0000, 4);
                break;
            case "CURVED":
                AssertColorNear(Pixel(texture.Pixels, texture.Width, shift == 0 ? 128 : 64, 0), 0x0000FF, 4);
                break;
            case "INVCURVED":
                AssertColorNear(Pixel(texture.Pixels, texture.Width, shift == 0 ? 128 : 64, 0), 0xFF0000, 4);
                break;
        }
    }

    [Fact]
    public void GradientShiftUsesAutoCadBinaryThresholdAndSharesShiftedTexture()
    {
        DxfHatch Make(double shift)
        {
            var h = GradientHatch("INVSPHERICAL", centered: true);
            h.GradientColor.Shift = shift;
            return h;
        }

        var unshifted = Make(0.0);
        var s001 = Make(0.01);
        var s050 = Make(0.5);
        var s100 = Make(1.0);
        var outcome = DXFLoader.Load(Save(unshifted, s001, s050, s100));
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
        Assert.Empty(outcome.Result.Issues);
        Assert.Equal(2, scene.ImageTextures.Count);

        int TexIndex(DxfHatch h) => Assert.Single(
            scene.Layers.SelectMany(l => l.Drawables),
            m => m.primitiveType == GeometryPrimitive.Triangles &&
                 m.EntityRanges.Any(r => r.Entity.Handle == h.Handle.ToString("X"))).RenderState.TextureIndex;

        Assert.NotEqual(TexIndex(unshifted), TexIndex(s001));
        Assert.Equal(TexIndex(s001), TexIndex(s050));
        Assert.Equal(TexIndex(s050), TexIndex(s100));
    }

    [Fact]
    public void NonSquareGradientUsesIsotropicUvsForSphericalAndStretchedUvsForLinear()
    {
        DxfHatch MakeRect(string name) => new()
        {
            Pattern = new DxfPattern("SOLID"),
            PatternType = HatchPatternType.Predefined,
            IsSolid = true,
            Paths = [Rectangle(0, 0, 200, 100)],
            GradientColor = new HatchGradientPattern(name)
            {
                Enabled = true,
                Shift = 0,
                Colors =
                [
                    new GradientColor { Value = 0, Color = new Color(255, 0, 0) },
                    new GradientColor { Value = 1, Color = new Color(0, 0, 255) }
                ]
            }
        };

        var spherical = MakeRect("INVSPHERICAL");
        var linear = MakeRect("LINEAR");
        var curved = MakeRect("CURVED");
        var outcome = DXFLoader.Load(Save(spherical, linear, curved));
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
        Assert.Empty(outcome.Result.Issues);

        Vec2[] Uvs(DxfHatch h)
        {
            var mesh = Assert.Single(
                scene.Layers.SelectMany(l => l.Drawables),
                m => m.primitiveType == GeometryPrimitive.Triangles &&
                     m.EntityRanges.Any(r => r.Entity.Handle == h.Handle.ToString("X")));
            return Enumerable.Range(mesh.vertexOffset, (int)mesh.vertexCount)
                .Select(i => scene.Vertices[i].TexCoord)
                .ToArray();
        }

        var sphUvs = Uvs(spherical);
        Assert.InRange(sphUvs.Min(uv => uv.X), -0.001f, 0.001f);
        Assert.InRange(sphUvs.Max(uv => uv.X), 0.999f, 1.001f);
        Assert.InRange(sphUvs.Min(uv => uv.Y), 0.249f, 0.251f);
        Assert.InRange(sphUvs.Max(uv => uv.Y), 0.749f, 0.751f);

        foreach (var stretched in new[] { linear, curved })
        {
            var uvs = Uvs(stretched);
            Assert.InRange(uvs.Min(uv => uv.X), -0.001f, 0.001f);
            Assert.InRange(uvs.Max(uv => uv.X), 0.999f, 1.001f);
            Assert.InRange(uvs.Min(uv => uv.Y), -0.001f, 0.001f);
            Assert.InRange(uvs.Max(uv => uv.Y), 0.999f, 1.001f);
        }
    }

    [Fact]
    public void TwoColorGradientWithNonZeroOneStopsRendersEdgeToEdge()
    {
        var hatch = new DxfHatch
        {
            Pattern = new DxfPattern("SOLID"),
            PatternType = HatchPatternType.Predefined,
            IsSolid = true,
            Paths = [Rectangle(0, 0, 100, 100)],
            GradientColor = new HatchGradientPattern("LINEAR")
            {
                Enabled = true,
                Colors =
                [
                    new GradientColor { Value = 0.25, Color = new Color(255, 0, 0) },
                    new GradientColor { Value = 0.75, Color = new Color(0, 0, 255) }
                ]
            }
        };
        var outcome = DXFLoader.Load(Save(hatch));
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
        Assert.Empty(outcome.Result.Issues);
        var texture = Assert.Single(scene.ImageTextures);
        AssertColorNear(Pixel(texture.Pixels, texture.Width, 0, 128), 0xFF0000, 3);
        AssertColorNear(Pixel(texture.Pixels, texture.Width, 128, 128), 0x7F0080, 3);
        AssertColorNear(Pixel(texture.Pixels, texture.Width, 255, 128), 0x0000FF, 3);
    }
    private static ACadSharp.Entities.Hatch GradientHatch(string name, bool centered)
    {
        var hatch = new ACadSharp.Entities.Hatch
        {
            Pattern = new DxfPattern("SOLID"),
            PatternType = HatchPatternType.Predefined,
            IsSolid = true,
            Paths = [Rectangle(0, 0, 20, 20)],
            GradientColor = new HatchGradientPattern(name)
            {
                Enabled = true,
                Shift = centered ? 0 : 1,
                Colors =
                [
                    new GradientColor { Value = 0, Color = new ACadSharp.Color(76, 95, 153) },
                    new GradientColor { Value = 1, Color = new ACadSharp.Color(176, 186, 216) }
                ]
            }
        };
        return hatch;
    }

    private static void AssertGradientStop(GradientColor stop, double position, int rgb)
    {
        Assert.Equal(position, stop.Value);
        Assert.True(stop.Color.IsTrueColor);
        Assert.Equal(rgb, stop.Color.R << 16 | stop.Color.G << 8 | stop.Color.B);
    }

    private static string SamplePath => TestAssets.SampleDxfPath!;

    private string Save(params Entity[] entities)
        => Save(document =>
        {
            foreach (var entity in entities)
                document.Entities.Add(entity);
        });

    private string Save(Action<CadDocument> configure)
    {
        var doc = new CadDocument(ACadVersion.AC1032);
        configure(doc);
        var path = Path.Combine(directory, $"{Guid.NewGuid():N}.dxf");
        DxfWriter.Write(path, doc);
        return path;
    }

    private static DxfHatch MakeHatch(string name, HatchPatternType type) => new()
    {
        Pattern = new DxfPattern(name),
        PatternType = type,
        PatternScale = 1,
        Paths = [Rectangle(0, 0, 20, 24)]
    };

    private static DxfHatch.BoundaryPath Rectangle(double minX, double minY, double maxX, double maxY) =>
        new HatchBoundaryPath([new DxfTestPolyline2D(
            [new XY(minX, minY), new XY(maxX, minY), new XY(maxX, maxY), new XY(minX, maxY)], true)]);

    [Fact]
    public void DenseHatchExceedingOld1024LimitLoadsCompletelyWithDefaultLimit()
    {
        var hatch = new DxfHatch
        {
            Pattern = new DxfPattern("DENSE_LINES"),
            PatternType = HatchPatternType.UserDefined,
            PatternScale = 1,
            Paths = [Rectangle(0, 0, 10, 2001)]
        };
        hatch.Pattern.Lines.Add(new DxfPattern.Line { BasePoint = new XY(0, 0.5), Offset = new XY(0, 1) });
        var drawing = Save(hatch);

        var outcome = DXFLoader.Load(drawing);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
        Assert.Empty(outcome.Result.Issues);
        Assert.Equal(2001, HatchSegments(scene, hatch.Handle.ToString("X")).Count);
    }

    [Fact]
    public void DiagonalThinStripHatchProjectsActualContourVerticesInsteadOfAabbCorners()
    {
        const double length = 2000;
        const double width = 2;
        var invSqrt2 = 1.0 / Math.Sqrt(2.0);
        // Thin strip tilted 45 degrees: AABB diagonal spans ~1414 units normal to the lines,
        // whereas actual contour vertex projection onto the normal spans only 2 units.
        var p0 = new XY(0, 0);
        var p1 = new XY(length * invSqrt2, length * invSqrt2);
        var p2 = new XY(p1.X - width * invSqrt2, p1.Y + width * invSqrt2);
        var p3 = new XY(-width * invSqrt2, width * invSqrt2);
        var hatch = new DxfHatch
        {
            Pattern = new DxfPattern("DIAG_STRIP"),
            PatternType = HatchPatternType.UserDefined,
            PatternAngle = Math.PI / 4,
            PatternScale = 1,
            Paths = [new HatchBoundaryPath([new DxfTestPolyline2D([p0, p1, p2, p3], true)])]
        };
        hatch.Pattern.Lines.Add(new DxfPattern.Line
        {
            Angle = Math.PI / 4,
            BasePoint = new XY(-0.5 * invSqrt2, 0.5 * invSqrt2),
            Offset = new XY(-0.5 * invSqrt2, 0.5 * invSqrt2)
        });
        var drawing = Save(hatch);

        var outcome = DXFLoader.Load(drawing, maxHatchPatternSegments: 100);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
        Assert.Empty(outcome.Result.Issues);
        var segments = HatchSegments(scene, hatch.Handle.ToString("X"));
        Assert.InRange(segments.Count, 3, 4);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HatchPatternRespectsConfiguredMaxHatchPatternSegmentsInModelAndNestedBlocks(bool nestedBlock)
    {
        var hatch = new DxfHatch
        {
            Pattern = new DxfPattern("LIMITED_LINES"),
            PatternType = HatchPatternType.UserDefined,
            PatternScale = 1,
            Paths = [Rectangle(0, 0, 10, 301)]
        };
        hatch.Pattern.Lines.Add(new DxfPattern.Line { BasePoint = new XY(0, 0.5), Offset = new XY(0, 1) });

        string drawing;
        if (nestedBlock)
        {
            var inner = new BlockRecord("InnerLimitedHatch");
            inner.Entities.Add(hatch);
            var outer = new BlockRecord("OuterLimitedHatch");
            outer.Entities.Add(new Insert(inner));
            drawing = Save(document =>
            {
                document.BlockRecords.Add(inner);
                document.BlockRecords.Add(outer);
                document.Entities.Add(new Insert(outer));
            });
        }
        else
        {
            drawing = Save(hatch);
        }

        var outcome = DXFLoader.Load(drawing, maxHatchPatternSegments: 150);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.Equal(DxfLoadStatus.PartialSuccess, outcome.Result.Status);
        var issue = Assert.Single(outcome.Result.Issues);
        Assert.Equal(DxfLoadIssueKind.StyleDegraded, issue.Kind);
        Assert.Contains("150-segment limit", issue.Message);
        Assert.Equal(150, HatchSegments(scene).Count);
    }

    [Theory]
    [InlineData(99)]
    [InlineData(10_000_001)]
    public void MaxHatchPatternSegmentsRejectsValuesOutsideAutoCadRange(int invalidLimit)
    {
        var hatch = MakeHatch("SOLID", HatchPatternType.Predefined);
        hatch.IsSolid = true;
        var drawing = Save(hatch);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            DXFLoader.Load(drawing, maxHatchPatternSegments: invalidLimit));
    }

    [Theory]
    [InlineData(HatchPatternType.Predefined)]
    [InlineData(HatchPatternType.Custom)]
    public void RuntimePatternsDirectoryProvidesPatternsAfterConfiguredFiles(HatchPatternType type)
    {
        var patternName = $"RUNTIME_PAT_{Guid.NewGuid():N}";
        var fileName = $"cadviewer-runtime-{Guid.NewGuid():N}.pat";
        var hatch = MakeHatch(patternName, type);
        var inner = new BlockRecord($"RuntimePatBlock_{Guid.NewGuid():N}");
        inner.Entities.Add(MakeHatch(patternName, type));
        var insert = new Insert(inner) { InsertPoint = new XYZ(30, 0, 0) };
        var drawing = Save(hatch, insert);
        var overrideFile = Path.Combine(directory, $"override-{Guid.NewGuid():N}.pat");
        File.WriteAllText(overrideFile, $"*{patternName}\n0,0,0,0,10\n");

        WithRuntimePattern(fileName, runtimePattern =>
        {
            File.WriteAllText(runtimePattern, $"*{patternName}\n0,0,0,0,5\n");

            var fromRuntime = DXFLoader.Load(drawing);
            using (var scene = Assert.IsType<Scene>(fromRuntime.Scene))
            {
                Assert.Equal(DxfLoadStatus.Success, fromRuntime.Result.Status);
                Assert.Empty(fromRuntime.Result.Issues);
                var segments = HatchSegments(scene);
                Assert.Contains(segments, s => SegmentMatches(s, 0, 5, 20, 5));
                Assert.Contains(segments, s => SegmentMatches(s, 30, 5, 50, 5));
            }

            var overridden = DXFLoader.Load(drawing, hatchPatternFiles: [overrideFile]);
            using (var scene = Assert.IsType<Scene>(overridden.Scene))
            {
                Assert.Equal(DxfLoadStatus.Success, overridden.Result.Status);
                Assert.Empty(overridden.Result.Issues);
                var segments = HatchSegments(scene);
                Assert.Contains(segments, s => SegmentMatches(s, 0, 10, 20, 10));
                Assert.DoesNotContain(segments, s => SegmentMatches(s, 0, 5, 20, 5));
            }

            File.Delete(runtimePattern);
            var missing = DXFLoader.Load(drawing);
            using (var scene = Assert.IsType<Scene>(missing.Scene))
            {
                Assert.Equal(DxfLoadStatus.PartialSuccess, missing.Result.Status);
                Assert.All(missing.Result.Issues, issue =>
                {
                    Assert.Equal(DxfLoadIssueKind.StyleDegraded, issue.Kind);
                    Assert.Contains("Patterns directory", issue.Message);
                });
                Assert.Empty(scene.Vertices);
            }
        });
    }

    [Fact]
    public void PatternsDirectoryLoadsFilesInDeterministicOrderIsNonRecursiveAndIsolatesInvalidFiles()
    {
        var appPatterns = Path.Combine(directory, "app-patterns");
        var nested = Path.Combine(appPatterns, "nested");
        Directory.CreateDirectory(nested);
        File.WriteAllText(Path.Combine(appPatterns, "00-broken.pat"), "*BROKEN\n0,0,NaN,0,5\n");
        var firstPath = Path.Combine(appPatterns, "01-first.pat");
        File.WriteAllText(firstPath, "*SHARED\n0,0,0,0,5\n*FIRST_ONLY\n0,0,0,0,7\n");
        File.WriteAllText(Path.Combine(appPatterns, "02-second.pat"), "*SHARED\n0,0,0,0,20\n*SECOND_ONLY\n0,0,0,0,9\n");
        File.WriteAllText(Path.Combine(nested, "sub.pat"), "*NESTED_ONLY\n0,0,0,0,3\n");

        var catalog = new HatchPatternCatalog(directory, [firstPath], CancellationToken.None, appPatterns);

        Assert.True(catalog.TryGetPattern("SHARED", out var shared, out var sharedIssue));
        Assert.Null(sharedIssue);
        Assert.Equal(5, Assert.Single(shared.Lines).Offset.Y, 6);

        Assert.True(catalog.TryGetPattern("FIRST_ONLY", out var firstOnly, out var firstIssue));
        Assert.Null(firstIssue);
        Assert.Equal(7, Assert.Single(firstOnly.Lines).Offset.Y, 6);

        Assert.True(catalog.TryGetPattern("SECOND_ONLY", out var secondOnly, out var secondIssue));
        Assert.Null(secondIssue);
        Assert.Equal(9, Assert.Single(secondOnly.Lines).Offset.Y, 6);

        Assert.False(catalog.TryGetPattern("NESTED_ONLY", out _, out var missingIssue));
        Assert.NotNull(missingIssue);
        Assert.Contains("Patterns directory", missingIssue);
        Assert.Contains("00-broken.pat", missingIssue);
    }

    [Fact]
    public void HatchPatternFilesAcceptsDirectoriesAndRespectsOrderOverRuntimePatterns()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var fileWins = $"FILE_WINS_{suffix}";
        var dirShared = $"DIR_SHARED_{suffix}";
        var dirOnly = $"DIR_ONLY_{suffix}";
        var dirWinsOverRuntime = $"DIR_OVER_RT_{suffix}";
        var runtimeFallback = $"RT_FALLBACK_{suffix}";
        var nestedOnly = $"NESTED_ONLY_{suffix}";

        var configuredDir = Path.Combine(directory, "configured-patterns");
        var nestedDir = Path.Combine(configuredDir, "nested");
        Directory.CreateDirectory(nestedDir);

        File.WriteAllText(Path.Combine(directory, "priority.pat"), $"*{fileWins}\n0,0,0,0,4\n");
        File.WriteAllText(Path.Combine(configuredDir, "00-bad.pat"), "*BAD\n0,0,NaN,0,5\n");
        File.WriteAllText(
            Path.Combine(configuredDir, "01-a.pat"),
            $"*{fileWins}\n0,0,0,0,15\n*{dirShared}\n0,0,0,0,5\n*{dirOnly}\n0,0,0,0,6\n*{dirWinsOverRuntime}\n0,0,0,0,12\n");
        File.WriteAllText(Path.Combine(configuredDir, "02-b.pat"), $"*{dirShared}\n0,0,0,0,20\n");
        File.WriteAllText(Path.Combine(nestedDir, "sub.pat"), $"*{nestedOnly}\n0,0,0,0,3\n");

        var hatchFileWins = MakeHatch(fileWins, HatchPatternType.Custom);
        var hatchDirShared = MakeHatch(dirShared, HatchPatternType.Custom);
        var hatchDirOnly = MakeHatch(dirOnly, HatchPatternType.Custom);
        var hatchDirOverRt = MakeHatch(dirWinsOverRuntime, HatchPatternType.Custom);
        var hatchRtFallback = MakeHatch(runtimeFallback, HatchPatternType.Custom);
        var hatchNested = MakeHatch(nestedOnly, HatchPatternType.Custom);
        var drawing = Save(hatchFileWins, hatchDirShared, hatchDirOnly, hatchDirOverRt, hatchRtFallback, hatchNested);

        WithRuntimePattern($"cadviewer-dir-rt-{suffix}.pat", runtimePattern =>
        {
            File.WriteAllText(runtimePattern, $"*{dirWinsOverRuntime}\n0,0,0,0,30\n*{runtimeFallback}\n0,0,0,0,8\n");

            var outcome = DXFLoader.Load(drawing, hatchPatternFiles: ["priority.pat", "configured-patterns"]);
            using var scene = Assert.IsType<Scene>(outcome.Scene);
            Assert.Equal(DxfLoadStatus.PartialSuccess, outcome.Result.Status);

            Assert.Contains(HatchSegments(scene, hatchFileWins.Handle.ToString("X")), s => SegmentMatches(s, 0, 4, 20, 4));
            Assert.Contains(HatchSegments(scene, hatchDirShared.Handle.ToString("X")), s => SegmentMatches(s, 0, 5, 20, 5));
            Assert.Contains(HatchSegments(scene, hatchDirOnly.Handle.ToString("X")), s => SegmentMatches(s, 0, 6, 20, 6));
            Assert.Contains(HatchSegments(scene, hatchDirOverRt.Handle.ToString("X")), s => SegmentMatches(s, 0, 12, 20, 12));
            Assert.Contains(HatchSegments(scene, hatchRtFallback.Handle.ToString("X")), s => SegmentMatches(s, 0, 8, 20, 8));
            Assert.Empty(HatchSegments(scene, hatchNested.Handle.ToString("X")));

            var issue = Assert.Single(outcome.Result.Issues);
            Assert.Equal(DxfLoadIssueKind.StyleDegraded, issue.Kind);
            Assert.Equal(hatchNested.Handle.ToString("X"), issue.EntityHandle);
            Assert.Contains("00-bad.pat", issue.Message);
        });
    }

    private static void WithRuntimePattern(string fileName, Action<string> usePattern)
    {
        var patternsDirectory = Path.Combine(AppContext.BaseDirectory, "Patterns");
        var createdDirectory = !Directory.Exists(patternsDirectory);
        Directory.CreateDirectory(patternsDirectory);
        var patternPath = Path.Combine(patternsDirectory, fileName);
        try
        {
            usePattern(patternPath);
        }
        finally
        {
            if (File.Exists(patternPath))
                File.Delete(patternPath);
            if (createdDirectory && Directory.Exists(patternsDirectory) && !Directory.EnumerateFileSystemEntries(patternsDirectory).Any())
                Directory.Delete(patternsDirectory);
        }
    }

    [Fact]
    public void IgnoreSolidHatchFillsSingleLoopAndUnionWithInnerIsland()
    {
        var single = new DxfHatch
        {
            IsSolid = true,
            Style = HatchStyleType.Ignore,
            Pattern = new DxfPattern("SOLID"),
            PatternType = HatchPatternType.Predefined,
            PatternScale = 1,
            Paths = [Rectangle(0, 0, 10, 10)]
        };

        var outer = Rectangle(0, 0, 20, 20);
        var islandCcw = Rectangle(4, 4, 16, 16);
        var islandCw = new HatchBoundaryPath([new DxfTestPolyline2D(
            [new XY(4, 4), new XY(4, 16), new XY(16, 16), new XY(16, 4)], true)]);

        var unionCcw = new DxfHatch
        {
            IsSolid = true,
            Style = HatchStyleType.Ignore,
            Pattern = new DxfPattern("SOLID"),
            PatternType = HatchPatternType.Predefined,
            PatternScale = 1,
            Paths = [outer, islandCcw]
        };
        var unionCw = new DxfHatch
        {
            IsSolid = true,
            Style = HatchStyleType.Ignore,
            Pattern = new DxfPattern("SOLID"),
            PatternType = HatchPatternType.Predefined,
            PatternScale = 1,
            Paths = [outer.Clone(), islandCw]
        };

        var drawing = Save(single, unionCcw, unionCw);
        var outcome = DXFLoader.Load(drawing);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.Empty(outcome.Result.Issues);

        Assert.InRange(Math.Abs(HatchTriangleArea(scene, single.Handle.ToString("X")) - 100.0), 0, 0.05);
        Assert.InRange(Math.Abs(HatchTriangleArea(scene, unionCcw.Handle.ToString("X")) - 400.0), 0, 0.05);
        Assert.InRange(Math.Abs(HatchTriangleArea(scene, unionCw.Handle.ToString("X")) - 400.0), 0, 0.05);
    }

    [Fact]
    public void IgnorePatternHatchDrawsStraightThroughInnerIsland()
    {
        var hatch = new DxfHatch
        {
            IsSolid = false,
            Style = HatchStyleType.Ignore,
            Pattern = new DxfPattern("IGNORE_PAT"),
            PatternType = HatchPatternType.UserDefined,
            PatternScale = 1,
            Paths = [Rectangle(0, 0, 20, 20), Rectangle(6, 6, 14, 14)]
        };
        hatch.Pattern.Lines.Add(new DxfPattern.Line { BasePoint = new XY(0, 10), Offset = new XY(0, 20) });

        var drawing = Save(hatch);
        var outcome = DXFLoader.Load(drawing);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.Empty(outcome.Result.Issues);

        var segments = HatchSegments(scene, hatch.Handle.ToString("X"));
        Assert.Contains(segments, s => SegmentMatches(s, 0, 10, 6, 10));
        Assert.Contains(segments, s => SegmentMatches(s, 6, 10, 14, 10));
        Assert.Contains(segments, s => SegmentMatches(s, 14, 10, 20, 10));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IgnoreSolidHatchInBlockInsertPreservesStyle(bool withAttribute)
    {
        var block = new BlockRecord("IgnoreHatchBlock");
        var hatch = new DxfHatch
        {
            IsSolid = true,
            Style = HatchStyleType.Ignore,
            Pattern = new DxfPattern("SOLID"),
            PatternType = HatchPatternType.Predefined,
            PatternScale = 1,
            Paths = [Rectangle(0, 0, 20, 20), Rectangle(4, 4, 16, 16)]
        };
        block.Entities.Add(hatch);
        if (withAttribute)
        {
            block.Entities.Add(new ACadSharp.Entities.AttributeDefinition
            {
                Tag = "LBL",
                Value = "Ignore",
                Height = 1
            });
        }
        var insert = new Insert(block) { InsertPoint = XYZ.Zero };

        var drawing = Save(document =>
        {
            document.BlockRecords.Add(block);
            document.Entities.Add(insert);
        });
        var outcome = DXFLoader.Load(drawing);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.Empty(outcome.Result.Issues);

        Assert.InRange(Math.Abs(HatchTriangleArea(scene, insert.Handle.ToString("X")) - 400.0), 0, 0.05);
    }

    [Fact]
    public void NormalSolidHatchWithOutermostFlagKeepsThreeLevelParity()
    {
        var outer = Rectangle(0, 0, 20, 20);
        outer.Flags |= BoundaryPathFlags.External;
        var level1 = Rectangle(2, 2, 18, 18);
        level1.Flags |= BoundaryPathFlags.Outermost;
        var level2 = Rectangle(6, 6, 14, 14);
        level2.Flags = BoundaryPathFlags.Polyline;

        var hatch = new DxfHatch
        {
            IsSolid = true,
            Style = HatchStyleType.Normal,
            Pattern = new DxfPattern("SOLID"),
            PatternType = HatchPatternType.Predefined,
            PatternScale = 1,
            Paths = [outer, level1, level2]
        };

        var drawing = Save(hatch);
        var outcome = DXFLoader.Load(drawing);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.Empty(outcome.Result.Issues);

        // Odd-parity area: 20^2 - 16^2 + 8^2 = 400 - 256 + 64 = 208.
        Assert.InRange(Math.Abs(HatchTriangleArea(scene, hatch.Handle.ToString("X")) - 208.0), 0, 0.05);
    }

    [Fact]
    public void ClockwiseArcAndEllipseHatchBoundariesPreserveDirection()
    {
        var arcPath = new DxfHatch.BoundaryPath { Flags = BoundaryPathFlags.External };
        arcPath.Edges.Add(new DxfHatch.BoundaryPath.Line { Start = new XY(10, 0), End = new XY(-10, 0) });
        arcPath.Edges.Add(new DxfHatch.BoundaryPath.Arc
        {
            Center = XY.Zero,
            Radius = 10,
            StartAngle = Math.PI,
            EndAngle = Math.PI * 2,
            CounterClockWise = false
        });
        var arcHatch = new DxfHatch
        {
            IsSolid = true,
            Style = HatchStyleType.Normal,
            Pattern = new DxfPattern("SOLID"),
            PatternType = HatchPatternType.Predefined,
            PatternScale = 1,
            Paths = [arcPath]
        };

        var ellipsePath = new DxfHatch.BoundaryPath { Flags = BoundaryPathFlags.External };
        ellipsePath.Edges.Add(new DxfHatch.BoundaryPath.Line { Start = new XY(10, 0), End = new XY(-10, 0) });
        ellipsePath.Edges.Add(new DxfHatch.BoundaryPath.Ellipse
        {
            Center = XY.Zero,
            MajorAxisEndPoint = new XY(10, 0),
            RadiusRatio = 0.5,
            StartAngle = Math.PI,
            EndAngle = Math.PI * 2,
            CounterClockWise = false
        });
        var ellipseHatch = new DxfHatch
        {
            IsSolid = true,
            Style = HatchStyleType.Normal,
            Pattern = new DxfPattern("SOLID"),
            PatternType = HatchPatternType.Predefined,
            PatternScale = 1,
            Paths = [ellipsePath]
        };

        var drawing = Save(arcHatch, ellipseHatch);
        var outcome = DXFLoader.Load(drawing);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.Empty(outcome.Result.Issues);

        var arcVerts = HatchTriangleVertices(scene, arcHatch.Handle.ToString("X"));
        Assert.NotEmpty(arcVerts);
        Assert.All(arcVerts, v => Assert.True(v.Y >= -1e-3f, $"Expected upper semicircle vertex, got Y={v.Y}"));
        Assert.True(arcVerts.Max(v => v.Y) >= 9.5f);
        Assert.InRange(Math.Abs(TriangleListArea(arcVerts) - Math.PI * 100.0 / 2.0), 0, 1.5);

        var ellipseVerts = HatchTriangleVertices(scene, ellipseHatch.Handle.ToString("X"));
        Assert.NotEmpty(ellipseVerts);
        Assert.All(ellipseVerts, v => Assert.True(v.Y >= -1e-3f, $"Expected upper semi-ellipse vertex, got Y={v.Y}"));
        Assert.True(ellipseVerts.Max(v => v.Y) >= 4.7f);
        Assert.InRange(Math.Abs(TriangleListArea(ellipseVerts) - Math.PI * 10.0 * 5.0 / 2.0), 0, 1.0);
    }

    [Fact]
    public void EmbeddedHatchPatternWithZeroPatternScaleStillRenders()
    {
        var hatch = new DxfHatch
        {
            IsSolid = false,
            Pattern = new DxfPattern("ZERO_SCALE"),
            PatternType = HatchPatternType.UserDefined,
            PatternScale = 0,
            Paths = [Rectangle(0, 0, 20, 10)]
        };
        hatch.Pattern.Lines.Add(new DxfPattern.Line { BasePoint = new XY(0, 5), Offset = new XY(0, 10) });

        var drawing = Save(hatch);
        var outcome = DXFLoader.Load(drawing);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.Empty(outcome.Result.Issues);

        var segments = HatchSegments(scene, hatch.Handle.ToString("X"));
        Assert.Contains(segments, s => SegmentMatches(s, 0, 5, 20, 5));
    }

    private static List<Vec3> HatchTriangleVertices(Scene scene, string handle)
    {
        var result = new List<Vec3>();
        foreach (var mesh in scene.Layers.SelectMany(layer => layer.Drawables).Where(m => m.primitiveType == GeometryPrimitive.Triangles))
        {
            foreach (var range in mesh.EntityRanges.Where(r => r.Entity.Handle == handle))
            {
                var first = mesh.vertexOffset + (int)range.FirstVertex;
                for (var i = first; i < first + (int)range.VertexCount; i++)
                    result.Add(scene.Vertices[i].Position);
            }
        }
        return result;
    }

    private static double TriangleListArea(IReadOnlyList<Vec3> vertices)
    {
        var area = 0.0;
        for (var i = 0; i + 2 < vertices.Count; i += 3)
        {
            var a = vertices[i];
            var b = vertices[i + 1];
            var c = vertices[i + 2];
            area += Math.Abs((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) / 2.0;
        }
        return area;
    }

    private static double HatchTriangleArea(Scene scene, string handle) =>
        TriangleListArea(HatchTriangleVertices(scene, handle));

    private static List<(Vec3 Start, Vec3 End, uint Color)> HatchSegments(Scene scene, string? handle = null)
    {
        var result = new List<(Vec3, Vec3, uint)>();
        foreach (var mesh in scene.Layers.SelectMany(layer => layer.Drawables).Where(mesh => mesh.primitiveType == GeometryPrimitive.Lines))
        {
            var color = scene.InstanceAttributes[(int)mesh.firstInstance].Color;
            foreach (var range in mesh.EntityRanges.Where(range => handle == null || range.Entity.Handle == handle))
            {
                var first = mesh.vertexOffset + (int)range.FirstVertex;
                for (var index = first; index + 1 < first + range.VertexCount; index += 2)
                    result.Add((scene.Vertices[index].Position, scene.Vertices[index + 1].Position, color));
            }
        }
        return result;
    }

    private static bool SegmentMatches((Vec3 Start, Vec3 End, uint Color) segment, float x1, float y1, float x2, float y2)
    {
        static bool Near(Vec3 p, float x, float y) => Math.Abs(p.X - x) < 1e-4 && Math.Abs(p.Y - y) < 1e-4;
        return Near(segment.Start, x1, y1) && Near(segment.End, x2, y2) ||
               Near(segment.Start, x2, y2) && Near(segment.End, x1, y1);
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }
}
