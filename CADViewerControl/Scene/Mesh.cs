using CadViewer3D.Mathematics;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;

namespace CadViewer3D.Scene
{
    internal sealed class MeshPickRange
    {
        internal MeshPickRange(int sceneEntityId, uint firstVertex, uint vertexCount, AABB bounds)
        {
            SceneEntityId = sceneEntityId;
            FirstVertex = firstVertex;
            VertexCount = vertexCount;
            Bounds = bounds;
        }

        internal int SceneEntityId { get; }
        internal uint FirstVertex { get; }
        internal uint VertexCount { get; }
        internal AABB Bounds { get; }
        internal bool Visible { get; set; } = true;
    }

    internal class Mesh
    {
        public int Id = -1;
        public int SceneEntityId = -1;
        public string? EntityHandle;

        /// <summary>Per-mesh visibility for entity hide/show; layers still gate drawing via Layer.Enable.</summary>
        public bool Visible = true;
        internal List<MeshPickRange> PickRanges { get; } = [];
        public UInt32 vertexCount = 0;
        public UInt32 indexCount = 0;

        public UInt32 firstIndex = 0;
        public Int32 vertexOffset = 0; //first vertex

        /// <summary>First index into Scene.Indices for unique mesh-boundary edges (line pairs).</summary>
        public UInt32 edgeFirstIndex = 0;

        /// <summary>Number of indices for mesh edges (2 per line segment).</summary>
        public UInt32 edgeIndexCount = 0;

        public UInt32 firstInstance = 0;
        public UInt32 instanceCount = 1;

        public int TextureIndex = -1;

        public PrimitiveType primitiveType = PrimitiveType.LineStrip;

        /// <summary>Applies the drawing's PDMODE/PDSIZE settings to this DXF POINT entity.</summary>
        internal bool UsesAutoCadPointStyle { get; set; }

        public bool HasMeshEdges => edgeIndexCount >= 2;

        /// <summary>Whether generic wireframe edge extraction should derive edges from this mesh.</summary>
        internal bool GenerateMeshEdges { get; set; } = true;

        /// <summary>Set during DXF load when the source entity color is ByBlock.</summary>
        internal bool ColorIsByBlock;

        /// <summary>Set during DXF load when the source entity color is ByLayer.</summary>
        internal bool ColorIsByLayer;

        /// <summary>Set during DXF load when the source entity lineweight is ByBlock.</summary>
        internal bool LineWidthIsByBlock;

        /// <summary>Set during DXF load when the source entity lineweight is ByLayer.</summary>
        internal bool LineWidthIsByLayer;

        /// <summary>ByLayer/ByBlock transparency should be taken from the mesh layer when that layer changes.</summary>
        internal bool TransparencyFollowsLayer;

        /// <summary>Set during DXF load when the source entity linetype is ByBlock.</summary>
        internal bool LineTypeIsByBlock;

        /// <summary>
        /// Glyph / annotation fills stay shaded in wireframe styles (AutoCAD-like TEXT/MTEXT),
        /// instead of being drawn as triangle mesh edges.
        /// </summary>
        internal bool KeepFilledInWireframe;

        /// <summary>Marks DXF 3DFACE fill triangles so wireframe styles can retain only the entity's edges.</summary>
        internal bool IsFace3DFill;

        /// <summary>Wipeout boundary rendered in the final masking pass.</summary>
        internal bool IsWipeout;

        /// <summary>Infinite DXF lines are clipped to the current view and kept outside drawing bounds.</summary>
        internal bool IsInfiniteLine { get; set; }
        internal Vector3 InfiniteLineOrigin { get; set; }
        internal Vector3 InfiniteLineDirection { get; set; }
        internal bool InfiniteLineBothDirections { get; set; }

        private LineType _lineType = LineType.ByLayer;

        public AABB AABB = new AABB();

        /// <summary>Line type assigned at creation, before ByLayer resolution.</summary>
        internal LineType AssignedLineType => _lineType;

        public LineType LineType
        {
            get
            {
                if (_lineType == LineType.ByLayer)
                    return Layer.LineType;
                else
                    return _lineType;
            }
            set
            {
                _lineType = value;
            }
        }

        public Layer Layer { get; }

        public Mesh(Layer layer)
        {
            this.Layer = layer;
        }
    }

}

