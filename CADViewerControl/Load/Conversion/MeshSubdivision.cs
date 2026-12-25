// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Collections.Generic;
using CadViewer3D.Mathematics;

namespace CadViewer3D.Load
{
    /// <summary>
    /// Catmull-Clark subdivision for DXF MESH control cages. AutoCAD displays a MESH
    /// entity at its subdivision level (DXF group 91), so silhouettes follow the
    /// smoothed surface while isolines stay on the level-0 edge layout as limit curves.
    /// </summary>
    internal static class MeshSubdivision
    {
        /// <summary>
        /// Upper bound on subdivided display triangles to keep large meshes bounded.
        /// A level that would exceed this budget is not applied.
        /// </summary>
        internal const int MaxDisplayTriangles = 250_000;

        /// <summary>
        /// Upper bound on subdivided display vertices matching the viewer's 16-bit index buffer.
        /// A level that would exceed this cap is not applied so the entity degrades instead of failing load.
        /// </summary>
        internal const int MaxDisplayVertices = ushort.MaxValue + 1;

        internal static bool TrySubdivide(
            IReadOnlyList<Vec3> vertices,
            IReadOnlyList<int[]> faces,
            int levels,
            out List<Vec3> resultVertices,
            out List<int[]> resultFaces,
            out int appliedLevels) =>
            TrySubdivide(vertices, faces, null, levels, out resultVertices, out resultFaces, out _, out appliedLevels);

        internal static bool TrySubdivide(
            IReadOnlyList<Vec3> vertices,
            IReadOnlyList<int[]> faces,
            IReadOnlyList<(int Start, int End)>? sourceEdges,
            int levels,
            out List<Vec3> resultVertices,
            out List<int[]> resultFaces,
            out List<(int Start, int End)> resultSourceEdges,
            out int appliedLevels)
        {
            resultVertices = new List<Vec3>(vertices);
            resultFaces = new List<int[]>(faces);
            resultSourceEdges = [];
            appliedLevels = 0;
            if (levels <= 0)
            {
                if (sourceEdges != null)
                {
                    foreach (var (start, end) in sourceEdges)
                    {
                        if (start < 0 || end < 0 || start >= vertices.Count || end >= vertices.Count)
                            return false;
                        if (start == end)
                            continue;
                        resultSourceEdges.Add((start, end));
                    }
                }
                return true;
            }
            if (!IsValidCage(resultVertices, resultFaces))
                return false;

            var chains = new List<int[]>();
            if (sourceEdges != null)
            {
                var seenEdges = new HashSet<ulong>();
                foreach (var (start, end) in sourceEdges)
                {
                    if (start < 0 || end < 0 || start >= vertices.Count || end >= vertices.Count)
                        return false;
                    if (start == end)
                        continue;
                    if (seenEdges.Add(MakeEdgeKey(start, end)))
                        chains.Add([start, end]);
                }
            }

            for (var level = 0; level < levels; level++)
            {
                long nextQuads = 0;
                foreach (var face in resultFaces)
                    nextQuads += face.Length;
                if (nextQuads * 2 > MaxDisplayTriangles ||
                    (long)resultVertices.Count + resultFaces.Count > MaxDisplayVertices)
                    break;

                var outcome = TrySubdivideOnce(resultVertices, resultFaces, chains, out var nextVertices, out var nextFaces, out var nextChains);
                if (outcome == StepOutcome.InvalidTopology)
                    return false;
                if (outcome == StepOutcome.ExceededBudget)
                    break;

                resultVertices = nextVertices;
                resultFaces = nextFaces;
                chains = nextChains;
                appliedLevels++;
            }

            foreach (var chain in chains)
            {
                for (var i = 0; i + 1 < chain.Length; i++)
                    resultSourceEdges.Add((chain[i], chain[i + 1]));
            }

            return true;
        }

        private enum StepOutcome
        {
            Applied,
            ExceededBudget,
            InvalidTopology,
        }

