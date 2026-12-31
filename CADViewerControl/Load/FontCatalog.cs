// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Drawing;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using ACadSharp.Tables;
using ACadSharp.XData;
using WpfFonts = System.Windows.Media.Fonts;

namespace CadViewer3D.Load
{
    /// <summary>
    /// Resolves DXF text-style font names against search paths, substitutions, and fallbacks
    /// for a single load. Owns any <see cref="PrivateFontCollection"/> created from disk fonts.
    /// </summary>
    internal sealed class FontCatalog : IDisposable
    {
        private const string PrivateFontIdentityPrefix = "\u001fprivate-font:";
        private static readonly Lazy<Dictionary<string, string>> InstalledFamilyNames = new(LoadInstalledFamilyNames);
        private static readonly Lazy<Dictionary<string, HashSet<string>>> InstalledOutlineFiles = new(IndexInstalledOutlineFiles);
        private readonly string baseDirectory;
        private readonly FontOptions options;
        private readonly List<DxfLoadIssue> issues;
        private readonly Dictionary<string, ShxResolution> unifonts = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, OutlineFontResolution> outlineResolutions = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (string? FaceKey, string ActualName)> outlineFallbacks = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, PrivateFontCollection> privateFontsByPath = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, FontFamily> privateFontFamiliesByIdentity = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, FontFamily> systemFontFamiliesByName = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, float> privateFontCapHeightFractions = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string?> searchedFiles = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> reportedMissing = new(StringComparer.OrdinalIgnoreCase);
        private readonly int preferredCodePage;
        private readonly object gate = new();
        private bool disposed;

        private readonly record struct OutlineFontResolution(string? FaceKey, string? Problem = null);
        private readonly record struct ShxResolution(StrokeFont? Font, string? Path, string? Error);

        internal FontCatalog(string baseDirectory, FontOptions? options, List<DxfLoadIssue> issues, string? dwgCodePage = null)
        {
            this.baseDirectory = baseDirectory;
            this.options = options ?? FontOptions.Default;
            this.issues = issues;
            preferredCodePage = ParseWindowsCodePage(dwgCodePage);
        }

        internal static int ParseWindowsCodePage(string? dwgCodePage)
        {
            if (string.IsNullOrWhiteSpace(dwgCodePage))
                return 0;

            var trimmed = dwgCodePage.Trim();
            if (TryParsePrefixedCodePage(trimmed, "ANSI", out var codePage) ||
                TryParsePrefixedCodePage(trimmed, "DOS", out codePage))
            {
                return codePage;
            }

            return trimmed.ToLowerInvariant() switch
            {
                "gb2312" => 936,
                "big5" => 950,
                "kcs5601" => 949,
                "johab" => 1361,
                "shift_jis" or "shift-jis" or "sjis" => 932,
                "ascii" => 20127,
                "utf-8" or "utf8" => 65001,
                "mac-roman" => 10000,
                "iso8859-1" or "iso88591" => 28591,
                "iso8859-2" or "iso88592" => 28592,
                "iso8859-3" or "iso88593" => 28593,
                "iso8859-4" or "iso88594" => 28594,
                "iso8859-5" or "iso88595" => 28595,
                "iso8859-6" or "iso88596" => 28596,
                "iso8859-7" or "iso88597" => 28597,
                "iso8859-8" or "iso88598" => 28598,
                "iso8859-9" or "iso88599" => 28599,
                "iso8859-10" or "iso885910" => 28600,
                "iso8859-13" or "iso885913" => 28603,
                "iso8859-15" or "iso885915" => 28605,
                _ => 0
            };
        }

