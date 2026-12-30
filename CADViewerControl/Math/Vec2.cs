// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Runtime.InteropServices;

namespace CadViewer3D.Mathematics
{
    /// <summary>CPU-side 2D float vector used by Scene/Load (layout matches float2 uploads).</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct Vec2 : IEquatable<Vec2>
    {
        public readonly float X;
        public readonly float Y;

        public Vec2(float x, float y)
        {
            X = x;
            Y = y;
        }

        public static Vec2 Zero => new(0f, 0f);
        public static Vec2 One => new(1f, 1f);

        public float Length => MathF.Sqrt(LengthSquared);
        public float LengthSquared => X * X + Y * Y;

        public Vec2 Normalized()
        {
            var length = Length;
            return length > 1e-12f ? this / length : Zero;
        }

        public static float Dot(Vec2 a, Vec2 b) => a.X * b.X + a.Y * b.Y;

        public static Vec2 operator +(Vec2 a, Vec2 b) => new(a.X + b.X, a.Y + b.Y);
        public static Vec2 operator -(Vec2 a, Vec2 b) => new(a.X - b.X, a.Y - b.Y);
        public static Vec2 operator -(Vec2 v) => new(-v.X, -v.Y);
        public static Vec2 operator *(Vec2 v, float s) => new(v.X * s, v.Y * s);
        public static Vec2 operator *(float s, Vec2 v) => v * s;
        public static Vec2 operator /(Vec2 v, float s) => new(v.X / s, v.Y / s);

        public bool Equals(Vec2 other) => X == other.X && Y == other.Y;
        public override bool Equals(object? obj) => obj is Vec2 other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(X, Y);
        public static bool operator ==(Vec2 left, Vec2 right) => left.Equals(right);
        public static bool operator !=(Vec2 left, Vec2 right) => !left.Equals(right);
        public override string ToString() => $"({X}, {Y})";
    }
}
