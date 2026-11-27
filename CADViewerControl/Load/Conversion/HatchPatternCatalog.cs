// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.IO;
using ACadSharp.Entities;

namespace CadViewer3D.Load
{
    internal sealed class HatchPatternCatalog(string baseDirectory, IReadOnlyList<string> files, CancellationToken cancellation)
    {
        private readonly Dictionary<string, HatchPattern> patterns = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> problems = [];
        private bool loaded;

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

            issue = files.Count == 0
                ? "line definitions are unavailable (no PAT files were configured)"
                : "no matching line definitions were found in the configured PAT files";
            if (problems.Count > 0)
                issue += $" ({string.Join(", ", problems)})";
            return false;
        }

        private void LoadFiles()
        {
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                cancellation.ThrowIfCancellationRequested();
                try
                {
                    var path = Path.GetFullPath(file, baseDirectory);
                    if (!visited.Add(path))
                        continue;

                    foreach (var pattern in HatchPattern.LoadFrom(path))
                    {
                        if (pattern.Lines.Count == 0)
                            problems.Add($"PAT file '{file}' defines '{pattern.Name}' without any lines");
                        else
                            patterns.TryAdd(pattern.Name, pattern);
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or FormatException)
                {
                    var problem = exception switch
                    {
                        FileNotFoundException or DirectoryNotFoundException => "was not found",
                        FormatException => $"is invalid ({exception.Message})",
                        _ => $"could not be read ({exception.Message})"
                    };
                    problems.Add($"PAT file '{file}' {problem}");
                }
            }
        }
    }
}
