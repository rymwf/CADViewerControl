// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Configuration;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using OpenTK.Graphics.OpenGL;

using CadViewer3D.Mathematics;
using CadViewer3D.Render.VisualStyles;
using CadViewer3D.Scene;

namespace CadViewer3D.Render
{
    struct VertexInputAttributeDescription
    {
        public int location;
        public int binding;
        public int componentCount;
        public VertexAttribPointerType type;
        public bool normalized = false;
        public int stride;
        public int offset = 0;
        public int divisor = 0;

        public VertexInputAttributeDescription() { }
    }

    internal class Pipeline : IDisposable
    {
        protected int Program = 0;

        protected int _id = 0;

        public virtual void Dispose()
        {
            if (Program > 0)
            {
                GL.DeleteProgram(Program);
                Program = 0;
            }
        }

        virtual public void Bind()
        {
            GL.UseProgram(Program);
        }

        public static int CreateShader(ShaderType shaderType, string code)
        {
            int shader = GL.CreateShader(shaderType);
            GL.ShaderSource(shader, code);
            GL.CompileShader(shader);
            GL.GetShader(shader, ShaderParameter.CompileStatus, out int success);
            if (success == 0)
            {
                string log = GL.GetShaderInfoLog(shader);
                Trace.WriteLine($"{shaderType} compile error: {log}");
            }
            return shader;
        }
        public static int CreateProgram(ShaderType[] shaderTypes, string[] codes)
        {
            int ret = GL.CreateProgram();
            List<int> shaders = new List<int>();
            for (int i = 0; i < shaderTypes.Length; ++i)
            {
                int shader = CreateShader(shaderTypes[i], codes[i]);
                GL.AttachShader(ret, shader);
                shaders.Add(shader);
            }
            GL.LinkProgram(ret);

            GL.GetProgram(ret, GetProgramParameterName.LinkStatus, out int success);
            if (success == 0)
            {
                string log = GL.GetProgramInfoLog(ret);
                Trace.WriteLine($"Program link error: {log}");
            }

            foreach (var e in shaders)
            {
                GL.DetachShader(ret, e);
                GL.DeleteShader(e);
            }
            return ret;
        }
    }

    enum PipelineKind
    {
        Continuous,
        Point,
        WideLine,
        SketchyLine,
        Texture,
        Grid3D,
        VertexColor, // legacy, reachable via GetPipeline<T> only
        Phong,       // legacy
    }

    internal sealed class PipelineManager : IDisposable
    {
        private readonly Dictionary<PipelineKind, Pipeline> pipelines = [];
        private static readonly Dictionary<Type, PipelineKind> typeToKind = new()
        {
            [typeof(GraphicsPipelineContinuous)] = PipelineKind.Continuous,
            [typeof(GraphicsPipelinePoint)] = PipelineKind.Point,
            [typeof(GraphicsPipelineWideLine)] = PipelineKind.WideLine,
            [typeof(GraphicsPipelineSketchyLine)] = PipelineKind.SketchyLine,
            [typeof(GraphicsPipelineTexture)] = PipelineKind.Texture,
            [typeof(GraphicsPipelineGrid3D)] = PipelineKind.Grid3D,
            [typeof(GraphicsPipelineVertexColor)] = PipelineKind.VertexColor,
            [typeof(GraphicsPipelinePhong)] = PipelineKind.Phong,
        };

        /// <summary>Active visual-style descriptor applied on the next pipeline bind.</summary>
        public VisualStyleDescriptor? ActiveDescriptor { get; private set; }

        public void ApplyDescriptor(VisualStyleDescriptor descriptor)
        {
            ActiveDescriptor = descriptor;
        }

        /// <summary>
        /// Geometry draw-path selection. CPU tessellation currently owns dashed geometry,
        /// so all LineTypes share Continuous/Texture; future GPU linetypes branch here.
        /// Shown DXF lineweights use <see cref="PipelineKind.WideLine"/> because core-profile
        /// <c>GL.LineWidth</c> is often clamped to 1.
        /// </summary>
        private static PipelineKind SelectMeshPipeline(
            LineType lineType,
            PrimitiveType primitiveType,
            bool textured,
            bool widenLines,
            bool useAutoCadPointStyle,
            bool sketchyLine)
        {
            _ = lineType;
            if (sketchyLine)
                return PipelineKind.SketchyLine;
            if (primitiveType == PrimitiveType.Points && useAutoCadPointStyle)
                return PipelineKind.Point;
            if (textured)
                return PipelineKind.Texture;
            if (widenLines && IsScreenSpaceLine(primitiveType))
                return PipelineKind.WideLine;
            return PipelineKind.Continuous;
        }

        private static bool IsScreenSpaceLine(PrimitiveType primitiveType) =>
            primitiveType is PrimitiveType.Lines or PrimitiveType.LineStrip or PrimitiveType.LineLoop;

        private Pipeline GetOrCreate(PipelineKind kind)
        {
            if (pipelines.TryGetValue(kind, out var existing))
                return existing;

            Pipeline created = kind switch
            {
                PipelineKind.Continuous => new GraphicsPipelineContinuous(),
                PipelineKind.Point => new GraphicsPipelinePoint(),
                PipelineKind.WideLine => new GraphicsPipelineWideLine(),
                PipelineKind.SketchyLine => new GraphicsPipelineSketchyLine(),
                PipelineKind.Texture => new GraphicsPipelineTexture(),
                PipelineKind.Grid3D => new GraphicsPipelineGrid3D(),
                PipelineKind.VertexColor => new GraphicsPipelineVertexColor(),
                PipelineKind.Phong => new GraphicsPipelinePhong(),
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
            };
            pipelines[kind] = created;
            return created;
        }

        public T GetPipeline<T>() where T : Pipeline, new()
        {
            if (!typeToKind.TryGetValue(typeof(T), out var kind))
                throw new InvalidOperationException($"No PipelineKind registered for {typeof(T).Name}.");
            return (T)GetOrCreate(kind);
        }

        public GraphicsPipeline GetPipeline(LineType lineType, PrimitiveType primitiveType)
        {
            return GetPipeline(lineType, primitiveType, false);
        }

        public GraphicsPipeline GetPipeline(
            LineType lineType,
            PrimitiveType primitiveType,
            bool textured,
            bool widenLines = false,
            bool useAutoCadPointStyle = false,
            bool sketchyLine = false)
        {
            var kind = SelectMeshPipeline(lineType, primitiveType, textured, widenLines, useAutoCadPointStyle, sketchyLine);
            return (GraphicsPipeline)GetOrCreate(kind);
        }

        public void Dispose()
        {
            foreach (var pipeline in pipelines.Values)
                pipeline.Dispose();
            pipelines.Clear();
            ActiveDescriptor = null;
        }
    }

    // Values shared with uShadingRole in the fragment shaders.
    internal enum ShadingRole { Default = 0, ModelEdge = 1, NativeStroke = 2, ModelFace = 3 }

    class GraphicsPipeline : Pipeline
    {
        // Shared by the continuous and textured fragment shaders, after applyLighting.
        // The coefficients are fitted in display RGB; see docs/autocad-entity-visual-styles.md.
        protected const string SurfaceColorSource = @"
uniform int uShadingRole;

vec3 conceptualColor(vec3 c, float t)
{
    // Trilinear warm and cool endpoints. Clamp each endpoint before the Gooch blend.
    float rg = c.r * c.g;
    float rb = c.r * c.b;
    float gb = c.g * c.b;
    float rgb = rg * c.b;
    vec3 warm = vec3(0.55)
        + c.r * vec3( 0.55, -0.10, -0.30)
        + c.g * vec3(-0.10,  0.55, -0.35)
        + c.b * vec3(-0.20, -0.15,  0.20)
        + rg  * vec3( 0.15,  0.15,  0.30)
        + rb  * vec3( 0.10,  0.00,  0.30)
        + gb  * vec3( 0.25,  0.20,  0.25)
        + rgb * vec3(-0.05,  0.05, -0.10);
    vec3 cool = vec3(0.20, 0.20, 0.30)
        + c.r * vec3(-0.10, -0.20,  0.40)
        + c.g * vec3(-0.10,  0.00,  0.40)
        + c.b * vec3(-0.10,  0.30, -0.05)
        + rg  * vec3( 0.20,  0.20, -0.35)
        + rb  * vec3( 0.20, -0.15,  0.15)
        + gb  * vec3( 0.10, -0.30,  0.20)
        + rgb * vec3(-0.30,  0.05, -0.35);
    return mix(clamp(cool, 0.0, 1.0), clamp(warm, 0.0, 1.0), clamp(t, 0.0, 1.0));
}

vec3 surfaceColor(vec3 color, vec3 normal, vec3 position)
{
    bool grayFace = uLightingModel == 2 && uColorMode == 1;
    if (uShadingRole == 3 && (grayFace || uLightingModel == 3) && dot(normal, normal) > 1e-8)
    {
        vec3 N = normalize(gl_FrontFacing ? normal : -normal);
        float primary = dot(N, defaultLightDirection(vec3(-7.0, 6.0, 8.0)));
        if (!grayFace)
            return conceptualColor(color, 0.5 * (primary + 1.0));
        // Shades of Gray ignores object RGB but retains a small green bias in both lights.
        float secondary = dot(N, defaultLightDirection(vec3(5.0, -2.0, 2.0)));
        return (max(primary, 0.0) * vec3(147.0, 149.0, 147.0) +
                max(secondary, 0.0) * vec3(89.0, 90.0, 89.0)) / 255.0;
    }
    vec3 lit = uShadingRole == 1 ? color : applyLighting(color, normal, position);
    return uColorMode == 1 ? vec3(dot(lit, vec3(0.299, 0.587, 0.114))) : lit;
}
";

        protected int vao = GL.GenVertexArray();
        protected List<VertexInputAttributeDescription> vertexInputAttributes = [];
        private int _lightingModelLocation = int.MinValue;
        private int _lightingAmbientLocation = int.MinValue;
        private int _lightingDiffusePrimaryLocation = int.MinValue;
        private int _lightingDiffuseSecondaryLocation = int.MinValue;
        private int _specularExponentLocation = int.MinValue;
        private int _specularPrimaryLocation = int.MinValue;
        private int _specularSecondaryLocation = int.MinValue;
        private int _colorModeLocation = int.MinValue;
        private int _faceOpacityLocation = int.MinValue;
        private int _sketchyAmountLocation = int.MinValue;
        private int _materialColorLocation = int.MinValue;
        private int _hasMaterialLocation = int.MinValue;
        private int _twoSidedMaterialLocation = int.MinValue;
        private int _materialSpecularColorLocation = int.MinValue;
        private int _materialGlossLocation = int.MinValue;
        private int _pointModeLocation = int.MinValue;
        private int _pointSizeLocation = int.MinValue;
        private int _hasColorOverrideLocation = int.MinValue;
        private int _colorOverrideLocation = int.MinValue;
        private int _shadingRoleLocation = int.MinValue;

        private bool _hasStyleState;
        private int _lastLighting;
        private float _lastLightingAmbient;
        private float _lastLightingDiffusePrimary;
        private float _lastLightingDiffuseSecondary;
        private float _lastSpecularExponent;
        private float _lastSpecularPrimary;
        private float _lastSpecularSecondary;
        private int _lastColorMode;
        private float _lastFaceOpacity;
        private float _lastSketchyAmount;

        private bool _hasMaterialState;
        private bool _lastHasMaterial;
        private bool _lastTwoSidedMaterial;
        private uint _lastMaterialColor;
        private uint _lastMaterialSpecularColor;
        private float _lastMaterialGloss;

        private bool _hasEdgeStyleState;
        private ShadingRole _lastShadingRole;
        private uint? _lastColorOverride;

