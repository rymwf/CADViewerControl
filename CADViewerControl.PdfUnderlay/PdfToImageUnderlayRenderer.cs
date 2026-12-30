// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.IO;
using System.Runtime.InteropServices;
using PDFtoImage;
using SkiaSharp;

namespace CadViewer3D.PdfUnderlay
{
    /// <summary>
    /// <see cref="IPdfUnderlayRenderer"/> implementation backed by <c>PDFtoImage</c> (SkiaSharp + PDFium).
    /// </summary>
    public sealed class PdfToImageUnderlayRenderer : IPdfUnderlayRenderer
    {
        /// <summary>
        /// Gets the shared singleton instance of <see cref="PdfToImageUnderlayRenderer"/>.
        /// </summary>
        public static PdfToImageUnderlayRenderer Instance { get; } = new();

        private PdfToImageUnderlayRenderer()
        {
        }

        /// <inheritdoc />
        public PdfUnderlayPageImage RenderPage(byte[] pdfBytes, int pageIndex, int maxPixelDimension, bool monochrome)
        {
            ArgumentNullException.ThrowIfNull(pdfBytes);
            ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxPixelDimension, 0);

            var pageSize = Conversion.GetPageSize(pdfBytes, Index.FromStart(pageIndex));
            if (pageSize.Width <= 0 || pageSize.Height <= 0)
                throw new InvalidDataException($"PDF page {pageIndex + 1} has an invalid page size.");

            var useWidth = pageSize.Width >= pageSize.Height;
            var renderOptions = new RenderOptions
            {
                Width = useWidth ? maxPixelDimension : null,
                Height = useWidth ? null : maxPixelDimension,
                WithAspectRatio = true,
                BackgroundColor = SKColors.White,
                Grayscale = monochrome
            };

            using var bitmap = Conversion.ToImage(pdfBytes, Index.FromStart(pageIndex), password: null, options: renderOptions);
            if (bitmap.Width <= 0 || bitmap.Height <= 0)
                throw new InvalidDataException($"PDF page {pageIndex + 1} rendered to an empty bitmap.");

            using var pixmap = bitmap.PeekPixels()
                ?? throw new InvalidDataException($"PDF page {pageIndex + 1} pixel buffer could not be accessed.");

            var rgba = new byte[checked(bitmap.Width * bitmap.Height * 4)];
            var info = new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
            var handle = GCHandle.Alloc(rgba, GCHandleType.Pinned);
            try
            {
                if (!pixmap.ReadPixels(info, handle.AddrOfPinnedObject(), bitmap.Width * 4, 0, 0))
                    throw new InvalidDataException($"PDF page {pageIndex + 1} pixel data could not be extracted.");
            }
            finally
            {
                handle.Free();
            }

            return new PdfUnderlayPageImage(
                bitmap.Width,
                bitmap.Height,
                rgba,
                pageSize.Width,
                pageSize.Height);
        }
    }
}
