using OpenTK.Graphics.OpenGL;
using MAS.DxfViewer3D.Mathematics;

namespace MAS.DxfViewer3D.Scene
{
    internal class Mesh
    {
        public int Id = -1;
        public int SceneEntityId = -1;
        public string? EntityHandle;
        public UInt32 vertexCount = 0;
        public UInt32 indexCount = 0;

        public UInt32 firstIndex = 0;
        public Int32 vertexOffset = 0; //first vertex

        public UInt32 firstInstance = 0;
        public UInt32 instanceCount = 1;

        public int TextureIndex = -1;

        public PrimitiveType primitiveType = PrimitiveType.LineStrip;

        public int TextureHandle;

        private LineType _lineType = LineType.ByLayer;

        public AABB AABB = new AABB();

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