        private bool _hasPointStyleState;
        private int _lastPointMode;
        private float _lastPointSize;

        private bool _hasBoundVbos;
        private long _boundVboToken;
        private int _boundVbo0;
        private int _boundVbo1;

        public override void Dispose()
        {
            if (vao > 0)
            {
                GL.DeleteVertexArray(vao);
                vao = 0;
            }
            base.Dispose();
        }

        public override void Bind()
        {
            Bind(null);
        }

        public void Bind(VisualStyleDescriptor? descriptor)
        {
            base.Bind();
            GL.BindVertexArray(vao);
            ApplyStyleUniforms(descriptor);
        }

        public void ApplyStyleUniforms(VisualStyleDescriptor? descriptor)
        {
            if (_lightingModelLocation == int.MinValue)
            {
                _lightingModelLocation = GL.GetUniformLocation(Program, "uLightingModel");
                _lightingAmbientLocation = GL.GetUniformLocation(Program, "uLightingAmbient");
                _lightingDiffusePrimaryLocation = GL.GetUniformLocation(Program, "uLightingDiffusePrimary");
                _lightingDiffuseSecondaryLocation = GL.GetUniformLocation(Program, "uLightingDiffuseSecondary");
                _specularExponentLocation = GL.GetUniformLocation(Program, "uSpecularExponent");
                _specularPrimaryLocation = GL.GetUniformLocation(Program, "uSpecularPrimary");
                _specularSecondaryLocation = GL.GetUniformLocation(Program, "uSpecularSecondary");
                _colorModeLocation = GL.GetUniformLocation(Program, "uColorMode");
                _faceOpacityLocation = GL.GetUniformLocation(Program, "uFaceOpacity");
                _sketchyAmountLocation = GL.GetUniformLocation(Program, "uSketchyAmount");
            }

            var lighting = descriptor != null ? (int)descriptor.LightingModel : (int)LightingModel.Flat;
            var colorMode = descriptor != null ? (int)descriptor.ColorMode : (int)ColorMode.Object;
            var opacity = descriptor?.FaceOpacity ?? 1f;
            var sketchy = descriptor is { SketchyEnabled: true } ? descriptor.SketchyAmount : 0f;
            var lightingAmbient = descriptor?.LightingAmbient ?? 0.35f;
            var lightingDiffusePrimary = descriptor?.LightingDiffusePrimary ?? 0.65f;
            var lightingDiffuseSecondary = descriptor?.LightingDiffuseSecondary ?? 0f;
            var specularExponent = descriptor?.SpecularExponent ?? 24f;
            var specularPrimary = descriptor?.SpecularPrimary ?? 0f;
            var specularSecondary = descriptor?.SpecularSecondary ?? 0f;

            if (_hasStyleState &&
                _lastLighting == lighting &&
                _lastLightingAmbient == lightingAmbient &&
                _lastLightingDiffusePrimary == lightingDiffusePrimary &&
                _lastLightingDiffuseSecondary == lightingDiffuseSecondary &&
                _lastSpecularExponent == specularExponent &&
                _lastSpecularPrimary == specularPrimary &&
                _lastSpecularSecondary == specularSecondary &&
                _lastColorMode == colorMode &&
                _lastFaceOpacity == opacity &&
                _lastSketchyAmount == sketchy)
                return;

            if (_lightingModelLocation >= 0)
                GL.Uniform1(_lightingModelLocation, lighting);
            if (_lightingAmbientLocation >= 0)
                GL.Uniform1(_lightingAmbientLocation, lightingAmbient);
            if (_lightingDiffusePrimaryLocation >= 0)
                GL.Uniform1(_lightingDiffusePrimaryLocation, lightingDiffusePrimary);
            if (_lightingDiffuseSecondaryLocation >= 0)
                GL.Uniform1(_lightingDiffuseSecondaryLocation, lightingDiffuseSecondary);
            if (_specularExponentLocation >= 0)
                GL.Uniform1(_specularExponentLocation, specularExponent);
            if (_specularPrimaryLocation >= 0)
                GL.Uniform1(_specularPrimaryLocation, specularPrimary);
            if (_specularSecondaryLocation >= 0)
                GL.Uniform1(_specularSecondaryLocation, specularSecondary);
            if (_colorModeLocation >= 0)
                GL.Uniform1(_colorModeLocation, colorMode);
            if (_faceOpacityLocation >= 0)
                GL.Uniform1(_faceOpacityLocation, opacity);
            if (_sketchyAmountLocation >= 0)
                GL.Uniform1(_sketchyAmountLocation, sketchy);

            _hasStyleState = true;
            _lastLighting = lighting;
            _lastLightingAmbient = lightingAmbient;
            _lastLightingDiffusePrimary = lightingDiffusePrimary;
            _lastLightingDiffuseSecondary = lightingDiffuseSecondary;
            _lastSpecularExponent = specularExponent;
            _lastSpecularPrimary = specularPrimary;
            _lastSpecularSecondary = specularSecondary;
            _lastColorMode = colorMode;
            _lastFaceOpacity = opacity;
            _lastSketchyAmount = sketchy;
        }

        public void ApplyMaterial(bool hasMaterial, uint materialColor, uint materialSpecularColor = 0, float materialGloss = 0.5f,
            bool twoSided = false)
        {
            if (_materialColorLocation == int.MinValue)
            {
                _materialColorLocation = GL.GetUniformLocation(Program, "uMaterialColor");
                _hasMaterialLocation = GL.GetUniformLocation(Program, "uHasMaterial");
                _twoSidedMaterialLocation = GL.GetUniformLocation(Program, "uTwoSidedMaterial");
                _materialSpecularColorLocation = GL.GetUniformLocation(Program, "uMaterialSpecularColor");
                _materialGlossLocation = GL.GetUniformLocation(Program, "uMaterialGloss");
            }

            if (_hasMaterialState &&
                _lastHasMaterial == hasMaterial &&
                _lastTwoSidedMaterial == twoSided &&
                _lastMaterialColor == materialColor &&
                _lastMaterialSpecularColor == materialSpecularColor &&
                _lastMaterialGloss == materialGloss)
                return;

            if (_materialColorLocation >= 0)
                GL.Uniform1(_materialColorLocation, materialColor);
            if (_hasMaterialLocation >= 0)
                GL.Uniform1(_hasMaterialLocation, hasMaterial ? 1 : 0);
            if (_twoSidedMaterialLocation >= 0 && (!_hasMaterialState || _lastTwoSidedMaterial != twoSided))
                GL.Uniform1(_twoSidedMaterialLocation, twoSided ? 1 : 0);
            if (_materialSpecularColorLocation >= 0)
                GL.Uniform1(_materialSpecularColorLocation, materialSpecularColor);
            if (_materialGlossLocation >= 0)
                GL.Uniform1(_materialGlossLocation, materialGloss);

            _hasMaterialState = true;
            _lastHasMaterial = hasMaterial;
            _lastTwoSidedMaterial = twoSided;
            _lastMaterialColor = materialColor;
            _lastMaterialSpecularColor = materialSpecularColor;
            _lastMaterialGloss = materialGloss;
        }

        /// <summary>
        /// Selects a clean single-pixel stroke for Sketchy silhouette edges, which
        /// AutoCAD draws without jitter or multiple pencil passes.
        /// </summary>
        public virtual void ApplySketchyStyle(bool smoothSilhouette) { }

        /// <summary>
        /// Selects the batch's shading path and optional packed edge color in one cached update.
        /// </summary>
        public void ApplyEdgeStyle(ShadingRole role, uint? color)
        {
            if (_hasColorOverrideLocation == int.MinValue)
            {
                _hasColorOverrideLocation = GL.GetUniformLocation(Program, "uHasColorOverride");
                _colorOverrideLocation = GL.GetUniformLocation(Program, "uColorOverride");
                _shadingRoleLocation = GL.GetUniformLocation(Program, "uShadingRole");
            }

            if (_hasEdgeStyleState &&
                _lastShadingRole == role &&
                _lastColorOverride == color)
                return;

            if (_shadingRoleLocation >= 0 && (!_hasEdgeStyleState || _lastShadingRole != role))
                GL.Uniform1(_shadingRoleLocation, (int)role);
            if (_hasColorOverrideLocation >= 0 && (!_hasEdgeStyleState || _lastColorOverride.HasValue != color.HasValue))
                GL.Uniform1(_hasColorOverrideLocation, color.HasValue ? 1 : 0);
            if (_colorOverrideLocation >= 0 && color.HasValue && _lastColorOverride != color)
                GL.Uniform1(_colorOverrideLocation, color.Value);

            _hasEdgeStyleState = true;
            _lastShadingRole = role;
            _lastColorOverride = color;
        }

        /// <summary>Updates the AutoCAD point marker settings for the currently bound program.</summary>
        public void ApplyPointStyle(int mode, float size)
        {
            if (_pointModeLocation == int.MinValue)
            {
                _pointModeLocation = GL.GetUniformLocation(Program, "uPointMode");
                _pointSizeLocation = GL.GetUniformLocation(Program, "uPointSize");
            }

            if (_hasPointStyleState && _lastPointMode == mode && _lastPointSize == size)
                return;

            if (_pointModeLocation >= 0)
                GL.Uniform1(_pointModeLocation, mode);
            if (_pointSizeLocation >= 0)
                GL.Uniform1(_pointSizeLocation, size);

            _hasPointStyleState = true;
            _lastPointMode = mode;
            _lastPointSize = size;
        }

        public void Bind(int[] vbos, VisualStyleDescriptor? descriptor, long vboBindingToken = 0)
        {
            base.Bind();
            GL.BindVertexArray(vao);
            var vbo0 = vbos.Length > 0 ? vbos[0] : 0;
            var vbo1 = vbos.Length > 1 ? vbos[1] : 0;
            var canSkipAttribs = _hasBoundVbos &&
                                 vboBindingToken != 0 &&
                                 _boundVboToken == vboBindingToken &&
                                 _boundVbo0 == vbo0 &&
                                 _boundVbo1 == vbo1;
            if (!canSkipAttribs)
            {
                for (int i = 0; i < vertexInputAttributes.Count; i++)
                {
                    var e = vertexInputAttributes[i];
                    if (vbos.Length <= e.binding) continue;

                    if (vbos[e.binding] == 0)
                    {
                        GL.DisableVertexAttribArray(i);
                        continue;
                    }
                    GL.BindBuffer(BufferTarget.ArrayBuffer, vbos[e.binding]);
                    GL.EnableVertexAttribArray(i);

                    if (e.type == VertexAttribPointerType.Float)
                        GL.VertexAttribPointer(e.location, e.componentCount, e.type, e.normalized, e.stride, e.offset);
                    else
                        GL.VertexAttribIPointer(e.location, e.componentCount, (VertexAttribIntegerType)e.type, e.stride, e.offset);

                    GL.VertexBindingDivisor(e.location, e.divisor);
                }

                _hasBoundVbos = true;
                _boundVboToken = vboBindingToken;
                _boundVbo0 = vbo0;
                _boundVbo1 = vbo1;
            }

            ApplyStyleUniforms(descriptor);
        }
    }

