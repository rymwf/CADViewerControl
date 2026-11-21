namespace CadViewer3D.Load
{
    /// <summary>
    /// Controls the normalized center offset used to render shifted radial HATCH gradients.
    /// </summary>
    /// <remarks>
    /// For group code 461 value <c>shift</c>, the center is placed at
    /// <c>(CenteredPosition - MaximumOffsetFraction * shift, CenteredPosition + MaximumOffsetFraction * shift)</c>
    /// in the texture's normalized coordinates. The defaults use the configurable approximation
    /// <c>0.5 - 0.45 * shift</c> on X and mirror that offset upward on Y. This rendering formula
    /// has not been verified against AutoCAD.
    /// </remarks>
    public sealed class HatchGradientShiftOptions
    {
        /// <summary>The default center position and maximum offset fraction.</summary>
        public static HatchGradientShiftOptions Default { get; } = new();

        /// <summary>The normalized position used for both axes when the DXF shift is zero.</summary>
        public double CenteredPosition { get; }

        /// <summary>The maximum normalized offset on each axis when the DXF shift is one.</summary>
        public double MaximumOffsetFraction { get; }

        public HatchGradientShiftOptions(
            double centeredPosition = 0.5,
            double maximumOffsetFraction = 0.45)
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

            CenteredPosition = centeredPosition;
            MaximumOffsetFraction = maximumOffsetFraction;
        }
    }
}
