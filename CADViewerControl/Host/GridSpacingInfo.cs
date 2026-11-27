// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
namespace CadViewer3D;

/// <summary>Current adaptive grid spacing, in drawing units.</summary>
public readonly record struct GridSpacingInfo(float MinorStep, float MajorStep);
