// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
namespace CadViewer3D
{
    /// <summary>One named value captured from a DXF entity for property panels.</summary>
    public sealed class ViewerEntityProperty
    {
        internal ViewerEntityProperty(string name, string value)
        {
            Name = name;
            Value = value;
        }

        /// <summary>Property label, such as StartPoint or Radius.</summary>
        public string Name { get; }

        /// <summary>Invariant, display-ready property value.</summary>
        public string Value { get; }
    }

    /// <summary>World-space bounds of a loaded entity.</summary>
    public sealed class ViewerEntityBounds
    {
        internal ViewerEntityBounds(float minX, float minY, float minZ, float maxX, float maxY, float maxZ)
        {
            MinX = minX;
            MinY = minY;
            MinZ = minZ;
            MaxX = maxX;
            MaxY = maxY;
            MaxZ = maxZ;
        }

        /// <summary>Minimum X coordinate in world units.</summary>
        public float MinX { get; }

        /// <summary>Minimum Y coordinate in world units.</summary>
        public float MinY { get; }

        /// <summary>Minimum Z coordinate in world units.</summary>
        public float MinZ { get; }

        /// <summary>Maximum X coordinate in world units.</summary>
        public float MaxX { get; }

        /// <summary>Maximum Y coordinate in world units.</summary>
        public float MaxY { get; }

        /// <summary>Maximum Z coordinate in world units.</summary>
        public float MaxZ { get; }
    }

    /// <summary>Immutable property snapshot for one top-level model-space entity.</summary>
    public sealed class ViewerEntityDetails
    {
        internal ViewerEntityDetails(
            int id,
            string? handle,
            string? entityType,
            string? layerName,
            ViewerEntityBounds? bounds,
            IEnumerable<ViewerEntityProperty> properties)
        {
            Id = id;
            Handle = handle;
            EntityType = entityType;
            LayerName = layerName;
            Bounds = bounds;
            Properties = Array.AsReadOnly(properties.ToArray());
        }

        /// <summary>Stable ID used by the current loaded scene.</summary>
        public int Id { get; }

        /// <summary>DXF handle, when the source file provides one.</summary>
        public string? Handle { get; }

        /// <summary>DXF entity type name.</summary>
        public string? EntityType { get; }

        /// <summary>Owning layer name, when available.</summary>
        public string? LayerName { get; }

        /// <summary>Axis-aligned world-space bounds, or null when the entity has no geometry.</summary>
        public ViewerEntityBounds? Bounds { get; }

        /// <summary>Common DXF and geometry-specific values captured while loading.</summary>
        public IReadOnlyList<ViewerEntityProperty> Properties { get; }
    }

    /// <summary>Raised when viewport or host API selection changes.</summary>
    public sealed class ViewerEntitySelectionChangedEventArgs : EventArgs
    {
        internal ViewerEntitySelectionChangedEventArgs(ViewerEntityDetails? previousEntity, ViewerEntityDetails? currentEntity)
        {
            PreviousEntity = previousEntity;
            CurrentEntity = currentEntity;
        }

        /// <summary>Entity selected before this change, or null.</summary>
        public ViewerEntityDetails? PreviousEntity { get; }

        /// <summary>Entity selected after this change, or null.</summary>
        public ViewerEntityDetails? CurrentEntity { get; }
    }
}
