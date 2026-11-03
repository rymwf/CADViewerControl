using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using System.Runtime.CompilerServices;
using System.Diagnostics;
using System.Drawing;
using CadViewer3D.Mathematics;
using CadViewer3D.Render;

namespace CadViewer3D.Scene
{
    internal class Scene : IDisposable
    {
        public List<Vertex> Vertices { get; set; } = [];
        public List<UInt16> Indices { get; set; } = [];
        public List<InstanceAttribute> InstanceAttributes = [];
        public List<SceneImageTexture> ImageTextures { get; } = [];

        public int VBO { get; private set; } = 0;
        public int VBOInstanceAttributes { get; private set; } = 0;
        public int IBO { get; private set; } = 0;

        public List<Layer> Layers { get; set; } = [];

        public AABB AABB = new AABB();

        private Dictionary<string, Layer>? layerIndex;
        private SceneSpatialIndex? spatialIndex;
        private readonly List<ChunkDrawBatch> visibleBatches = [];
        private readonly Dictionary<int, SceneEntityMapping> entityMappings = [];
        private readonly Dictionary<string, int> entityIdsByHandle = new(StringComparer.OrdinalIgnoreCase);
        private int nextMeshId;

        internal IReadOnlyDictionary<int, SceneEntityMapping> EntityMappings => entityMappings;
        internal IEnumerable<SceneEntity> Entities => entityMappings.Values.Select(mapping => mapping.Entity);
        internal int LastVisibleChunkCount { get; private set; }
        internal int LastVisibleMeshCount { get; private set; }
        internal int LastVisitedSpatialNodeCount { get; private set; }
        internal int LastSubmittedBatchCount { get; private set; }

        internal int RegisterSceneEntity(string? handle, string? entityType = null)
        {
            var id = entityMappings.Count;
            entityMappings.Add(id, new SceneEntityMapping(
                id,
                string.IsNullOrWhiteSpace(handle) ? null : handle,
                string.IsNullOrWhiteSpace(entityType) ? null : entityType));
            if (!string.IsNullOrWhiteSpace(handle))
                entityIdsByHandle.TryAdd(handle, id);
            return id;
        }

        internal bool TryGetSceneEntityId(string handle, out int id) => entityIdsByHandle.TryGetValue(handle, out id);

        internal bool TryGetSceneEntity(int id, out SceneEntity? entity)
        {
            if (entityMappings.TryGetValue(id, out var mapping))
            {
                entity = mapping.Entity;
                return true;
            }

            entity = null;
            return false;
        }

        /// <summary>Rebuilds draw batches after mesh Visible changes without rebuilding the BVH.</summary>
        internal void RebuildDrawBatches(bool uploadCommands = false)
        {
            if (spatialIndex == null)
                return;
            spatialIndex.RebuildDrawBatches(Layers);
            if (uploadCommands)
                spatialIndex.UploadAllChunkCommands();
        }

        internal bool TryGetMesh(int meshId, out Mesh? mesh)
        {
            foreach (var layer in Layers)
            {
                foreach (var candidate in layer.Meshes)
                {
                    if (candidate.Id == meshId)
                    {
                        mesh = candidate;
                        return true;
                    }
                }
            }

            mesh = null;
            return false;
        }

        internal void BuildSpatialIndex()
        {
            foreach (var mapping in entityMappings.Values)
            {
                mapping.MeshIds.Clear();
                mapping.AABB = new AABB();
                mapping.LayerName = null;
            }

            foreach (var layer in Layers)
            foreach (var mesh in layer.Meshes)
            {
                if (mesh.Id < 0)
                    mesh.Id = nextMeshId++;
                if (mesh.SceneEntityId >= 0 && entityMappings.TryGetValue(mesh.SceneEntityId, out var mapping))
                {
                    mapping.MeshIds.Add(mesh.Id);
                    var bounds = mapping.AABB;
                    bounds.Merge(mesh.AABB);
                    mapping.AABB = bounds;
                    mapping.LayerName ??= layer.Name;
                }
            }

            spatialIndex?.Dispose();
            spatialIndex = SceneSpatialIndex.Build(Layers);
        }

