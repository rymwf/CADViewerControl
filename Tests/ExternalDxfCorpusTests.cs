// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using CadViewer3D;
using CadViewer3D.Load;
using CadViewer3D.Scene;
using Xunit;
using Xunit.Abstractions;

namespace CADViewerControl.Tests;

public sealed class ExternalDxfCorpusTests(ITestOutputHelper output)
{
    private sealed record Snapshot(
        string SourceSha256, string Status, int Loaded, int Skipped,
        int Unsupported, int ConversionFailed, int MissingResources, int Degraded,
        int Layers, int Layouts, int Viewports, int Meshes, int Vertices, int Indices,
        string GeometrySha256);

    private sealed record Measurement(Snapshot Result, long? LoadMs, long? ParseMs, long? ConversionMs,
        long? RegistrationMs, long? PropertiesMs, long? GeometryMs, long? CoalesceMs, long? SpatialMs);

    // A single opt-in test keeps discovery, test names and CI artifacts free of customer paths.
    [SkippableFact]
    [Trait("Category", "LocalDxf")]
    public void LocalDrawingsMatchBaseline()
    {
        var mode = Environment.GetEnvironmentVariable("CADVIEWER_LOCAL_DXF");
        Skip.If(string.IsNullOrEmpty(mode) || Environment.GetEnvironmentVariable("CI") != null ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != null,
            "Local DXF regression is opt-in. See Tests/Fixtures/External/README.md.");
        Assert.True(mode is "capture" or "verify", "Use CADVIEWER_LOCAL_DXF=capture or verify.");
        var root = Path.Combine(TestAssets.FindRepoRoot()!, "Tests", "Fixtures", "External");
        var reports = Path.Combine(root, ".regression", $"net{Environment.Version.Major}");
        var baseline = Path.Combine(reports, "baseline.json");
        var current = MeasureDirectory(root);
        Directory.CreateDirectory(reports);
        File.WriteAllText(Path.Combine(reports, "latest.json"),
            JsonSerializer.Serialize(current, new JsonSerializerOptions { WriteIndented = true }));

        var failed = current.Values.Count(m => m.Result.Status == nameof(DxfLoadStatus.Failed));
        output.WriteLine($"Drawings: {current.Count}, failed: {failed}, total CPU load: {current.Values.Sum(m => m.LoadMs)} ms.");
        Assert.True(current.Count > 0, "No local DXF drawings were found.");
        Assert.True(failed == 0, "One or more local drawings failed to load. Inspect latest.json locally.");
        if (mode == "capture")
            return;

        Assert.True(File.Exists(baseline), "No local baseline. Review latest.json before accepting it.");
        var expected = JsonSerializer.Deserialize<Dictionary<string, Measurement>>(File.ReadAllText(baseline))!;
        Assert.True(Matches(expected, current), "Local DXF results changed. Compare baseline.json with latest.json locally.");
    }

    private static bool Matches(Dictionary<string, Measurement> expected, Dictionary<string, Measurement> current) =>
        expected.Count == current.Count && expected.All(pair =>
            current.TryGetValue(pair.Key, out var actual) && pair.Value.Result == actual.Result);