    class GraphicsPipelineContinuous : GraphicsPipeline
    {
        private static readonly string VertexShaderSource =
@"#version 450 core

layout(location=0) in vec3 vPosition;
layout(location=1) in vec3 vNormal;
layout(location=3) in uvec4 vInstanceAttribute;

layout(location=0) out vec4 vsColor;
layout(location=1) out vec3 vsNormal;
layout(location=2) out vec3 vsPosition;

layout(std140, binding=0) uniform UBOCamera
{
    mat4 viewProj;
    mat4 viewProjInv;
    vec3 eyePos;
    float viewportWidth;
    float zNear;
    float zFar;
    int isOrtho;
    float orthoScale;
    float viewportHeight;
    float cameraPad0;
    float cameraPad1;
    float cameraPad2;
    vec4 cameraRight;
    vec4 cameraUp;
    vec4 cameraBack;
};

void main()
{
    gl_Position = viewProj*vec4(vPosition, 1);
    vsColor= unpackUnorm4x8(vInstanceAttribute.x);
    vsNormal = vNormal;
    vsPosition = vPosition;
}
";

        private static readonly string FragmentShaderSource =
@"#version 450 core

layout(location=0) out vec4 oColor;

layout(location=0) in vec4 vsColor;
layout(location=1) in vec3 vsNormal;
layout(location=2) in vec3 vsPosition;

struct GpuLight
{
    vec4 positionType;
    vec4 directionIntensity;
    vec4 colorAttenuation;
    vec4 parameters;
};

layout(std430, binding=1) readonly buffer UBOLighting
{
    vec4 ambientColorIntensity;
    vec4 lightingMetadata;
    GpuLight lights[];
} lighting;

layout(std140, binding=0) uniform UBOCamera
{
    mat4 viewProj;
    mat4 viewProjInv;
    vec3 eyePos;
    float viewportWidth;
    float zNear;
    float zFar;
    int isOrtho;
    float orthoScale;
    float viewportHeight;
    float cameraPad0;
    float cameraPad1;
    float cameraPad2;
    vec4 cameraRight;
    vec4 cameraUp;
    vec4 cameraBack;
};

uniform int uLightingModel;
uniform float uLightingAmbient;
uniform float uLightingDiffusePrimary;
uniform float uLightingDiffuseSecondary;
uniform float uSpecularExponent;
uniform float uSpecularPrimary;
uniform float uSpecularSecondary;
uniform int uColorMode;
uniform float uFaceOpacity;
uniform uint uMaterialColor;
uniform int uHasMaterial;
uniform bool uTwoSidedMaterial;
uniform uint uMaterialSpecularColor;
uniform float uMaterialGloss;
uniform int uHasColorOverride;
uniform uint uColorOverride;

vec3 safeNormalize(vec3 v, vec3 fallback)
{
    float len = length(v);
    return len > 1e-5 ? (v / len) : fallback;
}

vec3 applyMaterialLighting(vec3 color, vec3 normal, vec3 position)
{
    float nLen = length(normal);
    if (nLen <= 1e-4)
        return color;

    vec3 N = normal / nLen;
    vec3 V = isOrtho != 0
        ? safeNormalize(cameraBack.xyz, vec3(0.0, 0.0, 1.0))
        : safeNormalize(eyePos - position, vec3(0.0, 0.0, 1.0));
    vec3 specularColor = unpackUnorm4x8(uMaterialSpecularColor).rgb;
    float specularExponent = mix(4.0, 128.0, clamp(uMaterialGloss, 0.0, 1.0));
    vec3 result = color * lighting.ambientColorIntensity.rgb * lighting.ambientColorIntensity.a;
    int lightCount = int(lighting.lightingMetadata.x);
    float unitScale = lighting.lightingMetadata.z == 1.0 ? 10.7639104 : 1.0;

    for (int index = 0; index < lightCount; ++index)
    {
        GpuLight light = lighting.lights[index];
        int type = int(light.positionType.w);
        vec3 L;
        float attenuation = 1.0;
        float intensity = light.directionIntensity.w;

        if (type == 0)
        {
            float lLen = length(light.positionType.xyz);
            if (lLen <= 1e-5)
                continue;
            L = light.positionType.xyz / lLen;
        }
        else if (type == 1)
        {
            float lLen = length(light.directionIntensity.xyz);
            if (lLen <= 1e-5)
                continue;
            L = -light.directionIntensity.xyz / lLen;
            intensity *= unitScale;
        }
        else
        {
            vec3 delta = light.positionType.xyz - position;
            float distanceToLight = length(delta);
            if (distanceToLight <= 1e-5)
                continue;
            L = delta / distanceToLight;
            intensity *= unitScale;

            int attenuationType = int(mod(light.colorAttenuation.w, 4.0));
            bool useLimits = light.colorAttenuation.w >= 4.0;
            float attenuationDistance = distanceToLight;
            if (useLimits)
            {
                float startLimit = max(0.0, light.parameters.z);
                float endLimit = max(startLimit, light.parameters.w);
                if (distanceToLight > endLimit)
                    continue;
                attenuationDistance = max(distanceToLight, startLimit);
            }
            if (attenuationType == 1)
                attenuation = 1.0 / max(attenuationDistance, 1.0);
            else if (attenuationType == 2)
                attenuation = 1.0 / max(attenuationDistance * attenuationDistance, 1.0);

            if (type == 3)
            {
                vec3 fromLight = -L;
                float spotDirLen = length(light.directionIntensity.xyz);
                if (spotDirLen <= 1e-5)
                    continue;
                float coneCosine = dot(fromLight, light.directionIntensity.xyz / spotDirLen);
                float outerCosine = min(light.parameters.y, light.parameters.x);
                float innerCosine = max(light.parameters.y, light.parameters.x);
                if (coneCosine <= outerCosine)
                    continue;
                attenuation *= innerCosine > outerCosine
                    ? smoothstep(outerCosine, innerCosine, coneCosine)
                    : 1.0;
            }
        }

        float ndotl = max(dot(N, L), 0.0);
        vec3 lightColor = light.colorAttenuation.rgb;
        float contribution = attenuation * max(intensity, 0.0);
        result += color * lightColor * contribution * ndotl;
        if (ndotl > 0.0 && dot(specularColor, specularColor) > 1e-6)
        {
            vec3 halfSum = L + V;
            float hLen = length(halfSum);
            if (hLen > 1e-5)
            {
                vec3 H = halfSum / hLen;
                float specular = pow(max(dot(N, H), 0.0), specularExponent);
                result += specularColor * lightColor * contribution * specular;
            }
        }
    }

    return result;
}

const vec3 DefaultViewLight1 = vec3(-0.573462, 0.491539, 0.655386);
const vec3 DefaultViewLight2 = vec3(0.870388, -0.348155, 0.348155);

vec3 defaultLightDirection(vec3 viewDirection)
{
    return safeNormalize(
        cameraRight.xyz * viewDirection.x +
        cameraUp.xyz * viewDirection.y +
        cameraBack.xyz * viewDirection.z,
        vec3(0.0, 0.0, 1.0));
}

vec3 applyLighting(vec3 color, vec3 normal, vec3 position)
{
    float nLen = length(normal);
    if (nLen <= 1e-4)
        return color;
    vec3 N = normal / nLen;
    if ((uLightingModel != 4 || uTwoSidedMaterial) && !gl_FrontFacing)
        N = -N;
    vec3 L1 = defaultLightDirection(DefaultViewLight1);
    vec3 L2 = defaultLightDirection(DefaultViewLight2);
    float nl1 = max(dot(N, L1), 0.0);
    float nl2 = max(dot(N, L2), 0.0);
    if (uLightingModel == 4) // Material
        return applyMaterialLighting(color, N, position);
    if (uLightingModel == 2) // Phong/Lambert default lighting
    {
        vec3 lit = color * (uLightingAmbient + uLightingDiffusePrimary * nl1 + uLightingDiffuseSecondary * nl2);
        if (uSpecularPrimary > 0.0 || uSpecularSecondary > 0.0)
        {
            vec3 V = isOrtho != 0
                ? safeNormalize(cameraBack.xyz, vec3(0.0, 0.0, 1.0))
                : safeNormalize(eyePos - position, vec3(0.0, 0.0, 1.0));
            float specular = 0.0;
            if (nl1 > 0.0)
            {
                vec3 h1Sum = L1 + V;
                float h1Len = length(h1Sum);
                if (h1Len > 1e-5)
                    specular += pow(max(dot(N, h1Sum / h1Len), 0.0), uSpecularExponent) * uSpecularPrimary;
            }
            if (nl2 > 0.0)
            {
                vec3 h2Sum = L2 + V;
                float h2Len = length(h2Sum);
                if (h2Len > 1e-5)
                    specular += pow(max(dot(N, h2Sum / h2Len), 0.0), uSpecularExponent) * uSpecularSecondary;
            }
            lit += vec3(specular);
        }
        return lit;
    }
    if (uLightingModel == 3) // Conceptual (Gooch)
    {
        float d = dot(N, L1);
        float t = clamp(d * 0.5 + 0.5, 0.0, 1.0);
        vec3 warmTone = vec3(0.900, 0.900, 0.211);
        vec3 coolTone = vec3(0.082, 0.081, 0.733);
        return color * 0.102 + mix(coolTone, warmTone, t);
    }
    return color; // Off / Flat
}
" + SurfaceColorSource + @"
void main()
{
    // DXF/ACI colors are display-space; GLWpfControl's DXGI target is not sRGB-capable,
    // so write them directly (FramebufferSrgb would be a no-op here).
    vec4 baseColor = uHasMaterial != 0 ? unpackUnorm4x8(uMaterialColor) : vsColor;
    if (uHasColorOverride != 0)
    {
        vec4 overrideColor = unpackUnorm4x8(uColorOverride);
        vec3 overrideRgb = overrideColor.rgb;
        if (uColorMode == 1)
            overrideRgb = vec3(dot(overrideRgb, vec3(0.299, 0.587, 0.114)));
        oColor = vec4(overrideRgb, overrideColor.a);
        return;
    }
    if (uShadingRole == 2) // Native strokes retain source alpha, including in X-Ray.
    {
        oColor = baseColor;
        return;
    }
    vec3 color = surfaceColor(baseColor.rgb, vsNormal, vsPosition);
    oColor = vec4(color, baseColor.a * uFaceOpacity);
}
";

        public GraphicsPipelineContinuous()
        {
            ShaderType[] shaderTypes = new ShaderType[] { ShaderType.VertexShader, ShaderType.FragmentShader };
            string[] shaderCodes = new string[] { VertexShaderSource, FragmentShaderSource };
            Program = CreateProgram(shaderTypes, shaderCodes);

            var vi = new VertexInputAttributeDescription();
            vi.location = 0;
            vi.componentCount = 3;
            vi.type = VertexAttribPointerType.Float;
            vi.normalized = false;
            vi.stride = sizeof(float) * 8;
            vi.offset = 0;
            vertexInputAttributes.Add(vi);

            vi.location = 1;
            vi.offset = sizeof(float) * 3;
            vertexInputAttributes.Add(vi);

            vi.location = 2;
            vi.binding = 0;
            vi.componentCount = 2;
            vi.type = VertexAttribPointerType.Float;
            vi.stride = sizeof(float) * 8;
            vi.offset = sizeof(float) * 6;
            vertexInputAttributes.Add(vi);

            vi.location = 3;
            vi.binding = 1;
            vi.componentCount = 4;
            vi.type = VertexAttribPointerType.UnsignedInt;
            vi.stride = Unsafe.SizeOf<InstanceAttribute>();
            vi.offset = 0;
            vi.divisor = 1;
            vertexInputAttributes.Add(vi);

        }
    }

    /// <summary>
    /// Renders DXF POINT entities using the drawing-wide AutoCAD PDMODE/PDSIZE settings.
    /// The marker is expanded in screen space so its size follows the viewport like AutoCAD.
    /// </summary>
    class GraphicsPipelinePoint : GraphicsPipeline
    {
        private const string CameraBlock =
@"layout(std140, binding=0) uniform UBOCamera
{
    mat4 viewProj;
    mat4 viewProjInv;
    vec3 eyePos;
    float viewportWidth;
    float zNear;
    float zFar;
    int isOrtho;
    float orthoScale;
    float viewportHeight;
    float cameraPad0;
    float cameraPad1;
    float cameraPad2;
    vec4 cameraRight;
    vec4 cameraUp;
    vec4 cameraBack;
};
";

