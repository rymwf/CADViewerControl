using System.Diagnostics;
using System.IO;
using CadViewer3D;
using CadViewer3D.Load;
using Xunit;
using Xunit.Abstractions;

namespace CADViewerControl.Tests;

/// <summary>
/// Load-time benchmarks against large sample drawings.
/// Product target remains load ≤ 3s for ~100MB DXF (see DXFViewerRequirement3D.md);
/// this test enforces a looser regression ceiling until that target is met.
/// </summary>
public sealed class DxfLoadPerformanceTests
{
    /// <summary>Aspirational product requirement for ~100MB samples.</summary>
    private static readonly TimeSpan ProductLoadTarget = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Regression gate based on current loader performance for this ~119MB drawing
    /// (~15s locally). Fail only on large regressions, not the unmet 3s product target.
    /// </summary>
    private static readonly TimeSpan RegressionLoadBudget = TimeSpan.FromSeconds(30);

    private readonly ITestOutputHelper _output;

    public DxfLoadPerformanceTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    [Trait("Category", "Performance")]
    public void Performance2DDrawingReportsLoadTimeAndStaysWithinRegressionBudget()
    {
        // Large local-only sample under repo models/ (gitignored). Skip when absent.
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..", "models", "PJ-HD850K1U62-T0LBK9性能测试2D.dxf"));
        if (!File.Exists(path))
        {
            _output.WriteLine($"Skipped: performance DXF not found at {path}");
            return;
        }

        var fileSizeMb = new FileInfo(path).Length / (1024.0 * 1024.0);
        _output.WriteLine($"File: {path}");
        _output.WriteLine($"Size: {fileSizeMb:F2} MB");
        _output.WriteLine($"Product target: ≤ {ProductLoadTarget.TotalSeconds:F0} s");
        _output.WriteLine($"Regression budget: ≤ {RegressionLoadBudget.TotalSeconds:F0} s");

        var stopwatch = Stopwatch.StartNew();
        var outcome = DXFLoader.Load(path);
        stopwatch.Stop();

        _output.WriteLine($"Load elapsed: {stopwatch.Elapsed.TotalSeconds:F3} s ({stopwatch.ElapsedMilliseconds} ms)");
        _output.WriteLine($"Status: {outcome.Result.Status}");
        _output.WriteLine($"Loaded entities: {outcome.Result.LoadedEntityCount}");
        _output.WriteLine($"Skipped entities: {outcome.Result.SkippedEntityCount}");
        if (outcome.Result.Issues.Count > 0)
            _output.WriteLine($"Issues: {outcome.Result.Issues.Count}");
        if (stopwatch.Elapsed > ProductLoadTarget)
            _output.WriteLine($"Note: exceeds product target by {(stopwatch.Elapsed - ProductLoadTarget).TotalSeconds:F3} s.");

        try
        {
            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.True(outcome.Result.LoadedEntityCount > 0, "Expected at least one loaded entity.");
            Assert.True(
                stopwatch.Elapsed <= RegressionLoadBudget,
                $"Load took {stopwatch.Elapsed.TotalSeconds:F3}s, regression budget is ≤ {RegressionLoadBudget.TotalSeconds:F0}s.");
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }
}
