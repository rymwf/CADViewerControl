namespace CadViewer3D.Load
{
    internal readonly record struct HatchGradientTextureKey(
        string Name,
        uint FirstColor,
        uint SecondColor,
        double Shift,
        double CenteredPosition,
        double MaximumOffsetFraction,
        double RadialStartTangent,
        double RadialEndTangent);
}
