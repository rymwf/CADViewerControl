// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Input;
using CadViewer3D;
using CadViewer3D.Camera;
using CadViewer3D.Load;
using CadViewer3D.Mathematics;
using CadViewer3D.Scene;
#if NET10_0_OR_GREATER
using System.Windows.Controls;
using System.Windows.Data;
using CadViewer3D.Render;
using Demo.Presenters;
#endif
using OpenTK.Mathematics;
using Xunit;
using ViewerControl = CadViewer3D.CADViewerControl;

namespace CADViewerControl.Tests;

public sealed class HostCameraPickerAndDemoTests
{
    [Fact]
    public void CameraControllerResetRescalesOrthoScaleAndCancelDragClearsState()
    {
        var camera = new Camera { Width = 800, Height = 500, IsOrtho = true, OrthoScale = 2f };
        var controller = new CameraController(camera, adjustOrthographicDistance: false);
        controller.SetInitCamera((Camera)camera.Clone());

        // Resize window to double height: reset must keep visible world height (500 * 2 = 1000).
        camera.Height = 1000;
        camera.OrthoScale = 5f;
        controller.Reset();
        Assert.Equal(1f, camera.OrthoScale, 5);

        controller.OnMouseMiddleButtonDown(new Point(10, 10));
        Assert.True(controller.IsDragging);
        controller.CancelDrag();
        Assert.False(controller.IsDragging);

        var translationBefore = camera.ParentTransform.Translation;
        controller.OnMouseMove(new Point(100, 100));
        Assert.Equal(translationBefore, camera.ParentTransform.Translation);
    }

    [Theory]
    [InlineData(50f, 26.991467f)]
    [InlineData(24f, 53.130102f)]
    [InlineData(100f, 13.685549f)]
    [InlineData(0f, 26.991467f)]
    public void PerspectiveViewportMapsLensLengthUsing35mmFilmGate(float lensLength, float expectedFov)
    {
        var viewport = new DxfViewportData(
            CenterX: 0f,
            CenterY: 0f,
            Width: 200f,
            Height: 100f,
            ViewCenterX: 0f,
            ViewCenterY: 0f,
            ViewHeight: 20f,
            TargetX: 0f,
            TargetY: 0f,
            TargetZ: 0f,
            DirectionX: 0f,
            DirectionY: 0f,
            DirectionZ: 1f,
            TwistAngle: 0f,
            LensLength: lensLength,
            IsPerspective: true,
            IsClipped: false,
            RenderMode: ACadSharp.RenderMode.GouraudShaded,
            FrozenLayers: new HashSet<string>(StringComparer.OrdinalIgnoreCase));

        var view = DxfViewportCamera.CreateView(viewport);
        Assert.Equal(expectedFov, view.FieldOfViewDegrees, 3);

        var expectedHalfSpan = (view.Eye - view.Target).Length * MathF.Tan(Common.Deg2Rad(view.FieldOfViewDegrees) * 0.5f);
        Assert.Equal(10f, expectedHalfSpan, 3);
    }

