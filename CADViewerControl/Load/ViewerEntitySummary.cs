// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
namespace CadViewer3D
{
    /// <summary>Public snapshot of a top-level model-space entity for UI enumeration.</summary>
    public sealed class ViewerEntitySummary
    {
        /// <summary>Scene-local entity identifier valid for the currently loaded scene.</summary>
        public int Id { get; init; }
        /// <summary>DXF entity handle, if available.</summary>
        public string? Handle { get; init; }
        /// <summary>DXF entity type name (for example, <c>LINE</c> or <c>INSERT</c>).</summary>
        public string? EntityType { get; init; }
        /// <summary>Layer name owning the entity, if available.</summary>
        public string? LayerName { get; init; }

        /// <summary>True when the entity has mesh geometry with a valid AABB.</summary>
        public bool HasGeometry { get; init; }
    }
}
