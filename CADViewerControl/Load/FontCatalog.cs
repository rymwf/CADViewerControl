// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Drawing;
using System.Drawing.Text;
using System.IO;
using ACadSharp.Tables;

namespace CadViewer3D.Load
{
    /// <summary>
    /// Resolves DXF text-style font names against search paths, substitutions, and fallbacks
    /// for a single load. Owns any <see cref="PrivateFontCollection"/> created from disk fonts.
    /// </summary>
    internal sealed class FontCatalog : IDisposable
    {
        private const string PrivateFontIdentityPrefix = "\u001fprivate-font:";
        private readonly string baseDirectory;
        private readonly FontOptions options;
        private readonly List<DxfLoadIssue> issues;
        private readonly Dictionary<string, EmbeddedShxFont.Unifont> unifonts = new(StringComparer.OrdinalIgnoreCase);
        // Only stores families that were actually found (installed or loaded from disk) — never a use-specific fallback.
        private readonly Dictionary<string, string> resolvedOutlineFamilies = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, PrivateFontCollection> privateFontsByPath = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, FontFamily> privateFontFamiliesByIdentity = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, float> privateFontCapHeightFractions = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string?> searchedFiles = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> reportedMissing = new(StringComparer.OrdinalIgnoreCase);
        private readonly object gate = new();
        private bool disposed;

        internal FontCatalog(string baseDirectory, FontOptions? options, List<DxfLoadIssue> issues)
        {
            this.baseDirectory = baseDirectory;
            this.options = options ?? FontOptions.Default;
            this.issues = issues;
            unifonts[EmbeddedShxFont.FontName] = EmbeddedShxFont.Embedded;
        }

        internal FontOptions Options => options;

        internal string FallbackLatin => options.FallbackLatinFontFamily;

        internal string FallbackCjk => options.FallbackCjkFontFamily;

        internal string GetFontName(TextStyle? style) => ResolvePrimaryFontName(style?.Filename);

        internal string GetCjkFontName(TextStyle? style)
        {
            var bigFont = style?.BigFontFilename;
            if (!string.IsNullOrWhiteSpace(bigFont))
            {
                var substituted = ApplySubstitution(bigFont);
                if (IsShxFileName(substituted))
                {
                    // Bigfont SHX pair composition is not implemented; map via substitution or CJK fallback.
                    ReportOnce(
                        $"bigfont:{substituted}",
                        DxfLoadIssueKind.StyleDegraded,
                        $"Bigfont SHX '{substituted}' is not composed with the primary SHX; using outline fallback '{FallbackCjk}'.");
                    return ResolveOutlineFamilyName(FallbackCjk, FallbackCjk);
                }

                return ResolveOutlineFamilyName(substituted, FallbackCjk);
            }

            var primary = GetSubstitutedPrimaryFontName(style?.Filename);
            if (!IsShxFileName(primary))
                return ResolveOutlineFamilyName(primary, FallbackCjk);

            return ResolveOutlineFamilyName(FallbackCjk, FallbackCjk);
        }

        /// <summary>Resolves an MTEXT <c>\f</c> font expression or STYLE primary file name.</summary>
        internal string ResolvePrimaryFontName(string? fontName)
        {
            var substituted = GetSubstitutedPrimaryFontName(fontName);

            if (IsShxFileName(substituted))
                return ResolveShxKey(substituted);

            return ResolveOutlineFamilyName(substituted, FallbackLatin);
        }

        private string GetSubstitutedPrimaryFontName(string? fontName) =>
            ApplySubstitution(string.IsNullOrWhiteSpace(fontName) ? "simplex.shx" : fontName.Trim());

        internal bool IsShapeFont(string? fontName) =>
            !string.IsNullOrEmpty(fontName) && TryGetUnifont(fontName, out _);

        internal bool TryGetUnifont(string fontName, out EmbeddedShxFont.Unifont font)
        {
            EnsureNotDisposed();
            lock (gate)
            {
                if (unifonts.TryGetValue(fontName, out font!))
                    return true;
            }

            if (EmbeddedShxFont.CanRender(fontName))
            {
                font = EmbeddedShxFont.Embedded;
                return true;
            }

            font = null!;
            return false;
        }

        internal bool HasGlyph(string fontName, int codePoint) =>
            TryGetUnifont(fontName, out var font) && font.HasGlyph(codePoint);

