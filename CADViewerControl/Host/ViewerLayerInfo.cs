// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Windows.Media;

namespace CadViewer3D
{
    /// <summary>Immutable snapshot of a layer in the active space or viewport.</summary>
    /// <param name="Name">Layer name.</param>
    /// <param name="IsEnabled">Whether the layer is turned on (DXF layer ON/OFF state).</param>
    /// <param name="IsFrozen">Whether the layer is frozen document-wide.</param>
    /// <param name="IsVisible">Effective visibility (<see cref="IsEnabled"/>, not <see cref="IsFrozen"/>, and not <see cref="IsFrozenInActiveViewport"/>).</param>
    /// <param name="Color">Effective layer color.</param>
    /// <param name="IsFrozenInActiveViewport">Whether the layer is additionally frozen in the currently entered paper-space viewport.</param>
    public sealed record ViewerLayerInfo(
        string Name,
        bool IsEnabled,
        bool IsFrozen,
        bool IsVisible,
        Color Color,
        bool IsFrozenInActiveViewport = false);
}
