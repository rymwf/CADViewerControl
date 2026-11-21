using System.IO;
using ACadSharp.Entities;
using CSMath;

namespace CadViewer3D.Load
{
    internal static partial class DXFLoader
    {
        private static IReadOnlyList<HatchPattern.Line> ResolveHatchPatternLines(
            Hatch hatch,
            LoadContext context,
            out string? issue)
        {
            issue = null;
            if (hatch.Pattern?.Lines is { Count: > 0 } embedded)
                return embedded;

            var name = hatch.Pattern?.Name;
            if (hatch.PatternType is not (HatchPatternType.Predefined or HatchPatternType.Custom) ||
                string.IsNullOrWhiteSpace(name))
            {
                issue = "embedded line definitions are unavailable";
                return [];
            }

            if (!context.HatchPatterns.TryGetPattern(name, out var template, out issue))
                return [];

            if (!double.IsFinite(hatch.PatternAngle) || !double.IsFinite(hatch.PatternScale) || hatch.PatternScale <= Epsilon)
            {
                issue = "the PAT definition could not be placed because the DXF angle or scale is invalid";
                return [];
            }

            // PAT templates are shared within this load. Rotate and scale this copy only;
            // the generator adds the hatch origin after converting to OCS line coordinates.
            var resolved = template.Clone();
            resolved.Update(XY.Zero, hatch.PatternAngle, hatch.PatternScale);
            return resolved.Lines;
        }

        private sealed class HatchPatternCatalog(string baseDirectory, IReadOnlyList<string> files, CancellationToken cancellation)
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
}
