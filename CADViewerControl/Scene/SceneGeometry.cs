using CadViewer3D.Mathematics;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;

namespace CadViewer3D.Scene
{
    /// <summary>
    /// A lexicographic path through model-space and nested block draw order. Components
    /// are assigned from each owning block's effective SORTENTS order, after stable ties
    /// have been resolved by the source entity order.
    /// </summary>
    internal sealed class EntityDrawOrderKey : IComparable<EntityDrawOrderKey>
    {
        private readonly int[] components;

        internal EntityDrawOrderKey(params int[] components)
        {
            this.components = (int[])components.Clone();
        }

        internal EntityDrawOrderKey Append(int component)
        {
            var appended = new int[components.Length + 1];
            Array.Copy(components, appended, components.Length);
            appended[^1] = component;
            return new EntityDrawOrderKey(appended);
        }

        internal EntityDrawOrderKey Append(EntityDrawOrderKey suffix)
        {
            var appended = new int[components.Length + suffix.components.Length];
            Array.Copy(components, appended, components.Length);
            Array.Copy(suffix.components, 0, appended, components.Length, suffix.components.Length);
            return new EntityDrawOrderKey(appended);
        }

        internal IReadOnlyList<int> Components => components;

        public int CompareTo(EntityDrawOrderKey? other)
        {
            if (other is null)
                return 1;

            var sharedLength = Math.Min(components.Length, other.components.Length);
            for (var index = 0; index < sharedLength; index++)
            {
                var compare = components[index].CompareTo(other.components[index]);
                if (compare != 0)
                    return compare;
            }

            return components.Length.CompareTo(other.components.Length);
        }
    }

    internal enum GeometryRenderRole : byte
    {
        Standard = 0,
        AnnotationFill = 1,
        Face3DFill = 2,
        Wipeout = 3,
    }

    internal enum PointMarkerStyle : byte
    {
        Native = 0,
        AutoCad = 1,
    }

    internal enum GeometryEdgePolicy : byte
    {
        Generate = 0,
        Suppress = 1,
    }

    internal readonly record struct GeometryRenderKey(
        LineType LineType,
        int TextureIndex,
        GeometryRenderRole Role,
        PointMarkerStyle PointMarkerStyle);

    internal sealed class GeometryRenderState
    {
        internal LineType AssignedLineType { get; set; } = LineType.ByLayer;
        internal int TextureIndex { get; set; } = -1;
        internal GeometryRenderRole Role { get; set; }
        internal PointMarkerStyle PointMarkerStyle { get; set; }
        internal GeometryEdgePolicy EdgePolicy { get; set; } = GeometryEdgePolicy.Generate;

        internal bool IsAnnotationFill => Role == GeometryRenderRole.AnnotationFill;
        internal bool IsFace3DFill => Role == GeometryRenderRole.Face3DFill;
        internal bool IsWipeout => Role == GeometryRenderRole.Wipeout;

        internal LineType ResolveLineType(Layer layer) =>
            AssignedLineType == LineType.ByLayer ? layer.LineType : AssignedLineType;

        internal GeometryRenderKey CreateBatchKey(Layer layer) => new(
            ResolveLineType(layer),
            TextureIndex,
            Role,
            PointMarkerStyle);

        internal GeometryRenderState Clone() => new()
        {
            AssignedLineType = AssignedLineType,
            TextureIndex = TextureIndex,
            Role = Role,
            PointMarkerStyle = PointMarkerStyle,
            EdgePolicy = EdgePolicy
        };
    }

    internal readonly record struct InfiniteLineDefinition(
        Vector3 Origin,
        Vector3 Direction,
        bool BothDirections);

    /// <summary>A logical entity's vertex/index span inside one scene geometry.</summary>
    internal sealed class EntityGeometryRange
    {
        internal EntityGeometryRange(
            SceneEntity entity,
            uint firstVertex,
            uint vertexCount,
            uint firstIndex,
            uint indexCount,
            AABB bounds = default,
            EntityDrawOrderKey? drawOrderKey = null,
            bool isPlanar2D = false)
        {
            Entity = entity;
            FirstVertex = firstVertex;
            VertexCount = vertexCount;
            FirstIndex = firstIndex;
            IndexCount = indexCount;
            Bounds = bounds;
            DrawOrderKey = drawOrderKey;
            IsPlanar2D = isPlanar2D;
        }

        internal SceneEntity Entity { get; }
        internal uint FirstVertex { get; }
        internal uint VertexCount { get; }
        internal uint FirstIndex { get; }
        internal uint IndexCount { get; }
        internal int GeometryId { get; set; } = -1;
        internal AABB Bounds { get; set; }
        internal EntityDrawOrderKey? DrawOrderKey { get; }
        internal bool IsPlanar2D { get; }
        internal bool IsVisible => Entity.Visible;
    }

    /// <summary>One drawable buffer range; layer membership is external and entity ownership is represented by spans.</summary>
    internal sealed class SceneGeometry
    {
        public int Id = -1;
        public UInt32 vertexCount = 0;
        public UInt32 indexCount = 0;

        public UInt32 firstIndex = 0;
        public Int32 vertexOffset = 0;

        /// <summary>First index into Scene.Indices for unique mesh-boundary edges (line pairs).</summary>
        public UInt32 edgeFirstIndex = 0;

        /// <summary>Number of indices for mesh edges (2 per line segment).</summary>
        public UInt32 edgeIndexCount = 0;

        public UInt32 firstInstance = 0;
        public UInt32 instanceCount = 1;
        public PrimitiveType primitiveType = PrimitiveType.LineStrip;

        internal GeometryRenderState RenderState { get; set; } = new();
        internal InfiniteLineDefinition? InfiniteLine { get; set; }
        internal EntityDrawOrderKey? DrawOrderKey { get; set; }
        internal bool IsPlanar2D { get; set; }
        internal List<EntityGeometryRange> EntityRanges { get; } = [];
        public AABB AABB = new AABB();

        internal bool HasMeshEdges => edgeIndexCount >= 2;
        internal bool IsVisible => EntityRanges.Count == 0 || EntityRanges.Any(range => range.IsVisible);
    }
}
