// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.IO;
using ACadSharp.Tables;

namespace CadViewer3D.Load;

internal sealed class ShxShapeCatalog
{
    internal enum ResolutionKind
    {
        Found,
        FileFoundWithoutName,
        MissingName,
        MissingFile,
        InvalidFile,
        MissingShape,
        Ambiguous
    }

    internal readonly record struct Resolution(
        ResolutionKind Kind,
        string? FilePath = null,
        IReadOnlyList<string>? MatchingPaths = null);

    private readonly record struct Candidate(string Path, ShxShapeFile ShapeFile);

    private readonly Candidate[] candidates;
    private readonly string[] invalidPaths;
    private readonly Dictionary<string, Resolution> resolutions = new(StringComparer.OrdinalIgnoreCase);

    internal static ShxShapeCatalog Empty { get; } = new(string.Empty, [], FontOptions.Default);

    internal ShxShapeCatalog(string baseDirectory, IEnumerable<TextStyle> styles, FontOptions options)
    {
        ArgumentNullException.ThrowIfNull(styles);
        ArgumentNullException.ThrowIfNull(options);

        if (string.IsNullOrWhiteSpace(baseDirectory))
        {
            candidates = [];
            invalidPaths = [];
            return;
        }

        var searchDirectories = new List<string> { baseDirectory };
        foreach (var searchPath in options.SearchPaths)
        {
            try
            {
                searchDirectories.Add(Path.GetFullPath(searchPath, baseDirectory));
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // FontCatalog reports invalid configured paths while resolving text styles.
            }
        }
        searchDirectories.Add(Path.Combine(AppContext.BaseDirectory, "Fonts"));

        var filePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var style in styles.Where(style => style.IsShapeFile && !string.IsNullOrWhiteSpace(style.Filename)))
        {
            var filename = style.Filename.Trim().Trim('"');
            if (DXFLoader.IsUnsafeExternalPath(filename))
                continue;
            bool isRooted;
            try
            {
                isRooted = Path.IsPathRooted(filename);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }
            if (isRooted)
            {
                string? rootedFull = null;
                try
                {
                    rootedFull = Path.GetFullPath(filename);
                }
                catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
                {
                }

                if (rootedFull != null && File.Exists(rootedFull) && searchDirectories.Any(directory =>
                {
                    try
                    {
                        return DXFLoader.IsPathWithinDirectory(rootedFull, Path.GetFullPath(directory));
                    }
                    catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
                    {
                        return false;
                    }
                }))
                {
                    TryAddPath(rootedFull, filePaths);
                    continue;
                }

                var fallbackFileName = Path.GetFileName(filename);
                if (string.IsNullOrWhiteSpace(fallbackFileName))
                    continue;

                foreach (var directory in searchDirectories)
                {
                    try
                    {
                        var candidate = Path.GetFullPath(fallbackFileName, directory);
                        if (DXFLoader.IsPathWithinDirectory(candidate, Path.GetFullPath(directory)))
                            TryAddPath(candidate, filePaths);
                    }
                    catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
                    {
                        // An invalid resource reference is omitted from lookup candidates.
                    }
                }
                continue;
            }

            foreach (var directory in searchDirectories)
            {
                try
                {
                    var candidate = Path.GetFullPath(filename, directory);
                    if (DXFLoader.IsPathWithinDirectory(candidate, Path.GetFullPath(directory)))
                        TryAddPath(candidate, filePaths);
                }
                catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    // An invalid resource reference is omitted from lookup candidates.
                }
            }
        }

        var loaded = new List<Candidate>();
        var invalid = new List<string>();
        foreach (var path in filePaths)
        {
            if (!File.Exists(path))
                continue;
            if (ShxShapeFile.TryLoad(path, out var shapeFile))
                loaded.Add(new Candidate(path, shapeFile!));
            else
                invalid.Add(path);
        }

        candidates = loaded.ToArray();
        invalidPaths = invalid.ToArray();
    }

    internal Resolution Resolve(string shapeName, string? preferredFileName = null)
    {
        if (string.IsNullOrWhiteSpace(shapeName))
        {
            if (!string.IsNullOrWhiteSpace(preferredFileName))
            {
                var preferredFilename = NormalizePreferredFileName(preferredFileName);
                if (preferredFilename == null)
                    return new Resolution(ResolutionKind.MissingFile);
                var styleMatches = candidates
                    .Where(candidate => MatchesPreferredFile(candidate.Path, preferredFilename))
                    .Select(candidate => candidate.Path)
                    .ToArray();
                var invalidStyleMatches = invalidPaths
                    .Where(path => MatchesPreferredFile(path, preferredFilename))
                    .ToArray();
                return styleMatches.Length switch
                {
                    1 => new Resolution(ResolutionKind.FileFoundWithoutName, styleMatches[0]),
                    > 1 => new Resolution(ResolutionKind.Ambiguous, MatchingPaths: styleMatches),
                    _ when invalidStyleMatches.Length > 0 => new Resolution(ResolutionKind.InvalidFile, MatchingPaths: invalidStyleMatches),
                    _ => new Resolution(ResolutionKind.MissingFile)
                };
            }
            return new Resolution(ResolutionKind.MissingName);
        }

        var preferredName = NormalizePreferredFileName(preferredFileName);
        var cacheKey = $"{preferredName}\0{shapeName}";
        if (resolutions.TryGetValue(cacheKey, out var cached))
            return cached;

        var eligibleCandidates = preferredName == null
            ? candidates
            : candidates.Where(candidate => MatchesPreferredFile(candidate.Path, preferredName)).ToArray();
        var eligibleInvalidPaths = preferredName == null
            ? invalidPaths
            : invalidPaths.Where(path => MatchesPreferredFile(path, preferredName)).ToArray();
        var matches = eligibleCandidates
            .Where(candidate => candidate.ShapeFile.TryGetShapeNumber(shapeName, out _))
            .Select(candidate => candidate.Path)
            .ToArray();
        var resolution = matches.Length switch
        {
            1 => new Resolution(ResolutionKind.Found, matches[0]),
            > 1 => new Resolution(ResolutionKind.Ambiguous, MatchingPaths: matches),
            _ when eligibleCandidates.Length > 0 => new Resolution(ResolutionKind.MissingShape),
            _ when eligibleInvalidPaths.Length > 0 => new Resolution(ResolutionKind.InvalidFile, MatchingPaths: eligibleInvalidPaths),
            _ => new Resolution(ResolutionKind.MissingFile)
        };
        resolutions.Add(cacheKey, resolution);
        return resolution;
    }

    private static string? NormalizePreferredFileName(string? preferredFileName)
    {
        if (string.IsNullOrWhiteSpace(preferredFileName))
            return null;

        var value = preferredFileName.Trim().Trim('"');
        if (DXFLoader.IsUnsafeExternalPath(value))
            return null;
        try
        {
            return Path.IsPathRooted(value) ? Path.GetFullPath(value) : Path.GetFileName(value);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static bool MatchesPreferredFile(string candidatePath, string preferredFileName)
    {
        if (Path.IsPathRooted(preferredFileName))
        {
            if (string.Equals(Path.GetFullPath(candidatePath), preferredFileName, StringComparison.OrdinalIgnoreCase))
                return true;
            return !File.Exists(preferredFileName) &&
                   string.Equals(Path.GetFileName(candidatePath), Path.GetFileName(preferredFileName), StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(Path.GetFileName(candidatePath), preferredFileName, StringComparison.OrdinalIgnoreCase);
    }

    internal bool TryRender(string shapeName, Resolution resolution, out IReadOnlyList<ShxShapeFile.Stroke> strokes)
    {
        strokes = [];
        if (resolution.Kind != ResolutionKind.Found || string.IsNullOrWhiteSpace(resolution.FilePath))
            return false;

        foreach (var candidate in candidates)
        {
            if (!string.Equals(candidate.Path, resolution.FilePath, StringComparison.OrdinalIgnoreCase))
                continue;

            return candidate.ShapeFile.TryGetShapeNumber(shapeName, out var shapeNumber) &&
                   candidate.ShapeFile.TryRender(shapeNumber, out strokes);
        }

        return false;
    }

    private static void TryAddPath(string path, HashSet<string> paths)
    {
        try
        {
            paths.Add(Path.GetFullPath(path));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // Invalid paths are not usable resource candidates.
        }
    }
}