    [Fact]
    public void EntityPickerRejectsBehindSegmentsAndUsesScaleInvariantThresholds()
    {
        // Segment strictly behind ray origin must be rejected.
        var behind = CreateLineGeometry(new Vec3(0f, 0f, -10f), new Vec3(0f, 0f, -20f));
        Assert.False(EntityPicker.TryPickGeometry(
            behind.Geometry, behind.Vertices, [],
            Vec3.Zero, new Vec3(0f, 0f, 1f), _ => 1f, out _, out _));

        // Segment crossing z=0 from behind to in front must pick on the forward half-space.
        var crossing = CreateLineGeometry(new Vec3(0.1f, 0f, -10f), new Vec3(0.1f, 0f, 10f));
        Assert.True(EntityPicker.TryPickGeometry(
            crossing.Geometry, crossing.Vertices, [],
            Vec3.Zero, new Vec3(0f, 0f, 1f), _ => 0.5f, out var crossingId, out var crossingDist));
        Assert.Equal(1, crossingId);
        Assert.True(crossingDist >= 0f);

        // Nearly parallel long segment picks cleanly without blowing up.
        var parallel = CreateLineGeometry(new Vec3(0.2f, 0f, 5f), new Vec3(0.2f, 0f, 1005f));
        Assert.True(EntityPicker.TryPickGeometry(
            parallel.Geometry, parallel.Vertices, [],
            Vec3.Zero, new Vec3(0f, 0f, 1f), _ => 0.5f, out var parallelId, out var parallelDist));
        Assert.Equal(1, parallelId);
        Assert.Equal(5f, parallelDist, 3);

        // Tiny triangle (side 1e-4, area2 = 1e-8) must still be pickable by a perpendicular ray.
        var tinyTri = CreateTriangleGeometry(
            new Vec3(0f, 0f, 1f),
            new Vec3(1e-4f, 0f, 1f),
            new Vec3(0f, 1e-4f, 1f));
        Assert.True(EntityPicker.TryPickGeometry(
            tinyTri.Geometry, tinyTri.Vertices, [],
            new Vec3(2e-5f, 2e-5f, 0f), new Vec3(0f, 0f, 1f), _ => 0.1f, out var tinyId, out var tinyDist));
        Assert.Equal(1, tinyId);
        Assert.Equal(1f, tinyDist, 4);

        // Huge triangle (side 1e4) must reject a grazing ray with |cos(angle)| <= 1e-6.
        var hugeTri = CreateTriangleGeometry(
            new Vec3(0f, 0f, 0f),
            new Vec3(1e4f, 0f, 0f),
            new Vec3(0f, 1e4f, 0f));
        var grazingDir = new Vec3(1f, 0f, 1e-7f);
        grazingDir = grazingDir / grazingDir.Length;
        Assert.False(EntityPicker.TryPickGeometry(
            hugeTri.Geometry, hugeTri.Vertices, [],
            new Vec3(-10f, 10f, 0f), grazingDir, _ => 1f, out _, out _));
    }

