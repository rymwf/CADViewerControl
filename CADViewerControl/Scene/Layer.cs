using System.Diagnostics;
using System.Runtime.CompilerServices;
using OpenTK.Graphics.OpenGL;
using MAS.DxfViewer3D.Mathematics;
using GpuBuffer = MAS.DxfViewer3D.Render.Buffer;
using GraphicsPipeline = MAS.DxfViewer3D.Render.GraphicsPipeline;
using PipelineManager = MAS.DxfViewer3D.Render.PipelineManager;

namespace MAS.DxfViewer3D.Scene
{
    internal class Layer : IEquatable<Layer>, IDisposable
    {
        public List<Mesh> Meshes { get; set; } = [];

        private List<DrawArraysIndirectCommand> DrawArraysIndirectCommands = [];
        private List<int> DrawArraysIndirectCommandCount = [];
        private GpuBuffer DrawArraysIndirectCommandsGPUBuffer = new GpuBuffer();
        private GpuBuffer DrawArraysIndirectCommandCountGPUBuffer = new GpuBuffer();

        public List<DrawElementsIndirectCommand> DrawElementsIndirectCommands = [];
        private List<int> DrawElementsIndirectCommandCount = [];
        private GpuBuffer DrawElementsIndirectCommandsGPUBuffer = new GpuBuffer();
        private GpuBuffer DrawElementsIndirectCommandCountGPUBuffer = new GpuBuffer();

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
}