        private static bool TryParsePrefixedCodePage(string value, string prefix, out int codePage)
        {
            codePage = 0;
            if (!value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return false;

            var span = value.AsSpan(prefix.Length);
            if (!span.IsEmpty && span[0] == '_')
                span = span[1..];
            return !span.IsEmpty &&
                   int.TryParse(span, NumberStyles.None, CultureInfo.InvariantCulture, out codePage) &&
                   codePage > 0;
        }

        internal FontOptions Options => options;

        internal string FallbackLatin => options.FallbackLatinFontFamily;

        internal string FallbackCjk => options.FallbackCjkFontFamily;

        internal string GetFontName(TextStyle? style)
        {
            var primary = GetPrimaryFontName(style, out var isExplicitTrueTypeFamily);
            return ResolvePrimaryFontName(primary, reportMissingFamily: isExplicitTrueTypeFamily);
        }

        internal FontStyle GetFontStyle(TextStyle? style)
        {
            var result = FontStyle.Regular;
            if (style is null)
                return result;

            if (style.TrueType.HasFlag(FontFlags.Bold))
                result |= FontStyle.Bold;
            if (style.TrueType.HasFlag(FontFlags.Italic))
                result |= FontStyle.Italic;

            if (style.ExtendedData.TryGet("ACAD", out var acadData))
            {
                var records = acadData.Records;
                if (records.Count >= 2 && records[1] is ExtendedDataInteger32 flags)
                {
                    if ((flags.Value & 0x02000000) != 0)
                        result |= FontStyle.Bold;
                    if ((flags.Value & 0x01000000) != 0)
                        result |= FontStyle.Italic;
                }
            }

            return result;
        }

        internal string GetCjkFontName(TextStyle? style)
        {
            var bigFont = style?.BigFontFilename;
            if (!string.IsNullOrWhiteSpace(bigFont))
            {
                var substituted = ApplySubstitution(bigFont);
                if (string.Equals(substituted, bigFont.Trim(), StringComparison.OrdinalIgnoreCase))
                    substituted = ResolveExtensionlessShxName(substituted);
                if (IsShxFileName(substituted))
                {
                    if (TryResolveBigFontShxKey(substituted, out var shxKey))
                        return shxKey;

                    var fallback = ResolveStrokeCjkFallback();
                    ReportOnce(
                        $"bigfont:{substituted}",
                        DxfLoadIssueKind.StyleDegraded,
                        $"Bigfont SHX '{substituted}' is not composed with the primary SHX; using CJK fallback '{fallback}'.");
                    return fallback;
                }

                if (BundledStrokeFonts.Contains(substituted))
                    return substituted;

                return ResolveOutlineFamilyName(substituted, FallbackCjk, bigFont);
            }

            var primary = GetSubstitutedPrimaryFontName(GetPrimaryFontName(style, out var isExplicitTrueTypeFamily), out var requested);
            if (string.Equals(primary, requested, StringComparison.OrdinalIgnoreCase))
                primary = ResolveExtensionlessShxName(primary);
            return IsShxFileName(primary) || BundledStrokeFonts.Contains(primary)
                ? ResolveStrokeCjkFallback()
                : ResolveOutlineFamilyName(primary, FallbackCjk, requested, reportMissingFamily: isExplicitTrueTypeFamily);
        }

        internal string ResolveInlineCjkFontName(string? fontName, bool preferShx = false)
        {
            if (string.IsNullOrWhiteSpace(fontName))
                return ResolveStrokeCjkFallback();

            var substituted = ApplySubstitution(fontName.Trim());
            if (string.Equals(substituted, fontName.Trim(), StringComparison.OrdinalIgnoreCase))
                substituted = ResolveExtensionlessShxName(substituted, assumeShxWhenMissing: preferShx);

            if (IsShxFileName(substituted))
            {
                if (TryResolveBigFontShxKey(substituted, out var shxKey))
                    return shxKey;

                var fallback = ResolveStrokeCjkFallback();
                ReportOnce(
                    $"bigfont:{substituted}",
                    DxfLoadIssueKind.StyleDegraded,
                    $"Bigfont SHX '{substituted}' is not composed with the primary SHX; using CJK fallback '{fallback}'.");
                return fallback;
            }

            if (BundledStrokeFonts.Contains(substituted))
                return substituted;

            return ResolveOutlineFamilyName(substituted, FallbackCjk, fontName, reportMissingFamily: true);
        }

        private bool TryResolveBigFontShxKey(string fileName, out string key)
        {
            key = Path.GetFileName(fileName);
            ShxResolution resolved;
            lock (gate)
            {
                if (!unifonts.TryGetValue(key, out resolved))
                {
                    var path = FindFile(key);
                    string? error = null;
                    EmbeddedShxFont.Unifont? font = null;
                    if (path != null)
                        EmbeddedShxFont.TryLoadFromFile(path, out font, out error, preferredCodePage);
                    resolved = new(font, path, error);
                    unifonts.Add(key, resolved);
                }
            }

            return resolved.Font != null;
        }

        private static string? GetPrimaryFontName(TextStyle? style, out bool isExplicitTrueTypeFamily)
        {
            isExplicitTrueTypeFamily = false;
            if (style is null)
                return null;

            if (!string.IsNullOrWhiteSpace(style.Filename))
                return style.Filename;

            if (!style.ExtendedData.TryGet("ACAD", out var acadData))
                return null;

            var records = acadData.Records;
            // AutoCAD stores the typeface and TrueType flags as an ACAD XData string/integer pair.
            if (records.Count < 2 ||
                records[0] is not ExtendedDataString typeface ||
                records[1] is not ExtendedDataInteger32)
                return null;

            var fontName = typeface.Value.Trim();
            if (fontName.Length == 0)
                return null;

            isExplicitTrueTypeFamily = true;
            return fontName;
        }

        private string ResolveStrokeCjkFallback() => options.UseBundledCjkStrokeFallback
            ? BundledStrokeFonts.Cjk
            : ResolveOutlineFamilyName(FallbackCjk, FallbackCjk);

        /// <summary>Resolves an MTEXT <c>\f</c> / <c>\F</c> inline font expression and diagnoses missing families or SHX files.</summary>
        internal string ResolveInlineFontName(string? fontName, bool preferShx = false) =>
            ResolvePrimaryFontName(fontName, reportMissingFamily: !string.IsNullOrWhiteSpace(fontName), preferShx: preferShx);

        /// <summary>Resolves an MTEXT <c>\f</c> / <c>\F</c> font expression or STYLE primary file name.</summary>
        internal string ResolvePrimaryFontName(string? fontName, bool reportMissingFamily = false, bool preferShx = false)
        {
            var substituted = GetSubstitutedPrimaryFontName(fontName, out var requested);
            if (string.Equals(substituted, requested, StringComparison.OrdinalIgnoreCase))
                substituted = ResolveExtensionlessShxName(substituted, assumeShxWhenMissing: preferShx);

            if (IsShxFileName(substituted))
                return ResolveShxKey(substituted, reportMissing: !string.IsNullOrWhiteSpace(fontName) ||
                    !string.Equals(substituted, requested, StringComparison.OrdinalIgnoreCase));

            if (BundledStrokeFonts.Contains(substituted))
                return substituted;

            return ResolveOutlineFamilyName(substituted, FallbackLatin, requested, reportMissingFamily);
        }

        private string GetSubstitutedPrimaryFontName(string? fontName, out string requested)
        {
            requested = string.IsNullOrWhiteSpace(fontName) ? "simplex.shx" : fontName.Trim();
            return ApplySubstitution(requested);
        }

        private string ResolveExtensionlessShxName(string fontName, bool assumeShxWhenMissing = false)
        {
            if (string.IsNullOrWhiteSpace(fontName) || Path.HasExtension(fontName))
                return fontName;

            var fileName = Path.GetFileName(fontName);
            if (string.IsNullOrWhiteSpace(fileName))
                return fontName;

            var shxFileName = $"{fileName}.shx";
            if (FindFile(shxFileName) != null)
                return shxFileName;

            if (assumeShxWhenMissing &&
                !BundledStrokeFonts.Contains(fontName) &&
                !TryResolveInstalledFamilyName(fontName, out _))
            {
                return shxFileName;
            }

            return fontName;
        }

        internal bool IsShapeFont(string? fontName) =>
            !string.IsNullOrEmpty(fontName) && FindStrokeFont(fontName) != null;

        internal StrokeFont? FindStrokeFont(string fontName)
        {
            EnsureNotDisposed();
            lock (gate)
            {
                if (unifonts.TryGetValue(fontName, out var resolved))
                    return resolved.Font;
            }

            return BundledStrokeFonts.Find(fontName);
        }

        internal bool HasGlyph(string fontName, int codePoint) =>
            FindStrokeFont(fontName)?.HasGlyph(codePoint) == true;

        internal static bool TryResolveInstalledFamilyName(string fontName, out string actualName)
        {
            var names = InstalledFamilyNames.Value;
            if (names.TryGetValue(fontName, out actualName!))
                return true;

            foreach (var aliasGroup in FontFamilyAliases.Groups)
            {
                if (!aliasGroup.Any(alias => string.Equals(alias, fontName, StringComparison.OrdinalIgnoreCase)))
                    continue;

                foreach (var alias in aliasGroup)
                {
                    if (names.TryGetValue(alias, out actualName!))
                        return true;
                }
            }

            actualName = string.Empty;
            return false;
        }

        internal FontFamily? FindOutlineFamily(string fontName)
        {
            EnsureNotDisposed();
            lock (gate)
            {
                if (privateFontFamiliesByIdentity.TryGetValue(fontName, out var privateFamily))
                    return privateFamily;

                if (!TryResolveInstalledFamilyName(fontName, out var actualName))
                    return null;

                if (systemFontFamiliesByName.TryGetValue(actualName, out var cached))
                    return cached;

                try
                {
                    var family = new FontFamily(actualName);
                    systemFontFamiliesByName[actualName] = family;
                    return family;
                }
                catch (ArgumentException)
                {
                    return null;
                }
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed)
                    return;
                disposed = true;
                foreach (var family in systemFontFamiliesByName.Values)
                    family.Dispose();
                systemFontFamiliesByName.Clear();
                foreach (var family in privateFontFamiliesByIdentity.Values)
                    family.Dispose();
                privateFontFamiliesByIdentity.Clear();
                foreach (var privateFont in privateFontsByPath.Values)
                    privateFont.Dispose();
                privateFontsByPath.Clear();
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

        private string ResolveShxKey(string fileName, bool reportMissing)
        {
            var key = Path.GetFileName(fileName);
            ShxResolution resolved;
            lock (gate)
            {
                if (!unifonts.TryGetValue(key, out resolved))
                {
                    var path = FindFile(key);
                    string? error = null;
                    EmbeddedShxFont.Unifont? font = null;
                    if (path != null)
                        EmbeddedShxFont.TryLoadFromFile(path, out font, out error, preferredCodePage);
                    resolved = new(font, path, error);
                    unifonts.Add(key, resolved);
                }
            }

            if (resolved.Font != null)
                return key;

            if (resolved.Error != null)
            {
                ReportOnce(
                    $"shx-invalid:{key}",
                    DxfLoadIssueKind.StyleDegraded,
                    $"SHX font '{key}' at '{resolved.Path}' could not be loaded as a unifont ({resolved.Error}); using '{BundledStrokeFonts.Latin}' as the primary fallback.");
            }
            else if (reportMissing)
            {
                ReportOnce(
                    $"shx-missing:{key}",
                    DxfLoadIssueKind.MissingExternalResource,
                    $"SHX font '{key}' was not found in the drawing directory, FontOptions.SearchPaths, or the application's Fonts directory; using '{BundledStrokeFonts.Latin}' as the primary fallback.");
            }
            return BundledStrokeFonts.Latin;
        }

        private string ResolveOutlineFamilyName(string fontNameOrFile, string fallback, string? requested = null, bool reportMissingFamily = false)
        {
            lock (gate)
            {
                if (!outlineResolutions.TryGetValue(fontNameOrFile, out var resolved))
                {
                    resolved = FindOutlineResolution(fontNameOrFile);
                    outlineResolutions.Add(fontNameOrFile, resolved);
                }

                if (resolved.FaceKey != null && (resolved.Problem == null || requested == null))
                    return resolved.FaceKey;

                var (fallbackKey, actualName) = resolved.FaceKey == null
                    ? ResolveOutlineFallback(fallback)
                    : (null, privateFontFamiliesByIdentity[resolved.FaceKey].Name);
                var substituted = !string.Equals(requested, fontNameOrFile, StringComparison.OrdinalIgnoreCase);
                if (requested != null && (resolved.Problem != null || substituted || IsOutlineFileName(fontNameOrFile) || reportMissingFamily))
                {
                    var request = substituted
                        ? $"'{requested}' (substituted with '{fontNameOrFile}')"
                        : $"'{requested}'";
                    var problem = resolved.Problem ?? "was not found";
                    ReportOnce(
                        $"outline:{requested}\0{fontNameOrFile}\0{resolved.FaceKey ?? actualName}",
                        resolved.Problem == null ? DxfLoadIssueKind.MissingExternalResource : DxfLoadIssueKind.StyleDegraded,
                        $"Outline font {request} {problem}; using '{actualName}'.");
                }

                return resolved.FaceKey ?? fallbackKey ?? fontNameOrFile;
            }
        }

        private OutlineFontResolution FindOutlineResolution(string fontNameOrFile)
        {
            if (!IsOutlineFileName(fontNameOrFile))
            {
                return new(TryResolveInstalledFamilyName(fontNameOrFile, out _) ? fontNameOrFile : null);
            }

            var fileName = Path.GetFileName(fontNameOrFile);
            var localPath = FindFile(fileName);
            string? localProblem = null;
            if (localPath != null)
            {
                var local = TryAddPrivateFont(localPath, out localProblem);
                if (local != null)
                    return new(local);
            }

            if (!InstalledOutlineFiles.Value.TryGetValue(fileName, out var paths))
                return new(null, localProblem);

            if (paths.Count != 1)
            {
                var candidates = string.Join("', '", paths.Order(StringComparer.OrdinalIgnoreCase));
                var ambiguity = $"matches multiple installed files ('{candidates}')";
                return new(null, localProblem == null ? ambiguity : $"{localProblem} and {ambiguity}");
            }

            var installedPath = paths.Single();
            if (string.Equals(installedPath, localPath, StringComparison.OrdinalIgnoreCase))
                return new(null, localProblem);

            var resolved = TryAddPrivateFont(installedPath, out var problem);
            return new(resolved, localProblem == null ? problem : problem == null ? localProblem : $"{localProblem}; {problem}");
        }

        private (string? FaceKey, string ActualName) ResolveOutlineFallback(string fallback)
        {
            if (outlineFallbacks.TryGetValue(fallback, out var cached))
                return cached;

            var hasPrimary = TryResolveInstalledFamilyName(fallback, out var primaryName);
            string actualName;
            if (hasPrimary)
                actualName = primaryName;
            else if (TryResolveInstalledFamilyName(FallbackCjk, out var cjkName))
                actualName = cjkName;
            else
                actualName = FontFamily.GenericSansSerif.Name;

            var resolved = (hasPrimary ? fallback : null, actualName);
            outlineFallbacks.Add(fallback, resolved);
            return resolved;
        }

        private static Dictionary<string, string> LoadInstalledFamilyNames()
        {
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using var installed = new InstalledFontCollection();
            foreach (var family in installed.Families)
            {
                try
                {
                    names.TryAdd(family.Name, family.Name);
                }
                finally
                {
                    family.Dispose();
                }
            }
            return names;
        }

        private static Dictionary<string, HashSet<string>> IndexInstalledOutlineFiles()
        {
            var files = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var typeface in WpfFonts.SystemTypefaces)
            {
                try
                {
                    if (!typeface.TryGetGlyphTypeface(out var glyph))
                        continue;

                    var uri = glyph.FontUri;
                    if (!uri.IsAbsoluteUri || !uri.IsFile || !IsOutlineFileName(uri.LocalPath))
                        continue;

                    var path = Path.GetFullPath(uri.LocalPath);
                    var fileName = Path.GetFileName(path);
                    if (!files.TryGetValue(fileName, out var paths))
                    {
                        paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        files.Add(fileName, paths);
                    }
                    paths.Add(path);
                }
                catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException or FileFormatException)
                {
                }
            }
            return files;
        }

