// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.IO;
using CadViewer3D;
using CadViewer3D.Load;
using CadViewer3D.Scene;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using ACadSharp.XData;
using CSMath;
using Text = ACadSharp.Entities.TextEntity;

using Xunit;
using Xunit.Abstractions;

using CadViewer3D.Mathematics;
using CadViewer3D.Render;

namespace CADViewerControl.Tests;

[Collection(nameof(ExternalAssetsCollection))]
public sealed class ExampleDxfCorpusTests
{
    private static bool HasAlignmentPoint(TextEntity text) => !text.AlignmentPoint.Equals(XYZ.Zero);

    private sealed record ExpectedOutcome(
        DxfLoadStatus Status,
        int LoadedEntityCount,
        int SkippedEntityCount,
        int IssueCount,
        string? ErrorMessage = null);

    private static readonly IReadOnlyDictionary<string, ExpectedOutcome> ExpectedOutcomes =
        new Dictionary<string, ExpectedOutcome>(StringComparer.OrdinalIgnoreCase)
        {
            ["3dface.dxf"] = new(DxfLoadStatus.Success, 71, 0, 0),
            ["acad_table_simple.dxf"] = new(DxfLoadStatus.Success, 1, 0, 0),
            ["acad_table_with_blk_ref.dxf"] = new(DxfLoadStatus.Success, 1, 0, 0),
            ["caret_encoding.dxf"] = new(DxfLoadStatus.Success, 61, 0, 0),
            ["circle_radius_le_0.dxf"] = new(DxfLoadStatus.PartialSuccess, 0, 2, 2),
            ["clockwise_arcs_hatch.dxf"] = new(DxfLoadStatus.Success, 1, 0, 0),
            ["colors.dxf"] = new(DxfLoadStatus.Success, 28, 0, 0),
            ["columns_R2007.dxf"] = new(DxfLoadStatus.PartialSuccess, 68, 1, 7),
            ["columns_R2018.dxf"] = new(DxfLoadStatus.PartialSuccess, 52, 0, 4),
            ["dimension_in_block.dxf"] = new(DxfLoadStatus.Success, 4, 0, 0),
            ["dimension_in_nested_blocks.dxf"] = new(DxfLoadStatus.Success, 4, 0, 0),
            ["hatches_1.dxf"] = new(DxfLoadStatus.Success, 32, 0, 0),
            ["hatches_2.dxf"] = new(DxfLoadStatus.Success, 11, 0, 0),
            ["hatch_issues.dxf"] = new(DxfLoadStatus.Success, 12, 0, 0),
            ["hatch_text_box_in_fill.dxf"] = new(DxfLoadStatus.Success, 4, 0, 0),
            ["hatch_text_box_in_hole.dxf"] = new(DxfLoadStatus.Success, 4, 0, 0),
            ["hatch_text_box_overlapping_fill_and_hole.dxf"] = new(DxfLoadStatus.Success, 4, 0, 0),
            ["image\\images.dxf"] = new(DxfLoadStatus.PartialSuccess, 233, 0, 2),
            ["image\\viewports.dxf"] = new(DxfLoadStatus.Success, 17, 0, 0),
            ["insert_bricscad_level_1.dxf"] = new(DxfLoadStatus.Success, 24, 0, 0),
            ["Minimal_DXF_AC1006.dxf"] = new(DxfLoadStatus.Failed, 0, 0, 0, "older than AutoCAD 2000"),
            ["Minimal_DXF_AC1009.dxf"] = new(DxfLoadStatus.Failed, 0, 0, 0, "$ACADVER"),
            ["Minimal_DXF_AC1021.dxf"] = new(DxfLoadStatus.Success, 0, 0, 0),
            ["mtext_columns_R2000.dxf"] = new(DxfLoadStatus.PartialSuccess, 5, 4, 6),
            ["mtext_columns_R2007.dxf"] = new(DxfLoadStatus.PartialSuccess, 5, 4, 6),
            ["mtext_columns_R2018.dxf"] = new(DxfLoadStatus.PartialSuccess, 3, 0, 1),
            ["mtext_complex_inline_codes.dxf"] = new(DxfLoadStatus.PartialSuccess, 12, 0, 8),
            ["multi_insert_with_attribs.dxf"] = new(DxfLoadStatus.Success, 1, 0, 0),
            ["text.dxf"] = new(DxfLoadStatus.PartialSuccess, 222, 0, 1),
            ["text_alignments.dxf"] = new(DxfLoadStatus.Success, 58, 0, 0),
            ["text_fonts.dxf"] = new(DxfLoadStatus.Success, 1344, 0, 0),
            ["text_in_viewports.dxf"] = new(DxfLoadStatus.PartialSuccess, 8, 0, 4),
            ["text_mirror_shx_font.dxf"] = new(DxfLoadStatus.Success, 672, 0, 0),
            ["text_mirror_true_type_font.dxf"] = new(DxfLoadStatus.Success, 672, 0, 0),
            ["text_negative_extrusion.dxf"] = new(DxfLoadStatus.PartialSuccess, 222, 0, 1),
            ["text_oblique_rotate.dxf"] = new(DxfLoadStatus.Success, 317, 0, 0),
            ["text_stacked_shx_font.dxf"] = new(DxfLoadStatus.Success, 439, 0, 0),
            ["text_stacked_true_type_font.dxf"] = new(DxfLoadStatus.Success, 439, 0, 0),
            ["transform_hatch_pattern.dxf"] = new(DxfLoadStatus.Success, 24, 0, 0),
            ["uncommon.dxf"] = new(DxfLoadStatus.PartialSuccess, 80, 2, 3),
            ["valid_lineweights.dxf"] = new(DxfLoadStatus.Success, 50, 0, 0),
            ["viewport_frozen_layers.dxf"] = new(DxfLoadStatus.Success, 4, 0, 0),
            ["visibility.dxf"] = new(DxfLoadStatus.Success, 6, 0, 0),
            ["VP4.dxf"] = new(DxfLoadStatus.Success, 6, 0, 0),
            ["wipeout_door.dxf"] = new(DxfLoadStatus.PartialSuccess, 149, 0, 2),
            ["wipeout_random.dxf"] = new(DxfLoadStatus.Success, 31, 0, 0),
            ["xclip.dxf"] = new(DxfLoadStatus.Success, 18, 0, 0)
        };

    private readonly ITestOutputHelper output;

    public ExampleDxfCorpusTests(ITestOutputHelper output)
    {
        this.output = output;
    }

    public static TheoryData<string> ExampleDxfPaths
    {
        get
        {
            var data = new TheoryData<string>();
            if (!TestAssets.Available)
                return data;

            var examplesDirectory = TestAssets.ExamplesDxfDirectory!;
            foreach (var file in Directory.GetFiles(examplesDirectory, "*.dxf", SearchOption.AllDirectories)
                         .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                data.Add(Path.GetRelativePath(examplesDirectory, file));
            }

            return data;
        }
    }

    [Fact]
    public void ExpectedOutcomesCoverTheCompleteExampleCorpus()
    {
        var examplesDirectory = TestAssets.ExamplesDxfDirectory!;
        var actualPaths = Directory.GetFiles(examplesDirectory, "*.dxf", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(examplesDirectory, path))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var expectedPaths = ExpectedOutcomes.Keys
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Assert.Equal(expectedPaths, actualPaths);
    }

