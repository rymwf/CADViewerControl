// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Reflection;
using System.Runtime.CompilerServices;

namespace CadViewer3D
{
    /// <summary>
    /// Rasterized PDF underlay page returned by an <see cref="IPdfUnderlayRenderer"/>.
    /// </summary>
    /// <param name="PixelWidth">Raster width in pixels (must be positive).</param>
    /// <param name="PixelHeight">Raster height in pixels (must be positive).</param>
    /// <param name="RgbaPixels">Row-major, top-to-bottom unpremultiplied RGBA8888 pixel buffer of length <c>PixelWidth * PixelHeight * 4</c>.</param>
    /// <param name="PageWidthPoints">Unscaled PDF page width in points (72 points per drawing unit).</param>
    /// <param name="PageHeightPoints">Unscaled PDF page height in points (72 points per drawing unit).</param>
    public sealed record PdfUnderlayPageImage(
        int PixelWidth,
        int PixelHeight,
        byte[] RgbaPixels,
        double PageWidthPoints,
        double PageHeightPoints);

    /// <summary>
    /// Optional backend for rasterizing DXF <c>PDFUNDERLAY</c> pages into RGBA images.
    /// Install the <c>CADViewerControl.PdfUnderlay</c> package for the built-in PDFium implementation,
    /// or assign a custom implementation to <see cref="PdfUnderlayRendering.Default"/> or
    /// <see cref="CADViewerControl.PdfUnderlayRenderer"/>.
    /// </summary>
    public interface IPdfUnderlayRenderer
    {
        /// <summary>
        /// Renders a single PDF page into a top-to-bottom unpremultiplied RGBA8888 image.
        /// </summary>
        /// <param name="pdfBytes">Raw PDF document bytes.</param>
        /// <param name="pageIndex">Zero-based page index.</param>
        /// <param name="maxPixelDimension">Maximum width or height of the rendered bitmap in pixels, preserving aspect ratio.</param>
        /// <param name="monochrome">Whether to render the page in grayscale/monochrome mode.</param>
        /// <returns>The rendered page image and its unscaled page size in PDF points.</returns>
        PdfUnderlayPageImage RenderPage(byte[] pdfBytes, int pageIndex, int maxPixelDimension, bool monochrome);
    }

    /// <summary>
    /// Hosts the process-wide default <see cref="IPdfUnderlayRenderer"/> used when a
    /// <see cref="CADViewerControl"/> instance does not specify <see cref="CADViewerControl.PdfUnderlayRenderer"/>.
    /// </summary>
    public static class PdfUnderlayRendering
    {
        private const string DefaultExtensionAssemblyName = "CADViewerControl.PdfUnderlay";

        private static volatile IPdfUnderlayRenderer? defaultRenderer;
        private static volatile bool autoDiscoveryAttempted;

        /// <summary>
        /// Gets or sets the process-wide default PDF underlay renderer.
        /// When unset, reading this property once attempts to load the optional
        /// <c>CADViewerControl.PdfUnderlay</c> assembly so its module initializer can register itself automatically.
        /// </summary>
        public static IPdfUnderlayRenderer? Default
        {
            get => ResolveDefault();
            set
            {
                autoDiscoveryAttempted = true;
                defaultRenderer = value;
            }
        }

        internal static IPdfUnderlayRenderer? Resolve(IPdfUnderlayRenderer? explicitRenderer, bool allowDefault = true) =>
            explicitRenderer ?? (allowDefault ? ResolveDefault() : null);

        private static IPdfUnderlayRenderer? ResolveDefault()
        {
            var current = defaultRenderer;
            if (current != null || autoDiscoveryAttempted)
                return current;

            autoDiscoveryAttempted = true;
            try
            {
                var assembly = Assembly.Load(DefaultExtensionAssemblyName);
                RuntimeHelpers.RunModuleConstructor(assembly.ManifestModule.ModuleHandle);
            }
            catch
            {
                // Optional extension package is not installed or could not be loaded; caller degrades gracefully.
            }

            return defaultRenderer;
        }
    }
}