    [Fact]
    public void ViewerLayerHotkeysStopAtNineAndDpiResizeRoundsSubpixels()
    {
        RunOnSta(() =>
        {
            var viewer = new ViewerControl();
            var scene = GetPrivateField<Scene>(viewer, "testScene");
            for (var i = 0; i < 12; i++)
                scene.Layers.Add(new Layer($"Layer{i}") { Enable = true });

            var onKeyUp = typeof(ViewerControl).GetMethod("OnKeyUp", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var keySource = new DummyPresentationSource();

            // By default, layer hotkeys are disabled so D0/D9 must NOT alter layer visibility.
            Assert.False(viewer.InteractionOptions.EnableLayerHotkeys);
            onKeyUp.Invoke(viewer, [new KeyEventArgs(Keyboard.PrimaryDevice, keySource, 0, Key.D9) { RoutedEvent = Keyboard.KeyUpEvent }]);
            Assert.All(scene.Layers, layer => Assert.True(layer.Enable));

            // Opt in to layer hotkeys and verify D1+9 does not isolate a 10th layer while D9 isolates index 8.
            viewer.InteractionOptions = new ViewerInteractionOptions { EnableLayerHotkeys = true };

            // Simulate Key.D1 + 9 (Key.A in WPF Key enum) — must NOT isolate a 10th layer.
            var invalidKeyArgs = new KeyEventArgs(Keyboard.PrimaryDevice, keySource, 0, Key.D1 + 9)
            {
                RoutedEvent = Keyboard.KeyUpEvent
            };
            onKeyUp.Invoke(viewer, [invalidKeyArgs]);
            Assert.All(scene.Layers, layer => Assert.True(layer.Enable));

            // Key.D9 isolates layer index 8 (9th layer).
            var validKeyArgs = new KeyEventArgs(Keyboard.PrimaryDevice, keySource, 0, Key.D9)
            {
                RoutedEvent = Keyboard.KeyUpEvent
            };
            onKeyUp.Invoke(viewer, [validKeyArgs]);
            Assert.True(scene.Layers[8].Enable);
            Assert.Single(scene.Layers, layer => layer.Enable);

            // Subpixel logical size clamps framebuffer dimensions to at least 1x1.
            var applySize = typeof(ViewerControl).GetMethod("ApplyFramebufferSize", BindingFlags.Instance | BindingFlags.NonPublic)!;
            applySize.Invoke(viewer, [new Size(0.4, 0.4)]);
            var mainCamera = GetPrivateField<Camera>(viewer, "mainCamera");
            Assert.Equal(1, mainCamera.Width);
            Assert.Equal(1, mainCamera.Height);

            // DPI update scales framebuffer size accordingly.
            var onDpiChanged = typeof(ViewerControl).GetMethod("OnDpiChanged", BindingFlags.Instance | BindingFlags.NonPublic)!;
            onDpiChanged.Invoke(viewer, [new DpiScale(1.0, 1.0), new DpiScale(2.0, 1.5)]);
            applySize.Invoke(viewer, [new Size(100, 200)]);
            Assert.Equal(200, mainCamera.Width);
            Assert.Equal(300, mainCamera.Height);
        });
    }

    [Fact]
    public void InitialPaperLayoutFitsFirstFramebufferAndPreparesModelCamera()
    {
        RunOnSta(() =>
        {
            var viewer = new ViewerControl();
            var main = GetPrivateField<Camera>(viewer, "mainCamera");
            var controller = new CameraController(main);
            SetPrivateField(viewer, "mainCameraController", controller);
            SetPrivateField(viewer, "pendingInitialCameraFit", true);
            var bounds = MakeBounds(Vec3.Zero, new Vec3(300, 100, 0));
            GetPrivateField<Scene>(viewer, "testScene").AABB = bounds;
            using var paper = new Scene();
            using var border = new Scene();
            var data = new DxfLayoutSceneData("Detail", 2, paper, null, border, bounds, bounds, default, []);
            var camera = new Camera();
            var paperController = new CameraController(camera, adjustOrthographicDistance: false);
            DxfViewportCamera.ConfigurePaper(camera, bounds, main.Width, main.Height);
            var layout = new ViewerControl.LoadedLayout(data, null!, null, null!, camera, paperController, []);
            SetPrivateField(viewer, "activeLayout", layout);

            var applySize = typeof(ViewerControl).GetMethod("ApplyFramebufferSize", BindingFlags.Instance | BindingFlags.NonPublic)!;
            applySize.Invoke(viewer, [new Size(200, 600)]);
            Assert.True(camera.Width * camera.OrthoScale >= bounds.Size().X);
            Assert.True(main.Width * main.OrthoScale >= bounds.Size().X);
            Assert.Equal(main.Width, controller.InitCamera.Width);
            Assert.False(GetPrivateField<bool>(viewer, "pendingInitialCameraFit"));
            var initialScale = camera.OrthoScale;
            camera.OrthoScale /= 2;
            applySize.Invoke(viewer, [new Size(220, 600)]);
            Assert.Equal(initialScale / 2, camera.OrthoScale, 5);
            paperController.Reset();
            Assert.Equal(initialScale, camera.OrthoScale, 5);
        });
    }

    [Fact]
    public void SupersededLoadReturnsFailedWithoutPollutingLastResult()
    {
        RunOnSta(() =>
        {
            var viewer = new ViewerControl();
            var previousResult = new DxfLoadResult(DxfLoadStatus.Success, loadedEntityCount: 5);
            typeof(ViewerControl).GetProperty(nameof(ViewerControl.LastDxfLoadResult))!
                .SetValue(viewer, previousResult);

            var loadCoordinator = GetPrivateField<DxfLoadCoordinator>(viewer, "loadCoordinator");
            var firstTask = viewer.LoadDxfAsyncCore("missing-first.dxf", CancellationToken.None, outcome => outcome.Result);
            var secondRequest = loadCoordinator.Begin(CancellationToken.None);
            loadCoordinator.Complete(secondRequest);

            var firstResult = firstTask.GetAwaiter().GetResult();
            Assert.Equal(DxfLoadStatus.Superseded, firstResult.Status);
            Assert.Equal(DxfLoadErrorCode.Superseded, firstResult.ErrorCode);
            Assert.Equal("Load superseded.", firstResult.ErrorMessage);
            Assert.Same(previousResult, viewer.LastDxfLoadResult);
        });
    }

    [Fact]
    public void OverlappingViewportsPickTopmostAndCenterAndFitTargetsEnteredViewport()
    {
        RunOnSta(() =>
        {
            var viewer = new ViewerControl();
            var mainCamera = GetPrivateField<Camera>(viewer, "mainCamera");
            mainCamera.Width = 200;
            mainCamera.Height = 200;
            var mainController = new CameraController(mainCamera);
            SetPrivateField(viewer, "mainCameraController", mainController);

            var vpData1 = CreateViewportData(centerX: 50f, centerY: 50f, width: 100f, height: 100f);
            var vpData2 = CreateViewportData(centerX: 60f, centerY: 60f, width: 100f, height: 100f);
            var cam1 = new Camera();
            var cam2 = new Camera();
            DxfViewportCamera.Configure(cam1, vpData1, 100, 100);
            DxfViewportCamera.Configure(cam2, vpData2, 100, 100);
            var vp1 = new ViewerControl.LoadedViewport(vpData1, cam1, []);
            var vp2 = new ViewerControl.LoadedViewport(vpData2, cam2, []);

            var paperBounds = MakeBounds(new Vec3(0, 0, 0), new Vec3(200, 200, 0));
            var paperCamera = new Camera();
            var paperController = new CameraController(paperCamera, adjustOrthographicDistance: false);
            DxfViewportCamera.ConfigurePaper(paperCamera, paperBounds, 200, 200);
            var layoutData = new DxfLayoutSceneData("Layout1", 1, new Scene(), null, new Scene(), paperBounds, paperBounds, default, [vpData1, vpData2]);
            var layout = new ViewerControl.LoadedLayout(layoutData, null!, null, null!, paperCamera, paperController, [vp1, vp2]);
            SetPrivateField(viewer, "activeLayout", layout);

            var tryGetViewportAt = typeof(ViewerControl).GetMethod("TryGetViewportAt", BindingFlags.Instance | BindingFlags.NonPublic)!;
            object?[] args = [new Point(100, 100), null, null];
            var found = (bool)tryGetViewportAt.Invoke(viewer, args)!;
            Assert.True(found);
            Assert.Same(vp2, args[1]);

            // When entered into a viewport, CenterAndFitEntity must modify enteredViewportCamera, not mainCamera.
            var mainPosBefore = mainCamera.ParentTransform.Translation;
            var enteredCam = new Camera { Width = 200, Height = 200, IsOrtho = true };
            var enteredCtrl = new CameraController(enteredCam, adjustOrthographicDistance: false);
            SetPrivateField(viewer, "enteredViewport", vp2);
            SetPrivateField(viewer, "enteredViewportCamera", enteredCam);
            SetPrivateField(viewer, "enteredViewportController", enteredCtrl);

            var scene = GetPrivateField<Scene>(viewer, "testScene");
            var entityId = scene.RegisterSceneEntity("2A", "LINE", "0");
            Assert.True(scene.TryGetSceneEntity(entityId, out var entity) && entity != null);
            entity.AABB = MakeBounds(new Vec3(500, 600, 0), new Vec3(540, 620, 0));

            Assert.True(viewer.CenterAndFitEntity(entityId));
            Assert.Equal(mainPosBefore, mainCamera.ParentTransform.Translation);
            Assert.Equal(new Vector3(520f, 610f, 0f), enteredCam.ParentTransform.Translation);
        });
    }

    [Fact]
    public void PaperSpaceCameraConfigurePreservesCenterAcrossStateRoundTripAndZoomToWindow()
    {
        var paperBounds = MakeBounds(new Vec3(10, 20, 0), new Vec3(210, 120, 0));
        var paperCamera = new Camera();
        var controller = new CameraController(paperCamera, adjustOrthographicDistance: false);

        DxfViewportCamera.ConfigurePaper(paperCamera, paperBounds, 400, 200);
        Assert.Equal(new Vector3(110f, 70f, 0f), paperCamera.ParentTransform.Translation);
        Assert.Equal(new Vector3(0f, 0f, 1000f), paperCamera.LocalTransform.Translation);

        var captured = ViewerCameraMath.CaptureCameraState(paperCamera, Vec3d.Zero);
        Assert.Equal(110.0, captured.Target.X, 4);
        Assert.Equal(70.0, captured.Target.Y, 4);
        Assert.Equal(0.0, captured.Target.Z, 4);
        Assert.Equal(1000.0, captured.Distance, 4);

        var initialScale = captured.OrthoScale;
        ViewerCameraMath.ApplyCameraState(
            paperCamera,
            controller,
            captured with { OrthoScale = initialScale * 0.5 },
            Vec3d.Zero,
            paperBounds,
            allowProjectionChange: false);

        Assert.Equal(110f, paperCamera.ParentTransform.Translation.X, 3);
        Assert.Equal(70f, paperCamera.ParentTransform.Translation.Y, 3);
        Assert.Equal(0f, paperCamera.ParentTransform.Translation.Z, 3);
        Assert.Equal(initialScale * 0.5, paperCamera.OrthoScale, 5);

        var worldMatrix = paperCamera.LocalTransform.GetMatrix() * paperCamera.ParentTransform.GetMatrix();
        var worldPos = Vector3.TransformPosition(Vector3.Zero, worldMatrix);
        Assert.Equal(110f, worldPos.X, 3);
        Assert.Equal(70f, worldPos.Y, 3);
        Assert.Equal(1000f, worldPos.Z, 3);

        var scaleBeforeBoxZoom = paperCamera.OrthoScale;
        Assert.True(ViewerCameraMath.TryZoomToWindow(
            paperCamera,
            controller,
            new DpiScale(1, 1),
            new Point(100, 50),
            new Point(300, 150)));
        Assert.Equal(110f, paperCamera.ParentTransform.Translation.X, 3);
        Assert.Equal(70f, paperCamera.ParentTransform.Translation.Y, 3);
        Assert.Equal(scaleBeforeBoxZoom * 0.5f, paperCamera.OrthoScale, 5);
    }

#if NET10_0_OR_GREATER
    [Fact]
    public void DemoLayoutComboBoxShowsCurrentTabAcrossLoadsAndManualChanges()
    {
        RunOnSta(() =>
        {
            using var viewer = new ViewerControl();
            using var presenter = new MainPresenter(viewer);
            var combo = new ComboBox { DataContext = presenter };
            combo.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(nameof(MainPresenter.LayoutOptions)));
            combo.SetBinding(ComboBox.SelectedItemProperty, new Binding(nameof(MainPresenter.SelectedLayoutOption))
            {
                Mode = BindingMode.TwoWay
            });

            void AssertSelection(int index, string name)
            {
                Assert.Equal(name, viewer.ActiveLayoutName);
                Assert.Equal(index, combo.SelectedIndex);
                Assert.Equal(name, combo.SelectedItem);
                Assert.Equal(name, combo.Text);
            }

            var layouts = GetPrivateField<List<ViewerControl.LoadedLayout>>(viewer, "loadedLayouts");
            static ViewerControl.LoadedLayout CreateLayout(string name)
            {
                var data = new DxfLayoutSceneData(name, 1, new Scene(), null, new Scene(), default, default, default, []);
                var camera = new Camera();
                return new ViewerControl.LoadedLayout(data, new RenderScene(data.PaperScene, null!),
                    null, new RenderScene(data.ViewportBorderScene, null!), camera, new CameraController(camera), []);
            }

            var changed = GetPrivateField<EventHandler>(viewer, nameof(ViewerControl.ActiveLayoutChanged));
            var completed = GetPrivateField<EventHandler<DxfLoadCompletedEventArgs>>(viewer, nameof(ViewerControl.LoadCompleted));
            var success = new DxfLoadCompletedEventArgs("test.dxf", new DxfLoadResult(DxfLoadStatus.Success));
            AssertSelection(0, "Model");
            layouts.Add(CreateLayout("Detail"));
            changed(viewer, EventArgs.Empty);
            completed(viewer, success);
            AssertSelection(0, "Model");

            Assert.True(viewer.SetActiveLayout("Detail"));
            completed(viewer, success);
            AssertSelection(1, "Detail");
            layouts.Insert(0, CreateLayout("Overview"));
            changed(viewer, EventArgs.Empty);
            completed(viewer, success);
            AssertSelection(2, "Detail");
            completed(viewer, new DxfLoadCompletedEventArgs("missing.dxf", new DxfLoadResult(DxfLoadStatus.Failed)));
            AssertSelection(2, "Detail");

            layouts.Reverse();
            changed(viewer, EventArgs.Empty);
            AssertSelection(1, "Detail");
            combo.SelectedIndex = 0;
            AssertSelection(0, "Model");
            Assert.Equal(new[] { "Model", "Detail", "Overview" }, combo.Items.Cast<string>());
        });
    }

