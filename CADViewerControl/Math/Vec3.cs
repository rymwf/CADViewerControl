// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Runtime.InteropServices;

namespace CadViewer3D.Mathematics
{
    /// <summary>CPU-side 3D float vector used by Scene/Load (layout matches float3 uploads).</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct Vec3 : IEquatable<Vec3>
    {
        public readonly float X;
        public readonly float Y;
        public readonly float Z;

        public Vec3(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public Vec3(float value) : this(value, value, value) { }

        public static Vec3 Zero => new(0f, 0f, 0f);
        public static Vec3 One => new(1f, 1f, 1f);
        public static Vec3 UnitX => new(1f, 0f, 0f);
        public static Vec3 UnitY => new(0f, 1f, 0f);
        public static Vec3 UnitZ => new(0f, 0f, 1f);

        public float Length => MathF.Sqrt(LengthSquared);
        public float LengthSquared => X * X + Y * Y + Z * Z;

        public Vec3 Normalized()
        {
            var length = Length;
            return length > 1e-12f ? this / length : Zero;
        }

        public static float Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        public static Vec3 Cross(Vec3 a, Vec3 b) => new(
            a.Y * b.Z - a.Z * b.Y,
            a.Z * b.X - a.X * b.Z,
            a.X * b.Y - a.Y * b.X);

        public static Vec3 ComponentMin(Vec3 a, Vec3 b) => new(
            MathF.Min(a.X, b.X),
            MathF.Min(a.Y, b.Y),
            MathF.Min(a.Z, b.Z));

        public static Vec3 ComponentMax(Vec3 a, Vec3 b) => new(
            MathF.Max(a.X, b.X),
            MathF.Max(a.Y, b.Y),
            MathF.Max(a.Z, b.Z));

        public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Vec3 operator -(Vec3 v) => new(-v.X, -v.Y, -v.Z);
        public static Vec3 operator *(Vec3 v, float s) => new(v.X * s, v.Y * s, v.Z * s);
        public static Vec3 operator *(float s, Vec3 v) => v * s;
        public static Vec3 operator /(Vec3 v, float s) => new(v.X / s, v.Y / s, v.Z / s);

        public bool Equals(Vec3 other) => X == other.X && Y == other.Y && Z == other.Z;
        public override bool Equals(object? obj) => obj is Vec3 other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(X, Y, Z);
        public static bool operator ==(Vec3 left, Vec3 right) => left.Equals(right);
        public static bool operator !=(Vec3 left, Vec3 right) => !left.Equals(right);
        public override string ToString() => $"({X}, {Y}, {Z})";
    }
}
