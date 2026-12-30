// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.IO;
using ACadSharp.Entities;

namespace CadViewer3D.Load
{
    internal sealed class HatchPatternCatalog(
        string baseDirectory,
        IReadOnlyList<string> files,
        CancellationToken cancellation,
        string? applicationPatternsDirectory = null)
    {
        private readonly Dictionary<string, HatchPattern> patterns = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> problems = [];
        private bool loaded;
        private bool hasCandidateFiles;

        internal bool TryGetPattern(string name, out HatchPattern pattern, out string? issue)
        {
            if (!loaded)
            {
                LoadFiles();
                loaded = true;
            }

            if (patterns.TryGetValue(name, out pattern!))
            {
                issue = null;
                return true;
            }

            issue = !hasCandidateFiles && files.Count == 0
                ? "line definitions are unavailable (no PAT files were configured or found in the application's Patterns directory)"
                : "no matching line definitions were found in the configured PAT files or the application's Patterns directory";
            if (problems.Count > 0)
                issue += $" ({string.Join(", ", problems)})";
            return false;
        }

        private void LoadFiles()
        {
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in files)
            {
                cancellation.ThrowIfCancellationRequested();
                try
                {
                    string path;
                    if (string.IsNullOrWhiteSpace(baseDirectory))
                    {
                        if (!Path.IsPathRooted(entry))
                            continue;
                        path = Path.GetFullPath(entry);
                    }
                    else
                    {
                        path = Path.GetFullPath(entry, baseDirectory);
                    }
                    if (Directory.Exists(path))
                    {
                        LoadDirectory(path, entry, visited);
                    }
                    else
                    {
                        hasCandidateFiles = true;
                        LoadFile(path, entry, visited);
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or FormatException)
                {
                    hasCandidateFiles = true;
                    RecordFileProblem(entry, exception);
                }
            }

            var patternsDirectory = applicationPatternsDirectory ?? Path.Combine(AppContext.BaseDirectory, "Patterns");
            if (!string.IsNullOrWhiteSpace(patternsDirectory) && Directory.Exists(patternsDirectory))
                LoadDirectory(patternsDirectory, patternsDirectory, visited);
        }

        private void LoadDirectory(string directoryPath, string displayName, HashSet<string> visited)
        {
            try
            {
                var discoveredFiles = Directory.EnumerateFiles(directoryPath, "*.pat", SearchOption.TopDirectoryOnly)
                    .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase);
                foreach (var path in discoveredFiles)
                {
                    cancellation.ThrowIfCancellationRequested();
                    hasCandidateFiles = true;
                    LoadFile(path, Path.GetFileName(path), visited);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                problems.Add($"Patterns directory '{displayName}' could not be read ({exception.Message})");
            }
        }

        private void LoadFile(string path, string displayName, HashSet<string> visited)
        {
            if (!visited.Add(path))
                return;

            try
            {
                foreach (var pattern in HatchPattern.LoadFrom(path))
                {
                    if (pattern.Lines.Count == 0)
                        problems.Add($"PAT file '{displayName}' defines '{pattern.Name}' without any lines");
                    else
                        patterns.TryAdd(pattern.Name, pattern);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or FormatException)
            {
                RecordFileProblem(displayName, exception);
            }
        }

        private void RecordFileProblem(string displayName, Exception exception)
        {
            var problem = exception switch
            {
                FileNotFoundException or DirectoryNotFoundException => "was not found",
                FormatException => $"is invalid ({exception.Message})",
                _ => $"could not be read ({exception.Message})"
            };
            problems.Add($"PAT file '{displayName}' {problem}");
        }
    }
}