        internal FontFamily? FindOutlineFamily(string fontName)
        {
            EnsureNotDisposed();
            lock (gate)
            {
                using var installed = new InstalledFontCollection();
                return FindFamily(fontName, installed);
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed)
                    return;
                disposed = true;
                foreach (var privateFont in privateFontsByPath.Values)
                    privateFont.Dispose();
                privateFontsByPath.Clear();
                privateFontFamiliesByIdentity.Clear();
                privateFontCapHeightFractions.Clear();
            }
        }

        internal bool IsPrivateFont(string fontName)
        {
            lock (gate)
                return privateFontFamiliesByIdentity.ContainsKey(fontName);
        }

        internal bool TryGetPrivateFontCapHeightFraction(string fontName, out float fraction)
        {
            lock (gate)
                return privateFontCapHeightFractions.TryGetValue(fontName, out fraction);
        }

        internal void CachePrivateFontCapHeightFraction(string fontName, float fraction)
        {
            lock (gate)
                privateFontCapHeightFractions.TryAdd(fontName, fraction);
        }

        private string ResolveShxKey(string fileName)
        {
            var key = Path.GetFileName(fileName);
            lock (gate)
            {
                if (unifonts.ContainsKey(key))
                    return key;
            }

            // Drawing directory and FontOptions.SearchPaths win over the bundled font.
            var path = FindFile(key);
            string? error = null;
            if (path != null && EmbeddedShxFont.TryLoadFromFile(path, out var loaded, out error) && loaded != null)
            {
                lock (gate)
                    unifonts[key] = loaded;
                return key;
            }

            if (path != null && error != null)
            {
                ReportOnce(
                    $"shx-invalid:{key}",
                    DxfLoadIssueKind.StyleDegraded,
                    $"SHX font '{key}' at '{path}' could not be loaded as a unifont ({error}); using embedded simplex.");
                return UseEmbeddedUnifont(key);
            }

            // Bundled simplex.shx is an intentional built-in hit when no same-named file is on disk.
            if (IsBundledSimplexFileName(key))
                return UseEmbeddedUnifont(key);

            ReportOnce(
                $"shx-missing:{key}",
                DxfLoadIssueKind.MissingExternalResource,
                $"SHX font '{key}' was not found in the drawing directory or FontOptions.SearchPaths; using embedded simplex.");
            return UseEmbeddedUnifont(key);
        }

        private string UseEmbeddedUnifont(string key)
        {
            lock (gate)
                unifonts[key] = EmbeddedShxFont.Embedded;
            // Keep the STYLE file name as the catalog key so callers resolve the same logical font;
            // the value is the bundled unifont instance.
            return key;
        }

        private static bool IsBundledSimplexFileName(string fileName) =>
            string.Equals(fileName, "simplex.shx", StringComparison.OrdinalIgnoreCase);

        private string ResolveOutlineFamilyName(string fontNameOrFile, string fallback)
        {
            var substituted = fontNameOrFile;
            var familyHint = Path.GetFileNameWithoutExtension(substituted);
            if (string.IsNullOrWhiteSpace(familyHint))
                familyHint = fallback;

            lock (gate)
            {
                if (resolvedOutlineFamilies.TryGetValue(substituted, out var cached))
                    return cached;
            }

            // Prefer an on-disk TTF/OTF from search paths when the STYLE names a file.
            var extension = Path.GetExtension(substituted);
            if (extension.Length > 0 &&
                (extension.Equals(".ttf", StringComparison.OrdinalIgnoreCase) ||
                 extension.Equals(".otf", StringComparison.OrdinalIgnoreCase) ||
                 extension.Equals(".ttc", StringComparison.OrdinalIgnoreCase)))
            {
                var path = FindFile(Path.GetFileName(substituted));
                if (path != null)
                {
                    var family = TryAddPrivateFont(path);
                    if (family != null)
                    {
                        CacheResolvedOutlineFamily(substituted, family);
                        return family;
                    }
                }
            }

            lock (gate)
            {
                using var installed = new InstalledFontCollection();
                if (FindFamily(familyHint, installed) != null)
                {
                    // Cache only a real hit for this request name — never a caller-specific fallback.
                    resolvedOutlineFamilies[substituted] = familyHint;
                    return familyHint;
                }
            }

            // Fallbacks are Latin vs CJK specific; do not cache them under the missing name.
            using (var installed = new InstalledFontCollection())
            {
                if (FindFamily(fallback, installed) != null)
                    return fallback;
            }

            return familyHint;
        }