    [Fact]
    public void MainPresenterMapsShadedResyncsLayoutAndPreservesLayersOnLoad()
    {
        RunOnSta(() =>
        {
            var viewer = new ViewerControl();
            var scene = GetPrivateField<Scene>(viewer, "testScene");
            var layer = new Layer("HiddenLayer") { Enable = false };
            scene.Layers.Add(layer);
            var entityId = scene.RegisterSceneEntity("1", "LINE", "HiddenLayer");
            Assert.True(scene.TryGetSceneEntity(entityId, out var entity) && entity != null);
            entity.AABB = MakeBounds(Vec3.Zero, new Vec3(10, 0, 0));

            var presenter = new MainPresenter(viewer);
            presenter.SelectedVisualStyleOption = MainPresenter.StyleShaded;
            Assert.Equal(VisualStyle.Shaded, viewer.VisualStyle);

            // SyncLayoutOptions must raise PropertyChanged even when ActiveLayoutName stays "Model".
            var layoutNotifications = 0;
            presenter.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MainPresenter.SelectedLayoutOption))
                    layoutNotifications++;
            };
            typeof(MainPresenter).GetMethod("SyncLayoutOptions", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(presenter, null);
            Assert.Equal("Model", presenter.SelectedLayoutOption);
            Assert.True(layoutNotifications > 0);

            // Successful load must NOT force ShowAllLayers and must sync visual style from viewer.
            viewer.VisualStyle = VisualStyle.Hidden;
            var applyLoadResult = typeof(MainPresenter).GetMethod("ApplyLoadResult", BindingFlags.Instance | BindingFlags.NonPublic)!;
            applyLoadResult.Invoke(presenter, [new DxfLoadResult(DxfLoadStatus.Success, loadedEntityCount: 1)]);
            Assert.False(layer.Enable);
            Assert.Equal(MainPresenter.StyleHidden, presenter.SelectedVisualStyleOption);
            Assert.Single(presenter.EntityTree);

            // Failed load with existing layers must preserve tree and layer visibility.
            applyLoadResult.Invoke(presenter, [new DxfLoadResult(DxfLoadStatus.Failed, errorMessage: "boom")]);
            Assert.False(layer.Enable);
            Assert.Single(presenter.EntityTree);
        });
    }

    [Fact]
    public void MainPresenterEntitySearchFiltersMatchesSyncsVisibilitySelectionAndCyclesMatches()
    {
        RunOnSta(() =>
        {
            using var viewer = new ViewerControl();
            var mainCamera = GetPrivateField<Camera>(viewer, "mainCamera");
            mainCamera.Width = 200;
            mainCamera.Height = 200;
            SetPrivateField(viewer, "mainCameraController", new CameraController(mainCamera));

            var scene = GetPrivateField<Scene>(viewer, "testScene");
            var walls = new Layer("Walls") { Enable = true };
            var doors = new Layer("Doors") { Enable = true };
            scene.Layers.Add(walls);
            scene.Layers.Add(doors);

            SceneEntity AddEntity(string handle, string type, Layer layer, Vec3 min, Vec3 max, bool hasGeometry = true)
            {
                var id = scene.RegisterSceneEntity(handle, type, layer.Name);
                Assert.True(scene.TryGetSceneEntity(id, out var entity) && entity != null);
                if (hasGeometry)
                {
                    entity.AABB = MakeBounds(min, max);
                    var geometry = new SceneGeometry
                    {
                        primitiveType = GeometryPrimitive.Lines,
                        vertexOffset = scene.Vertices.Count,
                        vertexCount = 2
                    };
                    scene.Vertices.Add(new Vertex(min));
                    scene.Vertices.Add(new Vertex(max));
                    var range = new EntityGeometryRange(entity, 0, 2, 0, 0);
                    geometry.EntityRanges.Add(range);
                    entity.GeometryRanges.Add(range);
                    layer.Drawables.Add(geometry);
                }

                return entity;
            }

            var wallLine = AddEntity("2A", "LINE", walls, new Vec3(0, 0, 0), new Vec3(10, 0, 0));
            var wallCircle = AddEntity("3B", "CIRCLE", walls, new Vec3(20, 0, 0), new Vec3(30, 10, 0));
            var doorSkipped = AddEntity("4C", "INSERT", doors, Vec3.Zero, Vec3.Zero, hasGeometry: false);
            var doorArc = AddEntity("5D", "ARC", doors, new Vec3(40, 0, 0), new Vec3(50, 10, 0));

            using var presenter = new MainPresenter(viewer);
            var applyLoadResult = typeof(MainPresenter).GetMethod("ApplyLoadResult", BindingFlags.Instance | BindingFlags.NonPublic)!;
            applyLoadResult.Invoke(presenter, [new DxfLoadResult(DxfLoadStatus.Success, loadedEntityCount: 3, skippedEntityCount: 1)]);

            Assert.Equal(2, presenter.EntityTree.Count);
            Assert.Equal(string.Empty, presenter.EntitySearchSummaryText);
            Assert.Equal(Visibility.Collapsed, presenter.ClearEntitySearchVisibility);
            Assert.Equal(Visibility.Collapsed, presenter.EntitySearchEmptyVisibility);

            // Search by type (case-insensitive)
            presenter.EntitySearchText = "circle";
            Assert.Single(presenter.EntityTree);
            Assert.Equal("Walls (1/2)", presenter.EntityTree[0].DisplayName);
            Assert.True(presenter.EntityTree[0].IsExpanded);
            Assert.Equal(wallCircle.Id, presenter.EntityTree[0].Children[0].Id);
            Assert.Equal("匹配 1 / 4", presenter.EntitySearchSummaryText);
            Assert.Equal(Visibility.Visible, presenter.ClearEntitySearchVisibility);
            Assert.Equal(Visibility.Collapsed, presenter.EntitySearchEmptyVisibility);

            // Search by handle with and without '#'
            presenter.EntitySearchText = "2a";
            Assert.Single(presenter.EntityTree);
            Assert.Equal(wallLine.Id, presenter.EntityTree[0].Children[0].Id);
            presenter.EntitySearchText = "#2A";
            Assert.Single(presenter.EntityTree);
            Assert.Equal(wallLine.Id, presenter.EntityTree[0].Children[0].Id);

            // Search by layer name
            presenter.EntitySearchText = "Walls";
            Assert.Single(presenter.EntityTree);
            Assert.Equal("Walls (2)", presenter.EntityTree[0].DisplayName);
            Assert.Equal("匹配 2 / 4", presenter.EntitySearchSummaryText);

            // Multi-token AND across layer + type
            presenter.EntitySearchText = "walls line";
            Assert.Single(presenter.EntityTree);
            Assert.Equal("Walls (1/2)", presenter.EntityTree[0].DisplayName);
            Assert.Equal(wallLine.Id, presenter.EntityTree[0].Children[0].Id);

            // Search skipped entities
            presenter.EntitySearchText = "跳过";
            Assert.Single(presenter.EntityTree);
            Assert.Equal(doorSkipped.Id, presenter.EntityTree[0].Children[0].Id);
            Assert.False(presenter.SelectNextSearchMatch());

            // No-match state
            presenter.EntitySearchText = "nonexistent-entity-xyz";
            Assert.Empty(presenter.EntityTree);
            Assert.Equal("无匹配实体", presenter.EntitySearchSummaryText);
            Assert.Equal(Visibility.Visible, presenter.EntitySearchEmptyVisibility);

            // Selection preservation across filtering & clearing stale selection on filtered-out items
            presenter.ClearEntitySearch();
            Assert.Equal(2, presenter.EntityTree.Count);
            Assert.Equal(string.Empty, presenter.EntitySearchSummaryText);
            Assert.Equal(Visibility.Collapsed, presenter.ClearEntitySearchVisibility);
            Assert.Equal(Visibility.Collapsed, presenter.EntitySearchEmptyVisibility);

            Assert.True(viewer.SelectActiveLayoutEntity(wallLine.Id));
            presenter.EntitySearchText = "Doors";
            Assert.Equal(wallLine.Id, viewer.SelectedEntity?.Id);

            // Forward/backward match cycling skips doorSkipped (HasGeometry == false)
            Assert.True(presenter.SelectNextSearchMatch(backwards: false));
            Assert.Equal(doorArc.Id, viewer.SelectedEntity?.Id);
            Assert.True(presenter.EntityTree[0].Children.Single(c => c.Id == doorArc.Id).IsSelected);

            // Toggling filtered layer eye updates both filtered and unfiltered siblings
            presenter.OnLayerEyeToggled(presenter.EntityTree[0], false);
            Assert.False(doors.Enable);
            Assert.False(presenter.EntityTree[0].IsVisible);

            // External viewer layer visibility change while filtered keeps unfiltered siblings in sync
            presenter.EntitySearchText = "circle";
            Assert.Single(presenter.EntityTree);
            viewer.SetLayerVisibility("Walls", false);
            Assert.False(presenter.EntityTree[0].IsVisible);
            Assert.False(presenter.EntityTree[0].Children[0].IsVisible);

            // Clear search: verify stale selection on wallLine was cleared and all siblings reflect layer visibility
            presenter.ClearEntitySearch();
            var restoredWalls = presenter.EntityTree.Single(l => l.Name == "Walls");
            var restoredDoors = presenter.EntityTree.Single(l => l.Name == "Doors");
            Assert.False(restoredWalls.IsVisible);
            Assert.All(restoredWalls.Children, c => Assert.False(c.IsVisible));
            Assert.False(restoredDoors.IsVisible);
            Assert.False(restoredWalls.Children.Single(c => c.Id == wallLine.Id).IsSelected);
            Assert.False(restoredDoors.Children.Single(c => c.Id == doorArc.Id).IsSelected);

            // Re-enable layers and verify forward & backward wrap-around cycling across layers
            viewer.SetLayerVisibility("Walls", true);
            viewer.SetLayerVisibility("Doors", true);
            Assert.True(restoredWalls.IsVisible);
            Assert.All(restoredWalls.Children, c => Assert.True(c.IsVisible));
            Assert.True(restoredDoors.IsVisible);

            viewer.ClearEntitySelection();
            Assert.True(presenter.SelectNextSearchMatch(backwards: false));
            Assert.Equal(doorArc.Id, viewer.SelectedEntity?.Id);
            Assert.True(presenter.SelectNextSearchMatch(backwards: false));
            Assert.Equal(wallLine.Id, viewer.SelectedEntity?.Id);
            Assert.True(presenter.SelectNextSearchMatch(backwards: false));
            Assert.Equal(wallCircle.Id, viewer.SelectedEntity?.Id);
            Assert.True(presenter.SelectNextSearchMatch(backwards: true));
            Assert.Equal(wallLine.Id, viewer.SelectedEntity?.Id);
            Assert.True(presenter.SelectNextSearchMatch(backwards: true));
            Assert.Equal(doorArc.Id, viewer.SelectedEntity?.Id);
        });
    }
