// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using CadViewer3D;

namespace CadViewer3D.Scene
{
    /// <summary>A DXF entity with metadata, visibility, bounds, and references to its geometry ranges.</summary>
    internal sealed class SceneEntity
    {
        internal SceneEntity(int id, string? handle, string? entityType = null, string? layerName = null)
        {
            Id = id;
            Handle = handle;
            EntityType = entityType;
            LayerName = layerName;
        }

        internal int Id { get; }
        internal string? Handle { get; }
        internal string? EntityType { get; set; }
        internal string? LayerName { get; set; }
        internal bool Visible { get; set; } = true;
        internal List<EntityGeometryRange> GeometryRanges { get; } = [];
        internal IReadOnlyList<ViewerEntityProperty> Properties { get; set; } = [];
        internal AABB AABB { get; set; } = new AABB();
    }

}
