// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
namespace CadViewer3D
{
    /// <summary>Describes the rendering initialization lifecycle state of <see cref="CADViewerControl"/>.</summary>
    public enum ViewerInitializationState
    {
        /// <summary>OpenGL initialization has not been attempted yet.</summary>
        Uninitialized,

        /// <summary>Control is running inside a XAML designer; OpenGL initialization is skipped.</summary>
        DesignMode,

        /// <summary>OpenGL viewport and core rendering resources are initialized and ready.</summary>
        Initialized,

        /// <summary>OpenGL viewport initialization failed; see <see cref="CADViewerControl.InitializationError"/>.</summary>
        Failed,

        /// <summary>The control has been permanently disposed.</summary>
        Disposed,
    }

    /// <summary>Structured error information captured when OpenGL viewport initialization fails.</summary>
    public sealed class ViewerInitializationError
    {
        /// <summary>Short summary describing why initialization failed.</summary>
        public string Message { get; }

        /// <summary>Optional diagnostic guidance (for example driver or <c>WGL_NV_DX_interop</c> requirements).</summary>
        public string? Details { get; }

        /// <summary>Underlying exception thrown during initialization, when available.</summary>
        public Exception? Exception { get; }

        /// <summary>Creates a new initialization error record.</summary>
        public ViewerInitializationError(string message, string? details = null, Exception? exception = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(message);
            Message = message;
            Details = details;
            Exception = exception;
        }
    }

    /// <summary>Event payload raised when <see cref="CADViewerControl"/> fails to initialize its OpenGL viewport.</summary>
    public sealed class ViewerInitializationFailedEventArgs : EventArgs
    {
        /// <summary>Structured initialization failure details.</summary>
        public ViewerInitializationError Error { get; }

        /// <summary>Creates a new event payload containing the failure details.</summary>
        public ViewerInitializationFailedEventArgs(ViewerInitializationError error)
        {
            ArgumentNullException.ThrowIfNull(error);
            Error = error;
        }
    }
}
