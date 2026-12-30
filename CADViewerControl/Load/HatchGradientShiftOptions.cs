// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
namespace CadViewer3D.Load
{
    /// <summary>
    /// Controls radial HATCH gradient placement and optional color-transition shaping.
    /// </summary>
    /// <remarks>
    /// Verified against AutoCAD 2026 across all 9 standard gradient profiles:
    /// group code 461 (<c>shift</c>) switches between the unshifted (<c>shift &lt;= 1e-8</c>)
    /// and shifted definitions; spherical gradients (<c>SPHERICAL</c>, <c>INVSPHERICAL</c>)
    /// use an isotropic bounding square and shift from <c>(CenteredPosition, CenteredPosition)</c>
    /// to <c>(CenteredPosition - MaximumOffsetFraction, CenteredPosition + MaximumOffsetFraction)</c>,
    /// while hemispherical gradients (<c>HEMISPHERICAL</c>, <c>INVHEMISPHERICAL</c>) shift from
    /// <c>(CenteredPosition, 0)</c> to <c>(0, 0)</c>. The default radial curve follows
    /// <c>1 - cos(pi/2 * r)</c>. When custom non-default <see cref="RadialStartTangent"/> or
    /// <see cref="RadialEndTangent"/> values are provided, they shape that radial progress
    /// through a cubic Hermite curve.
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

        /// <summary>Creates a new <see cref="HatchGradientShiftOptions"/> with default radial Hermite tangents.</summary>
        /// <param name="centeredPosition">Normalized unshifted center position in [0, 1].</param>
        /// <param name="maximumOffsetFraction">Maximum normalized offset when DXF shift equals 1.</param>
        public HatchGradientShiftOptions(
            double centeredPosition = 0.5,
            double maximumOffsetFraction = 0.25)
            : this(centeredPosition, maximumOffsetFraction, 2.25, 0)
        {
        }

        /// <summary>Creates a new <see cref="HatchGradientShiftOptions"/> with custom radial Hermite tangents.</summary>
        /// <param name="centeredPosition">Normalized unshifted center position in [0, 1].</param>
        /// <param name="maximumOffsetFraction">Maximum normalized offset when DXF shift equals 1.</param>
        /// <param name="radialStartTangent">Cubic Hermite tangent at the gradient center.</param>
        /// <param name="radialEndTangent">Cubic Hermite tangent at the gradient edge.</param>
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
