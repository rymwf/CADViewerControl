// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;

namespace CadViewer3D
{
    /// <summary>Configures keyboard, mouse, and file-drop interaction behaviors of <see cref="CADViewerControl"/>.</summary>
    public sealed record ViewerInteractionOptions
    {
        /// <summary>Shared default interaction options (layer hotkeys disabled by default).</summary>
        public static ViewerInteractionOptions Default { get; } = new();

        /// <summary>When true, pressing <c>0</c> shows all layers and <c>1</c>–<c>9</c> isolate the corresponding layer. Defaults to false.</summary>
        public bool EnableLayerHotkeys { get; init; } = false;

        /// <summary>When true, pressing <c>Space</c> toggles between orthographic and perspective projection. Defaults to true.</summary>
        public bool EnableSpaceProjectionToggle { get; init; } = true;

        /// <summary>When true, pressing <c>Escape</c> exits an entered paper-space viewport. Defaults to true.</summary>
        public bool EnableEscapeExitViewport { get; init; } = true;

        /// <summary>When true, mouse wheel scrolling zooms the active camera. Defaults to true.</summary>
        public bool EnableMouseWheelZoom { get; init; } = true;

        /// <summary>When true, left-button dragging in perspective mode orbits the camera. Defaults to true.</summary>
        public bool EnableOrbitDrag { get; init; } = true;

        /// <summary>When true, right- or middle-button dragging pans the camera. Defaults to true.</summary>
        public bool EnablePanDrag { get; init; } = true;

        /// <summary>When true, dragging the navigation compass rotates the 3D view. Defaults to true.</summary>
        public bool EnableNavigationCompassDrag { get; init; } = true;

        /// <summary>When true, left-clicking an entity selects it. Defaults to true.</summary>
        public bool EnableEntityPicking { get; init; } = true;

        /// <summary>When true, double-clicking a paper-space viewport enters it. Defaults to true.</summary>
        public bool EnableViewportDoubleClickEnter { get; init; } = true;

        /// <summary>When true, dropping a <c>.dxf</c> file onto the control triggers loading after <see cref="CADViewerControl.FileDropping"/>. Defaults to true.</summary>
        public bool EnableFileDrop { get; init; } = true;
    }

    /// <summary>Event arguments raised before a dropped file is loaded by <see cref="CADViewerControl"/>.</summary>
    public sealed class ViewerFileDroppingEventArgs : EventArgs
    {
        /// <summary>Creates a new <see cref="ViewerFileDroppingEventArgs"/> instance.</summary>
        /// <param name="filePath">Primary dropped file path (first entry in <paramref name="droppedFiles"/>).</param>
        /// <param name="droppedFiles">All non-empty file paths present in the drop payload.</param>
        public ViewerFileDroppingEventArgs(string filePath, IReadOnlyList<string> droppedFiles)
        {
            FilePath = filePath;
            DroppedFiles = droppedFiles;
        }

        /// <summary>Primary dropped file path.</summary>
        public string FilePath { get; }

        /// <summary>All file paths from the drag-and-drop payload.</summary>
        public IReadOnlyList<string> DroppedFiles { get; }

        /// <summary>Set to true to cancel the built-in DXF load.</summary>
        public bool Cancel { get; set; }

        /// <summary>Set to true when the host has handled the drop and the control should not load it.</summary>
        public bool Handled { get; set; }
    }
}
