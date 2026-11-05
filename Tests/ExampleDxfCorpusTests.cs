using System.IO;
using CadViewer3D;
using CadViewer3D.Load;
using Xunit;
using Xunit.Abstractions;

namespace CADViewerControl.Tests;

public sealed class ExampleDxfCorpusTests
{
    private sealed record ExpectedOutcome(
        DxfLoadStatus Status,
        int LoadedEntityCount,
        int SkippedEntityCount,
        int IssueCount,
        string? ErrorMessage = null);

    private static readonly IReadOnlyDictionary<string, ExpectedOutcome> ExpectedOutcomes =
        new Dictionary<string, ExpectedOutcome>(StringComparer.OrdinalIgnoreCase)
        {
            ["3dface.dxf"] = new(DxfLoadStatus.PartialSuccess, 55, 16, 16),
            ["acad_table_simple.dxf"] = new(DxfLoadStatus.Success, 1, 0, 0),
            ["acad_table_with_blk_ref.dxf"] = new(DxfLoadStatus.Success, 1, 0, 0),
            ["caret_encoding.dxf"] = new(DxfLoadStatus.Success, 61, 0, 0),
            ["circle_radius_le_0.dxf"] = new(DxfLoadStatus.PartialSuccess, 0, 2, 2),
            ["clockwise_arcs_hatch.dxf"] = new(DxfLoadStatus.Success, 1, 0, 0),
            ["colors.dxf"] = new(DxfLoadStatus.Success, 28, 0, 0),
            ["columns_R2007.dxf"] = new(DxfLoadStatus.PartialSuccess, 69, 0, 7),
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
            ["Minimal_DXF_AC1009.dxf"] = new(DxfLoadStatus.Failed, 0, 0, 0, "older than AutoCAD 2000"),
            ["Minimal_DXF_AC1021.dxf"] = new(DxfLoadStatus.Success, 0, 0, 0),
            ["mtext_columns_R2000.dxf"] = new(DxfLoadStatus.PartialSuccess, 5, 4, 6),
            ["mtext_columns_R2007.dxf"] = new(DxfLoadStatus.PartialSuccess, 5, 4, 6),
            ["mtext_columns_R2018.dxf"] = new(DxfLoadStatus.PartialSuccess, 3, 0, 1),
            ["mtext_complex_inline_codes.dxf"] = new(DxfLoadStatus.PartialSuccess, 12, 0, 8),
            ["multi_insert_with_attribs.dxf"] = new(DxfLoadStatus.Success, 1, 0, 0),
            ["text.dxf"] = new(DxfLoadStatus.PartialSuccess, 218, 0, 2),
            ["text_alignments.dxf"] = new(DxfLoadStatus.Success, 58, 0, 0),
            ["text_fonts.dxf"] = new(DxfLoadStatus.Success, 1344, 0, 0),
            ["text_in_viewports.dxf"] = new(DxfLoadStatus.Success, 8, 0, 0),
            ["text_mirror_shx_font.dxf"] = new(DxfLoadStatus.Success, 672, 0, 0),
            ["text_mirror_true_type_font.dxf"] = new(DxfLoadStatus.Success, 672, 0, 0),
            ["text_negative_extrusion.dxf"] = new(DxfLoadStatus.PartialSuccess, 218, 0, 2),
            ["text_oblique_rotate.dxf"] = new(DxfLoadStatus.Success, 317, 0, 0),
            ["text_stacked_shx_font.dxf"] = new(DxfLoadStatus.Success, 439, 0, 0),
            ["text_stacked_true_type_font.dxf"] = new(DxfLoadStatus.Success, 439, 0, 0),
            ["transform_hatch_pattern.dxf"] = new(DxfLoadStatus.PartialSuccess, 24, 0, 7),
            ["uncommon.dxf"] = new(DxfLoadStatus.Success, 76, 0, 0),
            ["valid_lineweights.dxf"] = new(DxfLoadStatus.Success, 50, 0, 0),
            ["viewport_frozen_layers.dxf"] = new(DxfLoadStatus.Success, 4, 0, 0),
            ["visibility.dxf"] = new(DxfLoadStatus.Success, 6, 0, 0),
            ["VP4.dxf"] = new(DxfLoadStatus.Success, 6, 0, 0),
            ["wipeout_door.dxf"] = new(DxfLoadStatus.PartialSuccess, 149, 0, 5),
            ["wipeout_random.dxf"] = new(DxfLoadStatus.PartialSuccess, 30, 1, 1),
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
            var examplesDirectory = Path.Combine(AppContext.BaseDirectory, "Fixtures", "examples_dxf");
            var data = new TheoryData<string>();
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
        var examplesDirectory = Path.Combine(AppContext.BaseDirectory, "Fixtures", "examples_dxf");
        var actualPaths = Directory.GetFiles(examplesDirectory, "*.dxf", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(examplesDirectory, path))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var expectedPaths = ExpectedOutcomes.Keys
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Assert.Equal(expectedPaths, actualPaths);
    }

    [Theory]
    [MemberData(nameof(ExampleDxfPaths))]
    public void ExampleDxfMatchesItsExpectedLoadOutcome(string relativePath)
    {
        var examplesDirectory = Path.Combine(AppContext.BaseDirectory, "Fixtures", "examples_dxf");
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
            Assert.Equal(expected!.Status, outcome.Result.Status);
            Assert.Equal(expected.LoadedEntityCount, outcome.Result.LoadedEntityCount);
            Assert.Equal(expected.SkippedEntityCount, outcome.Result.SkippedEntityCount);
            Assert.Equal(expected.IssueCount, outcome.Result.Issues.Count);

            if (expected.Status == DxfLoadStatus.Failed)
            {
                Assert.Null(outcome.Scene);
                Assert.Contains(expected.ErrorMessage!, outcome.Result.ErrorMessage);
            }
            else
            {
                Assert.NotNull(outcome.Scene);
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
        var examplesDirectory = Path.Combine(AppContext.BaseDirectory, "Fixtures", "examples_dxf");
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
        var examplesDirectory = Path.Combine(AppContext.BaseDirectory, "Fixtures", "examples_dxf");
        var path = Path.Combine(examplesDirectory, "colors.dxf");
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.NotNull(outcome.Scene);
            var scene = outcome.Scene!;

            Assert.Contains(scene.Layers.Single(layer => layer.Name == "BLUE").Meshes,
                mesh => scene.InstanceAttributes[(int)mesh.firstInstance].Color == 0xFFFF0000u);
            Assert.Contains(scene.Layers.Single(layer => layer.Name == "RED").Meshes,
                mesh => scene.InstanceAttributes[(int)mesh.firstInstance].Color == 0xFF0000FFu);
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }
}
