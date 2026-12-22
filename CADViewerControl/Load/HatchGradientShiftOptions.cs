// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
namespace CadViewer3D.Load
{
    /// <summary>
    /// Controls radial HATCH gradient placement and color-transition shaping.
    /// </summary>
    /// <remarks>
    /// For group code 461 value <c>shift</c>, spherical gradients place the center at
    /// <c>(CenteredPosition - MaximumOffsetFraction * shift, CenteredPosition + MaximumOffsetFraction * shift)</c>
    /// and hemispherical gradients shift from <c>(CenteredPosition, 0)</c> by the same
    /// <c>(-MaximumOffsetFraction * shift, +MaximumOffsetFraction * shift)</c> offset in the
    /// gradient's rotated normalized bounding box. The default <c>MaximumOffsetFraction</c> is
    /// <c>0.25</c>, matching the AutoCAD thumbnail of <c>sample.dxf</c> <c>#BD9</c>
    /// (<c>INVSPHERICAL</c>, <c>shift = 1</c>); intermediate shift values and shifted
    /// <c>HEMISPHERICAL</c> placement have not been verified against AutoCAD. Radial color
    /// progress is mapped through a cubic Hermite curve using the configured start and end tangents.
    /// </remarks>
    public sealed class HatchGradientShiftOptions
    {
        /// <summary>The default center position and maximum offset fraction.</summary>
        public static HatchGradientShiftOptions Default { get; } = new();

        /// <summary>The normalized position used for the unshifted horizontal center (and vertical center for spherical gradients) when the DXF shift is zero.</summary>
        public double CenteredPosition { get; }

        /// <summary>The maximum normalized offset on each axis when the DXF shift is one.</summary>
        public double MaximumOffsetFraction { get; }

        /// <summary>
        /// The cubic Hermite tangent at the gradient center, measured against normalized
        /// center-to-edge progress. The default is 2.25.
        /// </summary>
        public double RadialStartTangent { get; }

        /// <summary>
        /// The cubic Hermite tangent at the gradient edge. The default is zero, smoothing the
        /// color transition as it reaches the outer stop.
        /// </summary>
        public double RadialEndTangent { get; }

        public HatchGradientShiftOptions(
            double centeredPosition = 0.5,
            double maximumOffsetFraction = 0.25)
            : this(centeredPosition, maximumOffsetFraction, 2.25, 0)
        {
        }

        public HatchGradientShiftOptions(
            double centeredPosition,
            double maximumOffsetFraction,
            double radialStartTangent,
            double radialEndTangent)
        {
            if (!double.IsFinite(centeredPosition) || centeredPosition < 0 || centeredPosition > 1)
                throw new ArgumentOutOfRangeException(nameof(centeredPosition), centeredPosition,
                    "The centered gradient position must be between zero and one.");

            var maximumAllowedOffset = Math.Min(centeredPosition, 1 - centeredPosition);
            if (!double.IsFinite(maximumOffsetFraction) || maximumOffsetFraction < 0 ||
                maximumOffsetFraction > maximumAllowedOffset)
            {
                throw new ArgumentOutOfRangeException(nameof(maximumOffsetFraction), maximumOffsetFraction,
                    $"The maximum offset fraction must be between zero and {maximumAllowedOffset} for the selected center position.");
            }

            if (!double.IsFinite(radialStartTangent) || radialStartTangent < 0 ||
                !double.IsFinite(radialEndTangent) || radialEndTangent < 0 ||
                radialStartTangent + radialEndTangent > 3)
            {
                throw new ArgumentOutOfRangeException(nameof(radialStartTangent),
                    "Radial Hermite tangents must be finite, nonnegative, and sum to at most three.");
            }

            CenteredPosition = centeredPosition;
            MaximumOffsetFraction = maximumOffsetFraction;
            RadialStartTangent = radialStartTangent;
            RadialEndTangent = radialEndTangent;
        }
    }
}
