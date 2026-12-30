// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows.Media;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CadViewer3D;
using CadViewer3D.Camera;
using CadViewer3D.Load;
using CadViewer3D.Mathematics;
using CadViewer3D.Render;
using CadViewer3D.Scene;
using CSMath;
using Xunit;
using MediaColor = System.Windows.Media.Color;
using Layer = CadViewer3D.Scene.Layer;
using ViewerControl = CadViewer3D.CADViewerControl;

namespace CADViewerControl.Tests;

public sealed class ViewerLayersStreamAndDiagnosticsTests
{
    private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    private sealed class NonSeekableReadStream(byte[] buffer) : Stream
    {
        private int position;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
        public override void Flush() { }
        public override int Read(byte[] dest, int offset, int count)
        {
            var remaining = buffer.Length - position;
            if (remaining <= 0)
                return 0;
            var copy = Math.Min(remaining, count);
            Array.Copy(buffer, position, dest, offset, copy);
            position += copy;
            return copy;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public void UnifiedLayerApiSnapshotsModelPaperAndViewportFrozenStates()
    {
        RunOnSta(() =>
        {
            using var viewer = new ViewerControl();
            var modelScene = GetField<Scene>(viewer, "testScene");
            modelScene.Layers.Add(new Layer("Walls")
            {
                Enable = true,
                Frozen = false,
                Color = 0xFF336699u // RGBA packed: R=0x99, G=0x66, B=0x33, A=0xFF
            });
            modelScene.Layers.Add(new Layer("Hidden")
            {
                Enable = false,
                Frozen = false,
                Color = 0xFF0000FFu
            });

            var modelLayers = viewer.GetLayers();
            Assert.Equal(2, modelLayers.Count);
            Assert.True(viewer.TryGetLayer("walls", out var walls));
            Assert.NotNull(walls);
            Assert.True(walls!.IsVisible);
            Assert.False(walls.IsFrozenInActiveViewport);
            Assert.Equal(MediaColor.FromArgb(0xFF, 0x99, 0x66, 0x33), walls.Color);

            Assert.True(viewer.TrySetLayerVisibility("Hidden", true));
            Assert.True(viewer.GetLayerVisibility("Hidden"));
            Assert.False(viewer.TrySetLayerVisibility("NoSuchLayer", false));
            Assert.True(viewer.TrySetLayerFrozen("Walls", true));
            Assert.True(viewer.GetLayerFrozen("Walls"));
            Assert.False(viewer.GetLayerVisibility("Walls"));
            Assert.False(viewer.TrySetLayerFrozen("NoSuchLayer", true));
            Assert.True(viewer.TrySetLayerFrozen("Walls", false));

            // Paper space layout has its own active layer set.
            var paperScene = new Scene();
            paperScene.Layers.Add(new Layer("PaperFrame") { Enable = true, Color = 0xFF112233u });
            var borderScene = new Scene();
            var vpData = new DxfViewportData(
                0f, 0f, 100f, 100f, 0f, 0f, 100f, 0f, 0f, 0f, 0f, 0f, 1f, 0f, 50f, false, false,
                ACadSharp.RenderMode.Optimized2D,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Walls" });
            var layoutData = new DxfLayoutSceneData("Layout1", 1, paperScene, null, borderScene, default, default, default, [vpData]);
            var paperCamera = new Camera();
            var loadedVp = new ViewerControl.LoadedViewport(vpData, new Camera(), []);
            var layout = new ViewerControl.LoadedLayout(
                layoutData,
                new RenderScene(paperScene, null!),
                null,
                new RenderScene(borderScene, null!),
                paperCamera,
                new CameraController(paperCamera),
                [loadedVp]);
            SetField(viewer, "activeLayout", layout);

            Assert.Equal(1, viewer.GetLayerCount());
            Assert.True(viewer.TryGetLayer("PaperFrame", out var frame));
            Assert.Equal(MediaColor.FromArgb(0xFF, 0x33, 0x22, 0x11), frame!.Color);
            Assert.False(viewer.TryGetLayer("Walls", out _));

            // Inside entered viewport, Walls is frozen in the active viewport.
            SetField(viewer, "enteredViewport", loadedVp);
            Assert.True(viewer.TryGetLayer("Walls", out var vpWalls));
            Assert.True(vpWalls!.IsFrozenInActiveViewport);
            Assert.False(vpWalls.IsVisible);
            Assert.True(viewer.GetLayerFrozen("Walls"));
            Assert.False(viewer.GetLayerVisibility("Walls"));
        });
    }

    [Fact]
    public void DxfLoaderLoadsSeekableNonSeekableAndOffsetStreamsWithoutDisposingCallerStream()
    {
        var bytes = BuildSampleDxfBytes();

        using (var seekable = new MemoryStream(bytes, writable: false))
        {
            var outcome = DXFLoader.Load(seekable, baseDirectory: null, displayName: "memory.dxf");
            try
            {
                Assert.NotNull(outcome.Scene);
                Assert.True(outcome.Result.IsSuccess);
                Assert.Equal(DxfLoadErrorCode.None, outcome.Result.ErrorCode);
                Assert.True(seekable.CanRead);
                var layer = Assert.Single(outcome.Scene.Layers, l => l.Name == "RedLayer");
                Assert.NotEqual(0u, layer.Color);
            }
            finally
            {
                DisposeOutcome(outcome);
            }
        }

        using (var nonSeekable = new NonSeekableReadStream(bytes))
        {
            var outcome = DXFLoader.Load(nonSeekable, baseDirectory: null, displayName: "pipe.dxf");
            try
            {
                Assert.NotNull(outcome.Scene);
                Assert.True(outcome.Result.IsSuccess);
            }
            finally
            {
                DisposeOutcome(outcome);
            }
        }

        var padded = new byte[bytes.Length + 16];
        Array.Copy(bytes, 0, padded, 16, bytes.Length);
        using (var offsetStream = new MemoryStream(padded, writable: false))
        {
            offsetStream.Position = 16;
            var outcome = DXFLoader.Load(offsetStream, baseDirectory: null, displayName: "offset.dxf");
            try
            {
                Assert.NotNull(outcome.Scene);
                Assert.True(outcome.Result.IsSuccess);
                Assert.True(offsetStream.CanRead);
            }
            finally
            {
                DisposeOutcome(outcome);
            }
        }
    }

    [Fact]
    public void StructuredErrorCodesCoverAllFailureCategories()
    {
        var emptyPath = DXFLoader.Load("");
        Assert.Equal(DxfLoadStatus.Failed, emptyPath.Result.Status);
        Assert.Equal(DxfLoadErrorCode.InvalidInput, emptyPath.Result.ErrorCode);
        Assert.False(emptyPath.Result.IsSuccess);

        var wrongExt = DXFLoader.Load("drawing.txt");
        Assert.Equal(DxfLoadStatus.Failed, wrongExt.Result.Status);
        Assert.Equal(DxfLoadErrorCode.UnsupportedFormat, wrongExt.Result.ErrorCode);

        var missingFile = DXFLoader.Load(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.dxf"));
        Assert.Equal(DxfLoadStatus.Failed, missingFile.Result.Status);
        Assert.Equal(DxfLoadErrorCode.FileNotFound, missingFile.Result.ErrorCode);

        using var badStream = new MemoryStream("not a dxf"u8.ToArray());
        var missingHeader = DXFLoader.Load(badStream);
        Assert.Equal(DxfLoadStatus.Failed, missingHeader.Result.Status);
        Assert.Equal(DxfLoadErrorCode.MissingVersionHeader, missingHeader.Result.ErrorCode);

        var oldDoc = new CadDocument(ACadVersion.AC1006);
        byte[] oldBytes;
        using (var oldWriterStream = new MemoryStream())
        {
            DxfWriter.Write(oldWriterStream, oldDoc, binary: false);
            oldBytes = oldWriterStream.ToArray();
        }
        using var oldStream = new MemoryStream(oldBytes);
        var unsupportedVersion = DXFLoader.Load(oldStream);
        Assert.Equal(DxfLoadStatus.Failed, unsupportedVersion.Result.Status);
        Assert.Equal(DxfLoadErrorCode.UnsupportedVersion, unsupportedVersion.Result.ErrorCode);

        // WrongThread & NotInitialized host error codes.
        RunOnSta(() =>
        {
            using var viewer = new ViewerControl();
            DxfLoadResult? offThread = null;
            var worker = new Thread(() => offThread = viewer.LoadDxf("any.dxf"));
            worker.Start();
            worker.Join();
            Assert.Equal(DxfLoadErrorCode.WrongThread, offThread!.ErrorCode);

            using var stream = new MemoryStream(BuildSampleDxfBytes());
            var uninitSync = viewer.LoadDxf(stream, displayName: "mem.dxf");
            Assert.Equal(DxfLoadErrorCode.NotInitialized, uninitSync.ErrorCode);
            Assert.Equal("mem.dxf", viewer.LastLoadedPath);

            var uninitAsync = viewer.LoadDxfAsync(stream, displayName: "mem-async.dxf").GetAwaiter().GetResult();
            Assert.Equal(DxfLoadErrorCode.NotInitialized, uninitAsync.ErrorCode);

            var nullStream = viewer.LoadDxf((Stream)null!);
            Assert.Equal(DxfLoadErrorCode.InvalidInput, nullStream.ErrorCode);
        });
    }

    [Fact]
    public void ClearResetsSceneLayoutsSelectionAndLoadMetadata()
    {
        RunOnSta(() =>
        {
            using var viewer = new ViewerControl();
            var scene = GetField<Scene>(viewer, "testScene");
            scene.Layers.Add(new Layer("L1"));
            var entityId = scene.RegisterSceneEntity("10", "LINE", "L1");
            Assert.True(viewer.SelectEntity(entityId));

            var paperScene = new Scene();
            var layoutData = new DxfLayoutSceneData("Layout1", 1, paperScene, null, new Scene(), default, default, default, []);
            var paperCamera = new Camera();
            var layout = new ViewerControl.LoadedLayout(
                layoutData,
                new RenderScene(paperScene, null!),
                null,
                new RenderScene(layoutData.ViewportBorderScene, null!),
                paperCamera,
                new CameraController(paperCamera),
                []);
            GetField<List<ViewerControl.LoadedLayout>>(viewer, "loadedLayouts").Add(layout);
            SetField(viewer, "activeLayout", layout);

            var selectionCleared = false;
            var layoutChanged = 0;
            var layersChanged = 0;
            viewer.SelectionChanged += (_, e) => selectionCleared = e.CurrentEntity == null;
            viewer.ActiveLayoutChanged += (_, _) => layoutChanged++;
            viewer.LayerVisibilityChanged += (_, _) => layersChanged++;

            viewer.Clear();

            Assert.True(selectionCleared);
            Assert.True(layoutChanged >= 1);
            Assert.True(layersChanged >= 1);
            Assert.Null(viewer.SelectedEntity);
            Assert.Null(viewer.LastLoadedPath);
            Assert.Null(viewer.LastDxfLoadResult);
            Assert.Equal("Model", viewer.ActiveLayoutName);
            Assert.Equal(["Model"], viewer.LayoutNames);
            Assert.Empty(viewer.GetLayers());
        });
    }

    private static byte[] BuildSampleDxfBytes()
    {
        var doc = new CadDocument(ACadVersion.AC1027);
        var layer = new ACadSharp.Tables.Layer("RedLayer") { Color = new ACadSharp.Color(255, 0, 0) };
        doc.Layers.Add(layer);
        doc.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(10, 5, 0)) { Layer = layer });
        using var ms = new MemoryStream();
        DxfWriter.Write(ms, doc, binary: false);
        return ms.ToArray();
    }

    private static void DisposeOutcome(DxfLoadOutcome outcome)
    {
        outcome.Scene?.Dispose();
        foreach (var layout in outcome.Layouts ?? [])
        {
            layout.PaperScene.Dispose();
            layout.PaperSheetScene?.Dispose();
            layout.ViewportBorderScene.Dispose();
        }
    }

    private static T GetField<T>(object target, string name) =>
        (T)target.GetType().GetField(name, NonPublicInstance)!.GetValue(target)!;

    private static void SetField(object target, string name, object? value) =>
        target.GetType().GetField(name, NonPublicInstance)!.SetValue(target, value);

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
}
