// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace CadViewer3D
{
    /// <summary>Severity level for diagnostic log entries emitted by <see cref="CADViewerControl"/>.</summary>
    public enum ViewerLogLevel
    {
        /// <summary>Verbose diagnostic information intended for troubleshooting.</summary>
        Debug,
        /// <summary>Informational lifecycle or load timing messages.</summary>
        Info,
        /// <summary>Recoverable warnings or ignored inputs.</summary>
        Warning,
        /// <summary>Errors from rendering, resource release, or host callbacks.</summary>
        Error
    }

    /// <summary>Structured diagnostic log entry emitted by <see cref="CADViewerControl"/>.</summary>
    /// <param name="Level">Severity level of the diagnostic entry.</param>
    /// <param name="Category">Logical source category such as <c>Lifecycle</c>, <c>Load</c>, <c>Render</c>, or <c>Input</c>.</param>
    /// <param name="Message">Human-readable diagnostic message.</param>
    /// <param name="Exception">Optional associated exception.</param>
    public sealed record ViewerLogEntry(
        ViewerLogLevel Level,
        string Category,
        string Message,
        Exception? Exception = null);
}
