// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using CadViewer3D.Mathematics;

namespace CadViewer3D.Scene
{
    /// <summary>
    /// A lexicographic path through model-space and nested block draw order. Components
    /// are assigned from each owning block's SORTENTSTABLE order, or from source entity
    /// order when no sorting table exists; stable ties use the source entity order.
    /// </summary>
    internal sealed class EntityDrawOrderKey : IComparable<EntityDrawOrderKey>
    {
        private readonly int[] components;

        internal EntityDrawOrderKey(params int[] components)
        {
            this.components = (int[])components.Clone();
        }

        internal EntityDrawOrderKey(int component)
        {
            components = [component];
        }

        // Appending creates a private array; only caller-supplied arrays need a defensive copy.
        private EntityDrawOrderKey(EntityDrawOrderKey prefix, ReadOnlySpan<int> suffix)
        {
            components = new int[prefix.components.Length + suffix.Length];
            prefix.components.CopyTo(components, 0);
            suffix.CopyTo(components.AsSpan(prefix.components.Length));
        }

        internal EntityDrawOrderKey Append(int component)
        {
            return new EntityDrawOrderKey(this, [component]);
        }

        internal EntityDrawOrderKey Append(EntityDrawOrderKey suffix)
        {
            return new EntityDrawOrderKey(this, suffix.components);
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
        SurfaceMeshFill = 4,
        SurfaceMeshEdge = 5,
        AnnotationLine = 6,
        /// <summary>Solid-fill 2D geometry: SOLID/TRACE fills and HATCH solid/gradient fills.</summary>
        Fill2D = 7,
        /// <summary>Raster image texture/footprint; displayed in every visual style.</summary>
        RasterImage = 8,
        /// <summary>PDF underlay page content; AutoCAD displays it only in 2D Wireframe.</summary>
        PdfUnderlay = 9,
        /// <summary>Wide polyline ribbon fill; requires both 2D fill display and model faces.</summary>
        WidePolylineFill = 10,
        /// <summary>Wide polyline ribbon boundary; follows the visual style's edge display setting.</summary>
        WidePolylineOutline = 11,
        /// <summary>Filled layer-color placeholder replacing PDF underlay content in non-2D styles.</summary>
        PdfUnderlayPlaceholder = 12,
        /// <summary>PDF underlay frame; visible when the page content is not rendered.</summary>
        PdfUnderlayFrame = 13,
        /// <summary>All source-topology edges of a surface mesh (AutoCAD Isolines edge style).</summary>
        SurfaceMeshIsoline = 14,
        /// <summary>Surface mesh edges sharper than the facet crease angle.</summary>
        SurfaceMeshFacetEdge = 15,
        /// <summary>View-dependent silhouette edges of a surface mesh.</summary>
        SurfaceMeshSilhouetteEdge = 16,
        /// <summary>Analytic DXF curve strokes (circle/arc/ellipse/spline) that stay smooth under Sketchy.</summary>
        CurveStroke = 17,
        /// <summary>Open 3DFACE outline whose source edge is masked by group 70.</summary>
        Face3DOutline = 18,
        /// <summary>Isolated zero-length 3DFACE sides, independent of the POINT marker setting.</summary>
        Face3DPoint = 19,
        Face3DMaskedPoint = 20,
    }

    /// <summary>
    /// Source edge endpoints and adjacent face normals for a surface mesh, used to
    /// select view-dependent silhouette edges without rebuilding the mesh topology.
    /// Boundary edges store a zero second normal and remain active in every view.
    /// </summary>
    /// <summary>
    /// Pre-triangulation polygon face loops for a surface mesh, indexed relative
    /// to its owning geometry's vertices, used to classify facet and silhouette
    /// edges without promoting triangulation diagonals into visible edges.
    /// </summary>
    internal sealed class SurfaceFaceTopology
    {
        internal required ushort[] VertexIndices { get; init; }
        internal required int[] FaceVertexCounts { get; init; }

        internal SurfaceFaceTopology Clone() => new()
        {
            VertexIndices = (ushort[])VertexIndices.Clone(),
            FaceVertexCounts = (int[])FaceVertexCounts.Clone(),
        };
    }

