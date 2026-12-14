// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using CadViewer3D.Mathematics;

namespace CadViewer3D.Scene
{
    struct InstanceAttribute
    {
        public uint Color = 0xffffffff;
        public float LineWidth = 1;
        public int primitiveType = (int)GeometryPrimitive.LineStrip;
#pragma warning disable CS0169 // Keeps InstanceAttribute 16-byte aligned with shader uvec4.
        private int padding;
#pragma warning restore CS0169
        public InstanceAttribute() { }
    }

    struct Vertex
    {
        public Vec3 Position;
        public Vec3 Normal = new Vec3(0, 0, 1);
        public Vec2 TexCoord;

        public Vertex() { }

        public Vertex(float x, float y, float z)
        {
            Position = new Vec3(x, y, z);
            TexCoord = Vec2.Zero;
        }
        public Vertex(Vec3 p)
        {
            Position = p;
            TexCoord = Vec2.Zero;
        }

        public Vertex(Vec3 p, Vec3 n)
        {
            Position = p;
            Normal = n;
            TexCoord = Vec2.Zero;
        }

        public Vertex(Vec3 p, Vec3 n, Vec2 texCoord)
        {
            Position = p;
            Normal = n;
            TexCoord = texCoord;
        }
    }

    struct AABB
    {
        public Vec3 Min { get; set; } = new Vec3(float.MaxValue);
        public Vec3 Max { get; set; } = new Vec3(float.MinValue);
        public AABB() { }

        public Vec3 Size()
        {
            return Max - Min;
        }
        public Vec3 Center()
        {
            return (Min + Max) / 2;
        }

        public bool IsValid => Min.X <= Max.X && Min.Y <= Max.Y && Min.Z <= Max.Z;

        public void Merge(AABB other)
        {
            Min = Vec3.ComponentMin(Min, other.Min);
            Max = Vec3.ComponentMax(Max, other.Max);
        }
        public void Merge(Vec3 p)
        {
            Min = Vec3.ComponentMin(Min, p);
            Max = Vec3.ComponentMax(Max, p);
        }
        public void Reset()
        {
            Min = new Vec3(float.MaxValue);
            Max = new Vec3(float.MinValue);
        }
    }
}