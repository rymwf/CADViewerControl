using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;

namespace MAS.DxfViewer3D.Scene
{
    struct DrawArraysIndirectCommand
    {
        public UInt32 vertexCount = 0;
        public UInt32 instanceCount = 1;
        public UInt32 firstVertex = 0;
        public UInt32 firstInstance = 0;
        public Int32 meshIndex = 0;
        private Int32 padding0= 0;
        private Int32 padding1= 0;
        private Int32 padding2= 0;
        public DrawArraysIndirectCommand() { }
    };
    struct DrawElementsIndirectCommand
    {
        public UInt32 indexCount = 0;
        public UInt32 instanceCount = 1;
        public UInt32 firstIndex = 0;
        public Int32 vertexOffset = 0;
        public UInt32 firstInstance = 0;
        public Int32 meshIndex = 0;
        private Int32 padding0= 0;
        private Int32 padding1= 0;

        public DrawElementsIndirectCommand() { }
    };

    struct InstanceAttribute
    {
        public uint Color = 0xffffffff;
        public float LineWidth = 1;
        public int primitiveType = (int)PrimitiveType.LineStrip;
        private int padding;
        public InstanceAttribute() { }
    }

    struct Vertex
    {
        public Vector3 Position;
        public Vector3 Normal = new Vector3(0, 0, 1);
        public Vector2 TexCoord;

        public Vertex() { }

        public Vertex(float x, float y, float z)
        {
            Position = new Vector3(x, y, z);
            TexCoord = Vector2.Zero;
        }
        public Vertex(Vector3 p)
        {
            Position = new Vector3(p);
            TexCoord = Vector2.Zero;
        }

        public Vertex(Vector3 p, Vector3 n)
        {
            Position = new Vector3(p);
            Normal = new Vector3(n);
            TexCoord = Vector2.Zero;
        }

        public Vertex(Vector3 p, Vector3 n, Vector2 texCoord)
        {
            Position = new Vector3(p);
            Normal = new Vector3(n);
            TexCoord = new Vector2(texCoord.X, texCoord.Y);
        }
    }

    struct AABB
    {
        public Vector3 Min { get; set; } = new Vector3(float.MaxValue);
        public Vector3 Max { get; set; } = new Vector3(float.MinValue);
        public AABB() { }

        public Vector3 Size()
        {
            return Max - Min;
        }
        public Vector3 Center()
        {
            return (Min + Max) / 2;
        }

        public bool IsValid => Min.X <= Max.X && Min.Y <= Max.Y && Min.Z <= Max.Z;

        public void Merge(AABB other)
        {
            Min = Vector3.ComponentMin(Min, other.Min);
            Max = Vector3.ComponentMax(Max, other.Max);
        }
        public void Merge(Vector3 p)
        {
            Min = Vector3.ComponentMin(Min, p);
            Max = Vector3.ComponentMax(Max, p);
        }
        public void Reset()
        {
            Min = new Vector3(float.MaxValue);
            Max = new Vector3(float.MinValue);
        }
    }
}
