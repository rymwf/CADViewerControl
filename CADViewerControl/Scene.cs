using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using System.Runtime.CompilerServices;
using System.Windows.Controls;
using System.Diagnostics;
using System.Drawing;

namespace OpenTK.Wpf
{
    struct DrawArraysIndirectCommand
    {
        public UInt32 vertexCount = 0;
        public UInt32 instanceCount = 1;
        public UInt32 firstVertex = 0;
        public UInt32 firstInstance = 0;
        public Int32 meshIndex = 0;
        private Int32 padding0= 0;
        private Int32 padding1= 0;
        private Int32 padding2= 0;
        public DrawArraysIndirectCommand() { }
    };
    struct DrawElementsIndirectCommand
    {
        public UInt32 indexCount = 0;
        public UInt32 instanceCount = 1;
        public UInt32 firstIndex = 0;
        public Int32 vertexOffset = 0;
        public UInt32 firstInstance = 0;
        public Int32 meshIndex = 0;
        private Int32 padding0= 0;
        private Int32 padding1= 0;

        public DrawElementsIndirectCommand() { }
    };

    struct InstanceAttribute
    {
        public uint Color = 0xffffffff;
        public float LineWidth = 1;
        public int primitiveType = (int)PrimitiveType.LineStrip;
        private int padding;
        public InstanceAttribute() { }
    }

    struct Vertex
    {
        public Vector3 Position;
        public Vector3 Normal = new Vector3(0, 0, 1);
        public Vector2 TexCoord;

        public Vertex() { }

        public Vertex(float x, float y, float z)
        {
            Position = new Vector3(x, y, z);
            TexCoord = Vector2.Zero;
        }
        public Vertex(Vector3 p)
        {
            Position = new Vector3(p);
            TexCoord = Vector2.Zero;
        }

        public Vertex(Vector3 p, Vector3 n)
        {
            Position = new Vector3(p);
            Normal = new Vector3(n);
            TexCoord = Vector2.Zero;
        }

        public Vertex(Vector3 p, Vector3 n, Vector2 texCoord)
        {
            Position = new Vector3(p);
            Normal = new Vector3(n);
            TexCoord = new Vector2(texCoord.X, texCoord.Y);
        }
    }

    struct AABB
    {
        public Vector3 Min { get; set; } = new Vector3(float.MaxValue);
        public Vector3 Max { get; set; } = new Vector3(float.MinValue);
        public AABB() { }

        public Vector3 Size()
        {
            return Max - Min;
        }
        public Vector3 Center()
        {
            return (Min + Max) / 2;
        }

        public bool IsValid => Min.X <= Max.X && Min.Y <= Max.Y && Min.Z <= Max.Z;

        public void Merge(AABB other)
        {
            Min = Vector3.ComponentMin(Min, other.Min);
            Max = Vector3.ComponentMax(Max, other.Max);
        }
        public void Merge(Vector3 p)
        {
            Min = Vector3.ComponentMin(Min, p);
            Max = Vector3.ComponentMax(Max, p);
        }
        public void Reset()
        {
            Min = new Vector3(float.MaxValue);
            Max = new Vector3(float.MinValue);
        }
    }

    internal class Mesh
    {
        public int Id = -1;
        public int SceneEntityId = -1;
        public string? EntityHandle;
        public UInt32 vertexCount = 0;
        public UInt32 indexCount = 0;

        public UInt32 firstIndex = 0;
        public Int32 vertexOffset = 0; //first vertex

        public UInt32 firstInstance = 0;
        public UInt32 instanceCount = 1;

        public int TextureIndex = -1;

        public PrimitiveType primitiveType = PrimitiveType.LineStrip;

        public int TextureHandle;

        private LineType _lineType = LineType.ByLayer;

        public AABB AABB = new AABB();

        public LineType LineType
        {
            get
            {
                if (_lineType == LineType.ByLayer)
                    return Layer.LineType;
                else
                    return _lineType;
            }
            set
            {
                _lineType = value;
            }
        }

        public Layer Layer { get; }

        public Mesh(Layer layer)
        {
            this.Layer = layer;
        }
    }

    internal sealed class SceneEntityMapping
    {
        internal SceneEntityMapping(int id, string? handle)
        {
            Id = id;
            Handle = handle;
        }