        private static readonly string VertexShaderSource =
@"#version 450 core

layout(location=0) in vec3 vPosition;
layout(location=1) in vec3 vNormal;
layout(location=3) in uvec4 vInstanceAttribute;

layout(location=0) out vec4 vsColor;
layout(location=1) out vec3 vsNormal;
" + CameraBlock +
@"
void main()
{
    gl_Position = viewProj * vec4(vPosition, 1.0);
    vsColor = unpackUnorm4x8(vInstanceAttribute.x);
    vsNormal = vNormal;
}
";

        private static readonly string GeometryShaderSource =
@"#version 450 core

layout(points) in;
layout(triangle_strip, max_vertices = 128) out;

layout(location=0) in vec4 vsColor[];
layout(location=1) in vec3 vsNormal[];

layout(location=0) out vec4 gsColor;
layout(location=1) out vec3 gsNormal;
" + CameraBlock +
@"
uniform int uPointMode;
uniform float uPointSize;

const float Pi = 3.14159265359;

vec3 Unproject(vec3 ndc)
{
    vec4 world = viewProjInv * vec4(ndc, 1.0);
    return world.xyz / world.w;
}

void EmitMarkerVertex(vec4 centerClip, vec2 offsetPixels)
{
    vec2 viewport = max(vec2(viewportWidth, viewportHeight), vec2(1.0));
    vec2 centerNdc = centerClip.xy / centerClip.w;
    vec2 ndc = centerNdc + offsetPixels * (2.0 / viewport);
    gl_Position = vec4(ndc * centerClip.w, centerClip.z, centerClip.w);
    gsColor = vsColor[0];
    gsNormal = vsNormal[0];
    EmitVertex();
}

float FigureRadiusPixels(vec4 centerClip)
{
    float figureHeight;
    if (abs(uPointSize) <= 1e-6)
    {
        // AutoCAD's zero size is a viewport-relative five percent marker.
        figureHeight = viewportHeight * 0.05;
    }
    else if (uPointSize < 0.0)
    {
        figureHeight = viewportHeight * abs(uPointSize) / 100.0;
    }
    else
    {
        vec3 centerNdc = vec3(centerClip.xy / centerClip.w, centerClip.z / centerClip.w);
        vec3 centerWorld = Unproject(centerNdc);
        vec3 onePixelWorld = Unproject(centerNdc + vec3(0.0, 2.0 / max(viewportHeight, 1.0), 0.0));
        float worldPerPixel = length(onePixelWorld - centerWorld);
        figureHeight = worldPerPixel > 1e-6 ? uPointSize / worldPerPixel : 1.0;
    }
    return max(0.75, figureHeight * 0.5);
}

void EmitSegment(vec4 centerClip, vec2 start, vec2 end, float width)
{
    vec2 delta = end - start;
    float lengthPixels = length(delta);
    if (lengthPixels <= 1e-4)
        return;

    vec2 side = vec2(-delta.y, delta.x) / lengthPixels * max(width, 1.0) * 0.5;
    EmitMarkerVertex(centerClip, start + side);
    EmitMarkerVertex(centerClip, start - side);
    EmitMarkerVertex(centerClip, end + side);
    EmitMarkerVertex(centerClip, end - side);
    EndPrimitive();
}

void EmitQuad(vec4 centerClip, vec2 center, float radius)
{
    EmitMarkerVertex(centerClip, center + vec2(-radius, -radius));
    EmitMarkerVertex(centerClip, center + vec2(radius, -radius));
    EmitMarkerVertex(centerClip, center + vec2(-radius, radius));
    EmitMarkerVertex(centerClip, center + vec2(radius, radius));
    EndPrimitive();
}

void EmitCircle(vec4 centerClip, float radius, float width)
{
    const int segments = 32;
    float innerRadius = max(radius - width * 0.5, 0.25);
    float outerRadius = radius + width * 0.5;
    for (int i = 0; i <= segments; ++i)
    {
        float angle = float(i) * 2.0 * Pi / float(segments);
        vec2 direction = vec2(cos(angle), sin(angle));
        EmitMarkerVertex(centerClip, direction * outerRadius);
        EmitMarkerVertex(centerClip, direction * innerRadius);
    }
    EndPrimitive();
}

vec2 SquareCorner(int index, float radius)
{
    if (index == 0) return vec2(-radius, -radius);
    if (index == 1) return vec2(radius, -radius);
    if (index == 2) return vec2(radius, radius);
    return vec2(-radius, radius);
}

void EmitSquare(vec4 centerClip, float radius, float width)
{
    float innerRadius = max(radius - width, 0.25);
    for (int i = 0; i <= 4; ++i)
    {
        vec2 outer = SquareCorner(i % 4, radius);
        vec2 inner = SquareCorner(i % 4, innerRadius);
        EmitMarkerVertex(centerClip, outer);
        EmitMarkerVertex(centerClip, inner);
    }
    EndPrimitive();
}

void main()
{
    vec4 centerClip = gl_in[0].gl_Position;
    if (centerClip.w <= 1e-4)
        return;

    int baseMode = uPointMode & 31;
    if (baseMode > 4)
        baseMode = 0;

    float radius = FigureRadiusPixels(centerClip);
    float stroke = max(1.0, min(2.0, radius * 0.08));
    // Preserve the project's selected proportional frame size: the circle
    // diameter and square side are half the full base-marker span.
    float frameRadius = radius * 0.5;
    if ((uPointMode & 32) != 0)
        EmitCircle(centerClip, frameRadius, stroke);
    if ((uPointMode & 64) != 0)
        EmitSquare(centerClip, frameRadius, stroke);

    if (baseMode == 0)
        EmitQuad(centerClip, vec2(0.0), 1.0);
    else if (baseMode == 2)
    {
        EmitSegment(centerClip, vec2(-radius, 0.0), vec2(radius, 0.0), stroke);
        EmitSegment(centerClip, vec2(0.0, -radius), vec2(0.0, radius), stroke);
    }
    else if (baseMode == 3)
    {
        // Choose each axis projection as r / sqrt(2), so each diagonal's
        // Euclidean length is sqrt((2d)^2 + (2d)^2) = 2r.
        float diagonalRadius = radius * 0.70710678118;
        EmitSegment(centerClip, vec2(-diagonalRadius, -diagonalRadius), vec2(diagonalRadius, diagonalRadius), stroke);
        EmitSegment(centerClip, vec2(-diagonalRadius, diagonalRadius), vec2(diagonalRadius, -diagonalRadius), stroke);
    }
    else if (baseMode == 4)
        EmitSegment(centerClip, vec2(0.0), vec2(0.0, radius), stroke);
}
";

        private static readonly string FragmentShaderSource =
@"#version 450 core

layout(location=0) out vec4 oColor;
layout(location=0) in vec4 gsColor;
layout(location=1) in vec3 gsNormal;

uniform int uColorMode;
uniform float uFaceOpacity;
uniform int uHasColorOverride;
uniform uint uColorOverride;

void main()
{
    // POINT markers are annotation geometry; keep their object/override color unlit.
    vec4 baseColor = uHasColorOverride != 0 ? unpackUnorm4x8(uColorOverride) : gsColor;
    vec3 color = baseColor.rgb;
    if (uColorMode == 1)
    {
        float g = dot(color, vec3(0.299, 0.587, 0.114));
        color = vec3(g);
    }
    oColor = vec4(color, baseColor.a * (uHasColorOverride != 0 ? 1.0 : uFaceOpacity));
}
";

        public GraphicsPipelinePoint()
        {
            Program = CreateProgram(
                [ShaderType.VertexShader, ShaderType.GeometryShader, ShaderType.FragmentShader],
                [VertexShaderSource, GeometryShaderSource, FragmentShaderSource]);

            var vi = new VertexInputAttributeDescription
            {
                location = 0,
                componentCount = 3,
                type = VertexAttribPointerType.Float,
                normalized = false,
                stride = sizeof(float) * 8,
                offset = 0
            };
            vertexInputAttributes.Add(vi);

            vi.location = 1;
            vi.offset = sizeof(float) * 3;
            vertexInputAttributes.Add(vi);

            vi.location = 2;
            vi.binding = 0;
            vi.componentCount = 2;
            vi.type = VertexAttribPointerType.Float;
            vi.stride = sizeof(float) * 8;
            vi.offset = sizeof(float) * 6;
            vertexInputAttributes.Add(vi);

            vi.location = 3;
            vi.binding = 1;
            vi.componentCount = 4;
            vi.type = VertexAttribPointerType.UnsignedInt;
            vi.stride = Unsafe.SizeOf<InstanceAttribute>();
            vi.offset = 0;
            vi.divisor = 1;
            vertexInputAttributes.Add(vi);

        }
    }

    class GraphicsPipelineTexture : GraphicsPipeline
    {
        private static readonly string VertexShaderSource =
@"#version 450 core

layout(location=0) in vec3 vPosition;
layout(location=1) in vec3 vNormal;
layout(location=2) in vec2 vTexCoord;
layout(location=3) in uvec4 vInstanceAttribute;

layout(location=0) out vec4 vsColor;
layout(location=1) out vec2 vsTexCoord;
layout(location=2) out vec3 vsNormal;
layout(location=3) out vec3 vsPosition;

layout(std140, binding=0) uniform UBOCamera
{
    mat4 viewProj;
    mat4 viewProjInv;
    vec3 eyePos;
    float viewportWidth;
    float zNear;
    float zFar;
    int isOrtho;
    float orthoScale;
    float viewportHeight;
    float cameraPad0;
    float cameraPad1;
    float cameraPad2;
    vec4 cameraRight;
    vec4 cameraUp;
    vec4 cameraBack;
};

void main()
{
    gl_Position = viewProj * vec4(vPosition, 1);
    vsColor = unpackUnorm4x8(vInstanceAttribute.x);
    vsTexCoord = vTexCoord;
    vsNormal = vNormal;
    vsPosition = vPosition;
}
";

