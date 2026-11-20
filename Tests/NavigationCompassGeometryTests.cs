using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using CadViewer3D.Scene;
using Xunit;

namespace CADViewerControl.Tests;

public sealed class NavigationCompassGeometryTests
{
    [Fact]
    public void BuildCompassCreatesColorCodedPositiveAxesAndArrowheads()
    {
        const float radius = 100f;
        const int segments = 8;
        using var scene = new Scene();

        Scene.BuildCompass(scene, radius, segments);

        Assert.Equal(radius * Scene.CompassAxisArrowTipFraction, scene.CompassArrowTipDistance);
        var layer = Assert.Single(scene.Layers);
        Assert.Equal(6, layer.Drawables.Count);
        Assert.All(layer.Drawables.Take(3), geometry => Assert.Equal(PrimitiveType.LineLoop, geometry.primitiveType));

        var axes = new[]
        {
            (
                Direction: Vector3.UnitX,
                WingDirection: Vector3.UnitY,
                Color: CommonColor(255, 0, 0),
                GeometryIndex: 3),
            (
                Direction: Vector3.UnitY,
                WingDirection: Vector3.UnitZ,
                Color: CommonColor(0, 255, 0),
                GeometryIndex: 4),
            (
                Direction: Vector3.UnitZ,
                WingDirection: Vector3.UnitX,
                Color: CommonColor(0, 0, 255),
                GeometryIndex: 5),
        };

        foreach (var (direction, wingDirection, color, geometryIndex) in axes)
        {
            var mesh = layer.Drawables[geometryIndex];
            Assert.Equal(PrimitiveType.Lines, mesh.primitiveType);
            Assert.Equal(6u, mesh.vertexCount);
            Assert.Equal(color, scene.InstanceAttributes[(int)mesh.firstInstance].Color);

            var start = mesh.vertexOffset;
            var shaftEnd = direction * (radius * Scene.CompassAxisShaftFraction);
            var tip = direction * (radius * Scene.CompassAxisArrowTipFraction);
            var wingOffset = wingDirection * (radius * Scene.CompassAxisArrowWingFraction);

            Assert.Equal(Vector3.Zero, scene.Vertices[start].Position);
            Assert.Equal(shaftEnd, scene.Vertices[start + 1].Position);
            Assert.Equal(shaftEnd - wingOffset, scene.Vertices[start + 2].Position);
            Assert.Equal(tip, scene.Vertices[start + 3].Position);
            Assert.Equal(tip, scene.Vertices[start + 4].Position);
            Assert.Equal(shaftEnd + wingOffset, scene.Vertices[start + 5].Position);
        }
    }

    private static uint CommonColor(int red, int green, int blue) =>
        0xFF000000u | (uint)blue << 16 | (uint)green << 8 | (uint)red;
}
