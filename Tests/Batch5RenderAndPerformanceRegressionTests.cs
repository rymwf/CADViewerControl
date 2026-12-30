// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using CSMath;
using CadViewer3D;
using CadViewer3D.Camera;
using CadViewer3D.Load;
using CadViewer3D.Mathematics;
using CadViewer3D.Render;
using CadViewer3D.Render.VisualStyles;
using CadViewer3D.Scene;
using OpenTK;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using Xunit;
using MediaColor = System.Windows.Media.Color;
using EdgeMode = CadViewer3D.Render.VisualStyles.EdgeMode;
using Matrix4 = OpenTK.Mathematics.Matrix4;
using PixelFormat = OpenTK.Graphics.OpenGL.PixelFormat;
using ViewerControl = CadViewer3D.CADViewerControl;
using ViewerLayer = CadViewer3D.Scene.Layer;
using ViewerVertex = CadViewer3D.Scene.Vertex;

namespace CADViewerControl.Tests;

[Collection(OpenGlRenderingCollection.Name)]
public sealed class Batch5RenderAndPerformanceRegressionTests
{
    [Fact]
    public void SketchyUsesHiddenLineDepthPrepassAndOccludesBackLineBehindFrontFace()
    {
        var descriptor = VisualStyleCatalog.Get(VisualStyle.Sketchy);
        var plan = StyleRenderPlan.From(descriptor);
        Assert.Equal(EdgeMode.HiddenLines, descriptor.EdgeMode);
        Assert.True(plan.DrawHiddenLineDepthPrepass);
        Assert.False(plan.DrawModelFaces);
        Assert.True(plan.DrawModelEdges);

        const int size = 64;
        var scene = new Scene();
        var layer = new ViewerLayer("sketchy-occlusion");
        scene.Layers.Add(layer);

        // Front opaque 3D face at z = 5 covering the viewport center (non-planar).
        AddQuad(scene, layer, "FRONT_FACE", -6f, -6f, 6f, 6f, 5f,
            Common.PackUnorm4x8(200, 0, 0, 255), GeometryRenderRole.Face3DFill, order: null, planar: false);
        // Back line at z = -5 passing across the center behind the front face.
        AddLine(scene, layer, "BACK_LINE", -8f, 0f, 8f, 0f, -5f,
            Common.PackUnorm4x8(0, 255, 0, 255), GeometryRenderRole.Standard, order: null, planar: false);

        using var context = new WglOffscreenContext();
        using var fbo = new OffscreenFramebuffer(size, size);
        using var renderer = new RendererContext();
        using var renderScene = renderer.UploadScene(scene);
        var camera = CreateOrthoCamera(size, size, orthoScale: 0.25f, cameraZ: 20f);
        try
        {
            var bg = MediaColor.FromRgb(33, 40, 48);
            FrameRenderer.Render(renderer, camera, renderScene, descriptor, showGrid: false, bg);
            Assert.Equal(ErrorCode.NoError, GL.GetError());

            // Center pixel must be the background color (front face wrote depth without shading,
            // and the back line was occluded by the Sketchy depth prepass).
            var center = ReadPixel(size / 2, size / 2);
            AssertColorNear(center, 33, 40, 48, 4);
        }
        finally
        {
            camera.GPUBuffer?.Dispose();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }
    }

    [Theory]
    [InlineData(VisualStyle.Sketchy)]
    [InlineData(VisualStyle.Grayscale)]
    [InlineData(VisualStyle.XRay)]
    public void LightBackgroundResolvesWhiteEdgeOverrideToDarkContrastingColor(VisualStyle style)
    {
        var descriptor = VisualStyleCatalog.Get(style);
        var darkPlan = StyleRenderPlan.From(descriptor, MediaColor.FromRgb(33, 40, 48));
        var lightPlan = StyleRenderPlan.From(descriptor, Colors.White);

        Assert.Equal(0xFFFFFFFFu, darkPlan.EffectiveDescriptor.EdgeColorOverride);
        Assert.Equal(0xFF000000u, lightPlan.EffectiveDescriptor.EdgeColorOverride);
        Assert.Equal(0xFF000000u, lightPlan.SketchyEdgeDescriptor.EdgeColorOverride);
    }

    [Fact]
    public void GrayscaleModelEdgeRendersDarkOnWhiteBackground()
    {
        const int size = 64;
        var scene = new Scene();
        var layer = new ViewerLayer("edges");
        scene.Layers.Add(layer);

        AddLine(scene, layer, "EDGE", -6f, 0f, 6f, 0f, 0f,
            Common.PackUnorm4x8(0, 200, 0, 255), GeometryRenderRole.SurfaceMeshEdge, order: null, planar: false);

        using var context = new WglOffscreenContext();
        using var fbo = new OffscreenFramebuffer(size, size);
        using var renderer = new RendererContext();
        using var renderScene = renderer.UploadScene(scene);
        var camera = CreateOrthoCamera(size, size, orthoScale: 0.25f, cameraZ: 20f);
        try
        {
            FrameRenderer.Render(renderer, camera, renderScene,
                VisualStyleCatalog.Get(VisualStyle.Grayscale), showGrid: false, Colors.White);
            Assert.Equal(ErrorCode.NoError, GL.GetError());

            var darkest = 255;
            for (var y = size / 2 - 4; y <= size / 2 + 4; y++)
            {
                var p = ReadPixel(size / 2, y);
                darkest = Math.Min(darkest, Math.Max(p[0], Math.Max(p[1], p[2])));
            }
            Assert.True(darkest <= 10, $"Expected a dark contrasting edge on white background, darkest channel max = {darkest}.");
        }
        finally
        {
            camera.GPUBuffer?.Dispose();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }
    }

