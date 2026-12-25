// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using CadViewer3D.Mathematics;
using CadViewer3D.Render.VisualStyles;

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
                geometry.facetEdgeFirstIndex = 0;
                geometry.facetEdgeIndexCount = 0;
                geometry.silhouetteEdgeFirstIndex = 0;
                geometry.silhouetteEdgeIndexCount = 0;
                geometry.SurfaceSilhouette = null;
                // Annotation fills (TEXT/MTEXT) stay shaded in wireframe; skip edge extraction.
                if (geometry.RenderState.EdgePolicy == GeometryEdgePolicy.Suppress ||
                    geometry.RenderState.SuppressesMeshEdges ||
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

                // Surface meshes distinguish isolines, crease-angle facet edges, and
                // view-dependent silhouettes for visual styles using EdgeStyleModel.
                if (geometry.RenderState.Role == GeometryRenderRole.SurfaceMeshFill)
                    BuildSurfaceEdgeGroups(scene, geometry, edges);
            }
        }

        private static void BuildSurfaceEdgeGroups(
            Scene scene,
            SceneGeometry geometry,
            IReadOnlyList<(ushort A, ushort B)> edges)
        {
            Dictionary<ulong, (Vec3 First, Vec3 Second, int Count)> faceNormals;
            List<(ushort A, ushort B)> candidateEdges;
            if (geometry.SurfaceFaces is { FaceVertexCounts.Length: > 0 } surfaceFaces)
            {
                // Classify facet and silhouette edges over pre-triangulation polygon
                // boundaries so smoothed MESH surfaces track the subdivided surface
                // without promoting fan-triangulation diagonals into visible edges.
                faceNormals = CollectPolygonFaceEdgeNormals(scene, geometry, surfaceFaces, out candidateEdges, out var candidateKeys);
                if (geometry.HasExplicitEdgeTopology)
                {
                    foreach (var (a, b) in edges)
                    {
                        if (candidateKeys.Add(EdgeKey(a, b)))
                            candidateEdges.Add((a, b));
                    }
                }
            }
            else
            {
                faceNormals = CollectTriangleEdgeNormals(scene, geometry);
                candidateEdges = edges is List<(ushort A, ushort B)> list ? list : [.. edges];
            }

            var facetEdges = new List<(ushort A, ushort B)>();
            var silhouetteEndpoints = new List<ushort>();
            var silhouetteNormals = new List<Vec3>();
            var creaseCosine = MathF.Cos(VisualStyleDescriptor.DefaultFacetCreaseAngleDegrees * MathF.PI / 180f);

            foreach (var (a, b) in candidateEdges)
            {
                if (faceNormals.TryGetValue(EdgeKey(a, b), out var info) && info.Count >= 2)
                {
                    var dot = Math.Clamp(Vec3.Dot(info.First, info.Second), -1f, 1f);
                    if (dot <= creaseCosine)
                        facetEdges.Add((a, b));

                    // Coplanar neighbors never form a silhouette. Every other internal
                    // edge is a silhouette candidate selected from the current view.
                    if (dot < 1f - 1e-5f)
                    {
                        silhouetteEndpoints.Add(a);
                        silhouetteEndpoints.Add(b);
                        silhouetteNormals.Add(info.First);
                        silhouetteNormals.Add(info.Second);
                    }
                }
                else
                {
                    // An open mesh boundary (or an explicit edge outside the triangulation)
                    // remains a silhouette in every view.
                    silhouetteEndpoints.Add(a);
                    silhouetteEndpoints.Add(b);
                    silhouetteNormals.Add(info.Count == 1 ? info.First : Vec3.UnitZ);
                    silhouetteNormals.Add(Vec3.Zero);
                }
            }

            if (facetEdges.Count > 0)
            {
                geometry.facetEdgeFirstIndex = (uint)scene.Indices.Count;
                foreach (var (a, b) in facetEdges)
                {
                    scene.Indices.Add(a);
                    scene.Indices.Add(b);
                }
                geometry.facetEdgeIndexCount = (uint)(facetEdges.Count * 2);
            }

            if (silhouetteEndpoints.Count > 0)
            {
                geometry.silhouetteEdgeFirstIndex = (uint)scene.Indices.Count;
                // Fixed-capacity range: inactive slots use a degenerate (a, a) pair so
                // the draw command stays stable while the camera view changes.
                for (var index = 0; index < silhouetteEndpoints.Count; index += 2)
                {
                    var first = silhouetteEndpoints[index];
                    scene.Indices.Add(first);
                    scene.Indices.Add(first);
                }
                geometry.silhouetteEdgeIndexCount = (uint)silhouetteEndpoints.Count;
                geometry.SurfaceSilhouette = new SurfaceSilhouetteTopology
                {
                    VertexIndices = silhouetteEndpoints.ToArray(),
                    FaceNormals = silhouetteNormals.ToArray(),
                };
            }
        }

        private static Dictionary<ulong, (Vec3 First, Vec3 Second, int Count)> CollectPolygonFaceEdgeNormals(
            Scene scene,
            SceneGeometry geometry,
            SurfaceFaceTopology surfaceFaces,
            out List<(ushort A, ushort B)> candidateEdges,
            out HashSet<ulong> candidateKeys)
        {
            var result = new Dictionary<ulong, (Vec3 First, Vec3 Second, int Count)>();
            candidateEdges = [];
            candidateKeys = [];
            var vertexOffset = geometry.vertexOffset;
            var faceVertices = surfaceFaces.VertexIndices;
            var cursor = 0;

            foreach (var count in surfaceFaces.FaceVertexCounts)
            {
                if (count < 3 || cursor + count > faceVertices.Length)
                {
                    cursor += Math.Max(0, count);
                    continue;
                }

                var firstIndex = faceVertices[cursor];
                var firstPosition = scene.Vertices[vertexOffset + firstIndex].Position;
                var normalSum = Vec3.Zero;
                for (var i = 1; i + 1 < count; i++)
                {
                    var secondPosition = scene.Vertices[vertexOffset + faceVertices[cursor + i]].Position;
                    var thirdPosition = scene.Vertices[vertexOffset + faceVertices[cursor + i + 1]].Position;
                    normalSum += Vec3.Cross(secondPosition - firstPosition, thirdPosition - firstPosition);
                }

                var hasNormal = normalSum.LengthSquared > 1e-12f;
                var normal = hasNormal ? normalSum.Normalized() : default;
                for (var i = 0; i < count; i++)
                {
                    var a = faceVertices[cursor + i];
                    var b = faceVertices[cursor + (i + 1) % count];
                    if (a == b)
                        continue;

                    var low = a < b ? a : b;
                    var high = a < b ? b : a;
                    var key = ((ulong)low << 16) | high;
                    if (candidateKeys.Add(key))
                        candidateEdges.Add((low, high));

                    if (hasNormal)
                        AddEdgeNormal(result, key, normal);
                }

                cursor += count;
            }

            return result;
        }

        private static Dictionary<ulong, (Vec3 First, Vec3 Second, int Count)> CollectTriangleEdgeNormals(
            Scene scene,
            SceneGeometry geometry)
        {
            var result = new Dictionary<ulong, (Vec3 First, Vec3 Second, int Count)>();
            if (geometry.primitiveType != GeometryPrimitive.Triangles || geometry.indexCount < 3)
                return result;

            var start = (int)geometry.firstIndex;
            var count = (int)geometry.indexCount;
            var vertexOffset = geometry.vertexOffset;
            for (var index = 0; index + 2 < count; index += 3)
            {
                var first = scene.Indices[start + index];
                var second = scene.Indices[start + index + 1];
                var third = scene.Indices[start + index + 2];
                var firstPosition = scene.Vertices[vertexOffset + first].Position;
                var secondPosition = scene.Vertices[vertexOffset + second].Position;
                var thirdPosition = scene.Vertices[vertexOffset + third].Position;
                var normal = Vec3.Cross(secondPosition - firstPosition, thirdPosition - firstPosition);
                if (normal.LengthSquared <= 1e-12f)
                    continue;

                normal = normal.Normalized();
                AddEdgeNormal(result, EdgeKey(first, second), normal);
                AddEdgeNormal(result, EdgeKey(second, third), normal);
                AddEdgeNormal(result, EdgeKey(third, first), normal);
            }

            return result;
        }

        private static void AddEdgeNormal(
            Dictionary<ulong, (Vec3 First, Vec3 Second, int Count)> result,
            ulong key,
            Vec3 normal)
        {
            if (!result.TryGetValue(key, out var info))
            {
                result[key] = (normal, default, 1);
                return;
            }

            if (info.Count == 1)
                result[key] = (info.First, normal, 2);
            else
                result[key] = (info.First, info.Second, info.Count + 1);
        }

        private static ulong EdgeKey(ushort a, ushort b)
        {
            var low = a < b ? a : b;
            var high = a < b ? b : a;
            return ((ulong)low << 16) | high;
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
            var result = new List<(ushort A, ushort B)>();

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
