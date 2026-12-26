// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;

namespace CadViewer3D.Render
{
    /// <summary>Screen-facing X/Y/Z stroke labels anchored to the projected compass arrow tips.</summary>
    internal sealed class NavigationCompassLabels : IDisposable
    {
        private const int FloatsPerVertex = 6;
        private const int VertexCount = 16;

        private const string VertexShaderSource =
@"#version 450 core
layout(location=0) in vec2 aGlyphPosition;
layout(location=1) in float aAxisIndex;
layout(location=2) in vec3 aColor;

const float labelSizeDip = 9.0;
const float tipGapDip = 4.0;
uniform mat4 uViewProjection;
uniform vec2 uViewportPixels;
uniform vec2 uDpiScale;
uniform float uAxisTipDistance;

layout(location=0) out vec3 vColor;

void main()
{
    int axis = clamp(int(aAxisIndex + 0.5), 0, 2);
    vec3 axisDirection = axis == 0
        ? vec3(1.0, 0.0, 0.0)
        : axis == 1
            ? vec3(0.0, 1.0, 0.0)
            : vec3(0.0, 0.0, 1.0);

    vec4 centerClip = uViewProjection * vec4(0.0, 0.0, 0.0, 1.0);
    vec4 tipClip = uViewProjection * vec4(axisDirection * uAxisTipDistance, 1.0);
    if (centerClip.w <= 0.0001 || tipClip.w <= 0.0001)
    {
        gl_Position = vec4(2.0, 2.0, 2.0, 1.0);
        vColor = aColor;
        return;
    }

    vec2 centerNdc = centerClip.xy / centerClip.w;
    vec2 tipNdc = tipClip.xy / tipClip.w;
    vec2 directionPixels = (tipNdc - centerNdc) * uViewportPixels * 0.5;
    float directionLength = length(directionPixels);
    if (directionLength < 0.001)
    {
        directionPixels = axis == 0
            ? vec2(1.0, 0.0)
            : axis == 1
                ? vec2(0.0, 1.0)
                : vec2(-1.0, 0.0);
    }
    else
    {
        directionPixels /= directionLength;
    }

    vec2 glyphPixels = (aGlyphPosition - vec2(0.5)) * labelSizeDip * uDpiScale;
    vec2 outwardPixels = directionPixels * (tipGapDip + labelSizeDip * 0.65) * uDpiScale;
    vec2 ndcPerPixel = 2.0 / uViewportPixels;
    vec2 labelNdc = tipNdc + (outwardPixels + glyphPixels) * ndcPerPixel;

    gl_Position = vec4(labelNdc, 0.0, 1.0);
    vColor = aColor;
}
";

        private const string FragmentShaderSource =
@"#version 450 core
layout(location=0) in vec3 vColor;
layout(location=0) out vec4 oColor;

void main()
{
    oColor = vec4(vColor, 1.0);
}
";

        private readonly int program;
        private readonly int vertexArray;
        private readonly int vertexBuffer;
        private readonly int viewProjectionLocation;
        private readonly int viewportPixelsLocation;
        private readonly int dpiScaleLocation;
        private readonly int axisTipDistanceLocation;
        private bool disposed;

        internal NavigationCompassLabels()
        {
            program = Pipeline.CreateProgram(
                [ShaderType.VertexShader, ShaderType.FragmentShader],
                [VertexShaderSource, FragmentShaderSource]);
            viewProjectionLocation = GL.GetUniformLocation(program, "uViewProjection");
            viewportPixelsLocation = GL.GetUniformLocation(program, "uViewportPixels");
            dpiScaleLocation = GL.GetUniformLocation(program, "uDpiScale");
            axisTipDistanceLocation = GL.GetUniformLocation(program, "uAxisTipDistance");

            vertexArray = GL.GenVertexArray();
            vertexBuffer = GL.GenBuffer();
            GL.BindVertexArray(vertexArray);
            GL.BindBuffer(BufferTarget.ArrayBuffer, vertexBuffer);
            var vertices = CreateVertices();
            GL.BufferData(
                BufferTarget.ArrayBuffer,
                vertices.Length * sizeof(float),
                vertices,
                BufferUsageHint.StaticDraw);

            var stride = FloatsPerVertex * sizeof(float);
            GL.EnableVertexAttribArray(0);
            GL.VertexAttribPointer(0, 2, VertexAttribPointerType.Float, false, stride, IntPtr.Zero);
            GL.EnableVertexAttribArray(1);
            GL.VertexAttribPointer(1, 1, VertexAttribPointerType.Float, false, stride, 2 * sizeof(float));
            GL.EnableVertexAttribArray(2);
            GL.VertexAttribPointer(2, 3, VertexAttribPointerType.Float, false, stride, 3 * sizeof(float));

            GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
            GL.BindVertexArray(0);
        }

        internal void Draw(
            Matrix4 viewProjection,
            int viewportWidth,
            int viewportHeight,
            float dpiScaleX,
            float dpiScaleY,
            float axisTipDistance)
        {
            if (viewportWidth <= 0 || viewportHeight <= 0 ||
                !float.IsFinite(dpiScaleX) || !float.IsFinite(dpiScaleY) ||
                dpiScaleX <= 0f || dpiScaleY <= 0f ||
                !float.IsFinite(axisTipDistance) || axisTipDistance <= 0f)
            {
                return;
            }

            GL.UseProgram(program);
            GL.BindVertexArray(vertexArray);
            GL.UniformMatrix4(viewProjectionLocation, false, ref viewProjection);
            GL.Uniform2(viewportPixelsLocation, (float)viewportWidth, (float)viewportHeight);
            GL.Uniform2(dpiScaleLocation, dpiScaleX, dpiScaleY);
            GL.Uniform1(axisTipDistanceLocation, axisTipDistance);
            GL.DrawArrays(PrimitiveType.Lines, 0, VertexCount);
            GL.BindVertexArray(0);
            GL.UseProgram(0);
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            GL.DeleteBuffer(vertexBuffer);
            GL.DeleteVertexArray(vertexArray);
            GL.DeleteProgram(program);
        }

        private static float[] CreateVertices()
        {
            var vertices = new float[VertexCount * FloatsPerVertex];
            var cursor = 0;
            AddGlyph(0, 1f, 0f, 0f,
                (0.15f, 0.15f), (0.85f, 0.85f),
                (0.15f, 0.85f), (0.85f, 0.15f));
            AddGlyph(1, 0f, 1f, 0f,
                (0.15f, 0.85f), (0.5f, 0.5f),
                (0.85f, 0.85f), (0.5f, 0.5f),
                (0.5f, 0.5f), (0.5f, 0.15f));
            AddGlyph(2, 0f, 0f, 1f,
                (0.15f, 0.85f), (0.85f, 0.85f),
                (0.85f, 0.85f), (0.15f, 0.15f),
                (0.15f, 0.15f), (0.85f, 0.15f));
            return vertices;

            void AddGlyph(int axis, float red, float green, float blue, params (float X, float Y)[] points)
            {
                foreach (var point in points)
                {
                    vertices[cursor++] = point.X;
                    vertices[cursor++] = point.Y;
                    vertices[cursor++] = axis;
                    vertices[cursor++] = red;
                    vertices[cursor++] = green;
                    vertices[cursor++] = blue;
                }
            }
        }
    }
}