        internal int Id { get; }
        internal string? Handle { get; }
        internal List<int> MeshIds { get; } = [];
    }
    class MeshComparer : IComparer<Mesh>
    {
        public int Compare(Mesh? x, Mesh? y)
        {
            if (x == null) return -1;
            if (y == null) return 1;

            var ret = x.LineType.CompareTo(y.LineType);
            if (ret == 0)
                ret = x.TextureHandle.CompareTo(y.TextureHandle);
            if (ret == 0)
                ret = x.primitiveType.CompareTo(y.primitiveType);
            if (ret == 0)
                ret = (x.indexCount > 0).CompareTo(y.indexCount > 0);
            return ret;
        }
    }

    internal class Layer : IEquatable<Layer>, IDisposable
    {
        public List<Mesh> Meshes { get; set; } = [];

        private List<DrawArraysIndirectCommand> DrawArraysIndirectCommands = [];
        private List<int> DrawArraysIndirectCommandCount = [];
        private Buffer DrawArraysIndirectCommandsGPUBuffer = new Buffer();
        private Buffer DrawArraysIndirectCommandCountGPUBuffer = new Buffer();

        public List<DrawElementsIndirectCommand> DrawElementsIndirectCommands = [];
        private List<int> DrawElementsIndirectCommandCount = [];
        private Buffer DrawElementsIndirectCommandsGPUBuffer = new Buffer();
        private Buffer DrawElementsIndirectCommandCountGPUBuffer = new Buffer();

        public bool Enable { get; set; } = true;
        public bool Frozen { get; set; } = false;

        //unique
        public string Name { get; } = "DefaultLayer";

        public LineType LineType = LineType.Continuous;

        public AABB AABB = new AABB();

        public Layer() { }

        public Layer(string name)
        {
            Name = name;
        }

        public bool Equals(Layer? other)
        {
            if (other == null) return false;
            return Name.Equals(other.Name);
        }

        //sort meshes by line type and primitive type
        public void Sort()
        {
            if (Meshes.Count == 0) return;

            DrawArraysIndirectCommands.Clear();
            DrawArraysIndirectCommandCount.Clear();

            DrawElementsIndirectCommands.Clear();
            DrawElementsIndirectCommandCount.Clear();

            Meshes.Sort(new MeshComparer());

            int preArrayIndex = 0;
            int preElementIndex = 0;
            var preLineType = Meshes[0].LineType;
            var prePrimitiveType = Meshes[0].primitiveType;
            var preUsesIndices = Meshes[0].indexCount > 0;
            var preTextureHandle = Meshes[0].TextureHandle;
            for (int i = 0; i < Meshes.Count; i++)
            {
                var e = Meshes[i];

                var usesIndices = e.indexCount > 0;
                if (i > 0 && (e.LineType != preLineType || e.primitiveType != prePrimitiveType || usesIndices != preUsesIndices || e.TextureHandle != preTextureHandle))
                {
                    if (preUsesIndices)
                    {
                        DrawElementsIndirectCommandCount.Add(DrawElementsIndirectCommands.Count() - preElementIndex);
                        preElementIndex = DrawElementsIndirectCommands.Count();
                    }
                    else
                    {
                        DrawArraysIndirectCommandCount.Add(DrawArraysIndirectCommands.Count() - preArrayIndex);
                        preArrayIndex = DrawArraysIndirectCommands.Count();
                    }
                    preLineType = e.LineType;
                    prePrimitiveType = e.primitiveType;
                    preUsesIndices = usesIndices;
                    preTextureHandle = e.TextureHandle;
                }

                if (e.indexCount > 0)
                {
                    var cmd = new DrawElementsIndirectCommand();
                    cmd.indexCount = e.indexCount;
                    cmd.firstIndex = e.firstIndex;
                    cmd.vertexOffset = e.vertexOffset;
                    cmd.firstInstance = e.firstInstance;
                    cmd.instanceCount = e.instanceCount;

                    cmd.meshIndex = i;
                    DrawElementsIndirectCommands.Add(cmd);
                }
                else
                {
                    var cmd = new DrawArraysIndirectCommand();
                    cmd.vertexCount = e.vertexCount;
                    cmd.firstVertex = (uint)e.vertexOffset;
                    cmd.firstInstance = e.firstInstance;
                    cmd.instanceCount = e.instanceCount;

                    cmd.meshIndex = i;
                    DrawArraysIndirectCommands.Add(cmd);
                }
            }
            if (preUsesIndices)
            {
                DrawElementsIndirectCommandCount.Add(DrawElementsIndirectCommands.Count - preElementIndex);
            }
            if (DrawElementsIndirectCommands.Count > 0)
            {
                DrawElementsIndirectCommandsGPUBuffer.Update(DrawElementsIndirectCommands);
                DrawElementsIndirectCommandCountGPUBuffer.Update(DrawElementsIndirectCommandCount);
            }
            if (!preUsesIndices)
            {
                DrawArraysIndirectCommandCount.Add(DrawArraysIndirectCommands.Count - preArrayIndex);
            }
            if (DrawArraysIndirectCommands.Count > 0)
            {
                DrawArraysIndirectCommandsGPUBuffer.Update(DrawArraysIndirectCommands);
                DrawArraysIndirectCommandCountGPUBuffer.Update(DrawArraysIndirectCommandCount);
            }
        }