        private static readonly string FragmentShaderSource =
@"#version 450 core

layout(location=0) out vec4 oColor;
layout(location=0) in vec4 vsColor;
layout(location=1) in vec2 vsTexCoord;
layout(location=2) in vec3 vsNormal;
layout(location=3) in vec3 vsPosition;
layout(binding=0) uniform sampler2D imageTexture;

struct GpuLight
{
    vec4 positionType;
    vec4 directionIntensity;
    vec4 colorAttenuation;
    vec4 parameters;
};

layout(std430, binding=1) readonly buffer UBOLighting
{
    vec4 ambientColorIntensity;
    vec4 lightingMetadata;
    GpuLight lights[];
} lighting;

layout(std140, binding=0) uniform UBOCamera
{
    mat4 viewProj;
    mat4 viewProjInv;
    vec3 eyePos;
    float viewportWidth;
    float zNear;
    float zFar;
    int isOrtho;
    float orthoScale;
    float viewportHeight;
    float cameraPad0;
    float cameraPad1;
    float cameraPad2;
    vec4 cameraRight;
    vec4 cameraUp;
    vec4 cameraBack;
};

uniform int uLightingModel;
uniform float uLightingAmbient;
uniform float uLightingDiffusePrimary;
uniform float uLightingDiffuseSecondary;
uniform float uSpecularExponent;
uniform float uSpecularPrimary;
uniform float uSpecularSecondary;
uniform int uColorMode;
uniform float uFaceOpacity;
uniform uint uMaterialColor;
uniform int uHasMaterial;
uniform bool uTwoSidedMaterial;
uniform uint uMaterialSpecularColor;
uniform float uMaterialGloss;

vec3 safeNormalize(vec3 v, vec3 fallback)
{
    float len = length(v);
    return len > 1e-5 ? (v / len) : fallback;
}

vec3 applyMaterialLighting(vec3 color, vec3 normal, vec3 position)
{
    float nLen = length(normal);
    if (nLen <= 1e-4)
        return color;

    vec3 N = normal / nLen;
    vec3 V = isOrtho != 0
        ? safeNormalize(cameraBack.xyz, vec3(0.0, 0.0, 1.0))
        : safeNormalize(eyePos - position, vec3(0.0, 0.0, 1.0));
    vec3 specularColor = unpackUnorm4x8(uMaterialSpecularColor).rgb;
    float specularExponent = mix(4.0, 128.0, clamp(uMaterialGloss, 0.0, 1.0));
    vec3 result = color * lighting.ambientColorIntensity.rgb * lighting.ambientColorIntensity.a;
    int lightCount = int(lighting.lightingMetadata.x);
    float unitScale = lighting.lightingMetadata.z == 1.0 ? 10.7639104 : 1.0;

    for (int index = 0; index < lightCount; ++index)
    {
        GpuLight light = lighting.lights[index];
        int type = int(light.positionType.w);
        vec3 L;
        float attenuation = 1.0;
        float intensity = light.directionIntensity.w;

        if (type == 0)
        {
            float lLen = length(light.positionType.xyz);
            if (lLen <= 1e-5)
                continue;
            L = light.positionType.xyz / lLen;
        }
        else if (type == 1)
        {
            float lLen = length(light.directionIntensity.xyz);
            if (lLen <= 1e-5)
                continue;
            L = -light.directionIntensity.xyz / lLen;
            intensity *= unitScale;
        }
        else
        {
            vec3 delta = light.positionType.xyz - position;
            float distanceToLight = length(delta);
            if (distanceToLight <= 1e-5)
                continue;
            L = delta / distanceToLight;
            intensity *= unitScale;

            int attenuationType = int(mod(light.colorAttenuation.w, 4.0));
            bool useLimits = light.colorAttenuation.w >= 4.0;
            float attenuationDistance = distanceToLight;
            if (useLimits)
            {
                float startLimit = max(0.0, light.parameters.z);
                float endLimit = max(startLimit, light.parameters.w);
                if (distanceToLight > endLimit)
                    continue;
                attenuationDistance = max(distanceToLight, startLimit);
            }
            if (attenuationType == 1)
                attenuation = 1.0 / max(attenuationDistance, 1.0);
            else if (attenuationType == 2)
                attenuation = 1.0 / max(attenuationDistance * attenuationDistance, 1.0);

            if (type == 3)
            {
                vec3 fromLight = -L;
                float spotDirLen = length(light.directionIntensity.xyz);
                if (spotDirLen <= 1e-5)
                    continue;
                float coneCosine = dot(fromLight, light.directionIntensity.xyz / spotDirLen);
                float outerCosine = min(light.parameters.y, light.parameters.x);
                float innerCosine = max(light.parameters.y, light.parameters.x);
                if (coneCosine <= outerCosine)
                    continue;
                attenuation *= innerCosine > outerCosine
                    ? smoothstep(outerCosine, innerCosine, coneCosine)
                    : 1.0;
            }
        }

        float ndotl = max(dot(N, L), 0.0);
        vec3 lightColor = light.colorAttenuation.rgb;
        float contribution = attenuation * max(intensity, 0.0);
        result += color * lightColor * contribution * ndotl;
        if (ndotl > 0.0 && dot(specularColor, specularColor) > 1e-6)
        {
            vec3 halfSum = L + V;
            float hLen = length(halfSum);
            if (hLen > 1e-5)
            {
                vec3 H = halfSum / hLen;
                float specular = pow(max(dot(N, H), 0.0), specularExponent);
                result += specularColor * lightColor * contribution * specular;
            }
        }
    }

    return result;
}

const vec3 DefaultViewLight1 = vec3(-0.573462, 0.491539, 0.655386);
const vec3 DefaultViewLight2 = vec3(0.870388, -0.348155, 0.348155);

vec3 defaultLightDirection(vec3 viewDirection)
{
    return safeNormalize(
        cameraRight.xyz * viewDirection.x +
        cameraUp.xyz * viewDirection.y +
        cameraBack.xyz * viewDirection.z,
        vec3(0.0, 0.0, 1.0));
}

vec3 applyLighting(vec3 color, vec3 normal, vec3 position)
{
    float nLen = length(normal);
    if (nLen <= 1e-4)
        return color;
    vec3 N = normal / nLen;
    if ((uLightingModel != 4 || uTwoSidedMaterial) && !gl_FrontFacing)
        N = -N;
    vec3 L1 = defaultLightDirection(DefaultViewLight1);
    vec3 L2 = defaultLightDirection(DefaultViewLight2);
    float nl1 = max(dot(N, L1), 0.0);
    float nl2 = max(dot(N, L2), 0.0);
    if (uLightingModel == 4)
        return applyMaterialLighting(color, N, position);
    if (uLightingModel == 2)
    {
        vec3 lit = color * (uLightingAmbient + uLightingDiffusePrimary * nl1 + uLightingDiffuseSecondary * nl2);
        if (uSpecularPrimary > 0.0 || uSpecularSecondary > 0.0)
        {
            vec3 V = isOrtho != 0
                ? safeNormalize(cameraBack.xyz, vec3(0.0, 0.0, 1.0))
                : safeNormalize(eyePos - position, vec3(0.0, 0.0, 1.0));
            float specular = 0.0;
            if (nl1 > 0.0)
            {
                vec3 h1Sum = L1 + V;
                float h1Len = length(h1Sum);
                if (h1Len > 1e-5)
                    specular += pow(max(dot(N, h1Sum / h1Len), 0.0), uSpecularExponent) * uSpecularPrimary;
            }
            if (nl2 > 0.0)
            {
                vec3 h2Sum = L2 + V;
                float h2Len = length(h2Sum);
                if (h2Len > 1e-5)
                    specular += pow(max(dot(N, h2Sum / h2Len), 0.0), uSpecularExponent) * uSpecularSecondary;
            }
            lit += vec3(specular);
        }
        return lit;
    }
    if (uLightingModel == 3)
    {
        float d = dot(N, L1);
        float t = clamp(d * 0.5 + 0.5, 0.0, 1.0);
        vec3 warmTone = vec3(0.900, 0.900, 0.211);
        vec3 coolTone = vec3(0.082, 0.081, 0.733);
        return color * 0.102 + mix(coolTone, warmTone, t);
    }
    return color;
}
" + SurfaceColorSource + @"
void main()
{
    vec4 baseColor = uHasMaterial != 0 ? unpackUnorm4x8(uMaterialColor) : vsColor;
    vec4 color = texture(imageTexture, vsTexCoord) * baseColor;
    if (color.a <= 0.001)
        discard;
    if (uShadingRole != 2)
    {
        color.rgb = surfaceColor(color.rgb, vsNormal, vsPosition);
        color.a *= uFaceOpacity;
    }
    oColor = color;
}
";

        public GraphicsPipelineTexture()
        {
            Program = CreateProgram(
                [ShaderType.VertexShader, ShaderType.FragmentShader],
                [VertexShaderSource, FragmentShaderSource]);

            vertexInputAttributes.Add(new VertexInputAttributeDescription
            {
                location = 0,
                binding = 0,
                componentCount = 3,
                type = VertexAttribPointerType.Float,
                stride = sizeof(float) * 8,
                offset = 0
            });
            vertexInputAttributes.Add(new VertexInputAttributeDescription
            {
                location = 1,
                binding = 0,
                componentCount = 3,
                type = VertexAttribPointerType.Float,
                stride = sizeof(float) * 8,
                offset = sizeof(float) * 3
            });
            vertexInputAttributes.Add(new VertexInputAttributeDescription
            {
                location = 2,
                binding = 0,
                componentCount = 2,
                type = VertexAttribPointerType.Float,
                stride = sizeof(float) * 8,
                offset = sizeof(float) * 6
            });
            vertexInputAttributes.Add(new VertexInputAttributeDescription
            {
                location = 3,
                binding = 1,
                componentCount = 4,
                type = VertexAttribPointerType.UnsignedInt,
                stride = Unsafe.SizeOf<InstanceAttribute>(),
                offset = 0,
                divisor = 1
            });
        }
    }
    class GraphicsPipelineVertexColor : GraphicsPipeline
    {
        private static readonly string VertexShaderSource =
@"#version 450 core

layout(location=0) in vec3 vPosition;
layout(location=1) in vec3 vColor;

layout(location=0) out vec3 outColor;

layout(location=0) uniform mat4 model;

layout(std140, binding=0) uniform UBOCamera
{
    mat4 view;
    mat4 proj;
};

void main()
{
    gl_Position = proj*view*model*vec4(vPosition, 1);
    outColor=vColor;
}
";

        private static readonly string FragmentShaderSource =
@"#version 450 core

layout(location=0) out vec4 oColor;
layout(location=0) in vec3 inColor;

void main()
{
    oColor = vec4(inColor,1);
}
";

        public GraphicsPipelineVertexColor()
        {
            ShaderType[] shaderTypes = new ShaderType[] { ShaderType.VertexShader, ShaderType.FragmentShader };
            string[] shaderCodes = new string[] { VertexShaderSource, FragmentShaderSource };
            Program = CreateProgram(shaderTypes, shaderCodes);

            var vi = new VertexInputAttributeDescription();
            vi.location = 0;
            vi.binding = 0;
            vi.componentCount = 3;
            vi.type = VertexAttribPointerType.Float;
            vi.normalized = false;
            vi.stride = sizeof(float) * 3;
            vi.offset = 0;
            vertexInputAttributes.Add(vi);
            vi.location = 1;
            vi.binding = 1;
            vertexInputAttributes.Add(vi);
        }
    }
    class GraphicsPipelinePhong : GraphicsPipeline
    {
        private static readonly string VertexShaderSource =
@"#version 450 core

layout(location=0) in vec3 vPosition;
layout(location=1) in vec3 vNormal;

layout(location=0) uniform mat4 model;

layout(std140, binding=0) uniform UBOCamera
{
    mat4 view;
    mat4 proj;
};

layout(location=0)out vec3 outPosition;
layout(location=1)out vec3 outNormal;

void main()
{
    outPosition=(model*vec4(vPosition, 1)).xyz;
    gl_Position = proj*view*vec4(outPosition,1);
    //outPosition=(vec4(vPosition, 1)).xyz;
    //gl_Position = proj*view*vec4(outPosition,1);
    outNormal = mat3(model)*vNormal;
}
";

        private static readonly string FragmentShaderSource =
@"#version 450 core

layout(location=0) out vec4 oColor;

layout(location=0) in vec3 inPosition;
layout(location=1) in vec3 inNormal;
//layout(location=1) in vec3 inL;

layout(binding=1) uniform UBOLightDirectional
{
    vec3 direction;
}light;

void main()
{
    vec3 L=-light.direction;
    float NdotL=dot(inNormal,L);
    vec3 col=vec3(NdotL);
    //oColor = vec4(col,1);
    oColor = vec4((inNormal+vec3(1))/2.,1);
    //oColor = vec4(inPosition,1);
}
";

