// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Diagnostics;
using System.IO;
using CadViewer3D.Load;
using CadViewer3D.Mathematics;
using CadViewer3D.Render;
using CadViewer3D.Render;
using CadViewer3D.Scene;
using OpenTK.Mathematics;
using Xunit;
using Xunit.Abstractions;

namespace CADViewerControl.Tests;

/// <summary>Keep large-DXF ordered-collect timing out of parallel collections.</summary>
[Collection(nameof(LargeDxfPerformanceCollection))]
public sealed class OrderedCollectPerformanceTests
{
    /// <summary>Regression gate: full-view reuse of the prebuilt buffer must stay far below the old ~200ms sort path.</summary>
    private static readonly TimeSpan FullViewCollectBudget = TimeSpan.FromMilliseconds(30);

    private readonly ITestOutputHelper _output;

    public OrderedCollectPerformanceTests(ITestOutputHelper output) => _output = output;

    [Fact]
    [Trait("Category", "Performance")]
    public void LargeDrawingOrderedCollectStaysWithinBudgetAndCachesFrustum()
    {
        var path = ResolvePerformanceDrawingPath();
        if (path == null)
        {
            _output.WriteLine(
                "Skipped: performance DXF not found under models/, CADVIEWER_TEST_ASSETS, or sibling test-assets.");
            return;
        }

        var outcome = DXFLoader.Load(path);
        Assert.NotNull(outcome.Scene);
        using var scene = outcome.Scene!;
        Assert.NotNull(scene.SpatialIndex);
        Assert.True(scene.HasOrderedPlanarEntities);

        var width = 1920f;
        var height = 1080f;
        var center = scene.AABB.IsValid ? scene.AABB.Center() : Vec3.Zero;
        var size = scene.AABB.IsValid ? scene.AABB.Size() : new Vec3(1f);
        var maxSize = Math.Max(size.X, size.Y);
        var orthoScale = maxSize / Math.Min(width, height) * 1.2f;
        var frustum = MakeOrthoFrustum(center, width, height, orthoScale);

        var ordered = new List<OrderedDrawBatch>();
        var arrays = new List<ChunkDrawArraysCommand>();
        var elements = new List<ChunkDrawElementsCommand>();

        var sw = Stopwatch.StartNew();
        var changed = scene.SpatialIndex!.CollectVisibleOrderedBatches(
            frustum, scene.Layers, ordered, arrays, elements);
        sw.Stop();
        Assert.True(changed);
        var firstMs = sw.Elapsed.TotalMilliseconds;
        var commandCount = arrays.Count + elements.Count;
        _output.WriteLine(
            $"First collect: {firstMs:F1} ms, batches={ordered.Count}, commands={commandCount}, entries={scene.SpatialIndex.OrderedPlanarEntryCount}");
        Assert.True(commandCount > 100_000, "Expected a dense ordered command set for this fixture.");
        Assert.True(
            sw.Elapsed <= FullViewCollectBudget,
            $"Ordered collect took {firstMs:F1}ms; budget is ≤ {FullViewCollectBudget.TotalMilliseconds:F0}ms.");

        sw.Restart();
        changed = scene.SpatialIndex.CollectVisibleOrderedBatches(
            frustum, scene.Layers, ordered, arrays, elements);
        sw.Stop();
        _output.WriteLine($"Cached collect: {sw.Elapsed.TotalMilliseconds:F1} ms, changed={changed}");
        Assert.False(changed);
        Assert.True(sw.ElapsedMilliseconds <= 2, $"Cached ordered collect should be near no-op, took {sw.ElapsedMilliseconds}ms.");
        Assert.Equal(commandCount, arrays.Count + elements.Count);

        var zoomed = MakeOrthoFrustum(center, width, height, orthoScale * 0.1f);
        sw.Restart();
        changed = scene.SpatialIndex.CollectVisibleOrderedBatches(
            zoomed, scene.Layers, ordered, arrays, elements);
        sw.Stop();
        _output.WriteLine(
            $"Zoomed collect: {sw.Elapsed.TotalMilliseconds:F1} ms, changed={changed}, commands={arrays.Count + elements.Count}");
        Assert.True(changed);
        Assert.True(arrays.Count + elements.Count < commandCount);
    }

    private static string? ResolvePerformanceDrawingPath()
    {
        const string fileName = "PJ-HD850K1U62-T0LBK9性能测试2D.dxf";
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var candidates = new List<string>
        {
            Path.Combine(repoRoot, "models", fileName),
        };
        if (TestAssets.ExternalRoot is not null)
            candidates.Add(Path.Combine(TestAssets.ExternalRoot, fileName));

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }

    private static ViewFrustum MakeOrthoFrustum(Vec3 center, float width, float height, float orthoScale)
    {
        var parent = Transform.Identity;
        parent.Translation = OpenTkAdapter.ToOpenTk(center);
        var view = Matrix4.Invert(Transform.Identity.GetMatrix() * parent.GetMatrix());
        var w = width / 2 * orthoScale;
        var h = height / 2 * orthoScale;
        var proj = Matrix4.CreateOrthographicOffCenter(-w, w, -h, h, -1000, -view.Row3.Z + 1000);
        return new ViewFrustum(OpenTkAdapter.FromOpenTk(view * proj));
    }
}
