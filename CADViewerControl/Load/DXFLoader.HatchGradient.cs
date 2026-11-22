using ACadSharp.Entities;
using CadViewer3D.Scene;
using SceneGraph = CadViewer3D.Scene.Scene;

namespace CadViewer3D.Load
{
    internal static partial class DXFLoader
    {
        private const int HatchGradientTextureSize = 256;

        private readonly record struct HatchGradientTextureKey(
            string Name,
            uint FirstColor,
            uint SecondColor,
            double Shift,
            double CenteredPosition,
            double MaximumOffsetFraction,
            double RadialStartTangent,
            double RadialEndTangent);

        private static bool TryGetHatchGradientTexture(
            SceneGraph scene,
            LoadContext context,
            HatchGradientPattern gradient,
            out int textureIndex,
            out string unsupported)
        {
            textureIndex = -1;
            var profile = (gradient.Name ?? string.Empty).Trim().ToUpperInvariant();
            if (profile is not ("HEMISPHERICAL" or "INVSPHERICAL"))
            {
                unsupported = $"the '{profile}' profile is not supported";
                return false;
            }

            if (!double.IsFinite(gradient.Angle) || !double.IsFinite(gradient.Shift) ||
                gradient.Shift < 0 || gradient.Shift > 1 ||
                gradient.Colors.Count != 2 ||
                gradient.Colors[0].Value != 0 ||
                gradient.Colors[1].Value != 1)
            {
                unsupported = "its angle, shift, or color stops are invalid";
                return false;
            }

            var first = PackRgb(gradient.Colors[0].Color);
            var second = PackRgb(gradient.Colors[1].Color);
            var shiftOptions = context.GradientShiftOptions;
            var key = new HatchGradientTextureKey(
                profile,
                first,
                second,
                gradient.Shift,
                shiftOptions.CenteredPosition,
                shiftOptions.MaximumOffsetFraction,
                shiftOptions.RadialStartTangent,
                shiftOptions.RadialEndTangent);
            if (context.HatchGradientTextureIndexes.TryGetValue(key, out textureIndex))
            {
                unsupported = string.Empty;
                return true;
            }

            var pixels = GenerateHatchGradientPixels(
                profile,
                gradient.Colors[0].Color,
                gradient.Colors[1].Color,
                gradient.Shift,
                shiftOptions);
            textureIndex = scene.ImageTextures.Count;
            scene.ImageTextures.Add(new SceneImageTexture(HatchGradientTextureSize, HatchGradientTextureSize, pixels));
            context.HatchGradientTextureIndexes.Add(key, textureIndex);
            unsupported = string.Empty;
            return true;
        }

        private static uint PackRgb(ACadSharp.Color color) =>
            (uint)(color.R << 16 | color.G << 8 | color.B);

        private static byte[] GenerateHatchGradientPixels(
            string profile,
            ACadSharp.Color first,
            ACadSharp.Color second,
            double shift,
            HatchGradientShiftOptions shiftOptions)
        {
            var pixels = new byte[HatchGradientTextureSize * HatchGradientTextureSize * 4];
            var shiftDistance = shiftOptions.MaximumOffsetFraction * shift;
            var centerX = shiftOptions.CenteredPosition - shiftDistance;
            var centerY = shiftOptions.CenteredPosition + shiftDistance;
            var normalizedCenterX = centerX * 2 - 1;
            var normalizedCenterY = centerY * 2 - 1;
            for (var y = 0; y < HatchGradientTextureSize; y++)
            {
                var py = (y + 0.5) * (2.0 / HatchGradientTextureSize) - 1 - normalizedCenterY;
                for (var x = 0; x < HatchGradientTextureSize; x++)
                {
                    var px = (x + 0.5) * (2.0 / HatchGradientTextureSize) - 1 - normalizedCenterX;
                    var squaredRadius = Math.Min(1, px * px + py * py);

                    // A unit hemisphere has z = sqrt(1 - x^2 - y^2).
                    // INVSPHERICAL reverses that surface value.
                    var surface = Math.Sqrt(1 - squaredRadius);
                    var radialProgress = 1 - surface;
                    var easedProgress = EvaluateRadialHermite(
                        radialProgress,
                        shiftOptions.RadialStartTangent,
                        shiftOptions.RadialEndTangent);
                    var amount = profile == "HEMISPHERICAL" ? 1 - easedProgress : easedProgress;
                    var offset = (y * HatchGradientTextureSize + x) * 4;
                    pixels[offset] = Interpolate(first.R, second.R, amount);
                    pixels[offset + 1] = Interpolate(first.G, second.G, amount);
                    pixels[offset + 2] = Interpolate(first.B, second.B, amount);
                    pixels[offset + 3] = 255;
                }
            }

            return pixels;
        }

        private static double EvaluateRadialHermite(double progress, double startTangent, double endTangent)
        {
            var t = Math.Clamp(progress, 0, 1);
            var tSquared = t * t;
            var tCubed = tSquared * t;
            var h10 = tCubed - 2 * tSquared + t;
            var h01 = -2 * tCubed + 3 * tSquared;
            var h11 = tCubed - tSquared;
            return Math.Clamp(h10 * startTangent + h01 + h11 * endTangent, 0, 1);
        }

        private static byte Interpolate(byte start, byte end, double amount) =>
            (byte)Math.Clamp((int)Math.Round(start + (end - start) * amount, MidpointRounding.AwayFromZero), 0, 255);
    }
}
