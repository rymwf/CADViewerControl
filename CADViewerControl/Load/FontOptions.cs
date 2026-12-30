// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Collections.ObjectModel;

namespace CadViewer3D.Load
{
    /// <summary>
    /// Controls how DXF text styles resolve font files during load.
    /// </summary>
    /// <remarks>
    /// Search paths, substitutions, and fallbacks apply only to subsequent
    /// <c>LoadDxf</c> / <c>LoadDxfAsync</c> calls. Relative search paths are
    /// resolved from the drawing directory. Source STYLE / MTEXT font names are
    /// preserved when a matching resource is available; this options object only
    /// participates in lookup and degradation.
    /// </remarks>
    public sealed class FontOptions
    {
        /// <summary>Empty search paths, no substitutions, bundled stroke fallback for SHX text.</summary>
        public static FontOptions Default { get; } = new();

        /// <summary>
        /// Directories searched for SHX / TTF / OTF files named by a text style.
        /// Relative paths resolve from the drawing directory.
        /// </summary>
        public IReadOnlyList<string> SearchPaths { get; }

        /// <summary>
        /// Maps a DXF font file name or family name to a substitute family or file name
        /// (case-insensitive keys).
        /// </summary>
        public IReadOnlyDictionary<string, string> Substitutions { get; }

        /// <summary>Outline font family used when a Latin / primary font cannot be resolved.</summary>
        public string FallbackLatinFontFamily { get; }

        /// <summary>Outline font family used for CJK text when no stroke glyph is available.</summary>
        public string FallbackCjkFontFamily { get; }

        internal bool UseBundledCjkStrokeFallback { get; }

        /// <summary>Creates a new <see cref="FontOptions"/> instance.</summary>
        /// <param name="searchPaths">Optional font search directories (relative paths resolve from the drawing directory).</param>
        /// <param name="substitutions">Optional case-insensitive mapping from source font names to substitute names or files.</param>
        /// <param name="fallbackLatinFontFamily">Outline fallback family for Latin/primary text.</param>
        /// <param name="fallbackCjkFontFamily">Optional outline fallback family for CJK text.</param>
        public FontOptions(
            IEnumerable<string>? searchPaths = null,
            IReadOnlyDictionary<string, string>? substitutions = null,
            string fallbackLatinFontFamily = "Arial",
            string? fallbackCjkFontFamily = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(fallbackLatinFontFamily);
            if (fallbackCjkFontFamily != null)
                ArgumentException.ThrowIfNullOrWhiteSpace(fallbackCjkFontFamily);

            SearchPaths = Array.AsReadOnly(
                (searchPaths ?? []).Select(path =>
                {
                    ArgumentException.ThrowIfNullOrWhiteSpace(path);
                    return path.Trim();
                }).ToArray());

            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (substitutions != null)
            {
                foreach (var pair in substitutions)
                {
                    ArgumentException.ThrowIfNullOrWhiteSpace(pair.Key);
                    ArgumentException.ThrowIfNullOrWhiteSpace(pair.Value);
                    map[pair.Key.Trim()] = pair.Value.Trim();
                }
            }

            Substitutions = new ReadOnlyDictionary<string, string>(map);
            FallbackLatinFontFamily = fallbackLatinFontFamily.Trim();
            FallbackCjkFontFamily = fallbackCjkFontFamily?.Trim() ?? "FangSong";
            UseBundledCjkStrokeFallback = fallbackCjkFontFamily == null;
        }
    }
}