        public void Draw(int[] vbos, int ibo)
        {
            if (!Enable || Frozen || Meshes.Count == 0) return;

            //foreach(var mesh in Meshes)
            //{
            //    GL.MultiDrawArrays(mesh.primitiveType, [mesh.vertexOffset], [(int)mesh.vertexCount], 1);
            //}

            //draw arrays
            GraphicsPipeline pipeline = null;
            var pipeline0 = pipeline;

            GL.BindBuffer(BufferTarget.DrawIndirectBuffer, DrawArraysIndirectCommandsGPUBuffer.Handle);
            GL.BindBuffer(BufferTarget.ParameterBuffer, DrawArraysIndirectCommandCountGPUBuffer.Handle);

            var stride0 = Unsafe.SizeOf<DrawArraysIndirectCommand>();
            for (int i = 0, cmdOffset = 0; i < DrawArraysIndirectCommandCount.Count; ++i)
            {
                var cmd = DrawArraysIndirectCommands[cmdOffset];

                var mesh = Meshes[cmd.meshIndex];

                pipeline0 = PipelineManager.GetPipeline(mesh.LineType, mesh.primitiveType, mesh.TextureHandle != 0);
                GL.ActiveTexture(TextureUnit.Texture0);
                GL.BindTexture(TextureTarget.Texture2D, mesh.TextureHandle);

                if (pipeline == null || pipeline.GetType() != pipeline0.GetType())
                {
                    pipeline = pipeline0;
                    pipeline.Bind(vbos);
                }

                //Debug.WriteLine($"==--=0==  {GL.GetError()}");
                //GL.MultiDrawArraysIndirect(Meshes[cmd.meshIndex].primitiveType, cmdOffset * stride0, DrawArraysIndirectCommandCount[i], stride0);
                GL.MultiDrawArraysIndirectCount(Meshes[cmd.meshIndex].primitiveType, cmdOffset * stride0, i * 4, DrawArraysIndirectCommandCount[i], stride0);
                //Debug.WriteLine($"==--=1==  {GL.GetError()}");

                cmdOffset += DrawArraysIndirectCommandCount[i];
            }

            //draw elements
            pipeline = null;
            GL.BindBuffer(BufferTarget.DrawIndirectBuffer, DrawElementsIndirectCommandsGPUBuffer.Handle);
            GL.BindBuffer(BufferTarget.ParameterBuffer, DrawElementsIndirectCommandCountGPUBuffer.Handle);

            var stride1 = Unsafe.SizeOf<DrawElementsIndirectCommand>();
            for (int i = 0, cmdOffset = 0; i < DrawElementsIndirectCommandCount.Count; ++i)
            {
                var cmd = DrawElementsIndirectCommands[cmdOffset];

                var mesh = Meshes[cmd.meshIndex];
                pipeline0 = PipelineManager.GetPipeline(mesh.LineType, mesh.primitiveType, mesh.TextureHandle != 0);
                GL.ActiveTexture(TextureUnit.Texture0);
                GL.BindTexture(TextureTarget.Texture2D, mesh.TextureHandle);

                if (pipeline == null || pipeline.GetType() != pipeline0.GetType())
                {
                    pipeline = pipeline0;
                    pipeline.Bind(vbos);
                    GL.BindBuffer(BufferTarget.ElementArrayBuffer, ibo);
                }

                GL.MultiDrawElementsIndirectCount(Meshes[cmd.meshIndex].primitiveType, DrawElementsType.UnsignedShort,
                    cmdOffset * stride1, i * 4, DrawElementsIndirectCommandCount[i], stride1);

                cmdOffset += DrawElementsIndirectCommandCount[i];
            }
        }