        private static bool IsOutlineFileName(string fontName)
        {
            var extension = Path.GetExtension(fontName);
            return extension.Equals(".ttf", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".otf", StringComparison.OrdinalIgnoreCase) ||
                   extension.Equals(".ttc", StringComparison.OrdinalIgnoreCase);
        }

        private string? TryAddPrivateFont(string path, out string? problem)
        {
            problem = null;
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
                    {
                        problem = $"at '{path}' contains no usable font families";
                        return null;
                    }

                    var selectedIndex = SelectPrivateFontFamilyIndex(families, Path.GetFileNameWithoutExtension(fullPath));
                    for (var i = 0; i < families.Length; i++)
                    {
                        if (i != selectedIndex)
                            families[i].Dispose();
                    }

                    privateFontsByPath[fullPath] = privateFont;
                    privateFontFamiliesByIdentity[identity] = families[selectedIndex];
                    privateFont = null;
                    return identity;
                }
            }
            catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException or ExternalException)
            {
                problem = $"at '{path}' could not be loaded ({exception.Message})";
                return null;
            }
            finally
            {
                privateFont?.Dispose();
            }
        }

        private static int SelectPrivateFontFamilyIndex(FontFamily[] families, string fileStem)
        {
            if (families.Length == 1 || string.IsNullOrWhiteSpace(fileStem))
                return 0;

            for (var i = 0; i < families.Length; i++)
            {
                if (string.Equals(families[i].Name, fileStem, StringComparison.OrdinalIgnoreCase))
                    return i;
            }

            foreach (var aliasGroup in FontFamilyAliases.Groups)
            {
                if (!aliasGroup.Any(alias => string.Equals(alias, fileStem, StringComparison.OrdinalIgnoreCase)))
                    continue;

                for (var i = 0; i < families.Length; i++)
                {
                    if (aliasGroup.Any(alias => string.Equals(alias, families[i].Name, StringComparison.OrdinalIgnoreCase)))
                        return i;
                }
            }

            return 0;
        }

        private string? FindFile(string fileName)
        {
            lock (gate)
            {
                if (searchedFiles.TryGetValue(fileName, out var cached))
                    return cached;
            }

            string? found = null;
            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(baseDirectory))
                candidates.Add(baseDirectory);
            foreach (var searchPath in options.SearchPaths)
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(baseDirectory))
                    {
                        if (Path.IsPathRooted(searchPath))
                            candidates.Add(Path.GetFullPath(searchPath));
                    }
                    else
                    {
                        candidates.Add(Path.GetFullPath(searchPath, baseDirectory));
                    }
                }
                catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    ReportOnce(
                        $"search-path:{searchPath}",
                        DxfLoadIssueKind.StyleDegraded,
                        $"Font search path '{searchPath}' is invalid ({exception.Message}).");
                }
            }

            candidates.Add(Path.Combine(AppContext.BaseDirectory, "Fonts"));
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

        private void ReportOnce(string key, DxfLoadIssueKind kind, string message)
        {
            lock (gate)
            {
                if (!reportedMissing.Add(key))
                    return;
                issues.Add(new DxfLoadIssue("STYLE", null, kind, message));
            }
        }

        private void EnsureNotDisposed()
        {
            ObjectDisposedException.ThrowIf(disposed, this);
        }

        private static bool IsShxFileName(string fontName) =>
            string.Equals(Path.GetExtension(fontName), ".shx", StringComparison.OrdinalIgnoreCase);
    }
}