    internal sealed class SurfaceSilhouetteTopology
    {
        internal required ushort[] VertexIndices { get; init; }
        internal required Vec3[] FaceNormals { get; init; }
        internal int EdgeCount => VertexIndices.Length / 2;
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
        PointMarkerStyle PointMarkerStyle,
        int MaterialTextureIndex = -1,
        uint MaterialColor = 0,
        bool HasMaterial = false,
        uint MaterialSpecularColor = 0,
        float MaterialGloss = 0.5f,
        bool MaterialHasTransparency = false,
        bool HasTransparentInstance = false);

    internal sealed class GeometryRenderState
    {
        internal LineType AssignedLineType { get; set; } = LineType.ByLayer;
        internal int TextureIndex { get; set; } = -1;
        internal int MaterialTextureIndex { get; set; } = -1;
        internal uint MaterialColor { get; set; }
        internal uint MaterialSpecularColor { get; set; }
        internal float MaterialGloss { get; set; } = 0.5f;
        internal bool HasMaterial { get; set; }
        internal bool MaterialIsByBlock { get; set; }
        internal bool MaterialFollowsLayer { get; set; }
        internal bool MaterialHasTransparency { get; set; }
        internal bool HasTransparentInstance { get; set; }
        internal GeometryRenderRole Role { get; set; }
        internal PointMarkerStyle PointMarkerStyle { get; set; }
        internal GeometryEdgePolicy EdgePolicy { get; set; } = GeometryEdgePolicy.Generate;

        internal bool IsAnnotationFill => Role == GeometryRenderRole.AnnotationFill;
        internal bool IsAnnotationLine => Role == GeometryRenderRole.AnnotationLine;
        internal bool IsFace3DFill => Role == GeometryRenderRole.Face3DFill;
        internal bool IsWipeout => Role == GeometryRenderRole.Wipeout;
        internal bool IsFill2D => Role == GeometryRenderRole.Fill2D;
        internal bool IsRasterImage => Role == GeometryRenderRole.RasterImage;
        internal bool IsPdfUnderlay => Role == GeometryRenderRole.PdfUnderlay;
        internal bool IsWidePolylineFill => Role == GeometryRenderRole.WidePolylineFill;
        internal bool IsWidePolylineOutline => Role == GeometryRenderRole.WidePolylineOutline;
        internal bool IsPdfUnderlayPlaceholder => Role == GeometryRenderRole.PdfUnderlayPlaceholder;
        internal bool IsPdfUnderlayFrame => Role == GeometryRenderRole.PdfUnderlayFrame;

        internal bool IsAnnotationFamily => Role is GeometryRenderRole.AnnotationFill or
            GeometryRenderRole.AnnotationLine or GeometryRenderRole.Fill2D or
            GeometryRenderRole.RasterImage or GeometryRenderRole.PdfUnderlay or
            GeometryRenderRole.WidePolylineFill;

        /// <summary>Fill/annotation roles have no source-topology mesh edges of their own.</summary>
        internal bool SuppressesMeshEdges => IsWipeout || IsFace3DFill || IsAnnotationFamily || IsPdfUnderlayPlaceholder;

        internal LineType ResolveLineType(Layer layer) =>
            AssignedLineType == LineType.ByLayer ? layer.LineType : AssignedLineType;

        internal GeometryRenderKey CreateBatchKey(Layer layer) => new(
            ResolveLineType(layer),
            TextureIndex,
            Role,
            PointMarkerStyle,
            MaterialTextureIndex,
            MaterialColor,
            HasMaterial,
            MaterialSpecularColor,
            MaterialGloss,
            HasMaterial && MaterialHasTransparency,
            HasTransparentInstance);

        internal GeometryRenderState Clone() => new()
        {
            AssignedLineType = AssignedLineType,
            TextureIndex = TextureIndex,
            MaterialTextureIndex = MaterialTextureIndex,
            MaterialColor = MaterialColor,
            MaterialSpecularColor = MaterialSpecularColor,
            MaterialGloss = MaterialGloss,
            HasMaterial = HasMaterial,
            MaterialIsByBlock = MaterialIsByBlock,
            MaterialFollowsLayer = MaterialFollowsLayer,
            MaterialHasTransparency = MaterialHasTransparency,
            HasTransparentInstance = HasTransparentInstance,
            Role = Role,
            PointMarkerStyle = PointMarkerStyle,
            EdgePolicy = EdgePolicy
        };
    }