    private static Dictionary<string, Measurement> MeasureDirectory(string root)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false,
            MatchCasing = MatchCasing.CaseInsensitive
        };
        var results = new Dictionary<string, Measurement>();
        foreach (var path in Directory.EnumerateFiles(root, "*.dxf", options).Order(StringComparer.Ordinal))
            results.Add(Path.GetRelativePath(root, path), MeasureDrawing(path));
        return results;
    }

    private static Measurement MeasureDrawing(string path)
    {
        using var source = File.OpenRead(path);
        var sourceHash = Convert.ToHexString(SHA256.HashData(source));
        var outcome = DXFLoader.Load(path);
        using var model = outcome.Scene;
        var layouts = outcome.Layouts ?? [];
        try
        {
            using var geometry = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            void AppendVertices(Scene scene)
            {
                const int chunkSize = 16_384;
                for (var start = 0; start < scene.Vertices.Count; start += chunkSize)
                {
                    var count = Math.Min(chunkSize, scene.Vertices.Count - start);
                    geometry.AppendData(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(scene.Vertices)
                        .Slice(start, count)));
                }
            }

            void AppendIndices(Scene scene)
            {
                const int chunkSize = 32_768;
                for (var start = 0; start < scene.Indices.Count; start += chunkSize)
                {
                    var count = Math.Min(chunkSize, scene.Indices.Count - start);
                    geometry.AppendData(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(scene.Indices)
                        .Slice(start, count)));
                }
            }

            void AddGeometry(Scene? scene)
            {
                if (scene == null) return;
                AppendVertices(scene);
                AppendIndices(scene);
            }

            AddGeometry(model);
            foreach (var layout in layouts)
            {
                AddGeometry(layout.PaperScene);
                AddGeometry(layout.PaperSheetScene);
                AddGeometry(layout.ViewportBorderScene);
            }

            var result = outcome.Result;
            var profile = outcome.Profile;
            int Count(DxfLoadIssueKind kind) => result.Issues.Count(issue => issue.Kind == kind);
            var snapshot = new Snapshot(sourceHash, result.Status.ToString(), result.LoadedEntityCount,
                result.SkippedEntityCount, Count(DxfLoadIssueKind.UnsupportedEntity), Count(DxfLoadIssueKind.ConversionFailed),
                Count(DxfLoadIssueKind.MissingExternalResource), Count(DxfLoadIssueKind.StyleDegraded),
                model?.Layers.Count ?? 0, layouts.Count, layouts.Sum(l => l.Viewports.Count),
                profile?.MeshCount ?? 0, model?.Vertices.Count ?? 0, model?.Indices.Count ?? 0,
                Convert.ToHexString(geometry.GetHashAndReset()));
            return new Measurement(snapshot, profile?.TotalMilliseconds, profile?.ParseMilliseconds,
                profile?.EntityConversionMilliseconds, profile?.EntityRegistrationMilliseconds,
                profile?.PropertyCaptureMilliseconds, profile?.GeometryConversionMilliseconds,
                profile?.MeshCoalesceMilliseconds, profile?.SpatialIndexMilliseconds);
        }
        finally
        {
            foreach (var layout in layouts)
            {
                layout.PaperScene.Dispose();
                layout.PaperSheetScene?.Dispose();
                layout.ViewportBorderScene.Dispose();
            }
        }
    }

    [Fact]
    public void CorpusTracksNestedDrawingsAndGeometryButIgnoresTiming()
    {
        var root = Directory.CreateTempSubdirectory("local-dxf-test-");
        try
        {
            var nested = root.CreateSubdirectory("nested");
            var sample = Path.Combine(AppContext.BaseDirectory, "Fixtures", "examples_dxf", "3dface.dxf");
            File.Copy(sample, Path.Combine(root.FullName, "drawing.DXF"));
            File.Copy(sample, Path.Combine(nested.FullName, "drawing.DXF"));
            File.WriteAllText(Path.Combine(root.FullName, "resource.txt"), "ignored");
            var current = MeasureDirectory(root.FullName);
            Assert.Equal(2, current.Count);
            var item = current["drawing.DXF"];
            Assert.True(item.Result.Vertices > 0);
            var expected = JsonSerializer.Deserialize<Dictionary<string, Measurement>>(JsonSerializer.Serialize(current))!;
            current["drawing.DXF"] = item with { LoadMs = 99999 };
            Assert.True(Matches(expected, current));
            current["drawing.DXF"] = item with { Result = item.Result with { GeometrySha256 = "changed" } };
            Assert.False(Matches(expected, current));
            current.Remove("drawing.DXF");
            Assert.False(Matches(expected, current));
            Assert.False(Matches(current, expected));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
