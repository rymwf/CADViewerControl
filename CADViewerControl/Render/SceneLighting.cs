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
    // AutoCAD 2026 default "Two distant lights" follow the camera. Directions are in
    // camera space (+X right, +Y up, +Z toward viewer) and were calibrated from the
    // sample.dxf sphere screenshot with the two-light Phong model.
    private static readonly Vec3 DefaultLight1CameraSpace = new(-0.582899f, 0.496914f, 0.642888f);
    private static readonly Vec3 DefaultLight2CameraSpace = new(0.872680f, -0.347271f, 0.343268f);
    private const float DefaultLight1Intensity = 0.582f;
    private const float DefaultLight2Intensity = 0.356f;
    private const float DefaultAmbientColorFallback = 0.2f;

    private Vector4[] gpuData = [];
    private int gpuDataLength;
    private Matrix4 lastCameraWorld;
    private bool hasGpuData;
    private int revision;

    internal bool DefaultLightingEnabled { get; set; } = true;
    internal bool UseTwoDefaultLights { get; set; } = true;
    // Missing viewport color uses the default light rig; explicit black means zero.
    internal Vec3? AmbientColor { get; set; }
    internal int LightingUnits { get; set; } = 2;
    internal List<SceneLight> Lights { get; } = [];
    internal int GpuLightCount { get; private set; }
    internal int Revision => revision;

    internal static bool HasSameOrientation(in Matrix4 left, in Matrix4 right) =>
        left.Row0.X == right.Row0.X && left.Row0.Y == right.Row0.Y && left.Row0.Z == right.Row0.Z &&
        left.Row1.X == right.Row1.X && left.Row1.Y == right.Row1.Y && left.Row1.Z == right.Row1.Z &&
        left.Row2.X == right.Row2.X && left.Row2.Y == right.Row2.Y && left.Row2.Z == right.Row2.Z;

    internal ReadOnlySpan<Vector4> GetGpuData(Matrix4 cameraWorld)
    {
        if (hasGpuData && (!DefaultLightingEnabled || HasSameOrientation(cameraWorld, lastCameraWorld)))
            return gpuData.AsSpan(0, gpuDataLength);

        var defaultCount = DefaultLightingEnabled ? (UseTwoDefaultLights ? 2 : 1) : 0;
        var ambientColor = AmbientColor ?? new Vec3(DefaultAmbientColorFallback);
        var ambientIntensity = DefaultLightingEnabled ? 1.0f : AmbientColor.HasValue ? 0.15f : 0f;
        var sceneLightCount = Lights.Count;
        var requiredLength = 2 + (defaultCount + sceneLightCount) * 4;
        if (gpuData.Length < requiredLength)
            gpuData = new Vector4[requiredLength];
        gpuData[0] = new Vector4(OpenTkAdapter.ToOpenTk(ambientColor), ambientIntensity);

        GpuLightCount = defaultCount + sceneLightCount;
        gpuData[1] = new Vector4(GpuLightCount, defaultCount, LightingUnits, 0f);
        var index = 2;
        if (DefaultLightingEnabled)
        {
            if (UseTwoDefaultLights)
            {
                AddDistantLight(ref index, TransformDirection(DefaultLight1CameraSpace, cameraWorld), DefaultLight1Intensity);
                AddDistantLight(ref index, TransformDirection(DefaultLight2CameraSpace, cameraWorld), DefaultLight2Intensity);
            }
            else
            {
                AddDistantLight(ref index, TransformDirection(DefaultLight1CameraSpace, cameraWorld), 0.65f);
            }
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
        gpuDataLength = index;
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
