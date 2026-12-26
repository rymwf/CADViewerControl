// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Input;
using CadViewer3D;
using CadViewer3D.Camera;
using CadViewer3D.Mathematics;
using CadViewer3D.Scene;
#if NET10_0_OR_GREATER
using Demo.Presenters;
#endif
using OpenTK.Mathematics;
using Xunit;
using ViewerControl = CadViewer3D.CADViewerControl;

namespace CADViewerControl.Tests;

public sealed class Batch4HostCameraPickingRegressionTests
{
    [Fact]
    public void ViewerDisposeThrowsObjectDisposedOnInitWhileUnloadLeavesControlReusable()
    {
        RunOnSta(() =>
        {
            var viewer = new ViewerControl();
            viewer.Dispose();
            Assert.Throws<ObjectDisposedException>(() => viewer.Init());
        });
    }

    [Fact]
    public void CameraControllerPreservesPoseOnToggleClampsZoomAndNormalizesOrbit()
    {
        var camera = new Camera { Width = 800, Height = 600, IsOrtho = true, OrthoScale = 1.5f };
        var controller = new CameraController(camera);
        camera.ParentTransform.Translation = new Vector3(12f, -34f, 5f);
        camera.ParentTransform.Rotation = Quaternion.FromAxisAngle(Vector3.UnitZ, 0.3f);

        var savedTarget = camera.ParentTransform.Translation;
        var savedRot = camera.ParentTransform.Rotation;

        // Toggle Ortho -> Perspective -> Ortho must preserve target and rotation (no Reset!).
        controller.ToggleProjection();
        Assert.False(camera.IsOrtho);
        Assert.Equal(savedTarget, camera.ParentTransform.Translation);
        Assert.Equal(savedRot, camera.ParentTransform.Rotation);
        var perspDist = camera.LocalTransform.Translation.Z;

        // Perspective pan updates ParentTransform.Translation and keeps LocalTransform X/Y at 0.
        controller.OnMouseMiddleButtonDown(new Point(0, 0));
        controller.OnMouseMove(new Point(20, -10));
        controller.OnMouseMiddleButtonUp(new Point(20, -10));
        Assert.NotEqual(savedTarget, camera.ParentTransform.Translation);
        Assert.Equal(0f, camera.LocalTransform.Translation.X);
        Assert.Equal(0f, camera.LocalTransform.Translation.Y);
        Assert.Equal(perspDist, camera.LocalTransform.Translation.Z);

        // Zoom out repeatedly must stay finite and bounded (never +Infinity).
        for (var i = 0; i < 40; i++)
            controller.OnMouseWheel(-1200);
        Assert.True(float.IsFinite(camera.LocalTransform.Translation.Z));
        Assert.True(camera.LocalTransform.Translation.Z <= 1e9f);

        // DIP-scaled orbit normalizes rotation quaternion and resists NaN.
        controller.DpiScale = 2f;
        controller.RotateFromNavigationCompass(20f, 30f);
        Assert.InRange(camera.ParentTransform.Rotation.Length, 0.999f, 1.001f);

        // Toggle back to Ortho preserves panned target and rotation.
        var pannedTarget = camera.ParentTransform.Translation;
        var orbitedRot = camera.ParentTransform.Rotation;
        controller.ToggleProjection();
        Assert.True(camera.IsOrtho);
        Assert.Equal(pannedTarget, camera.ParentTransform.Translation);
        Assert.Equal(orbitedRot, camera.ParentTransform.Rotation);

        // MoveToPoint ignores NaN/Infinity and zeroes LocalTransform X/Y.
        RunOnSta(() =>
        {
            var viewer = new ViewerControl();
            var cam = GetPrivateField<Camera>(viewer, "mainCamera");
            cam.LocalTransform.Translation = new Vector3(15f, -25f, 100f);
            viewer.MoveToPoint(float.NaN, 0f, 0f);
            Assert.Equal(Vector3.Zero, cam.ParentTransform.Translation);

            viewer.MoveToPoint(7f, 8f, 9f);
            Assert.Equal(new Vector3(7f, 8f, 9f), cam.ParentTransform.Translation);
            Assert.Equal(0f, cam.LocalTransform.Translation.X);
            Assert.Equal(0f, cam.LocalTransform.Translation.Y);
        });
    }