    [Fact]
    public void VerticalLwPolylineIsNotClassifiedAsPlanar2D()
    {
        var poly = new LwPolyline
        {
            Normal = new XYZ(1, 0, 0),
            IsClosed = true,
        };
        poly.Vertices.Add(new LwPolyline.Vertex(new XY(0, 0)));
        poly.Vertices.Add(new LwPolyline.Vertex(new XY(10, 0)));
        poly.Vertices.Add(new LwPolyline.Vertex(new XY(10, 10)));
        poly.Vertices.Add(new LwPolyline.Vertex(new XY(0, 10)));

        var doc = new CadDocument();
        doc.Entities.Add(poly);
        var path = Path.Combine(Path.GetTempPath(), $"b5-vertical-poly-{Guid.NewGuid():N}.dxf");
        try
        {
            DxfWriter.Write(path, doc);
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<Scene>(outcome.Scene);
            var drawables = scene.Layers.SelectMany(l => l.Drawables).ToList();
            Assert.NotEmpty(drawables);
            Assert.All(drawables, d => Assert.False(d.IsPlanar2D));
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void DistinctPlanarZElevationsOccludeByDepthFromBothSidesAndKeepSamePlaneOrder()
    {
        const int size = 64;
        var scene = new Scene();
        var layer = new ViewerLayer("planar-z");
        scene.Layers.Add(layer);

        // Intentionally give the lower Z=0 green quad a LATER draw order than the Z=10 red quad
        // so that pure painter's order would wrongly show green from +Z.
        AddQuad(scene, layer, "HIGH_Z", -6f, -6f, 6f, 6f, 10f,
            Common.PackUnorm4x8(220, 20, 20, 255), GeometryRenderRole.Fill2D, new EntityDrawOrderKey(1), planar: true);
        AddQuad(scene, layer, "LOW_Z", -6f, -6f, 6f, 6f, 0f,
            Common.PackUnorm4x8(20, 220, 20, 255), GeometryRenderRole.Fill2D, new EntityDrawOrderKey(2), planar: true);

        // Coplanar pair on Z=0 at x=+4 (right of overlap? Let's place at x in [7,10] off-center or separate X).
        // Better: put coplanar test inside a separate viewport/pixel region (x in [4, 7], y in [-6, 6] — no wait,
        // HIGH_Z/LOW_Z cover [-6,6]. Let's put coplanar test quads at Z=0 with x in [-6,6] covered? No, put
        // HIGH_Z/LOW_Z on the left x in [-6,-1] and coplanar quads on the right x in [1,6]).
        scene = new Scene();
        layer = new ViewerLayer("planar-z");
        scene.Layers.Add(layer);
        AddQuad(scene, layer, "HIGH_Z", -6f, -6f, -1f, 6f, 10f,
            Common.PackUnorm4x8(220, 20, 20, 255), GeometryRenderRole.Fill2D, new EntityDrawOrderKey(1), planar: true);
        AddQuad(scene, layer, "LOW_Z", -6f, -6f, -1f, 6f, 0f,
            Common.PackUnorm4x8(20, 220, 20, 255), GeometryRenderRole.Fill2D, new EntityDrawOrderKey(2), planar: true);
        AddQuad(scene, layer, "COPLANAR_FIRST", 1f, -6f, 6f, 6f, 0f,
            Common.PackUnorm4x8(20, 20, 220, 255), GeometryRenderRole.Fill2D, new EntityDrawOrderKey(1), planar: true);
        AddQuad(scene, layer, "COPLANAR_SECOND", 1f, -6f, 6f, 6f, 0f,
            Common.PackUnorm4x8(220, 220, 20, 255), GeometryRenderRole.Fill2D, new EntityDrawOrderKey(2), planar: true);

        using var context = new WglOffscreenContext();
        using var fbo = new OffscreenFramebuffer(size, size);
        using var renderer = new RendererContext();
        using var renderScene = renderer.UploadScene(scene);
        Assert.True(scene.SpatialIndex!.HasMultiplePlanarZPlanes);

        var style = VisualStyleCatalog.Get(VisualStyle.TwoDWireframe);
        var bg = MediaColor.FromRgb(33, 40, 48);
        var camPlusZ = CreateOrthoCamera(size, size, orthoScale: 0.25f, cameraZ: 30f);
        var camMinusZ = CreateOrthoCamera(size, size, orthoScale: 0.25f, cameraZ: -30f);
        camMinusZ.ParentTransform.Rotation = OpenTK.Mathematics.Quaternion.FromAxisAngle(Vector3.UnitY, MathF.PI);
        try
        {
            // Viewed from +Z: left shows red (Z=10 closer than Z=0), right shows yellow (coplanar drawOrder 2 > 1).
            FrameRenderer.Render(renderer, camPlusZ, renderScene, style, showGrid: false, bg);
            AssertColorNear(ReadPixel(18, size / 2), 220, 20, 20, 4);
            AssertColorNear(ReadPixel(46, size / 2), 220, 220, 20, 4);

            // Viewed from -Z: left (screen-flipped X!) shows green (Z=0 closer than Z=10).
            FrameRenderer.Render(renderer, camMinusZ, renderScene, style, showGrid: false, bg);
            AssertColorNear(ReadPixel(46, size / 2), 20, 220, 20, 4);
        }
        finally
        {
            camPlusZ.GPUBuffer?.Dispose();
            camMinusZ.GPUBuffer?.Dispose();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }
    }

    [Fact]
    public void HiddenStyleOccludesPlanarLineBehindHigherZPlanarSolid()
    {
        const int size = 64;
        var scene = new Scene();
        var layer = new ViewerLayer("hidden-planar");
        scene.Layers.Add(layer);

        AddQuad(scene, layer, "SOLID_FRONT", -6f, -6f, 6f, 6f, 10f,
            Common.PackUnorm4x8(220, 20, 20, 255), GeometryRenderRole.Fill2D, new EntityDrawOrderKey(1), planar: true);
        AddLine(scene, layer, "LINE_BACK", -8f, 0f, 8f, 0f, 0f,
            Common.PackUnorm4x8(20, 220, 20, 255), GeometryRenderRole.Standard, new EntityDrawOrderKey(2), planar: true);

        using var context = new WglOffscreenContext();
        using var fbo = new OffscreenFramebuffer(size, size);
        using var renderer = new RendererContext();
        using var renderScene = renderer.UploadScene(scene);
        var camera = CreateOrthoCamera(size, size, orthoScale: 0.25f, cameraZ: 30f);
        try
        {
            var bg = MediaColor.FromRgb(33, 40, 48);
            FrameRenderer.Render(renderer, camera, renderScene,
                VisualStyleCatalog.Get(VisualStyle.Hidden), showGrid: false, bg);
            Assert.Equal(ErrorCode.NoError, GL.GetError());

            // Center is behind the Hidden solid (unpainted fill, depth-occluding line).
            AssertColorNear(ReadPixel(size / 2, size / 2), 33, 40, 48, 4);
        }
        finally
        {
            camera.GPUBuffer?.Dispose();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }
    }

    [Fact]
    public void EntityTransparencyDisablesDepthWriteSoBackOpaqueFaceRemainsVisible()
    {
        const int size = 64;
        var scene = new Scene();
        var layer = new ViewerLayer("entity-alpha");
        scene.Layers.Add(layer);

        // Front semi-transparent red quad (alpha = 128) placed BEFORE the opaque blue back quad.
        // Without separating opaque-first + DepthMask(false) for transparent entities, the front
        // quad writes depth and completely hides the blue quad behind it.
        AddQuad(scene, layer, "TRANS_FRONT", -6f, -6f, 6f, 6f, 5f,
            Common.PackUnorm4x8(255, 0, 0, 128), GeometryRenderRole.Face3DFill, order: null, planar: false);
        AddQuad(scene, layer, "OPAQUE_BACK", -6f, -6f, 6f, 6f, -5f,
            Common.PackUnorm4x8(0, 0, 255, 255), GeometryRenderRole.Face3DFill, order: null, planar: false);

        using var context = new WglOffscreenContext();
        using var fbo = new OffscreenFramebuffer(size, size);
        using var renderer = new RendererContext();
        using var renderScene = renderer.UploadScene(scene);
        Assert.True(scene.HasTransparentInstances);
        var camera = CreateOrthoCamera(size, size, orthoScale: 0.25f, cameraZ: 20f);
        try
        {
            var bg = MediaColor.FromRgb(0, 0, 0);
            FrameRenderer.Render(renderer, camera, renderScene,
                VisualStyleCatalog.Get(VisualStyle.Shaded), showGrid: false, bg);
            Assert.Equal(ErrorCode.NoError, GL.GetError());

            var center = ReadPixel(size / 2, size / 2);
            // Both red (front translucent) and blue (back opaque) must contribute to the pixel.
            Assert.True(center[0] > 40, $"Expected red contribution from front transparent quad, got ({center[0]},{center[1]},{center[2]}).");
            Assert.True(center[2] > 40, $"Expected blue contribution from back opaque quad, got ({center[0]},{center[1]},{center[2]}).");
        }
        finally
        {
            camera.GPUBuffer?.Dispose();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }
    }

    [Fact]
    public void StyleRenderPlanCachesPlansAndSketchyDescriptor()
    {
        var descriptor = VisualStyleCatalog.Get(VisualStyle.Sketchy);
        var dark1 = StyleRenderPlan.From(descriptor, MediaColor.FromRgb(33, 40, 48));
        var dark2 = StyleRenderPlan.From(descriptor);
        var light1 = StyleRenderPlan.From(descriptor, Colors.White);
        var light2 = StyleRenderPlan.From(descriptor, Colors.White);

        Assert.Same(dark1, dark2);
        Assert.Same(light1, light2);
        Assert.NotSame(dark1, light1);
        Assert.Same(dark1.SketchyEdgeDescriptor, dark1.CreateSketchyEdgeDescriptor());
    }

    [Fact]
    public void LightingCacheIgnoresCameraTranslationInRealisticMode()
    {
        var scene = new Scene();
        var layer = new ViewerLayer("lit");
        scene.Layers.Add(layer);
        AddQuad(scene, layer, "Q", -2f, -2f, 2f, 2f, 0f,
            Common.PackUnorm4x8(200, 200, 200, 255), GeometryRenderRole.Face3DFill, order: null, planar: false);

        using var context = new WglOffscreenContext();
        using var renderer = new RendererContext();
        using var renderScene = renderer.UploadScene(scene);

        var t0 = Matrix4.CreateTranslation(0f, 0f, 20f);
        var t1 = Matrix4.CreateTranslation(50f, -30f, 20f);
        var rot = Matrix4.CreateRotationX(0.4f) * t1;

        renderScene.Resources.UpdateLighting(scene, t0);
        Assert.Equal(1, renderScene.Resources.LightingBufferUpdateCount);
        renderScene.Resources.UpdateLighting(scene, t1);
        Assert.Equal(1, renderScene.Resources.LightingBufferUpdateCount);
        renderScene.Resources.UpdateLighting(scene, rot);
        Assert.Equal(2, renderScene.Resources.LightingBufferUpdateCount);
    }

    [Fact]
    public void FrameRendererNoOpsOnZeroOrNegativeViewportAndScissor()
    {
        var scene = new Scene();
        using var context = new WglOffscreenContext();
        using var renderer = new RendererContext();
        using var renderScene = renderer.UploadScene(scene);
        var camera = CreateOrthoCamera(0, 0, orthoScale: 1f, cameraZ: 10f);
        try
        {
            var style = VisualStyleCatalog.Get(VisualStyle.TwoDWireframe);
            FrameRenderer.Render(renderer, camera, renderScene, style, false, Colors.Black);
            FrameRenderer.Render(renderer, camera, renderScene, style, false, Colors.Black,
                targetViewport: new Rectangle(0, 0, -5, 10));
            FrameRenderer.Render(renderer, camera, renderScene, style, false, Colors.Black,
                targetViewport: new Rectangle(0, 0, 10, 10),
                scissorRectangle: new Rectangle(0, 0, 0, 10));
            Assert.Equal(ErrorCode.NoError, GL.GetError());
        }
        finally
        {
            camera.GPUBuffer?.Dispose();
        }
    }

    [Fact]
    public void MeshCoalescerClustersSpatiallyBeforePackingRuns()
    {
        var scene = new Scene();
        var layer = new ViewerLayer("scattered");
        scene.Layers.Add(layer);

        // Interleave lines from two far-apart clusters: (0..10) and (1000..1010).
        const int pairCount = 12;
        for (var i = 0; i < pairCount; i++)
        {
            var originX = i % 2 == 0 ? 0f : 1000f;
            var offset = (i / 2) * 0.5f;
            AddLine(scene, layer, $"L{i}", originX + offset, 0f, originX + offset + 1f, 1f, 0f,
                Common.PackUnorm4x8(255, 255, 255, 255), GeometryRenderRole.Standard, order: null, planar: false);
        }

        // maxVerticesPerMesh = 12 => 6 lines per packed mesh (2 clusters of 6 lines each).
        MeshCoalescer.Coalesce(scene, maxVerticesPerMesh: 12);
        scene.UpdateAABB();

        Assert.Equal(2, layer.Drawables.Count);
        Assert.All(layer.Drawables, d => Assert.True(d.AABB.Size().X < 20f,
            $"Expected spatially clustered packed mesh width < 20, got {d.AABB.Size().X}."));
    }

    [Fact]
    public void ClampTextureToMaxSizePreservesSmallAndDownscalesOversized()
    {
        var small = new SceneImageTexture(8, 8, new byte[8 * 8 * 4]);
        Assert.Same(small, SceneGpuResources.ClampTextureToMaxSize(small, 64));

        var bigPixels = new byte[128 * 64 * 4];
        for (var i = 0; i < bigPixels.Length; i += 4)
        {
            bigPixels[i] = 100;
            bigPixels[i + 1] = 150;
            bigPixels[i + 2] = 200;
            bigPixels[i + 3] = 255;
        }
        var big = new SceneImageTexture(128, 64, bigPixels);
        var clamped = SceneGpuResources.ClampTextureToMaxSize(big, 32);

        Assert.Equal(32, clamped.Width);
        Assert.Equal(16, clamped.Height);
        Assert.Equal(32 * 16 * 4, clamped.Pixels.Length);
        Assert.Equal(100, clamped.Pixels[0]);
        Assert.Equal(150, clamped.Pixels[1]);
        Assert.Equal(200, clamped.Pixels[2]);
        Assert.Equal(255, clamped.Pixels[3]);
    }

    [Fact]
    public void PipelineCreateShaderLogsErrorsViaTrace()
    {
        var listener = new CapturingTraceListener();
        Trace.Listeners.Add(listener);
        try
        {
            using var context = new WglOffscreenContext();
            var shader = Pipeline.CreateShader(ShaderType.VertexShader, "#version 450 core\nTHIS IS INVALID GLSL;");
            GL.DeleteShader(shader);
            Assert.Contains(listener.Messages, m => m.Contains("compile error", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Trace.Listeners.Remove(listener);
        }
    }

    [Fact]
    public void OrderedPlanarChunkFilteringMatchesFullOrder()
    {
        var scene = new Scene();
        var layer = new ViewerLayer("chunk-order");
        scene.Layers.Add(layer);

        for (var i = 0; i < 40; i++)
        {
            var x = i * 50f;
            AddLine(scene, layer, $"E{i}", x, 0f, x + 2f, 2f, 0f,
                Common.PackUnorm4x8(255, 255, 255, 255), GeometryRenderRole.Standard,
                new EntityDrawOrderKey(100 - i), planar: true);
        }
        scene.UpdateAABB();
        var nextId = 0;
        foreach (var g in layer.Drawables)
            g.Id = nextId++;
        var index = SceneSpatialIndex.Build([layer], maxGeometryPerChunk: 2, maxElementsPerChunk: 64);

        var zoomed = new ViewFrustum(OpenTkAdapter.FromOpenTk(Matrix4.CreateOrthographicOffCenter(-10f, 160f, -10f, 10f, -10f, 10f)));
        var batches = new List<OrderedDrawBatch>();
        var arrays = new List<ChunkDrawArraysCommand>();
        var elements = new List<ChunkDrawElementsCommand>();
        index.CollectVisibleOrderedBatches(zoomed, [layer], batches, arrays, elements);

        Assert.NotEmpty(arrays);
        // Because draw order keys are reversed (100 - i), higher X (later index i) comes first.
        var expectedVertexOffsets = layer.Drawables
            .Where(g => g.AABB.Max.X >= -10f && g.AABB.Min.X <= 160f)
            .OrderByDescending(g => g.AABB.Min.X)
            .Select(g => (uint)g.vertexOffset)
            .ToArray();
        Assert.Equal(expectedVertexOffsets, arrays.Select(c => c.FirstVertex).ToArray());
    }

    [Fact]
    public void RenderOnDemandDefaultsTrueAndTogglesCleanlyOnSta()
    {
        RunOnSta(() =>
        {
            var viewer = new ViewerControl();
            Assert.True(viewer.RenderOnDemand);
            viewer.RenderOnDemand = false;
            Assert.False(viewer.RenderOnDemand);
            viewer.RequestRender();
            viewer.RenderOnDemand = true;
            Assert.True(viewer.RenderOnDemand);
            var startedField = typeof(ViewerControl).GetField("glWpfStarted", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            Assert.False((bool)startedField.GetValue(viewer)!);
        });
    }

    [Fact]
    public void RenderOnDemandUpdatesRenderContinuouslyOnlyWhenActiveAndSyncsAcrossUnload()
    {
        RunOnSta(() =>
        {
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var type = typeof(ViewerControl);
            var viewer = new ViewerControl();
            var initStartedField = type.GetField("initStarted", flags)!;
            var releasedField = type.GetField("resourcesReleased", flags)!;
            var rendererField = type.GetField("rendererContext", flags)!;
            var renderSceneField = type.GetField("testRenderScene", flags)!;

            // Default before Init(): on-demand enabled, continuous rendering inactive.
            Assert.True(viewer.RenderOnDemand);
            Assert.False(viewer.IsContinuousRenderingActive);

            // Active initialized control (glWpfStarted stays false without a real WGL Start()).
            initStartedField.SetValue(viewer, true);
            releasedField.SetValue(viewer, false);
            using var renderer = new RendererContext();
            using var scene = new Scene();
            var renderScene = new RenderScene(scene, null!);
            rendererField.SetValue(viewer, renderer);
            renderSceneField.SetValue(viewer, renderScene);

            viewer.RenderOnDemand = false;
            Assert.True(viewer.IsContinuousRenderingActive);
            viewer.RenderOnDemand = true;
            Assert.False(viewer.IsContinuousRenderingActive);

            // Unload stops continuous rendering even when RenderOnDemand is false; reload restores it.
            viewer.RenderOnDemand = false;
            Assert.True(viewer.IsContinuousRenderingActive);
            type.GetMethod("OnControlUnloaded", flags)!.Invoke(viewer, [viewer, new System.Windows.RoutedEventArgs()]);
            Assert.False(viewer.IsContinuousRenderingActive);
            Assert.False(viewer.RenderOnDemand);

            type.GetMethod("OnControlLoaded", flags)!.Invoke(viewer, [viewer, new System.Windows.RoutedEventArgs()]);
            Assert.True(viewer.IsContinuousRenderingActive);

            // Toggling while suspended preserves preference without activating continuous rendering prematurely.
            type.GetMethod("OnControlUnloaded", flags)!.Invoke(viewer, [viewer, new System.Windows.RoutedEventArgs()]);
            Assert.False(viewer.IsContinuousRenderingActive);
            viewer.RenderOnDemand = true;
            Assert.True(viewer.RenderOnDemand);
            Assert.False(viewer.IsContinuousRenderingActive);

            type.GetMethod("OnControlLoaded", flags)!.Invoke(viewer, [viewer, new System.Windows.RoutedEventArgs()]);
            Assert.False(viewer.IsContinuousRenderingActive);

            // Permanent disposal always leaves continuous rendering inactive.
            viewer.RenderOnDemand = false;
            Assert.True(viewer.IsContinuousRenderingActive);
            viewer.Dispose();
            Assert.False(viewer.IsContinuousRenderingActive);
        });
    }

    [Fact]
    public void PaperSpaceCenterAndFitContentResetsCameraWithRenderOnDemandEnabled()
    {
        RunOnSta(() =>
        {
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var viewer = new ViewerControl();
            Assert.True(viewer.RenderOnDemand);

            var paperCamera = new CadViewer3D.Camera.Camera { Width = 800, Height = 600, IsOrtho = true, OrthoScale = 1f };
            paperCamera.ParentTransform.Translation = new Vector3(10f, 20f, 0f);
            var paperController = new CameraController(paperCamera, adjustOrthographicDistance: false);
            paperController.SetInitCamera((CadViewer3D.Camera.Camera)paperCamera.Clone());

            // Pan away from the initial paper-space camera.
            paperCamera.ParentTransform.Translation = new Vector3(250f, -120f, 0f);
            paperCamera.OrthoScale = 4f;

            using var paperScene = new Scene();
            using var borderScene = new Scene();
            var layoutData = new DxfLayoutSceneData(
                "Layout1",
                1,
                paperScene,
                null,
                borderScene,
                new AABB { Min = new Vec3(0, 0, 0), Max = new Vec3(297, 210, 0) },
                new AABB(),
                new DxfGridSettings(false, 10f, 10f, 5, true, false, false),
                []);
            var paperRenderScene = new RenderScene(paperScene, null!);
            var borderRenderScene = new RenderScene(borderScene, null!);
            var layout = new ViewerControl.LoadedLayout(
                layoutData,
                paperRenderScene,
                null,
                borderRenderScene,
                paperCamera,
                paperController,
                []);

            typeof(ViewerControl).GetField("activeLayout", flags)!.SetValue(viewer, layout);

            viewer.CenterAndFitContent();

            Assert.Equal(10f, paperCamera.ParentTransform.Translation.X, 3);
            Assert.Equal(20f, paperCamera.ParentTransform.Translation.Y, 3);
            Assert.Equal(1f, paperCamera.OrthoScale, 3);
        });
    }

    private sealed class CapturingTraceListener : TraceListener
    {
        public List<string> Messages { get; } = [];
        public override void Write(string? message)
        {
            if (message != null) Messages.Add(message);
        }
        public override void WriteLine(string? message)
        {
            if (message != null) Messages.Add(message);
        }
    }

    private static CadViewer3D.Camera.Camera CreateOrthoCamera(int width, int height, float orthoScale, float cameraZ)
    {
        var camera = new CadViewer3D.Camera.Camera
        {
            Width = width,
            Height = height,
            IsOrtho = true,
            OrthoScale = orthoScale,
            ZNear = 0.1f,
            ZFar = 200f,
        };
        camera.ParentTransform = new CadViewer3D.Mathematics.Transform();
        camera.LocalTransform = new CadViewer3D.Mathematics.Transform
        {
            Translation = new Vector3(0f, 0f, cameraZ),
        };
        return camera;
    }

    private static void AddQuad(
        Scene scene,
        ViewerLayer layer,
        string handle,
        float minX,
        float minY,
        float maxX,
        float maxY,
        float z,
        uint color,
        GeometryRenderRole role,
        EntityDrawOrderKey? order,
        bool planar)
    {
        var entityId = scene.RegisterSceneEntity(handle, "TEST");
        Assert.True(scene.TryGetSceneEntity(entityId, out var entity));
        var geometry = new SceneGeometry
        {
            vertexOffset = scene.Vertices.Count,
            firstIndex = (uint)scene.Indices.Count,
            firstInstance = (uint)scene.InstanceAttributes.Count,
            primitiveType = GeometryPrimitive.Triangles,
            RenderState = new GeometryRenderState { Role = role, EdgePolicy = GeometryEdgePolicy.Suppress },
            DrawOrderKey = order,
            IsPlanar2D = planar,
        };
        scene.Vertices.Add(new ViewerVertex(new Vec3(minX, minY, z), Vec3.UnitZ));
        scene.Vertices.Add(new ViewerVertex(new Vec3(maxX, minY, z), Vec3.UnitZ));
        scene.Vertices.Add(new ViewerVertex(new Vec3(maxX, maxY, z), Vec3.UnitZ));
        scene.Vertices.Add(new ViewerVertex(new Vec3(minX, maxY, z), Vec3.UnitZ));
        scene.Indices.AddRange([0, 1, 2, 0, 2, 3]);
        geometry.vertexCount = 4;
        geometry.indexCount = 6;
        scene.InstanceAttributes.Add(new InstanceAttribute { Color = color, primitiveType = (int)GeometryPrimitive.Triangles });
        geometry.EntityRanges.Add(new EntityGeometryRange(entity!, 0, 4, 0, 6, drawOrderKey: order, isPlanar2D: planar));
        layer.Drawables.Add(geometry);
    }

    private static void AddLine(
        Scene scene,
        ViewerLayer layer,
        string handle,
        float x0,
        float y0,
        float x1,
        float y1,
        float z,
        uint color,
        GeometryRenderRole role,
        EntityDrawOrderKey? order,
        bool planar)
    {
        var entityId = scene.RegisterSceneEntity(handle, "LINE");
        Assert.True(scene.TryGetSceneEntity(entityId, out var entity));
        var geometry = new SceneGeometry
        {
            vertexOffset = scene.Vertices.Count,
            firstInstance = (uint)scene.InstanceAttributes.Count,
            primitiveType = GeometryPrimitive.Lines,
            RenderState = new GeometryRenderState { Role = role },
            DrawOrderKey = order,
            IsPlanar2D = planar,
        };
        scene.Vertices.Add(new ViewerVertex(new Vec3(x0, y0, z), Vec3.UnitZ));
        scene.Vertices.Add(new ViewerVertex(new Vec3(x1, y1, z), Vec3.UnitZ));
        geometry.vertexCount = 2;
        scene.InstanceAttributes.Add(new InstanceAttribute { Color = color, LineWidth = 1f, primitiveType = (int)GeometryPrimitive.Lines });
        geometry.EntityRanges.Add(new EntityGeometryRange(entity!, 0, 2, 0, 0, drawOrderKey: order, isPlanar2D: planar));
        layer.Drawables.Add(geometry);
    }

    private static byte[] ReadPixel(int x, int y)
    {
        var pixel = new byte[4];
        GL.ReadPixels(x, y, 1, 1, PixelFormat.Rgba, PixelType.UnsignedByte, pixel);
        return pixel;
    }

    private static void AssertColorNear(byte[] actual, int r, int g, int b, int tolerance)
    {
        Assert.InRange(actual[0], r - tolerance, r + tolerance);
        Assert.InRange(actual[1], g - tolerance, g + tolerance);
        Assert.InRange(actual[2], b - tolerance, b + tolerance);
    }

    private static void RunOnSta(Action action)
    {
        Exception? exception = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception error) { exception = error; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (exception != null)
            ExceptionDispatchInfo.Capture(exception).Throw();
    }

    private sealed class OffscreenFramebuffer : IDisposable
    {
        private readonly int colorTexture;
        private readonly int depthStencil;

        internal OffscreenFramebuffer(int width, int height)
        {
            Handle = GL.GenFramebuffer();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, Handle);

            colorTexture = GL.GenTexture();
            GL.BindTexture(TextureTarget.Texture2D, colorTexture);
            GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba8, width, height, 0, PixelFormat.Rgba, PixelType.UnsignedByte, IntPtr.Zero);
            GL.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, colorTexture, 0);

            depthStencil = GL.GenRenderbuffer();
            GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, depthStencil);
            GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.Depth24Stencil8, width, height);
            GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthStencilAttachment, RenderbufferTarget.Renderbuffer, depthStencil);

            GL.DrawBuffer(DrawBufferMode.ColorAttachment0);
            Assert.Equal(FramebufferErrorCode.FramebufferComplete, GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer));
        }

        internal int Handle { get; }

        public void Dispose()
        {
            GL.DeleteRenderbuffer(depthStencil);
            GL.DeleteTexture(colorTexture);
            GL.DeleteFramebuffer(Handle);
        }
    }

    private sealed class WglOffscreenContext : IBindingsContext, IDisposable
    {
        private const uint OwnDeviceContext = 0x0020;
        private const uint DrawToWindow = 0x00000004;
        private const uint SupportOpenGl = 0x00000020;
        private const uint DoubleBuffer = 0x00000001;
        private const byte RgbaPixelType = 0;
        private const byte MainPlane = 0;
        private const int WglContextMajorVersion = 0x2091;
        private const int WglContextMinorVersion = 0x2092;
        private const int WglContextProfileMask = 0x9126;
        private const int WglContextCoreProfileBit = 0x00000001;

        private static readonly IntPtr OpenGlModule = NativeLibrary.Load("opengl32.dll", typeof(WglOffscreenContext).Assembly, null);
        private static readonly string OpenGlModulePath = GetModulePath(OpenGlModule);
        private static readonly bool UseSystemPixelFormats = string.Equals(
            Path.GetDirectoryName(OpenGlModulePath), Environment.SystemDirectory, StringComparison.OrdinalIgnoreCase);

        private readonly string className = $"CADViewerControl-B5-{Guid.NewGuid():N}";
        private readonly WindowProcedure windowProcedure;
        private readonly IntPtr instance;
        private ushort registeredClass;
        private IntPtr window;
        private IntPtr deviceContext;
        private IntPtr renderContext;

        internal WglOffscreenContext()
        {
            windowProcedure = DefWindowProc;
            instance = GetModuleHandle(null);
            var windowClass = new WindowClassEx
            {
                Size = (uint)Marshal.SizeOf<WindowClassEx>(),
                Style = OwnDeviceContext,
                WindowProcedure = windowProcedure,
                Instance = instance,
                ClassName = className,
            };
            registeredClass = RegisterClassEx(ref windowClass);
            if (registeredClass == 0)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not register WGL test window class.");

            window = CreateWindowEx(0, className, "", 0x80000000, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
            if (window == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create WGL test window.");

            deviceContext = GetDC(window);
            var pixelFormat = new PixelFormatDescriptor
            {
                Size = (ushort)Marshal.SizeOf<PixelFormatDescriptor>(),
                Version = 1,
                Flags = DrawToWindow | SupportOpenGl | DoubleBuffer,
                PixelType = RgbaPixelType,
                ColorBits = 32,
                DepthBits = 24,
                StencilBits = 8,
                LayerType = MainPlane,
            };
            var format = UseSystemPixelFormats
                ? ChoosePixelFormat(deviceContext, ref pixelFormat)
                : WglChoosePixelFormat(deviceContext, ref pixelFormat);
            if (format == 0)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "ChoosePixelFormat failed.");
            var formatSet = UseSystemPixelFormats
                ? SetPixelFormat(deviceContext, format, ref pixelFormat)
                : WglSetPixelFormat(deviceContext, format, ref pixelFormat);
            if (!formatSet)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "SetPixelFormat failed.");

            var legacyContext = WglCreateContext(deviceContext);
            if (legacyContext == IntPtr.Zero || !WglMakeCurrent(deviceContext, legacyContext))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Legacy WGL bootstrap failed.");

            var createContextAddress = ResolveWglAddress("wglCreateContextAttribsARB");
            var createContext = Marshal.GetDelegateForFunctionPointer<CreateContextAttribs>(createContextAddress);
            int[] attributes = [WglContextMajorVersion, 4, WglContextMinorVersion, 5, WglContextProfileMask, WglContextCoreProfileBit, 0];
            renderContext = createContext(deviceContext, IntPtr.Zero, attributes);
            WglMakeCurrent(IntPtr.Zero, IntPtr.Zero);
            WglDeleteContext(legacyContext);
            if (renderContext == IntPtr.Zero || !WglMakeCurrent(deviceContext, renderContext))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenGL 4.5 core context failed.");
            GL.LoadBindings(this);
        }

        public IntPtr GetProcAddress(string procName) => ResolveWglAddress(procName);

        private static IntPtr ResolveWglAddress(string procName)
        {
            var address = WglGetProcAddress(procName);
            if (address != IntPtr.Zero && address != new IntPtr(1) && address != new IntPtr(2) &&
                address != new IntPtr(3) && address != new IntPtr(-1))
                return address;
            return GetProcAddress(OpenGlModule, procName);
        }

        private static string GetModulePath(IntPtr module)
        {
            var path = new System.Text.StringBuilder(512);
            GetModuleFileName(module, path, (uint)path.Capacity);
            return path.ToString();
        }

        public void Dispose()
        {
            if (renderContext != IntPtr.Zero)
            {
                WglMakeCurrent(IntPtr.Zero, IntPtr.Zero);
                WglDeleteContext(renderContext);
                renderContext = IntPtr.Zero;
            }
            if (deviceContext != IntPtr.Zero && window != IntPtr.Zero)
            {
                ReleaseDC(window, deviceContext);
                deviceContext = IntPtr.Zero;
            }
            if (window != IntPtr.Zero)
            {
                DestroyWindow(window);
                window = IntPtr.Zero;
            }
            if (registeredClass != 0)
            {
                UnregisterClass(className, instance);
                registeredClass = 0;
            }
            GC.KeepAlive(windowProcedure);
        }

        private delegate IntPtr WindowProcedure(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate IntPtr CreateContextAttribs(IntPtr deviceContext, IntPtr shareContext, int[] attributes);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WindowClassEx
        {
            internal uint Size;
            internal uint Style;
            [MarshalAs(UnmanagedType.FunctionPtr)] internal WindowProcedure? WindowProcedure;
            internal int ClassExtra;
            internal int WindowExtra;
            internal IntPtr Instance;
            internal IntPtr Icon;
            internal IntPtr Cursor;
            internal IntPtr Background;
            internal IntPtr MenuName;
            [MarshalAs(UnmanagedType.LPWStr)] internal string? ClassName;
            internal IntPtr SmallIcon;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PixelFormatDescriptor
        {
            internal ushort Size;
            internal ushort Version;
            internal uint Flags;
            internal byte PixelType;
            internal byte ColorBits;
            internal byte RedBits;
            internal byte RedShift;
            internal byte GreenBits;
            internal byte GreenShift;
            internal byte BlueBits;
            internal byte BlueShift;
            internal byte AlphaBits;
            internal byte AlphaShift;
            internal byte AccumBits;
            internal byte AccumRedBits;
            internal byte AccumGreenBits;
            internal byte AccumBlueBits;
            internal byte AccumAlphaBits;
            internal byte DepthBits;
            internal byte StencilBits;
            internal byte AuxBuffers;
            internal byte LayerType;
            internal byte Reserved;
            internal uint LayerMask;
            internal uint VisibleMask;
            internal uint DamageMask;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string? moduleName);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr module, string procName);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetModuleFileName(IntPtr module, System.Text.StringBuilder fileName, uint size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern ushort RegisterClassEx(ref WindowClassEx windowClass);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool UnregisterClass(string className, IntPtr instance);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(uint extendedStyle, string className, string windowName, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyWindow(IntPtr window);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr GetDC(IntPtr window);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern int ReleaseDC(IntPtr window, IntPtr deviceContext);
        [DllImport("user32.dll", EntryPoint = "DefWindowProcW", SetLastError = true)]
        private static extern IntPtr DefWindowProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern int ChoosePixelFormat(IntPtr deviceContext, ref PixelFormatDescriptor pixelFormat);
        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern bool SetPixelFormat(IntPtr deviceContext, int format, ref PixelFormatDescriptor pixelFormat);
        [DllImport("opengl32.dll", EntryPoint = "wglChoosePixelFormat", SetLastError = true)]
        private static extern int WglChoosePixelFormat(IntPtr deviceContext, ref PixelFormatDescriptor pixelFormat);
        [DllImport("opengl32.dll", EntryPoint = "wglSetPixelFormat", SetLastError = true)]
        private static extern bool WglSetPixelFormat(IntPtr deviceContext, int format, ref PixelFormatDescriptor pixelFormat);
        [DllImport("opengl32.dll", EntryPoint = "wglCreateContext", SetLastError = true)]
        private static extern IntPtr WglCreateContext(IntPtr deviceContext);
        [DllImport("opengl32.dll", EntryPoint = "wglDeleteContext", SetLastError = true)]
        private static extern bool WglDeleteContext(IntPtr renderContext);
        [DllImport("opengl32.dll", EntryPoint = "wglMakeCurrent", SetLastError = true)]
        private static extern bool WglMakeCurrent(IntPtr deviceContext, IntPtr renderContext);
        [DllImport("opengl32.dll", EntryPoint = "wglGetProcAddress", CharSet = CharSet.Ansi, SetLastError = true)]
        private static extern IntPtr WglGetProcAddress(string procName);
    }
}
