namespace MAS.DxfViewer3D.Scene
{
    /// <summary>
    /// Lightweight logical entity linking DXF handles to GPU meshes without replacing the Mesh→GPU path.
    /// </summary>
    internal sealed class SceneEntity
    {
        internal SceneEntity(int id, string? handle)
        {
            Id = id;
            Handle = handle;
        }

        internal int Id { get; }
        internal string? Handle { get; }
        internal string? LayerName { get; set; }
        internal List<int> MeshIds { get; } = [];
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

        internal SceneEntityMapping(int id, string? handle)
            : this(new SceneEntity(id, handle))
        {
        }

        internal int Id => entity.Id;
        internal string? Handle => entity.Handle;
        internal string? LayerName
        {
            get => entity.LayerName;
            set => entity.LayerName = value;
        }
        internal List<int> MeshIds => entity.MeshIds;
        internal AABB AABB
        {
            get => entity.AABB;
            set => entity.AABB = value;
        }
        internal SceneEntity Entity => entity;
    }
}
