using OpenTK.Graphics.OpenGL;

namespace CadViewer3D.Scene
{
    /// <summary>Builds unique triangle-mesh boundary/shared edges into Scene.Indices.</summary>
    internal static class MeshEdgeBuilder
    {
        public static void BuildAll(Scene scene)
        {
            foreach (var layer in scene.Layers)
            foreach (var mesh in layer.Meshes)
            {
                mesh.edgeFirstIndex = 0;
                mesh.edgeIndexCount = 0;
                // Annotation fills (TEXT/MTEXT) stay shaded in wireframe; skip edge extraction.
                if (!mesh.GenerateMeshEdges || mesh.KeepFilledInWireframe || mesh.IsWipeout || !IsTriangleMesh(mesh.primitiveType))
                    continue;

                var edges = CollectEdges(scene, mesh);
                if (edges.Count == 0)
                    continue;

                mesh.edgeFirstIndex = (uint)scene.Indices.Count;
                foreach (var (a, b) in edges)
                {
                    scene.Indices.Add(a);
                    scene.Indices.Add(b);
                }
                mesh.edgeIndexCount = (uint)(edges.Count * 2);
            }
        }

        private static bool IsTriangleMesh(PrimitiveType type) =>
            type is PrimitiveType.Triangles or PrimitiveType.TriangleStrip or PrimitiveType.TriangleFan;

        private static List<(ushort A, ushort B)> CollectEdges(Scene scene, Mesh mesh)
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

            if (mesh.indexCount >= 3)
            {
                var start = (int)mesh.firstIndex;
                var count = (int)mesh.indexCount;
                if (mesh.primitiveType == PrimitiveType.Triangles)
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
                else if (mesh.primitiveType == PrimitiveType.TriangleStrip)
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
                else if (mesh.primitiveType == PrimitiveType.TriangleFan)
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
            else if (mesh.vertexCount >= 3 && mesh.primitiveType == PrimitiveType.Triangles)
            {
                var count = (int)mesh.vertexCount;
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
