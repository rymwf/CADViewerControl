// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.IO;
using System.Windows;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CadViewer3D;
using CadViewer3D.Camera;
using CadViewer3D.Load;
using CadViewer3D.Mathematics;
using CadViewer3D.Scene;
using CSMath;
using OpenTK.Mathematics;
using Xunit;
using SceneGraph = CadViewer3D.Scene.Scene;
using SceneVertex = CadViewer3D.Scene.Vertex;
using ViewerControl = CadViewer3D.CADViewerControl;
using ViewerLayer = CadViewer3D.Scene.Layer;
using ViewerQuaternion = OpenTK.Mathematics.Quaternion;
using ViewerTransform = CadViewer3D.Mathematics.Transform;
using WpfPoint = System.Windows.Point;

namespace CADViewerControl.Tests;

public sealed class CameraFitterTests
{
    [Fact]
    public void OrthographicFitUsesViewportAspectRatioAndPaddingOfOnePointTwo()
    {
        var wideBounds = CreateBounds(new Vec3(0f, 0f, 0f), new Vec3(400f, 100f, 0f));
        var camera = new Camera { Width = 1000, Height = 500, IsOrtho = true };

        CameraFitter.FitBounds(camera, wideBounds, preserveOrientation: false);

        Assert.Equal(1.2f * 400f / 1000f, camera.OrthoScale, 5);
        Assert.Equal(new Vector3(200f, 50f, 0f), camera.ParentTransform.Translation);
        AssertAllCornersInNdc(camera, wideBounds, expectedMaxAbsXy: 1f / 1.2f + 1e-4f);

        var tallBounds = CreateBounds(new Vec3(-50f, -200f, 0f), new Vec3(50f, 200f, 0f));
        CameraFitter.FitBounds(camera, tallBounds, preserveOrientation: false);

        Assert.Equal(1.2f * 400f / 500f, camera.OrthoScale, 5);
        Assert.Equal(Vector3.Zero, camera.ParentTransform.Translation);
        AssertAllCornersInNdc(camera, tallBounds, expectedMaxAbsXy: 1f / 1.2f + 1e-4f);
    }

    [Fact]
    public void PerspectiveFitKeepsAllEightCornersInsideFrustumWithPadding()
    {
        var bounds = CreateBounds(new Vec3(-100f, -50f, -150f), new Vec3(100f, 50f, 150f));
        var camera = new Camera { Width = 1280, Height = 720, IsOrtho = false, Fovy = 60f };

        var moveSpeed = CameraFitter.FitBounds(camera, bounds, preserveOrientation: false);

        Assert.True(moveSpeed > 0f && float.IsFinite(moveSpeed));
        Assert.Equal(Vector3.Zero, camera.ParentTransform.Translation);
        Assert.True(camera.LocalTransform.Translation.Z > 150f);
        Assert.True(camera.ZNear > 0f && camera.ZNear < camera.ZFar);
        AssertAllCornersInNdc(camera, bounds, expectedMaxAbsXy: 1f / 1.2f + 1e-4f);
    }

    [Fact]
    public void PerspectiveZoomKeepsNearAndFarClipPlanesAroundTheCurrentCameraDistance()
    {
        var camera = new Camera
        {
            Width = 1200,
            Height = 800,
            IsOrtho = false,
            ZNear = 10f,
            ZFar = 1_000f
        };
        camera.LocalTransform.Translation = new Vector3(0f, 0f, 100f);
        var controller = new CameraController(camera);
        camera.IsOrtho = false;

        controller.OnMouseWheel(120);
        Assert.True(camera.LocalTransform.Translation.Z > 100f);
        Assert.True(camera.ZNear < camera.LocalTransform.Translation.Z);
        Assert.True(camera.ZFar > camera.LocalTransform.Translation.Z);
        Assert.True(camera.ZFar > camera.ZNear);

        controller.OnMouseWheel(-120);
        Assert.True(camera.ZFar > camera.LocalTransform.Translation.Z);
        Assert.True(camera.ZFar > camera.ZNear);
    }

