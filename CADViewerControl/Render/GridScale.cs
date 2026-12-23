// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using OpenTK.Mathematics;
using CadViewer3D.Camera;
using CadViewer3D.Mathematics;
using CameraType = CadViewer3D.Camera.Camera;

namespace CadViewer3D.Render;

/// <summary>
/// Screen-space scale for the adaptive drawing grid.
/// </summary>
internal readonly record struct GridScale(float MinorStep, float MajorStep)
{
    public const float MajorSubdivisions = 5f;
    private const float TargetMinorPixels = 12f;

    public static GridScale ForCamera(CameraType camera) =>
        ForCamera(camera, 0f, 0f, (int)MajorSubdivisions, adaptive: true);

    public static GridScale ForCamera(
        CameraType camera,
        float spacingX,
        float spacingY,
        int majorFrequency,
        bool adaptive)
    {
        var major = Math.Max(majorFrequency, 1);
        var spacing = spacingX > 0f && float.IsFinite(spacingX)
            ? spacingX
            : spacingY > 0f && float.IsFinite(spacingY)
                ? spacingY
                : 0f;
        if (!adaptive && spacing > 0f)
            return new GridScale(spacing, spacing * major);

        var worldUnitsPerPixel = camera.IsOrtho
            ? camera.OrthoScale
            : PerspectiveWorldUnitsPerPixel(camera);
        var scale = FromWorldUnitsPerPixel(worldUnitsPerPixel);
        return new GridScale(scale.MinorStep, scale.MinorStep * major);
    }

    public static GridScale FromWorldUnitsPerPixel(float worldUnitsPerPixel)
    {
        if (!float.IsFinite(worldUnitsPerPixel) || worldUnitsPerPixel <= 0f)
            worldUnitsPerPixel = 1f;

        // Keep a minor line close to twelve pixels apart, then snap to the
        // familiar 1/2/5 decade sequence used by CAD drawing scales. This
        // keeps the world-space phase stable while zooming.
        var rawStep = Math.Clamp(worldUnitsPerPixel * TargetMinorPixels, 1e-8f, 1e20f);
        var exponent = MathF.Floor(MathF.Log10(rawStep));
        var decade = MathF.Pow(10f, exponent);
        var normalized = rawStep / decade;
        var factor = normalized < 1.5f
            ? 1f
            : normalized < 3.5f
                ? 2f
                : normalized < 7.5f
                    ? 5f
                    : 10f;

        var minorStep = MathF.Max(decade * factor, float.Epsilon);
        return new GridScale(minorStep, minorStep * MajorSubdivisions);
    }

    private static float PerspectiveWorldUnitsPerPixel(CameraType camera)
    {
        if (camera.Height <= 0)
            return 1f;

        var cameraWorld = camera.LocalTransform.GetMatrix() * camera.ParentTransform.GetMatrix();
        var cameraPosition = Vector3.TransformPosition(Vector3.Zero, cameraWorld);
        var forward = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, cameraWorld));
        var forwardZ = MathF.Abs(forward.Z);
        if (!float.IsFinite(forwardZ) || forwardZ < 0.05f)
            return MathF.Max(camera.OrthoScale, 1f);

        // The grid is the WCS XY plane. Estimate its center footprint from
        // the center ray; this is the perspective equivalent of OrthoScale.
        var planeDistance = MathF.Abs(cameraPosition.Z / forward.Z);
        if (!float.IsFinite(planeDistance))
            return MathF.Max(camera.OrthoScale, 1f);

        planeDistance = Math.Clamp(planeDistance, camera.ZNear, camera.ZFar);
        return MathF.Max(
            2f * planeDistance * MathF.Tan(Common.Deg2Rad(camera.Fovy) * 0.5f) / camera.Height,
            1e-6f);
    }
}

internal readonly record struct GridPalette(
    Vector3 Minor,
    Vector3 Major,
    Vector3 XAxis,
    Vector3 YAxis)
{
    public static GridPalette ForBackground(System.Windows.Media.Color background)
    {
        static float Linear(byte channel)
        {
            var value = channel / 255f;
            return value <= 0.04045f
                ? value / 12.92f
                : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);
        }

        var luminance = 0.2126f * Linear(background.R)
            + 0.7152f * Linear(background.G)
            + 0.0722f * Linear(background.B);

        return luminance >= 0.18f
            ? new GridPalette(
                new Vector3(0.38f),
                new Vector3(0.22f),
                new Vector3(0.68f, 0.10f, 0.08f),
                new Vector3(0.06f, 0.46f, 0.14f))
            : new GridPalette(
                new Vector3(0.58f),
                new Vector3(0.78f),
                new Vector3(0.92f, 0.24f, 0.22f),
                new Vector3(0.22f, 0.84f, 0.32f));
    }
}
