// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
namespace CadViewer3D.Scene
{
    /// <summary>
    /// CPU draw topology. Numeric values match OpenGL / OpenTK PrimitiveType
    /// so GPU uploads can cast without remapping tables.
    /// </summary>
    internal enum GeometryPrimitive
    {
        Points = 0,
        Lines = 1,
        LineLoop = 2,
        LineStrip = 3,
        Triangles = 4,
        TriangleStrip = 5,
        TriangleFan = 6,
        LinesAdjacency = 10,
        LineStripAdjacency = 11,
    }
}
