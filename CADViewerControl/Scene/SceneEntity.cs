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
        internal List<ViewerEntityProperty> Properties { get; } = [];
        internal AABB AABB { get; set; } = new AABB();
    }

}