    [Theory]
    [InlineData(0.02f)]
    [InlineData(1f)]
    [InlineData(50_000f)]
    public void SwitchingFromOrthoToPerspectiveReplacesStaleClipPlanes(float orthoScale)
    {
        var camera = new Camera
        {
            Width = 1200,
            Height = 800,
            IsOrtho = true,
            OrthoScale = orthoScale,
            Fovy = 60f,
            ZNear = 0.001f,
            ZFar = 0.01f
        };
        var controller = new CameraController(camera);

        controller.SetProjection(false);

        var distance = camera.LocalTransform.Translation.Z;
        Assert.False(camera.IsOrtho);
        Assert.True(distance > 0f && float.IsFinite(distance));
        Assert.True(camera.ZNear > 0f && camera.ZNear < distance);
        Assert.True(camera.ZFar > distance && camera.ZFar > camera.ZNear);
    }

    [Fact]
    public void ResetRestoresInitialPerspectiveClipPlanes()
    {
        var camera = new Camera
        {
            Width = 1200,
            Height = 800,
            IsOrtho = false,
            Fovy = 60f,
            ZNear = 0.5f,
            ZFar = 5000f
        };
        camera.LocalTransform.Translation = new Vector3(0f, 0f, 200f);
        var controller = new CameraController(camera);
        camera.IsOrtho = false;
        camera.ZNear = 0.5f;
        camera.ZFar = 5000f;
        camera.LocalTransform.Translation = new Vector3(0f, 0f, 200f);
        controller.SetInitCamera((Camera)camera.Clone());

        controller.SetProjection(true);
        Assert.True(camera.IsOrtho);

        controller.Reset();

        Assert.False(camera.IsOrtho);
        Assert.Equal(0.5f, camera.ZNear, 5);
        Assert.Equal(5000f, camera.ZFar, 5);
        Assert.Equal(200f, camera.LocalTransform.Translation.Z, 4);
    }

