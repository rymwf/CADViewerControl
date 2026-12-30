// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Runtime.InteropServices;

namespace CadViewer3D.Mathematics
{
    /// <summary>
    /// Row-major 4x4 float matrix matching OpenTK.Matrix4 element naming (M11..M44)
    /// for CPU frustum extraction without referencing OpenTK in Scene.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct Mat4
    {
        public readonly float M11, M12, M13, M14;
        public readonly float M21, M22, M23, M24;
        public readonly float M31, M32, M33, M34;
        public readonly float M41, M42, M43, M44;

        public Mat4(
            float m11, float m12, float m13, float m14,
            float m21, float m22, float m23, float m24,
            float m31, float m32, float m33, float m34,
            float m41, float m42, float m43, float m44)
        {
            M11 = m11; M12 = m12; M13 = m13; M14 = m14;
            M21 = m21; M22 = m22; M23 = m23; M24 = m24;
            M31 = m31; M32 = m32; M33 = m33; M34 = m34;
            M41 = m41; M42 = m42; M43 = m43; M44 = m44;
        }
    }
}
