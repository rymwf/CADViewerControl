// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Runtime.CompilerServices;

namespace CadViewer3D.PdfUnderlay
{
    /// <summary>
    /// Registration helper for enabling the optional <c>PDFtoImage</c>-based PDF underlay backend
    /// in <see cref="CADViewerControl"/>.
    /// </summary>
    public static class PdfUnderlaySupport
    {
        // Intentional zero-config extension registration when CADViewerControl.PdfUnderlay is loaded.
#pragma warning disable CA2255
        [ModuleInitializer]
        internal static void InitializeModule()
        {
            if (PdfUnderlayRendering.Default == null)
                PdfUnderlayRendering.Default = PdfToImageUnderlayRenderer.Instance;
        }
#pragma warning restore CA2255

        /// <summary>
        /// Explicitly registers <see cref="PdfToImageUnderlayRenderer.Instance"/> as
        /// <see cref="PdfUnderlayRendering.Default"/>.
        /// Calling this method is optional when the <c>CADViewerControl.PdfUnderlay</c> assembly
        /// is present next to the host application, because <see cref="PdfUnderlayRendering.Default"/>
        /// discovers and loads it automatically.
        /// </summary>
        public static void Register()
        {
            PdfUnderlayRendering.Default = PdfToImageUnderlayRenderer.Instance;
        }
    }
}
