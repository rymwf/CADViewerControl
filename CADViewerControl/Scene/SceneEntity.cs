using CadViewer3D;

namespace CadViewer3D.Scene
{
    /// <summary>
    /// Lightweight logical entity linking DXF handles to GPU meshes without replacing the Mesh→GPU path.
    /// </summary>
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
        internal List<int> MeshIds { get; } = [];
        internal List<ViewerEntityProperty> Properties { get; } = [];
        internal AABB AABB { get; set; } = new AABB();
    }

    /// <summary>Compatibility alias used by older call sites and tests.</summary>
    internal sealed class SceneEntityMapping
    {
        private readonly SceneEntity entity;

        internal SceneEntityMapping(SceneEntity entity)
        {
            this.entity = entity;
        }

        internal SceneEntityMapping(int id, string? handle, string? entityType = null, string? layerName = null)
            : this(new SceneEntity(id, handle, entityType, layerName))
        {
        }

        internal int Id => entity.Id;
        internal string? Handle => entity.Handle;
        internal string? EntityType
        {
            get => entity.EntityType;
            set => entity.EntityType = value;
        }
        internal string? LayerName
        {
            get => entity.LayerName;
            set => entity.LayerName = value;
        }
        internal bool Visible
        {
            get => entity.Visible;
            set => entity.Visible = value;
        }
        internal List<int> MeshIds => entity.MeshIds;
        internal List<ViewerEntityProperty> Properties => entity.Properties;
        internal AABB AABB
        {
            get => entity.AABB;
            set => entity.AABB = value;
        }
        internal SceneEntity Entity => entity;
    }
}