    [Fact]
    public void WipeoutRandomLoadsTwoCornerRectangularBoundary()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "wipeout_random.dxf");
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.NotNull(outcome.Scene);
            var mesh = Assert.Single(outcome.Scene!.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.EntityRanges.Any(range => range.Entity.Handle == "4B") &&
                        mesh.primitiveType == GeometryPrimitive.Triangles);
            Assert.Equal(CadViewer3D.Render.ViewportBackground.DefaultPackedColor,
                outcome.Scene.InstanceAttributes[(int)mesh.firstInstance].Color);
            var positions = outcome.Scene.Vertices
                .Skip(mesh.vertexOffset)
                .Take(checked((int)mesh.vertexCount))
                .Select(vertex => vertex.Position)
                .ToArray();

            Assert.Equal(6, positions.Length);
            Assert.Equal(30f, positions.Min(point => point.X));
            Assert.Equal(70f, positions.Max(point => point.X));
            Assert.Equal(30f, positions.Min(point => point.Y));
            Assert.Equal(70f, positions.Max(point => point.Y));
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void WipeoutDoorBlockInstancesRetainMaskClassification()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "wipeout_door.dxf");
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.NotNull(outcome.Scene);
            Assert.Contains(outcome.Scene!.Layers.SelectMany(layer => layer.Drawables), mesh => mesh.RenderState.IsWipeout);
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void WipeoutDoorMaskCoordinatesCoverTheWallOpening()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "wipeout_door.dxf");
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.NotNull(outcome.Scene);
            var meshes = outcome.Scene!.Layers.SelectMany(layer => layer.Drawables).ToArray();
            (float MinX, float MinY, float MaxX, float MaxY) BoundsFor(string handle)
            {
                Assert.True(outcome.Scene.TryGetSceneEntityId(handle, out var entityId));
                var positions = new List<(float X, float Y)>();
                foreach (var mesh in meshes)
                {
                    foreach (var range in mesh.EntityRanges.Where(range => range.Entity.Id == entityId))
                    {
                        foreach (var index in Enumerable.Range(
                            mesh.vertexOffset + checked((int)range.FirstVertex),
                            checked((int)range.VertexCount)))
                        {
                            var position = outcome.Scene.Vertices[index].Position;
                            positions.Add((position.X, position.Y));
                        }
                    }
                }
                Assert.NotEmpty(positions);
                return (
                    positions.Min(point => point.X),
                    positions.Min(point => point.Y),
                    positions.Max(point => point.X),
                    positions.Max(point => point.Y));
            }

            static void AssertNear(float expected, float actual) =>
                Assert.InRange(MathF.Abs(expected - actual), 0f, 0.01f);

            var mask = BoundsFor("504");
            var leftWall = BoundsFor("506");
            var rightWall = BoundsFor("505");
            AssertNear(leftWall.MinX, mask.MinX);
            AssertNear(rightWall.MaxX, mask.MaxX);
            AssertNear(leftWall.MinY, mask.MinY);
            AssertNear(leftWall.MaxY, mask.MaxY);
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void WipeoutDoorModelSpaceByBlockLineUsesItsLayerColor()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "wipeout_door.dxf");
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.NotNull(outcome.Scene);
            var scene = outcome.Scene!;
            var mesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                candidate => candidate.EntityRanges.Any(range => range.Entity.Handle == "509"));

            Assert.Equal(0xFFFFFFFFu, scene.InstanceAttributes[(int)mesh.firstInstance].Color);
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [SkippableFact]
    public void ModelSpaceByBlockColorsUseAutoCadDefaultColorWithoutAnInsert()
    {
        TestAssets.SkipUnlessAvailable();
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "colors.dxf");
        var source = DxfReader.Read(path)!;
        foreach (var (handle, expectedLayer, expectedByBlock) in new[]
                 {
                     ("28F", "BLUE", true),
                     ("347", "RED", true),
                     ("219", "BLUE", false),
                     ("343", "RED", false)
                 })
        {
            var sourceCircle = source.Entities.OfType<Circle>()
                .Single(entity => entity.Handle.ToString("X") == handle);
            Assert.Equal(expectedByBlock, sourceCircle.Color.IsByBlock);
            Assert.Equal(expectedLayer, sourceCircle.Layer.Name);
            Assert.Equal(ACadSharp.Tables.BlockRecord.ModelSpaceName,
                Assert.IsType<ACadSharp.Tables.BlockRecord>(sourceCircle.Owner).Name);
        }

        var outcome = DXFLoader.Load(path);
        try
        {
            var scene = Assert.IsType<CadViewer3D.Scene.Scene>(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);

            foreach (var (handle, expectedColor) in new[]
                     {
                         ("28F", 0xFFFFFFFFu),
                         ("347", 0xFFFFFFFFu),
                         ("219", 0xFFFF0000u),
                         ("343", 0xFF0000FFu)
                     })
            {
                var meshes = scene.Layers.SelectMany(layer => layer.Drawables)
                    .Where(mesh => mesh.EntityRanges.Any(range => range.Entity.Handle == handle))
                    .ToArray();
                Assert.NotEmpty(meshes);
                Assert.All(meshes, mesh =>
                    Assert.Equal(expectedColor, scene.InstanceAttributes[(int)mesh.firstInstance].Color));
            }
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [SkippableFact]
    public void ModelSpaceByBlockMTextUsesAutoCadDefaultColorWithoutAnInsert()
    {
        TestAssets.SkipUnlessAvailable();
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "colors.dxf");
        var source = DxfReader.Read(path)!;
        var sourceText = Assert.Single(source.Entities.OfType<MText>(),
            entity => entity.Handle.ToString("X") == "296");
        Assert.True(sourceText.Color.IsByBlock);
        Assert.Equal("BLUE", sourceText.Layer.Name);
        Assert.Equal(ACadSharp.Tables.BlockRecord.ModelSpaceName,
            Assert.IsType<ACadSharp.Tables.BlockRecord>(sourceText.Owner).Name);

        var outcome = DXFLoader.Load(path);
        try
        {
            var scene = Assert.IsType<CadViewer3D.Scene.Scene>(outcome.Scene);
            var meshes = scene.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.EntityRanges.Any(range => range.Entity.Handle == "296"))
                .ToArray();
            Assert.NotEmpty(meshes);
            Assert.All(meshes, mesh =>
                Assert.Equal(0xFFFFFFFFu, scene.InstanceAttributes[(int)mesh.firstInstance].Color));
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Theory]
    [MemberData(nameof(ExampleDxfPaths))]
    public void ExampleDxfMatchesItsExpectedLoadOutcome(string relativePath)
    {
        var examplesDirectory = TestAssets.ExamplesDxfDirectory!;
        var path = Path.Combine(examplesDirectory, relativePath);
        var outcome = DXFLoader.Load(path);

        output.WriteLine(
            $"{relativePath}: {outcome.Result.Status}, loaded={outcome.Result.LoadedEntityCount}, " +
            $"skipped={outcome.Result.SkippedEntityCount}, issues={outcome.Result.Issues.Count}, " +
            $"error={outcome.Result.ErrorMessage}");
        foreach (var issue in outcome.Result.Issues)
            output.WriteLine($"  {issue.Kind} entity={issue.EntityType} handle={issue.EntityHandle}: {issue.Message}");

        try
        {
            Assert.True(
                ExpectedOutcomes.TryGetValue(relativePath, out var expected),
                $"Add an expected load outcome for the new example model '{relativePath}'.");
            var expectedStatus = expected!.Status;
            var issueCount = outcome.Result.Issues.Count;
            if (relativePath.Equals("text_fonts.dxf", StringComparison.OrdinalIgnoreCase))
            {
                string[] optionalOutlineFiles = ["babyk___.ttf", "BOUTON_International_symbols.ttf", "Bruss___.ttf", "SourceCodePro-Regular.ttf", "ARIALN.TTF"];
                var missingFontIssues = outcome.Result.Issues.Count(issue =>
                    issue.EntityType == "STYLE" && issue.Kind == DxfLoadIssueKind.MissingExternalResource &&
                    optionalOutlineFiles.Any(file => issue.Message.StartsWith($"Outline font '{file}' was not found;", StringComparison.OrdinalIgnoreCase)));
                if (missingFontIssues > 0)
                    expectedStatus = DxfLoadStatus.PartialSuccess;
                issueCount -= missingFontIssues;
            }

            Assert.Equal(expectedStatus, outcome.Result.Status);
            Assert.Equal(expected.LoadedEntityCount, outcome.Result.LoadedEntityCount);
            Assert.Equal(expected.SkippedEntityCount, outcome.Result.SkippedEntityCount);
            Assert.Equal(expected.IssueCount, issueCount);
            if (relativePath is "text.dxf" or "text_negative_extrusion.dxf")
            {
                var issue = Assert.Single(outcome.Result.Issues);
                Assert.Equal("STYLE", issue.EntityType);
                Assert.Equal(DxfLoadIssueKind.MissingExternalResource, issue.Kind);
                Assert.StartsWith("SHX font 'simplex.shx' was not found", issue.Message, StringComparison.OrdinalIgnoreCase);
                Assert.Contains(BundledStrokeFonts.Latin, issue.Message);
            }

            if (expected.Status == DxfLoadStatus.Failed)
            {
                Assert.Null(outcome.Scene);
                Assert.Contains(expected.ErrorMessage!, outcome.Result.ErrorMessage);
            }
            else
            {
                Assert.NotNull(outcome.Scene);
                if (relativePath.Equals("text_mirror_shx_font.dxf", StringComparison.OrdinalIgnoreCase))
                    AssertShxMirrorGeometry(outcome.Scene!);
            }
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    private static void AssertShxMirrorGeometry(Scene scene)
    {
        var normal = GetEntityTextVertices(scene, "36");
        AssertMirroredEntity("6C8", normal, 20.766720648153, -1, backward: true, upsideDown: false);
        AssertMirroredEntity("770", normal, 40.333324263542, -1, backward: false, upsideDown: true);
        AssertMirroredEntity("81B", normal, 62.380583822702, -1, backward: true, upsideDown: true);
        foreach (var (originalHandle, backwardHandle, upsideDownHandle, bothHandle, startY) in new[]
        {
            ("2D", "6BF", "767", "812", -5.231006269827),
            ("2F", "6C1", "769", "814", -2.731006269827)
        })
        {
            var original = GetEntityTextVertices(scene, originalHandle);
            AssertAlignedMirror(backwardHandle, original, startY, 20.766720648153, backward: true, upsideDown: false);
            AssertAlignedMirror(upsideDownHandle, original, startY, 40.333324263542, backward: false, upsideDown: true);
            AssertAlignedMirror(bothHandle, original, startY, 62.380583822702, backward: true, upsideDown: true);
        }

        void AssertMirroredEntity(
            string handle,
            Vec3[] original,
            double insertionX,
            double insertionY,
            bool backward,
            bool upsideDown)
        {
            var actual = GetEntityTextVertices(scene, handle);
            Assert.Equal(original.Length, actual.Length);
            for (var index = 0; index < original.Length; index++)
            {
                var expected = new Vec3(
                    backward ? (float)insertionX - original[index].X : original[index].X + (float)insertionX,
                    upsideDown ? 2 * (float)insertionY - original[index].Y : original[index].Y,
                    original[index].Z);
                Assert.InRange(Math.Abs(expected.X - actual[index].X), 0, 1e-5f);
                Assert.InRange(Math.Abs(expected.Y - actual[index].Y), 0, 1e-5f);
                Assert.Equal(expected.Z, actual[index].Z);
            }
        }

        void AssertAlignedMirror(
            string handle,
            Vec3[] original,
            double startY,
            double translationX,
            bool backward,
            bool upsideDown)
        {
            var actual = GetEntityTextVertices(scene, handle);
            Assert.NotEmpty(original);
            Assert.NotEmpty(actual);
            var start = new Vec3(0.118849688059f, (float)startY, 0);
            var end = new Vec3(5.118849688059f, -3.981006269827f, 0);
            var center = (start + end) / 2;
            var baseline = (end - start).Normalized();
            var vertical = new Vec3(-baseline.Y, baseline.X, 0);
            var expectedLocal = original.Select(point => new Vec2(
                (backward ? -1 : 1) * Vec3.Dot(point - center, baseline),
                (upsideDown ? -1 : 1) * Vec3.Dot(point - center, vertical))).ToArray();
            var translation = new Vec3((float)translationX, 0, 0);
            var actualLocal = actual.Select(point => new Vec2(
                Vec3.Dot(point - translation - center, baseline),
                Vec3.Dot(point - translation - center, vertical))).ToArray();

            // Rotation can change which nearly degenerate triangles survive the loader's float-area cutoff.
            Assert.InRange(Math.Abs(expectedLocal.Min(point => point.X) - actualLocal.Min(point => point.X)), 0, 1e-5f);
            Assert.InRange(Math.Abs(expectedLocal.Max(point => point.X) - actualLocal.Max(point => point.X)), 0, 1e-5f);
            Assert.InRange(Math.Abs(expectedLocal.Min(point => point.Y) - actualLocal.Min(point => point.Y)), 0, 1e-5f);
            Assert.InRange(Math.Abs(expectedLocal.Max(point => point.Y) - actualLocal.Max(point => point.Y)), 0, 1e-5f);
        }
    }

    private static Vec3[] GetEntityTextVertices(Scene scene, string handle)
    {
        return GetEntityTextMeshVertices(scene, handle)
            .SelectMany(mesh => mesh)
            .ToArray();
    }

    private static Vec3[][] GetEntityTextMeshVertices(Scene scene, string handle)
    {
        var entity = Assert.Single(scene.EntityMappings.Values, item => item.Handle == handle);
        return scene.Layers.SelectMany(layer => layer.Drawables)
            .SelectMany(mesh => mesh.EntityRanges
                .Where(range => ReferenceEquals(range.Entity, entity))
                .Select(range => scene.Vertices.Skip(mesh.vertexOffset + (int)range.FirstVertex)
                    .Take((int)range.VertexCount)
                    .Select(vertex => vertex.Position)
                    .ToArray()))
            .Where(vertices => vertices.Length > 0)
            .ToArray();
    }

    private static IEnumerable<(Vec3 Start, Vec3 End)> GetEntityLineSegments(
        Scene scene,
        string handle)
    {
        var entity = Assert.Single(scene.EntityMappings.Values, item => item.Handle == handle);
        foreach (var mesh in scene.Layers.SelectMany(layer => layer.Drawables)
                     .Where(mesh => mesh.primitiveType is GeometryPrimitive.Lines or
                                    GeometryPrimitive.LineStrip))
        {
            var ranges = mesh.EntityRanges
                .Where(range => ReferenceEquals(range.Entity, entity))
                .Select(range => (Offset: mesh.vertexOffset + (int)range.FirstVertex, Count: (int)range.VertexCount));

            foreach (var (offset, count) in ranges)
            {
                if (mesh.primitiveType == GeometryPrimitive.Lines)
                {
                    for (var index = 0; index + 1 < count; index += 2)
                        yield return (scene.Vertices[offset + index].Position, scene.Vertices[offset + index + 1].Position);
                }
                else
                {
                    for (var index = 1; index < count; index++)
                        yield return (scene.Vertices[offset + index - 1].Position, scene.Vertices[offset + index].Position);
                }
            }
        }
    }

    [Theory]
    [InlineData("49C", 1.0)]
    [InlineData("49E", 2.0)]
    public void MTextTopToBottomColumnsRespectLineStretch(string mtextHandle, double expectedLineSpacingFactor)
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "text.dxf");
        var document = DxfReader.Read(path)!;
        var source = document.Entities.OfType<MText>().Single(entity => entity.Handle == Convert.ToUInt64(mtextHandle, 16));
        Assert.Equal((DrawingDirectionType)MTextDrawingDirection.TopToBottom, source.DrawingDirection);
        Assert.Equal(AttachmentPointType.TopLeft, source.AttachmentPoint);
        Assert.Equal(expectedLineSpacingFactor, source.LineSpacing);

        var outcome = DXFLoader.Load(path);
        try
        {
            var meshes = GetEntityTextMeshVertices(outcome.Scene!, mtextHandle);
            // "vertical" + "Text" => 8 + 4 character glyphs.
            Assert.Equal(12, meshes.Length);

            var centers = meshes
                .Select(mesh => (
                    X: mesh.Average(point => point.X),
                    Y: mesh.Average(point => point.Y),
                    MinX: mesh.Min(point => point.X),
                    MaxX: mesh.Max(point => point.X),
                    MinY: mesh.Min(point => point.Y),
                    MaxY: mesh.Max(point => point.Y)))
                .ToArray();

            var orderedByX = centers.OrderBy(center => center.X).ToArray();
            var splitIndex = 1;
            var largestGap = 0f;
            for (var index = 1; index < orderedByX.Length; index++)
            {
                var gap = orderedByX[index].X - orderedByX[index - 1].X;
                if (gap > largestGap)
                {
                    largestGap = gap;
                    splitIndex = index;
                }
            }

            var leftColumn = orderedByX.Take(splitIndex).OrderByDescending(center => center.Y).ToArray();
            var rightColumn = orderedByX.Skip(splitIndex).OrderByDescending(center => center.Y).ToArray();
            Assert.Equal(8, leftColumn.Length);
            Assert.Equal(4, rightColumn.Length);

            const double reliefCapHeight = 680;
            const double reliefDescent = 200;
            var glyphPitch = source.Height * (reliefCapHeight + reliefDescent) / reliefCapHeight;
            var columnPitch = glyphPitch * expectedLineSpacingFactor;
            var widthFactor = source.Style?.Width ?? 1.0;
            var firstColumnGlyphs = MeasureColumn("vertical");
            var axisX = source.InsertPoint.X - firstColumnGlyphs.Min(glyph => glyph.MinX) * widthFactor;
            AssertColumnBounds(leftColumn, firstColumnGlyphs, axisX);
            AssertColumnBounds(rightColumn, MeasureColumn("Text"), axisX + columnPitch);

            FontLoader.VerticalGlyphMetrics[] MeasureColumn(string text) => text
                .Select(character => FontLoader.MeasureVerticalGlyph(character.ToString(), BundledStrokeFonts.Latin, BundledStrokeFonts.Cjk, (float)source.Height))
                .ToArray();

            void AssertColumnBounds(
                (float X, float Y, float MinX, float MaxX, float MinY, float MaxY)[] rendered,
                FontLoader.VerticalGlyphMetrics[] glyphs,
                double originX)
            {
                for (var index = 0; index < glyphs.Length; index++)
                {
                    var glyph = glyphs[index];
                    var originY = source.InsertPoint.Y - index * glyphPitch;
                    AssertSceneCoordinate(originX + glyph.MinX * widthFactor, rendered[index].MinX);
                    AssertSceneCoordinate(originX + glyph.MaxX * widthFactor, rendered[index].MaxX);
                    AssertSceneCoordinate(originY + glyph.MinY, rendered[index].MinY);
                    AssertSceneCoordinate(originY + glyph.MaxY, rendered[index].MaxY);
                }
            }
        }
        finally
        {
            outcome.Scene?.Dispose();
        }

        static void AssertSceneCoordinate(double expected, float rendered)
        {
            var rounded = (float)expected;
            Assert.InRange(rendered, MathF.BitDecrement(rounded), MathF.BitIncrement(rounded));
        }
    }

    [Fact]
    public void MTextEntity744UsesAcadStyleTypefaceAndStaysOnOneLine()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "text.dxf");
        var document = DxfReader.Read(path)!;
        var source = document.Entities.OfType<MText>().Single(entity => entity.Handle == Convert.ToUInt64("744", 16));
        var outputDirectory = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var configuration = Directory.GetParent(outputDirectory)!.Name;
        var targetFramework = Path.GetFileName(outputDirectory);
        var repositoryRoot = Path.GetFullPath(Path.Combine(outputDirectory, "..", "..", "..", ".."));
        var demoFontDirectory = Path.Combine(repositoryRoot, "Demo", "bin", configuration, targetFramework, "Fonts");
        var fontOptions = Directory.Exists(demoFontDirectory)
            ? new FontOptions(searchPaths: [demoFontDirectory])
            : FontOptions.Default;

        Assert.Equal("Standard", source.Style?.Name);
        Assert.True(string.IsNullOrWhiteSpace(source.Style?.Filename));
        Assert.Equal(
            "Arial",
            Assert.Single(source.Style!.ExtendedData.Get("ACAD").Records.OfType<ExtendedDataString>()).Value);

        using (var fonts = new FontCatalog(Path.GetDirectoryName(path)!, fontOptions, []))
            Assert.Equal("Arial", fonts.GetFontName(source.Style));

        var simplexStyle = document.TextStyles.Single(style => style.Name == "Simplex_100");
        simplexStyle.ExtendedData.Add(
            "ACAD",
            new ExtendedData([new ExtendedDataString("Arial"), new ExtendedDataInteger32(34)]));
        using (var substitutedFonts = new FontCatalog(
                   Path.GetDirectoryName(path)!,
                   new FontOptions(substitutions: new Dictionary<string, string>
                   {
                       ["simplex.shx"] = BundledStrokeFonts.Cjk
                   }),
                   []))
        {
            Assert.Equal(
                BundledStrokeFonts.Cjk,
                substitutedFonts.GetFontName(simplexStyle));
            Assert.Equal("Arial", substitutedFonts.GetFontName(source.Style));
        }

        var outcome = DXFLoader.Load(path, fontOptions: fontOptions);
        try
        {
            var meshes = GetEntityTextMeshVertices(outcome.Scene!, "744");
            var line = Assert.Single(meshes);
            Assert.InRange(
                line.Max(point => point.X) - line.Min(point => point.X),
                1200,
                source.RectangleWidth);
            Assert.InRange(line.Max(point => point.Y) - line.Min(point => point.Y), 0, 150);
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void MTextEntity534PlacesSecondWordInSecondColumnBox()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "text.dxf");
        var document = DxfReader.Read(path)!;
        var source = document.Entities.OfType<MText>().Single(entity => entity.Handle == Convert.ToUInt64("534", 16));
        var firstBox = GetPolyline(document, "536");
        var secondBox = GetPolyline(document, "537");
        Assert.Equal("Xxp     pxX", source.Value);

        var outcome = DXFLoader.Load(path);
        try
        {
            var meshes = GetEntityTextMeshVertices(outcome.Scene!, "534");
            Assert.Equal(2, meshes.Length);

            var ordered = meshes
                .Select(mesh => (
                    Mesh: mesh,
                    CenterX: mesh.Average(point => point.X),
                    CenterY: mesh.Average(point => point.Y)))
                .OrderBy(item => item.CenterX)
                .ToArray();

            AssertTextMeshInsideBox(ordered[0].Mesh, firstBox, "Xxp", source.Handle.ToString("X"));
            AssertTextMeshInsideBox(ordered[1].Mesh, secondBox, "pxX", source.Handle.ToString("X"));
            Assert.True(
                ordered[1].CenterX > ordered[0].CenterX + source.Height,
                "534's second column word must sit to the right of the first (column gutter), not only after inter-word spaces.");
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void MTextEntity53AWrapsLongSpaceRunsWithoutShiftingWordsOutOfTheReferenceBox()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "text.dxf");
        var document = DxfReader.Read(path)!;
        var source = document.Entities.OfType<MText>().Single(entity => entity.Handle == Convert.ToUInt64("53A", 16));
        var box = GetPolyline(document, "53C");
        var outcome = DXFLoader.Load(path);

        try
        {
            var meshes = GetEntityTextMeshVertices(outcome.Scene!, "53A");
            Assert.Equal(AttachmentPointType.TopRight, source.AttachmentPoint);
            Assert.InRange(Math.Abs(source.InsertPoint.X - box.Vertices.Max(vertex => vertex.Location[0])), 0, 0.1);
            Assert.InRange(Math.Abs(source.InsertPoint.Y - box.Vertices.Max(vertex => vertex.Location[1])), 0, 0.5);
            Assert.Equal(3, meshes.Length);
            Assert.All(meshes, mesh => AssertTextMeshInsideBox(mesh, box, "wrapped word", source.Handle.ToString("X")));
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void MTextEntity567PlacesParagraphsInsideReferenceBoxes()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "text.dxf");
        var document = DxfReader.Read(path)!;

        var source = document.Entities.OfType<MText>().Single(entity => entity.Handle == Convert.ToUInt64("567", 16));
        var firstBox = GetPolyline(document, "572");
        var secondBox = GetPolyline(document, "57C");
        var outcome = DXFLoader.Load(path);

        try
        {
            var meshes = GetEntityTextMeshVertices(outcome.Scene!, "567");
            // Leading space wraps alone, then whole words "abc" and "abcd" each occupy one line.
            Assert.Equal(2, meshes.Length);

            AssertTextMeshInsideBox(meshes[0], firstBox, "abc", source.Handle.ToString("X"));
            AssertTextMeshInsideBox(meshes[1], secondBox, "abcd", source.Handle.ToString("X"));
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    private static IPolyline GetPolyline(CadDocument document, string handle)
    {
        var entity = document.Entities.Single(item => item.Handle == Convert.ToUInt64(handle, 16));
        return Assert.IsAssignableFrom<IPolyline>(entity);
    }

    private static void AssertTextMeshInsideBox(
        Vec3[] mesh,
        IPolyline box,
        string label,
        string handle)
    {
        var minX = mesh.Min(point => point.X);
        var maxX = mesh.Max(point => point.X);
        var minY = mesh.Min(point => point.Y);
        var maxY = mesh.Max(point => point.Y);
        var centerX = (minX + maxX) / 2f;
        var centerY = (minY + maxY) / 2f;
        var boxMinX = box.Vertices.Min(vertex => (float)vertex.Location[0]);
        var boxMaxX = box.Vertices.Max(vertex => (float)vertex.Location[0]);
        var boxMinY = box.Vertices.Min(vertex => (float)vertex.Location[1]);
        var boxMaxY = box.Vertices.Max(vertex => (float)vertex.Location[1]);
        // Sample boxes are shorter/narrower than full SHX ink; require the paragraph center inside the box.
        Assert.True(
            centerX >= boxMinX && centerX <= boxMaxX && centerY >= boxMinY && centerY <= boxMaxY,
            $"MTEXT {handle} paragraph '{label}' center ({centerX:F3},{centerY:F3}) should lie inside box X=[{boxMinX:F3},{boxMaxX:F3}] Y=[{boxMinY:F3},{boxMaxY:F3}] (glyph X=[{minX:F3},{maxX:F3}] Y=[{minY:F3},{maxY:F3}]).");
    }

    [Theory]
    [InlineData("text.dxf")]
    [InlineData("text_negative_extrusion.dxf")]
    public void TextExamplesRenderRawModelSpaceAttributeDefinitions(string fileName)
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, fileName);
        var document = DxfReader.Read(path);
        Assert.NotNull(document);
        var sourceDefinitions = document!.ModelSpace.AttributeDefinitions
            .ToDictionary(definition => definition.Handle.ToString("X"), StringComparer.OrdinalIgnoreCase);
        var sourceInsert = Assert.Single(
            document.Entities.OfType<Insert>(),
            insert => insert.Handle.ToString("X").Equals("756", StringComparison.OrdinalIgnoreCase));
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.NotNull(outcome.Scene);
            var scene = outcome.Scene!;

            // AutoCAD 2026 displays standalone ATTDEF entities (#747..#74A) using DXF group 2 (Tag),
            // whereas the instantiated block attributes on INSERT #756 display DXF group 1 (Value).
            foreach (var handle in new[] { "747", "748", "749", "74A" })
            {
                var entity = Assert.Single(scene.Entities, item => item.Handle == handle);
                Assert.Equal("AttributeDefinition", entity.EntityType);
                var vertices = GetEntityTextVertices(scene, handle);
                Assert.NotEmpty(vertices);

                var definition = sourceDefinitions[handle];
                var tagVertices = FontLoader.GetFontGeometry(
                    definition.Tag,
                    BundledStrokeFonts.Latin,
                    "FangSong",
                    (float)definition.Height).ShapeLineSegments.Length / 2;
                var valueVertices = FontLoader.GetFontGeometry(
                    definition.Value,
                    BundledStrokeFonts.Latin,
                    "FangSong",
                    (float)definition.Height).ShapeLineSegments.Length / 2;
                Assert.NotEqual(tagVertices, valueVertices);
                Assert.Equal(tagVertices, vertices.Length);
            }

            var insertVertices = GetEntityTextVertices(scene, "756");
            Assert.NotEmpty(insertVertices);
            var expectedInsertValueVertices = sourceInsert.Attributes.Sum(attribute =>
                FontLoader.GetFontGeometry(
                    attribute.Value,
                    BundledStrokeFonts.Latin,
                    "FangSong",
                    (float)attribute.Height).ShapeLineSegments.Length / 2);
            var unexpectedInsertTagVertices = sourceInsert.Attributes.Sum(attribute =>
                FontLoader.GetFontGeometry(
                    attribute.Tag,
                    BundledStrokeFonts.Latin,
                    "FangSong",
                    (float)attribute.Height).ShapeLineSegments.Length / 2);
            Assert.NotEqual(expectedInsertValueVertices, unexpectedInsertTagVertices);
            Assert.Equal(expectedInsertValueVertices, insertVertices.Length);

            if (fileName.Equals("text_negative_extrusion.dxf", StringComparison.OrdinalIgnoreCase))
            {
                var negativeExtrusionBox = GetPolyline(document, "746");
                var boxMinX = negativeExtrusionBox.Vertices.Min(vertex => (float)vertex.Location[0]);
                var boxMaxX = negativeExtrusionBox.Vertices.Max(vertex => (float)vertex.Location[0]);
                var boxMinY = negativeExtrusionBox.Vertices.Min(vertex => (float)vertex.Location[1]);
                var boxMaxY = negativeExtrusionBox.Vertices.Max(vertex => (float)vertex.Location[1]);

                Assert.All(insertVertices, point =>
                {
                    Assert.InRange(point.X, boxMinX, boxMaxX);
                    Assert.InRange(point.Y, boxMinY, boxMaxY);
                });
            }
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void TextExampleAlignmentGridsUseTheirLeftCenterAndRightAnchors()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "text.dxf");
        var document = DxfReader.Read(path);
        Assert.NotNull(document);

        var sourceMTexts = document.Entities.OfType<MText>()
            .ToDictionary(entity => entity.Handle.ToString("X"), StringComparer.OrdinalIgnoreCase);
        var sourceTexts = document.Entities.OfType<Text>()
            .ToDictionary(entity => entity.Handle.ToString("X"), StringComparer.OrdinalIgnoreCase);
            var sourceBoxes = document.Entities
                .Where(entity => entity is IPolyline)
                .ToDictionary(
                    entity => entity.Handle.ToString("X"),
                    entity => (IPolyline)entity,
                    StringComparer.OrdinalIgnoreCase);
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.NotNull(outcome.Scene);
            foreach (var (handle, boxHandle, alignment) in new[]
            {
                ("43F", "440", "TopLeft"), ("441", "442", "TopCenter"), ("443", "444", "TopRight"),
                ("48C", "48D", "MiddleLeft"), ("445", "446", "MiddleCenter"), ("48E", "48F", "MiddleRight"),
                ("490", "491", "BottomLeft"), ("492", "493", "BottomCenter"), ("494", "495", "BottomRight")
            })
            {
                var source = sourceMTexts[handle];
                Assert.Equal(alignment, source.AttachmentPoint.ToString());
                AssertMTextAlignmentMatchesBox(outcome.Scene!, sourceBoxes[boxHandle], source, alignment);
            }

            foreach (var (handle, boxHandle, alignment) in new[]
            {
                ("591", "4EB", "TopLeft"), ("4E3", "4EC", "TopCenter"), ("4E4", "4ED", "TopRight"),
                ("4E5", "4F0", "MiddleLeft"), ("4E6", "4EF", "MiddleCenter"), ("4E7", "4EE", "MiddleRight"),
                ("4E8", "4F1", "BottomLeft"), ("4E9", "4F2", "BottomCenter"), ("4EA", "4F3", "BottomRight")
            })
            {
                var source = sourceTexts[handle];
                Assert.Equal(alignment, NativeTextAlignment(source).ToString());
                AssertTextAnchorMatchesBaseline(outcome.Scene!, sourceBoxes[boxHandle], source, alignment);
            }
        }
        finally
        {
            outcome.Scene?.Dispose();
        }

        static void AssertMTextAlignmentMatchesBox(
            Scene scene,
            IPolyline box,
            MText source,
            string alignment)
        {
            var boxXs = box.Vertices.Select(vertex => vertex.Location[0]).ToArray();
            var boxAnchor = alignment.EndsWith("Center", StringComparison.Ordinal)
                ? (boxXs.Min() + boxXs.Max()) / 2.0
                : alignment.EndsWith("Right", StringComparison.Ordinal)
                    ? boxXs.Max()
                    : boxXs.Min();
            Assert.True(
                Math.Abs(source.InsertPoint.X - boxAnchor) <= 2.0,
                $"{source.Handle} ({alignment}) source anchor {source.InsertPoint.X} does not match box edge/center {boxAnchor}.");

            var lines = source.Value.Replace("\\P", "\n", StringComparison.Ordinal).Split('\n');
            var fontFile = source.Style?.Filename;
            var fontName = string.Equals(Path.GetExtension(fontFile), ".shx", StringComparison.OrdinalIgnoreCase) &&
                           string.Equals(Path.GetFileNameWithoutExtension(fontFile), "simplex", StringComparison.OrdinalIgnoreCase)
                ? BundledStrokeFonts.Latin
                : source.Style?.Filename ?? "Arial";
            var widthFactor = source.Style?.Width ?? 1.0;
            var actualLineMeshes = GetEntityTextMeshVertices(scene, source.Handle.ToString("X"));
            Assert.Equal(lines.Length, actualLineMeshes.Length);

            var expectedLineBounds = lines.Select(line =>
            {
                var geometry = FontLoader.GetFontGeometry(line, fontName, "FangSong", (float)source.Height);
                var localXs = geometry.OutlineTriangles.Concat(geometry.ShapeLineSegments)
                    .Where((_, index) => index % 2 == 0)
                    .Select(x => x * widthFactor)
                    .ToArray();
                var lineWidth = FontLoader.MeasureWidth(line, fontName, "FangSong", (float)source.Height) * widthFactor;
                var offset = alignment.EndsWith("Center", StringComparison.Ordinal) ? -lineWidth / 2.0
                    : alignment.EndsWith("Right", StringComparison.Ordinal) ? -lineWidth
                    : 0.0;
                return (MinX: source.InsertPoint.X + offset + localXs.Min(), MaxX: source.InsertPoint.X + offset + localXs.Max());
            }).OrderBy(bounds => bounds.MinX).ToArray();
            var actualLineBounds = actualLineMeshes.Select(vertices =>
                (MinX: vertices.Min(point => point.X), MaxX: vertices.Max(point => point.X)))
                .OrderBy(bounds => bounds.MinX)
                .ToArray();

            for (var index = 0; index < lines.Length; index++)
            {
                Assert.InRange(Math.Abs(actualLineBounds[index].MinX - expectedLineBounds[index].MinX), 0, 0.02);
                Assert.InRange(Math.Abs(actualLineBounds[index].MaxX - expectedLineBounds[index].MaxX), 0, 0.02);
            }
        }

        static void AssertTextAnchorMatchesBaseline(
            Scene scene,
            IPolyline box,
            Text source,
            string alignment)
        {
            var boxXs = box.Vertices.Select(vertex => vertex.Location[0]).ToArray();
            var boxAnchor = alignment.EndsWith("Center", StringComparison.Ordinal)
                ? (boxXs.Min() + boxXs.Max()) / 2.0
                : alignment.EndsWith("Right", StringComparison.Ordinal) ? boxXs.Max() : boxXs.Min();
            var sourceAnchorTolerance = source.Handle == Convert.ToUInt64("4E3", 16) || source.Handle == Convert.ToUInt64("4E4", 16) ? 0.25 : 2.0;
            var sourceAnchor = alignment.EndsWith("Left", StringComparison.Ordinal)
                ? source.InsertPoint
                : source.AlignmentPoint;
            Assert.InRange(Math.Abs(sourceAnchor.X - boxAnchor), 0, sourceAnchorTolerance);
            Assert.InRange(Math.Abs(source.Rotation), 0, 1e-8);

            var fontFile = source.Style?.Filename;
            var fontName = string.Equals(Path.GetExtension(fontFile), ".shx", StringComparison.OrdinalIgnoreCase) &&
                           string.Equals(Path.GetFileNameWithoutExtension(fontFile), "simplex", StringComparison.OrdinalIgnoreCase)
                ? BundledStrokeFonts.Latin
                : source.Style?.Filename ?? "Arial";
            var geometry = FontLoader.GetFontGeometry(source.Value, fontName, "FangSong", (float)source.Height);
            var widthFactor = source.WidthFactor;
            var textWidth = FontLoader.MeasureWidth(source.Value, fontName, "FangSong", (float)source.Height) * widthFactor;
            var shear = Math.Tan(source.ObliqueAngle * Math.PI / 180.0);
            var projectedXs = new List<double>();
            AddProjectedXs(geometry.OutlineTriangles);
            AddProjectedXs(geometry.ShapeLineSegments);
            Assert.NotEmpty(projectedXs);

            var offset = alignment.EndsWith("Center", StringComparison.Ordinal) ? -textWidth / 2.0
                : alignment.EndsWith("Right", StringComparison.Ordinal) ? -textWidth
                : 0.0;
            var anchor = DxfGeometryTransform.OcsToWorld(
                HasAlignmentPoint(source) ? source.AlignmentPoint : source.InsertPoint,
                source.Normal);
            var expectedMinX = anchor.X + offset + projectedXs.Min();
            var expectedMaxX = anchor.X + offset + projectedXs.Max();
            var points = GetEntityTextVertices(scene, source.Handle.ToString("X"));
            Assert.NotEmpty(points);

            Assert.True(
                Math.Abs(points.Min(point => point.X) - expectedMinX) <= 0.02 &&
                Math.Abs(points.Max(point => point.X) - expectedMaxX) <= 0.02,
                $"{source.Handle} ({alignment}) rendered bounds {points.Min(point => point.X)}..{points.Max(point => point.X)}; expected {expectedMinX}..{expectedMaxX} from the text span. Box edge/center {boxAnchor}.");

            if (alignment.StartsWith("Bottom", StringComparison.Ordinal))
            {
                var (_, descent) = FontLoader.MeasureLineMetrics(source.Value, fontName, "FangSong", (float)source.Height, catalog: null);
                var glyphBounds = FontLoader.MeasureBounds(source.Value, fontName, "FangSong", (float)source.Height);
                var angle = source.Rotation;
                var cos = Math.Cos(angle);
                var sin = Math.Sin(angle);
                double LocalY(double x, double y)
                {
                    var dx = x - anchor.X;
                    var dy = y - anchor.Y;
                    return -dx * sin + dy * cos;
                }

                var renderedBaseline = points.Max(point => LocalY(point.X, point.Y)) - glyphBounds.Bottom;
                Assert.True(
                    Math.Abs(renderedBaseline - descent) <= 0.5,
                    $"{source.Handle} ({alignment}) baseline offset {renderedBaseline} should equal its font descent {descent}.");
            }

            void AddProjectedXs(float[] coordinates)
            {
                for (var index = 0; index + 1 < coordinates.Length; index += 2)
                    projectedXs.Add(coordinates[index] * widthFactor + coordinates[index + 1] * shear);
            }
        }
    }

    [Fact]
    public void Text4C0MiddleBaselineSitsOnTheReferenceBottomEdge()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "text.dxf");
        var document = DxfReader.Read(path);
        Assert.NotNull(document);

        var source = Assert.Single(document.Entities.OfType<Text>(), entity => entity.Handle == Convert.ToUInt64("4C0", 16));
        Assert.Equal(CADViewerControl.Tests.TextAlignment.Middle, NativeTextAlignment(source));
        var height = (float)source.Height;
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.NotNull(outcome.Scene);
            var vertices = GetEntityTextVertices(outcome.Scene!, "4C0");
            Assert.NotEmpty(vertices);
            var glyphBounds = FontLoader.MeasureBounds(source.Value, BundledStrokeFonts.Latin, "FangSong", height);
            var glyphCenter = (glyphBounds.Top + glyphBounds.Bottom) / 2.0;
            var anchor = DxfGeometryTransform.OcsToWorld(
                HasAlignmentPoint(source) ? source.AlignmentPoint : source.InsertPoint,
                source.Normal);
            var expectedBaseline = anchor.Y - glyphCenter;
            var renderedBaseline = vertices.Max(vertex => vertex.Y) - glyphBounds.Bottom;
            Assert.True(
                Math.Abs(renderedBaseline - expectedBaseline) <= 0.5,
                $"4C0 baseline {renderedBaseline} should be the glyph-center offset below the middle point {expectedBaseline}.");

        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void Text61BMiddleBaselineIsHalfATextHeightBelowTheAlignmentPoint()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "text.dxf");
        var document = DxfReader.Read(path);
        Assert.NotNull(document);

        var source = Assert.Single(document.Entities.OfType<Text>(), entity => entity.Handle == Convert.ToUInt64("61B", 16));
        var box = GetPolyline(document, "626");
        Assert.Equal(CADViewerControl.Tests.TextAlignment.MiddleLeft, NativeTextAlignment(source));
        var height = (float)source.Height;
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.NotNull(outcome.Scene);
            var vertices = GetEntityTextVertices(outcome.Scene!, "61B");
            Assert.NotEmpty(vertices);
            var glyphBounds = FontLoader.MeasureBounds(source.Value, BundledStrokeFonts.Latin, "FangSong", height);
            var angle = source.Rotation;
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);
            var anchor = DxfGeometryTransform.OcsToWorld(
                HasAlignmentPoint(source) ? source.AlignmentPoint : source.InsertPoint,
                source.Normal);

            double LocalY(double x, double y)
            {
                var dx = x - anchor.X;
                var dy = y - anchor.Y;
                return -dx * sin + dy * cos;
            }

            var expectedBaseline = -height / 2.0;
            var renderedBaseline = vertices.Max(vertex => LocalY(vertex.X, vertex.Y)) - glyphBounds.Bottom;
            Assert.True(
                Math.Abs(renderedBaseline - expectedBaseline) <= 0.5,
                $"61B baseline local Y {renderedBaseline} should be half the text height below the middle alignment point ({expectedBaseline}).");

            var edgeLocalY = box.Vertices
                .Select(vertex => LocalY(vertex.Location[0], vertex.Location[1]))
                .OrderBy(y => y)
                .Take(2)
                .ToArray();
            Assert.All(edgeLocalY, y => Assert.True(
                Math.Abs(y - expectedBaseline) <= 0.5,
                $"626 bottom edge local Y {y} should meet the baseline at {expectedBaseline}."));
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void Text61EBottomBaselineSitsOneShapeDescentAboveTheAlignmentPoint()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "text.dxf");
        var document = DxfReader.Read(path);
        Assert.NotNull(document);

        var source = Assert.Single(document.Entities.OfType<Text>(), entity => entity.Handle == Convert.ToUInt64("61E", 16));
        Assert.Equal(CADViewerControl.Tests.TextAlignment.BottomLeft, NativeTextAlignment(source));
        var height = (float)source.Height;
        var headerDescent = FontLoader.GetBaselineDescent(source.Value, BundledStrokeFonts.Latin, "FangSong", height);
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.NotNull(outcome.Scene);
            var vertices = GetEntityTextVertices(outcome.Scene!, "61E");
            Assert.NotEmpty(vertices);
            var glyphBounds = FontLoader.MeasureBounds(source.Value, BundledStrokeFonts.Latin, "FangSong", height);
            var angle = source.Rotation;
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);
            var anchor = DxfGeometryTransform.OcsToWorld(
                HasAlignmentPoint(source) ? source.AlignmentPoint : source.InsertPoint,
                source.Normal);

            double LocalY(double x, double y)
            {
                var dx = x - anchor.X;
                var dy = y - anchor.Y;
                return -dx * sin + dy * cos;
            }

            var renderedBaseline = vertices.Max(vertex => LocalY(vertex.X, vertex.Y)) - glyphBounds.Bottom;
            Assert.True(
                Math.Abs(renderedBaseline - headerDescent) <= 0.5,
                $"61E baseline local Y {renderedBaseline} should follow the embedded SHX descent {headerDescent}.");
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void MText506DefaultFontBaselineUsesResolvedMetricsAndFitsItsTextRectangle()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "text.dxf");
        var document = DxfReader.Read(path);
        Assert.NotNull(document);
        var source = Assert.Single(document!.Entities.OfType<MText>(), entity => entity.Handle == Convert.ToUInt64("506", 16));
        Assert.Equal(AttachmentPointType.TopLeft, source.AttachmentPoint);
        Assert.True(string.IsNullOrWhiteSpace(source.Style?.Filename));
        using var fonts = new FontCatalog(Path.GetDirectoryName(path)!, FontOptions.Default, []);
        var fontName = fonts.GetFontName(source.Style);
        var cjkFontName = fonts.GetCjkFontName(source.Style);
        Assert.Equal("Arial", fontName);
        var outcome = DXFLoader.Load(path, fontOptions: FontOptions.Default);
        try
        {
            var vertices = GetEntityTextVertices(outcome.Scene!, "506");
            Assert.NotEmpty(vertices);
            var glyphBounds = FontLoader.MeasureBounds(source.PlainText, fontName, cjkFontName, (float)source.Height, fonts);
            var renderedBaseline = vertices.Max(vertex => vertex.Y) - glyphBounds.Bottom;
            var capHeightBaseline = source.InsertPoint.Y - source.Height;
            Assert.True(
                Math.Abs(renderedBaseline - capHeightBaseline) <= 0.5,
                $"506 baseline {renderedBaseline} should be one capital height below the top insertion {capHeightBaseline}.");

            var inkWidth = vertices.Max(vertex => vertex.X) - vertices.Min(vertex => vertex.X);
            Assert.True(
                inkWidth <= source.RectangleWidth + 1.0,
                $"506 ink width {inkWidth} should fit the MTEXT rectangle width {source.RectangleWidth}.");
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void TextExampleFirstXxpMTextBaselineMatchesReferenceLine()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "text.dxf");
        var document = DxfReader.Read(path);
        Assert.NotNull(document);

        var sourceText = Assert.Single(document.Entities.OfType<MText>(), entity => entity.Handle == Convert.ToUInt64("39E", 16));
        var referenceLines = new[] { "3A9", "3AA", "3B2" }
            .Select(handle => Assert.Single(document.Entities.OfType<Line>(), entity => entity.Handle == Convert.ToUInt64(handle, 16)))
            .ToArray();
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.NotNull(outcome.Scene);
            var lineVertices = GetEntityTextMeshVertices(outcome.Scene!, "39E");
            Assert.Equal(referenceLines.Length, lineVertices.Length);
            var glyphBounds = FontLoader.MeasureBounds("Xxp", BundledStrokeFonts.Latin, "FangSong", (float)sourceText.Height);

            for (var index = 0; index < referenceLines.Length; index++)
            {
                var renderedBaseline = lineVertices[index].Max(vertex => vertex.Y) - glyphBounds.Bottom;
                var referenceBaseline = referenceLines[index].StartPoint.Y;
                // Both the measured SHX centerline and rendered segments use the same baseline coordinate system.
                Assert.True(
                    Math.Abs(renderedBaseline - referenceBaseline) <= 0.4,
                    $"39E line {index + 1} baseline {renderedBaseline} does not match {referenceLines[index].Handle} at {referenceBaseline}.");
            }
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void ClockwiseHatchArcsStayOnTheirDeclaredBoundary()
    {
        var examplesDirectory = TestAssets.ExamplesDxfDirectory!;
        var path = Path.Combine(examplesDirectory, "clockwise_arcs_hatch.dxf");
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.NotNull(outcome.Scene);
            var vertices = outcome.Scene!.Vertices.Select(vertex => vertex.Position).ToArray();

            Assert.InRange(vertices.Min(vertex => vertex.X), -293f, -292f);
            Assert.InRange(vertices.Max(vertex => vertex.X), -237f, -236f);
            Assert.InRange(vertices.Min(vertex => vertex.Y), 536f, 537f);
            Assert.InRange(vertices.Max(vertex => vertex.Y), 606f, 607f);
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void ColorsExampleKeepsBlueAndRedByLayerEntitiesOpaque()
    {
        var examplesDirectory = TestAssets.ExamplesDxfDirectory!;
        var path = Path.Combine(examplesDirectory, "colors.dxf");
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.NotNull(outcome.Scene);
            var scene = outcome.Scene!;

            Assert.Contains(scene.Layers.Single(layer => layer.Name == "BLUE").Drawables,
                mesh => scene.InstanceAttributes[(int)mesh.firstInstance].Color == 0xFFFF0000u);
            Assert.Contains(scene.Layers.Single(layer => layer.Name == "RED").Drawables,
                mesh => scene.InstanceAttributes[(int)mesh.firstInstance].Color == 0xFF0000FFu);
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void MTextWrappingUsesBaselineAnchorAndFontWidthInHatchTextBoxHole()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "hatch_text_box_in_hole.dxf");
        var source = DxfReader.Read(path)!.Entities.OfType<MText>()
            .Single(entity => entity.Handle == Convert.ToUInt64("A1", 16));
        var outcome = DXFLoader.Load(path);
        try
        {
            Assert.NotNull(outcome.Scene);
            var scene = outcome.Scene!;
            var entity = Assert.Single(scene.Entities, item => item.Handle == "A1");
            var points = GetEntityTextMeshVertices(scene, entity.Handle!)
                .SelectMany(vertices => vertices)
                .ToArray();
            var textCenterX = (points.Min(point => point.X) + points.Max(point => point.X)) / 2.0;
            var fontName = source.Style?.Filename ?? "Arial";
            var firstGlyph = FontLoader.GetFontGeometry("T", fontName, "FangSong", (float)source.Height);
            var firstGlyphMinX = firstGlyph.OutlineTriangles.Where((_, index) => index % 2 == 0).Min();

            Assert.Equal(3, entity.GeometryRanges.Count);
            Assert.InRange(Math.Abs(points.Min(point => point.X) - (source.InsertPoint.X + firstGlyphMinX)), 0, 0.01);
            Assert.InRange(points.Max(point => point.X), 222.1, 308.0);
            Assert.InRange(textCenterX, 222.0, 308.0);
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void AlignedAndFittedTextFollowTheirAlignmentPoints()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "text_alignments.dxf");
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.NotNull(outcome.Scene);
            var source = DxfReader.Read(path)!;
            var rightAlignedText = source.Entities.OfType<Text>()
                .Single(entity => entity.Handle == Convert.ToUInt64("36", 16));
            var rightAlignedPoints = GetEntityTextVertices(outcome.Scene!, rightAlignedText.Handle.ToString("X"));
            Assert.NotEmpty(rightAlignedPoints);
            Assert.InRange(
                Math.Abs(rightAlignedPoints.Max(point => point.X) - rightAlignedText.InsertPoint.X),
                0,
                0.02);
            AssertTextAxisFollowsBaseline("43", "44", "Aligned");
            AssertTextAxisFollowsBaseline("45", "46", "Fit");

            void AssertTextAxisFollowsBaseline(string textHandle, string baselineHandle, string alignment)
            {
                var baseline = source.Entities.OfType<Line>()
                    .Single(entity => entity.Handle == Convert.ToUInt64(baselineHandle, 16));
                var expectedAngle = Math.Atan2(
                    baseline.EndPoint.Y - baseline.StartPoint.Y,
                    baseline.EndPoint.X - baseline.StartPoint.X);
                var points = GetEntityTextVertices(outcome.Scene!, textHandle);
                Assert.NotEmpty(points);

                var start = baseline.StartPoint;
                var axisX = baseline.EndPoint.X - start.X;
                var axisY = baseline.EndPoint.Y - start.Y;
                var axisLength = Math.Sqrt(axisX * axisX + axisY * axisY);
                var projections = points.Select(point =>
                    (point.X - start.X) * axisX / axisLength + (point.Y - start.Y) * axisY / axisLength).ToArray();
                Assert.True(
                    projections.Min() >= -0.25 && projections.Min() <= 0.25 &&
                    projections.Max() >= axisLength - 0.5 && projections.Max() <= axisLength + 0.25,
                    $"{alignment} text should span the DXF alignment points {start} to {baseline.EndPoint}; projected glyph bounds are {projections.Min():F3}..{projections.Max():F3} of {axisLength:F3}.");

                var meanX = points.Average(point => (double)point.X);
                var meanY = points.Average(point => (double)point.Y);
                var covarianceXX = points.Average(point => Math.Pow(point.X - meanX, 2));
                var covarianceYY = points.Average(point => Math.Pow(point.Y - meanY, 2));
                var covarianceXY = points.Average(point => (point.X - meanX) * (point.Y - meanY));
                var actualAngle = 0.5 * Math.Atan2(2 * covarianceXY, covarianceXX - covarianceYY);
                var angleDifference = Math.Abs(Math.Atan2(
                    Math.Sin(actualAngle - expectedAngle),
                    Math.Cos(actualAngle - expectedAngle)));
                angleDifference = Math.Min(angleDifference, Math.PI - angleDifference);

                Assert.True(
                    angleDifference < Math.PI / 60,
                    $"{alignment} text's visible geometry should follow baseline angle {expectedAngle * 180 / Math.PI:F1}°; measured {actualAngle * 180 / Math.PI:F1}°.");
            }
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void NestedDimensionKeepsRedArrowheadsAndDimensionLine()
    {
        var examplesDirectory = TestAssets.ExamplesDxfDirectory!;
        var path = Path.Combine(examplesDirectory, "dimension_in_nested_blocks.dxf");
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.NotNull(outcome.Scene);
            var scene = outcome.Scene!;
            var redMeshes = scene.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => scene.InstanceAttributes[(int)mesh.firstInstance].Color == 0xFF0000FFu)
                .ToArray();

            bool ContainsPoint(SceneGeometry mesh, float x, float y) =>
                Enumerable.Range(0, (int)mesh.vertexCount)
                    .Select(index => scene.Vertices[mesh.vertexOffset + index].Position)
                    .Any(point => MathF.Abs(point.X - x) < 0.01f && MathF.Abs(point.Y - y) < 0.01f);

            Assert.Contains(redMeshes, mesh =>
                ContainsPoint(mesh, 31f, 33.838764f) && ContainsPoint(mesh, 39f, 33.838764f));
            Assert.Contains(redMeshes, mesh => ContainsPoint(mesh, 30f, 33.838764f));
            Assert.Contains(redMeshes, mesh => ContainsPoint(mesh, 40f, 33.838764f));
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void UncommonLinearDimensionKeepsItsRotatedDimensionGeometry()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "uncommon.dxf");
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.NotNull(outcome.Scene);
            var segments = GetEntityLineSegments(outcome.Scene!, "2A2").ToArray();
            Assert.NotEmpty(segments);

            Assert.Contains(segments, segment =>
                Math.Abs(segment.Start.Y - segment.End.Y) < 1e-4f &&
                Math.Abs(segment.Start.X - segment.End.X) > 1e-3f);
            Assert.Contains(segments, segment =>
                Math.Abs(segment.Start.X - segment.End.X) < 1e-4f &&
                Math.Abs(segment.Start.Y - segment.End.Y) > 1e-3f);
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void UncommonSplineUsesDenseAdaptiveCurveTessellation()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "uncommon.dxf");
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.NotNull(outcome.Scene);
            var segments = GetEntityLineSegments(outcome.Scene!, "251").ToArray();
            Assert.True(
                segments.Length >= 128,
                $"Expected dense spline tessellation, but found {segments.Length} line segments.");
            Assert.Contains(segments, segment =>
                Math.Abs(segment.Start.X - segment.End.X) > 1e-4f &&
                Math.Abs(segment.Start.Y - segment.End.Y) > 1e-4f);
            Assert.DoesNotContain(segments.SelectMany(segment => new[] { segment.Start, segment.End }), point =>
                Math.Abs(point.X) < 1e-4f && Math.Abs(point.Y) < 1e-4f && Math.Abs(point.Z) < 1e-4f);
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void UncommonLargeRadialDimensionDisplaysItsRadiusAnnotation()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "uncommon.dxf");
        var document = DxfReader.Read(path);
        Assert.NotNull(document);

        var dimension = Assert.Single(document!.Entities.OfType<DimensionRadius>(), entity => entity.Handle == Convert.ToUInt64("414", 16));
        Assert.InRange(Math.Abs(dimension.Measurement - 5.641858089626992), 0, 1e-8);

        var outcome = DXFLoader.Load(path);
        try
        {
            Assert.NotNull(outcome.Scene);
            Assert.NotEmpty(GetEntityLineSegments(outcome.Scene!, "414"));
            Assert.NotEmpty(GetEntityTextVertices(outcome.Scene!, "414"));
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void UncommonRadialDimensionBlockAnnotationsInheritDimensionColor()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "uncommon.dxf");
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.NotNull(outcome.Scene);
            var scene = outcome.Scene!;
            foreach (var handle in new[] { "346", "37C" })
            {
                var entity = Assert.Single(scene.Entities, item => item.Handle == handle);
                var triangleMeshes = scene.Layers.SelectMany(layer => layer.Drawables)
                    .Where(mesh => mesh.primitiveType == GeometryPrimitive.Triangles &&
                                   mesh.EntityRanges.Any(range => range.Entity.Id == entity.Id && range.VertexCount > 0))
                    .ToArray();

                Assert.NotEmpty(triangleMeshes);
                Assert.All(triangleMeshes, mesh =>
                    Assert.Equal(0xFFFFFFFFu, scene.InstanceAttributes[(int)mesh.firstInstance].Color));
            }
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void UncommonMultiLeadersKeepTheirLeaderLineGeometry()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "uncommon.dxf");
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.True(outcome.Scene != null, outcome.Result.ErrorMessage);
            var document = DxfReader.Read(path);
            Assert.NotNull(document);
            var parsedMultiLeaders = document!.Entities.OfType<MultiLeader>().ToDictionary(entity => entity.Handle.ToString("X"));
            Assert.Equal(new[] { "4A5", "4A6" }, parsedMultiLeaders.Keys.OrderBy(handle => handle).ToArray());
            Assert.All(parsedMultiLeaders.Values, entity => Assert.Single(entity.ContextData.LeaderRoots.SelectMany(root => root.Lines)));
            Assert.All(parsedMultiLeaders.Values, entity =>
            {
                Assert.Equal(0.18, entity.ArrowheadSize, 2);
                Assert.True(entity.ContextData.HasTextContents);
                Assert.Equal("LEADER", entity.ContextData.TextLabel);
            });

            Assert.Equal(ACadSharp.TextAttachmentPointType.Left, parsedMultiLeaders["4A5"].ContextData.TextAttachmentPoint);
            Assert.Equal(ACadSharp.TextAttachmentPointType.Right, parsedMultiLeaders["4A6"].ContextData.TextAttachmentPoint);
            AssertLeaderRoot(parsedMultiLeaders["4A5"], (87.106865f, 56.913312f), (1, 0), 0.36);
            AssertLeaderRoot(parsedMultiLeaders["4A6"], (87.106865f, 54.324544f), (-1, 0), 0.36);
            AssertLeaderLine("4A5", (84.030999f, 54.789713f), (87.106865f, 56.913312f), (87.466865f, 56.913312f));
            AssertLeaderLine("4A6", (89.798248f, 52.342518f), (87.106865f, 54.324544f), (86.746865f, 54.324544f));
            AssertEntityRendersTextAtAnchor("4A5", (87.556865f, 57.003312f), rightAligned: false, expectedColor: 0xFFFFFFFFu);
            AssertEntityRendersTextAtAnchor("4A6", (86.656865f, 54.414544f), rightAligned: true, expectedColor: 0xFFFFFFFFu);
            AssertEntityRendersArrowAtTip("4A5", (84.030999f, 54.789713f));
            AssertEntityRendersArrowAtTip("4A6", (89.798248f, 52.342518f));

            static void AssertLeaderRoot(
                MultiLeader entity,
                (float X, float Y) expectedConnection,
                (float X, float Y) expectedDirection,
                double expectedLandingDistance)
            {
                var root = Assert.Single(entity.ContextData.LeaderRoots);
                Assert.InRange(Math.Abs(root.ConnectionPoint.X - expectedConnection.X), 0, 1e-4);
                Assert.InRange(Math.Abs(root.ConnectionPoint.Y - expectedConnection.Y), 0, 1e-4);
                Assert.InRange(Math.Abs(root.Direction.X - expectedDirection.X), 0, 1e-4);
                Assert.InRange(Math.Abs(root.Direction.Y - expectedDirection.Y), 0, 1e-4);
                Assert.InRange(Math.Abs(root.LandingDistance - expectedLandingDistance), 0, 1e-4);
            }

            void AssertLeaderLine(
                string handle,
                (float X, float Y) expectedTip,
                (float X, float Y) expectedLanding,
                (float X, float Y) expectedDoglegEnd)
            {
                var segments = GetEntityLineSegments(outcome.Scene!, handle).ToArray();
                Assert.Contains(segments, segment =>
                    Math.Abs(segment.Start.X - expectedTip.X) < 1e-4f &&
                    Math.Abs(segment.Start.Y - expectedTip.Y) < 1e-4f &&
                    Math.Abs(segment.End.X - expectedLanding.X) < 1e-4f &&
                    Math.Abs(segment.End.Y - expectedLanding.Y) < 1e-4f);
                Assert.Contains(segments, segment =>
                    Math.Abs(segment.Start.X - expectedLanding.X) < 1e-4f &&
                    Math.Abs(segment.Start.Y - expectedLanding.Y) < 1e-4f &&
                    Math.Abs(segment.End.X - expectedDoglegEnd.X) < 1e-4f &&
                    Math.Abs(segment.End.Y - expectedDoglegEnd.Y) < 1e-4f);
            }

            void AssertEntityRendersTextAtAnchor(
                string handle,
                (float X, float Y) anchor,
                bool rightAligned,
                uint expectedColor)
            {
                var scene = outcome.Scene!;
                var entity = Assert.Single(scene.EntityMappings.Values, item => item.Handle == handle);
                var textRanges = scene.Layers.SelectMany(layer => layer.Drawables)
                    .Where(mesh => mesh.primitiveType == GeometryPrimitive.Triangles)
                    .SelectMany(mesh => mesh.EntityRanges
                        .Where(range => ReferenceEquals(range.Entity, entity))
                        .Select(range => new
                        {
                            Color = scene.InstanceAttributes[(int)mesh.firstInstance].Color,
                            Vertices = scene.Vertices
                            .Skip(mesh.vertexOffset + (int)range.FirstVertex)
                            .Take((int)range.VertexCount)
                            .Select(vertex => vertex.Position)
                            .ToArray()
                        }))
                    .Where(range => range.Vertices.Any(vertex =>
                        vertex.X > anchor.X - 1 && vertex.X < anchor.X + 1 &&
                        vertex.Y > anchor.Y - 0.25f && vertex.Y < anchor.Y + 0.01f))
                    .ToArray();
                var vertices = textRanges.SelectMany(range => range.Vertices)
                    .Where(vertex => vertex.X > anchor.X - 1 && vertex.X < anchor.X + 1 &&
                                     vertex.Y > anchor.Y - 0.25f && vertex.Y < anchor.Y + 0.01f)
                    .ToArray();
                Assert.NotEmpty(vertices);
                Assert.NotEmpty(textRanges);
                Assert.All(textRanges, range => Assert.Equal(expectedColor, range.Color));
                var edge = rightAligned ? vertices.Max(vertex => vertex.X) : vertices.Min(vertex => vertex.X);
                Assert.True(edge >= anchor.X - 0.05f && edge <= anchor.X + 0.05f,
                    $"{(rightAligned ? "Right" : "Left")}-attached MTEXT {handle}: DXF x={anchor.X}, rendered edge={edge}.");
            }

            void AssertEntityRendersArrowAtTip(string handle, (float X, float Y) tip)
            {
                var entity = Assert.Single(outcome.Scene!.EntityMappings.Values, item => item.Handle == handle);
                var triangles = outcome.Scene.Layers.SelectMany(layer => layer.Drawables)
                    .Where(mesh => mesh.primitiveType == GeometryPrimitive.Triangles)
                    .SelectMany(mesh => mesh.EntityRanges
                        .Where(range => ReferenceEquals(range.Entity, entity))
                        .Select(range => outcome.Scene.Vertices
                            .Skip(mesh.vertexOffset + (int)range.FirstVertex)
                            .Take((int)range.VertexCount)
                            .Select(vertex => vertex.Position)
                            .ToArray()));
                Assert.Contains(triangles, vertices =>
                    vertices.Any(vertex => Math.Abs(vertex.X - tip.X) < 1e-4f && Math.Abs(vertex.Y - tip.Y) < 1e-4f) &&
                    vertices.Any(vertex =>
                    {
                        var distance = Math.Sqrt(Math.Pow(vertex.X - tip.X, 2) + Math.Pow(vertex.Y - tip.Y, 2));
                        return distance > 0.17 && distance < 0.21;
                    }));
            }
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void UncommonMultiLeadersPreserveTheirGeometryAfterRoundTrip()
    {
        var sourcePath = Path.Combine(TestAssets.ExamplesDxfDirectory!, "uncommon.dxf");
        var roundTripPath = Path.Combine(Path.GetTempPath(), $"cadviewer-mleader-{Guid.NewGuid():N}.dxf");
        var source = DxfReader.Read(sourcePath);
        Assert.NotNull(source);

        try
        {
            DxfWriter.Write(roundTripPath, source!);
            var roundTrip = DxfReader.Read(roundTripPath);
            Assert.NotNull(roundTrip);
            var leaders = roundTrip!.Entities.OfType<MultiLeader>().ToDictionary(entity => entity.Handle.ToString("X"));
            var handles = leaders.Keys.OrderBy(handle => handle).ToArray();
            Assert.Equal(new[] { "4A5", "4A6" }, handles);
            Assert.All(leaders.Values, entity =>
            {
                Assert.Equal(0.18, entity.ArrowheadSize, 2);
                Assert.True(entity.ContextData.HasTextContents);
                Assert.Equal("LEADER", entity.ContextData.TextLabel);
            });
            AssertLeaderLine(leaders["4A5"], (84.030999f, 54.789713f), (87.106865f, 56.913312f), (87.466865f, 56.913312f));
            AssertLeaderLine(leaders["4A6"], (89.798248f, 52.342518f), (87.106865f, 54.324544f), (86.746865f, 54.324544f));

            static void AssertLeaderLine(
                MultiLeader entity,
                (float X, float Y) expectedTip,
                (float X, float Y) expectedLanding,
                (float X, float Y) expectedDoglegEnd)
            {
                var root = Assert.Single(entity.ContextData.LeaderRoots);
                var points = Assert.Single(root.Lines).Points;
                var tip = Assert.Single(points);
                Assert.InRange(Math.Abs(tip.X - expectedTip.X), 0, 1e-4);
                Assert.InRange(Math.Abs(tip.Y - expectedTip.Y), 0, 1e-4);
                Assert.InRange(Math.Abs(root.ConnectionPoint.X - expectedLanding.X), 0, 1e-4);
                Assert.InRange(Math.Abs(root.ConnectionPoint.Y - expectedLanding.Y), 0, 1e-4);
                var directionX = expectedDoglegEnd.X - expectedLanding.X;
                var directionY = expectedDoglegEnd.Y - expectedLanding.Y;
                var expectedDistance = Math.Sqrt(directionX * directionX + directionY * directionY);
                Assert.InRange(Math.Abs(root.LandingDistance - expectedDistance), 0, 1e-4);
                Assert.InRange(Math.Abs(root.Direction.X - directionX / expectedDistance), 0, 1e-4);
                Assert.InRange(Math.Abs(root.Direction.Y - directionY / expectedDistance), 0, 1e-4);
                var doglegEnd = root.ConnectionPoint + root.Direction * root.LandingDistance;
                Assert.InRange(Math.Abs(doglegEnd.X - expectedDoglegEnd.X), 0, 1e-4);
                Assert.InRange(Math.Abs(doglegEnd.Y - expectedDoglegEnd.Y), 0, 1e-4);
            }
        }
        finally
        {
            if (File.Exists(roundTripPath))
                File.Delete(roundTripPath);
        }
    }

    [Theory]
    [InlineData("mtext_columns_R2000.dxf")]
    [InlineData("mtext_columns_R2007.dxf")]
    public void LegacyMTextColumnXDataDistributesTextAcrossColumns(string fileName)
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, fileName);
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.NotNull(outcome.Scene);
            foreach (var handle in new[] { "30", "33" })
            {
                var entity = Assert.Single(outcome.Scene!.Entities, item => item.Handle == handle);
                Assert.True(
                    entity.AABB.Max.X - entity.AABB.Min.X > 40,
                    $"MTEXT {handle} in {fileName} spans {entity.AABB.Max.X - entity.AABB.Min.X} units and should place text in more than one column.");
            }
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [SkippableFact]
    public void TransformHatchPatternExamplesGenerateTheirEmbeddedPatternLines()
    {
        TestAssets.SkipUnlessAvailable();
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "transform_hatch_pattern.dxf");
        var source = DxfReader.Read(path)!;
        // Counts were measured by AutoCAD 2026 Hatch.Explode() on an isolated copy.
        // The first seven hatch boundaries are smaller than their scaled pattern spacing,
        // so AutoCAD produces no line geometry for them.
        var expectedPatterns = new Dictionary<string, (string Name, int ExplodedLineCount)>(StringComparer.OrdinalIgnoreCase)
        {
            ["62"] = ("AR-B816C", 0),
            ["64"] = ("AR-B88", 0),
            ["6C"] = ("AR-HBONE", 0),
            ["6E"] = ("AR-PARQ1", 0),
            ["72"] = ("AR-RSHKE", 0),
            ["78"] = ("BLOCKS", 0),
            ["90"] = ("BRICK_STRBOND", 0),
            ["1D6"] = ("ACAD_ISO10W100", 35),
            ["1D8"] = ("ANGLE", 18),
            ["1DA"] = ("ANSI33", 69)
        };
        var autoCadAnchorSegments = new Dictionary<string, double[][]>(StringComparer.OrdinalIgnoreCase)
        {
            ["1D6"] =
            [
                [129.35511776651532, 67.15544456622771, 0, 134.33476383827573, 70.03044456622766, 0],
                [152.66008138558124, 63.290063509461035, 0, 154.17562584220406, 64.16506350946106, 0]
            ],
            ["1D8"] =
            [
                [93.66170471066064, 44.49824947451023, 0, 98.0611137618856, 47.03824947451023, 0],
                [105.76007960152928, 51.483249474510465, 0, 103.62257960152917, 55.18550807568916, 0]
            ],
            ["1DA"] =
            [
                [111.26160407465761, 54.49432956796824, 0, 112.87873739097813, 60.529553267088716, 0],
                [134.9659663504659, 50.955779000862854, 0, 135.37684158456614, 52.48918625009675, 0]
            ]
        };
        foreach (var (handle, expected) in expectedPatterns)
        {
            var hatch = Assert.Single(source.Entities.OfType<ACadSharp.Entities.Hatch>(),
                entity => entity.Handle.ToString("X") == handle);
            Assert.Equal(expected.Name, hatch.Pattern.Name);
            Assert.NotEmpty(hatch.Pattern.Lines);
        }

        var outcome = DXFLoader.Load(path);
        try
        {
            var scene = Assert.IsType<Scene>(outcome.Scene);
            Assert.NotEqual(DxfLoadStatus.Failed, outcome.Result.Status);
            foreach (var (handle, expected) in expectedPatterns)
            {
                var geometryRanges = scene.Layers.SelectMany(layer => layer.Drawables)
                    .Where(mesh => mesh.primitiveType == GeometryPrimitive.Lines)
                    .SelectMany(mesh => mesh.EntityRanges
                        .Where(range => range.Entity.Handle == handle)
                        .Select(range => (Mesh: mesh, Range: range)))
                    .ToArray();
                var actualLineCount = (int)(geometryRanges.Sum(item => item.Range.VertexCount) / 2);
                Assert.Equal(expected.ExplodedLineCount, actualLineCount);
                Assert.All(geometryRanges, item => Assert.True(item.Range.VertexCount >= 2 && item.Range.VertexCount % 2 == 0));
                if (autoCadAnchorSegments.TryGetValue(handle, out var expectedSegments))
                {
                    foreach (var expectedSegment in expectedSegments)
                    {
                        Assert.Contains(geometryRanges, item => Enumerable.Range(0, (int)item.Range.VertexCount / 2)
                            .Any(segmentIndex =>
                            {
                                var first = scene.Vertices[(int)(item.Mesh.vertexOffset + item.Range.FirstVertex + (uint)(segmentIndex * 2))].Position;
                                var second = scene.Vertices[(int)(item.Mesh.vertexOffset + item.Range.FirstVertex + (uint)(segmentIndex * 2 + 1))].Position;
                                return MatchesSegment(first, second, expectedSegment);
                            }));
                    }
                }
            }

            Assert.DoesNotContain(outcome.Result.Issues, issue => expectedPatterns.ContainsKey(issue.EntityHandle ?? string.Empty));
        }
        finally
        {
            outcome.Scene?.Dispose();
        }

        static bool MatchesSegment(Vec3 start, Vec3 end, IReadOnlyList<double> expected)
        {
            const double tolerance = 0.001;
            static bool Matches(
                Vec3 start,
                Vec3 end,
                IReadOnlyList<double> expected,
                int startOffset,
                int endOffset,
                double tolerance)
            {
                return Math.Abs(start.X - expected[startOffset]) <= tolerance &&
                       Math.Abs(start.Y - expected[startOffset + 1]) <= tolerance &&
                       Math.Abs(start.Z - expected[startOffset + 2]) <= tolerance &&
                       Math.Abs(end.X - expected[endOffset]) <= tolerance &&
                       Math.Abs(end.Y - expected[endOffset + 1]) <= tolerance &&
                       Math.Abs(end.Z - expected[endOffset + 2]) <= tolerance;
            }

            return Matches(start, end, expected, 0, 3, tolerance) ||
                   Matches(start, end, expected, 3, 0, tolerance);
        }
    }

    [Fact]
    public void ColumnsR2018MTextColumnFlowPreservesTextFromR2007LinkedColumns()
    {
        var examplesDirectory = TestAssets.ExamplesDxfDirectory!;
        var r2007 = DXFLoader.Load(Path.Combine(examplesDirectory, "columns_R2007.dxf"));
        var r2018 = DXFLoader.Load(Path.Combine(examplesDirectory, "columns_R2018.dxf"));

        try
        {
            Assert.NotNull(r2007.Scene);
            Assert.NotNull(r2018.Scene);
            var referenceColumns = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["95"] = ["95", "180"],
                ["A7"] = ["A7", "181"],
                ["B3"] = ["B3", "182"],
                ["DE"] = ["DE", "183", "184"],
                ["FA"] = ["FA", "185"],
                ["115"] = ["115", "186", "187"],
                ["137"] = ["137", "188", "189"],
                ["144"] = ["144", "18A", "18B"],
                ["150"] = ["150", "18C", "18D"],
                ["165"] = ["165", "18E", "18F", "190"]
            };
            static Vec3[] GetTextVertices(
                CadViewer3D.Scene.Scene scene,
                IEnumerable<string> handles)
            {
                return handles
                    .SelectMany(handle => GetEntityTextVertices(scene, handle))
                    .OrderBy(position => Math.Round(position.X, 3))
                    .ThenBy(position => Math.Round(position.Y, 3))
                    .ThenBy(position => Math.Round(position.Z, 3))
                    .ToArray();
            }

            foreach (var (mainHandle, linkedHandles) in referenceColumns)
            {
                foreach (var handle in linkedHandles)
                    Assert.Single(r2007.Scene!.Entities, entity => entity.Handle == handle);
                Assert.Single(r2018.Scene!.Entities, entity => entity.Handle == mainHandle);
                var expectedVertices = GetTextVertices(r2007.Scene!, linkedHandles);
                var actualVertices = GetTextVertices(r2018.Scene!, [mainHandle]);
                Assert.NotEmpty(actualVertices);
                Assert.Equal(expectedVertices.Length, actualVertices.Length);
                for (var index = 0; index < expectedVertices.Length; index++)
                {
                    Assert.True(
                        Math.Abs(expectedVertices[index].X - actualVertices[index].X) <= 1e-2f &&
                        Math.Abs(expectedVertices[index].Y - actualVertices[index].Y) <= 1e-2f &&
                        Math.Abs(expectedVertices[index].Z - actualVertices[index].Z) <= 1e-2f,
                        $"MTEXT #{mainHandle} vertex {index} mismatch: expected {expectedVertices[index]}, actual {actualVertices[index]}.");
                }
            }
        }
        finally
        {
            r2007.Scene?.Dispose();
            r2018.Scene?.Dispose();
        }
    }

    [Fact]
    public void ColumnsR2018Entity150PlacesOverflowColumnBreaksInThirdColumn()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "columns_R2018.dxf");
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.NotNull(outcome.Scene);
            Assert.Contains(
                outcome.Result.Issues,
                issue => issue.EntityHandle == "150" && issue.Kind == DxfLoadIssueKind.StyleDegraded);

            var lineMeshes = GetEntityTextMeshVertices(outcome.Scene!, "150");
            Assert.Equal(4, lineMeshes.Length);

            var lineBounds = lineMeshes
                .Select(vertices => (
                    MinX: vertices.Min(point => point.X),
                    MaxX: vertices.Max(point => point.X),
                    MinY: vertices.Min(point => point.Y),
                    MaxY: vertices.Max(point => point.Y)))
                .OrderBy(bounds => Math.Round(bounds.MinX, 1))
                .ThenByDescending(bounds => bounds.MaxY)
                .ToArray();

            const double insertX = 95.25995334005074;
            const double insertY = 106.1195416239736;
            const double columnPitch = 23.14515541989925 + 5.4632511217971;
            const double linePitch = 2.5 * 5.0 / 3.0;

            // Column 1 (index 0): Line 1 and Line 2 inside the 7.0885-high column box (capacity = 2).
            Assert.InRange(lineBounds[0].MinX, insertX - 0.2, insertX + 1.0);
            Assert.InRange(lineBounds[1].MinX, insertX - 0.2, insertX + 1.0);
            Assert.InRange(lineBounds[0].MaxY - lineBounds[1].MaxY, linePitch - 0.05, linePitch + 0.05);

            // Column 2 (index 1) is empty; Column 3 (index 2) holds Line 3 (row 2) and Line 4 (row 4).
            var thirdColumnX = insertX + 2.0 * columnPitch;
            Assert.InRange(lineBounds[2].MinX, thirdColumnX - 0.2, thirdColumnX + 1.0);
            Assert.InRange(lineBounds[3].MinX, thirdColumnX - 0.2, thirdColumnX + 1.0);
            Assert.InRange(insertY - lineBounds[2].MaxY, 2.0 * linePitch - 0.1, 2.0 * linePitch + 0.1);
            Assert.InRange(insertY - lineBounds[3].MaxY, 4.0 * linePitch - 0.1, 4.0 * linePitch + 0.1);
            Assert.InRange(lineBounds[2].MinY - lineBounds[3].MinY, 2.0 * linePitch - 0.05, 2.0 * linePitch + 0.05);
            Assert.InRange(insertY - lineBounds[3].MinY, 19.1667 - 0.5, 19.1667 + 0.5);
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void StackedShxTextFlowsDownFromItsInsertionPoint()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "text_stacked_shx_font.dxf");
        var document = DxfReader.Read(path)!;
        var source = document.Entities.OfType<Text>().Single(entity => entity.Handle == Convert.ToUInt64("C12", 16));
        Assert.True(source.Style?.Flags.HasFlag(StyleFlags.VerticalText));
        Assert.Equal("Left...", source.Value);
        Assert.Equal(CADViewerControl.Tests.TextAlignment.BaselineLeft, NativeTextAlignment(source));

        var outcome = DXFLoader.Load(path);
        try
        {
            var meshes = GetEntityTextMeshVertices(outcome.Scene!, source.Handle.ToString("X"));
            Assert.Equal(source.Value.Count(character => !char.IsWhiteSpace(character)), meshes.Length);
            var ordered = meshes
                .Select(mesh => (
                    CenterY: mesh.Average(point => point.Y),
                    MaxY: mesh.Max(point => point.Y),
                    CenterX: mesh.Average(point => point.X)))
                .OrderByDescending(glyph => glyph.CenterY)
                .ToArray();
            Assert.True(
                ordered.Zip(ordered.Skip(1), (above, below) => above.CenterY > below.CenterY + source.Height * 0.5).All(descending => descending),
                "Stacked TEXT characters must run from top to bottom.");
            var stroke = source.Height * 0.05;
            Assert.InRange(ordered[0].MaxY, source.InsertPoint.Y - 0.02, source.InsertPoint.Y + stroke + 0.05);
            Assert.InRange(ordered.Average(glyph => glyph.CenterX), source.InsertPoint.X - source.Height, source.InsertPoint.X + source.Height);

            var center = document.Entities.OfType<Text>().Single(entity => entity.Handle == Convert.ToUInt64("C13", 16));
            var right = document.Entities.OfType<Text>().Single(entity => entity.Handle == Convert.ToUInt64("C14", 16));
            Assert.Equal(CADViewerControl.Tests.TextAlignment.BaselineCenter, NativeTextAlignment(center));
            Assert.Equal(CADViewerControl.Tests.TextAlignment.BaselineRight, NativeTextAlignment(right));
            var sourceAnchorY = HasAlignmentPoint(source) ? source.AlignmentPoint.Y : source.InsertPoint.Y;
            Assert.Equal(sourceAnchorY, center.AlignmentPoint.Y, 3);
            Assert.Equal(sourceAnchorY, right.AlignmentPoint.Y, 3);
            var centerTop = TopOfTextMeshes(outcome.Scene!, center.Handle.ToString("X"));
            var rightTop = TopOfTextMeshes(outcome.Scene!, right.Handle.ToString("X"));
            Assert.True(centerTop > ordered[0].MaxY + source.Height, "Center alignment lifts the column so its middle, not its top, meets the anchor.");
            Assert.True(rightTop > centerTop + source.Height, "Right alignment lifts the column further so its end meets the anchor.");
        }
        finally
        {
            outcome.Scene?.Dispose();
        }

        static float TopOfTextMeshes(Scene scene, string handle) =>
            GetEntityTextMeshVertices(scene, handle).Max(mesh => mesh.Max(point => point.Y));
    }

    [Fact]
    public void StackedAlignedTextFollowsTheColumnBetweenItsAlignmentPoints()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "text_stacked_shx_font.dxf");
        var document = DxfReader.Read(path)!;
        var source = document.Entities.OfType<Text>().Single(entity => entity.Handle == Convert.ToUInt64("C09", 16));
        Assert.Equal("Aligned alignment", source.Value);
        Assert.Equal(CADViewerControl.Tests.TextAlignment.Aligned, NativeTextAlignment(source));
        var start = new Vec2(0.118849688059f, 43.40279602162f);
        var end = new Vec2(5.118849688059f, 44.65279602162f);
        var axis = end - start;
        var axisLength = axis.Length;
        var direction = axis / axisLength;

        var outcome = DXFLoader.Load(path);
        try
        {
            var meshes = GetEntityTextMeshVertices(outcome.Scene!, source.Handle.ToString("X"));
            Assert.Equal(source.Value.Count(character => !char.IsWhiteSpace(character)), meshes.Length);
            var projections = meshes
                .Select(mesh =>
                {
                    var center = new Vec2(mesh.Average(point => point.X), mesh.Average(point => point.Y));
                    var offset = center - start;
                    return Vec2.Dot(offset, direction);
                })
                .OrderBy(projection => projection)
                .ToArray();
            Assert.True(
                projections.Zip(projections.Skip(1), (previous, next) => next > previous + source.Height * 0.3).All(advancing => advancing),
                "Aligned stacked characters must advance along the column axis.");
            Assert.InRange(projections[0], -source.Height, source.Height);
            Assert.InRange(projections[^1], axisLength - source.Height * 4, axisLength + source.Height);
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Theory]
    [InlineData("F4A", "F4B", true)]
    [InlineData("F91", "F92", true)]
    [InlineData("1014", "1015", false)]
    public void StackedMirroredAlignedTextStaysBetweenItsAlignmentPoints(string textHandle, string lineHandle, bool walksBackward)
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "text_stacked_shx_font.dxf");
        var document = DxfReader.Read(path)!;
        var source = document.Entities.OfType<Text>().Single(entity => entity.Handle == Convert.ToUInt64(textHandle, 16));
        var line = document.Entities.OfType<Line>().Single(entity => entity.Handle == Convert.ToUInt64(lineHandle, 16));
        Assert.NotEqual(TextMirrorFlag.None, source.Mirror & (TextMirrorFlag.Backward | TextMirrorFlag.UpsideDown));
        var start = new Vec2((float)line.StartPoint.X, (float)line.StartPoint.Y);
        var end = new Vec2((float)line.EndPoint.X, (float)line.EndPoint.Y);
        var axis = end - start;
        var axisLength = axis.Length;
        var direction = axis / axisLength;

        var outcome = DXFLoader.Load(path);
        try
        {
            var meshes = GetEntityTextMeshVertices(outcome.Scene!, source.Handle.ToString("X"));
            Assert.Equal(source.Value.Count(character => !char.IsWhiteSpace(character)), meshes.Length);
            var placed = meshes
                .Select(mesh =>
                {
                    var center = new Vec2(mesh.Average(point => point.X), mesh.Average(point => point.Y));
                    var offset = center - start;
                    return (
                        Along: Vec2.Dot(offset, direction),
                        Side: Math.Abs(offset.X * direction.Y - offset.Y * direction.X));
                })
                .ToArray();
            Assert.All(placed, glyph => Assert.InRange(glyph.Side, 0, source.Height));
            var first = walksBackward ? axisLength : 0;
            var last = walksBackward ? 0 : axisLength;
            Assert.InRange(placed[0].Along, first - source.Height, first + source.Height);
            Assert.InRange(placed[^1].Along, last - source.Height, last + source.Height);
            Assert.True(
                placed.Zip(placed.Skip(1), (previous, next) => walksBackward
                    ? next.Along < previous.Along - source.Height * 0.3
                    : next.Along > previous.Along + source.Height * 0.3).All(ordered => ordered),
                "Mirrored aligned stacked text keeps string order and stays on the alignment segment.");
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void ImageViewportsCorpusAppliesRectangularPolygonalInvertedClippingAndFrames()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "image", "viewports.dxf");
        var document = DxfReader.Read(path)!;
        var invertedImage = document.Entities.OfType<RasterImage>()
            .Single(entity => entity.Handle == 0x7E9);
        Assert.Equal(ClipMode.Inside, invertedImage.ClipMode);

        var outcome = DXFLoader.Load(path);
        try
        {
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.NotNull(outcome.Scene);
            Assert.Empty(outcome.Result.Issues);
            var scene = outcome.Scene!;

            // #77F: Image Full (unclipped 280=0) spans full image extents with a 4-edge frame.
            var fullTris = GetEntityTexturedTriangles(scene, "77F");
            Assert.NotEmpty(fullTris);
            AssertBounds(fullTris, 2.9821f, 38.2598f, 65.8448f, 89.3751f);
            var fullFrame = GetEntityLineSegments(scene, "77F").ToArray();
            Assert.Equal(4, fullFrame.Length);
            AssertSegmentBounds(fullFrame, 2.9821f, 38.2598f, 65.8448f, 89.3751f);

            // #788: Image Clipped Rect (2-vertex rectangular clip 71=1, 280=1, 290=0).
            var rectTris = GetEntityTexturedTriangles(scene, "788");
            Assert.NotEmpty(rectTris);
            AssertBounds(rectTris, 53.0148f, 71.3360f, 70.8977f, 85.0612f);
            var rectUvs = rectTris.SelectMany(triangle => new[] { triangle.A.TexCoord, triangle.B.TexCoord, triangle.C.TexCoord }).ToArray();
            Assert.InRange(rectUvs.Min(uv => uv.X), 0.213f, 0.216f);
            Assert.InRange(rectUvs.Max(uv => uv.X), 0.732f, 0.735f);
            Assert.InRange(rectUvs.Min(uv => uv.Y), 0.213f, 0.216f);
            Assert.InRange(rectUvs.Max(uv => uv.Y), 0.815f, 0.818f);
            var rectFrame = GetEntityLineSegments(scene, "788").ToArray();
            Assert.Equal(4, rectFrame.Length);
            AssertSegmentBounds(rectFrame, 53.0148f, 71.3360f, 70.8977f, 85.0612f);

            // #78E: Image Clipped Polygonal Convex (flat edge on top at Y=86.6052, bottom at Y=69.9105).
            var convexTris = GetEntityTexturedTriangles(scene, "78E");
            Assert.NotEmpty(convexTris);
            AssertBounds(convexTris, 85.8359f, 113.6604f, 69.9105f, 86.6052f);
            Assert.True(TrianglesContainPoint(convexTris, 100f, 85.5f), "Upper flat-top region of convex clip must be covered.");
            Assert.False(TrianglesContainPoint(convexTris, 86f, 70.5f), "Cut-away lower-left corner must stay empty.");
            var convexFrame = GetEntityLineSegments(scene, "78E").ToArray();
            Assert.Equal(6, convexFrame.Length);

            // #79A: Image Clipped Polygonal Concave (C-shape aligned to reference grid lines #7A0-#7A5).
            var concaveTris = GetEntityTexturedTriangles(scene, "79A");
            Assert.NotEmpty(concaveTris);
            AssertBounds(concaveTris, 16.0839f, 44.7308f, 32.2953f, 46.8701f);
            Assert.True(TrianglesContainPoint(concaveTris, 24f, 44.0f), "Top arm must be covered.");
            Assert.True(TrianglesContainPoint(concaveTris, 38f, 39.5f), "Right arm must be covered.");
            Assert.True(TrianglesContainPoint(concaveTris, 24f, 35.0f), "Bottom arm must be covered.");
            Assert.False(TrianglesContainPoint(concaveTris, 24f, 39.5f), "Concave middle notch must stay empty.");
            var concaveFrame = GetEntityLineSegments(scene, "79A").ToArray();
            Assert.Equal(8, concaveFrame.Length);

            // #7E9: Image Clipped Rect Outside (inverted 2-vertex rect 290=1 punches a central hole).
            var invertedTris = GetEntityTexturedTriangles(scene, "7E9");
            Assert.NotEmpty(invertedTris);
            AssertBounds(invertedTris, 67.2498f, 102.5275f, 26.3819f, 49.9122f);
            Assert.False(TrianglesContainPoint(invertedTris, 84.0f, 38.5f), "Central inverted-clip hole must be empty.");
            Assert.True(TrianglesContainPoint(invertedTris, 70.0f, 38.5f), "Left outer band must be covered.");
            Assert.True(TrianglesContainPoint(invertedTris, 98.0f, 38.5f), "Right outer band must be covered.");
            Assert.True(TrianglesContainPoint(invertedTris, 84.0f, 48.0f), "Top outer band must be covered.");
            Assert.True(TrianglesContainPoint(invertedTris, 84.0f, 29.0f), "Bottom outer band must be covered.");
            var invertedFrame = GetEntityLineSegments(scene, "7E9").ToArray();
            Assert.Equal(4, invertedFrame.Length);
            AssertSegmentBounds(invertedFrame, 74.8103f, 93.1315f, 31.4348f, 45.5983f);
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void ImagesCorpusPolygonalClipUsesTopDownPixelCoordinates()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "image", "images.dxf");
        var outcome = DXFLoader.Load(path);
        try
        {
            Assert.NotNull(outcome.Scene);
            var clippedTris = GetEntityTexturedTriangles(outcome.Scene!, "11A");
            Assert.NotEmpty(clippedTris);
            var uvs = clippedTris
                .SelectMany(triangle => new[] { triangle.A.TexCoord, triangle.B.TexCoord, triangle.C.TexCoord })
                .ToArray();
            // #11A vertices touch py=-0.5 (top edge v=1) and reach py=562.17 (v≈0.156).
            Assert.InRange(uvs.Max(uv => uv.Y), 0.999f, 1.001f);
            Assert.InRange(uvs.Min(uv => uv.Y), 0.15f, 0.17f);
            Assert.All(uvs, uv =>
            {
                Assert.InRange(uv.X, -1e-4f, 1.0001f);
                Assert.InRange(uv.Y, -1e-4f, 1.0001f);
            });
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    private static (CadViewer3D.Scene.Vertex A, CadViewer3D.Scene.Vertex B, CadViewer3D.Scene.Vertex C)[] GetEntityTexturedTriangles(Scene scene, string handle)
    {
        var entity = Assert.Single(scene.EntityMappings.Values, item => item.Handle == handle);
        var triangles = new List<(CadViewer3D.Scene.Vertex A, CadViewer3D.Scene.Vertex B, CadViewer3D.Scene.Vertex C)>();
        foreach (var mesh in scene.Layers.SelectMany(layer => layer.Drawables)
                     .Where(mesh => mesh.primitiveType == GeometryPrimitive.Triangles && mesh.RenderState.TextureIndex >= 0))
        {
            foreach (var range in mesh.EntityRanges.Where(range => ReferenceEquals(range.Entity, entity)))
            {
                var offset = mesh.vertexOffset + (int)range.FirstVertex;
                var count = (int)range.VertexCount;
                for (var index = 0; index + 2 < count; index += 3)
                {
                    triangles.Add((
                        scene.Vertices[offset + index],
                        scene.Vertices[offset + index + 1],
                        scene.Vertices[offset + index + 2]));
                }
            }
        }

        return triangles.ToArray();
    }

    private static void AssertBounds(
        (CadViewer3D.Scene.Vertex A, CadViewer3D.Scene.Vertex B, CadViewer3D.Scene.Vertex C)[] triangles,
        float minX,
        float maxX,
        float minY,
        float maxY,
        float tolerance = 1e-2f)
    {
        var positions = triangles.SelectMany(triangle => new[] { triangle.A.Position, triangle.B.Position, triangle.C.Position }).ToArray();
        Assert.InRange(positions.Min(point => point.X), minX - tolerance, minX + tolerance);
        Assert.InRange(positions.Max(point => point.X), maxX - tolerance, maxX + tolerance);
        Assert.InRange(positions.Min(point => point.Y), minY - tolerance, minY + tolerance);
        Assert.InRange(positions.Max(point => point.Y), maxY - tolerance, maxY + tolerance);
    }

    private static void AssertSegmentBounds(
        (Vec3 Start, Vec3 End)[] segments,
        float minX,
        float maxX,
        float minY,
        float maxY,
        float tolerance = 1e-2f)
    {
        var positions = segments.SelectMany(segment => new[] { segment.Start, segment.End }).ToArray();
        Assert.InRange(positions.Min(point => point.X), minX - tolerance, minX + tolerance);
        Assert.InRange(positions.Max(point => point.X), maxX - tolerance, maxX + tolerance);
        Assert.InRange(positions.Min(point => point.Y), minY - tolerance, minY + tolerance);
        Assert.InRange(positions.Max(point => point.Y), maxY - tolerance, maxY + tolerance);
    }

    private static bool TrianglesContainPoint((CadViewer3D.Scene.Vertex A, CadViewer3D.Scene.Vertex B, CadViewer3D.Scene.Vertex C)[] triangles, float x, float y)
    {
        static float Cross(Vec3 first, Vec3 second, float px, float py) =>
            (second.X - first.X) * (py - first.Y) - (second.Y - first.Y) * (px - first.X);

        foreach (var (a, b, c) in triangles)
        {
            var c1 = Cross(a.Position, b.Position, x, y);
            var c2 = Cross(b.Position, c.Position, x, y);
            var c3 = Cross(c.Position, a.Position, x, y);
            if ((c1 >= -1e-4f && c2 >= -1e-4f && c3 >= -1e-4f) ||
                (c1 <= 1e-4f && c2 <= 1e-4f && c3 <= 1e-4f))
            {
                return true;
            }
        }

        return false;
    }
    private static TextAlignment NativeTextAlignment(TextEntity text)
    {
        if (text.VerticalAlignment == TextVerticalAlignmentType.Baseline)
        {
            return text.HorizontalAlignment switch
            {
                TextHorizontalAlignment.Center => TextAlignment.BaselineCenter,
                TextHorizontalAlignment.Right => TextAlignment.BaselineRight,
                TextHorizontalAlignment.Aligned => TextAlignment.Aligned,
                TextHorizontalAlignment.Middle => TextAlignment.Middle,
                TextHorizontalAlignment.Fit => TextAlignment.Fit,
                _ => TextAlignment.BaselineLeft
            };
        }

        return (text.VerticalAlignment, text.HorizontalAlignment) switch
        {
            (TextVerticalAlignmentType.Top, TextHorizontalAlignment.Center) => TextAlignment.TopCenter,
            (TextVerticalAlignmentType.Top, TextHorizontalAlignment.Right) => TextAlignment.TopRight,
            (TextVerticalAlignmentType.Middle, TextHorizontalAlignment.Center) => TextAlignment.MiddleCenter,
            (TextVerticalAlignmentType.Middle, TextHorizontalAlignment.Right) => TextAlignment.MiddleRight,
            (TextVerticalAlignmentType.Bottom, TextHorizontalAlignment.Center) => TextAlignment.BottomCenter,
            (TextVerticalAlignmentType.Bottom, TextHorizontalAlignment.Right) => TextAlignment.BottomRight,
            (TextVerticalAlignmentType.Top, _) => TextAlignment.TopLeft,
            (TextVerticalAlignmentType.Middle, _) => TextAlignment.MiddleLeft,
            _ => TextAlignment.BottomLeft
        };
    }

}