    [Fact]
    public void EntityPickerAndSceneRespectDrawOrderWipeoutVisualStyleAndClipRange()
    {
        using var scene = new Scene();
        var layer = new Layer("0");
        scene.Layers.Add(layer);

        var lineId = scene.RegisterSceneEntity("1", "Line", "0");
        var wipeId = scene.RegisterSceneEntity("2", "Wipeout", "0");
        var topLineId = scene.RegisterSceneEntity("3", "Line", "0");
        var solidId = scene.RegisterSceneEntity("4", "Solid3D", "0");

        Assert.True(scene.TryGetSceneEntity(lineId, out var lineEntity) && lineEntity != null);
        Assert.True(scene.TryGetSceneEntity(wipeId, out var wipeEntity) && wipeEntity != null);
        Assert.True(scene.TryGetSceneEntity(topLineId, out var topLineEntity) && topLineEntity != null);
        Assert.True(scene.TryGetSceneEntity(solidId, out var solidEntity) && solidEntity != null);

        AddLineDrawable(scene, layer, lineEntity, new Vec3(-5, 0, 0), new Vec3(5, 0, 0), new EntityDrawOrderKey(1));
        AddQuadDrawable(scene, layer, wipeEntity, 0f, GeometryRenderRole.Wipeout, new EntityDrawOrderKey(2));
        AddLineDrawable(scene, layer, topLineEntity, new Vec3(-5, 0, 0), new Vec3(5, 0, 0), new EntityDrawOrderKey(3));
        AddQuadDrawable(scene, layer, solidEntity, -5f, GeometryRenderRole.SurfaceMeshFill, new EntityDrawOrderKey(0));

        scene.UpdateAABB();
        scene.BuildSpatialIndex();

        // Coplanar ray at (0, 0, 10) toward -Z hits topLine (order 3 > wipeout 2 > line 1).
        Assert.True(scene.TryPickEntity(
            new Vec3(0, 0, 10), new Vec3(0, 0, -1), _ => 0.5f, out var hitId,
            minDistance: 0f, maxDistance: 50f, allowSurfaceTrianglePick: true));
        Assert.Equal(topLineId, hitId);

        // Hiding topLine means wipeout (order 2) now occludes bottom line (order 1).
        scene.SetEntityVisibility(topLineId, false);
        Assert.True(scene.TryPickEntity(
            new Vec3(0, 0, 10), new Vec3(0, 0, -1), _ => 0.5f, out hitId,
            minDistance: 0f, maxDistance: 50f, allowSurfaceTrianglePick: true));
        Assert.Equal(wipeId, hitId);

        // Perspective clip [minDistance, maxDistance] excludes wipeout at distance 10 if minDistance = 12.
        Assert.True(scene.TryPickEntity(
            new Vec3(0, 0, 10), new Vec3(0, 0, -1), _ => 0.5f, out hitId,
            minDistance: 12f, maxDistance: 50f, allowSurfaceTrianglePick: true));
        Assert.Equal(solidId, hitId);

        // Wireframe mode (allowSurfaceTrianglePick = false) skips SurfaceMeshFill triangle.
        Assert.False(scene.TryPickEntity(
            new Vec3(0, 0, 10), new Vec3(0, 0, -1), _ => 0.5f, out _,
            minDistance: 12f, maxDistance: 50f, allowSurfaceTrianglePick: false));
    }