        public GraphicsPipelinePhong()
        {
            ShaderType[] shaderTypes = new ShaderType[] { ShaderType.VertexShader, ShaderType.FragmentShader };
            string[] shaderCodes = new string[] { VertexShaderSource, FragmentShaderSource };
            Program = CreateProgram(shaderTypes, shaderCodes);

            var vi = new VertexInputAttributeDescription();
            vi.location = 0;
            vi.binding = 0;
            vi.componentCount = 3;
            vi.type = VertexAttribPointerType.Float;
            vi.normalized = false;
            vi.stride = sizeof(float) * 3;
            vi.offset = 0;

            vertexInputAttributes.Add(vi);

            var vi2 = vi;
            vi2.location = 1;
            vi2.binding = 2;
            vertexInputAttributes.Add(vi2);
        }
    }

    class GraphicsPipelineWideLine : GraphicsPipeline
    {
        // Shared by the vertex and geometry stages. Member order matches UBOCameraData,
        // including viewportHeight appended after the grid shader's prefix.
        private const string CameraBlock =
@"layout(std140, binding=0) uniform UBOCamera
{
    mat4 viewProj;
    mat4 viewProjInv;
    vec3 eyePos;
    float viewportWidth;
    float zNear;
    float zFar;
    int isOrtho;
    float orthoScale;
    float viewportHeight;
    float cameraPad0;
    float cameraPad1;
    float cameraPad2;
    vec4 cameraRight;
    vec4 cameraUp;
    vec4 cameraBack;
};
";

        private static readonly string VertexShaderSource =
@"#version 450 core

layout(location=0) in vec3 vPosition;
layout(location=1) in vec3 vNormal;
layout(location=3) in uvec4 vInstanceAttribute;

layout(location=0) out vec4 vsColor;
layout(location=1) out vec3 vsNormal;
layout(location=2) out float vsLineWidth;
layout(location=3) out vec3 vsPosition;
" + CameraBlock +
@"
void main()
{
    gl_Position = viewProj * vec4(vPosition, 1);
    vsColor = unpackUnorm4x8(vInstanceAttribute.x);
    vsNormal = vNormal;
    vsLineWidth = uintBitsToFloat(vInstanceAttribute.y);
    vsPosition = vPosition;
}
";

        private static readonly string GeometryShaderSource =
@"#version 450 core

layout(lines) in;
layout(triangle_strip, max_vertices = 4) out;

layout(location=0) in vec4 vsColor[];
layout(location=1) in vec3 vsNormal[];
layout(location=2) in float vsLineWidth[];
layout(location=3) in vec3 vsPosition[];

layout(location=0) out vec4 gsColor;
layout(location=1) out vec3 gsNormal;
layout(location=2) out vec3 gsPosition;
" + CameraBlock +
@"
void EmitCorner(vec4 clip, vec2 ndcOffset)
{
    vec2 ndc = clip.xy / clip.w + ndcOffset;
    gl_Position = vec4(ndc * clip.w, clip.z, clip.w);
    EmitVertex();
}

void main()
{
    vec4 p0 = gl_in[0].gl_Position;
    vec4 p1 = gl_in[1].gl_Position;
    vec3 pos0 = vsPosition[0];
    vec3 pos1 = vsPosition[1];
    vec3 norm0 = vsNormal[0];
    vec3 norm1 = vsNormal[1];
    const float wEps = 1e-4;
    // Clip against near plane (z + w >= 0), then w >= wEps so perspective divide stays valid.
    float n0 = p0.z + p0.w;
    float n1 = p1.z + p1.w;
    if (n0 < 0.0 && n1 < 0.0)
        return;
    if (n0 < 0.0)
    {
        float t = n0 / (n0 - n1);
        p0 = mix(p0, p1, t);
        pos0 = mix(pos0, pos1, t);
        norm0 = mix(norm0, norm1, t);
    }
    else if (n1 < 0.0)
    {
        float t = n1 / (n1 - n0);
        p1 = mix(p1, p0, t);
        pos1 = mix(pos1, pos0, t);
        norm1 = mix(norm1, norm0, t);
    }
    float w0 = p0.w - wEps;
    float w1 = p1.w - wEps;
    if (w0 <= 0.0 && w1 <= 0.0)
        return;
    if (w0 < 0.0)
    {
        float t = w0 / (w0 - w1);
        p0 = mix(p0, p1, t);
        pos0 = mix(pos0, pos1, t);
        norm0 = mix(norm0, norm1, t);
    }
    else if (w1 < 0.0)
    {
        float t = w1 / (w1 - w0);
        p1 = mix(p1, p0, t);
        pos1 = mix(pos1, pos0, t);
        norm1 = mix(norm1, norm0, t);
    }

    float width = max(vsLineWidth[0], 1.0);
    vec2 viewSize = max(vec2(viewportWidth, viewportHeight), vec2(1.0));
    vec2 pixelDelta = (p1.xy / p1.w - p0.xy / p0.w) * viewSize * 0.5;
    float len = length(pixelDelta);
    vec2 tangent = len > 1e-3 ? pixelDelta / len : vec2(1.0, 0.0);
    vec2 side = vec2(-tangent.y, tangent.x) * (width * 0.5);
    // Half a stroke past each end so separate segments meet at a joint.
    vec2 along = tangent * (width * 0.5);
    vec2 ndcPerPixel = 2.0 / viewSize;

    gsColor = vsColor[0];
    gsNormal = norm0;
    gsPosition = pos0;
    EmitCorner(p0, (-along + side) * ndcPerPixel);
    EmitCorner(p0, (-along - side) * ndcPerPixel);
    gsNormal = norm1;
    gsPosition = pos1;
    EmitCorner(p1, (along + side) * ndcPerPixel);
    EmitCorner(p1, (along - side) * ndcPerPixel);
    EndPrimitive();
}
";

        private static readonly string FragmentShaderSource =
@"#version 450 core

layout(location=0) out vec4 oColor;

layout(location=0) in vec4 gsColor;
layout(location=1) in vec3 gsNormal;
layout(location=2) in vec3 gsPosition;

struct GpuLight
{
    vec4 positionType;
    vec4 directionIntensity;
    vec4 colorAttenuation;
    vec4 parameters;
};

layout(std430, binding=1) readonly buffer UBOLighting
{
    vec4 ambientColorIntensity;
    vec4 lightingMetadata;
    GpuLight lights[];
} lighting;
" + CameraBlock +
@"
uniform int uLightingModel;
uniform float uLightingAmbient;
uniform float uLightingDiffusePrimary;
uniform float uLightingDiffuseSecondary;
uniform float uSpecularExponent;
uniform float uSpecularPrimary;
uniform float uSpecularSecondary;
uniform int uColorMode;
uniform float uFaceOpacity;
uniform uint uMaterialSpecularColor;
uniform float uMaterialGloss;
uniform int uHasColorOverride;
uniform uint uColorOverride;
uniform int uShadingRole;

vec3 safeNormalize(vec3 v, vec3 fallback)
{
    float len = length(v);
    return len > 1e-6 ? v / len : fallback;
}

vec3 applyMaterialLighting(vec3 color, vec3 normal, vec3 position)
{
    float nLen = length(normal);
    if (nLen <= 1e-4)
        return color;

    vec3 N = normal / nLen;
    vec3 V = isOrtho != 0 ? cameraBack.xyz : safeNormalize(eyePos - position, cameraBack.xyz);
    vec3 specularColor = unpackUnorm4x8(uMaterialSpecularColor).rgb;
    float specularExponent = mix(4.0, 128.0, clamp(uMaterialGloss, 0.0, 1.0));
    vec3 result = color * lighting.ambientColorIntensity.rgb * lighting.ambientColorIntensity.a;
    int lightCount = int(lighting.lightingMetadata.x);
    float unitScale = lighting.lightingMetadata.z == 1.0 ? 10.7639104 : 1.0;

    for (int index = 0; index < lightCount; ++index)
    {
        GpuLight light = lighting.lights[index];
        int type = int(light.positionType.w);
        vec3 L;
        float attenuation = 1.0;
        float intensity = light.directionIntensity.w;

        if (type == 0)
        {
            if (dot(light.positionType.xyz, light.positionType.xyz) <= 1e-10)
                continue;
            L = normalize(light.positionType.xyz);
        }
        else if (type == 1)
        {
            if (dot(light.directionIntensity.xyz, light.directionIntensity.xyz) <= 1e-10)
                continue;
            L = normalize(-light.directionIntensity.xyz);
            intensity *= unitScale;
        }
        else
        {
            vec3 delta = light.positionType.xyz - position;
            float distanceToLight = length(delta);
            if (distanceToLight <= 1e-5)
                continue;
            L = delta / distanceToLight;
            intensity *= unitScale;

            int attenuationType = int(mod(light.colorAttenuation.w, 4.0));
            bool useLimits = light.colorAttenuation.w >= 4.0;
            float attenuationDistance = distanceToLight;
            if (useLimits)
            {
                float startLimit = max(0.0, light.parameters.z);
                float endLimit = max(startLimit, light.parameters.w);
                if (distanceToLight > endLimit)
                    continue;
                attenuationDistance = max(distanceToLight, startLimit);
            }
            if (attenuationType == 1)
                attenuation = 1.0 / max(attenuationDistance, 1.0);
            else if (attenuationType == 2)
                attenuation = 1.0 / max(attenuationDistance * attenuationDistance, 1.0);

            if (type == 3)
            {
                if (dot(light.directionIntensity.xyz, light.directionIntensity.xyz) <= 1e-10)
                    continue;
                vec3 fromLight = -L;
                float coneCosine = dot(fromLight, normalize(light.directionIntensity.xyz));
                float outerCosine = min(light.parameters.y, light.parameters.x);
                float innerCosine = max(light.parameters.y, light.parameters.x);
                if (coneCosine <= outerCosine)
                    continue;
                attenuation *= innerCosine > outerCosine
                    ? smoothstep(outerCosine, innerCosine, coneCosine)
                    : 1.0;
            }
        }

        float ndotl = max(dot(N, L), 0.0);
        vec3 lightColor = light.colorAttenuation.rgb;
        float contribution = attenuation * max(intensity, 0.0);
        result += color * lightColor * contribution * ndotl;
        if (ndotl > 0.0 && dot(specularColor, specularColor) > 1e-6)
        {
            vec3 H = safeNormalize(L + V, N);
            float specular = pow(max(dot(N, H), 0.0), specularExponent);
            result += specularColor * lightColor * contribution * specular;
        }
    }

    return result;
}

const vec3 DefaultViewLight1 = vec3(-0.573462, 0.491539, 0.655386);
const vec3 DefaultViewLight2 = vec3(0.870388, -0.348155, 0.348155);

vec3 defaultLightDirection(vec3 viewDirection)
{
    return safeNormalize(cameraRight.xyz * viewDirection.x +
                         cameraUp.xyz * viewDirection.y +
                         cameraBack.xyz * viewDirection.z, vec3(0.0, 0.0, 1.0));
}

vec3 applyLighting(vec3 color, vec3 normal, vec3 position)
{
    float nLen = length(normal);
    if (nLen <= 1e-4)
        return color;
    vec3 N = normal / nLen;
    vec3 L1 = defaultLightDirection(DefaultViewLight1);
    vec3 L2 = defaultLightDirection(DefaultViewLight2);
    float nl1 = max(dot(N, L1), 0.0);
    float nl2 = max(dot(N, L2), 0.0);
    if (uLightingModel == 4)
        return applyMaterialLighting(color, normal, position);
    if (uLightingModel == 2)
    {
        vec3 lit = color * (uLightingAmbient + uLightingDiffusePrimary * nl1 + uLightingDiffuseSecondary * nl2);
        if (uSpecularPrimary > 0.0 || uSpecularSecondary > 0.0)
        {
            vec3 V = isOrtho != 0 ? cameraBack.xyz : safeNormalize(eyePos - position, cameraBack.xyz);
            float specular = 0.0;
            if (nl1 > 0.0)
                specular += pow(max(dot(N, safeNormalize(L1 + V, N)), 0.0), uSpecularExponent) * uSpecularPrimary;
            if (nl2 > 0.0)
                specular += pow(max(dot(N, safeNormalize(L2 + V, N)), 0.0), uSpecularExponent) * uSpecularSecondary;
            lit += vec3(specular);
        }
        return lit;
    }
    if (uLightingModel == 3)
    {
        float d = dot(N, L1);
        float t = clamp(d * 0.5 + 0.5, 0.0, 1.0);
        vec3 warmTone = vec3(0.900, 0.900, 0.211);
        vec3 coolTone = vec3(0.082, 0.081, 0.733);
        return color * 0.102 + mix(coolTone, warmTone, t);
    }
    return color;
}

void main()
{
    if (uHasColorOverride != 0)
    {
        vec4 overrideColor = unpackUnorm4x8(uColorOverride);
        vec3 overrideRgb = overrideColor.rgb;
        if (uColorMode == 1)
            overrideRgb = vec3(dot(overrideRgb, vec3(0.299, 0.587, 0.114)));
        oColor = vec4(overrideRgb, overrideColor.a);
        return;
    }
    if (uShadingRole == 2)
    {
        oColor = gsColor;
        return;
    }
    vec3 color = uShadingRole == 1 ? gsColor.rgb : applyLighting(gsColor.rgb, gsNormal, gsPosition);
    if (uColorMode == 1)
    {
        float g = dot(color, vec3(0.299, 0.587, 0.114));
        color = vec3(g);
    }
    oColor = vec4(color, gsColor.a * uFaceOpacity);
}
";

