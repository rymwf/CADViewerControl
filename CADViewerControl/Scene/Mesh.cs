using OpenTK.Graphics.OpenGL;
using CadViewer3D.Mathematics;

namespace CadViewer3D.Scene
{
    internal class Mesh
    {
        public int Id = -1;
        public int SceneEntityId = -1;
        public string? EntityHandle;

        /// <summary>Per-mesh visibility for entity hide/show; layers still gate drawing via Layer.Enable.</summary>
        public bool Visible = true;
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

        public bool HasMeshEdges => edgeIndexCount >= 2;

        public int TextureHandle;

        /// <summary>Set during DXF load when the source entity color is ByBlock.</summary>
        internal bool ColorIsByBlock;

        /// <summary>Set during DXF load when the source entity lineweight is ByBlock.</summary>
        internal bool LineWidthIsByBlock;

        /// <summary>Set during DXF load when the source entity linetype is ByBlock.</summary>
        internal bool LineTypeIsByBlock;

        /// <summary>
        /// Glyph / annotation fills stay shaded in wireframe styles (AutoCAD-like TEXT/MTEXT),
        /// instead of being drawn as triangle mesh edges.
        /// </summary>
        internal bool KeepFilledInWireframe;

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

    class MeshComparer : IComparer<Mesh>
    {
        public int Compare(Mesh? x, Mesh? y)
        {
            if (x == null) return -1;
            if (y == null) return 1;

            var ret = x.LineType.CompareTo(y.LineType);
            if (ret == 0)
                ret = x.TextureHandle.CompareTo(y.TextureHandle);
            if (ret == 0)
                ret = x.primitiveType.CompareTo(y.primitiveType);
            if (ret == 0)
                ret = (x.indexCount > 0).CompareTo(y.indexCount > 0);
            return ret;
        }
    }
}

