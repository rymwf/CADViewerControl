// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
namespace CadViewer3D
{
    /// <summary>Double-precision 3D world-space coordinate used by the host API.</summary>
    /// <param name="X">World X coordinate.</param>
    /// <param name="Y">World Y coordinate.</param>
    /// <param name="Z">World Z coordinate.</param>
    public readonly record struct ViewerPoint3D(double X, double Y, double Z);

    /// <summary>Standard AutoCAD-style orthographic/3D viewing orientations (right-handed, Z-up WCS).</summary>
    public enum StandardView
    {
        /// <summary>Plan view looking down the -Z axis.</summary>
        Top,
        /// <summary>Bottom view looking up the +Z axis.</summary>
        Bottom,
        /// <summary>Front elevation looking along +Y.</summary>
        Front,
        /// <summary>Back elevation looking along -Y.</summary>
        Back,
        /// <summary>Left elevation looking along +X.</summary>
        Left,
        /// <summary>Right elevation looking along -X.</summary>
        Right,
        /// <summary>Southwest isometric view (eye at -X, -Y, +Z).</summary>
        IsometricSW,
        /// <summary>Southeast isometric view (eye at +X, -Y, +Z).</summary>
        IsometricSE,
        /// <summary>Northeast isometric view (eye at +X, +Y, +Z).</summary>
        IsometricNE,
        /// <summary>Northwest isometric view (eye at -X, +Y, +Z).</summary>
        IsometricNW
    }

    /// <summary>Serializable snapshot of the active camera state in world coordinates.</summary>
    /// <param name="Target">World-space camera focus target.</param>
    /// <param name="Distance">Distance from <paramref name="Target"/> to the eye along the view axis.</param>
    /// <param name="RotationX">Orientation quaternion X component.</param>
    /// <param name="RotationY">Orientation quaternion Y component.</param>
    /// <param name="RotationZ">Orientation quaternion Z component.</param>
    /// <param name="RotationW">Orientation quaternion W component.</param>
    /// <param name="IsOrtho">Whether orthographic projection is active.</param>
    /// <param name="OrthoScale">World units per pixel in orthographic projection.</param>
    /// <param name="FieldOfViewDegrees">Vertical field of view in degrees for perspective projection.</param>
    public sealed record ViewerCameraState(
        ViewerPoint3D Target,
        double Distance,
        double RotationX,
        double RotationY,
        double RotationZ,
        double RotationW,
        bool IsOrtho,
        double OrthoScale,
        double FieldOfViewDegrees);
}
