// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using OpenTK.Graphics.OpenGL;

namespace CadViewer3D.Render
{
    internal sealed class Buffer : IDisposable
    {
        public int Handle { get; private set; } =0;

        public int Size { get; private set; } = 0;

        private void EnsureCreated()
        {
            if (Handle == 0)
                Handle = GL.GenBuffer();
        }

        public void Dispose()
        {
            if (Handle == 0) return;
            GL.DeleteBuffer(Handle);
            Handle = 0;
            Size = 0;
        }

        public void Bind(int Target)
        {
            EnsureCreated();
            GL.BindBuffer((BufferTarget)Target, Handle);
        }
        public void Bind(int Target, int index)
        {
            EnsureCreated();
            GL.BindBufferBase((BufferRangeTarget)Target, index, Handle);
        }
        public void Bind(int Target, int index, int offset, int size)
        {
            EnsureCreated();
            GL.BindBufferRange((BufferRangeTarget)Target, index, Handle, (IntPtr)offset, (IntPtr)size);
        }

        public void Allocate(int size)
        {
            EnsureCreated();
            Size = size;
            GL.BindBuffer(BufferTarget.ArrayBuffer, Handle);
            GL.BufferData(BufferTarget.ArrayBuffer, Size, 0, BufferUsageHint.StaticDraw);
            GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
        }

        public void Update<T>(List<T> list, int offset = 0) where T : struct
        {
            if (list.Count == 0) return;

            var span = CollectionsMarshal.AsSpan(list);
            var payloadSize = Unsafe.SizeOf<T>() * span.Length;
            var requiredSize = offset + payloadSize;
            EnsureCreated();

            if (requiredSize > Size)
            {
                if (offset > 0)
                {
                    GrowPreservingPrefix(requiredSize, offset);
                    GL.BindBuffer(BufferTarget.ArrayBuffer, Handle);
                    GL.BufferSubData<T>(BufferTarget.ArrayBuffer, offset, payloadSize, ref MemoryMarshal.GetReference(span));
                }
                else
                {
                    Size = requiredSize;
                    GL.BindBuffer(BufferTarget.ArrayBuffer, Handle);
                    GL.BufferData<T>(BufferTarget.ArrayBuffer, Size, ref MemoryMarshal.GetReference(span), BufferUsageHint.StaticDraw);
                }
            }
            else
            {
                GL.BindBuffer(BufferTarget.ArrayBuffer, Handle);
                GL.BufferSubData<T>(BufferTarget.ArrayBuffer, offset, payloadSize, ref MemoryMarshal.GetReference(span));
            }
            GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
        }

        public void Update<T>(T val, int offset = 0) where T : struct
        {
            var payloadSize = Unsafe.SizeOf<T>();
            var requiredSize = offset + payloadSize;
            EnsureCreated();

            if (requiredSize > Size)
            {
                if (offset > 0)
                {
                    GrowPreservingPrefix(requiredSize, offset);
                    GL.BindBuffer(BufferTarget.ArrayBuffer, Handle);
                    GL.BufferSubData<T>(BufferTarget.ArrayBuffer, offset, payloadSize, ref val);
                }
                else
                {
                    Size = requiredSize;
                    GL.BindBuffer(BufferTarget.ArrayBuffer, Handle);
                    GL.BufferData<T>(BufferTarget.ArrayBuffer, Size, ref val, BufferUsageHint.StaticDraw);
                }
            }
            else
            {
                GL.BindBuffer(BufferTarget.ArrayBuffer, Handle);
                GL.BufferSubData<T>(BufferTarget.ArrayBuffer, offset, payloadSize, ref val);
            }
            GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
        }

        private void GrowPreservingPrefix(int newSize, int offset)
        {
            var previousHandle = Handle;
            var previousSize = Size;
            var newHandle = GL.GenBuffer();
            GL.BindBuffer(BufferTarget.CopyWriteBuffer, newHandle);
            GL.BufferData(BufferTarget.CopyWriteBuffer, newSize, IntPtr.Zero, BufferUsageHint.StaticDraw);
            var copyBytes = Math.Min(previousSize, offset);
            if (copyBytes > 0)
            {
                GL.BindBuffer(BufferTarget.CopyReadBuffer, previousHandle);
                GL.CopyBufferSubData(
                    BufferTarget.CopyReadBuffer,
                    BufferTarget.CopyWriteBuffer,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    copyBytes);
                GL.BindBuffer(BufferTarget.CopyReadBuffer, 0);
            }
            GL.BindBuffer(BufferTarget.CopyWriteBuffer, 0);
            GL.DeleteBuffer(previousHandle);
            Handle = newHandle;
            Size = newSize;
        }
    }
}