        public GraphicsPipelineWideLine()
        {
            Program = CreateProgram(
                [ShaderType.VertexShader, ShaderType.GeometryShader, ShaderType.FragmentShader],
                [VertexShaderSource, GeometryShaderSource, FragmentShaderSource]);

            var vi = new VertexInputAttributeDescription();
            vi.location = 0;
            vi.componentCount = 3;
            vi.type = VertexAttribPointerType.Float;
            vi.normalized = false;
            vi.stride = sizeof(float) * 8;
            vi.offset = 0;
            vertexInputAttributes.Add(vi);

            vi.location = 1;
            vi.offset = sizeof(float) * 3;
            vertexInputAttributes.Add(vi);

            // Keep list index equal to location. Bind() enables attribute i, and the
            // continuous layout uses location 2 for the texcoord this stroke does not read.
            vi.location = 2;
            vi.binding = 0;
            vi.componentCount = 2;
            vi.type = VertexAttribPointerType.Float;
            vi.stride = sizeof(float) * 8;
            vi.offset = sizeof(float) * 6;
            vi.divisor = 0;
            vertexInputAttributes.Add(vi);

            vi.location = 3;
            vi.binding = 1;
            vi.componentCount = 4;
            vi.type = VertexAttribPointerType.UnsignedInt;
            vi.stride = Unsafe.SizeOf<InstanceAttribute>();
            vi.offset = 0;
            vi.divisor = 1;
            vertexInputAttributes.Add(vi);

        }
    }

    /// <summary>
    /// Screen-space Sketchy line pipeline: each input segment is expanded into a thin
    /// wobbling, overhanging ribbon stroke; edge roles (amount >= 2) expand into three
    /// offset passes to match AutoCAD's Sketchy edge modifiers. Analytic curves use
    /// CurveStroke and bypass this pipeline.
    /// </summary>
    class GraphicsPipelineSketchyLine : GraphicsPipeline
    {
        private const string CameraBlock =
@"layout(std140, binding=0) uniform UBOCamera
{
    mat4 viewProj;
    mat4 viewProjInv;
    vec3 eyePos;
    float viewportWidth;
    float zNear;
    float zFar;
    int isOrtho;
    float orthoScale;
    float viewportHeight;
    float cameraPad0;
    float cameraPad1;
    float cameraPad2;
    vec4 cameraRight;
    vec4 cameraUp;
    vec4 cameraBack;
};
";

        private static readonly string VertexShaderSource =
@"#version 450 core

layout(location=0) in vec3 vPosition;
layout(location=1) in vec3 vNormal;
layout(location=2) in vec2 vTexCoord;
layout(location=3) in uvec4 vInstanceAttribute;

layout(location=0) out vec4 vsColor;
layout(location=1) out vec3 vsPosition;
" + CameraBlock +
@"
void main()
{
    gl_Position = viewProj * vec4(vPosition, 1.0);
    vsColor = unpackUnorm4x8(vInstanceAttribute.x);
    vsPosition = vPosition;
}
";

        private static readonly string GeometryShaderSource =
@"#version 450 core

layout(lines) in;
layout(triangle_strip, max_vertices = 64) out;

layout(location=0) in vec4 vsColor[];
layout(location=1) in vec3 vsPosition[];

layout(location=0) out vec4 gsColor;
" + CameraBlock +
@"
uniform float uSketchyAmount;
uniform int uSketchySmooth;

float sketchHash(float n)
{
    return fract(sin(n) * 43758.5453);
}

// Screen-space wobble field: adjacent segments of a tessellated arc or a split
// polyline sample nearly the same offset, so the pass stays continuous instead
// of breaking at every segment seed.
float sketchWobble(vec2 screenPixel, float phase)
{
    return 0.5 * (sin(screenPixel.x * 0.105 + phase) +
                  sin(screenPixel.y * 0.123 + phase * 1.7));
}

void EmitQuad(vec4 p0, vec4 p1, vec2 ndcPerPixel, vec2 normal, float halfWidthPx)
{
    vec2 side = normal * halfWidthPx * ndcPerPixel;
    vec2 ndc0 = p0.xy / p0.w;
    vec2 ndc1 = p1.xy / p1.w;
    gl_Position = vec4((ndc0 + side) * p0.w, p0.z, p0.w);
    EmitVertex();
    gl_Position = vec4((ndc0 - side) * p0.w, p0.z, p0.w);
    EmitVertex();
    gl_Position = vec4((ndc1 + side) * p1.w, p1.z, p1.w);
    EmitVertex();
    gl_Position = vec4((ndc1 - side) * p1.w, p1.z, p1.w);
    EmitVertex();
}

void main()
{
    vec4 p0 = gl_in[0].gl_Position;
    vec4 p1 = gl_in[1].gl_Position;
    vec3 pos0 = vsPosition[0];
    vec3 pos1 = vsPosition[1];
    const float wEps = 1e-4;
    // Clip against near plane (z + w >= 0), then w >= wEps so perspective divide stays valid.
    float n0 = p0.z + p0.w;
    float n1 = p1.z + p1.w;
    if (n0 < 0.0 && n1 < 0.0)
        return;
    if (n0 < 0.0)
    {
        float t = n0 / (n0 - n1);
        p0 = mix(p0, p1, t);
        pos0 = mix(pos0, pos1, t);
    }
    else if (n1 < 0.0)
    {
        float t = n1 / (n1 - n0);
        p1 = mix(p1, p0, t);
        pos1 = mix(pos1, pos0, t);
    }
    float w0 = p0.w - wEps;
    float w1 = p1.w - wEps;
    if (w0 <= 0.0 && w1 <= 0.0)
        return;
    if (w0 < 0.0)
    {
        float t = w0 / (w0 - w1);
        p0 = mix(p0, p1, t);
        pos0 = mix(pos0, pos1, t);
    }
    else if (w1 < 0.0)
    {
        float t = w1 / (w1 - w0);
        p1 = mix(p1, p0, t);
        pos1 = mix(pos1, pos0, t);
    }

    vec2 viewSize = max(vec2(viewportWidth, viewportHeight), vec2(1.0));
    vec2 ndcPerPixel = 2.0 / viewSize;
    vec2 ndc0 = p0.xy / p0.w;
    vec2 ndc1 = p1.xy / p1.w;
    vec2 pixelDelta = (ndc1 - ndc0) * viewSize * 0.5;
    float lenPx = length(pixelDelta);
    if (lenPx < 1e-3)
        return;

    float amount = max(uSketchyAmount, 0.0);
    vec2 tangent = pixelDelta / lenPx;
    vec2 normal = vec2(-tangent.y, tangent.x);
    gsColor = vsColor[0];

    if (uSketchySmooth != 0)
    {
        // AutoCAD silhouette edges stay clean with a single thin stroke.
        const float silhouetteHalfWidthPx = 0.55;
        vec2 canvas0 = ndc0 - tangent * (silhouetteHalfWidthPx * ndcPerPixel);
        vec2 canvas1 = ndc1 + tangent * (silhouetteHalfWidthPx * ndcPerPixel);
        vec4 q0 = vec4(canvas0 * p0.w, p0.z, p0.w);
        vec4 q1 = vec4(canvas1 * p1.w, p1.z, p1.w);
        EmitQuad(q0, q1, ndcPerPixel, normal, silhouetteHalfWidthPx);
        EndPrimitive();
        return;
    }

    float seed = sketchHash(dot(pos0, vec3(12.9898, 78.233, 37.719)) +
                            dot(pos1, vec3(39.346, 11.135, 83.155)) + 0.137);
    // Only long straight runs overhang; short tessellation segments and dashes
    // would otherwise grow noisy tips at every vertex.
    float overhangScale = lenPx > 8.0 ? 1.0 : 0.0;
    float overhang0 = overhangScale *
                      min(lenPx * 0.25, amount * (1.0 + 1.2 * sketchHash(seed + 1.3)));
    float overhang1 = overhangScale *
                      min(lenPx * 0.25, amount * (1.0 + 1.2 * sketchHash(seed + 5.7)));
    vec2 ndcStart = ndc0 - tangent * overhang0 * ndcPerPixel;
    vec2 ndcEnd = ndc1 + tangent * overhang1 * ndcPerPixel;
    // Ordinary linework is one thin pencil pass; model edges are the only roles
    // AutoCAD redraws with several offset passes.
    float halfWidthPx = 0.55;
    int strokeCount = amount >= 2.0 ? 3 : 1;
    float spread = 0.55;

    for (int stroke = 0; stroke < 3; ++stroke)
    {
        if (stroke >= strokeCount)
            break;
        float strokeIndex = float(stroke);
        float centered = strokeIndex - (float(strokeCount) - 1.0) * 0.5;
        // Constant per-pass phase/offset keeps the field continuous across
        // tessellated segments of the same edge.
        float strokeBase = centered * spread * amount +
                           (sketchHash(strokeIndex * 3.7 + 1.1) - 0.5) * 0.25 * amount;
        float wavePhase = strokeIndex * 2.399 + 0.7;
        for (int part = 0; part <= 6; ++part)
        {
            float t = float(part) / 6.0;
            vec2 ndc = mix(ndcStart, ndcEnd, t);
            float wave = sketchWobble(ndc * viewSize * 0.5, wavePhase) * 0.7 * amount;
            vec2 center = ndc + normal * (strokeBase + wave) * ndcPerPixel;
            vec2 side = normal * halfWidthPx * ndcPerPixel;
            float zNdc = mix(p0.z / p0.w, p1.z / p1.w, t);
            float invW = mix(1.0 / p0.w, 1.0 / p1.w, t);
            float w = 1.0 / invW;
            gl_Position = vec4((center + side) * w, zNdc * w, w);
            EmitVertex();
            gl_Position = vec4((center - side) * w, zNdc * w, w);
            EmitVertex();
        }
        EndPrimitive();
    }
}
";

