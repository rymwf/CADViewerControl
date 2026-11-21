using System.IO;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using ACadSharp.XData;
using CadViewer3D;
using CadViewer3D.Load;
using CadViewer3D.Mathematics;
using CSMath;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using Xunit;
using DxfHatch = ACadSharp.Entities.Hatch;
using DxfPattern = ACadSharp.Entities.HatchPattern;
using GpuMatrix4 = OpenTK.Mathematics.Matrix4;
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
        var cyan = new Layer("PAT_CYAN") { Color = new Color(24, 156, 180) };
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

    [Fact]
    public void SampleLineHatchRetainsItsDirectionAndSpacing()
    {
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
        var wide = new ViewFrustum(GpuMatrix4.CreateOrthographicOffCenter(-5, 25, -5, 25, -20, 20));
        var moved = new ViewFrustum(GpuMatrix4.CreateOrthographicOffCenter(5, 15, -5, 15, -20, 20));
        Assert.False(scene.UpdateInfiniteLineGeometry(wide, changed).CapacityGrew);
        Assert.True(Assert.Single(changed).InfiniteLine.HasValue);
        scene.UpdateInfiniteLineGeometry(wide, changed);
        Assert.Empty(changed);
        Assert.False(scene.UpdateInfiniteLineGeometry(moved, changed).CapacityGrew);
        Assert.True(Assert.Single(changed).InfiniteLine.HasValue);
        Assert.Equal(expected, HatchSegments(scene, hatchHandle).ToArray());
    }

    [Theory]
    [InlineData("BD9", "INVSPHERICAL", 0xF4D143, 0.0, 1.0, false)]
    [InlineData("BDA", "HEMISPHERICAL", 0xB0BAD8, Math.PI / 4, 0.0, true)]
    public void SampleHatchGradientPreservesExplicitStopsAndReportsSolidDisplay(
        string handle, string name, int secondColor, double angle, double shift, bool singleColor)
    {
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
        var issue = Assert.Single(result.Result.Issues);
        Assert.Equal(DxfLoadIssueKind.StyleDegraded, issue.Kind);
        Assert.Equal(clone.Handle.ToString("X"), issue.EntityHandle);
        Assert.Contains(name, issue.Message);
        Assert.Contains("solid fill", issue.Message);
        Assert.Contains(scene.Layers.SelectMany(layer => layer.Drawables),
            mesh => mesh.primitiveType == PrimitiveType.Triangles && mesh.vertexCount > 0);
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

    private static void AssertGradientStop(GradientColor stop, double position, int rgb)
    {
        Assert.Equal(position, stop.Value);
        Assert.True(stop.Color.IsTrueColor);
        Assert.Equal(rgb, stop.Color.R << 16 | stop.Color.G << 8 | stop.Color.B);
    }

    private static string SamplePath => Path.Combine(AppContext.BaseDirectory, "Fixtures", "sample.dxf");

    private string Save(params Entity[] entities)
    {
        var doc = new CadDocument(ACadVersion.AC1032);
        foreach (var entity in entities)
            doc.Entities.Add(entity);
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

    private static List<(Vector3 Start, Vector3 End, uint Color)> HatchSegments(Scene scene, string? handle = null)
    {
        var result = new List<(Vector3, Vector3, uint)>();
        foreach (var mesh in scene.Layers.SelectMany(layer => layer.Drawables).Where(mesh => mesh.primitiveType == PrimitiveType.Lines))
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

    private static bool SegmentMatches((Vector3 Start, Vector3 End, uint Color) segment, float x1, float y1, float x2, float y2)
    {
        static bool Near(Vector3 p, float x, float y) => Math.Abs(p.X - x) < 1e-4 && Math.Abs(p.Y - y) < 1e-4;
        return Near(segment.Start, x1, y1) && Near(segment.End, x2, y2) ||
               Near(segment.Start, x2, y2) && Near(segment.End, x1, y1);
    }

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(directory))
            File.Delete(file);
        Directory.Delete(directory);
    }
}