        public void Reset()
        {
            spatialIndex?.Dispose();
            spatialIndex = null;
            foreach (var layer in Layers)
                layer.Dispose();
            foreach (var texture in ImageTextures)
                texture.Dispose();

            Vertices.Clear();
            Indices.Clear();
            InstanceAttributes.Clear();
            ImageTextures.Clear();
            Layers.Clear();
            layerIndex = null;
            AABB.Reset();
            entityMappings.Clear();
            entityIdsByHandle.Clear();
            visibleBatches.Clear();
            nextMeshId = 0;
            LastVisibleChunkCount = 0;
            LastVisibleMeshCount = 0;
            LastVisitedSpatialNodeCount = 0;
            LastSubmittedBatchCount = 0;
        }

        public Layer GetLayer(string name)
        {
            if (layerIndex == null || layerIndex.Count != Layers.Count)
            {
                layerIndex = new Dictionary<string, Layer>(Layers.Count, StringComparer.OrdinalIgnoreCase);
                foreach (var layer in Layers)
                    layerIndex[layer.Name] = layer;
            }

            return layerIndex.TryGetValue(name, out var match) ? match : null!;
        }
        public void UpdateAABB()
        {
            AABB.Reset();
            foreach (var layer in Layers)
            {
                layer.AABB.Reset();
                foreach (var mesh in layer.Meshes)
                {
                    mesh.AABB.Reset();
                    if (mesh.indexCount > 0)
                    {
                        for (int i = 0; i < mesh.indexCount; ++i)
                        {
                            var vertexIndex = mesh.vertexOffset + Indices[(int)mesh.firstIndex + i];
                            mesh.AABB.Merge(Vertices[vertexIndex].Position);
                        }
                    }
                    else
                    {
                        for (int i = 0; i < mesh.vertexCount; ++i)
                            mesh.AABB.Merge(Vertices[(int)mesh.vertexOffset + i].Position);
                    }
                    layer.AABB.Merge(mesh.AABB);
                }
                AABB.Merge(layer.AABB);
            }
        }

        private static bool IsTriangleMesh(PrimitiveType type) =>
            type is PrimitiveType.Triangles or PrimitiveType.TriangleStrip or PrimitiveType.TriangleFan;

        private bool NeedsMeshEdgeRebuild()
        {
            foreach (var layer in Layers)
            foreach (var mesh in layer.Meshes)
            {
                if (mesh.KeepFilledInWireframe)
                    continue;
                if (IsTriangleMesh(mesh.primitiveType) && mesh.vertexCount >= 3 && !mesh.HasMeshEdges)
                    return true;
            }
            return false;
        }

        public void UploadToGPU()
        {
            // MeshEdges must be baked before the spatial index creates wireframe batches.
            // Rebuild if the index was built earlier without edges (e.g. older load paths).
            if (spatialIndex == null || NeedsMeshEdgeRebuild())
            {
                UpdateAABB();
                MeshEdgeBuilder.BuildAll(this);
                BuildSpatialIndex();
            }

            {
                if (VBO == 0)
                    VBO = GL.GenBuffer();
                var tempData = Vertices.ToArray();
                GL.BindBuffer(BufferTarget.ArrayBuffer, VBO);
                GL.BufferData(BufferTarget.ArrayBuffer, Vertices.Count * Unsafe.SizeOf<Vertex>(), tempData, BufferUsageHint.StaticDraw);
            }

            if (InstanceAttributes.Count > 0)
            {
                if (VBOInstanceAttributes == 0)
                    VBOInstanceAttributes = GL.GenBuffer();
                var tempData = InstanceAttributes.ToArray();
                GL.BindBuffer(BufferTarget.ArrayBuffer, VBOInstanceAttributes);
                GL.BufferData(BufferTarget.ArrayBuffer, InstanceAttributes.Count * Unsafe.SizeOf<InstanceAttribute>(), tempData, BufferUsageHint.StaticDraw);
            }
            if (Indices.Count > 0)
            {
                if (IBO == 0)
                    IBO = GL.GenBuffer();
                var tempData = Indices.ToArray();
                GL.BindBuffer(BufferTarget.ArrayBuffer, IBO);
                GL.BufferData(BufferTarget.ArrayBuffer, Indices.Count * sizeof(UInt16), tempData, BufferUsageHint.StaticDraw);
            }
            GL.BindBuffer(BufferTarget.ArrayBuffer, 0);

            foreach (var texture in ImageTextures)
                texture.Upload();
            foreach (var layer in Layers)
            foreach (var mesh in layer.Meshes)
                mesh.TextureHandle = mesh.TextureIndex >= 0 && mesh.TextureIndex < ImageTextures.Count
                    ? ImageTextures[mesh.TextureIndex].Handle
                    : 0;

            foreach (var chunk in spatialIndex!.Chunks)
                chunk.UploadCommands();
        }