        private static readonly string FragmentShaderSource =
@"#version 450 core

layout(location=0) out vec4 oColor;
layout(location=0) in vec4 gsColor;

uniform int uColorMode;
uniform float uFaceOpacity;
uniform int uHasColorOverride;
uniform uint uColorOverride;

void main()
{
    if (uHasColorOverride != 0)
    {
        vec4 overrideColor = unpackUnorm4x8(uColorOverride);
        vec3 overrideRgb = overrideColor.rgb;
        if (uColorMode == 1)
            overrideRgb = vec3(dot(overrideRgb, vec3(0.299, 0.587, 0.114)));
        oColor = vec4(overrideRgb, overrideColor.a);
        return;
    }
    vec3 color = gsColor.rgb;
    if (uColorMode == 1)
        color = vec3(dot(color, vec3(0.299, 0.587, 0.114)));
    oColor = vec4(color, gsColor.a * uFaceOpacity);
}
";

        private int _sketchySmoothLocation = int.MinValue;
        private bool _hasSketchySmoothState;
        private bool _lastSketchySmooth;

        public override void ApplySketchyStyle(bool smoothSilhouette)
        {
            if (_sketchySmoothLocation == int.MinValue)
                _sketchySmoothLocation = GL.GetUniformLocation(Program, "uSketchySmooth");
            if (_hasSketchySmoothState && _lastSketchySmooth == smoothSilhouette)
                return;
            if (_sketchySmoothLocation >= 0)
                GL.Uniform1(_sketchySmoothLocation, smoothSilhouette ? 1 : 0);
            _hasSketchySmoothState = true;
            _lastSketchySmooth = smoothSilhouette;
        }

        public GraphicsPipelineSketchyLine()
        {
            Program = CreateProgram(
                [ShaderType.VertexShader, ShaderType.GeometryShader, ShaderType.FragmentShader],
                [VertexShaderSource, GeometryShaderSource, FragmentShaderSource]);

            var vi = new VertexInputAttributeDescription
            {
                location = 0,
                binding = 0,
                componentCount = 3,
                type = VertexAttribPointerType.Float,
                stride = sizeof(float) * 8,
                offset = 0,
                divisor = 0,
            };
            vertexInputAttributes.Add(vi);

            vi.location = 1;
            vi.offset = sizeof(float) * 3;
            vertexInputAttributes.Add(vi);

            vi.location = 2;
            vi.offset = sizeof(float) * 6;
            vertexInputAttributes.Add(vi);

            vi.location = 3;
            vi.binding = 1;
            vi.componentCount = 4;
            vi.type = VertexAttribPointerType.UnsignedInt;
            vi.stride = Unsafe.SizeOf<InstanceAttribute>();
            vi.offset = 0;
            vi.divisor = 1;
            vertexInputAttributes.Add(vi);
        }
    }

    class GraphicsPipelineGrid3D : GraphicsPipeline
    {
        private int _minorStepLocation = int.MinValue;
        private int _majorStepLocation = int.MinValue;
        private int _minorColorLocation = int.MinValue;
        private int _majorColorLocation = int.MinValue;
        private int _xAxisColorLocation = int.MinValue;
        private int _yAxisColorLocation = int.MinValue;
        private int _originPhaseMinorLocation = int.MinValue;
        private int _originPhaseMajorLocation = int.MinValue;
        private int _wcsOriginOffsetLocation = int.MinValue;

        private static readonly string VertexShaderSource =
            @"#version 450
layout(std140, binding=0) uniform UBOCamera {
    mat4 _viewProj;
    mat4 _viewProjInv;
    vec3 _eyePos;
    float _viewportWidth;
    float _near;
    float _far;
    int _isOrtho;
    float _orthoScale;
};

vec3 UnprojectPoint(float x, float y, float z) {
    vec4 unprojectedPoint =  _viewProjInv * vec4(x, y, z, 1.0);
    return unprojectedPoint.xyz / unprojectedPoint.w;
}

out vec3 nearPoint;
out vec3 farPoint;

void main() {
    vec2 p = vec2(((gl_VertexID & 1) << 2) - 1, ((gl_VertexID & 2) << 1) - 1);
    nearPoint = UnprojectPoint(p.x, p.y, -1.0).xyz;  // unprojecting on the near plane
    farPoint = UnprojectPoint(p.x, p.y, 1.0).xyz;   // unprojecting on the far plane
    gl_Position = vec4(p, 0, 1.0);                  // using directly the clipped coordinates
}
";

        private static readonly string FragmentShaderSource =
@"#version 450
out vec4 fragColor;
// in vec2 vsTexcoord;

in vec3 nearPoint;
in vec3 farPoint;

layout(std140, binding=0) uniform UBOCamera {
    mat4 _viewProj;
    mat4 _viewProjInv;
    vec3 _eyePos;
    float _viewportWidth;
    float _near;
    float _far;
    int _isOrtho;
    float _orthoScale;
};

uniform float uGridMinorStep;
uniform float uGridMajorStep;
uniform vec3 uGridMinorColor;
uniform vec3 uGridMajorColor;
uniform vec3 uGridXAxisColor;
uniform vec3 uGridYAxisColor;
uniform vec2 uGridOriginPhaseMinor;
uniform vec2 uGridOriginPhaseMajor;
uniform vec2 uGridWcsOriginOffset;

float gridLineAlpha(vec2 coord) {
    vec2 derivative = max(fwidth(coord), vec2(1e-6));
    vec2 lineDistance = abs(fract(coord - 0.5) - 0.5) / derivative;
    return 1.0 - min(min(lineDistance.x, lineDistance.y), 1.0);
}

float computeDepth(vec3 pos) {
    // clip space z is in [-1 1], need to map to range [0 1]
    vec4 clip_space_pos = _viewProj * vec4(pos.xyz, 1.0);
    return (clip_space_pos.z / clip_space_pos.w) * 0.5 + 0.5;
}

float computeLinearDepth(vec3 pos) {
    //clip space z is in [-1 1]
    vec4 clip_space_pos = _viewProj * vec4(pos.xyz, 1.0);
    float clip_space_depth = (clip_space_pos.z / clip_space_pos.w);  // * 2.0 - 1.0;  // put back between -1 and 1
    float linearDepth =
        (2.0 * _near * _far) / (_far + _near - clip_space_depth * (_far - _near));  // get linear value between n and f
    return linearDepth / _far;                                                      // normalize
}

void main() {
    float denom = farPoint.z - nearPoint.z;
    if (abs(denom) <= 1e-6) discard;
    float t = -nearPoint.z / denom;
    if (t <= 0.0 || t >= 1.0) discard;

    vec3 fragPos3D = nearPoint + t * (farPoint - nearPoint);

    gl_FragDepth = computeDepth(fragPos3D);

    // Orthographic clip depth is already linear; keep uniform visibility across tilted ortho views.
    float fading = _isOrtho != 0 ? 0.5 : max(0.0, 0.5 - computeLinearDepth(fragPos3D));

    vec2 minorCoord = (fragPos3D.xy + uGridOriginPhaseMinor) / uGridMinorStep;
    vec2 majorCoord = (fragPos3D.xy + uGridOriginPhaseMajor) / uGridMajorStep;
    vec2 wcsPos = fragPos3D.xy + uGridWcsOriginOffset;
    float minorPixelSpacing = 1.0 / max(
        max(fwidth(minorCoord.x), fwidth(minorCoord.y)),
        1e-6);
    float minorDensityFade = smoothstep(2.5, 6.0, minorPixelSpacing);
    float majorRatio = max(uGridMajorStep / max(uGridMinorStep, 1e-6), 1.0);
    float majorDensityFade = smoothstep(2.0, 5.0, minorPixelSpacing * majorRatio);
    float minorAlpha = gridLineAlpha(minorCoord) * minorDensityFade;
    float majorAlpha = gridLineAlpha(majorCoord) * majorDensityFade;
    float axisXAlpha = 1.0 - min(abs(wcsPos.y) / max(fwidth(fragPos3D.y) * 1.5, 1e-6), 1.0);
    float axisYAlpha = 1.0 - min(abs(wcsPos.x) / max(fwidth(fragPos3D.x) * 1.5, 1e-6), 1.0);

    vec3 color = mix(uGridMinorColor, uGridMajorColor, smoothstep(0.05, 0.6, majorAlpha));
    float alpha = max(minorAlpha * 0.22, majorAlpha * 0.52);

    // AutoCAD-style colored WCS axes: X is red, Y is green.
    if (axisXAlpha > 0.0) {
        color = mix(color, uGridXAxisColor, axisXAlpha);
        alpha = max(alpha, axisXAlpha * 0.8);
    }
    if (axisYAlpha > 0.0) {
        color = mix(color, uGridYAxisColor, axisYAlpha);
        alpha = max(alpha, axisYAlpha * 0.8);
    }

    fragColor = vec4(color, alpha * fading);

    if (fragColor.a <= 0.01) discard;
}
";

        public GraphicsPipelineGrid3D()
        {
            ShaderType[] shaderTypes = new ShaderType[] { ShaderType.VertexShader, ShaderType.FragmentShader };
            string[] shaderCodes = new string[] { VertexShaderSource, FragmentShaderSource };
            Program = CreateProgram(shaderTypes, shaderCodes);
        }

        public void ApplyGridStyle(GridScale scale, GridPalette palette, Vec3d originOffset = default)
        {
            if (_minorStepLocation == int.MinValue)
            {
                _minorStepLocation = GL.GetUniformLocation(Program, "uGridMinorStep");
                _majorStepLocation = GL.GetUniformLocation(Program, "uGridMajorStep");
                _minorColorLocation = GL.GetUniformLocation(Program, "uGridMinorColor");
                _majorColorLocation = GL.GetUniformLocation(Program, "uGridMajorColor");
                _xAxisColorLocation = GL.GetUniformLocation(Program, "uGridXAxisColor");
                _yAxisColorLocation = GL.GetUniformLocation(Program, "uGridYAxisColor");
                _originPhaseMinorLocation = GL.GetUniformLocation(Program, "uGridOriginPhaseMinor");
                _originPhaseMajorLocation = GL.GetUniformLocation(Program, "uGridOriginPhaseMajor");
                _wcsOriginOffsetLocation = GL.GetUniformLocation(Program, "uGridWcsOriginOffset");
            }

            static float WrapPhase(double coord, double step)
            {
                if (!double.IsFinite(step) || step <= 0.0)
                    return 0f;
                var rem = coord % step;
                if (rem < 0.0)
                    rem += step;
                return (float)rem;
            }

            if (_minorStepLocation >= 0)
                GL.Uniform1(_minorStepLocation, scale.MinorStep);
            if (_majorStepLocation >= 0)
                GL.Uniform1(_majorStepLocation, scale.MajorStep);
            if (_originPhaseMinorLocation >= 0)
                GL.Uniform2(_originPhaseMinorLocation, WrapPhase(originOffset.X, scale.MinorStep), WrapPhase(originOffset.Y, scale.MinorStep));
            if (_originPhaseMajorLocation >= 0)
                GL.Uniform2(_originPhaseMajorLocation, WrapPhase(originOffset.X, scale.MajorStep), WrapPhase(originOffset.Y, scale.MajorStep));
            if (_wcsOriginOffsetLocation >= 0)
                GL.Uniform2(_wcsOriginOffsetLocation, (float)originOffset.X, (float)originOffset.Y);
            ApplyColor(_minorColorLocation, palette.Minor);
            ApplyColor(_majorColorLocation, palette.Major);
            ApplyColor(_xAxisColorLocation, palette.XAxis);
            ApplyColor(_yAxisColorLocation, palette.YAxis);
        }

        private static void ApplyColor(int location, OpenTK.Mathematics.Vector3 color)
        {
            if (location >= 0)
                GL.Uniform3(location, color.X, color.Y, color.Z);
        }
    }
}


