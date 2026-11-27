// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using OpenTK.Mathematics;
using CadViewer3D.Mathematics;

namespace CadViewer3D.Render;

internal enum SceneLightType
{
    Distant = 1,
    Point = 2,
    Spot = 3,
}

internal enum SceneLightAttenuation
{
    None = 0,
    InverseLinear = 1,
    InverseSquare = 2,
}

internal readonly record struct SceneLight(
    SceneLightType Type,
    Vec3 Position,
    Vec3 Target,
    Vec3 Color,
    float Intensity,
    SceneLightAttenuation Attenuation,
    bool UseAttenuationLimits,
    float AttenuationStart,
    float AttenuationEnd,
    float HotspotRadians,
    float FalloffRadians);

/// <summary>DXF viewport lighting and standard LIGHT entities for Realistic shading.</summary>
internal sealed class SceneLighting
{
    private Vector4[] gpuData = [];
    private Matrix4 lastCameraWorld;
    private bool hasGpuData;
    private int revision;

    internal bool DefaultLightingEnabled { get; set; } = true;
    internal bool UseTwoDefaultLights { get; set; } = true;
    internal Vec3 AmbientColor { get; set; }
    internal int LightingUnits { get; set; } = 2;
    internal List<SceneLight> Lights { get; } = [];
    internal int GpuLightCount { get; private set; }
    internal int Revision => revision;

    internal ReadOnlySpan<Vector4> GetGpuData(Matrix4 cameraWorld)
    {
        if (hasGpuData && cameraWorld == lastCameraWorld)
            return gpuData;

        var defaultCount = DefaultLightingEnabled ? (UseTwoDefaultLights ? 2 : 1) : 0;
        var ambientColor = AmbientColor == Vec3.Zero ? Vec3.One : AmbientColor;
        var ambientIntensity = DefaultLightingEnabled ? 0.35f : AmbientColor == Vec3.Zero ? 0f : 0.15f;
        var sceneLightCount = Lights.Count;
        gpuData = new Vector4[2 + (defaultCount + sceneLightCount) * 4];
        gpuData[0] = new Vector4(OpenTkAdapter.ToOpenTk(ambientColor), ambientIntensity);

        GpuLightCount = defaultCount + sceneLightCount;
        gpuData[1] = new Vector4(GpuLightCount, defaultCount, LightingUnits, 0f);
        var index = 2;
        if (DefaultLightingEnabled)
        {
            AddDistantLight(ref index, TransformDirection(new Vec3(0.35f, 0.55f, 0.75f), cameraWorld), 0.65f / defaultCount);
            if (UseTwoDefaultLights)
                AddDistantLight(ref index, TransformDirection(new Vec3(-0.35f, 0.55f, 0.75f), cameraWorld), 0.65f / defaultCount);
        }

        for (var lightIndex = 0; lightIndex < sceneLightCount; lightIndex++)
        {
            var light = Lights[lightIndex];
            var direction = light.Type is SceneLightType.Distant or SceneLightType.Spot
                ? NormalizeOrZero(ToOpenTk(light.Target - light.Position))
                : Vector3.Zero;
            gpuData[index++] = new Vector4(OpenTkAdapter.ToOpenTk(light.Position), (float)light.Type);
            gpuData[index++] = new Vector4(direction, light.Intensity);
            var attenuation = (float)light.Attenuation + (light.UseAttenuationLimits ? 4f : 0f);
            gpuData[index++] = new Vector4(OpenTkAdapter.ToOpenTk(light.Color), attenuation);
            gpuData[index++] = new Vector4(
                MathF.Cos(light.HotspotRadians),
                MathF.Cos(light.FalloffRadians),
                light.UseAttenuationLimits ? light.AttenuationStart : 0f,
                light.UseAttenuationLimits ? light.AttenuationEnd : 0f);
        }

        lastCameraWorld = cameraWorld;
        hasGpuData = true;
        revision++;
        return gpuData.AsSpan(0, index);
    }

    private void AddDistantLight(ref int index, Vector3 directionToLight, float intensity)
    {
        gpuData[index++] = new Vector4(directionToLight, 0f);
        gpuData[index++] = new Vector4(Vector3.Zero, intensity);
        gpuData[index++] = new Vector4(Vector3.One, (float)SceneLightAttenuation.None);
        gpuData[index++] = Vector4.Zero;
    }

    private static Vector3 TransformDirection(Vec3 direction, Matrix4 transform)
    {
        var transformed = Vector3.TransformNormal(OpenTkAdapter.ToOpenTk(direction), transform);
        return NormalizeOrZero(transformed);
    }

    private static Vector3 ToOpenTk(Vec3 value) => OpenTkAdapter.ToOpenTk(value);

    private static Vector3 NormalizeOrZero(Vector3 value) =>
        value.LengthSquared > 1e-12f ? Vector3.Normalize(value) : Vector3.Zero;
}