        public void Draw(ViewFrustum frustum) =>
            Draw(frustum, SceneDrawFilter.AllGeometry);

        public void Draw(ViewFrustum frustum, SceneDrawFilter filter)
        {
            if (spatialIndex == null)
                return;

            spatialIndex.CollectVisibleBatches(
                frustum,
                Layers,
                visibleBatches,
                out var visitedNodes,
                out var visibleChunks,
                out var visibleMeshes);
            LastVisitedSpatialNodeCount = visitedNodes;
            LastVisibleChunkCount = visibleChunks;
            LastVisibleMeshCount = visibleMeshes;

            int[] vbos = [VBO, VBOInstanceAttributes];
            GraphicsPipeline? boundPipeline = null;
            var submitted = 0;
            foreach (var batch in visibleBatches)
            {
                if (!filter.Accepts(batch))
                    continue;

                var textureHandle = batch.Key.TextureIndex >= 0 && batch.Key.TextureIndex < ImageTextures.Count
                    ? ImageTextures[batch.Key.TextureIndex].Handle
                    : 0;
                batch.Chunk.Draw(batch, vbos, IBO, textureHandle, ref boundPipeline);
                submitted++;
            }
            LastSubmittedBatchCount = submitted;
        }

        /// <summary>Selects which spatial batches participate in a render pass.</summary>
        internal readonly struct SceneDrawFilter
        {
            public bool IncludeSolidFaces { get; init; }
            public bool IncludeNativeLines { get; init; }
            public bool IncludeMeshEdges { get; init; }
            /// <summary>TEXT/MTEXT fills that remain shaded when FaceMode is None.</summary>
            public bool IncludeFilledAnnotations { get; init; }

            public static SceneDrawFilter AllGeometry => new()
            {
                IncludeSolidFaces = true,
                IncludeNativeLines = true,
                IncludeMeshEdges = false,
                IncludeFilledAnnotations = true,
            };

            public static SceneDrawFilter FacesAndNativeLines => new()
            {
                IncludeSolidFaces = true,
                IncludeNativeLines = true,
                IncludeMeshEdges = false,
                IncludeFilledAnnotations = true,
            };

            /// <summary>Shaded bodies + curves without TEXT/MTEXT fills (drawn in a stable pass).</summary>
            public static SceneDrawFilter FacesAndNativeLinesWithoutAnnotations => new()
            {
                IncludeSolidFaces = true,
                IncludeNativeLines = true,
                IncludeMeshEdges = false,
                IncludeFilledAnnotations = false,
            };

            public static SceneDrawFilter NativeLinesOnly => new()
            {
                IncludeSolidFaces = false,
                IncludeNativeLines = true,
                IncludeMeshEdges = false,
                IncludeFilledAnnotations = false,
            };

            /// <summary>Wireframe / Hidden: CAD curves as lines, annotation glyphs still filled.</summary>
            public static SceneDrawFilter NativeLinesAndFilledAnnotations => new()
            {
                IncludeSolidFaces = false,
                IncludeNativeLines = true,
                IncludeMeshEdges = false,
                IncludeFilledAnnotations = true,
            };

            public static SceneDrawFilter FilledAnnotationsOnly => new()
            {
                IncludeSolidFaces = false,
                IncludeNativeLines = false,
                IncludeMeshEdges = false,
                IncludeFilledAnnotations = true,
            };

            public static SceneDrawFilter MeshEdgesOnly => new()
            {
                IncludeSolidFaces = false,
                IncludeNativeLines = false,
                IncludeMeshEdges = true,
                IncludeFilledAnnotations = false,
            };

            public static SceneDrawFilter SolidFacesOnly => new()
            {
                IncludeSolidFaces = true,
                IncludeNativeLines = false,
                IncludeMeshEdges = false,
                // Depth pre-pass should occlude with annotation fills too.
                IncludeFilledAnnotations = true,
            };

            public bool Accepts(ChunkDrawBatch batch)
            {
                if (batch.Key.Kind == DrawBatchKind.MeshEdges)
                    return IncludeMeshEdges;

                if (IsLinePrimitive(batch.Key.PrimitiveType))
                    return IncludeNativeLines;

                if (batch.Key.KeepFilledInWireframe)
                    return IncludeSolidFaces || IncludeFilledAnnotations;

                return IncludeSolidFaces;
            }

            private static bool IsLinePrimitive(PrimitiveType type) =>
                type is PrimitiveType.Lines or PrimitiveType.LineStrip or PrimitiveType.LineLoop or
                        PrimitiveType.LinesAdjacency or PrimitiveType.LineStripAdjacency;
        }