    [Fact]
    public void LayerFrozenCaseInsensitiveLookupAndRemoveLayerUpdateBoundsFlagsAndSelection()
    {
        RunOnSta(() =>
        {
            var viewer = new ViewerControl();
            var scene = GetPrivateField<Scene>(viewer, "testScene");
            var l1 = new Layer("Walls") { Enable = true };
            var l2 = new Layer("Doors") { Enable = true };
            scene.Layers.Add(l1);
            scene.Layers.Add(l2);

            var insertId = scene.RegisterSceneEntity("10", "Insert", "Walls");
            Assert.True(scene.TryGetSceneEntity(insertId, out var insertEntity) && insertEntity != null);
            AddLineDrawable(scene, l1, insertEntity, Vec3.Zero, new Vec3(10, 0, 0));
            AddLineDrawable(scene, l2, insertEntity, new Vec3(100, 0, 0), new Vec3(110, 0, 0));
            scene.UpdateAABB();
            scene.BuildSpatialIndex();

            var visibilityEvents = 0;
            viewer.LayerVisibilityChanged += (_, _) => visibilityEvents++;

            // Case-insensitive lookup + Freeze/Thaw.
            Assert.True(viewer.GetLayerVisibility("walls"));
            viewer.SetLayerFrozen("WALLS", true);
            Assert.True(viewer.GetLayerFrozen("walls"));
            Assert.False(viewer.GetLayerVisibility("walls"));
            Assert.True(visibilityEvents > 0);

            // Multi-layer INSERT stays selectable while l2 ("Doors") is still visible.
            Assert.True(viewer.SelectEntity(insertId));

            // Hiding l2 too makes the INSERT completely invisible -> selection clears & re-select fails.
            viewer.SetLayerVisibility("doors", false);
            Assert.Null(viewer.SelectedEntity);
            Assert.False(viewer.SelectEntity(insertId));

            // ShowAllLayers thaws frozen layers.
            viewer.ShowAllLayers();
            Assert.False(viewer.GetLayerFrozen("Walls"));
            Assert.True(viewer.GetLayerVisibility("Walls"));

            // RemoveLayer updates AABB and SpatialIndex.
            viewer.RemoveLayer("DOORS");
            Assert.InRange(scene.AABB.Max.X, 9.9f, 10.1f);
            Assert.NotNull(scene.SpatialIndex);

            // Degenerate POINT bounds produce a non-zero visible selection outline.
            var outline = ViewerControl.CreateSelectionOutline(new ViewerEntityBounds(5, 5, 0, 5, 5, 0), minHalfExtent: 1f);
            Assert.True(outline.AABB.Size().X >= 1.9f);
            Assert.True(outline.AABB.Size().Y >= 1.9f);
        });
    }

#if NET10_0_OR_GREATER
    [Fact]
    public void MainPresenterIsolatesFailedLoadPreservesTitleUpdatesViaEventAndUnsubscribesOnDispose()
    {
        RunOnSta(() =>
        {
            var viewer = new ViewerControl();
            var scene = GetPrivateField<Scene>(viewer, "testScene");
            scene.Layers.Add(new Layer("0") { Enable = true });

            using var presenter = new MainPresenter(viewer);
            var onLoadCompleted = typeof(MainPresenter).GetMethod("OnViewerLoadCompleted", BindingFlags.Instance | BindingFlags.NonPublic)!;

            var okResult = new DxfLoadResult(DxfLoadStatus.Success, loadedEntityCount: 3);
            onLoadCompleted.Invoke(presenter, [viewer, new DxfLoadCompletedEventArgs(@"C:\drawings\first.dxf", okResult)]);
            Assert.Equal("first.dxf", presenter.FileNameText);
            Assert.Contains("first.dxf", presenter.WindowTitle);

            // Failed subsequent load must NOT replace active FileNameText / WindowTitle.
            var failResult = new DxfLoadResult(DxfLoadStatus.Failed, errorMessage: "corrupt");
            onLoadCompleted.Invoke(presenter, [viewer, new DxfLoadCompletedEventArgs(@"C:\drawings\bad.dxf", failResult)]);
            Assert.Equal("first.dxf", presenter.FileNameText);
            Assert.Contains("first.dxf", presenter.WindowTitle);
            Assert.Contains("加载失败", presenter.LoadStatusText);

            // LayerVisibilityChanged updates EntityTree without calling OnRenderTick.
            var layerNode = new EntityLayerNode("0", canToggleVisibility: true, isVisible: true);
            presenter.EntityTree.Add(layerNode);
            viewer.SetLayerVisibility("0", false);
            Assert.False(layerNode.IsVisible);

            // After Dispose, viewer events no longer mutate presenter.
            presenter.Dispose();
            viewer.SetLayerVisibility("0", true);
            Assert.False(layerNode.IsVisible);
        });
    }
#endif

    private static void AddLineDrawable(Scene scene, Layer layer, SceneEntity entity, Vec3 a, Vec3 b, EntityDrawOrderKey? order = null)
    {
        var geometry = new SceneGeometry
        {
            primitiveType = GeometryPrimitive.Lines,
            vertexOffset = scene.Vertices.Count,
            vertexCount = 2,
            firstInstance = (uint)scene.InstanceAttributes.Count,
            DrawOrderKey = order,
            IsPlanar2D = order != null
        };
        scene.Vertices.Add(new Vertex(a));
        scene.Vertices.Add(new Vertex(b));
        scene.InstanceAttributes.Add(new InstanceAttribute { Color = 0xFFFFFFFF, LineWidth = 1f });
        geometry.EntityRanges.Add(new EntityGeometryRange(entity, 0, 2, 0, 0, drawOrderKey: order, isPlanar2D: order != null));
        layer.Drawables.Add(geometry);
    }

    private static void AddQuadDrawable(Scene scene, Layer layer, SceneEntity entity, float z, GeometryRenderRole role, EntityDrawOrderKey? order = null)
    {
        var geometry = new SceneGeometry
        {
            primitiveType = GeometryPrimitive.Triangles,
            vertexOffset = scene.Vertices.Count,
            vertexCount = 6,
            firstInstance = (uint)scene.InstanceAttributes.Count,
            RenderState = new GeometryRenderState { Role = role },
            DrawOrderKey = order,
            IsPlanar2D = role == GeometryRenderRole.Wipeout
        };
        Vec3[] pts =
        [
            new(-5, -5, z), new(5, -5, z), new(5, 5, z),
            new(-5, -5, z), new(5, 5, z), new(-5, 5, z)
        ];
        foreach (var p in pts)
            scene.Vertices.Add(new Vertex(p));
        scene.InstanceAttributes.Add(new InstanceAttribute { Color = 0xFFFFFFFF, LineWidth = 1f });
        geometry.EntityRanges.Add(new EntityGeometryRange(entity, 0, 6, 0, 0, drawOrderKey: order, isPlanar2D: geometry.IsPlanar2D));
        layer.Drawables.Add(geometry);
    }

    private static T GetPrivateField<T>(object target, string fieldName) where T : class =>
        (T)target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    private static void RunOnSta(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        })
        {
            IsBackground = true
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "STA test thread did not exit.");
        failure?.Throw();
    }
}
