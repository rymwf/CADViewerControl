// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Objects;
using ACadSharp.Tables;
using CadViewer3D;
using CadViewer3D.Camera;
using CadViewer3D.Load;
using CadViewer3D.Mathematics;
using CadViewer3D.Render;
using CadViewer3D.Scene;
using CSMath;
using Xunit;
using Color = ACadSharp.Color;
using Layer = CadViewer3D.Scene.Layer;
using LineType = ACadSharp.Tables.LineType;
using Scene = CadViewer3D.Scene.Scene;
using ViewerControl = CadViewer3D.CADViewerControl;

namespace CADViewerControl.Tests;

public sealed class Tier3RegressionTests : IDisposable
{
    private readonly string _tempDir;

    public Tier3RegressionTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"cadviewer-tier3-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public void OrderedPlanarSurfaceMeshSplitsThreeEdgeRoles()
    {
        var scene = new Scene();
        var layer = new Layer("0");
        scene.Layers.Add(layer);
        var entityId = scene.RegisterSceneEntity("1", "3DFACE", "0");
        Assert.True(scene.TryGetSceneEntity(entityId, out var entity) && entity != null);

        var geom = new SceneGeometry
        {
            primitiveType = GeometryPrimitive.Triangles,
            vertexOffset = 0,
            firstIndex = 0,
            indexCount = 3,
            edgeFirstIndex = 0,
            edgeIndexCount = 2,
            facetEdgeFirstIndex = 2,
            facetEdgeIndexCount = 2,
            silhouetteEdgeFirstIndex = 4,
            silhouetteEdgeIndexCount = 2,
            IsPlanar2D = true,
            DrawOrderKey = new EntityDrawOrderKey(1),
            RenderState = new GeometryRenderState
            {
                Role = GeometryRenderRole.SurfaceMeshFill,
                EdgePolicy = GeometryEdgePolicy.Generate,
                MaterialColor = 0x11223344,
                HasMaterial = true
            }
        };
        geom.EntityRanges.Add(new EntityGeometryRange(
            entity,
            firstVertex: 0,
            vertexCount: 3,
            firstIndex: 0,
            indexCount: 3,
            bounds: new AABB { Min = Vec3.Zero, Max = new Vec3(10, 10, 0) },
            drawOrderKey: new EntityDrawOrderKey(1),
            isPlanar2D: true));
        layer.Drawables.Add(geom);

        var index = SceneSpatialIndex.Build(scene.Layers);
        var entriesField = typeof(SceneSpatialIndex).GetField("orderedPlanarEntries", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var entries = (System.Collections.IList)entriesField.GetValue(index)!;
        Assert.Single(entries);

        var entry = (OrderedPlanarEntry)entries[0]!;
        Assert.NotNull(entry.EdgeCommands);
        Assert.Equal(3, entry.EdgeCommands!.Length);
        Assert.Equal(GeometryRenderRole.SurfaceMeshIsoline, entry.EdgeCommands[0].Key.RenderKey.Role);
        Assert.Equal(GeometryRenderRole.SurfaceMeshFacetEdge, entry.EdgeCommands[1].Key.RenderKey.Role);
        Assert.Equal(GeometryRenderRole.SurfaceMeshSilhouetteEdge, entry.EdgeCommands[2].Key.RenderKey.Role);
        Assert.All(entry.EdgeCommands, edge => Assert.False(edge.Key.RenderKey.HasMaterial));
    }

    [Fact]
    public void HatchGradientHonorsStopPositionsAndByLayerColor()
    {
        var scene = new Scene();
        var issues = new List<DxfLoadIssue>();
        using var fonts = new FontCatalog(_tempDir, FontOptions.Default, issues);
        var context = new LoadContext(_tempDir, issues, new HatchPatternCatalog(_tempDir, [], CancellationToken.None), fonts);
        var layer = new ACadSharp.Tables.Layer("GradLayer") { Color = new Color(255, 0, 0) };

        var defaultStops = new HatchGradientPattern("LINEAR")
        {
            Angle = 0,
            Shift = 0,
            Colors =
            [
                new GradientColor { Value = 0.0, Color = Color.ByLayer },
                new GradientColor { Value = 1.0, Color = new Color(0, 0, 255) }
            ]
        };
        var narrowStops = new HatchGradientPattern("LINEAR")
        {
            Angle = 0,
            Shift = 0,
            Colors =
            [
                new GradientColor { Value = 0.4, Color = Color.ByLayer },
                new GradientColor { Value = 0.6, Color = new Color(0, 0, 255) }
            ]
        };

        Assert.True(HatchConversion.TryGetHatchGradientTexture(scene, context, defaultStops, out var defaultIdx, out _, layer));
        Assert.True(HatchConversion.TryGetHatchGradientTexture(scene, context, narrowStops, out var narrowIdx, out _, layer));
        Assert.NotEqual(defaultIdx, narrowIdx);

        // At u = 0.25: defaultStops blends 25% toward blue; narrowStops clamps to 0.0 (pure layer red).
        var defaultTex = scene.ImageTextures[defaultIdx];
        var narrowTex = scene.ImageTextures[narrowIdx];
        var sampleX = (int)(defaultTex.Width * 0.25);
        var sampleOffset = sampleX * 4;

        Assert.Equal(255, narrowTex.Pixels[sampleOffset]);
        Assert.Equal(0, narrowTex.Pixels[sampleOffset + 2]);
        Assert.True(defaultTex.Pixels[sampleOffset + 2] > 50, "Default stop texture must blend blue at u=0.25.");
    }

    [Fact]
    public void HatchAssociativeLineFallbackProjectsWcsIntoHatchOcs()
    {
        var scene = new Scene();
        var issues = new List<DxfLoadIssue>();
        using var fonts = new FontCatalog(_tempDir, FontOptions.Default, issues);
        var context = new LoadContext(_tempDir, issues, new HatchPatternCatalog(_tempDir, [], CancellationToken.None), fonts);

        // Hatch lies on a vertical plane (Normal = UnitY). Its OCS spans X/Z in WCS.
        var hatch = new Hatch
        {
            Normal = XYZ.AxisY,
            Elevation = 0,
            IsSolid = true,
            Layer = new ACadSharp.Tables.Layer("0")
        };
        var path = new Hatch.BoundaryPath();
        var corners = new[]
        {
            new XYZ(0, 0, 0),
            new XYZ(10, 0, 0),
            new XYZ(10, 0, 10),
            new XYZ(0, 0, 10)
        };
        for (var i = 0; i < corners.Length; i++)
            path.Entities.Add(new Line(corners[i], corners[(i + 1) % corners.Length]));
        hatch.Paths.Add(path);

        Assert.True(HatchConversion.Convert(scene, hatch, context));
        Assert.NotEmpty(scene.Vertices);
    }

    [Fact]
    public void XClipFrameInheritsInsertColorAndLineWeight()
    {
        var scene = new Scene();
        var layer = new Layer("0");
        scene.Layers.Add(layer);
        var issues = new List<DxfLoadIssue>();
        using var fonts = new FontCatalog(_tempDir, FontOptions.Default, issues);
        var context = new LoadContext(_tempDir, issues, new HatchPatternCatalog(_tempDir, [], CancellationToken.None), fonts);

        var insert = new Insert(new BlockRecord("B"))
        {
            Color = new Color(255, 0, 0),
            LineWeight = LineWeightType.W50,
            Layer = new ACadSharp.Tables.Layer("0")
        };
        var boundary = new Vec2[] { new(0, 0), new(10, 0), new(10, 10), new(0, 10) };

        var method = typeof(BlockInstancing).GetMethod("AddXClipFrameLoop", BindingFlags.Static | BindingFlags.NonPublic)!;
        method.Invoke(null, [scene, layer, insert, new CSMath.Transform(), XYZ.Zero, boundary, 0, context]);

        var frame = Assert.Single(layer.Drawables);
        var attr = scene.InstanceAttributes[(int)frame.firstInstance];
        Assert.Equal(StyleResolver.GetEntityColor(insert), attr.Color);
        Assert.Equal(StyleResolver.GetLineWidth(insert.LineWeight, insert.Layer), attr.LineWidth, 4);
    }

    [Fact]
    public void TrueTypeTextPathPreservesDrawOrderKeyAndIsPlanar2D()
    {
        var scene = new Scene();
        var layer = new Layer("0");
        scene.Layers.Add(layer);
        var issues = new List<DxfLoadIssue>();
        using var fonts = new FontCatalog(_tempDir, FontOptions.Default, issues);
        var style = new TextStyle("TtfStyle") { Filename = "arial.ttf" };
        var orderKey = new EntityDrawOrderKey(7);

        Assert.True(TextPathGeometry.AddTextPath(
            scene,
            layer,
            "A",
            XYZ.Zero,
            height: 10,
            rotation: 0,
            widthFactor: 1,
            color: 0xFFFFFFFFu,
            style: style,
            fonts: fonts,
            fontNameOverride: "Arial",
            drawOrderKey: orderKey,
            isPlanar2D: true));

        var mesh = Assert.Single(layer.Drawables);
        Assert.Equal(GeometryPrimitive.Triangles, mesh.primitiveType);
        Assert.Equal(orderKey, mesh.DrawOrderKey);
        Assert.True(mesh.IsPlanar2D);
    }

    [Fact]
    public void MeasureWidthWithTrackingMatchesTrailingSpaceBehavior()
    {
        var untrack = FontLoader.MeasureWidth("A ", BundledStrokeFonts.Latin, BundledStrokeFonts.Cjk, 10, tracking: 1f);
        var tracked = FontLoader.MeasureWidth("A ", BundledStrokeFonts.Latin, BundledStrokeFonts.Cjk, 10, tracking: 1.0001f);
        Assert.Equal(untrack, tracked, 1);
    }

    [Fact]
    public void EntityPropertyCaptureIncludesTagForAttributeDefinitionAndEntity()
    {
        var attDef = new AttributeDefinition
        {
            Tag = "PART_NO",
            Value = "DEFAULT",
            Height = 5
        };
        var attDefProps = EntityPropertyCapture.Capture((Entity)attDef);
        Assert.Contains(attDefProps, p => p.Name == "Tag" && p.Value == "PART_NO");
        Assert.Equal(
            attDefProps.Select(p => (p.Name, p.Value)),
            EntityPropertyCapture.Capture(attDef).Select(p => (p.Name, p.Value)));

        var attrib = new AttributeEntity
        {
            Tag = "REV",
            Value = "B",
            Height = 3
        };
        var attribProps = EntityPropertyCapture.Capture((Entity)attrib);
        Assert.Contains(attribProps, p => p.Name == "Tag" && p.Value == "REV");
    }

    [Fact]
    public void ViewerOnDropAndCurrentGridSpacingHandleEdgeCases()
    {
        RunOnSta(() =>
        {
            var viewer = new ViewerControl();

            // Paper layout CurrentGridSpacing uses PaperGrid settings rather than default adaptive grid.
            var paperBounds = new AABB { Min = Vec3.Zero, Max = new Vec3(200, 200, 0) };
            var paperCamera = new Camera { Width = 200, Height = 200, IsOrtho = true, OrthoScale = 1f };
            var paperController = new CameraController(paperCamera, adjustOrthographicDistance: false);
            var paperGrid = new DxfGridSettings(Enabled: true, SpacingX: 7.5f, SpacingY: 7.5f, MajorFrequency: 4, Adaptive: false, DisplayBeyondLimits: false, Subdivide: false);
            var layoutData = new DxfLayoutSceneData("Layout1", 1, new Scene(), null, new Scene(), paperBounds, paperBounds, paperGrid, []);
            var layout = new ViewerControl.LoadedLayout(layoutData, null!, null, null!, paperCamera, paperController, []);
            typeof(ViewerControl).GetField("activeLayout", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(viewer, layout);

            var paperSpacing = viewer.CurrentGridSpacing;
            Assert.Equal(7.5f, paperSpacing.MinorStep, 3);
            Assert.Equal(30f, paperSpacing.MajorStep, 3);

            // Entered viewport CurrentGridSpacing uses viewport Grid settings.
            var vpGrid = new DxfGridSettings(Enabled: true, SpacingX: 3f, SpacingY: 3f, MajorFrequency: 5, Adaptive: false, DisplayBeyondLimits: false, Subdivide: false);
            var vpData = new DxfViewportData(
                0, 0, 100, 100, 0, 0, 100, 0, 0, 0, 0, 0, 1, 0, 50,
                false, false, ACadSharp.RenderMode.Optimized2D,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                vpGrid);
            var vpCam = new Camera { Width = 200, Height = 200, IsOrtho = true, OrthoScale = 0.5f };
            var vp = new ViewerControl.LoadedViewport(vpData, vpCam, []);
            typeof(ViewerControl).GetField("enteredViewport", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(viewer, vp);
            typeof(ViewerControl).GetField("enteredViewportCamera", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(viewer, vpCam);

            var vpSpacing = viewer.CurrentGridSpacing;
            Assert.Equal(3f, vpSpacing.MinorStep, 3);
            Assert.Equal(15f, vpSpacing.MajorStep, 3);

            // OnDrop with non-DXF data must not throw or assert.
            var onDrop = typeof(ViewerControl).GetMethod("OnDrop", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var dragArgs = (DragEventArgs)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(DragEventArgs));
            typeof(DragEventArgs).GetField("_data", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.SetValue(dragArgs, new DataObject(DataFormats.FileDrop, new[] { "sample.txt" }));
            onDrop.Invoke(viewer, [dragArgs]);
        });
    }

    [Fact]
    public void SceneResetClearsPickInfiniteLineAndFrustumCaches()
    {
        var scene = new Scene();
        var layer = new Layer("0");
        layer.Drawables.Add(new SceneGeometry
        {
            primitiveType = GeometryPrimitive.Lines,
            InfiniteLine = new InfiniteLineDefinition(Vec3.Zero, Vec3.UnitX, BothDirections: true)
        });
        scene.Layers.Add(layer);

        Assert.True(scene.HasInfiniteLines);
        scene.Reset();

        Assert.Equal(0, scene.InfiniteLineClipPassCount);
        Assert.Null(typeof(Scene).GetField("indexedInfiniteLineLayers", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scene));
        Assert.Null(typeof(Scene).GetField("indexedInfiniteLineDrawableCounts", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scene));
        Assert.Null(typeof(Scene).GetField("lastInfiniteLineFrustum", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scene));
        var pickCandidates = (System.Collections.IList)typeof(Scene).GetField("pickCandidates", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(scene)!;
        Assert.Empty(pickCandidates);
        Assert.False(scene.HasInfiniteLines);
    }

    [Fact]
    public void SplineComplexLinetypeUsesSplineNormal()
    {
        var lineType = new LineType("TEXT_LT");
        lineType.AddSegment(new LineType.Segment { Length = 10.0 });
        lineType.AddSegment(new LineType.Segment
        {
            Length = -5.0,
            Flags = LineTypeShapeFlags.Text,
            Text = "X",
            Style = new TextStyle("Standard"),
            Offset = new XY(0, -1),
            Scale = 2.0,
            Rotation = 0
        });
        lineType.AddSegment(new LineType.Segment { Length = 10.0 });

        var spline = new Spline([new XYZ(0, 0, 0), new XYZ(15, 0, 0), new XYZ(30, 0, 0)])
        {
            Normal = XYZ.AxisY,
            LineType = lineType,
            Layer = new ACadSharp.Tables.Layer("0")
        };
        spline.Degree = 2;
        spline.Knots.Add(0);
        spline.Knots.Add(0);
        spline.Knots.Add(0);
        spline.Knots.Add(1);
        spline.Knots.Add(1);
        spline.Knots.Add(1);

        var scene = new Scene();
        var issues = new List<DxfLoadIssue>();
        using var fonts = new FontCatalog(_tempDir, FontOptions.Default, issues);
        var context = new LoadContext(_tempDir, issues, new HatchPatternCatalog(_tempDir, [], CancellationToken.None), fonts);

        var method = typeof(CurveEntityConverter).GetMethod(
            "Convert",
            BindingFlags.Static | BindingFlags.NonPublic,
            [typeof(Scene), typeof(Spline), typeof(LoadContext)])!;
        Assert.True((bool)method.Invoke(null, [scene, spline, context])!);

        // Text glyphs oriented by spline.Normal = (0,1,0) must have non-zero Z spread (not flat XY).
        var minZ = scene.Vertices.Min(v => v.Position.Z);
        var maxZ = scene.Vertices.Max(v => v.Position.Z);
        Assert.True(maxZ - minZ > 0.5f, $"Expected non-zero Z spread from spline.Normal=(0,1,0), got {maxZ - minZ}.");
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