        public void Dispose()
        {
            Reset();
            if (VBO != 0) GL.DeleteBuffer(VBO);
            if (VBOInstanceAttributes != 0) GL.DeleteBuffer(VBOInstanceAttributes);
            if (IBO != 0) GL.DeleteBuffer(IBO);
            VBO = 0;
            VBOInstanceAttributes = 0;
            IBO = 0;
        }

        public static void BuildCube(Scene scene)
        {
            Vector3 a = (-1, -1, -1);
            Vector3 b = (1, 1, 1);

            Vector3[] pos = {
                a,
                (b.X, a.Y, a.Z),
                (b.X, b.Y, a.Z),
                (a.X, b.Y, a.Z),

                (a.X, a.Y, b.Z),
                (b.X, a.Y, b.Z),
                b,
                (a.X, b.Y, b.Z),
            };

            Vector3[] Positions = [
                pos[0], pos[2], pos[1], pos[0], pos[3], pos[2],  //-z
                pos[4], pos[5], pos[6], pos[4], pos[6], pos[7],  // z
                pos[0], pos[4], pos[7], pos[0], pos[7], pos[3],  //-x
                pos[1], pos[2], pos[6], pos[1], pos[6], pos[5],  //+x
                pos[0], pos[5], pos[4], pos[0], pos[1], pos[5],  //-y
                pos[3], pos[7], pos[6], pos[3], pos[6], pos[2],  //+y
            ];

            Vector3[] Normals = [
                (0, 0, -1), (0, 0, -1), (0, 0, -1), (0, 0, -1), (0, 0, -1), (0, 0, -1),  //
                (0, 0, 1), (0, 0, 1), (0, 0, 1), (0, 0, 1), (0, 0, 1), (0, 0, 1),   //
                (-1, 0, 0), (-1, 0, 0), (-1, 0, 0), (-1, 0, 0), (-1, 0, 0), (-1, 0, 0),  //
                (1, 0, 0), (1, 0, 0), (1, 0, 0), (1, 0, 0), (1, 0, 0), (1, 0, 0),   //
                (0, -1, 0), (0, -1, 0), (0, -1, 0), (0, -1, 0), (0, -1, 0), (0, -1, 0),  //
                (0, 1, 0), (0, 1, 0), (0, 1, 0), (0, 1, 0), (0, 1, 0), (0, 1, 0),   //
            ];

            for (var i = 0; i < Positions.Length; i++)
                scene.Vertices.Add(new Vertex(Positions[i], Normals[i]));

            Layer layer = new Layer();
            scene.Layers.Add(layer);

            var instanceAttribute = new InstanceAttribute();
            instanceAttribute.primitiveType = (int)PrimitiveType.Triangles;
            scene.InstanceAttributes.Add(instanceAttribute);

            Mesh mesh = new Mesh(layer);
            mesh.vertexCount = (uint)scene.Vertices.Count;
            mesh.primitiveType = PrimitiveType.Triangles;
            layer.Meshes.Add(mesh);
        }
        public static void BuildTriangle(Scene scene)
        {
            scene.Vertices.Add(new Vertex(new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, 1f)));
            scene.Vertices.Add(new Vertex(new Vector3(1f, 0f, 0f), new Vector3(0f, 0f, 1f)));
            scene.Vertices.Add(new Vertex(new Vector3(0f, 1f, 0f), new Vector3(0f, 0f, 1f)));

            var instanceAttribute = new InstanceAttribute();
            instanceAttribute.primitiveType = (int)PrimitiveType.Triangles;
            scene.InstanceAttributes.Add(instanceAttribute);

            Layer layer;
            if (scene.Layers.Count > 0)
                layer = scene.Layers[0];
            else
            {
                layer = new Layer();
                scene.Layers.Add(layer);
            }

            Mesh mesh=new Mesh(layer);
            mesh.vertexCount = 3;
            layer.Meshes.Add(mesh);
        }
        public static void BuildQuad(Scene scene)
        {
            scene.Vertices.Add(new Vertex(new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, 1f)));
            scene.Vertices.Add(new Vertex(new Vector3(100f, 0f, 0f), new Vector3(0f, 0f, 1f)));
            scene.Vertices.Add(new Vertex(new Vector3(100f, 100f, 0f), new Vector3(0f, 0f, 1f)));
            scene.Vertices.Add(new Vertex(new Vector3(0f, 100f, 0f), new Vector3(0f, 0f, 1f)));

