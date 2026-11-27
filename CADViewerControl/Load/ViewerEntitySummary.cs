// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
namespace CadViewer3D
{
    /// <summary>Public snapshot of a top-level model-space entity for UI enumeration.</summary>
    public sealed class ViewerEntitySummary
    {
        public int Id { get; init; }
        public string? Handle { get; init; }
        public string? EntityType { get; init; }
        public string? LayerName { get; init; }

        /// <summary>True when the entity has mesh geometry with a valid AABB.</summary>
        public bool HasGeometry { get; init; }
    }
}
