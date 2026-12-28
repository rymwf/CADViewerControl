// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using Face3D = ACadSharp.Entities.Face3D;
using CadViewer3D.Load;
using CadViewer3D.Mathematics;
using CadViewer3D.Scene;
using CSMath;
using Xunit;

namespace CADViewerControl.Tests;

public sealed class LargeSceneRegressionTests
{
    [Fact]
    public void AppendedDrawOrderRetainsIndependentHierarchicalComponents()
    {
        int[] source = [2, 3];
        var root = new EntityDrawOrderKey(source);
        source[0] = 99;
        var child = root.Append(4);
        var sibling = root.Append(new EntityDrawOrderKey(5, 0));
        Assert.Equal(new[] { 2, 3 }, root.Components);
        Assert.Equal(new[] { 2, 3, 4 }, child.Components);
        Assert.Equal(new[] { 2, 3, 5, 0 }, sibling.Components);
        Assert.True(root.CompareTo(child) < 0 && child.CompareTo(sibling) < 0);
    }

    [Fact]
    public void FacePropertiesAreAnIndependentSnapshotOfTheOriginalDoublePrecisionCorners()
    {
        var face = new Face3D
        {
            FirstCorner = new XYZ(50_000_000, 1.25, -3), SecondCorner = new XYZ(2, 3, 4),
            ThirdCorner = new XYZ(3, 4, 5), FourthCorner = new XYZ(4, 5, 6)
        };
        var properties = EntityPropertyCapture.Capture(face);
        face.FirstCorner = face.SecondCorner = face.ThirdCorner = face.FourthCorner = XYZ.Zero;
        Assert.Equal(new[] { "FirstCorner", "SecondCorner", "ThirdCorner", "FourthCorner" }, properties.Select(p => p.Name));
        Assert.Equal(new[] { "(5E+07, 1.25, -3)", "(2, 3, 4)", "(3, 4, 5)", "(4, 5, 6)" }, properties.Select(p => p.Value));
    }

    [Fact]
    public void CoalescingRelocatesIndexedGeometryWithoutLosingTopologyOrEntityRanges()
    {
        using var scene = new Scene();
        var layer = new Layer("model");
        scene.Layers.Add(layer);
        scene.Vertices.AddRange([new Vertex(-2, 0, 0), new Vertex(-1, 0, 0),
            new Vertex(0, 0, 0), new Vertex(1, 0, 0), new Vertex(0, 1, 0)]);
        scene.InstanceAttributes.AddRange([new InstanceAttribute { Color = 1 }, new InstanceAttribute { Color = 2 }]);
        scene.Indices.AddRange([0, 1, 2]);
        layer.Drawables.Add(new SceneGeometry { primitiveType = GeometryPrimitive.Lines, vertexCount = 2 });
        var entityId = scene.RegisterSceneEntity("AF", "MESH", layer.Name);
        var triangle = new SceneGeometry
        {
            vertexOffset = 2, vertexCount = 3, indexCount = 3, firstInstance = 1,
            primitiveType = GeometryPrimitive.Triangles, HasExplicitEdgeTopology = true,
            ExplicitEdgeIndices = [0, 1, 1, 2], RenderState = new GeometryRenderState { MaterialColor = 123, HasMaterial = true }
        };
        triangle.EntityRanges.Add(new EntityGeometryRange(scene.EntityMappings[entityId], 0, 3, 0, 3));
        layer.Drawables.Add(triangle);

        MeshCoalescer.Coalesce(scene);
        scene.UpdateAABB();
        MeshEdgeBuilder.BuildAll(scene);
        scene.BuildSpatialIndex();
        var relocated = layer.Drawables[0];
        Assert.Same(triangle, relocated);
        Assert.Equal(0, relocated.vertexOffset);
        Assert.Equal(0u, relocated.firstInstance);
        Assert.Equal(2u, scene.InstanceAttributes[0].Color);
        Assert.Equal(123u, relocated.RenderState.MaterialColor);
        Assert.Equal(new ushort[] { 0, 1, 1, 2 }, relocated.ExplicitEdgeIndices);
        Assert.Equal(4u, relocated.edgeIndexCount);
        Assert.Equal(Vec3.Zero, relocated.AABB.Min);
        Assert.Equal(new Vec3(1, 1, 0), relocated.AABB.Max);
        Assert.Same(Assert.Single(relocated.EntityRanges), Assert.Single(scene.EntityMappings[entityId].GeometryRanges));
        Assert.True(scene.TryPickEntity(new Vec3(0.2f, 0.2f, 2), -Vec3.UnitZ, _ => 0.01f, out var picked));
        Assert.Equal(entityId, picked);
    }
}
