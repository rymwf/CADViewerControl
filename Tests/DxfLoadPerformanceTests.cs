// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Diagnostics;
using System.IO;
using System.Linq;
using CadViewer3D;
using CadViewer3D.Load;
using Xunit;
using Xunit.Abstractions;

namespace CADViewerControl.Tests;

/// <summary>Keep large-DXF timing independent of parallel test collections.</summary>
[CollectionDefinition(nameof(LargeDxfPerformanceCollection), DisableParallelization = true)]
public sealed class LargeDxfPerformanceCollection
{
}

/// <summary>
/// Load-time benchmarks against large sample drawings.
/// Product focus is an embeddable DXF viewer control (not a ≤3s hard gate);
/// this test guards against large regressions and prints a stage profile for tuning.
/// </summary>
[Collection(nameof(LargeDxfPerformanceCollection))]
public sealed class DxfLoadPerformanceTests
{
    /// <summary>Informational reference only; not a pass/fail gate.</summary>
    private static readonly TimeSpan InformationalLoadReference = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Regression gate based on current loader performance for this ~119MB drawing
    /// (~20s locally). Fail only on large regressions.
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
            "..", "..", "..", "..", "models", "PJ-HD850K1U62-T0LBK9性能测试2D.dxf"));
        if (!File.Exists(path))
        {
            _output.WriteLine($"Skipped: performance DXF not found at {path}");
            return;
        }

        var fileSizeMb = new FileInfo(path).Length / (1024.0 * 1024.0);
        _output.WriteLine($"File: {path}");
        _output.WriteLine($"Size: {fileSizeMb:F2} MB");
        _output.WriteLine($"Informational reference: ≤ {InformationalLoadReference.TotalSeconds:F0} s (not a hard gate)");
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
        if (outcome.Profile != null)
        {
            var profile = outcome.Profile;
            _output.WriteLine(profile.FormatSummary());
            _output.WriteLine(
                $"Stage share: parse={Share(profile.ParseMilliseconds, profile.TotalMilliseconds)}, " +
                $"entities={Share(profile.EntityConversionMilliseconds, profile.TotalMilliseconds)}, " +
                $"coalesce={Share(profile.MeshCoalesceMilliseconds, profile.TotalMilliseconds)}, " +
                $"spatial={Share(profile.SpatialIndexMilliseconds, profile.TotalMilliseconds)}");
            foreach (var pair in profile.EntityTypeCounts.OrderByDescending(p => p.Value))
                _output.WriteLine($"  entity type {pair.Key}: {pair.Value}");
        }
        if (stopwatch.Elapsed > InformationalLoadReference)
            _output.WriteLine(
                $"Note: exceeds informational {InformationalLoadReference.TotalSeconds:F0}s reference by " +
                $"{(stopwatch.Elapsed - InformationalLoadReference).TotalSeconds:F3} s (not a failure).");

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

    private static string Share(long partMs, long totalMs)
    {
        if (totalMs <= 0)
            return "n/a";
        return $"{100.0 * partMs / totalMs:F1}%";
    }
}
