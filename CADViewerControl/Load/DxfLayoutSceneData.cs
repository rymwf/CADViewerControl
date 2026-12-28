// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using CadViewer3D.Scene;

namespace CadViewer3D.Load
{
    internal readonly record struct DxfGridSettings(
        bool Enabled,
        float SpacingX,
        float SpacingY,
        int MajorFrequency,
        bool Adaptive,
        bool DisplayBeyondLimits,
        bool Subdivide);

    internal sealed record DxfActiveViewportData(
        float ViewCenterX,
        float ViewCenterY,
        float ViewHeight,
        float AspectRatio,
        float TargetX,
        float TargetY,
        float TargetZ,
        float DirectionX,
        float DirectionY,
        float DirectionZ,
        float TwistAngle,
        float LensLength,
        bool IsPerspective,
        ACadSharp.RenderMode RenderMode,
        VisualStyle? VisualStyle = null);

    internal sealed record DxfViewportData(
        float CenterX,
        float CenterY,
        float Width,
        float Height,
        float ViewCenterX,
        float ViewCenterY,
        float ViewHeight,
        float TargetX,
        float TargetY,
        float TargetZ,
        float DirectionX,
        float DirectionY,
        float DirectionZ,
        float TwistAngle,
        float LensLength,
        bool IsPerspective,
        bool IsClipped,
        ACadSharp.RenderMode RenderMode,
        IReadOnlySet<string> FrozenLayers,
        DxfGridSettings Grid = default,
        VisualStyle? VisualStyle = null);

    internal sealed record DxfLayoutSceneData(
        string Name,
        int TabOrder,
        CadViewer3D.Scene.Scene PaperScene,
        CadViewer3D.Scene.Scene? PaperSheetScene,
        CadViewer3D.Scene.Scene ViewportBorderScene,
        AABB PaperBounds,
        AABB PaperSheet,
        DxfGridSettings PaperGrid,
        IReadOnlyList<DxfViewportData> Viewports)
    {
        internal bool IsInitiallyActive { get; init; }
    }
}
