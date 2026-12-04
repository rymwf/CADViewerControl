// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.IO;
using Xunit;

namespace CADViewerControl.Tests;

/// <summary>
/// Resolves bundled test drawings and optional external test assets.
/// </summary>
internal static class TestAssets
{
    public const string EnvVar = "CADVIEWER_TEST_ASSETS";
    public const string SiblingFolderName = "CADViewerControl-test-assets";

    public static string MissingExamplesMessage { get; } =
        "examples_dxf corpus not found under Tests/Fixtures (build output) or external test-assets. See Tests/Fixtures/README.md.";

    public static string MissingSampleMessage { get; } =
        "sample.dxf not found in the bundled Fixtures directory or external test-assets. See Tests/Fixtures/README.md.";

    /// <summary>True when the in-repo (or external fallback) examples_dxf corpus is available.</summary>
    public static bool Available => ExamplesDxfDirectory is not null;

    public static string? ExamplesDxfDirectory { get; } = ResolveExamplesDxfDirectory();

    public static string? ExternalRoot { get; } = ResolveExternalRoot();

    public static string? SampleDxfPath
    {
        get
        {
            var bundledPath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "sample.dxf");
            if (File.Exists(bundledPath))
                return bundledPath;

            if (ExternalRoot is null)
                return null;
            var path = Path.Combine(ExternalRoot, "sample.dxf");
            return File.Exists(path) ? path : null;
        }
    }

    public static bool TryGetExamplesFile(string relativeUnderExamplesDxf, out string fullPath)
    {
        fullPath = string.Empty;
        if (ExamplesDxfDirectory is null)
            return false;
        fullPath = Path.GetFullPath(Path.Combine(ExamplesDxfDirectory, relativeUnderExamplesDxf));
        return File.Exists(fullPath);
    }

    public static bool SkipIfUnavailable(Xunit.Abstractions.ITestOutputHelper? output = null)
    {
        if (Available)
            return false;
        output?.WriteLine(MissingExamplesMessage);
        return true;
    }

    public static void SkipUnlessAvailable()
        => Skip.If(!Available, MissingExamplesMessage);

    public static void SkipUnlessSampleAvailable()
        => Skip.If(SampleDxfPath is null, MissingSampleMessage);

    private static string? ResolveExamplesDxfDirectory()
    {
        foreach (var candidate in EnumerateExamplesCandidates())
        {
            if (Directory.Exists(candidate))
                return Path.GetFullPath(candidate);
        }

        return null;
    }

    private static IEnumerable<string> EnumerateExamplesCandidates()
    {
        yield return Path.Combine(AppContext.BaseDirectory, "Fixtures", "examples_dxf");

        var repoRoot = FindRepoRoot();
        if (repoRoot is not null)
            yield return Path.Combine(repoRoot, "Tests", "Fixtures", "examples_dxf");

        var external = ResolveExternalRoot();
        if (external is not null)
            yield return Path.Combine(external, "examples_dxf");
    }

    private static string? ResolveExternalRoot()
    {
        var fromEnv = Environment.GetEnvironmentVariable(EnvVar);
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            var envPath = Path.GetFullPath(fromEnv.Trim());
            if (Directory.Exists(envPath))
                return envPath;
        }

        var repoRoot = FindRepoRoot();
        if (repoRoot is null)
            return null;

        foreach (var candidate in new[]
                 {
                     Path.Combine(repoRoot, "..", SiblingFolderName),
                     Path.Combine(repoRoot, ".test-assets"),
                 })
        {
            var full = Path.GetFullPath(candidate);
            if (Directory.Exists(full))
                return full;
        }

        return null;
    }

    private static string? FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            var git = Path.Combine(dir.FullName, ".git");
            var sln = Path.Combine(dir.FullName, "CADViewerControl.sln");
            if (Directory.Exists(git) || File.Exists(git) || File.Exists(sln))
                return dir.FullName;
        }

        return null;
    }
}