        private static ulong MakeEdgeKey(int start, int end)
        {
            var low = start < end ? start : end;
            var high = start < end ? end : start;
            return ((ulong)(uint)low << 32) | (uint)high;
        }

        private static bool IsValidCage(IReadOnlyList<Vec3> vertices, IReadOnlyList<int[]> faces)
        {
            if (vertices.Count == 0 || faces.Count == 0)
                return false;
            foreach (var vertex in vertices)
            {
                if (!float.IsFinite(vertex.X) || !float.IsFinite(vertex.Y) || !float.IsFinite(vertex.Z))
                    return false;
            }
            foreach (var face in faces)
            {
                if (face.Length < 3)
                    return false;
                for (var i = 0; i < face.Length; i++)
                {
                    var index = face[i];
                    if (index < 0 || index >= vertices.Count)
                        return false;
                    for (var j = i + 1; j < face.Length; j++)
                    {
                        if (face[j] == index)
                            return false;
                    }
                }
            }
            return true;
        }

        private static StepOutcome TrySubdivideOnce(
            IReadOnlyList<Vec3> vertices,
            IReadOnlyList<int[]> faces,
            IReadOnlyList<int[]> sourceEdgeChains,
            out List<Vec3> nextVertices,
            out List<int[]> nextFaces,
            out List<int[]> nextSourceEdgeChains)
        {
            nextVertices = [];
            nextFaces = [];
            nextSourceEdgeChains = [];

            var vertexCount = vertices.Count;
            var faceCount = faces.Count;

            var facePoints = new Vec3[faceCount];
            for (var f = 0; f < faceCount; f++)
            {
                var face = faces[f];
                var sum = Vec3.Zero;
                for (var i = 0; i < face.Length; i++)
                    sum += vertices[face[i]];
                facePoints[f] = sum / face.Length;
            }

            var edgeMap = new Dictionary<ulong, int>();
            var edgeStart = new List<int>();
            var edgeEnd = new List<int>();
            var edgeFaces = new List<int>();
            var edgeFaceSum = new List<Vec3>();
            var edgeMidpoint = new List<Vec3>();

            int GetOrAddEdge(int start, int end)
            {
                var low = start < end ? start : end;
                var high = start < end ? end : start;
                var key = ((ulong)(uint)low << 32) | (uint)high;
                if (edgeMap.TryGetValue(key, out var existing))
                    return existing;
                var index = edgeStart.Count;
                edgeMap[key] = index;
                edgeStart.Add(low);
                edgeEnd.Add(high);
                edgeFaces.Add(0);
                edgeFaceSum.Add(Vec3.Zero);
                edgeMidpoint.Add((vertices[low] + vertices[high]) * 0.5f);
                return index;
            }

            for (var f = 0; f < faceCount; f++)
            {
                var face = faces[f];
                for (var i = 0; i < face.Length; i++)
                {
                    var edge = GetOrAddEdge(face[i], face[(i + 1) % face.Length]);
                    edgeFaces[edge]++;
                    edgeFaceSum[edge] += facePoints[f];
                }
            }

            if ((long)vertexCount + edgeStart.Count + faceCount > MaxDisplayVertices)
                return StepOutcome.ExceededBudget;

            var facePointSum = new Vec3[vertexCount];
            var facePointCount = new int[vertexCount];
            var edgeMidSum = new Vec3[vertexCount];
            var edgeCount = new int[vertexCount];
            var boundaryCount = new int[vertexCount];
            var boundaryNeighborSum = new Vec3[vertexCount];
            var nonManifoldVertex = new bool[vertexCount];

            for (var f = 0; f < faceCount; f++)
            {
                var face = faces[f];
                for (var i = 0; i < face.Length; i++)
                {
                    var vertex = face[i];
                    facePointSum[vertex] += facePoints[f];
                    facePointCount[vertex]++;
                }
            }

            for (var e = 0; e < edgeStart.Count; e++)
            {
                var a = edgeStart[e];
                var b = edgeEnd[e];
                edgeMidSum[a] += edgeMidpoint[e];
                edgeMidSum[b] += edgeMidpoint[e];
                edgeCount[a]++;
                edgeCount[b]++;
                if (edgeFaces[e] == 1)
                {
                    boundaryCount[a]++;
                    boundaryCount[b]++;
                    boundaryNeighborSum[a] += vertices[b];
                    boundaryNeighborSum[b] += vertices[a];
                }
                else if (edgeFaces[e] > 2)
                {
                    nonManifoldVertex[a] = true;
                    nonManifoldVertex[b] = true;
                }
            }

            nextVertices = new List<Vec3>(vertexCount + edgeStart.Count + faceCount);
            for (var v = 0; v < vertexCount; v++)
            {
                var position = vertices[v];
                var incidentEdges = edgeCount[v];
                if (incidentEdges == 0 || facePointCount[v] == 0 || nonManifoldVertex[v])
                {
                    nextVertices.Add(position);
                    continue;
                }

                if (boundaryCount[v] == 2)
                {
                    // Boundary curve rule: (v_prev + 6*v + v_next) / 8 keeps open
                    // boundaries on the smoothed limit curve.
                    nextVertices.Add((boundaryNeighborSum[v] + position * 6f) / 8f);
                }
                else if (boundaryCount[v] != 0 || incidentEdges < 3)
                {
                    // Non-manifold boundary or degenerate interior vertex: keep it fixed rather than guessing.
                    nextVertices.Add(position);
                }
                else
                {
                    // Interior vertex: (F + 2R + (n - 3)P) / n.
                    var faceAverage = facePointSum[v] / facePointCount[v];
                    var edgeAverage = edgeMidSum[v] / incidentEdges;
                    nextVertices.Add((faceAverage + edgeAverage * 2f + position * (incidentEdges - 3)) / incidentEdges);
                }
            }

            for (var e = 0; e < edgeStart.Count; e++)
            {
                nextVertices.Add(edgeFaces[e] == 2
                    ? (vertices[edgeStart[e]] + vertices[edgeEnd[e]] + edgeFaceSum[e]) / 4f
                    : edgeMidpoint[e]);
            }

            for (var f = 0; f < faceCount; f++)
                nextVertices.Add(facePoints[f]);

            var facePointBase = vertexCount + edgeStart.Count;
            var edgePointBase = vertexCount;
            nextFaces = new List<int[]>(faceCount * 4);
            for (var f = 0; f < faceCount; f++)
            {
                var face = faces[f];
                var count = face.Length;
                for (var i = 0; i < count; i++)
                {
                    var previous = face[(i + count - 1) % count];
                    var current = face[i];
                    var next = face[(i + 1) % count];
                    if (!edgeMap.TryGetValue(MakeEdgeKey(current, next), out var nextEdge) ||
                        !edgeMap.TryGetValue(MakeEdgeKey(previous, current), out var previousEdge))
                        return StepOutcome.InvalidTopology;
                    nextFaces.Add([
                        current,
                        edgePointBase + nextEdge,
                        facePointBase + f,
                        edgePointBase + previousEdge
                    ]);
                }
            }

            // Source topology edges follow their child segments so isolines stay on
            // the level-0 edge layout while bending with the smoothed surface.
            // Use read-only edgeMap lookups so stray non-face edges never alias face points.
            nextSourceEdgeChains = new List<int[]>(sourceEdgeChains.Count);
            foreach (var chain in sourceEdgeChains)
            {
                var updated = new List<int>(chain.Length * 2 - 1) { chain[0] };
                for (var i = 0; i + 1 < chain.Length; i++)
                {
                    if (!edgeMap.TryGetValue(MakeEdgeKey(chain[i], chain[i + 1]), out var edgeIndex))
                        return StepOutcome.InvalidTopology;
                    updated.Add(edgePointBase + edgeIndex);
                    updated.Add(chain[i + 1]);
                }
                nextSourceEdgeChains.Add(updated.ToArray());
            }

            return StepOutcome.Applied;
        }
    }
}