            var instanceAttribute = new InstanceAttribute();
            instanceAttribute.primitiveType = (int)PrimitiveType.LineLoop;
            scene.InstanceAttributes.Add(instanceAttribute);

            Layer layer;
            if (scene.Layers.Count > 0)
                layer = scene.Layers[0];
            else
            {
                layer = new Layer();
                scene.Layers.Add(layer);
            }

            //
            //{
            //    SubMesh subMesh = new SubMesh();
            //    subMesh.firstIndex = 0;
            //    subMesh.indexCount = 3;
            //    scene.SubMeshes.Add(subMesh);
            //    subMesh.firstIndex = 3;
            //    scene.SubMeshes.Add(subMesh);
            //}
            {
                Mesh mesh = new Mesh(layer);
                mesh.primitiveType = PrimitiveType.LineLoop;
                mesh.vertexCount = 4;

                layer.Meshes.Add(mesh);
            }
        }
        public static void BuildLine(Scene scene, Vector3 a,Vector3 b, Vector3 color)
        {
            Layer layer;
            if (scene.Layers.Count > 0)
                layer = scene.Layers[0];
            else
            {
                layer = new Layer();
                scene.Layers.Add(layer);
            }

            Mesh mesh = new Mesh(layer);
            mesh.primitiveType = PrimitiveType.Lines;
            mesh.vertexOffset = scene.Vertices.Count;
            mesh.firstInstance = (UInt32)scene.InstanceAttributes.Count;

            scene.Vertices.Add(new Vertex(a));
            scene.Vertices.Add(new Vertex(b));

            var instanceAttribute = new InstanceAttribute();
            instanceAttribute.Color = Common.PackUnorm4x8(color.X, color.Y, color.Z, 1f);
            instanceAttribute.primitiveType = (int)PrimitiveType.Lines;
            scene.InstanceAttributes.Add(instanceAttribute);

            mesh.vertexCount = 2;
            layer.Meshes.Add(mesh);
        }
        public static void BuildAxis(Scene scene)
        {
            BuildLine(scene, (0, 0, 0), (1000, 0, 0), (1, 0, 0));
            BuildLine(scene, (0, 0, 0), (0, 1000, 0), (0, 1, 0));
            BuildLine(scene, (0, 0, 0), (0, 0, 1000), (0, 0, 1));
        }

        /// <summary>Wire-sphere compass glyph around the origin (AutoCAD COMPASS).</summary>
        public static void BuildCompass(Scene scene, float radius = 200f, int segments = 32)
        {
            Layer layer;
            if (scene.Layers.Count > 0)
                layer = scene.Layers[0];
            else
            {
                layer = new Layer();
                scene.Layers.Add(layer);
            }

            void AddRing(Func<int, Vector3> pointAt)
            {
                var mesh = new Mesh(layer)
                {
                    primitiveType = PrimitiveType.LineLoop,
                    vertexOffset = scene.Vertices.Count,
                    firstInstance = (uint)scene.InstanceAttributes.Count,
                };
                for (var i = 0; i < segments; i++)
                    scene.Vertices.Add(new Vertex(pointAt(i)));
                mesh.vertexCount = (uint)segments;
                layer.Meshes.Add(mesh);

                scene.InstanceAttributes.Add(new InstanceAttribute
                {
                    Color = Common.PackUnorm4x8(180, 180, 220, 255),
                    primitiveType = (int)PrimitiveType.LineLoop,
                });
            }

            AddRing(i =>
            {
                var a = i * (MathF.PI * 2f / segments);
                return new Vector3(MathF.Cos(a) * radius, MathF.Sin(a) * radius, 0);
            });
            AddRing(i =>
            {
                var a = i * (MathF.PI * 2f / segments);
                return new Vector3(MathF.Cos(a) * radius, 0, MathF.Sin(a) * radius);
            });
            AddRing(i =>
            {
                var a = i * (MathF.PI * 2f / segments);
                return new Vector3(0, MathF.Cos(a) * radius, MathF.Sin(a) * radius);
            });
        }
        public static void BuildLineStrip(Scene scene, Vector3[] points)
        {
            //
            Layer layer;
            if (scene.Layers.Count > 0)
                layer = scene.Layers[0];
            else
            {
                layer = new Layer();
                scene.Layers.Add(layer);
            }

            Mesh mesh = new Mesh(layer);
            mesh.primitiveType = PrimitiveType.LineStrip;
            mesh.vertexOffset = scene.Vertices.Count;
            mesh.firstInstance = (UInt32)scene.InstanceAttributes.Count;

            foreach (var p in points)
            {
                scene.Vertices.Add(new Vertex(p));
            }

            var instanceAttribute = new InstanceAttribute();
            instanceAttribute.Color = Common.PackUnorm4x8(255, 255, 255, 255);
            instanceAttribute.primitiveType = (int)mesh.primitiveType;
            scene.InstanceAttributes.Add(instanceAttribute);

            mesh.vertexCount = (uint)points.Count();
            layer.Meshes.Add(mesh);
        }
        public static void BuildLineStrip(Scene scene, PointF[] points)
        {
            List<Vector3> points2 = [];
            foreach (var p in points)
                points2.Add(new Vector3(p.X, p.Y, 0));
            var arr = points2.ToArray();
            BuildLineStrip(scene, arr);
        }
        public static void BuildTriangles(Scene scene, float[] points)
        {
            Layer layer;
            if (scene.Layers.Count > 0)
                layer = scene.Layers[0];
            else
            {
                layer = new Layer();
                scene.Layers.Add(layer);
            }

            Mesh mesh = new Mesh(layer);
            mesh.primitiveType = PrimitiveType.Triangles;
            //mesh.primitiveType = PrimitiveType.LineStrip;
            mesh.vertexOffset = scene.Vertices.Count;
            mesh.firstInstance = (UInt32)scene.InstanceAttributes.Count;

            for (int i = 0; i < points.Count(); i += 2)
            {
                scene.Vertices.Add(new Vertex(points[i], points[i + 1], 0));
            }

            var instanceAttribute = new InstanceAttribute();
            instanceAttribute.Color = Common.PackUnorm4x8(255, 255, 255, 255);
            instanceAttribute.primitiveType = (int)mesh.primitiveType;
            scene.InstanceAttributes.Add(instanceAttribute);

            mesh.vertexCount = (uint)(scene.Vertices.Count - mesh.vertexOffset);
            layer.Meshes.Add(mesh);
        }
        public static void BuildTriangles(Scene scene, Vector2[] points)
        {
            Layer layer;
            if (scene.Layers.Count > 0)
                layer = scene.Layers[0];
            else
            {
                layer = new Layer();
                scene.Layers.Add(layer);
            }

            Mesh mesh = new Mesh(layer);
            mesh.primitiveType = PrimitiveType.Triangles;
            //mesh.primitiveType = PrimitiveType.LineStrip;
            mesh.vertexOffset = scene.Vertices.Count;
            mesh.firstInstance = (UInt32)scene.InstanceAttributes.Count;

            foreach (var p in points)
                scene.Vertices.Add(new Vertex(p.X, p.Y, 0));

            var instanceAttribute = new InstanceAttribute();
            instanceAttribute.Color = Common.PackUnorm4x8(255, 255, 255, 255);
            instanceAttribute.primitiveType = (int)mesh.primitiveType;
            scene.InstanceAttributes.Add(instanceAttribute);

            mesh.vertexCount = (uint)(scene.Vertices.Count - mesh.vertexOffset);
            layer.Meshes.Add(mesh);
        }
        public static void BuildTriangles(Scene scene, Vector3[] points, uint col)
        {
            if (scene.Layers.Count == 0)
                scene.Layers.Add(new Layer());
            BuildTriangles(scene, scene.Layers[0], points, col);
        }

        public static void BuildTriangles(Scene scene, Layer layer, Vector3[] points, uint col)
        {

            Mesh mesh = new Mesh(layer);
            mesh.primitiveType = PrimitiveType.Triangles;
            //mesh.primitiveType = PrimitiveType.LineStrip;
            mesh.vertexOffset = scene.Vertices.Count;
            mesh.firstInstance = (UInt32)scene.InstanceAttributes.Count;

            foreach (var p in points)
                scene.Vertices.Add(new Vertex(p.X, p.Y, p.Z));

            var instanceAttribute = new InstanceAttribute();
            instanceAttribute.Color = col;
            instanceAttribute.primitiveType = (int)mesh.primitiveType;
            scene.InstanceAttributes.Add(instanceAttribute);

            mesh.vertexCount = (uint)(scene.Vertices.Count - mesh.vertexOffset);
            layer.Meshes.Add(mesh);
        }
    }
}

