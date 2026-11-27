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
            GL.BindBuffersBase((BufferRangeTarget)Target, index, 1, [Handle]);
        }
        public void Bind(int Target, int index, int offset, int size)
        {
            EnsureCreated();
            GL.BindBuffersRange((BufferRangeTarget)Target, index, 1, [Handle], [offset], [size]);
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

            var s = offset + Unsafe.SizeOf<T>() * list.Count;
            EnsureCreated();
            GL.BindBuffer(BufferTarget.ArrayBuffer, Handle);

            if (s > Size)
            {
                Size = s;
                List<T> list2;
                if (offset > 0)
                {
                    list2 = new List<T>(offset / Unsafe.SizeOf<T>());
                    list2.AddRange(list);
                }
                else list2 = list;
                var arr = list2.ToArray();
                GL.BufferData<T>(BufferTarget.ArrayBuffer, Size, arr, BufferUsageHint.StaticDraw);
            }
            else
            {
                var arr = list.ToArray();
                GL.BufferSubData<T>(BufferTarget.ArrayBuffer, offset, Unsafe.SizeOf<T>() * list.Count, arr);
            }
            GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
        }
        public void Update<T>(T val, int offset = 0) where T : struct
        {
            EnsureCreated();
            GL.BindBuffer(BufferTarget.ArrayBuffer, Handle);
            var s = offset + Unsafe.SizeOf<T>();
            if (s > Size)
            {
                Size = s;

                List<T> list2;
                if (offset > 0)
                {
                    list2 = new List<T>(offset / Unsafe.SizeOf<T>());
                }
                else
                {
                    list2 = new List<T>();
                    list2.Add(val);
                }
                var arr = list2.ToArray();
                GL.BufferData<T>(BufferTarget.ArrayBuffer, Size, arr, BufferUsageHint.StaticDraw);
            }
            else
            {
                GL.BufferSubData<T>(BufferTarget.ArrayBuffer, offset, Unsafe.SizeOf<T>(), ref val);
            }
            GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
        }
    }
}