        public void Dispose()
        {
            DrawArraysIndirectCommandsGPUBuffer.Dispose();
            DrawArraysIndirectCommandCountGPUBuffer.Dispose();
            DrawElementsIndirectCommandsGPUBuffer.Dispose();
            DrawElementsIndirectCommandCountGPUBuffer.Dispose();
        }
    }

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

        private SceneSpatialIndex? spatialIndex;
        private readonly List<ChunkDrawBatch> visibleBatches = [];
        private readonly Dictionary<int, SceneEntityMapping> entityMappings = [];
        private readonly Dictionary<string, int> entityIdsByHandle = new(StringComparer.OrdinalIgnoreCase);
        private int nextMeshId;

        internal IReadOnlyDictionary<int, SceneEntityMapping> EntityMappings => entityMappings;
        internal int LastVisibleChunkCount { get; private set; }
        internal int LastVisibleMeshCount { get; private set; }
        internal int LastVisitedSpatialNodeCount { get; private set; }
        internal int LastSubmittedBatchCount { get; private set; }

        internal int RegisterSceneEntity(string? handle)
        {
            var id = entityMappings.Count;
            entityMappings.Add(id, new SceneEntityMapping(id, string.IsNullOrWhiteSpace(handle) ? null : handle));
            if (!string.IsNullOrWhiteSpace(handle))
                entityIdsByHandle.TryAdd(handle, id);
            return id;
        }

        internal bool TryGetSceneEntityId(string handle, out int id) => entityIdsByHandle.TryGetValue(handle, out id);

        internal void BuildSpatialIndex()
        {
            foreach (var mapping in entityMappings.Values)
                mapping.MeshIds.Clear();

            foreach (var layer in Layers)
            foreach (var mesh in layer.Meshes)
            {
                if (mesh.Id < 0)
                    mesh.Id = nextMeshId++;
                if (mesh.SceneEntityId >= 0 && entityMappings.TryGetValue(mesh.SceneEntityId, out var mapping))
                    mapping.MeshIds.Add(mesh.Id);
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
            foreach (var layer in Layers)
            {
                if (layer.Name == name) return layer;
            }
            return null;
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

        public void UploadToGPU()
        {
            if (spatialIndex == null)
            {
                UpdateAABB();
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

        public void Draw(ViewFrustum frustum)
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
            LastSubmittedBatchCount = visibleBatches.Count;

            int[] vbos = [VBO, VBOInstanceAttributes];
            GraphicsPipeline? boundPipeline = null;
            foreach (var batch in visibleBatches)
            {
                var textureHandle = batch.Key.TextureIndex >= 0 && batch.Key.TextureIndex < ImageTextures.Count
                    ? ImageTextures[batch.Key.TextureIndex].Handle
                    : 0;
                batch.Chunk.Draw(batch, vbos, IBO, textureHandle, ref boundPipeline);
            }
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

    internal sealed class SceneImageTexture : IDisposable
    {
        public int Width { get; }
        public int Height { get; }
        public byte[] Pixels { get; }
        public int Handle { get; private set; }

        public SceneImageTexture(int width, int height, byte[] pixels)
        {
            Width = width;
            Height = height;
            Pixels = pixels;
        }

        public void Upload()
        {
            if (Handle == 0)
                Handle = GL.GenTexture();
            GL.BindTexture(TextureTarget.Texture2D, Handle);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
            GL.PixelStore(PixelStoreParameter.UnpackAlignment, 1);
            GL.TexImage2D(
                TextureTarget.Texture2D,
                0,
                PixelInternalFormat.Rgba8,
                Width,
                Height,
                0,
                PixelFormat.Rgba,
                PixelType.UnsignedByte,
                Pixels);
            GL.BindTexture(TextureTarget.Texture2D, 0);
        }

        public void Dispose()
        {
            if (Handle != 0)
                GL.DeleteTexture(Handle);
            Handle = 0;
        }
    }
}
