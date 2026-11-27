// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using CadViewer3D.Mathematics;
using CadViewer3D.Scene;

namespace CadViewer3D.Render
{
    /// <summary>Maps Scene/Load CPU types to OpenTK at the Camera/Render boundary.</summary>
    internal static class OpenTkAdapter
    {
        internal static Vector2 ToOpenTk(Vec2 value) => new(value.X, value.Y);

        internal static Vector3 ToOpenTk(Vec3 value) => new(value.X, value.Y, value.Z);

        internal static Vec2 FromOpenTk(Vector2 value) => new(value.X, value.Y);

        internal static Vec3 FromOpenTk(Vector3 value) => new(value.X, value.Y, value.Z);

        internal static PrimitiveType ToOpenTk(GeometryPrimitive value) => (PrimitiveType)(int)value;

        internal static GeometryPrimitive FromOpenTk(PrimitiveType value) => (GeometryPrimitive)(int)value;

        internal static Mat4 FromOpenTk(Matrix4 value) => new(
            value.M11, value.M12, value.M13, value.M14,
            value.M21, value.M22, value.M23, value.M24,
            value.M31, value.M32, value.M33, value.M34,
            value.M41, value.M42, value.M43, value.M44);

        internal static Matrix4 ToOpenTk(Mat4 value) => new(
            value.M11, value.M12, value.M13, value.M14,
            value.M21, value.M22, value.M23, value.M24,
            value.M31, value.M32, value.M33, value.M34,
            value.M41, value.M42, value.M43, value.M44);
    }
}