        private void CacheResolvedOutlineFamily(string key, string family)
        {
            lock (gate)
                resolvedOutlineFamilies[key] = family;
        }

        private string? TryAddPrivateFont(string path)
        {
            PrivateFontCollection? privateFont = null;
            try
            {
                var fullPath = Path.GetFullPath(path);
                lock (gate)
                {
                    var identity = PrivateFontIdentityPrefix + fullPath;
                    if (privateFontsByPath.ContainsKey(fullPath))
                        return identity;

                    privateFont = new PrivateFontCollection();
                    privateFont.AddFontFile(fullPath);
                    var families = privateFont.Families;
                    if (families.Length == 0)
                        return null;

                    privateFontsByPath[fullPath] = privateFont;
                    privateFontFamiliesByIdentity[identity] = families[0];
                    privateFont = null;
                    return identity;
                }
            }
            catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException)
            {
                ReportOnce(
                    $"ttf-invalid:{path}",
                    DxfLoadIssueKind.StyleDegraded,
                    $"Outline font '{path}' could not be loaded ({exception.Message}).");
                return null;
            }
            finally
            {
                privateFont?.Dispose();
            }
        }

        private string? FindFile(string fileName)
        {
            lock (gate)
            {
                if (searchedFiles.TryGetValue(fileName, out var cached))
                    return cached;
            }

            string? found = null;
            var candidates = new List<string> { baseDirectory };
            foreach (var searchPath in options.SearchPaths)
            {
                try
                {
                    candidates.Add(Path.GetFullPath(searchPath, baseDirectory));
                }
                catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    ReportOnce(
                        $"search-path:{searchPath}",
                        DxfLoadIssueKind.StyleDegraded,
                        $"Font search path '{searchPath}' is invalid ({exception.Message}).");
                }
            }

            foreach (var directory in candidates)
            {
                try
                {
                    var path = Path.Combine(directory, fileName);
                    if (File.Exists(path))
                    {
                        found = path;
                        break;
                    }
                }
                catch (Exception exception) when (exception is ArgumentException or IOException)
                {
                    ReportOnce(
                        $"search-dir:{directory}",
                        DxfLoadIssueKind.StyleDegraded,
                        $"Font search directory '{directory}' could not be read ({exception.Message}).");
                }
            }

            lock (gate)
                searchedFiles[fileName] = found;
            return found;
        }

        private string ApplySubstitution(string fontName)
        {
            if (options.Substitutions.TryGetValue(fontName, out var byExact))
                return byExact;

            var fileName = Path.GetFileName(fontName);
            if (!string.Equals(fileName, fontName, StringComparison.OrdinalIgnoreCase) &&
                options.Substitutions.TryGetValue(fileName, out var byFile))
                return byFile;

            var family = Path.GetFileNameWithoutExtension(fontName);
            if (!string.IsNullOrWhiteSpace(family) &&
                options.Substitutions.TryGetValue(family, out var byFamily))
                return byFamily;

            return fontName;
        }

        private FontFamily? FindFamily(string fontName, InstalledFontCollection installed)
        {
            if (privateFontFamiliesByIdentity.TryGetValue(fontName, out var privateFamily))
                return privateFamily;

            foreach (var family in installed.Families)
            {
                if (string.Equals(family.Name, fontName, StringComparison.OrdinalIgnoreCase))
                    return family;
            }

            foreach (var aliasGroup in FontFamilyAliases.Groups)
            {
                if (!aliasGroup.Any(alias => string.Equals(alias, fontName, StringComparison.OrdinalIgnoreCase)))
                    continue;

                foreach (var family in installed.Families)
                {
                    if (aliasGroup.Any(alias => string.Equals(family.Name, alias, StringComparison.OrdinalIgnoreCase)))
                        return family;
                }
            }

            return null;
        }

        private void ReportOnce(string key, DxfLoadIssueKind kind, string message)
        {
            if (!reportedMissing.Add(key))
                return;
            issues.Add(new DxfLoadIssue("STYLE", null, kind, message));
        }

        private void EnsureNotDisposed()
        {
            ObjectDisposedException.ThrowIf(disposed, this);
        }

        private static bool IsShxFileName(string fontName) =>
            string.Equals(Path.GetExtension(fontName), ".shx", StringComparison.OrdinalIgnoreCase);
    }
}