    [Theory]
    [InlineData(0.02f)]
    [InlineData(-0.02f)]
    public void PerspectiveOrbitKeepsCameraUpInTheCurrentHemisphere(float pitchDelta)
    {
        var camera = new Camera { Width = 800, Height = 600, IsOrtho = false };
        camera.ParentTransform.Rotation = ViewerQuaternion.Identity;
        var controller = new CameraController(camera);
        camera.IsOrtho = false;
        var beforeUp = Vector3.Transform(Vector3.UnitY, camera.ParentTransform.Rotation);

        typeof(CameraController).GetMethod("RotateBy", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(controller, [0d, -pitchDelta / 0.01f]);

        var afterUp = Vector3.Transform(Vector3.UnitY, camera.ParentTransform.Rotation);
        Assert.True(Vector3.Dot(beforeUp, afterUp) >= 0f);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PreserveOrientationKeeps3DViewDirectionWhileCenteringAndScaling(bool isOrtho)
    {
        var bounds = CreateBounds(new Vec3(100f, -40f, 20f), new Vec3(340f, 160f, 220f));
        var rotation =
            ViewerQuaternion.FromAxisAngle(Vector3.UnitY, 0.6f) *
            ViewerQuaternion.FromAxisAngle(Vector3.UnitX, -0.45f);
        var camera = new Camera
        {
            Width = 960,
            Height = 600,
            IsOrtho = isOrtho,
            ParentTransform = new ViewerTransform { Rotation = rotation, Translation = new Vector3(-999f, 555f, 12f) },
            LocalTransform = new ViewerTransform { Translation = new Vector3(42f, -18f, 300f) }
        };

        CameraFitter.FitBounds(camera, bounds, preserveOrientation: true);

        Assert.Equal(rotation, camera.ParentTransform.Rotation);
        Assert.Equal(new Vector3(220f, 60f, 120f), camera.ParentTransform.Translation);
        Assert.Equal(0f, camera.LocalTransform.Translation.X, 5);
        Assert.Equal(0f, camera.LocalTransform.Translation.Y, 5);
        AssertAllCornersInNdc(camera, bounds, expectedMaxAbsXy: 1f / 1.2f + 1e-4f);
    }

    [Fact]
    public void OrthographicClipPlanesSurviveLargeZSpanAndLargeWorldCoordinatesWhenRotated()
    {
        var deepBounds = CreateBounds(new Vec3(-500f, -500f, -50_000f), new Vec3(500f, 500f, 50_000f));
        var deepCamera = new Camera { Width = 1000, Height = 800, IsOrtho = true };

        CameraFitter.FitBounds(deepCamera, deepBounds, preserveOrientation: false);
        AssertAllCornersInNdc(deepCamera, deepBounds);

        deepCamera.ParentTransform.Rotation =
            ViewerQuaternion.FromAxisAngle(Vector3.UnitY, 0.75f) *
            ViewerQuaternion.FromAxisAngle(Vector3.UnitX, 0.55f);
        CameraFitter.FitBounds(deepCamera, deepBounds, preserveOrientation: true);
        AssertAllCornersInNdc(deepCamera, deepBounds);

        // Large geodetic coordinates where old -view.Row3.Z + 1000 inverted clip planes on rotation.
        var geodeticBounds = CreateBounds(
            new Vec3(500_000f, 4_000_000f, -5_000f),
            new Vec3(500_200f, 4_000_200f, -4_800f));
        var geodeticCamera = new Camera { Width = 1000, Height = 600, IsOrtho = true };
        CameraFitter.FitBounds(geodeticCamera, geodeticBounds, preserveOrientation: false);
        AssertAllCornersInNdc(geodeticCamera, geodeticBounds);

        geodeticCamera.ParentTransform.Rotation =
            ViewerQuaternion.FromAxisAngle(Vector3.UnitY, 1.1f) *
            ViewerQuaternion.FromAxisAngle(Vector3.UnitX, -0.7f);
        geodeticCamera.ComputeMatrices(out _, out _, out var near, out var far);
        Assert.True(near < far, $"Expected clipNear < clipFar, got near={near}, far={far}");
        AssertAllCornersInNdc(geodeticCamera, geodeticBounds, expectedMaxAbsXy: 1.5f);
    }

    [Theory]
    [InlineData(1e-3f, true)]
    [InlineData(1e-3f, false)]
    [InlineData(1e6f, true)]
    [InlineData(1e6f, false)]
    public void ExtremeModelScalesStayInsideFrustumWithValidDepthRatio(float extent, bool isOrtho)
    {
        var bounds = CreateBounds(new Vec3(-extent, -extent * 0.5f, -extent * 0.25f), new Vec3(extent, extent * 0.5f, extent * 0.25f));
        var camera = new Camera { Width = 1000, Height = 600, IsOrtho = isOrtho };

        CameraFitter.FitBounds(camera, bounds, preserveOrientation: false);

        Assert.True(camera.ZNear > 0f && camera.ZFar > camera.ZNear);
        if (!isOrtho)
            Assert.True(camera.ZFar / camera.ZNear <= 100_001f);
        AssertAllCornersInNdc(camera, bounds, expectedMaxAbsXy: 1f / 1.2f + 1e-4f);
    }

    [Fact]
    public void DegeneratePointOrVerticalLineBoundsResetStaleScaleSafely()
    {
        var camera = new Camera { Width = 800, Height = 600, IsOrtho = true, OrthoScale = 9999f };
        var pointBounds = CreateBounds(new Vec3(10f, 20f, 30f), new Vec3(10f, 20f, 30f));

        CameraFitter.FitBounds(camera, pointBounds, preserveOrientation: false);

        Assert.True(camera.OrthoScale > 0f && camera.OrthoScale < 10f);
        Assert.Equal(new Vector3(10f, 20f, 30f), camera.ParentTransform.Translation);
        AssertAllCornersInNdc(camera, pointBounds);

        var verticalBounds = CreateBounds(new Vec3(5f, 5f, 0f), new Vec3(5f, 5f, 100f));
        CameraFitter.FitBounds(camera, verticalBounds, preserveOrientation: false);
        Assert.True(camera.OrthoScale > 0f && float.IsFinite(camera.OrthoScale));
        AssertAllCornersInNdc(camera, verticalBounds);
    }

    [Fact]
    public void ComputeVisibleBoundsIgnoresFrozenOffLayersAndHiddenEntitiesAndFallsBackWhenAllHidden()
    {
        var scene = new SceneGraph();
        var visibleLayer = new ViewerLayer("Visible") { Enable = true, Frozen = false };
        var frozenLayer = new ViewerLayer("Frozen") { Enable = true, Frozen = true };
        var offLayer = new ViewerLayer("Off") { Enable = false, Frozen = false };
        scene.Layers.Add(visibleLayer);
        scene.Layers.Add(frozenLayer);
        scene.Layers.Add(offLayer);

        var visibleId = scene.RegisterSceneEntity("1", "LINE", "Visible");
        var hiddenEntityId = scene.RegisterSceneEntity("2", "LINE", "Visible");
        var frozenId = scene.RegisterSceneEntity("3", "LINE", "Frozen");
        var offId = scene.RegisterSceneEntity("4", "LINE", "Off");

        AddSegment(scene, visibleLayer, visibleId, new Vec3(0f, 0f, 0f), new Vec3(100f, 50f, 0f));
        AddSegment(scene, visibleLayer, hiddenEntityId, new Vec3(50_000f, 50_000f, 0f), new Vec3(50_010f, 50_010f, 0f));
        AddSegment(scene, frozenLayer, frozenId, new Vec3(100_000f, 100_000f, 0f), new Vec3(100_010f, 100_010f, 0f));
        AddSegment(scene, offLayer, offId, new Vec3(-100_000f, -100_000f, 0f), new Vec3(-100_010f, -100_010f, 0f));
        scene.SetEntityVisibility(hiddenEntityId, false);
        scene.UpdateAABB();
        scene.BuildSpatialIndex();

        var visibleBounds = scene.ComputeVisibleAABB();
        Assert.Equal(new Vec3(0f, 0f, 0f), visibleBounds.Min);
        Assert.Equal(new Vec3(100f, 50f, 0f), visibleBounds.Max);

        var layerVisibleBounds = scene.ComputeVisibleLayerAABB(visibleLayer);
        Assert.Equal(new Vec3(0f, 0f, 0f), layerVisibleBounds.Min);
        Assert.Equal(new Vec3(100f, 50f, 0f), layerVisibleBounds.Max);

        visibleLayer.Enable = false;
        var fallbackBounds = scene.ComputeVisibleAABB();
        Assert.Equal(scene.AABB.Min, fallbackBounds.Min);
        Assert.Equal(scene.AABB.Max, fallbackBounds.Max);
    }

    [Fact]
    public void CameraControllerResetRestoresOrthoScaleClipPlanesAndMoveSpeed()
    {
        var bounds = CreateBounds(new Vec3(0f, 0f, -5000f), new Vec3(400f, 200f, 5000f));
        var camera = new Camera { Width = 800, Height = 400, IsOrtho = true };
        var controller = new CameraController(camera);

        var moveSpeed = CameraFitter.FitBounds(camera, bounds, preserveOrientation: false);
        controller.SetInitCamera(camera, moveSpeed);
        var expectedScale = camera.OrthoScale;
        var expectedTarget = camera.ParentTransform.Translation;
        var expectedZNear = camera.ZNear;
        var expectedZFar = camera.ZFar;
        var expectedOrthoHalf = camera.OrthoDepthHalfRange;

        controller.OnMouseWheel(360);
        controller.OnMouseMiddleButtonDown(new WpfPoint(0, 0));
        controller.OnMouseMove(new WpfPoint(50, -30));
        controller.OnMouseMiddleButtonUp(new WpfPoint(50, -30));
        controller.MoveSpeed3D = 999f;

        Assert.NotEqual(expectedScale, camera.OrthoScale);
        Assert.NotEqual(expectedTarget, camera.ParentTransform.Translation);

        controller.Reset();

        Assert.Equal(expectedScale, camera.OrthoScale, 5);
        Assert.Equal(expectedTarget, camera.ParentTransform.Translation);
        Assert.Equal(expectedZNear, camera.ZNear, 5);
        Assert.Equal(expectedZFar, camera.ZFar, 5);
        Assert.Equal(expectedOrthoHalf, camera.OrthoDepthHalfRange, 5);
        Assert.Equal(moveSpeed, controller.MoveSpeed3D, 5);
    }

    [Fact]
    public void DxfLoadAndInitialCameraModeSupportFitDefaultAndActiveViewportOverride()
    {
        var path = Path.Combine(Path.GetTempPath(), $"vport-initial-camera-{Guid.NewGuid():N}.dxf");
        try
        {
            var document = new CadDocument();
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(1000, 500, 0)));
            var activeVPort = document.VPorts.FirstOrDefault(v =>
                v.Name.Equals(VPort.DefaultName, StringComparison.OrdinalIgnoreCase));
            if (activeVPort == null)
            {
                activeVPort = new VPort(VPort.DefaultName);
                document.VPorts.Add(activeVPort);
            }
            activeVPort.Center = new XY(15, 25);
            activeVPort.Target = new XYZ(100, 200, 30);
            activeVPort.Direction = new XYZ(0, 0, 1);
            activeVPort.ViewHeight = 80;
            activeVPort.ViewMode = ViewModeType.Off;

            DxfWriter.Write(path, document, binary: false);

            var outcome = DXFLoader.Load(path);
            try
            {
                Assert.NotNull(outcome.Scene);
                Assert.NotNull(outcome.ActiveViewport);
                Assert.Equal(80f, outcome.ActiveViewport!.ViewHeight, 4);
                Assert.Equal(15f, outcome.ActiveViewport.ViewCenterX, 4);
                Assert.Equal(25f, outcome.ActiveViewport.ViewCenterY, 4);

                var fitCamera = new Camera { Width = 1000, Height = 500, IsOrtho = true };
                var fitController = new CameraController(fitCamera);
                var fitApplied = ViewerControl.ApplyInitialModelCamera(
                    fitCamera,
                    fitController,
                    outcome.Scene!,
                    outcome.ActiveViewport,
                    InitialCameraMode.FitVisibleExtents);
                Assert.True(fitApplied);
                Assert.Equal(new Vector3(500f, 250f, 0f), fitCamera.ParentTransform.Translation);
                Assert.Equal(1.2f * 1000f / 1000f, fitCamera.OrthoScale, 4);
                AssertAllCornersInNdc(fitCamera, outcome.Scene!.AABB);

                var vportCamera = new Camera { Width = 1000, Height = 500, IsOrtho = true };
                var vportController = new CameraController(vportCamera);
                var vportApplied = ViewerControl.ApplyInitialModelCamera(
                    vportCamera,
                    vportController,
                    outcome.Scene!,
                    outcome.ActiveViewport,
                    InitialCameraMode.DxfActiveViewportOrFit);
                Assert.True(vportApplied);
                Assert.True(vportCamera.IsOrtho);
                Assert.Equal(new Vector3(115f, 225f, 30f), vportCamera.ParentTransform.Translation);
                Assert.Equal(80f / 500f, vportCamera.OrthoScale, 5);
            }
            finally
            {
                outcome.Scene?.Dispose();
                foreach (var layout in outcome.Layouts ?? [])
                {
                    layout.PaperScene.Dispose();
                    layout.PaperSheetScene?.Dispose();
                    layout.ViewportBorderScene.Dispose();
                }
            }
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void ActiveViewportModeFallsBackToVisibleExtentsWhenActiveViewportIsMissingOrInvalid()
    {
        var scene = new SceneGraph();
        var layer = new ViewerLayer("0");
        scene.Layers.Add(layer);
        var entityId = scene.RegisterSceneEntity("1", "LINE", "0");
        AddSegment(scene, layer, entityId, new Vec3(-20f, -10f, 0f), new Vec3(80f, 40f, 0f));
        scene.UpdateAABB();
        scene.BuildSpatialIndex();

        var camera = new Camera { Width = 800, Height = 400, IsOrtho = true };
        var controller = new CameraController(camera);

        var applied = ViewerControl.ApplyInitialModelCamera(
            camera,
            controller,
            scene,
            activeViewport: null,
            InitialCameraMode.DxfActiveViewportOrFit);

        Assert.True(applied);
        Assert.Equal(new Vector3(30f, 15f, 0f), camera.ParentTransform.Translation);
        Assert.Equal(1.2f * 100f / 800f, camera.OrthoScale, 5);
        AssertAllCornersInNdc(camera, scene.AABB);
    }

    [Fact]
    public void InvalidActiveViewportInDxfIsIgnoredSoModeFallsBackToFit()
    {
        var path = Path.Combine(Path.GetTempPath(), $"vport-invalid-{Guid.NewGuid():N}.dxf");
        try
        {
            var document = new CadDocument();
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(200, 100, 0)));
            var activeVPort = document.VPorts.FirstOrDefault(v =>
                v.Name.Equals(VPort.DefaultName, StringComparison.OrdinalIgnoreCase));
            if (activeVPort == null)
            {
                activeVPort = new VPort(VPort.DefaultName);
                document.VPorts.Add(activeVPort);
            }
            activeVPort.Direction = XYZ.Zero;
            activeVPort.ViewHeight = 0;

            DxfWriter.Write(path, document, binary: false);

            var outcome = DXFLoader.Load(path);
            try
            {
                Assert.NotNull(outcome.Scene);
                Assert.Null(outcome.ActiveViewport);

                var camera = new Camera { Width = 800, Height = 400, IsOrtho = true };
                var controller = new CameraController(camera);
                var applied = ViewerControl.ApplyInitialModelCamera(
                    camera,
                    controller,
                    outcome.Scene!,
                    outcome.ActiveViewport,
                    InitialCameraMode.DxfActiveViewportOrFit);
                Assert.True(applied);
                Assert.Equal(new Vector3(100f, 50f, 0f), camera.ParentTransform.Translation);
                AssertAllCornersInNdc(camera, outcome.Scene!.AABB);
            }
            finally
            {
                outcome.Scene?.Dispose();
                foreach (var layout in outcome.Layouts ?? [])
                {
                    layout.PaperScene.Dispose();
                    layout.PaperSheetScene?.Dispose();
                    layout.ViewportBorderScene.Dispose();
                }
            }
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void ImagesDxfBlockInsertsKeepTrueExtentsSoInitialCameraFramesDrawing()
    {
        TestAssets.SkipUnlessAvailable();
        Assert.True(TestAssets.TryGetExamplesFile(Path.Combine("image", "images.dxf"), out var path));

        var outcome = DXFLoader.Load(path);
        try
        {
            Assert.NotNull(outcome.Scene);
            var scene = outcome.Scene!;
            var visible = scene.ComputeVisibleAABB();

            // images.dxf header $EXTMIN=(97.51, 70.89), $EXTMAX=(285.10, 236.59).
            Assert.InRange(visible.Min.X, 95f, 100f);
            Assert.InRange(visible.Min.Y, 68f, 74f);
            Assert.InRange(visible.Max.X, 280f, 290f);
            Assert.InRange(visible.Max.Y, 232f, 240f);

            // Insert#144 (image_new, scale 1x1): 1000*0.010761568 = 10.7616 wide, 667*0.010761568 = 7.1780 tall.
            Assert.True(scene.TryGetSceneEntityId("144", out var insert144Id));
            Assert.True(scene.TryGetSceneEntity(insert144Id, out var insert144) && insert144 != null);
            Assert.Equal(10.7616f, insert144.AABB.Size().X, 2);
            Assert.Equal(7.1780f, insert144.AABB.Size().Y, 2);

            // Insert#199 (image_new, XScale=2, YScale=1)
            Assert.True(scene.TryGetSceneEntityId("199", out var insert199Id));
            Assert.True(scene.TryGetSceneEntity(insert199Id, out var insert199) && insert199 != null);
            Assert.Equal(21.5231f, insert199.AABB.Size().X, 2);
            Assert.Equal(7.1780f, insert199.AABB.Size().Y, 2);

            // Insert#1A6 (nested image_line_new -> image_new + LWPOLYLINE, XScale=2, YScale=1)
            Assert.True(scene.TryGetSceneEntityId("1A6", out var insert1A6Id));
            Assert.True(scene.TryGetSceneEntity(insert1A6Id, out var insert1A6) && insert1A6 != null);
            Assert.InRange(insert1A6.AABB.Min.X, 260.5f, 260.7f);
            Assert.InRange(insert1A6.AABB.Max.X, 282.5f, 282.7f);
            Assert.InRange(insert1A6.AABB.Min.Y, 155.5f, 155.7f);
            Assert.InRange(insert1A6.AABB.Max.Y, 164.0f, 164.2f);

            var camera = new Camera { Width = 1000, Height = 600, IsOrtho = true };
            var controller = new CameraController(camera);
            Assert.True(ViewerControl.ApplyInitialModelCamera(
                camera,
                controller,
                scene,
                outcome.ActiveViewport,
                InitialCameraMode.FitVisibleExtents));
            Assert.InRange(camera.OrthoScale, 0.25f, 0.45f);
            AssertAllCornersInNdc(camera, visible, expectedMaxAbsXy: 1f / 1.2f + 1e-4f);
        }
        finally
        {
            outcome.Scene?.Dispose();
            foreach (var layout in outcome.Layouts ?? [])
            {
                layout.PaperScene.Dispose();
                layout.PaperSheetScene?.Dispose();
                layout.ViewportBorderScene.Dispose();
            }
        }
    }

    [Fact]
    public void ExplodedBlockWipeoutTransformsUVVectorsWithoutTranslation()
    {
        var path = Path.Combine(Path.GetTempPath(), $"block-wipeout-explode-{Guid.NewGuid():N}.dxf");
        try
        {
            var document = new CadDocument();
            var block = new ACadSharp.Tables.BlockRecord("WipeoutBlock");
            // Adding an ATTDEF forces BlockInstancing.ConvertInsert onto the AddInsertByExplode path.
            block.Entities.Add(new AttributeDefinition
            {
                Tag = "LABEL",
                Value = string.Empty,
                InsertPoint = XYZ.Zero,
                Height = 1.0,
            });
            var wipeout = new Wipeout(new ClippingBoundary(
            [
                new XY(-0.5, -0.5),
                new XY(0.5, -0.5),
                new XY(0.5, 0.5),
                new XY(-0.5, 0.5),
            ]))
            {
                InsertPoint = XYZ.Zero,
                UVector = new XYZ(10.0, 0.0, 0.0),
                VVector = new XYZ(0.0, 6.0, 0.0),
                Size = new XY(1.0, 1.0),
                ClippingState = true,
            };
            block.Entities.Add(wipeout);
            document.BlockRecords.Add(block);

            // ConvertWipeout maps point (px, py) to InsertPoint + U*(0.5 + px) + V*(imageHeight - 0.5 - py).
            // With imageHeight=1 and clip [-0.5, 0.5] x [-0.5, 0.5], u and v span [0, 1] -> [0, 10] x [0, 6] in block space.
            // After Scale(2, 3) -> [0, 20] x [0, 18]; RotateZ(+90 deg) -> [-18, 0] x [0, 20];
            // Translate(500, 300) -> [482, 500] x [300, 320].
            var insert = new Insert(block)
            {
                InsertPoint = new XYZ(500.0, 300.0, 0.0),
                XScale = 2.0,
                YScale = 3.0,
                ZScale = 1.0,
                Rotation = Math.PI / 2.0,
            };
            document.Entities.Add(insert);

            DxfWriter.Write(path, document, binary: false);

            var outcome = DXFLoader.Load(path);
            try
            {
                Assert.NotNull(outcome.Scene);
                var bounds = outcome.Scene!.AABB;
                Assert.True(bounds.IsValid);
                Assert.Equal(482f, bounds.Min.X, 2);
                Assert.Equal(500f, bounds.Max.X, 2);
                Assert.Equal(300f, bounds.Min.Y, 2);
                Assert.Equal(320f, bounds.Max.Y, 2);
            }
            finally
            {
                outcome.Scene?.Dispose();
                foreach (var layout in outcome.Layouts ?? [])
                {
                    layout.PaperScene.Dispose();
                    layout.PaperSheetScene?.Dispose();
                    layout.ViewportBorderScene.Dispose();
                }
            }
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    private static AABB CreateBounds(Vec3 min, Vec3 max)
    {
        var bounds = new AABB();
        bounds.Merge(min);
        bounds.Merge(max);
        return bounds;
    }

    private static void AddSegment(SceneGraph scene, ViewerLayer layer, int entityId, Vec3 start, Vec3 end)
    {
        var firstVertex = (uint)scene.Vertices.Count;
        scene.Vertices.Add(new SceneVertex(start));
        scene.Vertices.Add(new SceneVertex(end));
        var mesh = new SceneGeometry
        {
            primitiveType = GeometryPrimitive.Lines,
            vertexOffset = (int)firstVertex,
            vertexCount = 2,
        };
        if (scene.TryGetSceneEntity(entityId, out var entity) && entity != null)
            mesh.EntityRanges.Add(new EntityGeometryRange(entity, 0, 2, 0, 0, CreateBounds(start, end)));
        layer.Drawables.Add(mesh);
    }

    private static void AssertAllCornersInNdc(Camera camera, AABB bounds, float expectedMaxAbsXy = 1f + 1e-4f)
    {
        var vp = camera.ComputeViewProjection();
        for (var corner = 0; corner < 8; corner++)
        {
            var point = new Vector4(
                (corner & 1) == 0 ? bounds.Min.X : bounds.Max.X,
                (corner & 2) == 0 ? bounds.Min.Y : bounds.Max.Y,
                (corner & 4) == 0 ? bounds.Min.Z : bounds.Max.Z,
                1f);
            var clip = point * vp;
            Assert.True(clip.W > 0f, $"Corner {corner} had non-positive clip W={clip.W}");
            var ndcX = clip.X / clip.W;
            var ndcY = clip.Y / clip.W;
            var ndcZ = clip.Z / clip.W;
            Assert.InRange(ndcX, -expectedMaxAbsXy, expectedMaxAbsXy);
            Assert.InRange(ndcY, -expectedMaxAbsXy, expectedMaxAbsXy);
            Assert.InRange(ndcZ, -1.0001f, 1.0001f);
        }
    }
}
