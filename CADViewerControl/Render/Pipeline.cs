using System.Configuration;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using OpenTK.Graphics.OpenGL;

using CadViewer3D.Mathematics;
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

    internal class Pipeline
    {
        protected int Program = 0;

        protected int _id = 0;

        ~Pipeline()
        {
            if (Program > 0)
                GL.DeleteProgram(Program);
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
                Debug.WriteLine($"Vertex shader compile error: {log}");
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
                Debug.WriteLine($"Program link error: {log}");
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
        Texture,
        Grid3D,
        VertexColor, // legacy, reachable via GetPipeline<T> only
        Phong,       // legacy
    }

    class PipelineManager
    {
        static readonly Dictionary<PipelineKind, Pipeline> pipelines = [];
        static readonly Dictionary<Type, PipelineKind> typeToKind = new()
        {
            [typeof(GraphicsPipelineContinuous)] = PipelineKind.Continuous,
            [typeof(GraphicsPipelineTexture)] = PipelineKind.Texture,
            [typeof(GraphicsPipelineGrid3D)] = PipelineKind.Grid3D,
            [typeof(GraphicsPipelineVertexColor)] = PipelineKind.VertexColor,
            [typeof(GraphicsPipelinePhong)] = PipelineKind.Phong,
        };

        /// <summary>0 = flat color, 1 = simple Lambert lighting.</summary>
        public static int ShadingMode { get; set; }

        /// <summary>
        /// Mesh draw-path selection. CPU tessellation currently owns dashed geometry,
        /// so all LineTypes share Continuous/Texture; future GPU linetypes branch here.
        /// </summary>
        static PipelineKind SelectMeshPipeline(LineType lineType, PrimitiveType primitiveType, bool textured)
        {
            _ = lineType;
            _ = primitiveType;
            return textured ? PipelineKind.Texture : PipelineKind.Continuous;
        }

        static Pipeline GetOrCreate(PipelineKind kind)
        {
            if (pipelines.TryGetValue(kind, out var existing))
                return existing;

            Pipeline created = kind switch
            {
                PipelineKind.Continuous => new GraphicsPipelineContinuous(),
                PipelineKind.Texture => new GraphicsPipelineTexture(),
                PipelineKind.Grid3D => new GraphicsPipelineGrid3D(),
                PipelineKind.VertexColor => new GraphicsPipelineVertexColor(),
                PipelineKind.Phong => new GraphicsPipelinePhong(),
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
            };
            pipelines[kind] = created;
            return created;
        }

        public static T GetPipeline<T>() where T : Pipeline, new()
        {
            if (!typeToKind.TryGetValue(typeof(T), out var kind))
                throw new InvalidOperationException($"No PipelineKind registered for {typeof(T).Name}.");
            return (T)GetOrCreate(kind);
        }

        public static GraphicsPipeline GetPipeline(LineType lineType, PrimitiveType primitiveType)
        {
            return GetPipeline(lineType, primitiveType, false);
        }

        public static GraphicsPipeline GetPipeline(LineType lineType, PrimitiveType primitiveType, bool textured)
        {
            var kind = SelectMeshPipeline(lineType, primitiveType, textured);
            return (GraphicsPipeline)GetOrCreate(kind);
        }
    }
    class GraphicsPipeline : Pipeline
    {
        protected int vao = GL.GenVertexArray();
        protected List<VertexInputAttributeDescription> vertexInputAttributes = [];
        private int _shadingModeLocation = int.MinValue;

        ~GraphicsPipeline()
        {
            GL.DeleteVertexArray(vao);
        }

        public override void Bind()
        {
            base.Bind();
            GL.BindVertexArray(vao);
        }

        public void SetShadingMode(int mode)
        {
            if (_shadingModeLocation == int.MinValue)
                _shadingModeLocation = GL.GetUniformLocation(Program, "uShadingMode");
            if (_shadingModeLocation >= 0)
                GL.Uniform1(_shadingModeLocation, mode);
        }

        public void Bind(int[] vbos)
        {
            base.Bind();
            GL.BindVertexArray(vao);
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

            SetShadingMode(PipelineManager.ShadingMode);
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

layout(binding=0) uniform UBOCamera
{
    mat4 viewProj;
};

void main()
{
    gl_Position = viewProj*vec4(vPosition, 1);
    vsColor= unpackUnorm4x8(vInstanceAttribute.x);
    vsNormal = vNormal;
}
";

        private static readonly string FragmentShaderSource =
@"#version 450 core

layout(location=0) out vec4 oColor;

layout(location=0) in vec4 vsColor;
layout(location=1) in vec3 vsNormal;

uniform int uShadingMode;

void main()
{
    vec3 color = vsColor.rgb;
    if (uShadingMode == 1)
    {
        float nLen = length(vsNormal);
        float lit = 1.0;
        if (nLen > 1e-4)
        {
            vec3 N = vsNormal / nLen;
            vec3 L = normalize(vec3(0.35, 0.55, 0.75));
            lit = 0.35 + 0.65 * max(dot(N, L), 0.0);
        }
        color *= lit;
    }
    oColor = vec4(color, vsColor.a);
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

layout(binding=0) uniform UBOCamera
{
    mat4 viewProj;
};

void main()
{
    gl_Position = viewProj * vec4(vPosition, 1);
    vsColor = unpackUnorm4x8(vInstanceAttribute.x);
    vsTexCoord = vTexCoord;
    vsNormal = vNormal;
}
";

        private static readonly string FragmentShaderSource =
@"#version 450 core

layout(location=0) out vec4 oColor;
layout(location=0) in vec4 vsColor;
layout(location=1) in vec2 vsTexCoord;
layout(location=2) in vec3 vsNormal;
layout(binding=0) uniform sampler2D imageTexture;

uniform int uShadingMode;

void main()
{
    vec4 color = texture(imageTexture, vsTexCoord) * vsColor;
    if (color.a <= 0.001)
        discard;
    if (uShadingMode == 1)
    {
        float nLen = length(vsNormal);
        float lit = 1.0;
        if (nLen > 1e-4)
        {
            vec3 N = vsNormal / nLen;
            vec3 L = normalize(vec3(0.35, 0.55, 0.75));
            lit = 0.35 + 0.65 * max(dot(N, L), 0.0);
        }
        color.rgb *= lit;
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

layout(binding=0) uniform UBOCamera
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

layout(binding=0) uniform UBOCamera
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

layout(binding=0) uniform UBOLightDirectional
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

    class GraphicsPipelineGrid3D : GraphicsPipeline
    {
        private static readonly string VertexShaderSource =
            @"#version 450
uniform UBOCamera {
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

uniform UBOCamera {
    mat4 _viewProj;
    mat4 _viewProjInv;
    vec3 _eyePos;
    float _viewportWidth;
    float _near;
    float _far;
    int _isOrtho;
    float _orthoScale;
};

vec4 grid(vec3 fragPos3D, float scale) {
    vec2 coord = fragPos3D.xy * scale; // use the scale variable to set the distance between the lines
    vec2 derivative = fwidth(coord);
    vec2 grid = abs(fract(coord - 0.5) - 0.5) / derivative;
    float line = min(grid.x, grid.y);
    float minimumz = min(derivative.y, 1);
    float minimumx = min(derivative.x, 1);

    vec4 color = vec4(0.2, 0.2, 0.2, 1.0 - min(line, 1.0));

    // y axis
    float cx=1.*minimumx;
    float cz=1.*minimumz;
    if(coord.x > -cx && coord.x < cx)
        color.y = 1.0;
    // x axis
    if(coord.y > -cz && coord.y < cz)
        color.x = 1.0;
    return color;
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
    //
    float t = -nearPoint.z / (farPoint.z - nearPoint.z);
    if (t <= 0) discard;

    vec3 fragPos3D = nearPoint + t * (farPoint - nearPoint);

    gl_FragDepth = computeDepth(fragPos3D);

    float linearDepth = computeLinearDepth(fragPos3D);
    float fading = max(0, (0.5 - linearDepth));

    float c=1.;
    if(_isOrtho==1)
        c=.02/(floor(_orthoScale)+1);
    else
        c=0.1/abs(floor(_eyePos.z*0.01)+.1);

    fragColor = grid(fragPos3D, c);//  + grid(fragPos3D, 1);// * float(t > 0);
    fragColor.a *= fading;

    if (fragColor.a <= 0.01) discard;
}
";

        public GraphicsPipelineGrid3D()
        {
            ShaderType[] shaderTypes = new ShaderType[] { ShaderType.VertexShader, ShaderType.FragmentShader };
            string[] shaderCodes = new string[] { VertexShaderSource, FragmentShaderSource };
            Program = CreateProgram(shaderTypes, shaderCodes);
        }
    }
}