#endif

    private static AABB MakeBounds(Vec3 min, Vec3 max) => new() { Min = min, Max = max };

    private static DxfViewportData CreateViewportData(float centerX, float centerY, float width, float height) => new(
        CenterX: centerX,
        CenterY: centerY,
        Width: width,
        Height: height,
        ViewCenterX: 0f,
        ViewCenterY: 0f,
        ViewHeight: 100f,
        TargetX: 0f,
        TargetY: 0f,
        TargetZ: 0f,
        DirectionX: 0f,
        DirectionY: 0f,
        DirectionZ: 1f,
        TwistAngle: 0f,
        LensLength: 50f,
        IsPerspective: false,
        IsClipped: false,
        RenderMode: ACadSharp.RenderMode.Optimized2D,
        FrozenLayers: new HashSet<string>(StringComparer.OrdinalIgnoreCase));

    private static (SceneGeometry Geometry, List<Vertex> Vertices) CreateLineGeometry(Vec3 start, Vec3 end)
    {
        var entity = new SceneEntity(1, "1", "LINE", "0");
        var vertices = new List<Vertex>
        {
            new() { Position = start },
            new() { Position = end }
        };
        var geom = new SceneGeometry
        {
            primitiveType = GeometryPrimitive.Lines,
            vertexOffset = 0,
            vertexCount = 2
        };
        geom.EntityRanges.Add(new EntityGeometryRange(entity, 0, 2, 0, 0));
        return (geom, vertices);
    }

    private static (SceneGeometry Geometry, List<Vertex> Vertices) CreateTriangleGeometry(Vec3 a, Vec3 b, Vec3 c)
    {
        var entity = new SceneEntity(1, "1", "3DFACE", "0");
        var vertices = new List<Vertex>
        {
            new() { Position = a },
            new() { Position = b },
            new() { Position = c }
        };
        var geom = new SceneGeometry
        {
            primitiveType = GeometryPrimitive.Triangles,
            vertexOffset = 0,
            vertexCount = 3
        };
        geom.EntityRanges.Add(new EntityGeometryRange(entity, 0, 3, 0, 0));
        return (geom, vertices);
    }

    private static T GetPrivateField<T>(object target, string name) =>
        (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    private static void SetPrivateField(object target, string name, object? value) =>
        target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);

    private sealed class DummyPresentationSource : PresentationSource
    {
        public override bool IsDisposed => false;
        public override System.Windows.Media.Visual RootVisual { get; set; } = null!;
        protected override System.Windows.Media.CompositionTarget GetCompositionTargetCore() => null!;
    }

    private static void RunOnSta(Action action)
    {
        Exception? exception = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception error)
            {
                exception = error;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (exception != null)
            ExceptionDispatchInfo.Capture(exception).Throw();
    }
}