    /// <summary>
    /// Viewport-clipped infinite DXF RAY/XLINE geometry.
    /// When <see cref="Pattern"/> is null the mesh keeps two endpoints; otherwise the mesh owns a
    /// capacity-backed vertex region that is refilled from the pattern on view changes, with phase
    /// measured from <see cref="Origin"/> along <see cref="Direction"/>. Active draw count is
    /// <see cref="SceneGeometry.vertexCount"/>; <see cref="ReservedVertexCount"/> is capacity only.
    /// </summary>
    internal readonly record struct InfiniteLineDefinition(
        Vec3 Origin,
        Vec3 Direction,
        bool BothDirections,
        double[]? Pattern = null,
        int ReservedVertexCount = 2)
    {
        internal bool HasPattern => Pattern is { Length: > 0 };
    }

    /// <summary>Result flags from regenerating infinite-line geometry for a view.</summary>
    internal readonly record struct InfiniteLineUpdateResult(bool CapacityGrew, bool DrawCommandsChanged);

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
        internal uint VertexCount { get; set; }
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

        /// <summary>Index range for facet edges sharper than the surface crease angle.</summary>
        internal UInt32 facetEdgeFirstIndex = 0;
        internal UInt32 facetEdgeIndexCount = 0;

        /// <summary>Fixed-capacity index range refilled with the active silhouette edges for the view.</summary>
        internal UInt32 silhouetteEdgeFirstIndex = 0;
        internal UInt32 silhouetteEdgeIndexCount = 0;

        /// <summary>Source-topology edge pairs, indexed relative to this geometry's vertices.</summary>
        internal List<ushort>? ExplicitEdgeIndices { get; set; }
        internal bool HasExplicitEdgeTopology { get; set; }
        /// <summary>Pre-triangulation polygon face loops, indexed relative to this geometry's vertices.</summary>
        internal SurfaceFaceTopology? SurfaceFaces { get; set; }
        internal SurfaceSilhouetteTopology? SurfaceSilhouette { get; set; }

        public UInt32 firstInstance = 0;
        public UInt32 instanceCount = 1;
        public GeometryPrimitive primitiveType = GeometryPrimitive.LineStrip;

        internal GeometryRenderState RenderState { get; set; } = new();
        // Only RAY/XLINE drawables need clipping state. Keep it off the millions of finite meshes.
        private sealed class InfiniteLineState
        {
            internal InfiniteLineDefinition? Definition;
            internal double? Start;
            internal double? End;
            internal bool GrowthFailed;
        }

        private InfiniteLineState? clipping;
        internal InfiniteLineDefinition? InfiniteLine
        {
            get => clipping?.Definition;
            set => (clipping ??= new()).Definition = value;
        }
        /// <summary>Cached clipped parameter interval for patterned infinite lines; skips unchanged views.</summary>
        internal double? InfiniteClipStartParameter
        {
            get => clipping?.Start;
            set => (clipping ??= new()).Start = value;
        }
        internal double? InfiniteClipEndParameter
        {
            get => clipping?.End;
            set => (clipping ??= new()).End = value;
        }
        /// <summary>One-time Trace when capacity growth fails for this patterned infinite line.</summary>
        internal bool InfiniteCapacityGrowthFailed
        {
            get => clipping?.GrowthFailed ?? false;
            set => (clipping ??= new()).GrowthFailed = value;
        }
        internal EntityDrawOrderKey? DrawOrderKey { get; set; }
        internal bool IsPlanar2D { get; set; }
        internal List<EntityGeometryRange> EntityRanges { get; } = new(1);
        public AABB AABB = new AABB();

        internal bool HasMeshEdges => edgeIndexCount >= 2;
        internal bool HasFacetEdges => facetEdgeIndexCount >= 2;
        internal bool HasSilhouetteEdges => silhouetteEdgeIndexCount >= 2;
        internal bool IsVisible => EntityRanges.Count == 0 || EntityRanges.Exists(static range => range.IsVisible);
    }
}
