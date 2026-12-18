// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
namespace CadViewer3D
{
    /// <summary>Controls how the model-space camera is initialized after loading a DXF drawing.</summary>
    public enum InitialCameraMode
    {
        /// <summary>Centers and fits all visible model-space geometry in the viewport.</summary>
        FitVisibleExtents = 0,

        /// <summary>
        /// Restores the DXF <c>VPORT *Active</c> view when valid, falling back to
        /// <see cref="FitVisibleExtents"/> when missing or invalid.
        /// </summary>
        DxfActiveViewportOrFit = 1,
    }
}
