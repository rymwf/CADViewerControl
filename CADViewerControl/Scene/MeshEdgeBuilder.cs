// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only

namespace CadViewer3D.Scene
{
    /// <summary>Builds unique triangle-mesh boundary/shared edges into Scene.Indices.</summary>
    internal static class MeshEdgeBuilder
    {
        public static void BuildAll(Scene scene)
        {
            foreach (var layer in scene.Layers)
            foreach (var geometry in layer.Drawables)
            {
                geometry.edgeFirstIndex = 0;
                geometry.edgeIndexCount = 0;
                // Annotation fills (TEXT/MTEXT) stay shaded in wireframe; skip edge extraction.
                if (geometry.RenderState.EdgePolicy == GeometryEdgePolicy.Suppress ||
                    geometry.RenderState.IsAnnotationFill || geometry.RenderState.IsWipeout ||
                    !IsTriangleMesh(geometry.primitiveType))
                    continue;

                var edges = geometry.HasExplicitEdgeTopology
                    ? CollectExplicitEdges(geometry.ExplicitEdgeIndices ?? [])
                    : CollectEdges(scene, geometry);
                if (edges.Count == 0)
                    continue;

                geometry.edgeFirstIndex = (uint)scene.Indices.Count;
                foreach (var (a, b) in edges)
                {
                    scene.Indices.Add(a);
                    scene.Indices.Add(b);
                }
                geometry.edgeIndexCount = (uint)(edges.Count * 2);
            }
        }

        private static List<(ushort A, ushort B)> CollectExplicitEdges(IReadOnlyList<ushort> indices)
        {
            var unique = new HashSet<ulong>();
            var result = new List<(ushort, ushort)>();
            for (var index = 0; index + 1 < indices.Count; index += 2)
            {
                var first = indices[index];
                var second = indices[index + 1];
                if (first == second)
                    continue;
                var low = first < second ? first : second;
                var high = first < second ? second : first;
                if (unique.Add(((ulong)low << 16) | high))
                    result.Add((low, high));
            }
            return result;
        }

        private static bool IsTriangleMesh(GeometryPrimitive type) =>
            type is GeometryPrimitive.Triangles or GeometryPrimitive.TriangleStrip or GeometryPrimitive.TriangleFan;

        private static List<(ushort A, ushort B)> CollectEdges(Scene scene, SceneGeometry geometry)
        {
            var unique = new HashSet<ulong>();
            var result = new List<(ushort, ushort)>();

            void AddEdge(ushort a, ushort b)
            {
                if (a == b)
                    return;
                var lo = a < b ? a : b;
                var hi = a < b ? b : a;
                var key = ((ulong)lo << 16) | hi;
                if (!unique.Add(key))
                    return;
                result.Add((lo, hi));
            }

            if (geometry.indexCount >= 3)
            {
                var start = (int)geometry.firstIndex;
                var count = (int)geometry.indexCount;
                if (geometry.primitiveType == GeometryPrimitive.Triangles)
                {
                    for (var i = 0; i + 2 < count; i += 3)
                    {
                        var i0 = scene.Indices[start + i];
                        var i1 = scene.Indices[start + i + 1];
                        var i2 = scene.Indices[start + i + 2];
                        AddEdge(i0, i1);
                        AddEdge(i1, i2);
                        AddEdge(i2, i0);
                    }
                }
                else if (geometry.primitiveType == GeometryPrimitive.TriangleStrip)
                {
                    for (var i = 0; i + 2 < count; i++)
                    {
                        var i0 = scene.Indices[start + i];
                        var i1 = scene.Indices[start + i + 1];
                        var i2 = scene.Indices[start + i + 2];
                        AddEdge(i0, i1);
                        AddEdge(i1, i2);
                        AddEdge(i2, i0);
                    }
                }
                else if (geometry.primitiveType == GeometryPrimitive.TriangleFan)
                {
                    var hub = scene.Indices[start];
                    for (var i = 1; i + 1 < count; i++)
                    {
                        var i1 = scene.Indices[start + i];
                        var i2 = scene.Indices[start + i + 1];
                        AddEdge(hub, i1);
                        AddEdge(i1, i2);
                        AddEdge(i2, hub);
                    }
                }
            }
            else if (geometry.vertexCount >= 3 && geometry.primitiveType == GeometryPrimitive.Triangles)
            {
                var count = (int)geometry.vertexCount;
                for (var i = 0; i + 2 < count; i += 3)
                {
                    var i0 = (ushort)i;
                    var i1 = (ushort)(i + 1);
                    var i2 = (ushort)(i + 2);
                    AddEdge(i0, i1);
                    AddEdge(i1, i2);
                    AddEdge(i2, i0);
                }
            }

            return result;
        }
    }
}
