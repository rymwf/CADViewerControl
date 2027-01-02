// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Header;
using ACadSharp.IO;
using ACadSharp.Tables;
using CSMath;
using CadViewer3D;
using System.ComponentModel;
using System.Runtime.InteropServices;
using CadViewer3D.Camera;
using CadViewer3D.Load;
using CadViewer3D.Mathematics;
using CadViewer3D.Render;
using CadViewer3D.Render.VisualStyles;
using CadViewer3D.Scene;
using OpenTK;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using System.IO;
using Xunit;
using OpenTkQuaternion = OpenTK.Mathematics.Quaternion;
using ViewerLayer = CadViewer3D.Scene.Layer;
using ViewerVertex = CadViewer3D.Scene.Vertex;
using ViewerControl = CadViewer3D.CADViewerControl;
using DxfHatch = ACadSharp.Entities.Hatch;

namespace CADViewerControl.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class OpenGlRenderingCollection
{
    public const string Name = "OpenGL rendering";
}

[Collection(OpenGlRenderingCollection.Name)]
public sealed class Ordered2DRenderingTests
{
    private static readonly VisualStyleDescriptor OpaqueStyle = new()
    {
        FaceMode = FaceMode.Solid,
        LightingModel = LightingModel.Off,
        EdgeMode = EdgeMode.MeshEdges,
    };

    [SkippableFact]
    public void WipeoutDoorInsertHandlesKeepPlanarRangesAndHierarchicalOrder()
    {
        TestAssets.SkipUnlessAvailable();
        var fixture = Path.Combine(TestAssets.ExamplesDxfDirectory!, "wipeout_door.dxf");
        var outcome = DXFLoader.Load(fixture);
        var scene = Assert.IsType<Scene>(outcome.Scene);

        try
        {
            var geometryById = scene.Layers.SelectMany(layer => layer.Drawables).ToDictionary(mesh => mesh.Id);
            foreach (var handle in new[] { "364", "423" })
            {
                Assert.True(scene.TryGetSceneEntityId(handle, out var entityId));
                Assert.True(scene.TryGetSceneEntity(entityId, out var entity));
                Assert.NotEmpty(entity!.GeometryRanges);
                Assert.All(entity.GeometryRanges, range => Assert.NotNull(range.DrawOrderKey));
                Assert.Contains(entity.GeometryRanges, range =>
                    range.IsPlanar2D && range.DrawOrderKey!.Components.Count >= 3);
            }

            Assert.Contains(scene.Layers.SelectMany(layer => layer.Drawables), mesh =>
                mesh.RenderState.IsWipeout && mesh.EntityRanges.Any(range => range.IsPlanar2D && range.DrawOrderKey != null));

            var firstInsert = Assert.Single(scene.Entities, entity => entity.Handle == "364");
            var secondInsert = Assert.Single(scene.Entities, entity => entity.Handle == "423");
            var firstPath = firstInsert.GeometryRanges.Where(range => range.IsPlanar2D)
                .MinBy(range => range.DrawOrderKey)!.DrawOrderKey!;
            var secondPath = secondInsert.GeometryRanges.Where(range => range.IsPlanar2D)
                .MinBy(range => range.DrawOrderKey)!.DrawOrderKey!;
            Assert.True(
                secondPath.Components[0] < firstPath.Components[0],
                $"Unexpected SORTENTS order: handle 423 path [{string.Join(',', secondPath.Components)}], handle 364 path [{string.Join(',', firstPath.Components)}].");
        }
        finally
        {
            scene.Dispose();
        }
    }

    [Fact]
    public void SortentsTableControlsModelAndNestedBlockRangeOrder()
    {
        var nestedBlock = new BlockRecord("NestedOrder");
        var lowerLine = new Line(new XYZ(0, 0, 0), new XYZ(2, 0, 0));
        var upperLine = new Line(new XYZ(0, 1, 0), new XYZ(2, 1, 0));
        nestedBlock.Entities.Add(lowerLine);
        nestedBlock.Entities.Add(upperLine);
        var nestedSort = nestedBlock.CreateSortEntitiesTable();
        nestedSort.Add(lowerLine, 20);
        nestedSort.Add(upperLine, 10);

        var outerBlock = new BlockRecord("OuterOrder");
        outerBlock.Entities.Add(new Insert(nestedBlock));
        var insert = new Insert(outerBlock);
        var modelLine = new Line(new XYZ(0, 3, 0), new XYZ(2, 3, 0));

        var document = new CadDocument();
        // SORTENTS bit 16 is obsolete; the explicit SORTENTSTABLE still controls order.
        document.Header.EntitySortingFlags = ObjectSortingFlags.Disabled;
        document.BlockRecords.Add(nestedBlock);
        document.BlockRecords.Add(outerBlock);
        document.Entities.Add(modelLine);
        document.Entities.Add(insert);
        var modelSort = document.ModelSpace.CreateSortEntitiesTable();
        modelSort.Add(modelLine, 20);
        modelSort.Add(insert, 10);

        var path = Path.Combine(Path.GetTempPath(), $"ordered-sortents-{Guid.NewGuid():N}.dxf");
        DxfWriter.Write(path, document);
        var outcome = DXFLoader.Load(path);
        var scene = Assert.IsType<Scene>(outcome.Scene);

        try
        {
            var insertRoot = Assert.Single(scene.Entities, entity => entity.EntityType == "Insert");
            var modelLineRoot = Assert.Single(scene.Entities, entity => entity.EntityType == "Line");
            var insertKey = insertRoot.GeometryRanges.MinBy(range => range.DrawOrderKey)!.DrawOrderKey!;
            var modelLineKey = Assert.Single(modelLineRoot.GeometryRanges).DrawOrderKey!;
            Assert.True(insertKey.CompareTo(modelLineKey) < 0);

            var nestedRanges = insertRoot.GeometryRanges
                .Where(range => range.IsPlanar2D)
                .OrderBy(range => range.DrawOrderKey)
                .ToArray();
            Assert.Equal(2, nestedRanges.Length);
            Assert.All(nestedRanges, range => Assert.True(range.DrawOrderKey!.Components.Count >= 5));
            Assert.Equal(new[] { 1f, 0f }, nestedRanges.Select(range => range.Bounds.Min.Y).ToArray());
        }
        finally
        {
            scene.Dispose();
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData((byte)ObjectSortingFlags.Disabled)]
    [InlineData((byte)ObjectSortingFlags.Redraw)]
    [InlineData((byte)ObjectSortingFlags.Regen)]
    public void SortentsTableIgnoresObsoleteSortentsFlags(byte rawFlags)
    {
        var block = new BlockRecord("RecordOrder");
        block.Entities.Add(new Line(new XYZ(0, 2, 0), new XYZ(2, 2, 0)));
        block.Entities.Add(new Line(new XYZ(0, 3, 0), new XYZ(2, 3, 0)));
        var blockSort = block.CreateSortEntitiesTable();
        blockSort.Add(block.Entities[0], 20);
        blockSort.Add(block.Entities[1], 10);

        var document = new CadDocument();
        document.Header.EntitySortingFlags = (ObjectSortingFlags)rawFlags;
        document.BlockRecords.Add(block);
        var firstModelLine = new Line(new XYZ(0, 0, 0), new XYZ(2, 0, 0));
        var secondModelLine = new Line(new XYZ(0, 1, 0), new XYZ(2, 1, 0));
        document.Entities.Add(firstModelLine);
        document.Entities.Add(secondModelLine);
        document.Entities.Add(new Insert(block));
        var modelSort = document.ModelSpace.CreateSortEntitiesTable();
        modelSort.Add(firstModelLine, 20);
        modelSort.Add(secondModelLine, 10);

        var path = Path.Combine(Path.GetTempPath(), $"ordered-record-sortents-{Guid.NewGuid():N}.dxf");
        DxfWriter.Write(path, document);
        SetHeaderVariable(path, "$SORTENTS", "280", rawFlags.ToString(System.Globalization.CultureInfo.InvariantCulture));

        var outcome = DXFLoader.Load(path);
        var scene = Assert.IsType<Scene>(outcome.Scene);
        try
        {
            var modelLineYs = scene.Entities
                .Where(entity => entity.EntityType == "Line")
                .OrderBy(entity => entity.GeometryRanges.Min(range => range.DrawOrderKey))
                .Select(entity => Assert.Single(entity.GeometryRanges).Bounds.Min.Y)
                .ToArray();
            Assert.Equal(new[] { 1f, 0f }, modelLineYs);

            var insert = Assert.Single(scene.Entities, entity => entity.EntityType == "Insert");
            var blockLineYs = insert.GeometryRanges
                .Where(range => range.IsPlanar2D)
                .OrderBy(range => range.DrawOrderKey)
                .Select(range => range.Bounds.Min.Y)
                .ToArray();
            Assert.Equal(new[] { 3f, 2f }, blockLineYs);
        }
        finally
        {
            scene.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void MissingSortentsHeaderLeavesRecordOrderWithoutSortentsTable()
    {
        var document = new CadDocument();
        document.Header.EntitySortingFlags = ObjectSortingFlags.Disabled;
        var firstLine = new Line(new XYZ(0, 0, 0), new XYZ(2, 0, 0));
        var secondLine = new Line(new XYZ(0, 1, 0), new XYZ(2, 1, 0));
        document.Entities.Add(firstLine);
        document.Entities.Add(secondLine);

        var path = Path.Combine(Path.GetTempPath(), $"ordered-default-sortents-{Guid.NewGuid():N}.dxf");
        DxfWriter.Write(path, document);
        ReverseLineHandlesInRecordOrder(path, expectedLineCount: 2);
        RemoveHeaderVariableIfPresent(path, "$SORTENTS");

        var outcome = DXFLoader.Load(path);
        var scene = Assert.IsType<Scene>(outcome.Scene);
        try
        {
            var modelLineYs = scene.Entities
                .Where(entity => entity.EntityType == "Line")
                .OrderBy(entity => entity.GeometryRanges.Min(range => range.DrawOrderKey))
                .Select(entity => Assert.Single(entity.GeometryRanges).Bounds.Min.Y)
                .ToArray();
            Assert.Equal(new[] { 0f, 1f }, modelLineYs);
        }
        finally
        {
            scene.Dispose();
            File.Delete(path);
        }
    }

    private static void ReverseLineHandlesInRecordOrder(string path, int expectedLineCount)
    {
        var lines = File.ReadAllLines(path);
        string? section = null;
        var lineCount = 0;
        for (var i = 0; i + 1 < lines.Length; i += 2)
        {
            var groupCode = lines[i].Trim();
            var value = lines[i + 1].Trim();
            if (groupCode == "0" && value == "SECTION" && i + 3 < lines.Length && lines[i + 2].Trim() == "2")
            {
                section = lines[i + 3].Trim();
                continue;
            }
            if (groupCode == "0" && value == "ENDSEC")
            {
                section = null;
                continue;
            }
            if (section is not ("BLOCKS" or "ENTITIES") || groupCode != "0" || value != "LINE")
                continue;

            for (var groupIndex = i + 2; groupIndex + 1 < lines.Length && lines[groupIndex].Trim() != "0"; groupIndex += 2)
            {
                if (lines[groupIndex].Trim() != "5")
                    continue;

                lines[groupIndex + 1] = (0xF0000000UL - (ulong)lineCount).ToString("X", System.Globalization.CultureInfo.InvariantCulture);
                lineCount++;
                break;
            }
        }

        Assert.Equal(expectedLineCount, lineCount);
        File.WriteAllLines(path, lines);
    }

    private static void SetHeaderVariable(string path, string variableName, string groupCode, string value)
    {
        var lines = File.ReadAllLines(path).ToList();
        RemoveHeaderVariableIfPresent(lines, variableName);
        var headerEnd = FindHeaderEnd(lines);
        lines.InsertRange(headerEnd, new[] { "9", variableName, groupCode, value });
        File.WriteAllLines(path, lines);
    }

    private static void RemoveHeaderVariableIfPresent(string path, string variableName)
    {
        var lines = File.ReadAllLines(path).ToList();
        if (!RemoveHeaderVariableIfPresent(lines, variableName))
            return;

        File.WriteAllLines(path, lines);
    }

    private static bool RemoveHeaderVariableIfPresent(List<string> lines, string variableName)
    {
        var inHeader = false;
        for (var i = 0; i + 1 < lines.Count; i += 2)
        {
            var groupCode = lines[i].Trim();
            var value = lines[i + 1].Trim();
            if (groupCode == "0" && value == "SECTION" && i + 3 < lines.Count && lines[i + 2].Trim() == "2")
            {
                inHeader = lines[i + 3].Trim() == "HEADER";
                continue;
            }
            if (groupCode == "0" && value == "ENDSEC")
            {
                if (inHeader)
                    return false;
                inHeader = false;
                continue;
            }
            if (!inHeader || groupCode != "9" || !value.Equals(variableName, StringComparison.OrdinalIgnoreCase))
                continue;

            Assert.True(i + 3 < lines.Count, $"Header variable '{variableName}' has no value.");
            lines.RemoveRange(i, 4);
            return true;
        }

        return false;
    }

    private static int FindHeaderEnd(IReadOnlyList<string> lines)
    {
        for (var i = 0; i + 3 < lines.Count; i += 2)
        {
            if (lines[i].Trim() == "0" && lines[i + 1].Trim() == "SECTION" &&
                lines[i + 2].Trim() == "2" && lines[i + 3].Trim() == "HEADER")
            {
                for (var headerIndex = i + 4; headerIndex + 1 < lines.Count; headerIndex += 2)
                {
                    if (lines[headerIndex].Trim() == "0" && lines[headerIndex + 1].Trim() == "ENDSEC")
                        return headerIndex;
                }
            }
        }

        throw new Xunit.Sdk.XunitException("DXF HEADER section was not present.");
    }

    [Fact]
    public void PaperLayoutRendersWhiteSheetWithBoundaryOnWorkspaceBackground()
    {
        const int width = 120;
        const int height = 80;
        var document = new CadDocument(ACadVersion.AC1027);
        document.PaperSpace.Layout.PaperWidth = 100;
        document.PaperSpace.Layout.PaperHeight = 60;
        document.PaperSpace.Layout.PaperRotation = ACadSharp.Objects.PlotRotation.NoRotation;
        document.PaperSpace.Entities.Add(new Line(new XYZ(10, 10, 0), new XYZ(20, 10, 0)));

        var path = Path.Combine(Path.GetTempPath(), $"paper-sheet-{Guid.NewGuid():N}.dxf");
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(width, height);
        using var renderer = new RendererContext();
        try
        {
            DxfWriter.Write(path, document);
            var outcome = DXFLoader.Load(path);
            using var modelScene = renderer.UploadScene(Assert.IsType<Scene>(outcome.Scene));
            var layouts = ViewerControl.UploadLayouts(renderer, outcome.Layouts!, modelScene.Data, width, height);
            try
            {
                var layout = Assert.Single(layouts);
                Assert.True(layout.Data.PaperSheet.IsValid);
                Assert.Equal(0f, layout.Data.PaperSheet.Min.X, 3);
                Assert.Equal(0f, layout.Data.PaperSheet.Min.Y, 3);
                Assert.Equal(100f, layout.Data.PaperSheet.Max.X, 3);
                Assert.Equal(60f, layout.Data.PaperSheet.Max.Y, 3);
                Assert.NotNull(layout.PaperSheetRenderScene);

                layout.PaperCamera.OrthoScale = 1f;
                layout.PaperCamera.ParentTransform.Translation = new Vector3(50f, 30f, 0f);
                layout.PaperCamera.LocalTransform.Translation = new Vector3(0f, 0f, 1000f);

                GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
                GL.Enable(EnableCap.DepthTest);
                GL.DepthMask(true);
                GL.DepthFunc(DepthFunction.Lequal);
                ViewerControl.DrawLayout(renderer, modelScene, layout, new System.Windows.DpiScale(1, 1));

                AssertPixel(ReadPixel(4, 4), 255, 255, 255,
                    "AutoCAD paper-space canvas outside the paper sheet is white.");
                AssertPixel(ReadPixel(60, 40), 255, 255, 255,
                    "The paper sheet interior must be white.");
                AssertPixel(ReadPixel(12, 12), 255, 255, 255,
                    "The paper sheet interior near the origin must be white.");
                var boundaryFound = false;
                for (var x = 8; x <= 12; x++)
                {
                    var pixel = ReadPixel(x, 40);
                    boundaryFound |= pixel[0] == pixel[1] && pixel[1] == pixel[2] &&
                                     pixel[0] < 220;
                }
                Assert.True(boundaryFound, "The white paper sheet must have a visible boundary.");
            }
            finally
            {
                ViewerControl.DisposeLayoutSet(layouts);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void PaperSpaceEntityOverlappingViewportRemainsVisibleOnTop()
    {
        const int width = 120;
        const int height = 80;
        var document = new CadDocument(ACadVersion.AC1027);
        document.PaperSpace.Layout.PaperWidth = 100;
        document.PaperSpace.Layout.PaperHeight = 60;
        document.PaperSpace.Layout.PaperRotation = ACadSharp.Objects.PlotRotation.NoRotation;
        var viewport = new Viewport
        {
            Center = new XYZ(50, 30, 0),
            Width = 60,
            Height = 40,
            ViewCenter = new XY(0, 0),
            ViewHeight = 40,
            ViewTarget = XYZ.Zero,
            ViewDirection = XYZ.AxisZ,
        };
        document.PaperSpace.Layout.AddViewport(viewport);
        // Red horizontal line crossing directly through the viewport center in paper space.
        var paperLine = new Line(new XYZ(20, 30, 0), new XYZ(80, 30, 0))
        {
            Color = new ACadSharp.Color(255, 0, 0),
        };
        document.PaperSpace.Entities.Add(paperLine);

        var path = Path.Combine(Path.GetTempPath(), $"paper-overlap-{Guid.NewGuid():N}.dxf");
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(width, height);
        using var renderer = new RendererContext();
        try
        {
            DxfWriter.Write(path, document);
            var outcome = DXFLoader.Load(path);
            using var modelScene = renderer.UploadScene(Assert.IsType<Scene>(outcome.Scene));
            var layouts = ViewerControl.UploadLayouts(renderer, outcome.Layouts!, modelScene.Data, width, height);
            try
            {
                var layout = Assert.Single(layouts);
                layout.PaperCamera.OrthoScale = 1f;
                layout.PaperCamera.ParentTransform.Translation = new Vector3(50f, 30f, 0f);
                layout.PaperCamera.LocalTransform.Translation = new Vector3(0f, 0f, 1000f);

                GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
                GL.Enable(EnableCap.DepthTest);
                GL.DepthMask(true);
                GL.DepthFunc(DepthFunction.Lequal);
                ViewerControl.DrawLayout(renderer, modelScene, layout, new System.Windows.DpiScale(1, 1));

                var redHit = false;
                for (var y = 38; y <= 42; y++)
                {
                    var pixel = ReadPixel(60, y);
                    redHit |= pixel[0] > 200 && pixel[1] < 80 && pixel[2] < 80;
                }
                Assert.True(redHit, "Paper-space entities overlapping a viewport must remain visible on top of the viewport clear.");
            }
            finally
            {
                ViewerControl.DisposeLayoutSet(layouts);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void BufferUpdateWithPositiveOffsetPreservesPrefixAndPayload()
    {
        using var context = new WglOffscreenContext();
        using var buffer = new CadViewer3D.Render.Buffer();
        buffer.Update(new List<int> { 11, 22 }, offset: 0);
        buffer.Update(new List<int> { 33, 44 }, offset: 2 * sizeof(int));

        Assert.Equal(4 * sizeof(int), buffer.Size);
        var readback = new int[4];
        GL.BindBuffer(BufferTarget.ArrayBuffer, buffer.Handle);
        GL.GetBufferSubData(BufferTarget.ArrayBuffer, IntPtr.Zero, 4 * sizeof(int), readback);
        GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
        Assert.Equal([11, 22, 33, 44], readback);

        buffer.Update(55, offset: 4 * sizeof(int));
        Assert.Equal(5 * sizeof(int), buffer.Size);
        var readback5 = new int[5];
        GL.BindBuffer(BufferTarget.ArrayBuffer, buffer.Handle);
        GL.GetBufferSubData(BufferTarget.ArrayBuffer, IntPtr.Zero, 5 * sizeof(int), readback5);
        GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
        Assert.Equal([11, 22, 33, 44, 55], readback5);
    }

    [Theory]
    [InlineData(0, 0L)]
    [InlineData(67_108_863, 2_147_483_616L)]
    [InlineData(67_108_864, 2_147_483_648L)]
    [InlineData(67_108_865, 2_147_483_680L)]
    [InlineData(134_217_727, 4_294_967_264L)]
    [InlineData(134_217_728, 4_294_967_296L)]
    [InlineData(134_217_729, 4_294_967_328L)]
    public void SceneBufferByteCountsPreserveNativeOffsets(int vertices, long bytes)
    {
        // The vertex layout is 32 bytes, instance data 16, and indices 2. Exercise
        // both sides of the 2 and 4 GiB boundaries without allocating large arrays.
        if (IntPtr.Size == 4 && bytes > int.MaxValue)
        {
            Assert.Throws<OverflowException>(() => SceneGpuResources.ByteCount<ViewerVertex>(vertices));
            return;
        }

        Assert.Equal(bytes, (long)SceneGpuResources.ByteCount<ViewerVertex>(vertices));
        Assert.Equal(bytes, (long)SceneGpuResources.ByteCount<InstanceAttribute>(vertices * 2));
        if (vertices <= int.MaxValue / 16)
            Assert.Equal(bytes, (long)SceneGpuResources.ByteCount<ushort>(vertices * 16));
    }

    [Fact]
    public void SceneVertexUpdatesPreserveSurroundingDataAcrossGrowth()
    {
        using var context = new WglOffscreenContext();
        using var scene = new Scene();
        scene.Vertices.AddRange([new ViewerVertex(1, 0, 0), new ViewerVertex(2, 0, 0)]);
        using var resources = SceneGpuResources.Upload(scene);
        var handle = resources.VertexBuffer;
        scene.Vertices.Add(new ViewerVertex(3, 0, 0));
        resources.ReuploadVertices(scene);
        Assert.Equal(handle, resources.VertexBuffer);
        scene.Vertices[1] = new ViewerVertex(4, 0, 0);
        resources.UpdateVertices(scene, [
            new SceneGeometry { vertexOffset = int.MaxValue, vertexCount = 2 },
            new SceneGeometry { vertexOffset = 1, vertexCount = uint.MaxValue },
            new SceneGeometry { vertexOffset = 1, vertexCount = 1 }
        ]);
        Assert.Equal(3, resources.VertexUploadCount);
        var readback = new ViewerVertex[3];
        GL.BindBuffer(BufferTarget.ArrayBuffer, handle);
        GL.GetBufferParameter(BufferTarget.ArrayBuffer, BufferParameterName.BufferSize, out long allocated);
        Assert.Equal(96L, allocated);
        GL.GetBufferSubData(BufferTarget.ArrayBuffer, IntPtr.Zero, 96, readback);
        GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
        Assert.Equal(scene.Vertices, readback);
        Assert.Equal(ErrorCode.NoError, GL.GetError());
    }

    [Fact]
    public void FailedVertexBufferGrowthDoesNotCountAsAnUpload()
    {
        using var context = new WglOffscreenContext();
        using var scene = new Scene();
        scene.Vertices.Add(new ViewerVertex(1, 0, 0));
        using var resources = SceneGpuResources.Upload(scene);
        var handle = resources.VertexBuffer;
        // Force GL to reject the resize without exhausting the machine's GPU memory.
        GL.BindBuffer(BufferTarget.ArrayBuffer, handle);
        GL.BufferStorage(BufferTarget.ArrayBuffer, 32, IntPtr.Zero, BufferStorageFlags.None);
        GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
        Assert.Equal(ErrorCode.NoError, GL.GetError());

        scene.Vertices.Add(new ViewerVertex(2, 0, 0));
        Assert.Throws<InvalidOperationException>(() => resources.ReuploadVertices(scene));
        Assert.Equal(ErrorCode.InvalidOperation, GL.GetError());
        Assert.Equal(0, GL.GetInteger(GetPName.ArrayBufferBinding));
        Assert.Equal(1, resources.VertexUploadCount);
        resources.Dispose();
        Assert.False(GL.IsBuffer(handle));
    }

    [Fact]
    public void UpdateIndexRangesUploadsSafelyWhenNoVaoIsBound()
    {
        using var context = new WglOffscreenContext();
        var scene = new Scene();
        var layer = new ViewerLayer("0");
        scene.Layers.Add(layer);
        var geometry = new SceneGeometry
        {
            primitiveType = GeometryPrimitive.Triangles,
            vertexOffset = 0,
            vertexCount = 3,
            firstIndex = 0,
            indexCount = 3,
            firstInstance = 0,
            instanceCount = 1,
            RenderState = new GeometryRenderState
            {
                Role = GeometryRenderRole.SurfaceMeshFill,
                EdgePolicy = GeometryEdgePolicy.Generate,
            },
            HasExplicitEdgeTopology = true,
            ExplicitEdgeIndices = [0, 1, 1, 2, 2, 0],
        };
        scene.Vertices.AddRange([
            new ViewerVertex(new Vec3(0, 0, 0), Vec3.UnitZ),
            new ViewerVertex(new Vec3(1, 0, 0), Vec3.UnitZ),
            new ViewerVertex(new Vec3(0, 1, 0), Vec3.UnitZ),
        ]);
        scene.Indices.AddRange([0, 1, 2]);
        scene.InstanceAttributes.Add(new InstanceAttribute { Color = 0xFFFFFFFFu, primitiveType = (int)GeometryPrimitive.Triangles });
        layer.Drawables.Add(geometry);

        using var renderer = new RendererContext();
        using var renderScene = renderer.UploadScene(scene);
        Assert.True(geometry.silhouetteEdgeIndexCount >= 2);

        // Modify silhouette index pair and upload with VAO 0 bound (OpenGL 4.5 Core Profile scenario).
        var first = (int)geometry.silhouetteEdgeFirstIndex;
        scene.Indices[first] = 2;
        scene.Indices[first + 1] = 1;
        GL.BindVertexArray(0);
        while (GL.GetError() != ErrorCode.NoError) { }
        renderScene.Resources.UpdateIndexRanges(scene, [
            new SceneGeometry { silhouetteEdgeFirstIndex = int.MaxValue, silhouetteEdgeIndexCount = 2 },
            geometry
        ]);
        var readback = new ushort[scene.Indices.Count];
        GL.BindBuffer(BufferTarget.ArrayBuffer, renderScene.Resources.IndexBuffer);
        GL.GetBufferSubData(BufferTarget.ArrayBuffer, IntPtr.Zero, readback.Length * sizeof(ushort), readback);
        GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
        Assert.Equal(scene.Indices, readback);
        Assert.Equal(ErrorCode.NoError, GL.GetError());
        Assert.Equal(1, renderScene.Resources.IndexUploadCount);
    }

    [Fact]
    public void RealisticOpaqueMaterialRendersWithTransparentMaterialAndWipeout()
    {
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(64, 64);
        var scene = new Scene();
        var layer = new ViewerLayer("0");
        scene.Layers.Add(layer);
        var entity = scene.RegisterSceneEntity("1", "MESH", "0");
        Assert.True(scene.TryGetSceneEntity(entity, out var sceneEntity));

        // Opaque red 3D material quad centered at (0, 0, 0) (non-planar).
        var opaqueMesh = new SceneGeometry
        {
            primitiveType = GeometryPrimitive.Triangles,
            vertexOffset = 0,
            vertexCount = 4,
            firstIndex = 0,
            indexCount = 6,
            firstInstance = 0,
            instanceCount = 1,
            RenderState = new GeometryRenderState
            {
                HasMaterial = true,
                MaterialHasTransparency = false,
                MaterialColor = Common.PackUnorm4x8(220, 40, 40, 255),
                MaterialSpecularColor = 0,
                MaterialGloss = 0.2f,
            },
            AABB = new AABB { Min = new Vec3(-2, -2, -0.5f), Max = new Vec3(2, 2, 0.5f) },
        };
        scene.Vertices.AddRange([
            new ViewerVertex(new Vec3(-2, -2, 0), Vec3.UnitZ),
            new ViewerVertex(new Vec3(2, -2, 0), Vec3.UnitZ),
            new ViewerVertex(new Vec3(2, 2, 0), Vec3.UnitZ),
            new ViewerVertex(new Vec3(-2, 2, 0), Vec3.UnitZ),
        ]);
        scene.Indices.AddRange([0, 1, 2, 0, 2, 3]);
        scene.InstanceAttributes.Add(new InstanceAttribute { Color = Common.PackUnorm4x8(220, 40, 40, 255), primitiveType = (int)GeometryPrimitive.Triangles });
        opaqueMesh.EntityRanges.Add(new EntityGeometryRange(sceneEntity!, 0, 4, 0, 6, isPlanar2D: false));
        layer.Drawables.Add(opaqueMesh);

        // Off-screen transparent material triangle + off-screen wipeout to trigger both flags.
        var transparentMesh = new SceneGeometry
        {
            primitiveType = GeometryPrimitive.Triangles,
            vertexOffset = 4,
            vertexCount = 3,
            firstIndex = 6,
            indexCount = 3,
            firstInstance = 1,
            instanceCount = 1,
            RenderState = new GeometryRenderState
            {
                HasMaterial = true,
                MaterialHasTransparency = true,
                MaterialColor = Common.PackUnorm4x8(40, 200, 40, 128),
            },
            AABB = new AABB { Min = new Vec3(10, 10, 0), Max = new Vec3(12, 12, 0) },
        };
        scene.Vertices.AddRange([
            new ViewerVertex(new Vec3(10, 10, 0), Vec3.UnitZ),
            new ViewerVertex(new Vec3(12, 10, 0), Vec3.UnitZ),
            new ViewerVertex(new Vec3(11, 12, 0), Vec3.UnitZ),
        ]);
        scene.Indices.AddRange([0, 1, 2]);
        scene.InstanceAttributes.Add(new InstanceAttribute { Color = Common.PackUnorm4x8(40, 200, 40, 128), primitiveType = (int)GeometryPrimitive.Triangles });
        transparentMesh.EntityRanges.Add(new EntityGeometryRange(sceneEntity!, 0, 3, 0, 3, isPlanar2D: false));
        layer.Drawables.Add(transparentMesh);

        var wipeoutMesh = new SceneGeometry
        {
            primitiveType = GeometryPrimitive.Triangles,
            vertexOffset = 7,
            vertexCount = 3,
            firstIndex = 9,
            indexCount = 3,
            firstInstance = 2,
            instanceCount = 1,
            RenderState = new GeometryRenderState { Role = GeometryRenderRole.Wipeout },
            AABB = new AABB { Min = new Vec3(-12, -12, 0), Max = new Vec3(-10, -10, 0) },
            IsPlanar2D = true,
            DrawOrderKey = new EntityDrawOrderKey(1),
        };
        scene.Vertices.AddRange([
            new ViewerVertex(new Vec3(-12, -12, 0), Vec3.UnitZ),
            new ViewerVertex(new Vec3(-10, -12, 0), Vec3.UnitZ),
            new ViewerVertex(new Vec3(-11, -10, 0), Vec3.UnitZ),
        ]);
        scene.Indices.AddRange([0, 1, 2]);
        scene.InstanceAttributes.Add(new InstanceAttribute { Color = 0xFF000000u, primitiveType = (int)GeometryPrimitive.Triangles });
        wipeoutMesh.EntityRanges.Add(new EntityGeometryRange(sceneEntity!, 0, 3, 0, 3, drawOrderKey: new EntityDrawOrderKey(1), isPlanar2D: true));
        layer.Drawables.Add(wipeoutMesh);

        using var renderer = new RendererContext();
        using var renderScene = renderer.UploadScene(scene);
        Assert.True(scene.HasTransparentMaterials);
        Assert.True(scene.HasWipeouts);

        var camera = new Camera { Width = 64, Height = 64, IsOrtho = true, OrthoScale = 0.1f };
        camera.LocalTransform.Translation = new Vector3(0f, 0f, 10f);

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(true);
        GL.DepthFunc(DepthFunction.Lequal);
        try
        {
            FrameRenderer.Render(
                renderer,
                camera,
                renderScene,
                VisualStyleCatalog.Get(VisualStyle.Realistic),
                showGrid: false,
                System.Windows.Media.Color.FromRgb(0, 0, 0));
            var center = ReadPixel(32, 32);
            Assert.True(center[0] > 80 && center[0] > center[1] * 2 && center[0] > center[2] * 2,
                $"Expected opaque red 3D material mesh to render in Realistic mode with transparent material and wipeout present, got ({center[0]},{center[1]},{center[2]}).");
        }
        finally
        {
            camera.GPUBuffer?.Dispose();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }
    }

    [Fact]
    public void SketchyStyleRendersSingleUncoalescedLineStripAndLineLoop()
    {
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(64, 64);
        var scene = new Scene();
        var layer = new ViewerLayer("0");
        scene.Layers.Add(layer);
        var entityId = scene.RegisterSceneEntity("1", "LWPOLYLINE", "0");
        Assert.True(scene.TryGetSceneEntity(entityId, out var sceneEntity));

        var strip = new SceneGeometry
        {
            primitiveType = GeometryPrimitive.LineStrip,
            vertexOffset = 0,
            vertexCount = 3,
            firstInstance = 0,
            instanceCount = 1,
        };
        scene.Vertices.AddRange([
            new ViewerVertex(new Vec3(-4, -2, 0), Vec3.UnitZ),
            new ViewerVertex(new Vec3(0, 2, 0), Vec3.UnitZ),
            new ViewerVertex(new Vec3(4, -2, 0), Vec3.UnitZ),
        ]);
        scene.InstanceAttributes.Add(new InstanceAttribute { Color = 0xFF00FF00u, LineWidth = 1f, primitiveType = (int)GeometryPrimitive.LineStrip });
        strip.EntityRanges.Add(new EntityGeometryRange(sceneEntity!, 0, 3, 0, 0, isPlanar2D: false));
        layer.Drawables.Add(strip);

        using var renderer = new RendererContext();
        using var renderScene = renderer.UploadScene(scene);
        var camera = new Camera { Width = 64, Height = 64, IsOrtho = true, OrthoScale = 0.2f };
        camera.LocalTransform.Translation = new Vector3(0f, 0f, 10f);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
        GL.Disable(EnableCap.Blend);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(true);
        try
        {
            FrameRenderer.Render(renderer, camera, renderScene, VisualStyleCatalog.Get(VisualStyle.Sketchy),
                showGrid: false, System.Windows.Media.Color.FromRgb(0, 0, 0));
            var overhangHit = false;
            // Sketchy overhang/wobble paints slightly past the raw endpoint (-4,-2) / (4,-2) -> pixels near (12,22) and (52,22).
            for (var y = 18; y <= 46 && !overhangHit; y++)
            for (var x = 8; x <= 56; x++)
            {
                var p = ReadPixel(x, y);
                if (p[1] > 150) { overhangHit = true; break; }
            }
            Assert.True(overhangHit, "Single uncoalesced LineStrip must render in Sketchy style.");
        }
        finally
        {
            camera.GPUBuffer?.Dispose();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }
    }

    [Fact]
    public void MultiViewportPaperLayoutReusesOrderedCommandBuffersAtIdle()
    {
        const int width = 160;
        const int height = 100;
        var document = new CadDocument(ACadVersion.AC1027);
        document.Entities.Add(new Line(new XYZ(-5, -5, 0), new XYZ(5, 5, 0)));
        document.Entities.Add(new Line(new XYZ(-5, 5, 0), new XYZ(5, -5, 0)));
        document.PaperSpace.Layout.PaperWidth = 140;
        document.PaperSpace.Layout.PaperHeight = 80;
        document.PaperSpace.Layout.PaperRotation = ACadSharp.Objects.PlotRotation.NoRotation;
        document.PaperSpace.Layout.AddViewport(new Viewport
        {
            Center = new XYZ(35, 40, 0),
            Width = 50,
            Height = 50,
            ViewCenter = new XY(0, 0),
            ViewHeight = 20,
            ViewDirection = XYZ.AxisZ,
        });
        document.PaperSpace.Layout.AddViewport(new Viewport
        {
            Center = new XYZ(100, 40, 0),
            Width = 50,
            Height = 50,
            ViewCenter = new XY(2, 1),
            ViewHeight = 12,
            ViewDirection = XYZ.AxisZ,
        });

        var path = Path.Combine(Path.GetTempPath(), $"multi-vp-cache-{Guid.NewGuid():N}.dxf");
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(width, height);
        using var renderer = new RendererContext();
        try
        {
            DxfWriter.Write(path, document);
            var outcome = DXFLoader.Load(path);
            using var modelScene = renderer.UploadScene(Assert.IsType<Scene>(outcome.Scene));
            var layouts = ViewerControl.UploadLayouts(renderer, outcome.Layouts!, modelScene.Data, width, height);
            try
            {
                var layout = Assert.Single(layouts);
                layout.PaperCamera.OrthoScale = 1f;
                layout.PaperCamera.ParentTransform.Translation = new Vector3(70f, 40f, 0f);
                layout.PaperCamera.LocalTransform.Translation = new Vector3(0f, 0f, 1000f);
                GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
                GL.Enable(EnableCap.DepthTest);
                GL.DepthMask(true);

                ViewerControl.DrawLayout(renderer, modelScene, layout, new System.Windows.DpiScale(1, 1));
                var warmUploads = modelScene.Resources.DrawCommandUploadCount;
                var warmRebuilds = modelScene.Data.SpatialIndex!.OrderedCommandRebuildCount;
                var warmPaperCameraUploads = layout.PaperCamera.UboUploadCount;

                ViewerControl.DrawLayout(renderer, modelScene, layout, new System.Windows.DpiScale(1, 1));
                Assert.Equal(warmUploads, modelScene.Resources.DrawCommandUploadCount);
                Assert.Equal(warmRebuilds, modelScene.Data.SpatialIndex.OrderedCommandRebuildCount);
                Assert.Equal(warmPaperCameraUploads, layout.PaperCamera.UboUploadCount);
            }
            finally
            {
                ViewerControl.DisposeLayoutSet(layouts);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(VisualStyle.TwoDWireframe)]
    [InlineData(VisualStyle.Sketchy)]
    public void PerspectiveLinesCrossingBehindCameraPlaneRemainVisible(VisualStyle style)
    {
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(64, 64);
        var scene = new Scene();
        var layer = new ViewerLayer("0");
        scene.Layers.Add(layer);
        var entityId = scene.RegisterSceneEntity("1", "LINE", "0");
        Assert.True(scene.TryGetSceneEntity(entityId, out var sceneEntity));

        // Segment extends from well behind the eye (z = +20) straight through the frustum to z = -20.
        var line = new SceneGeometry
        {
            primitiveType = GeometryPrimitive.Lines,
            vertexOffset = 0,
            vertexCount = 2,
            firstInstance = 0,
            instanceCount = 1,
        };
        scene.Vertices.AddRange([
            new ViewerVertex(new Vec3(-2, -1, 20), Vec3.UnitZ),
            new ViewerVertex(new Vec3(2, 1, -20), Vec3.UnitZ),
        ]);
        scene.InstanceAttributes.Add(new InstanceAttribute { Color = 0xFF00FF00u, LineWidth = 4f, primitiveType = (int)GeometryPrimitive.Lines });
        line.EntityRanges.Add(new EntityGeometryRange(sceneEntity!, 0, 2, 0, 0, isPlanar2D: false));
        layer.Drawables.Add(line);

        using var renderer = new RendererContext();
        using var renderScene = renderer.UploadScene(scene);
        var camera = new Camera { Width = 64, Height = 64, IsOrtho = false, Fovy = 60f, ZNear = 1f, ZFar = 100f };
        camera.LocalTransform.Translation = new Vector3(0f, 0f, 5f);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
        GL.Disable(EnableCap.Blend);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(true);
        try
        {
            FrameRenderer.Render(renderer, camera, renderScene, VisualStyleCatalog.Get(style),
                showGrid: false, System.Windows.Media.Color.FromRgb(0, 0, 0));
            var hit = false;
            for (var y = 26; y <= 38 && !hit; y++)
            for (var x = 26; x <= 38; x++)
            {
                var p = ReadPixel(x, y);
                if (p[0] > 80 || p[1] > 80 || p[2] > 80) { hit = true; break; }
            }
            Assert.True(hit, $"{style} must clip (not discard) perspective lines crossing behind the camera plane.");
        }
        finally
        {
            camera.GPUBuffer?.Dispose();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }
    }

    [Fact]
    public void EntityTransparencyBlendsInWireframe()
    {
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(64, 64);
        var scene = new Scene();
        var layer = new ViewerLayer("0");
        scene.Layers.Add(layer);
        var entityId = scene.RegisterSceneEntity("1", "LINE", "0");
        Assert.True(scene.TryGetSceneEntity(entityId, out var sceneEntity));

        var line = new SceneGeometry
        {
            primitiveType = GeometryPrimitive.Lines,
            vertexOffset = 0,
            vertexCount = 2,
            firstInstance = 0,
            instanceCount = 1,
        };
        scene.Vertices.AddRange([
            new ViewerVertex(new Vec3(-4, 0, 0), Vec3.UnitZ),
            new ViewerVertex(new Vec3(4, 0, 0), Vec3.UnitZ),
        ]);
        // 50% alpha pure red over black background -> expect ~128, not 255.
        scene.InstanceAttributes.Add(new InstanceAttribute { Color = Common.PackUnorm4x8(255, 0, 0, 128), LineWidth = 1f, primitiveType = (int)GeometryPrimitive.Lines });
        line.EntityRanges.Add(new EntityGeometryRange(sceneEntity!, 0, 2, 0, 0, isPlanar2D: false));
        layer.Drawables.Add(line);

        using var renderer = new RendererContext();
        using var renderScene = renderer.UploadScene(scene);
        Assert.True(scene.HasTransparentInstances);
        var camera = new Camera { Width = 64, Height = 64, IsOrtho = true, OrthoScale = 0.2f };
        camera.LocalTransform.Translation = new Vector3(0f, 0f, 10f);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
        GL.Disable(EnableCap.Blend);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(true);
        try
        {
            FrameRenderer.Render(renderer, camera, renderScene, VisualStyleCatalog.Get(VisualStyle.Wireframe),
                showGrid: false, System.Windows.Media.Color.FromRgb(0, 0, 0));
            var paintedRed = 0;
            for (var y = 30; y <= 33; y++)
            {
                var p = ReadPixel(32, y);
                if (p[0] > paintedRed)
                    paintedRed = p[0];
            }
            Assert.InRange(paintedRed, 90, 165);
        }
        finally
        {
            camera.GPUBuffer?.Dispose();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }
    }

    [Fact]
    public void OverlaySelectionIgnoresGrayscaleAndXRayAndAvoidsZFighting()
    {
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(64, 64);

        var solidScene = new Scene();
        var solidLayer = new ViewerLayer("0");
        solidScene.Layers.Add(solidLayer);
        var solidEntity = solidScene.RegisterSceneEntity("1", "3DFACE", "0");
        solidScene.TryGetSceneEntity(solidEntity, out var se);
        var quad = new SceneGeometry
        {
            primitiveType = GeometryPrimitive.Triangles,
            vertexOffset = 0,
            vertexCount = 4,
            firstIndex = 0,
            indexCount = 6,
            firstInstance = 0,
            instanceCount = 1,
        };
        solidScene.Vertices.AddRange([
            new ViewerVertex(new Vec3(-2, -2, 0), Vec3.UnitZ),
            new ViewerVertex(new Vec3(2, -2, 0), Vec3.UnitZ),
            new ViewerVertex(new Vec3(2, 2, 0), Vec3.UnitZ),
            new ViewerVertex(new Vec3(-2, 2, 0), Vec3.UnitZ),
        ]);
        solidScene.Indices.AddRange([0, 1, 2, 0, 2, 3]);
        solidScene.InstanceAttributes.Add(new InstanceAttribute { Color = Common.PackUnorm4x8(40, 40, 180, 255), primitiveType = (int)GeometryPrimitive.Triangles });
        quad.EntityRanges.Add(new EntityGeometryRange(se!, 0, 4, 0, 6, isPlanar2D: false));
        solidLayer.Drawables.Add(quad);

        // Coplanar yellow selection box sitting exactly on the quad's perimeter (z = 0).
        var selScene = new Scene();
        var selLayer = new ViewerLayer("sel");
        selScene.Layers.Add(selLayer);
        var selLines = new SceneGeometry
        {
            primitiveType = GeometryPrimitive.Lines,
            vertexOffset = 0,
            vertexCount = 2,
            firstInstance = 0,
            instanceCount = 1,
        };
        selScene.Vertices.AddRange([
            new ViewerVertex(new Vec3(-2, 0, 0), Vec3.UnitZ),
            new ViewerVertex(new Vec3(2, 0, 0), Vec3.UnitZ),
        ]);
        selScene.InstanceAttributes.Add(new InstanceAttribute { Color = Common.PackUnorm4x8(255, 255, 0, 255), LineWidth = 3f, primitiveType = (int)GeometryPrimitive.Lines });
        selLayer.Drawables.Add(selLines);

        using var renderer = new RendererContext();
        using var solidRender = renderer.UploadScene(solidScene);
        using var selRender = renderer.UploadScene(selScene);
        var camera = new Camera { Width = 64, Height = 64, IsOrtho = true, OrthoScale = 0.12f };
        camera.LocalTransform.Translation = new Vector3(0f, 0f, 10f);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(true);
        try
        {
            foreach (var style in new[] { VisualStyle.Grayscale, VisualStyle.XRay, VisualStyle.Shaded })
            {
                FrameRenderer.Render(renderer, camera, solidRender, VisualStyleCatalog.Get(style),
                    showGrid: false, System.Windows.Media.Color.FromRgb(0, 0, 0), selectionScene: selRender);
                var center = ReadPixel(32, 32);
                Assert.True(center[0] > 230 && center[1] > 230 && center[2] < 20,
                    $"{style} selection overlay must remain saturated opaque yellow without Z-fighting, got ({center[0]},{center[1]},{center[2]}).");
            }
        }
        finally
        {
            camera.GPUBuffer?.Dispose();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }
    }

    [Fact]
    public void NonPlanarWidePolylineOutlineStaysVisibleOverCoplanarFill()
    {
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(64, 64);
        var scene = new Scene();
        var layer = new ViewerLayer("0");
        scene.Layers.Add(layer);
        var entityId = scene.RegisterSceneEntity("1", "LWPOLYLINE", "0");
        scene.TryGetSceneEntity(entityId, out var se);

        // Non-planar wide polyline fill quad (z = 0) + coplanar outline segment crossing center (z = 0).
        var fill = new SceneGeometry
        {
            primitiveType = GeometryPrimitive.Triangles,
            vertexOffset = 0,
            vertexCount = 4,
            firstIndex = 0,
            indexCount = 6,
            firstInstance = 0,
            instanceCount = 1,
            RenderState = new GeometryRenderState { Role = GeometryRenderRole.WidePolylineFill, EdgePolicy = GeometryEdgePolicy.Suppress },
        };
        scene.Vertices.AddRange([
            new ViewerVertex(new Vec3(-3, -3, 0), Vec3.UnitZ),
            new ViewerVertex(new Vec3(3, -3, 0), Vec3.UnitZ),
            new ViewerVertex(new Vec3(3, 3, 0), Vec3.UnitZ),
            new ViewerVertex(new Vec3(-3, 3, 0), Vec3.UnitZ),
        ]);
        scene.Indices.AddRange([0, 1, 2, 0, 2, 3]);
        scene.InstanceAttributes.Add(new InstanceAttribute { Color = Common.PackUnorm4x8(0, 180, 0, 255), primitiveType = (int)GeometryPrimitive.Triangles });
        fill.EntityRanges.Add(new EntityGeometryRange(se!, 0, 4, 0, 6, isPlanar2D: false));
        layer.Drawables.Add(fill);

        var outline = new SceneGeometry
        {
            primitiveType = GeometryPrimitive.Lines,
            vertexOffset = 4,
            vertexCount = 2,
            firstInstance = 1,
            instanceCount = 1,
            RenderState = new GeometryRenderState { Role = GeometryRenderRole.WidePolylineOutline, EdgePolicy = GeometryEdgePolicy.Suppress },
        };
        scene.Vertices.AddRange([
            new ViewerVertex(new Vec3(-3, 0, 0), Vec3.UnitZ),
            new ViewerVertex(new Vec3(3, 0, 0), Vec3.UnitZ),
        ]);
        scene.InstanceAttributes.Add(new InstanceAttribute { Color = Common.PackUnorm4x8(0, 180, 0, 255), LineWidth = 1f, primitiveType = (int)GeometryPrimitive.Lines });
        outline.EntityRanges.Add(new EntityGeometryRange(se!, 0, 2, 0, 0, isPlanar2D: false));
        layer.Drawables.Add(outline);

        using var renderer = new RendererContext();
        using var renderScene = renderer.UploadScene(scene);
        var camera = new Camera { Width = 64, Height = 64, IsOrtho = true, OrthoScale = 0.15f };
        camera.LocalTransform.Translation = new Vector3(0f, 0f, 10f);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(true);
        try
        {
            FrameRenderer.Render(renderer, camera, renderScene, VisualStyleCatalog.Get(VisualStyle.Grayscale),
                showGrid: false, System.Windows.Media.Color.FromRgb(0, 0, 0));
            var whiteHit = false;
            byte[] sample = [0, 0, 0, 0];
            for (var y = 30; y <= 33; y++)
            {
                sample = ReadPixel(32, y);
                if (sample[0] > 230 && sample[1] > 230 && sample[2] > 230)
                {
                    whiteHit = true;
                    break;
                }
            }
            Assert.True(whiteHit,
                $"Expected white Grayscale outline over coplanar fill, last sample ({sample[0]},{sample[1]},{sample[2]}).");
        }
        finally
        {
            camera.GPUBuffer?.Dispose();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }
    }

    [Fact]
    public void PointMarkerKeepsObjectColorUnlitInConceptualStyle()
    {
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(64, 64);
        var scene = new Scene();
        var layer = new ViewerLayer("0");
        scene.Layers.Add(layer);
        scene.PointDisplayMode = 3; // Cross
        scene.PointDisplaySize = 4f;
        var entityId = scene.RegisterSceneEntity("1", "POINT", "0");
        scene.TryGetSceneEntity(entityId, out var se);

        var point = new SceneGeometry
        {
            primitiveType = GeometryPrimitive.Points,
            vertexOffset = 0,
            vertexCount = 1,
            firstInstance = 0,
            instanceCount = 1,
            RenderState = new GeometryRenderState { PointMarkerStyle = PointMarkerStyle.AutoCad },
        };
        scene.Vertices.Add(new ViewerVertex(new Vec3(0, 0, 0), Vec3.UnitZ));
        scene.InstanceAttributes.Add(new InstanceAttribute { Color = Common.PackUnorm4x8(0, 255, 0, 255), primitiveType = (int)GeometryPrimitive.Points });
        point.EntityRanges.Add(new EntityGeometryRange(se!, 0, 1, 0, 0, isPlanar2D: false));
        layer.Drawables.Add(point);

        using var renderer = new RendererContext();
        using var renderScene = renderer.UploadScene(scene);
        var camera = new Camera { Width = 64, Height = 64, IsOrtho = true, OrthoScale = 0.2f };
        camera.LocalTransform.Translation = new Vector3(0f, 0f, 10f);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(true);
        try
        {
            FrameRenderer.Render(renderer, camera, renderScene, VisualStyleCatalog.Get(VisualStyle.Conceptual),
                showGrid: false, System.Windows.Media.Color.FromRgb(0, 0, 0));
            var center = ReadPixel(32, 32);
            Assert.True(center[1] > 230 && center[0] < 20 && center[2] < 20,
                $"POINT marker in Conceptual must keep pure green object color instead of Gooch lighting, got ({center[0]},{center[1]},{center[2]}).");
        }
        finally
        {
            camera.GPUBuffer?.Dispose();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }
    }

    [Fact]
    public void TiltedOrthoGridRemainsVisibleAndEdgeOnProducesNoError()
    {
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(64, 64);
        var scene = new Scene();
        var layer = new ViewerLayer("0");
        scene.Layers.Add(layer);
        using var renderer = new RendererContext();
        using var renderScene = renderer.UploadScene(scene);

        var camera = new Camera { Width = 64, Height = 64, IsOrtho = true, OrthoScale = 0.5f, ZNear = 1f, ZFar = 100f };
        camera.ParentTransform.Rotation = OpenTkQuaternion.FromAxisAngle(Vector3.UnitX, 0.8f);
        camera.LocalTransform.Translation = new Vector3(0f, 0f, 50f);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(true);
        try
        {
            var gridScale = GridScale.ForCamera(camera, spacingX: 5f, spacingY: 5f, majorFrequency: 4, adaptive: false);
            FrameRenderer.Render(renderer, camera, renderScene, VisualStyleCatalog.Get(VisualStyle.TwoDWireframe),
                showGrid: true, System.Windows.Media.Color.FromRgb(0, 0, 0), gridScale: gridScale);
            var gridPainted = false;
            for (var y = 0; y < 64 && !gridPainted; y++)
            for (var x = 0; x < 64; x++)
            {
                var p = ReadPixel(x, y);
                if (p[0] > 0 || p[1] > 0 || p[2] > 0) { gridPainted = true; break; }
            }
            Assert.True(gridPainted, "Tilted orthographic grid must remain visible with moderate ZNear/ZFar.");

            // Edge-on view (parallel to XY plane): must not emit GL error.
            camera.ParentTransform.Rotation = OpenTkQuaternion.FromAxisAngle(Vector3.UnitX, MathF.PI / 2f);
            while (GL.GetError() != ErrorCode.NoError) { }
            FrameRenderer.Render(renderer, camera, renderScene, VisualStyleCatalog.Get(VisualStyle.TwoDWireframe),
                showGrid: true, System.Windows.Media.Color.FromRgb(0, 0, 0), gridScale: gridScale);
            Assert.Equal(ErrorCode.NoError, GL.GetError());
        }
        finally
        {
            camera.GPUBuffer?.Dispose();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }
    }

    [Fact]
    public void PaperGridRendersWhenPaperViewportGridFlagIsOn()
    {
        const int width = 120;
        const int height = 80;
        var document = new CadDocument(ACadVersion.AC1027);
        document.PaperSpace.Layout.PaperWidth = 100;
        document.PaperSpace.Layout.PaperHeight = 60;
        document.PaperSpace.Layout.PaperRotation = ACadSharp.Objects.PlotRotation.NoRotation;
        document.PaperSpace.Entities.Add(new Line(new XYZ(10, 10, 0), new XYZ(20, 10, 0)));
        var paperViewport = document.PaperSpace.Layout.PaperViewport ??
                            new Viewport { Center = new XYZ(50, 30, 0), Width = 100, Height = 60 };
        paperViewport.Status = ViewportStatusFlags.GridMode | ViewportStatusFlags.AdaptiveGridDisplay;
        paperViewport.GridSpacing = new XY(10, 10);
        if (document.PaperSpace.Layout.PaperViewport == null)
            document.PaperSpace.Layout.AddViewport(paperViewport);

        var path = Path.Combine(Path.GetTempPath(), $"paper-grid-{Guid.NewGuid():N}.dxf");
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(width, height);
        using var renderer = new RendererContext();
        try
        {
            DxfWriter.Write(path, document);
            var outcome = DXFLoader.Load(path);
            using var modelScene = renderer.UploadScene(Assert.IsType<Scene>(outcome.Scene));
            var layouts = ViewerControl.UploadLayouts(renderer, outcome.Layouts!, modelScene.Data, width, height);
            try
            {
                var layout = Assert.Single(layouts);
                Assert.True(layout.Data.PaperGrid.Enabled);
                layout.PaperCamera.OrthoScale = 1f;
                layout.PaperCamera.ParentTransform.Translation = new Vector3(50f, 30f, 0f);
                layout.PaperCamera.LocalTransform.Translation = new Vector3(0f, 0f, 1000f);
                GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
                GL.Enable(EnableCap.DepthTest);
                GL.DepthMask(true);
                GL.DepthFunc(DepthFunction.Lequal);
                ViewerControl.DrawLayout(renderer, modelScene, layout, new System.Windows.DpiScale(1, 1));

                var gridPainted = false;
                for (var y = 25; y <= 60 && !gridPainted; y++)
                for (var x = 30; x <= 100; x++)
                {
                    var pixel = ReadPixel(x, y);
                    if (pixel[0] != 255 || pixel[1] != 255 || pixel[2] != 255)
                    {
                        gridPainted = true;
                        break;
                    }
                }
                Assert.True(gridPainted, "Enabled paper space grid must render on the white sheet.");
            }
            finally
            {
                ViewerControl.DisposeLayoutSet(layouts);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ViewportGridRendersInsideViewportWithoutPaperGrid()
    {
        const int width = 120;
        const int height = 80;
        var document = new CadDocument(ACadVersion.AC1027);
        document.PaperSpace.Layout.PaperWidth = 100;
        document.PaperSpace.Layout.PaperHeight = 60;
        document.PaperSpace.Layout.PaperRotation = ACadSharp.Objects.PlotRotation.NoRotation;
        document.PaperSpace.Entities.Add(new Line(new XYZ(10, 10, 0), new XYZ(20, 10, 0)));
        var viewport = new Viewport
        {
            Center = new XYZ(50, 30, 0),
            Width = 80,
            Height = 50,
            ViewHeight = 50,
            ViewDirection = XYZ.AxisZ,
            GridSpacing = new XY(10, 10),
            MajorGridLineFrequency = 5,
            Status = ViewportStatusFlags.GridMode | ViewportStatusFlags.AdaptiveGridDisplay |
                     ViewportStatusFlags.DisplayGridBeyondDrawingLimits,
        };
        document.PaperSpace.Layout.AddViewport(viewport);

        var path = Path.Combine(Path.GetTempPath(), $"viewport-grid-{Guid.NewGuid():N}.dxf");
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(width, height);
        using var renderer = new RendererContext();
        try
        {
            DxfWriter.Write(path, document);
            var outcome = DXFLoader.Load(path);
            using var modelScene = renderer.UploadScene(Assert.IsType<Scene>(outcome.Scene));
            var layouts = ViewerControl.UploadLayouts(renderer, outcome.Layouts!, modelScene.Data, width, height);
            try
            {
                var layout = Assert.Single(layouts);
                Assert.False(layout.Data.PaperGrid.Enabled);
                var loadedViewport = Assert.Single(layout.Viewports);
                Assert.True(loadedViewport.Data.Grid.Enabled);

                layout.PaperCamera.OrthoScale = 1f;
                layout.PaperCamera.ParentTransform.Translation = new Vector3(50f, 30f, 0f);
                layout.PaperCamera.LocalTransform.Translation = new Vector3(0f, 0f, 1000f);
                GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
                GL.Enable(EnableCap.DepthTest);
                GL.DepthMask(true);
                GL.DepthFunc(DepthFunction.Lequal);
                ViewerControl.DrawLayout(renderer, modelScene, layout, new System.Windows.DpiScale(1, 1));

                AssertPixel(ReadPixel(14, 40), 255, 255, 255,
                    "Paper space grid must stay off when the paper viewport grid flag is off.");
                var gridPainted = false;
                for (var y = 20; y <= 60 && !gridPainted; y++)
                for (var x = 25; x <= 95; x++)
                {
                    var pixel = ReadPixel(x, y);
                    if (pixel[0] != 255 || pixel[1] != 255 || pixel[2] != 255)
                    {
                        gridPainted = true;
                        break;
                    }
                }
                Assert.True(gridPainted, "Enabled viewport grid must render inside the viewport.");
            }
            finally
            {
                ViewerControl.DisposeLayoutSet(layouts);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void PaperLayoutClipsTwoViewportsAndKeepsFrozenLayersLocal()
    {
        const int width = 128;
        const int height = 64;
        var document = new CadDocument(ACadVersion.AC1027);
        document.Header.FillMode = true;
        var viewportLayer = new ACadSharp.Tables.Layer("ViewportOnlyFreeze");
        document.Layers.Add(viewportLayer);
        document.Entities.Add(new Solid(new XYZ(-10, -10, 0), new XYZ(10, -10, 0),
            new XYZ(-10, 10, 0), new XYZ(10, 10, 0))
        {
            Layer = viewportLayer,
            Color = new ACadSharp.Color(255, 0, 0)
        });
        document.Entities.Add(new Solid(new XYZ(-45, -17, 0), new XYZ(45, -17, 0),
            new XYZ(-45, -13, 0), new XYZ(45, -13, 0)) { Color = new ACadSharp.Color(0, 255, 0) });
        document.PaperSpace.Entities.Add(new Solid(new XYZ(58, 26, 0), new XYZ(70, 26, 0),
            new XYZ(58, 38, 0), new XYZ(70, 38, 0)) { Color = new ACadSharp.Color(0, 0, 255) });

        var left = CreateViewport(32);
        left.FrozenLayers.Add(viewportLayer);
        document.PaperSpace.Layout.AddViewport(left);
        document.PaperSpace.Layout.AddViewport(CreateViewport(96));

        var path = Path.Combine(Path.GetTempPath(), $"paper-viewports-{Guid.NewGuid():N}.dxf");
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(width, height);
        using var renderer = new RendererContext();
        try
        {
            DxfWriter.Write(path, document);
            var outcome = DXFLoader.Load(path);
            using var modelScene = renderer.UploadScene(Assert.IsType<Scene>(outcome.Scene));
            var layouts = ViewerControl.UploadLayouts(renderer, outcome.Layouts!, modelScene.Data, width, height);
            try
            {
                Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
                var layout = Assert.Single(layouts);
                Assert.Equal(2, layout.Viewports.Count);
                layout.PaperCamera.OrthoScale = 1f;
                layout.PaperCamera.ParentTransform.Translation = new Vector3(64f, 32f, 0f);
                layout.PaperCamera.LocalTransform.Translation = new Vector3(0f, 0f, 1000f);
                var modelLayer = Assert.Single(modelScene.Data.Layers, layer => layer.Name == viewportLayer.Name);
                Assert.False(modelLayer.Frozen);

                GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
                GL.Enable(EnableCap.DepthTest);
                GL.DepthMask(true);
                GL.DepthFunc(DepthFunction.Lequal);
                ViewerControl.DrawLayout(renderer, modelScene, layout, new System.Windows.DpiScale(1, 1));

                AssertPixel(ReadPixel(32, 32), 255, 255, 255,
                    "The left viewport must hide its frozen model layer on the white paper background.");
                AssertPixel(ReadPixel(96, 32), 255, 0, 0, "The same layer must draw in the right viewport.");
                AssertPixel(ReadPixel(32, 17), 0, 255, 0, "The left viewport must still draw unfrozen layers.");
                AssertPixel(ReadPixel(96, 17), 0, 255, 0, "The right viewport must still draw unfrozen layers.");
                AssertPixel(ReadPixel(64, 17), 255, 255, 255, "Viewport drawing must not spill onto the paper.");
                AssertPixel(ReadPixel(64, 32), 0, 0, 255, "Viewport clears must not erase paper-space entities.");
                Assert.False(modelLayer.Frozen);
            }
            finally
            {
                ViewerControl.DisposeLayoutSet(layouts);
            }
        }
        finally
        {
            File.Delete(path);
        }

        static Viewport CreateViewport(double centerX) => new()
        {
            Center = new XYZ(centerX, 32, 0),
            Width = 40,
            Height = 40,
            ViewHeight = 40,
            ViewDirection = XYZ.AxisZ
        };
    }

    [Fact]
    public void DisposingUploadedScenesReleasesTheirGlObjectsAndKeepsTheRendererReusable()
    {
        using var context = new WglOffscreenContext();
        using var renderer = new RendererContext();
        var pipeline = renderer.Pipelines.GetPipeline<GraphicsPipelineContinuous>();
        pipeline.Bind();
        var vao = GL.GetInteger(GetPName.VertexArrayBinding);
        var program = GL.GetInteger(GetPName.CurrentProgram);
        Assert.True(GL.IsVertexArray(vao));
        Assert.True(GL.IsProgram(program));
        GL.BindVertexArray(0);
        GL.UseProgram(0);

        for (var i = 0; i < 5; i++)
        {
            var scene = new Scene();
            scene.Vertices.AddRange([new ViewerVertex(0, 0, 0), new ViewerVertex(1, 0, 0)]);
            scene.Indices.AddRange([0, 1]);
            scene.InstanceAttributes.Add(new InstanceAttribute());
            scene.ImageTextures.Add(new SceneImageTexture(1, 1, [255, 0, 0, 255]));
            var layer = new ViewerLayer("test");
            scene.Layers.Add(layer);
            layer.Drawables.Add(new SceneGeometry { primitiveType = GeometryPrimitive.Lines, vertexCount = 2, indexCount = 2 });
            using var uploaded = renderer.UploadScene(scene);
            var gpu = uploaded.Resources;
            var buffers = new[] { gpu.VertexBuffer, gpu.IndexBuffer, gpu.InstanceBuffer, gpu.GetIndirectCommandHandle(0) };
            var texture = gpu.GetTextureHandle(0);
            Assert.All(buffers, handle => Assert.True(GL.IsBuffer(handle)));
            Assert.True(GL.IsTexture(texture));
            uploaded.Dispose();
            Assert.All(buffers, handle => Assert.False(GL.IsBuffer(handle)));
            Assert.False(GL.IsTexture(texture));
            Assert.Empty(scene.Vertices);
            Assert.True(GL.IsVertexArray(vao));
        }

        renderer.Dispose();
        Assert.False(GL.IsVertexArray(vao));
        Assert.False(GL.IsProgram(program));
        Assert.Equal(ErrorCode.NoError, GL.GetError());
    }

    [Fact]
    public void RepeatedFramesReuseOrderedCommandsAndClippedGeometry()
    {
        const int size = 64;
        const int warmupFrames = 32;
        const int measuredFrames = 64;
        const int frameAllocationBudget = 2 * 1024;
        var document = new CadDocument(ACadVersion.AC1027);
        var toggledLayer = new ACadSharp.Tables.Layer("ToggleOrders");
        document.Layers.Add(toggledLayer);
        for (var row = 0; row < 64; row++)
        {
            var height = -8 + row * 0.25;
            document.Entities.Add(new Line(new XYZ(-8, height, 0), new XYZ(-1, height, 0)));
            document.Entities.Add(new Line(new XYZ(1, height, 0), new XYZ(8, height, 0)) { Layer = toggledLayer });
        }

        var dash = new DxfTestLineType("STEADY_DASH", [new(2), new(-2)]);
        document.LineTypes.Add(dash);
        document.Entities.Add(new XLine(new XYZ(0, 9, 0), XYZ.AxisX) { LineType = dash });

        var path = Path.Combine(Path.GetTempPath(), $"steady-frames-{Guid.NewGuid():N}.dxf");
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(size, size);
        using var renderer = new RendererContext();
        var camera = new Camera { Width = size, Height = size, IsOrtho = true, OrthoScale = 0.5f };
        camera.LocalTransform.Translation = new Vector3(0f, 0f, 100f);
        var descriptor = VisualStyleCatalog.Get(VisualStyle.TwoDWireframe);
        try
        {
            DxfWriter.Write(path, document);
            var outcome = DXFLoader.Load(path);
            using var renderScene = renderer.UploadScene(Assert.IsType<Scene>(outcome.Scene));
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.True(renderScene.Data.HasInfiniteLines);
            var resources = renderScene.Resources;
            var cold = ReadCounts();

            GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
            GL.Enable(EnableCap.DepthTest);
            GL.DepthMask(true);
            for (var frame = 0; frame < warmupFrames; frame++)
                DrawFrame();

            var warm = ReadCounts();
            Assert.True(renderScene.LastOrderedCommandCount >= 128);
            Assert.True(warm.Rebuilds > cold.Rebuilds && warm.ClipPasses > cold.ClipPasses);
            Assert.True(warm.CommandUploads > cold.CommandUploads && warm.VertexUploads > cold.VertexUploads);

            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var frame = 0; frame < measuredFrames; frame++)
                DrawFrame();
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.Equal(warm, ReadCounts());
            Assert.True(allocated <= frameAllocationBudget * measuredFrames,
                $"Warm frames allocated {allocated / (double)measuredFrames:F1} bytes/frame; budget is {frameAllocationBudget}.");

            camera.LocalTransform.Translation = new Vector3(4f, 0f, 100f);
            DrawFrame();
            var panned = ReadCounts();
            Assert.Equal(warm.Rebuilds + 1, panned.Rebuilds);
            Assert.Equal(warm.ClipPasses + 1, panned.ClipPasses);
            Assert.True(panned.CommandUploads > warm.CommandUploads && panned.VertexUploads > warm.VertexUploads);
            DrawFrame();
            Assert.Equal(panned, ReadCounts());

            var commandsBeforeHide = renderScene.LastOrderedCommandCount;
            Assert.Single(renderScene.Data.Layers, layer => layer.Name == toggledLayer.Name).Enable = false;
            DrawFrame();
            var hidden = ReadCounts();
            Assert.Equal(panned.Rebuilds + 1, hidden.Rebuilds);
            Assert.True(hidden.CommandUploads > panned.CommandUploads);
            Assert.InRange(renderScene.LastOrderedCommandCount, 1, commandsBeforeHide - 1);
            Assert.Equal(panned.ClipPasses, hidden.ClipPasses);
            Assert.Equal(panned.VertexUploads, hidden.VertexUploads);
            DrawFrame();
            Assert.Equal(hidden, ReadCounts());

            void DrawFrame() => FrameRenderer.Render(renderer, camera, renderScene, descriptor,
                showGrid: false, ViewportBackground.DefaultColor);

            (int Rebuilds, int ClipPasses, int CommandUploads, int VertexUploads) ReadCounts() =>
                (renderScene.Data.SpatialIndex!.OrderedCommandRebuildCount, renderScene.Data.InfiniteLineClipPassCount,
                    resources.DrawCommandUploadCount, resources.VertexUploadCount);
        }
        finally
        {
            camera.GPUBuffer?.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void OffscreenRendererAppliesWipeoutInEntityOrderAndKeeps3DOcclusion()
    {
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(64, 64);
        var scene = new Scene();
        var layer = new ViewerLayer("0");
        scene.Layers.Add(layer);
        AddQuad(scene, layer, "wall", -3f, -3f, 3f, 3f, 0f, 0xFF00C800u, true, new EntityDrawOrderKey(0));
        AddQuad(scene, layer, "3d behind", 0.5f, 0.5f, 1.3f, 1.3f, -1f, 0xFFC800C8u, false, null);
        AddQuad(scene, layer, "3d foreground", -1.25f, 0.75f, -0.75f, 1.25f, 1f, 0xFFC80000u, false, null);
        AddQuad(scene, layer, "wipeout", -1.5f, -1.5f, 1.5f, 1.5f, 0f, 0xFFFFFFFFu, true, new EntityDrawOrderKey(1), GeometryRenderRole.Wipeout);
        AddLine(scene, layer, "door frame", -1.25f, 0.0625f, 1.25f, 0.0625f, 0f, 0xFF0000FFu, new EntityDrawOrderKey(2));

        using var renderer = new RendererContext();
        using var renderScene = renderer.UploadScene(scene);
        var camera = new Camera
        {
            Width = 64,
            Height = 64,
            IsOrtho = true,
            OrthoScale = 0.125f,
        };
        camera.LocalTransform.Translation = new Vector3(0f, 0f, 10f);

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
        GL.Viewport(0, 0, 64, 64);
        GL.Disable(EnableCap.Blend);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(true);
        GL.DepthFunc(DepthFunction.Lequal);

        try
        {
            FrameRenderer.Render(
                renderer,
                camera,
                renderScene,
                OpaqueStyle,
                showGrid: false,
                System.Windows.Media.Color.FromRgb(33, 40, 48));

            AssertPixel(ReadPixel(32, 40), 33, 40, 48, "A planar wall before the WIPEOUT must be masked.");
            AssertPixel(ReadPixel(38, 38), 33, 40, 48, "A 3D surface behind the WIPEOUT must be masked.");
            AssertPixel(ReadPixel(32, 32), 255, 0, 0, "A later door-frame line must paint over the WIPEOUT.");
            AssertPixel(ReadPixel(24, 40), 0, 0, 200, "A foreground 3D surface must occlude the WIPEOUT.");
            AssertPixel(ReadPixel(48, 48), 0, 200, 0, "The wall outside the WIPEOUT must remain visible.");
        }
        finally
        {
            camera.GPUBuffer?.Dispose();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }
    }

    [SkippableTheory]
    [InlineData("BDA", 176, 186, 216, 55, 9, 9, 55, false)]
    [InlineData("BD9", 76, 95, 153, 20, 45, 55, 10, true)]
    public void AutoCadHatchGradientTextureChangesTheRenderedPixelAcrossItsRadius(
        string handle,
        byte centerR,
        byte centerG,
        byte centerB,
        int centerX,
        int centerY,
        int offCenterX,
        int offCenterY,
        bool inverted)
    {
        TestAssets.SkipUnlessSampleAvailable();
        const int size = 64;
        const byte backgroundR = 33;
        const byte backgroundG = 40;
        const byte backgroundB = 48;
        var fixture = TestAssets.SampleDxfPath ?? string.Empty;
        var hatch = Assert.Single(DxfReader.Read(fixture).Entities.OfType<DxfHatch>(),
            item => item.Handle.ToString("X") == handle);
        var drawing = Path.Combine(Path.GetTempPath(), $"hatch-gradient-{Guid.NewGuid():N}.dxf");
        var document = new CadDocument(ACadVersion.AC1032);
        document.Entities.Add((DxfHatch)hatch.Clone());
        DxfWriter.Write(drawing, document);
        var outcome = DXFLoader.Load(drawing);
        var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.Empty(outcome.Result.Issues);
        using var gl = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(size, size);
        using var renderer = new RendererContext();
        using var renderScene = renderer.UploadScene(scene);
        var camera = new Camera
        {
            Width = size,
            Height = size,
            IsOrtho = true,
            OrthoScale = 2,
        };
        camera.LocalTransform.Translation = new Vector3(handle == "BDA" ? 200 : 50, -400, 10);

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
        GL.Viewport(0, 0, size, size);
        GL.Disable(EnableCap.Blend);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(true);
        GL.DepthFunc(DepthFunction.Lequal);

        try
        {
            var gradientMesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.RenderState.TextureIndex >= 0 &&
                        mesh.primitiveType == GeometryPrimitive.Triangles);
            FrameRenderer.Render(
                renderer,
                camera,
                renderScene,
                VisualStyleCatalog.Get(VisualStyle.Wireframe),
                showGrid: false,
                System.Windows.Media.Color.FromRgb(backgroundR, backgroundG, backgroundB));

            var center = ReadPixel(centerX, centerY);
            var offCenter = ReadPixel(offCenterX, offCenterY);
            AssertColorNear(center, centerR, centerG, centerB, 8);
            var fadesTowardStop = inverted
                ? offCenter[0] > center[0] + 30 && offCenter[1] > center[1] + 30 && center[2] > offCenter[2] + 20
                : center[0] > offCenter[0] + 30 && center[1] > offCenter[1] + 30 && center[2] > offCenter[2] + 20;
            Assert.True(
                fadesTowardStop,
                $"The focal pole and far side must trend toward opposite HATCH color stops; pole=({center[0]}, {center[1]}, {center[2]}), far=({offCenter[0]}, {offCenter[1]}, {offCenter[2]}).");
            var mid = ReadPixel(32, 32);
            if (handle == "BD9")
            {
                var topLeft = ReadPixel(9, 55);
                Assert.True(topLeft[0] > center[0] + 30,
                    $"BD9 top-left corner must fade away from the shifted (0.25, 0.75) center; center=({center[0]},{center[1]},{center[2]}), topLeft=({topLeft[0]},{topLeft[1]},{topLeft[2]}).");
                Assert.InRange(mid[0], (byte)130, (byte)205);
            }
            else
            {
                var topRight = ReadPixel(55, 55);
                var bottomLeft = ReadPixel(9, 9);
                Assert.True(mid[0] > topRight[0] + 5 && mid[0] > bottomLeft[0] + 5,
                    $"BDA hemispherical center must bulge brighter than the side corners; mid=({mid[0]},{mid[1]},{mid[2]}), topRight=({topRight[0]},{topRight[1]},{topRight[2]}), bottomLeft=({bottomLeft[0]},{bottomLeft[1]},{bottomLeft[2]}).");
            }
            Assert.Equal(0xFFFFFFFFu, scene.InstanceAttributes[(int)gradientMesh.firstInstance].Color);
        }
        finally
        {
            camera.GPUBuffer?.Dispose();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
            File.Delete(drawing);
        }
    }

    [Theory]
    [InlineData(320, 240, 1f)]
    [InlineData(480, 360, 1.5f)]
    public void NavigationCompassStaysInTheViewportCornerAcrossStylesAndZoom(
        int width,
        int height,
        float dpiScale)
    {
        var background = System.Windows.Media.Color.FromRgb(33, 40, 48);
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(width, height);
        using var renderer = new RendererContext();

        using var emptyScene = renderer.UploadScene(new Scene());
        var compassData = new Scene();
        Scene.BuildCompass(compassData);
        using var compassScene = renderer.UploadScene(compassData);
        Assert.True(NavigationCompassLayout.TryCreate(width, height, dpiScale, dpiScale, out var widgetBounds));

        var camera = new Camera
        {
            Width = width,
            Height = height,
            IsOrtho = true,
            OrthoScale = 0.5f,
        };
        camera.LocalTransform.Translation = new Vector3(0f, 0f, 300f);
        camera.ParentTransform.Translation = new Vector3(250f, -120f, 0f);
        var compassCamera = new Camera();

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
        GL.Viewport(0, 0, width, height);
        GL.Disable(EnableCap.Blend);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(true);
        GL.DepthFunc(DepthFunction.Lequal);

        try
        {
            var rotations = new[]
            {
                OpenTkQuaternion.Identity,
                OpenTkQuaternion.FromAxisAngle(Vector3.UnitY, 0.45f) *
                OpenTkQuaternion.FromAxisAngle(Vector3.UnitX, 0.3f),
            };
            foreach (var style in Enum.GetValues<VisualStyle>())
            foreach (var rotation in rotations)
            {
                camera.ParentTransform.Rotation = rotation;
                byte[]? referenceWidgetPixels = null;
                foreach (var zoom in new[] { 0.5f, 4f })
                {
                    camera.OrthoScale = zoom;
                    FrameRenderer.Render(
                        renderer,
                        camera,
                        emptyScene,
                        VisualStyleCatalog.Get(style),
                        showGrid: false,
                        background,
                        compassScene: compassScene,
                        compassCamera: compassCamera,
                        dpiScaleX: dpiScale,
                        dpiScaleY: dpiScale);

                    AssertPixel(ReadPixel(width / 2, height / 2), background.R, background.G, background.B,
                        $"The compass must not be drawn at the world origin in {style}.");
                    Assert.Equal(rotation, compassCamera.ParentTransform.Rotation);
                    AssertPixelRegionHasPaintedPixels(
                        xStart: widgetBounds.X + 2,
                        xEnd: widgetBounds.X + widgetBounds.Width - 3,
                        yStart: widgetBounds.Bottom(height) + 2,
                        yEnd: widgetBounds.Bottom(height) + widgetBounds.Height - 3,
                        background,
                        $"The compass must stay in the top-right widget region in {style} at zoom {zoom} and rotation {rotation}.");

                    var widgetPixels = new byte[widgetBounds.Width * widgetBounds.Height * 4];
                    GL.ReadPixels(
                        widgetBounds.X,
                        widgetBounds.Bottom(height),
                        widgetBounds.Width,
                        widgetBounds.Height,
                        PixelFormat.Rgba,
                        PixelType.UnsignedByte,
                        widgetPixels);
                    AssertCompassAxisColorVisible(widgetPixels, 0,
                        $"The red positive X axis must remain visible in {style} at zoom {zoom} and rotation {rotation}.");
                    AssertCompassAxisColorVisible(widgetPixels, 1,
                        $"The green positive Y axis must remain visible in {style} at zoom {zoom} and rotation {rotation}.");
                    AssertCompassAxisColorVisible(widgetPixels, 2,
                        $"The blue positive Z axis must remain visible in {style} at zoom {zoom} and rotation {rotation}.");
                    if (rotation == OpenTkQuaternion.Identity)
                    {
                        AssertCompassLabelVisible(widgetPixels, widgetBounds.Width, widgetBounds.Height,
                            xStart: (int)(82 * dpiScale), xEnd: (int)(94 * dpiScale),
                            yStart: (int)(42 * dpiScale), yEnd: (int)(54 * dpiScale), 0,
                            "The X label must be screen-facing beyond the projected X arrow tip.");
                        AssertCompassLabelVisible(widgetPixels, widgetBounds.Width, widgetBounds.Height,
                            xStart: (int)(42 * dpiScale), xEnd: (int)(54 * dpiScale),
                            yStart: (int)(80 * dpiScale), yEnd: (int)(94 * dpiScale), 1,
                            "The Y label must be screen-facing beyond the projected Y arrow tip.");
                        AssertCompassLabelVisible(widgetPixels, widgetBounds.Width, widgetBounds.Height,
                            xStart: (int)(30 * dpiScale), xEnd: (int)(43 * dpiScale),
                            yStart: (int)(42 * dpiScale), yEnd: (int)(54 * dpiScale), 2,
                            "The Z label must remain readable when its positive axis points toward the camera.");
                    }
                    if (referenceWidgetPixels is null)
                        referenceWidgetPixels = widgetPixels;
                    else
                        Assert.Equal(referenceWidgetPixels, widgetPixels);
                }
            }
        }
        finally
        {
            camera.GPUBuffer?.Dispose();
            compassCamera.GPUBuffer?.Dispose();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }

        void AssertPixelRegionHasPaintedPixels(
            int xStart,
            int xEnd,
            int yStart,
            int yEnd,
            System.Windows.Media.Color expectedBackground,
            string message)
        {
            for (var y = yStart; y <= yEnd; y++)
            for (var x = xStart; x <= xEnd; x++)
            {
                var pixel = ReadPixel(x, y);
                if (pixel[0] != expectedBackground.R ||
                    pixel[1] != expectedBackground.G ||
                    pixel[2] != expectedBackground.B)
                {
                    return;
                }
            }

            Assert.Fail(message);
        }

        void AssertCompassAxisColorVisible(byte[] pixels, int channel, string message)
        {
            for (var index = 0; index < pixels.Length; index += 4)
            {
                var red = pixels[index];
                var green = pixels[index + 1];
                var blue = pixels[index + 2];
                if (channel switch
                    {
                        0 => red > 160 && green < 80 && blue < 80,
                        1 => green > 160 && red < 80 && blue < 80,
                        _ => blue > 160 && red < 80 && green < 80,
                    })
                {
                    return;
                }
            }

            Assert.Fail(message);
        }

        void AssertCompassLabelVisible(
            byte[] pixels,
            int viewportWidth,
            int viewportHeight,
            int xStart,
            int xEnd,
            int yStart,
            int yEnd,
            int channel,
            string message)
        {
            for (var y = yStart; y <= yEnd; y++)
            for (var x = xStart; x <= xEnd; x++)
            {
                var index = (y * viewportWidth + x) * 4;
                var red = pixels[index];
                var green = pixels[index + 1];
                var blue = pixels[index + 2];
                if (channel switch
                    {
                        0 => red > 160 && green < 80 && blue < 80,
                        1 => green > 160 && red < 80 && blue < 80,
                        _ => blue > 160 && red < 80 && green < 80,
                    })
                {
                    return;
                }
            }

            Assert.Fail(message);
        }
    }

    [SkippableFact]
    public void TextDxfRendersPlanarShxTextWithoutWipeouts()
    {
        TestAssets.SkipUnlessAvailable();
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(64, 64);
        var fixture = Path.Combine(TestAssets.ExamplesDxfDirectory!, "text.dxf");
        var outcome = DXFLoader.Load(fixture);
        var scene = Assert.IsType<Scene>(outcome.Scene);

        try
        {
            Assert.False(scene.HasWipeouts);
            Assert.True(scene.TryGetSceneEntityId("39E", out var textEntityId));
            Assert.True(scene.TryGetSceneEntity(textEntityId, out var textEntity));

            var textRanges = scene.Layers.SelectMany(layer => layer.Drawables)
                .SelectMany(mesh => mesh.EntityRanges
                    .Where(range => range.Entity.Id == textEntityId)
                    .Select(range => (Mesh: mesh, Range: range)))
                .ToArray();
            Assert.NotEmpty(textRanges);
            Assert.All(textRanges, item => Assert.True(item.Range.IsPlanar2D));

            var segment = textRanges
                .Where(item => item.Mesh.primitiveType == GeometryPrimitive.Lines)
                .SelectMany(item => Enumerable.Range(0, checked((int)item.Range.VertexCount) / 2)
                    .Select(index =>
                    {
                        var first = scene.Vertices[item.Mesh.vertexOffset + (int)item.Range.FirstVertex + index * 2].Position;
                        var second = scene.Vertices[item.Mesh.vertexOffset + (int)item.Range.FirstVertex + index * 2 + 1].Position;
                        return (Start: first, End: second);
                    }))
                .Where(candidate => (candidate.Start - candidate.End).LengthSquared > 1e-6f)
                .MaxBy(candidate => (candidate.Start - candidate.End).LengthSquared);
            Assert.NotEqual(default, segment);

            foreach (var entity in scene.Entities)
                scene.SetEntityVisibility(entity.Id, entity.Id == textEntityId);

            using var renderer = new RendererContext();
            using var renderScene = renderer.UploadScene(scene);
            var camera = new Camera
            {
                Width = 64,
                Height = 64,
                IsOrtho = true,
                OrthoScale = MathF.Sqrt((segment.Start - segment.End).LengthSquared) / 24f,
            };
            var midpoint = (segment.Start + segment.End) * 0.5f;
            camera.LocalTransform.Translation = new Vector3(midpoint.X, midpoint.Y, midpoint.Z + 10f);

            GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
            GL.Viewport(0, 0, 64, 64);
            GL.Disable(EnableCap.Blend);
            GL.Enable(EnableCap.DepthTest);
            GL.DepthMask(true);
            GL.DepthFunc(DepthFunction.Lequal);

            try
            {
                var background = System.Windows.Media.Color.FromRgb(33, 40, 48);
                FrameRenderer.Render(renderer, camera, renderScene, OpaqueStyle, showGrid: false, background);
                var pixel = ReadPixel(32, 32);
                Assert.False(
                    pixel[0] == background.R && pixel[1] == background.G && pixel[2] == background.B,
                    $"Planar SHX text should be drawn without a WIPEOUT; center pixel stayed at background ({pixel[0]}, {pixel[1]}, {pixel[2]}).");
            }
            finally
            {
                camera.GPUBuffer?.Dispose();
                GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
            }
        }
        finally
        {
            scene.Dispose();
        }
    }

    [SkippableFact]
    public void DrawingLineweightDisplaySettingControlsWideLineRendering()
    {
        TestAssets.SkipUnlessAvailable();
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(64, 64);
        using var renderer = new RendererContext();
        var scene = new Scene { DisplayLineWeight = false };
        var layer = new ViewerLayer("0");
        scene.Layers.Add(layer);
        AddLine(scene, layer, "lineweight-toggle", -16, 0, 16, 0, 0, 0xFFFFFFFF, new EntityDrawOrderKey(0), lineWidth: 8f);
        scene.BuildSpatialIndex();
        var renderScene = renderer.UploadScene(scene);
        var camera = new Camera
        {
            Width = 64,
            Height = 64,
            IsOrtho = true,
            OrthoScale = 1f,
        };
        camera.LocalTransform.Translation = new Vector3(0, 0, 10);

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
        GL.Viewport(0, 0, 64, 64);
        GL.Disable(EnableCap.Blend);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(true);
        GL.DepthFunc(DepthFunction.Lequal);

        try
        {
            var background = System.Windows.Media.Color.FromRgb(0, 0, 0);
            var descriptor = VisualStyleCatalog.Get(VisualStyle.TwoDWireframe);
            FrameRenderer.Render(renderer, camera, renderScene, descriptor, showGrid: false, background);
            var hairlinePixelCount = CountWhitePixelsVertically(32);

            scene.DisplayLineWeight = true;
            FrameRenderer.Render(renderer, camera, renderScene, descriptor, showGrid: false, background);
            var weightedPixelCount = CountWhitePixelsVertically(32);

            Assert.InRange(hairlinePixelCount, 1, 2);
            Assert.InRange(weightedPixelCount, 6, 10);
        }
        finally
        {
            camera.GPUBuffer?.Dispose();
            renderScene.Dispose();
            scene.Dispose();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }

        int CountWhitePixelsVertically(int x)
        {
            var count = 0;
            for (var y = 24; y <= 40; y++)
            {
                var pixel = ReadPixel(x, y);
                if (pixel[0] > 200 && pixel[1] > 200 && pixel[2] > 200)
                    count++;
            }
            return count;
        }
    }

    [SkippableTheory]
    [InlineData(VisualStyle.TwoDWireframe, 0f, 0.125f, 40)]
    [InlineData(VisualStyle.Wireframe, 0f, 0.125f, 40)]
    [InlineData(VisualStyle.TwoDWireframe, 0f, 0.25f, 40)]
    [InlineData(VisualStyle.TwoDWireframe, -5f, 0.25f, 40)]
    [InlineData(VisualStyle.TwoDWireframe, 5f, 0.125f, 40)]
    [InlineData(VisualStyle.TwoDWireframe, 5f, 0.25f, 20)]
    public void SamplePointMarkersKeepCadFrameProportionsAndSize(
        VisualStyle style, float size, float scale, int expectedHeight)
    {
        TestAssets.SkipUnlessSampleAvailable();
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(400, 800);
        var outcome = DXFLoader.Load(TestAssets.SampleDxfPath ?? string.Empty);
        var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.Equal(66, scene.PointDisplayMode);
        Assert.Equal(0f, scene.PointDisplaySize);
        foreach (var layer in scene.Layers)
            layer.Drawables.RemoveAll(geometry => geometry.RenderState.PointMarkerStyle != PointMarkerStyle.AutoCad);
        var point = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables));
        var location = scene.Vertices[point.vertexOffset].Position;
        Assert.Equal(new Vec3(350f, -50f, 0f), location);
        scene.PointDisplaySize = size;
        scene.UpdateAABB();

        using var renderer = new RendererContext();
        using var renderScene = renderer.UploadScene(scene);
        var camera = new Camera { Width = 400, Height = 800, IsOrtho = true, OrthoScale = scale };
        camera.LocalTransform.Translation = OpenTkAdapter.ToOpenTk(location + new Vec3(0f, 0f, 10f));
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
        GL.Disable(EnableCap.Blend);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(true);
        GL.DepthFunc(DepthFunction.Lequal);

        try
        {
            foreach (var mode in Enum.GetValues<PointShape>().Select(value => (int)value))
            {
                scene.PointDisplayMode = mode;
                FrameRenderer.Render(renderer, camera, renderScene, VisualStyleCatalog.Get(style),
                    showGrid: false, System.Windows.Media.Color.FromRgb(0, 0, 0));

                var baseMode = mode & 31;
                var hasFrame = (mode & 96) != 0;
                var expectedCenter = baseMode != 1;
                AssertMarkerAt(0, 0, expectedCenter, $"Unexpected center marker for PDMODE {mode}.");

                if (baseMode == 2)
                    AssertMarkerAt(expectedHeight * 3 / 8, 0, true, $"PDMODE {mode} must draw a horizontal cross arm.");
                else if (baseMode == 3)
                {
                    var diagonalOffset = (int)Math.Round(expectedHeight / (2 * Math.Sqrt(2)));
                    AssertMarkerAt(diagonalOffset, diagonalOffset, true, $"PDMODE {mode} must draw a diagonal cross arm.");
                    AssertMarkerAt(expectedHeight / 2 - 1, expectedHeight / 2 - 1, false, $"PDMODE {mode} diagonal length must be 2r.");
                }
                else if (baseMode == 4)
                    AssertMarkerAt(0, expectedHeight * 3 / 8, true, $"PDMODE {mode} must draw a tick arm.");

                if (hasFrame)
                {
                    AssertMarkerAt(expectedHeight / 4, 0, true, $"PDMODE {mode} must draw its frame.");
                    if (baseMode == 0)
                        AssertMarkerAt(expectedHeight * 3 / 8, 0, false, $"PDMODE {mode} frame must not use the base-marker span.");
                }
            }
        }
        finally
        {
            camera.GPUBuffer?.Dispose();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }

        static void AssertMarkerAt(int offsetX, int offsetY, bool expected, string message)
        {
            // A one-pixel stroke may fall on either side of an integer screen coordinate.
            var painted = false;
            for (var y = 399 + offsetY; y <= 400 + offsetY; y++)
                for (var x = 199 + offsetX; x <= 200 + offsetX; x++)
                {
                    var pixel = ReadPixel(x, y);
                    painted |= pixel[0] > 10 || pixel[1] > 10 || pixel[2] > 10;
                }
            Assert.True(painted == expected, $"{message} Offset ({offsetX}, {offsetY}), expected painted={expected}, got {painted}.");
        }
    }

    [Theory]
    [InlineData(VisualStyle.TwoDWireframe, 0)]
    [InlineData(VisualStyle.TwoDWireframe, 1)]
    [InlineData(VisualStyle.Wireframe, 34)]
    [InlineData(VisualStyle.Hidden, 34)]
    [InlineData(VisualStyle.ShadedWithEdges, 34)]
    [InlineData(VisualStyle.Grayscale, 34)]
    [InlineData(VisualStyle.XRay, 34)]
    [InlineData(VisualStyle.Shaded, 1)]
    public void ThreeDFaceBoundaryPointsRenderAcrossStylesAndReuseWarmFrameBuffers(VisualStyle style, int pointMode)
    {
        const int size = 1024;
        const int measuredFrames = 64;
        // The whole fixture uses up to 12.2 KB/frame in Hidden mode on the test machine.
        const int frameAllocationBudget = 16 * 1024;
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(size, size);
        using var renderer = new RendererContext();
        var outcome = DXFLoader.Load(Path.Combine(TestAssets.ExamplesDxfDirectory!, "3dface.dxf"));
        var scene = Assert.IsType<Scene>(outcome.Scene);
        using var renderScene = renderer.UploadScene(scene);
        if (pointMode != 0)
        {
            scene.PointDisplayMode = pointMode;
            scene.PointDisplaySize = 1000;
        }
        var camera = new Camera { Width = size, Height = size, IsOrtho = true, OrthoScale = 5f };
        camera.LocalTransform.Translation = new Vector3(2800, 2200, 1000);
        var descriptor = VisualStyleCatalog.Get(style);
        // Original WCS endpoints from the four degenerate faces in the fixture.
        Vec3[][] endpoints =
        [
            [new(1929.8467f, 2094.3804f, 0), new(1929.8467f, 1719.4369f, 0)],
            [new(4357.1870f, 1806.5616f, 0), new(4013.3215f, 1806.5616f, 0)],
            [new(1441.8831f, 923.0645f, 0), new(1441.8831f, 595.7421f, 0)],
            [new(3478.6726f, 788.5933f, 0), new(3805.9951f, 788.5933f, 0)]
        ];

        try
        {
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
            GL.Enable(EnableCap.DepthTest);
            GL.DepthMask(true);
            GL.Disable(EnableCap.Blend);
            GL.PointSize(1f);
            for (var frame = 0; frame < 32; frame++)
                DrawFrame();

            AssertBoundaryPixels(true);
            var warmCounts = ReadCounts();
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var frame = 0; frame < measuredFrames; frame++)
                DrawFrame();
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(allocated <= measuredFrames * frameAllocationBudget,
                $"{style} allocated {allocated / (double)measuredFrames:F1} bytes/frame.");
            Assert.Equal(warmCounts, ReadCounts());

            camera.LocalTransform.Translation += new Vector3(20, -10, 0);
            camera.OrthoScale = 5.5f;
            DrawFrame();
            AssertBoundaryPixels(true);
            scene.GetLayer("0")!.Enable = false;
            DrawFrame();
            AssertBoundaryPixels(false);
            scene.GetLayer("0")!.Enable = true;
            DrawFrame();
            AssertBoundaryPixels(true);
            Assert.Equal(ErrorCode.NoError, GL.GetError());
        }
        finally
        {
            camera.GPUBuffer?.Dispose();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }

        void DrawFrame() => FrameRenderer.Render(renderer, camera, renderScene, descriptor,
            showGrid: false, System.Windows.Media.Color.FromRgb(0, 0, 0));

        (int Rebuilds, int CommandUploads, int VertexUploads) ReadCounts() =>
            (scene.SpatialIndex!.OrderedCommandRebuildCount,
                renderScene.Resources.DrawCommandUploadCount, renderScene.Resources.VertexUploadCount);

        void AssertBoundaryPixels(bool visible)
        {
            // AutoCAD 2026, 3dface.dxf: the four collapsed sides connect their
            // endpoints in outline styles. Probe perpendicular to the segment for extra ink.
            var connected = style is VisualStyle.Hidden or VisualStyle.ShadedWithEdges or VisualStyle.Grayscale;
            var showEndpoints = connected || style == VisualStyle.TwoDWireframe;
            foreach (var pair in endpoints)
            {
                var offLine = pair[0].X == pair[1].X ? new Vec3(40, 0, 0) : new Vec3(0, 40, 0);
                foreach (var point in pair)
                {
                    AssertPainted(point, visible && showEndpoints);
                    AssertPainted(point + offLine, false);
                }
                AssertPainted((pair[0] + pair[1]) * 0.5f, visible && connected);
            }
        }

        void AssertPainted(Vec3 point, bool expected)
        {
            var x = (int)MathF.Floor(size * 0.5f + (point.X - camera.LocalTransform.Translation.X) / camera.OrthoScale);
            var y = (int)MathF.Floor(size * 0.5f + (point.Y - camera.LocalTransform.Translation.Y) / camera.OrthoScale);
            var painted = false;
            for (var row = y - 1; row <= y + 1; row++)
                for (var column = x - 1; column <= x + 1; column++)
                {
                    var pixel = ReadPixel(column, row);
                    painted |= pixel[0] > 10 || pixel[1] > 10 || pixel[2] > 10;
                }
            Assert.True(painted == expected,
                $"{style}, PDMODE {pointMode}, WCS {point}, pixel ({x}, {y}), expected painted={expected}.");
        }
    }

    [SkippableFact]
    public void ModelSpaceByBlockCirclesRenderWithAutoCadDefaultColorWhileByLayerColorsStayInherited()
    {
        TestAssets.SkipUnlessAvailable();
        const int width = 1864;
        const int height = 853;
        const double viewCenterX = 107.501362671024;
        const double viewCenterY = 94.3906012718911;
        const double viewHeight = 79.04218979541;
        var scale = (float)(viewHeight / height);
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "colors.dxf");
        var source = DxfReader.Read(path)!;
        var entities = source.Entities.OfType<Circle>()
            .Where(circle => circle.Handle.ToString("X") is "28F" or "347" or "219" or "343")
            .ToDictionary(circle => circle.Handle.ToString("X"));
        Assert.Equal(4, entities.Count);

        using var gl = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(width, height);
        using var renderer = new RendererContext();
        var outcome = DXFLoader.Load(path);
        var scene = Assert.IsType<Scene>(outcome.Scene);
        using var renderScene = renderer.UploadScene(scene);
        var camera = new Camera
        {
            Width = width,
            Height = height,
            IsOrtho = true,
            OrthoScale = scale
        };
        camera.LocalTransform.Translation = new Vector3((float)viewCenterX, (float)viewCenterY, 1000f);

        try
        {
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
            GL.Viewport(0, 0, width, height);
            GL.Enable(EnableCap.DepthTest);
            GL.DepthFunc(DepthFunction.Lequal);
            GL.DepthMask(true);
            GL.Enable(EnableCap.Blend);
            GL.BlendFuncSeparate(
                BlendingFactorSrc.SrcAlpha,
                BlendingFactorDest.OneMinusSrcAlpha,
                BlendingFactorSrc.One,
                BlendingFactorDest.OneMinusSrcAlpha);

            FrameRenderer.Render(
                renderer,
                camera,
                renderScene,
                VisualStyleCatalog.Get(VisualStyle.TwoDWireframe),
                showGrid: false,
                ViewportBackground.DefaultColor);

            AssertCircleColor("28F", IsDefaultWhite, "BYBLOCK on the BLUE layer must use default ACI 7.");
            AssertCircleColor("347", IsDefaultWhite, "BYBLOCK on the RED layer must use default ACI 7.");
            AssertCircleColor("219", IsBlue, "BYLAYER on the BLUE layer must remain blue.");
            AssertCircleColor("343", IsRed, "BYLAYER on the RED layer must remain red.");
            Assert.Equal(ErrorCode.NoError, GL.GetError());
        }
        finally
        {
            camera.GPUBuffer?.Dispose();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
            outcome.Scene?.Dispose();
        }

        void AssertCircleColor(string handle, Func<byte[], bool> matches, string message)
        {
            var entity = entities[handle];
            var centerX = width * 0.5f + ((float)entity.Center.X - (float)viewCenterX) / scale;
            var centerY = height * 0.5f + ((float)entity.Center.Y - (float)viewCenterY) / scale;
            var sampleX = (int)MathF.Round(centerX + (float)entity.Radius / scale);
            var sampleY = (int)MathF.Round(centerY);
            var pixels = new List<byte[]>();
            for (var y = sampleY - 3; y <= sampleY + 3; y++)
                for (var x = sampleX - 3; x <= sampleX + 3; x++)
                    pixels.Add(ReadPixel(x, y));

            Assert.True(pixels.Any(matches), $"{message} No nearby viewport pixel matched.");
            Assert.True(matches(pixels.MaxBy(pixel => pixel.Sum(value => (int)value))!), message);
        }

        static bool IsDefaultWhite(byte[] pixel) => pixel[0] > 220 && pixel[1] > 220 && pixel[2] > 220;
        static bool IsBlue(byte[] pixel) => pixel[2] > pixel[0] + 100 && pixel[2] > pixel[1] + 80;
        static bool IsRed(byte[] pixel) => pixel[0] > pixel[1] + 100 && pixel[0] > pixel[2] + 100;
    }

    [SkippableFact]
    public void UncommonPoint4AARendersCircleAndDiagonalCross()
    {
        TestAssets.SkipUnlessAvailable();
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(400, 800);
        var outcome = DXFLoader.Load(Path.Combine(TestAssets.ExamplesDxfDirectory!, "uncommon.dxf"));
        var scene = Assert.IsType<Scene>(outcome.Scene);

        try
        {
            Assert.Equal(35, scene.PointDisplayMode);
            Assert.Equal(0.8f, scene.PointDisplaySize);
            var pointGeometry = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables), geometry =>
                geometry.primitiveType == GeometryPrimitive.Points &&
                geometry.RenderState.PointMarkerStyle == PointMarkerStyle.AutoCad &&
                geometry.EntityRanges.Any(range => range.Entity.Handle == "4AA"));
            foreach (var layer in scene.Layers)
                layer.Drawables.RemoveAll(geometry => !ReferenceEquals(geometry, pointGeometry));
            scene.PointDisplaySize = 0.8f;
            var location = scene.Vertices[pointGeometry.vertexOffset].Position;
            scene.UpdateAABB();

            using var renderer = new RendererContext();
            using var renderScene = renderer.UploadScene(scene);
            var camera = new Camera { Width = 400, Height = 800, IsOrtho = true, OrthoScale = 0.02f };
            camera.LocalTransform.Translation = OpenTkAdapter.ToOpenTk(location + new Vec3(0f, 0f, 10f));
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
            GL.Disable(EnableCap.Blend);
            GL.Enable(EnableCap.DepthTest);
            GL.DepthMask(true);
            GL.DepthFunc(DepthFunction.Lequal);

            try
            {
                FrameRenderer.Render(renderer, camera, renderScene, VisualStyleCatalog.Get(VisualStyle.TwoDWireframe),
                    showGrid: false, System.Windows.Media.Color.FromRgb(0, 0, 0));

                AssertPixelNear(10, 0, true, "PDMODE 35 must render the circle frame.");
                AssertPixelNear(14, 14, true, "PDMODE 35 must render the diagonal cross.");
                AssertPixelNear(15, 0, false, "PDMODE 35 must not turn the circle frame into a square.");
            }
            finally
            {
                camera.GPUBuffer?.Dispose();
                GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
            }
        }
        finally
        {
            scene.Dispose();
        }

        static void AssertPixelNear(int offsetX, int offsetY, bool expected, string message)
        {
            var painted = false;
            for (var y = 399 + offsetY - 1; y <= 400 + offsetY + 1; y++)
                for (var x = 199 + offsetX - 1; x <= 200 + offsetX + 1; x++)
                {
                    var pixel = ReadPixel(x, y);
                    painted |= pixel[0] > 10 || pixel[1] > 10 || pixel[2] > 10;
                }
            Assert.True(painted == expected, $"{message} Offset ({offsetX}, {offsetY}), expected painted={expected}, got {painted}.");
        }
    }

    [SkippableFact]
    public void SurfaceMeshFacetEdgeStylesHideCoplanarInteriorEdges()
    {
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(64, 64);
        var scene = new Scene();
        var layer = new ViewerLayer("0");
        scene.Layers.Add(layer);
        var entityId = scene.RegisterSceneEntity("mesh", "MESH");
        Assert.True(scene.TryGetSceneEntity(entityId, out var entity));
        var geometry = new SceneGeometry
        {
            vertexOffset = scene.Vertices.Count,
            firstIndex = (uint)scene.Indices.Count,
            firstInstance = (uint)scene.InstanceAttributes.Count,
            primitiveType = GeometryPrimitive.Triangles,
            RenderState = new GeometryRenderState
            {
                Role = GeometryRenderRole.SurfaceMeshFill,
                EdgePolicy = GeometryEdgePolicy.Generate,
            },
            HasExplicitEdgeTopology = true,
            ExplicitEdgeIndices = [0, 1, 1, 2, 3, 4, 4, 5, 0, 3, 1, 4, 2, 5],
        };
        scene.Vertices.AddRange([
            new ViewerVertex(new Vec3(-1, -1, 0), Vec3.UnitZ),
            new ViewerVertex(new Vec3(0, -1, 0), Vec3.UnitZ),
            new ViewerVertex(new Vec3(1, -1, 0), Vec3.UnitZ),
            new ViewerVertex(new Vec3(-1, 1, 0), Vec3.UnitZ),
            new ViewerVertex(new Vec3(0, 1, 0), Vec3.UnitZ),
            new ViewerVertex(new Vec3(1, 1, 0), Vec3.UnitZ),
        ]);
        scene.Indices.AddRange([0, 1, 4, 0, 4, 3, 1, 2, 5, 1, 5, 4]);
        geometry.vertexCount = 6;
        geometry.indexCount = 12;
        scene.InstanceAttributes.Add(new InstanceAttribute
        {
            Color = 0xFFFFFFFFu,
            primitiveType = (int)GeometryPrimitive.Triangles,
        });
        geometry.EntityRanges.Add(new EntityGeometryRange(entity!, 0, 6, 0, 12, isPlanar2D: false));
        layer.Drawables.Add(geometry);

        using var renderer = new RendererContext();
        using var renderScene = renderer.UploadScene(scene);
        var camera = new Camera { Width = 64, Height = 64, IsOrtho = true, OrthoScale = 0.125f };
        camera.LocalTransform.Translation = new Vector3(0f, 0f, 10f);

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
        GL.Viewport(0, 0, 64, 64);
        GL.Disable(EnableCap.Blend);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(true);
        GL.DepthFunc(DepthFunction.Lequal);
        try
        {
            var background = System.Windows.Media.Color.FromRgb(0, 0, 0);
            var isolines = new VisualStyleDescriptor
            {
                FaceMode = FaceMode.None,
                LightingModel = LightingModel.Off,
                EdgeMode = EdgeMode.MeshEdges,
                EdgeStyleModel = EdgeStyleModel.Isolines,
                ShowSurfaceMeshFill = false,
                ShowFill2D = false,
            };
            FrameRenderer.Render(renderer, camera, renderScene, isolines, showGrid: false, background);
            Assert.Equal(0, renderScene.Resources.IndexUploadCount);
            var centerPainted = false;
            for (var y = 30; y <= 34; y++)
                for (var x = 30; x <= 34; x++)
                {
                    var pixel = ReadPixel(x, y);
                    centerPainted |= pixel[0] > 0 || pixel[1] > 0 || pixel[2] > 0;
                }
            Assert.True(centerPainted,
                "Isolines must draw the interior grid edge at the center of the mesh.");

            var facet = new VisualStyleDescriptor
            {
                FaceMode = FaceMode.None,
                LightingModel = LightingModel.Off,
                EdgeMode = EdgeMode.MeshEdges,
                EdgeStyleModel = EdgeStyleModel.FacetEdges,
                ShowSurfaceMeshFill = false,
                ShowFill2D = false,
            };
            FrameRenderer.Render(renderer, camera, renderScene, facet, showGrid: false, background);
            var facetIndexUploads = renderScene.Resources.IndexUploadCount;
            Assert.True(facetIndexUploads > 0, "FacetEdges must upload silhouette indices when first rendered.");
            // Re-rendering FacetEdges at the same camera must reuse cached silhouettes without re-uploading.
            FrameRenderer.Render(renderer, camera, renderScene, facet, showGrid: false, background);
            Assert.Equal(facetIndexUploads, renderScene.Resources.IndexUploadCount);
            for (var y = 30; y <= 34; y++)
                for (var x = 30; x <= 34; x++)
                {
                    var pixel = ReadPixel(x, y);
                    Assert.True(pixel[0] == 0 && pixel[1] == 0 && pixel[2] == 0,
                        $"FacetEdges must suppress coplanar interior edges at ({x},{y}).");
                }
            var boundaryPainted = false;
            for (var x = 22; x <= 26; x++)
            {
                var pixel = ReadPixel(x, 32);
                boundaryPainted |= pixel[0] > 0 || pixel[1] > 0 || pixel[2] > 0;
            }
            Assert.True(boundaryPainted, "FacetEdges must keep the open-mesh silhouette boundary visible.");
        }
        finally
        {
            camera.GPUBuffer?.Dispose();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }
    }

    [Theory]
    [InlineData(VisualStyle.TwoDWireframe)]
    [InlineData(VisualStyle.Wireframe)]
    [InlineData(VisualStyle.Hidden)]
    [InlineData(VisualStyle.Shaded)]
    [InlineData(VisualStyle.Realistic)]
    [InlineData(VisualStyle.Conceptual)]
    public void AnnotationFillStaysUnlitAndVisibleAcrossStyles(VisualStyle style)
    {
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(64, 64);
        var scene = new Scene();
        var layer = new ViewerLayer("0");
        scene.Layers.Add(layer);
        AddQuad(scene, layer, "annotation", -1f, -1f, 1f, 1f, 0f, 0xFF00C800u, true,
            new EntityDrawOrderKey(0), GeometryRenderRole.AnnotationFill);

        using var renderer = new RendererContext();
        using var renderScene = renderer.UploadScene(scene);
        var camera = new Camera { Width = 64, Height = 64, IsOrtho = true, OrthoScale = 0.125f };
        camera.LocalTransform.Translation = new Vector3(0f, 0f, 10f);

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
        GL.Viewport(0, 0, 64, 64);
        GL.Disable(EnableCap.Blend);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(true);
        GL.DepthFunc(DepthFunction.Lequal);

        try
        {
            FrameRenderer.Render(renderer, camera, renderScene, VisualStyleCatalog.Get(style),
                showGrid: false, System.Windows.Media.Color.FromRgb(33, 40, 48));
            AssertPixel(ReadPixel(32, 32), 0, 200, 0,
                $"{style} must draw annotation fills with their entity color and no model lighting.");
        }
        finally
        {
            camera.GPUBuffer?.Dispose();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }
    }

    [Fact]
    public void TransparentAnnotationFillBlendsWithTheViewportBackground()
    {
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(64, 64);
        var scene = new Scene();
        var layer = new ViewerLayer("0");
        scene.Layers.Add(layer);
        AddQuad(scene, layer, "transparent-solid", -1f, -1f, 1f, 1f, 0f, 0x6600C800u, true,
            new EntityDrawOrderKey(0), GeometryRenderRole.AnnotationFill);

        using var renderer = new RendererContext();
        using var renderScene = renderer.UploadScene(scene);
        var camera = new Camera { Width = 64, Height = 64, IsOrtho = true, OrthoScale = 0.125f };
        camera.LocalTransform.Translation = new Vector3(0f, 0f, 10f);

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
        GL.Viewport(0, 0, 64, 64);
        GL.Disable(EnableCap.Blend);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(true);
        GL.DepthFunc(DepthFunction.Lequal);

        try
        {
            FrameRenderer.Render(renderer, camera, renderScene, VisualStyleCatalog.Get(VisualStyle.TwoDWireframe),
                showGrid: false, System.Windows.Media.Color.FromRgb(33, 40, 48));
            // 0x66 alpha (~40%) over RGB(33, 40, 48): R=20, G=104, B=29.
            AssertColorNear(ReadPixel(32, 32), 20, 104, 29, 4);
        }
        finally
        {
            camera.GPUBuffer?.Dispose();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }
    }

    [Theory]
    [InlineData(VisualStyle.TwoDWireframe, true)]
    [InlineData(VisualStyle.Wireframe, true)]
    [InlineData(VisualStyle.Hidden, false)]
    [InlineData(VisualStyle.Shaded, true)]
    [InlineData(VisualStyle.XRay, true)]
    [InlineData(VisualStyle.Sketchy, false)]
    public void Fill2DVisibilityFollowsVisualStyle(VisualStyle style, bool visible)
    {
        var pixel = RenderRoleQuad(style, GeometryRenderRole.Fill2D);
        if (visible)
            AssertPixel(pixel, 0, 200, 0, $"{style} must display 2D solid/gradient fills.");
        else
            AssertPixel(pixel, 33, 40, 48, $"{style} must hide 2D solid/gradient fills.");
    }

    [Theory]
    [InlineData(VisualStyle.TwoDWireframe, true)]
    [InlineData(VisualStyle.Wireframe, false)]
    [InlineData(VisualStyle.Hidden, false)]
    [InlineData(VisualStyle.Shaded, false)]
    [InlineData(VisualStyle.XRay, false)]
    [InlineData(VisualStyle.Sketchy, false)]
    public void PdfUnderlayIsVisibleOnlyInTwoDWireframe(VisualStyle style, bool visible)
    {
        var pixel = RenderRoleQuad(style, GeometryRenderRole.PdfUnderlay);
        if (visible)
            AssertPixel(pixel, 0, 200, 0, $"{style} must display PDF underlay content.");
        else
            AssertPixel(pixel, 33, 40, 48, $"{style} must omit PDF underlay content.");
    }

    [Theory]
    [InlineData(VisualStyle.TwoDWireframe, false)]
    [InlineData(VisualStyle.Wireframe, false)]
    [InlineData(VisualStyle.Hidden, false)]
    [InlineData(VisualStyle.Shaded, true)]
    [InlineData(VisualStyle.ShadedWithEdges, true)]
    [InlineData(VisualStyle.Realistic, true)]
    [InlineData(VisualStyle.Conceptual, true)]
    [InlineData(VisualStyle.Grayscale, true)]
    [InlineData(VisualStyle.XRay, true)]
    [InlineData(VisualStyle.Sketchy, false)]
    public void PdfUnderlayPlaceholderVisibilityFollowsVisualStyle(VisualStyle style, bool visible)
    {
        foreach (var planar in new[] { true, false })
        {
            var pixel = RenderRoleQuad(style, GeometryRenderRole.PdfUnderlayPlaceholder, planar);
            var isBackground = pixel[0] == 33 && pixel[1] == 40 && pixel[2] == 48;
            Assert.True(isBackground == !visible,
                $"{style} placeholder visible={visible} planar={planar} pixel=({pixel[0]},{pixel[1]},{pixel[2]})");
        }
    }

    [Theory]
    [InlineData(VisualStyle.TwoDWireframe)]
    [InlineData(VisualStyle.Wireframe)]
    [InlineData(VisualStyle.Hidden)]
    [InlineData(VisualStyle.Shaded)]
    [InlineData(VisualStyle.ShadedWithEdges)]
    [InlineData(VisualStyle.Realistic)]
    [InlineData(VisualStyle.Conceptual)]
    [InlineData(VisualStyle.Grayscale)]
    [InlineData(VisualStyle.XRay)]
    [InlineData(VisualStyle.Sketchy)]
    public void PdfUnderlayFrameRemainsVisibleAcrossVisualStyles(VisualStyle style)
    {
        foreach (var planar in new[] { true, false })
        {
            var pixels = RenderRoleLine(style, GeometryRenderRole.PdfUnderlayFrame, planar);
            var backgroundOnly = true;
            for (var i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i] == 33 && pixels[i + 1] == 40 && pixels[i + 2] == 48)
                    continue;
                backgroundOnly = false;
                break;
            }
            Assert.False(backgroundOnly, $"{style} must keep the PDF underlay frame visible (planar={planar}).");
        }
    }

    [Theory]
    [InlineData(VisualStyle.Wireframe)]
    [InlineData(VisualStyle.Hidden)]
    [InlineData(VisualStyle.Shaded)]
    [InlineData(VisualStyle.XRay)]
    [InlineData(VisualStyle.Sketchy)]
    public void RasterImagesRemainVisibleInEveryVisualStyle(VisualStyle style)
    {
        var pixel = RenderRoleQuad(style, GeometryRenderRole.RasterImage);
        AssertPixel(pixel, 0, 200, 0, $"{style} must keep raster images visible.");
    }

    [Theory]
    [InlineData(VisualStyle.TwoDWireframe, true)]
    [InlineData(VisualStyle.Wireframe, false)]
    [InlineData(VisualStyle.Hidden, false)]
    [InlineData(VisualStyle.Shaded, true)]
    [InlineData(VisualStyle.ShadedWithEdges, true)]
    [InlineData(VisualStyle.Realistic, true)]
    [InlineData(VisualStyle.Conceptual, true)]
    [InlineData(VisualStyle.Grayscale, true)]
    [InlineData(VisualStyle.XRay, true)]
    [InlineData(VisualStyle.Sketchy, false)]
    public void WidePolylineFillVisibilityFollowsVisualStyle(VisualStyle style, bool visible)
    {
        foreach (var planar in new[] { true, false })
        {
            var pixel = RenderRoleQuad(style, GeometryRenderRole.WidePolylineFill, planar);
            if (!visible)
            {
                AssertPixel(pixel, 33, 40, 48, $"{style} must hide wide polyline ribbon fills (planar={planar}).");
                continue;
            }

            if (style == VisualStyle.Grayscale)
                AssertPixel(pixel, 117, 117, 117, $"Grayscale must gray the wide polyline fill (planar={planar}).");
            else if (style == VisualStyle.XRay)
                AssertPixel(pixel, 17, 120, 24,
                    $"X-Ray must blend the wide polyline fill with background using face opacity (planar={planar}).");
            else
                AssertPixel(pixel, 0, 200, 0, $"{style} must display wide polyline ribbon fills (planar={planar}).");
        }
    }

    [Theory]
    [InlineData(VisualStyle.TwoDWireframe, true)]
    [InlineData(VisualStyle.Wireframe, true)]
    [InlineData(VisualStyle.Hidden, true)]
    [InlineData(VisualStyle.Shaded, false)]
    [InlineData(VisualStyle.ShadedWithEdges, true)]
    [InlineData(VisualStyle.Realistic, false)]
    [InlineData(VisualStyle.Conceptual, true)]
    [InlineData(VisualStyle.Grayscale, true)]
    [InlineData(VisualStyle.XRay, true)]
    [InlineData(VisualStyle.Sketchy, true)]
    public void WidePolylineOutlineVisibilityFollowsVisualStyleEdges(VisualStyle style, bool visible)
    {
        foreach (var planar in new[] { true, false })
        {
            var pixels = RenderRoleLine(style, GeometryRenderRole.WidePolylineOutline, planar);
            var backgroundOnly = true;
            for (var i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i] == 33 && pixels[i + 1] == 40 && pixels[i + 2] == 48)
                    continue;
                backgroundOnly = false;
                break;
            }

            if (visible)
                Assert.False(backgroundOnly, $"{style} must display the wide polyline outline (planar={planar}).");
            else
                Assert.True(backgroundOnly, $"{style} must hide the wide polyline outline (planar={planar}).");
        }
    }

    [Theory]
    [InlineData(VisualStyle.TwoDWireframe, 0, 200, 0)]
    [InlineData(VisualStyle.Wireframe, 0, 200, 0)]
    [InlineData(VisualStyle.Hidden, 0, 200, 0)]
    [InlineData(VisualStyle.ShadedWithEdges, 0, 200, 0)]
    [InlineData(VisualStyle.Conceptual, 0, 200, 0)]
    [InlineData(VisualStyle.Grayscale, 255, 255, 255)]
    [InlineData(VisualStyle.XRay, 255, 255, 255)]
    [InlineData(VisualStyle.Sketchy, 255, 255, 255)]
    public void WidePolylineOutlineColorFollowsVisualStyle(
        VisualStyle style,
        byte red,
        byte green,
        byte blue)
    {
        foreach (var planar in new[] { true, false })
        {
            var pixels = RenderRoleLine(style, GeometryRenderRole.WidePolylineOutline, planar);
            var found = false;
            for (var i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i] == red && pixels[i + 1] == green && pixels[i + 2] == blue)
                {
                    found = true;
                    break;
                }
            }

            Assert.True(found, $"{style} must draw the wide polyline outline in RGB ({red}, {green}, {blue}) (planar={planar}).");
        }
    }

    [SkippableFact]
    public void SampleWidePolylineRendersAutoCadStyleFillAndOutlineRoles()
    {
        TestAssets.SkipUnlessSampleAvailable();
        var outcome = DXFLoader.Load(TestAssets.SampleDxfPath ?? string.Empty);
        var scene = Assert.IsType<Scene>(outcome.Scene);
        try
        {
            const string handle = "23C";
            foreach (var layer in scene.Layers)
                layer.Drawables.RemoveAll(geometry =>
                    !geometry.EntityRanges.Any(range => range.Entity.Handle == handle));
            scene.UpdateAABB();
            var drawables = scene.Layers.SelectMany(layer => layer.Drawables).ToArray();
            var fill = Assert.Single(drawables, geometry => geometry.RenderState.Role == GeometryRenderRole.WidePolylineFill);
            Assert.Contains(drawables, geometry => geometry.RenderState.Role == GeometryRenderRole.WidePolylineOutline);

            var entityColor = scene.InstanceAttributes[(int)fill.firstInstance].Color;
            var entityR = (byte)entityColor;
            var entityG = (byte)(entityColor >> 8);
            var entityB = (byte)(entityColor >> 16);

            // The largest fill triangle contains a robust interior sample.
            var triangleVertices = scene.Vertices
                .Skip(fill.vertexOffset)
                .Take((int)fill.vertexCount)
                .Select(vertex => vertex.Position)
                .ToArray();
            var bestArea = 0f;
            var fillSample = Vec3.Zero;
            for (var index = 0; index + 2 < triangleVertices.Length; index += 3)
            {
                var a = triangleVertices[index];
                var b = triangleVertices[index + 1];
                var c = triangleVertices[index + 2];
                var area = Vec3.Cross(b - a, c - a).Length;
                if (area <= bestArea)
                    continue;
                bestArea = area;
                fillSample = (a + b + c) / 3f;
            }
            Assert.True(bestArea > 0f);

            const int size = 320;
            const byte backgroundR = 33;
            const byte backgroundG = 40;
            const byte backgroundB = 48;
            var bounds = scene.AABB;
            var center = bounds.Center();
            var camera = new Camera
            {
                Width = size,
                Height = size,
                IsOrtho = true,
                OrthoScale = MathF.Max(bounds.Size().X, bounds.Size().Y) * 1.1f / size,
            };
            camera.LocalTransform.Translation = new Vector3(center.X, center.Y, 10f);
            var sampleX = (int)MathF.Floor(size * 0.5f + (fillSample.X - center.X) / camera.OrthoScale);
            var sampleY = (int)MathF.Floor(size * 0.5f + (fillSample.Y - center.Y) / camera.OrthoScale);

            using var gl = new WglOffscreenContext();
            using var framebuffer = new OffscreenFramebuffer(size, size);
            using var renderer = new RendererContext();
            using var renderScene = renderer.UploadScene(scene);
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
            GL.Viewport(0, 0, size, size);
            GL.Disable(EnableCap.Blend);
            GL.Enable(EnableCap.DepthTest);
            GL.DepthMask(true);
            GL.DepthFunc(DepthFunction.Lequal);
            try
            {
                foreach (var style in Enum.GetValues<VisualStyle>())
                {
                    FrameRenderer.Render(
                        renderer,
                        camera,
                        renderScene,
                        VisualStyleCatalog.Get(style),
                        showGrid: false,
                        System.Windows.Media.Color.FromRgb(backgroundR, backgroundG, backgroundB));
                    var pixels = ReadPixels(size);
                    var fillVisible = style is not (VisualStyle.Wireframe or VisualStyle.Hidden or VisualStyle.Sketchy);
                    var outlineVisible = style is not (VisualStyle.Shaded or VisualStyle.Realistic);
                    var whiteOutline = style is VisualStyle.Grayscale or VisualStyle.XRay or VisualStyle.Sketchy;

                    if (fillVisible)
                    {
                        var samplePixel = ReadPixel(sampleX, sampleY);
                        if (style == VisualStyle.Grayscale)
                        {
                            var gray = (byte)MathF.Round(entityR * 0.299f + entityG * 0.587f + entityB * 0.114f);
                            AssertColorNear(samplePixel, gray, gray, gray, 4);
                        }
                        else if (style == VisualStyle.XRay)
                        {
                            const float opacity = 0.5f;
                            AssertColorNear(
                                samplePixel,
                                (byte)MathF.Round(entityR * opacity + backgroundR * (1f - opacity)),
                                (byte)MathF.Round(entityG * opacity + backgroundG * (1f - opacity)),
                                (byte)MathF.Round(entityB * opacity + backgroundB * (1f - opacity)),
                                4);
                        }
                        else
                        {
                            AssertColorNear(samplePixel, entityR, entityG, entityB, 4);
                        }
                    }
                    else
                    {
                        AssertPixel(ReadPixel(sampleX, sampleY), backgroundR, backgroundG, backgroundB,
                            $"{style} must hide the sample wide polyline fill.");
                    }

                    var whiteCount = CountPixelsNear(pixels, 255, 255, 255, 0);
                    var entityCount = CountPixelsNear(pixels, entityR, entityG, entityB, 0);
                    if (!whiteOutline)
                    {
                        Assert.Equal(0, whiteCount);
                        Assert.True(entityCount > 0,
                            $"{style} must keep the wide polyline outline/fill in entity color ({entityR},{entityG},{entityB}).");
                    }
                    else if (outlineVisible)
                    {
                        Assert.True(whiteCount > 0, $"{style} must render the wide polyline outline white.");
                        Assert.Equal(0, entityCount);
                    }
                }
            }
            finally
            {
                camera.GPUBuffer?.Dispose();
                GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
            }
        }
        finally
        {
            scene.Dispose();
        }
    }

    [Fact]
    public void WidePolylineEdgeColorOverrideAppliesToWideLinePipeline()
    {
        var descriptor = new VisualStyleDescriptor
        {
            FaceMode = FaceMode.Solid,
            LightingModel = LightingModel.Off,
            EdgeMode = EdgeMode.MeshEdges,
            ShowLineweightAndLinetype = true,
            EdgeColorOverride = 0xFFFFFFFFu,
        };
        var pixels = RenderRoleLine(
            VisualStyle.TwoDWireframe,
            GeometryRenderRole.WidePolylineOutline,
            planar: true,
            descriptor);
        Assert.True(CountPixelsNear(pixels, 255, 255, 255, 0) > 0,
            "The style edge color override must apply when lineweight display selects the wide-line pipeline.");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void VisualStyleEdgeColorOverrideAppliesToSurfaceMeshEdges(bool planar)
    {
        var pixels = RenderRoleLine(VisualStyle.Grayscale, GeometryRenderRole.SurfaceMeshEdge, planar);
        Assert.True(CountPixelsNear(pixels, 255, 255, 255, 0) > 0,
            $"Grayscale must render style-colored model edges white (planar={planar}).");
    }

    [Fact]
    public void SketchyDoesNotFillModelFaces()
    {
        // Sample inside one triangle, away from the quad boundary and shared diagonal edge.
        var pixel = RenderRoleQuad(VisualStyle.Sketchy, GeometryRenderRole.Standard, planar: false, sampleX: 28, sampleY: 36);
        AssertPixel(pixel, 33, 40, 48, "Sketchy has no face style and must not fill model faces.");
    }

    private static VisualStyleDescriptor SketchyDescriptor(bool enabled) => new()
    {
        FaceMode = FaceMode.None,
        LightingModel = LightingModel.Flat,
        EdgeMode = EdgeMode.MeshEdges,
        EdgeStyleModel = EdgeStyleModel.FacetEdges,
        EdgeColorOverride = 0xFFFFFFFFu,
        ShowFill2D = false,
        ShowPdfUnderlayContent = false,
        SketchyEnabled = enabled,
        SketchyAmount = enabled ? 1.25f : 0f,
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SketchyAppliesPencilPassesToLinesAndEdgesButLeavesCurvesUntouched(bool planar)
    {
        var sketchy = SketchyDescriptor(enabled: true);
        var baseline = SketchyDescriptor(enabled: false);

        var curve = RenderRoleLine(VisualStyle.Sketchy, GeometryRenderRole.CurveStroke, planar, sketchy, halfLength: 3.5f);
        var curveBaseline = RenderRoleLine(VisualStyle.Sketchy, GeometryRenderRole.CurveStroke, planar, baseline, halfLength: 3.5f);
        Assert.True(curve.AsSpan().SequenceEqual(curveBaseline),
            $"Analytic curves must ignore Sketchy edge modifiers (planar={planar}).");

        var wireframe = RenderRoleLine(VisualStyle.Sketchy, GeometryRenderRole.Standard, planar, baseline, halfLength: 3.5f);
        var straight = RenderRoleLine(VisualStyle.Sketchy, GeometryRenderRole.Standard, planar, sketchy, halfLength: 3.5f);
        var edge = RenderRoleLine(VisualStyle.Sketchy, GeometryRenderRole.SurfaceMeshEdge, planar, sketchy, halfLength: 3.5f);

        var curveSpan = HorizontalInkSpan(curve);
        var straightSpan = HorizontalInkSpan(straight);
        Assert.True(straightSpan >= curveSpan + 2,
            $"Sketchy must overhang straight line ends (curve={curveSpan}px, straight={straightSpan}px, planar={planar}).");

        // The wobble field must move ink off the straight band the baseline line covers.
        var baselineRows = InkRowSpan(wireframe);
        var straightRows = InkRowSpan(straight);
        Assert.True(straightRows > baselineRows,
            $"Sketchy wobble must widen the line band (baseline={baselineRows} rows, sketchy={straightRows} rows, planar={planar}).");

        Assert.True(CountPixelsNear(edge, 255, 255, 255, 8) > 0,
            $"Sketchy style edge override must draw model edges white (planar={planar}).");
        var straightCount = CountNonBackground(straight);
        var edgeCount = CountNonBackground(edge);
        Assert.True(edgeCount > straightCount + 20,
            $"Sketchy must redraw model edges with multiple offset passes (edge={edgeCount}px, line={straightCount}px, planar={planar}).");
    }

    [Theory]
    [InlineData(VisualStyle.Shaded, 20, 173, 20)]
    [InlineData(VisualStyle.Realistic, 20, 164, 20)]
    [InlineData(VisualStyle.Conceptual, 105, 216, 85)]
    [InlineData(VisualStyle.Grayscale, 127, 129, 127)]
    [InlineData(VisualStyle.XRay, 17, 90, 24)]
    public void DefaultLightingCalibrationMatchesAutoCadSample(VisualStyle style, int red, int green, int blue)
    {
        var pixel = RenderRoleQuad(style, GeometryRenderRole.Standard, planar: false, sampleX: 28, sampleY: 36);
        AssertColorNear(pixel, (byte)red, (byte)green, (byte)blue, 4);
    }

    [Theory]
    [InlineData(VisualStyle.Conceptual)]
    [InlineData(VisualStyle.Grayscale)]
    [InlineData(VisualStyle.Shaded)]
    [InlineData(VisualStyle.ShadedWithEdges)]
    [InlineData(VisualStyle.Realistic)]
    [InlineData(VisualStyle.XRay)]
    public void NativeStrokesKeepObjectColorInLitStyles(VisualStyle style)
    {
        foreach (var planar in new[] { true, false })
        foreach (var role in new[] { GeometryRenderRole.Standard, GeometryRenderRole.CurveStroke })
        {
            var pixels = RenderRoleLine(style, role, planar);
            Assert.True(CountPixelsNear(pixels, 0, 200, 0, 1) > 0,
                $"{style} must keep the native {role} stroke unlit and opaque (planar={planar}).");
        }
    }

    [Theory]
    [InlineData(VisualStyle.Shaded, 200, 200, 200, 112, 112, 112, 115, 115, 115, 65, 65, 65)]
    [InlineData(VisualStyle.Realistic, 148, 148, 148, 89, 89, 89, 93, 95, 94, 56, 57, 56)]
    public void DefaultLightingMatchesAutoCadSpecularHighlights(
        VisualStyle style,
        int firstPeakR, int firstPeakG, int firstPeakB,
        int secondPeakR, int secondPeakG, int secondPeakB,
        int firstShoulderR, int firstShoulderG, int firstShoulderB,
        int secondShoulderR, int secondShoulderG, int secondShoulderB)
    {
        // AutoCAD 2026: black 3DFACE normals N0=normalize(L+V), then
        // N12=N0*cos(12°)+normalize(cross(N0,+Z))*sin(12°), around both default
        // light half-vectors. The center samples catch diffuse-only shading too.
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(96, 64);
        var scene = new Scene();
        var layer = new ViewerLayer("0");
        scene.Layers.Add(layer);
        var firstNormal = new Vec3(-0.3151667f, 0.2701429f, 0.9097762f);
        var secondNormal = new Vec3(0.5300637f, -0.2120255f, 0.8210223f);
        var firstShoulderNormal = new Vec3(-0.1729724f, 0.4220979f, 0.8898954f);
        var secondShoulderNormal = new Vec3(0.4412641f, -0.4004334f, 0.8030810f);
        AddQuad(scene, layer, "highlight-peak-one", -5f, -1f, -4f, 1f, 0f, 0xFF000000u, false, null,
            normal: firstNormal);
        AddQuad(scene, layer, "highlight-peak-two", -2f, -1f, -1f, 1f, 0f, 0xFF000000u, false, null,
            normal: secondNormal);
        AddQuad(scene, layer, "highlight-shoulder-one", 1f, -1f, 2f, 1f, 0f, 0xFF000000u, false, null,
            normal: firstShoulderNormal);
        AddQuad(scene, layer, "highlight-shoulder-two", 4f, -1f, 5f, 1f, 0f, 0xFF000000u, false, null,
            normal: secondShoulderNormal);
        using var renderer = new RendererContext();
        using var renderScene = renderer.UploadScene(scene);
        var camera = new Camera { Width = 96, Height = 64, IsOrtho = true, OrthoScale = 0.125f };
        camera.LocalTransform.Translation = new Vector3(0f, 0f, 10f);
        try
        {
            FrameRenderer.Render(renderer, camera, renderScene, VisualStyleCatalog.Get(style), false,
                System.Windows.Media.Colors.Black);
            var first = ReadPixel(12, 32);
            var second = ReadPixel(36, 32);
            var shoulderPixel = ReadPixel(60, 32);
            var secondShoulderPixel = ReadPixel(84, 32);
            AssertColorNear(first, (byte)firstPeakR, (byte)firstPeakG, (byte)firstPeakB, 1);
            AssertColorNear(second, (byte)secondPeakR, (byte)secondPeakG, (byte)secondPeakB, 1);
            AssertColorNear(shoulderPixel, (byte)firstShoulderR, (byte)firstShoulderG, (byte)firstShoulderB, 1);
            AssertColorNear(secondShoulderPixel, (byte)secondShoulderR, (byte)secondShoulderG,
                (byte)secondShoulderB, 1);
            if (style == VisualStyle.Realistic)
            {
                // The green channel follows AutoCAD's small default-light tint, and black
                // faces expose the two weak shoulder contributions without clamping.
                AssertColorNear(first, 148, 149, 147, 1);
                AssertColorNear(shoulderPixel, 93, 95, 94, 1);
                AssertColorNear(secondShoulderPixel, 56, 57, 56, 1);
            }
            Assert.Equal(ErrorCode.NoError, GL.GetError());
        }
        finally { camera.GPUBuffer?.Dispose(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExplicitMaterialKeepsItsSpecularColorAndGloss(bool textured)
    {
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(96, 64);
        var scene = new Scene();
        var layer = new ViewerLayer("0");
        scene.Layers.Add(layer);
        AddQuad(scene, layer, "explicit-material", -1f, -1f, 1f, 1f, 0f,
            textured ? 0xFFFFFFFFu : 0xFF000000u, false, null,
            normal: new Vec3(-0.3151667f, 0.2701429f, 0.9097762f));
        var geometry = Assert.Single(layer.Drawables);
        geometry.RenderState.HasMaterial = true;
        geometry.RenderState.MaterialColor = 0xFFFFFFFFu;
        geometry.RenderState.MaterialSpecularColor = 0xFF640000u;
        geometry.RenderState.MaterialGloss = 0.75f;
        if (textured)
        {
            geometry.RenderState.MaterialTextureIndex = 0;
            scene.ImageTextures.Add(new SceneImageTexture(1, 1, [255, 255, 255, 255]));
        }
        using var renderer = new RendererContext();
        using var renderScene = renderer.UploadScene(scene);
        var camera = new Camera { Width = 96, Height = 64, IsOrtho = true, OrthoScale = 0.125f };
        camera.LocalTransform.Translation = new Vector3(0f, 0f, 10f);
        try
        {
            FrameRenderer.Render(renderer, camera, renderScene, VisualStyleCatalog.Get(VisualStyle.Realistic), false,
                System.Windows.Media.Colors.Black);
            var pixel = ReadPixel(48, 32);
            Assert.True(pixel[2] > pixel[0] + 20 && pixel[2] > pixel[1] + 20,
                $"Explicit blue specular must remain blue with textured={textured}, got ({pixel[0]}, {pixel[1]}, {pixel[2]}).");
            Assert.Equal(ErrorCode.NoError, GL.GetError());
        }
        finally { camera.GPUBuffer?.Dispose(); }
    }

    [Fact]
    public void UserLightKeepsItsWorldDirectionAndMaterialResponse()
    {
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(96, 64);
        var scene = new Scene();
        scene.Lighting.DefaultLightingEnabled = false;
        scene.Lighting.AmbientColor = Vec3.Zero;
        var lightDirection = new Vec3(0.2f, 0.1f, 1f).Normalized();
        scene.Lighting.Lights.Add(new SceneLight(
            SceneLightType.Distant, Vec3.Zero, -lightDirection, Vec3.One, 0.7f,
            SceneLightAttenuation.None, false, 0f, 0f, 0f, 0f));
        var layer = new ViewerLayer("0");
        scene.Layers.Add(layer);
        AddQuad(scene, layer, "user-lit-material", -2f, -1f, 2f, 1f, 0f, 0xFF000000u, false, null,
            normal: lightDirection);
        var geometry = Assert.Single(layer.Drawables);
        geometry.RenderState.HasMaterial = true;
        geometry.RenderState.MaterialColor = 0xFFFFFFFFu;
        geometry.RenderState.MaterialSpecularColor = 0xFF40C020u;
        geometry.RenderState.MaterialGloss = 0.5f;
        using var renderer = new RendererContext();
        using var renderScene = renderer.UploadScene(scene);
        var camera = new Camera { Width = 96, Height = 64, IsOrtho = true, OrthoScale = 0.125f };
        camera.LocalTransform.Translation = new Vector3(0f, 0f, 10f);
        try
        {
            FrameRenderer.Render(renderer, camera, renderScene, VisualStyleCatalog.Get(VisualStyle.Realistic), false,
                System.Windows.Media.Colors.Black);
            var pixel = ReadPixel(48, 32);
            Assert.True(pixel[0] > 20 && pixel[1] > 150 && pixel[2] > 70 && pixel[1] > pixel[2] && pixel[2] > pixel[0],
                $"The user light and its explicit material response must remain active, got ({pixel[0]}, {pixel[1]}, {pixel[2]}).");
            Assert.Equal(1, renderScene.Resources.LightingBufferUpdateCount);
            Assert.Equal(ErrorCode.NoError, GL.GetError());
        }
        finally { camera.GPUBuffer?.Dispose(); }
    }

    [Fact]
    public void ExpandedNativeStrokeBypassesFaceLightingAndOpacity()
    {
        var descriptor = new VisualStyleDescriptor
        {
            FaceMode = FaceMode.Solid, EdgeMode = EdgeMode.MeshEdges,
            LightingModel = LightingModel.Lambert, ColorMode = ColorMode.Grayscale,
            ShowLineweightAndLinetype = true, FaceOpacity = 0.5f, EdgeColorOverride = 0xFFFFFFFFu
        };
        var pixels = RenderRoleLine(VisualStyle.Grayscale, GeometryRenderRole.Standard, true, descriptor);
        Assert.True(CountPixelsNear(pixels, 0, 200, 0, 1) > 0);
    }

    [Theory]
    [InlineData(VisualStyle.Conceptual, 105, 216, 85)]
    [InlineData(VisualStyle.Grayscale, 127, 129, 127)]
    public void TexturedMeshUsesTheSameFaceTonesInBothDrawPaths(VisualStyle style, byte r, byte g, byte b)
    {
        foreach (var planar in new[] { true, false })
        {
            var pixel = RenderRoleQuad(style, GeometryRenderRole.SurfaceMeshFill, planar, 28, 36, textured: true);
            AssertColorNear(pixel, r, g, b, 1);
        }
    }

    [Theory]
    [InlineData(VisualStyle.Conceptual, 215, 95, 83, 79, 148, 161, 112, 188, 172)]
    [InlineData(VisualStyle.Grayscale, 127, 129, 127, 61, 62, 61, 119, 121, 119)]
    public void FaceTonesFollowTheViewingSideAndNormal(VisualStyle style,
        byte r, byte g, byte b, byte topR, byte topG, byte topB, byte bottomR, byte bottomG, byte bottomB)
    {
        // AutoCAD 2026: horizontal red and reversed RGB(16,128,240) on z=y.
        // The tilted normal faces the observer at (0,-1,1)/sqrt(2) above, (0,1,1)/sqrt(2) below in view space.
        var document = new CadDocument(ACadVersion.AC1032);
        var redLayer = new ACadSharp.Tables.Layer("Red faces") { Color = new ACadSharp.Color(1) };
        document.Layers.Add(redLayer);
        document.Entities.Add(new Face3D
        {
            FirstCorner = new XYZ(-3, -1, 0), SecondCorner = new XYZ(-1, -1, 0),
            ThirdCorner = new XYZ(-1, 1, 0), FourthCorner = new XYZ(-3, 1, 0),
            Layer = redLayer, Color = ACadSharp.Color.ByLayer
        });
        var inner = new BlockRecord("TiltedFace");
        var outer = new BlockRecord("NestedFace");
        inner.Entities.Add(new Face3D
        {
            FirstCorner = new XYZ(1, -1, -1), SecondCorner = new XYZ(1, 1, 1),
            ThirdCorner = new XYZ(3, 1, 1), FourthCorner = new XYZ(3, -1, -1), Color = ACadSharp.Color.ByBlock
        });
        outer.Entities.Add(new Insert(inner) { Color = ACadSharp.Color.ByBlock });
        document.Entities.Add(new Insert(outer) { Color = new ACadSharp.Color(16, 128, 240) });
        var path = Path.Combine(Path.GetTempPath(), $"face-tones-{Guid.NewGuid():N}.dxf");
        try
        {
            DxfWriter.Write(path, document);
            var result = DXFLoader.Load(path);
            using var scene = Assert.IsType<Scene>(result.Scene);
            Assert.Empty(result.Result.Issues);
            using var context = new WglOffscreenContext();
            using var target = new OffscreenFramebuffer(64, 64);
            using var renderer = new RendererContext();
            using var uploaded = renderer.UploadScene(scene);
            var camera = new Camera { Width = 64, Height = 64, IsOrtho = true, OrthoScale = 0.125f };
            camera.LocalTransform.Translation = new Vector3(0, 0, 10);
            try
            {
                foreach (var below in new[] { false, true })
                {
                    camera.ParentTransform.Rotation = OpenTkQuaternion.FromAxisAngle(Vector3.UnitY, below ? MathF.PI : 0);
                    FrameRenderer.Render(renderer, camera, uploaded, VisualStyleCatalog.Get(style), false,
                        System.Windows.Media.Colors.Black);
                    AssertColorNear(ReadPixel(below ? 48 : 16, 32), r, g, b, 1);
                    var tilted = ReadPixel(below ? 16 : 48, 32);
                    if (below) AssertColorNear(tilted, bottomR, bottomG, bottomB, 1);
                    else AssertColorNear(tilted, topR, topG, topB, 1);
                    Assert.Equal(ErrorCode.NoError, GL.GetError());
                }
            }
            finally { camera.GPUBuffer?.Dispose(); }
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void OrderedFaceStrokeFaceSwitchesRolesWithoutRebindingTheProgram()
    {
        using var context = new WglOffscreenContext();
        using var target = new OffscreenFramebuffer(64, 64);
        using var scene = new Scene();
        var layer = new ViewerLayer("0");
        scene.Layers.Add(layer);
        // All three batches are Standard, with no color override and no generated edges.
        // Only the primitive changes. The right face must cover the earlier stroke at y=0.0625.
        AddQuad(scene, layer, "left", -3, -1, -1, 1, 0, 0xFF00C800u, true, new EntityDrawOrderKey(0));
        AddLine(scene, layer, "stroke", -3, 0.0625f, 3, 0.0625f, 0, 0xFF0000FFu, new EntityDrawOrderKey(1));
        AddQuad(scene, layer, "right", 1, -1, 3, 1, 0, 0xFF00C800u, true, new EntityDrawOrderKey(2));
        foreach (var geometry in layer.Drawables)
            geometry.RenderState.EdgePolicy = GeometryEdgePolicy.Suppress;

        using var renderer = new RendererContext();
        using var uploaded = renderer.UploadScene(scene);
        var camera = new Camera { Width = 64, Height = 64, IsOrtho = true, OrthoScale = 0.125f };
        camera.LocalTransform.Translation = new Vector3(0, 0, 10);
        try
        {
            GL.Enable(EnableCap.DepthTest);
            GL.DepthFunc(DepthFunction.Lequal);
            GL.DepthMask(true);
            Draw(VisualStyle.Conceptual, 105, 216, 85);
            Draw(VisualStyle.Grayscale, 127, 129, 127);
            Draw(VisualStyle.Conceptual, 105, 216, 85);
        }
        finally { camera.GPUBuffer?.Dispose(); }

        void Draw(VisualStyle style, byte r, byte g, byte b)
        {
            FrameRenderer.Render(renderer, camera, uploaded, VisualStyleCatalog.Get(style), false, ViewportBackground.DefaultColor);
            AssertColorNear(ReadPixel(16, 36), r, g, b, 1);
            AssertPixel(ReadPixel(16, 32), 255, 0, 0, $"{style}: native stroke after face");
            AssertColorNear(ReadPixel(48, 32), r, g, b, 1);
            Assert.Equal(ErrorCode.NoError, GL.GetError());
        }
    }

    private static byte[] RenderRoleLine(
        VisualStyle style,
        GeometryRenderRole role,
        bool planar,
        VisualStyleDescriptor? descriptor = null,
        float halfLength = 2f)
    {
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(64, 64);
        var scene = new Scene();
        var layer = new ViewerLayer("0");
        scene.Layers.Add(layer);
        AddLine(scene, layer, "role-line", -halfLength, 0f, halfLength, 0f, 0f, 0xFF00C800u,
            new EntityDrawOrderKey(0), role: role, planar: planar);

        using var renderer = new RendererContext();
        using var renderScene = renderer.UploadScene(scene);
        var camera = new Camera { Width = 64, Height = 64, IsOrtho = true, OrthoScale = 0.125f };
        camera.LocalTransform.Translation = new Vector3(0f, 0f, 10f);

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
        GL.Viewport(0, 0, 64, 64);
        GL.Disable(EnableCap.Blend);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(true);
        GL.DepthFunc(DepthFunction.Lequal);
        try
        {
            FrameRenderer.Render(renderer, camera, renderScene, descriptor ?? VisualStyleCatalog.Get(style),
                showGrid: false, System.Windows.Media.Color.FromRgb(33, 40, 48));
            var pixels = new byte[64 * 64 * 4];
            GL.ReadPixels(0, 0, 64, 64, PixelFormat.Rgba, PixelType.UnsignedByte, pixels);
            return pixels;
        }
        finally
        {
            camera.GPUBuffer?.Dispose();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }
    }

    private static byte[] RenderRoleQuad(
        VisualStyle style,
        GeometryRenderRole role,
        bool planar = true,
        int sampleX = 32,
        int sampleY = 32,
        bool textured = false)
    {
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(64, 64);
        var scene = new Scene();
        var layer = new ViewerLayer("0");
        scene.Layers.Add(layer);
        AddQuad(scene, layer, "role", -1f, -1f, 1f, 1f, 0f, textured ? 0xFFFFFFFFu : 0xFF00C800u, planar,
            planar ? new EntityDrawOrderKey(0) : null, role);
        if (textured)
        {
            scene.ImageTextures.Add(new SceneImageTexture(1, 1, [0, 200, 0, 255]));
            layer.Drawables[0].RenderState.TextureIndex = 0;
        }

        using var renderer = new RendererContext();
        using var renderScene = renderer.UploadScene(scene);
        var camera = new Camera { Width = 64, Height = 64, IsOrtho = true, OrthoScale = 0.125f };
        camera.LocalTransform.Translation = new Vector3(0f, 0f, 10f);

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
        GL.Viewport(0, 0, 64, 64);
        GL.Disable(EnableCap.Blend);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(true);
        GL.DepthFunc(DepthFunction.Lequal);
        try
        {
            FrameRenderer.Render(renderer, camera, renderScene, VisualStyleCatalog.Get(style),
                showGrid: false, System.Windows.Media.Color.FromRgb(33, 40, 48));
            return ReadPixel(sampleX, sampleY);
        }
        finally
        {
            camera.GPUBuffer?.Dispose();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }
    }

    [Theory]
    [InlineData(VisualStyle.TwoDWireframe, false, false)]
    [InlineData(VisualStyle.Wireframe, false, false)]
    [InlineData(VisualStyle.Hidden, true, true)]
    [InlineData(VisualStyle.Shaded, false, true)]
    [InlineData(VisualStyle.ShadedWithEdges, true, true)]
    [InlineData(VisualStyle.Realistic, false, true)]
    [InlineData(VisualStyle.Conceptual, true, true)]
    [InlineData(VisualStyle.Grayscale, true, true)]
    [InlineData(VisualStyle.XRay, false, false)]
    [InlineData(VisualStyle.Sketchy, true, true)]
    public void Face3DOutlineAndOcclusionMatchAutoCad(VisualStyle style, bool outline, bool occludes)
    {
        // Two abutting coplanar faces, both with all four group-70 bits set. The
        // silhouette forms a rectangle; the common side and the fill diagonals stay hidden.
        var document = new CadDocument();
        foreach (var x in new[] { -6, 0 })
            document.Entities.Add(new Face3D
            {
                FirstCorner = new XYZ(x, -4, 1), SecondCorner = new XYZ(x + 6, -4, 1),
                ThirdCorner = new XYZ(x + 6, 4, 1), FourthCorner = new XYZ(x, 4, 1),
                Flags = (InvisibleEdgeFlags)15, Color = new ACadSharp.Color(1)
            });
        document.Entities.Add(new Line(new XYZ(-7, -2, 0), new XYZ(7, -2, 0)) { Color = new ACadSharp.Color(3) });
        document.Entities.Add(new Line(new XYZ(-7, 2, 2), new XYZ(7, 2, 2)) { Color = new ACadSharp.Color(3) });
        foreach (var x in new[] { -3, 3 })
        {
            var point = new XYZ(x, 6, 1);
            document.Entities.Add(new Face3D
            {
                FirstCorner = point, SecondCorner = point, ThirdCorner = point, FourthCorner = point,
                Flags = (InvisibleEdgeFlags)(x < 0 ? 0 : 15), Color = new ACadSharp.Color(1)
            });
        }
        var path = Path.Combine(Path.GetTempPath(), $"face-outline-{Guid.NewGuid():N}.dxf");
        try
        {
            DxfWriter.Write(path, document);
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<Scene>(outcome.Scene);
            Assert.Empty(outcome.Result.Issues);
            using var context = new WglOffscreenContext();
            using var target = new OffscreenFramebuffer(160, 160);
            using var renderer = new RendererContext();
            using var uploaded = renderer.UploadScene(scene);
            var camera = new Camera { Width = 160, Height = 160, IsOrtho = true, OrthoScale = 0.1f };
            camera.LocalTransform.Translation = new Vector3(0, 0, 20);
            try
            {
                // Match the WPF host's initial depth state on the first frame of a fresh context.
                GL.Enable(EnableCap.DepthTest);
                GL.DepthFunc(DepthFunction.Lequal);
                GL.DepthMask(true);
                FrameRenderer.Render(renderer, camera, uploaded, VisualStyleCatalog.Get(style), false,
                    System.Windows.Media.Color.FromRgb(33, 40, 48));
                var interior = ReadPixel(50, 90);
                // Vertical outside edge, shared edge, diagonal of the left quad.
                Assert.Equal(outline, MaxChannel(20, 80, 0) > Math.Max(33, (int)interior[0]) + 5);
                Assert.InRange(MaxChannel(80, 80, 0), 0, interior[0] + 2);
                Assert.InRange(MaxChannel(50, 80, 0), 0, interior[0] + 2);
                Assert.True(MaxChannel(50, 100, 1) > interior[1] + 10);
                Assert.Equal(!occludes, MaxChannel(50, 60, 1) > interior[1] + 10);
                var maskedPoint = style is VisualStyle.Hidden or VisualStyle.ShadedWithEdges or VisualStyle.Conceptual;
                Assert.Equal(maskedPoint, MaxChannel(110, 140, 0) > 33);
                Assert.Equal(maskedPoint || style is VisualStyle.TwoDWireframe or VisualStyle.Sketchy,
                    MaxChannel(50, 140, 0) > 33);
                Assert.Equal(ErrorCode.NoError, GL.GetError());
            }
            finally { camera.GPUBuffer?.Dispose(); }
        }
        finally { File.Delete(path); }

        static int MaxChannel(int x, int y, int channel)
        {
            int max = 0;
            for (var dx = -3; dx <= 3; dx++)
            for (var dy = -3; dy <= 3; dy++)
                max = Math.Max(max, (int)ReadPixel(x + dx, y + dy)[channel]);
            return max;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RealisticFace3DLightingIsIndependentOfWindingOnBothSides(bool textured)
    {
        // AutoCAD 2026: two coplanar red 3DFACEs with opposite winding have the same
        // interior intensity. The front and back views must agree for each camera pose.
        var document = new CadDocument();
        foreach (var left in new[] { -3, 1 })
        {
            var a = new XYZ(left, -1, 0);
            var b = new XYZ(left + 2, -1, 0);
            var c = new XYZ(left + 2, 1, 0);
            var d = new XYZ(left, 1, 0);
            document.Entities.Add(new Face3D
            {
                FirstCorner = a, SecondCorner = left < 0 ? b : d,
                ThirdCorner = c, FourthCorner = left < 0 ? d : b, Color = new ACadSharp.Color(1)
            });
        }
        var path = Path.Combine(Path.GetTempPath(), $"face-lighting-{Guid.NewGuid():N}.dxf");
        try
        {
            DxfWriter.Write(path, document);
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<Scene>(outcome.Scene);
            Assert.Empty(outcome.Result.Issues);
            var faces = scene.Layers.SelectMany(l => l.Drawables).Where(g => g.RenderState.IsFace3DFill).ToArray();
            Assert.Equal(2, faces.Length);
            Assert.Equal(Vec3.UnitZ, scene.Vertices[faces[0].vertexOffset].Normal);
            Assert.Equal(-Vec3.UnitZ, scene.Vertices[faces[1].vertexOffset].Normal);
            if (textured)
            {
                scene.ImageTextures.Add(new SceneImageTexture(1, 1, [255, 0, 0, 255]));
                foreach (var face in faces)
                {
                    face.RenderState.HasMaterial = true;
                    face.RenderState.MaterialColor = 0xFFFFFFFF;
                    face.RenderState.MaterialTextureIndex = 0;
                }
            }
            using var context = new WglOffscreenContext();
            using var target = new OffscreenFramebuffer(64, 64);
            using var renderer = new RendererContext();
            using var uploaded = renderer.UploadScene(scene);
            var camera = new Camera { Width = 64, Height = 64, IsOrtho = true, OrthoScale = 0.125f };
            camera.LocalTransform.Translation = new Vector3(0, 0, 10);
            try
            {
                foreach (var angle in new[] { 0f, MathF.PI })
                {
                    camera.ParentTransform.Rotation = OpenTkQuaternion.FromAxisAngle(Vector3.UnitY, angle);
                    FrameRenderer.Render(renderer, camera, uploaded, VisualStyleCatalog.Get(VisualStyle.Realistic),
                        false, System.Windows.Media.Colors.Black);
                    var left = ReadPixel(16, 32);
                    var right = ReadPixel(48, 32);
                    Assert.True(left[0] > 150 && right[0] > 150, $"Expected both faces lit, red channels: {left[0]}, {right[0]}");
                    AssertColorNear(right, left[0], left[1], left[2], 1);
                    Assert.Equal(ErrorCode.NoError, GL.GetError());
                }
            }
            finally { camera.GPUBuffer?.Dispose(); }
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ModelEdgeLinesFollowTheVisualStyleEdgeMode()
    {
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(64, 64);
        var scene = new Scene();
        var layer = new ViewerLayer("0");
        scene.Layers.Add(layer);
        AddQuad(scene, layer, "model-face", -1f, -1f, 1f, 1f, 0f, 0xFF00C800u, false, null);
        AddLine(scene, layer, "model-edge", -1f, 0.0625f, 1f, 0.0625f, 0f, 0xFF0000FFu,
            new EntityDrawOrderKey(0), role: GeometryRenderRole.SurfaceMeshEdge);

        using var renderer = new RendererContext();
        using var renderScene = renderer.UploadScene(scene);
        var camera = new Camera { Width = 64, Height = 64, IsOrtho = true, OrthoScale = 0.125f };
        camera.LocalTransform.Translation = new Vector3(0f, 0f, 10f);

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
        GL.Viewport(0, 0, 64, 64);
        GL.Disable(EnableCap.Blend);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(true);
        GL.DepthFunc(DepthFunction.Lequal);

        try
        {
            FrameRenderer.Render(renderer, camera, renderScene, VisualStyleCatalog.Get(VisualStyle.Shaded),
                showGrid: false, System.Windows.Media.Color.FromRgb(33, 40, 48));
            // Shaded uses the calibrated AutoCAD default two-light Phong model.
            AssertPixel(ReadPixel(32, 32), 20, 173, 20,
                "Shaded without edges must not draw model-edge geometry as a native line.");

            FrameRenderer.Render(renderer, camera, renderScene, VisualStyleCatalog.Get(VisualStyle.ShadedWithEdges),
                showGrid: false, System.Windows.Media.Color.FromRgb(33, 40, 48));
            AssertPixel(ReadPixel(32, 32), 255, 0, 0,
                "Shaded with edges must draw model-edge geometry over the shaded face.");
        }
        finally
        {
            camera.GPUBuffer?.Dispose();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }
    }

    [Fact]
    public void RealisticUsesMaterialTextureWhileShadedUsesEntityColor()
    {
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(64, 64);
        var scene = new Scene();
        var layer = new ViewerLayer("0");
        scene.Layers.Add(layer);
        AddQuad(scene, layer, "material-background", -3f, -3f, 3f, 3f, -1f, 0xFF0000C8u, false, null);
        AddQuad(scene, layer, "material-quad", -3f, -3f, 3f, 3f, 0f, 0xFF00C800u, false, null);
        var geometry = Assert.Single(layer.Drawables, item => item.EntityRanges.Any(range => range.Entity.Handle == "material-quad"));
        geometry.RenderState.HasMaterial = true;
        geometry.RenderState.MaterialColor = 0xFFFFFFFFu;
        geometry.RenderState.MaterialTextureIndex = 0;
        scene.ImageTextures.Add(new SceneImageTexture(1, 1, [0, 0, 240, 255]));

        using var renderer = new RendererContext();
        using var renderScene = renderer.UploadScene(scene);
        Assert.Equal(0, renderScene.Resources.LightingBufferUpdateCount);
        var camera = new Camera
        {
            Width = 64,
            Height = 64,
            IsOrtho = true,
            OrthoScale = 0.125f,
        };
        camera.LocalTransform.Translation = new Vector3(0f, 0f, 10f);

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
        GL.Viewport(0, 0, 64, 64);
        GL.Disable(EnableCap.Blend);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthMask(true);
        GL.DepthFunc(DepthFunction.Lequal);

        try
        {
            FrameRenderer.Render(
                renderer,
                camera,
                renderScene,
                VisualStyleCatalog.Get(VisualStyle.Shaded),
                showGrid: false,
                System.Windows.Media.Color.FromRgb(33, 40, 48));
            Assert.Equal(0, renderScene.Resources.LightingBufferUpdateCount);
            AssertPixel(ReadPixel(32, 32), 20, 173, 20, "Non-Realistic shading must keep entity color and ignore material textures.");

            FrameRenderer.Render(
                renderer,
                camera,
                renderScene,
                VisualStyleCatalog.Get(VisualStyle.Realistic),
                showGrid: false,
                System.Windows.Media.Color.FromRgb(33, 40, 48));
            var realistic = ReadPixel(32, 32);
            Assert.True(realistic[0] < 5 && realistic[1] < 5 && realistic[2] > 150,
                $"Realistic must use the diffuse map. Expected a blue pixel, got ({realistic[0]}, {realistic[1]}, {realistic[2]}).");
            Assert.Equal(1, renderScene.Resources.LightingBufferUpdateCount);

            FrameRenderer.Render(
                renderer,
                camera,
                renderScene,
                VisualStyleCatalog.Get(VisualStyle.Realistic),
                showGrid: false,
                System.Windows.Media.Color.FromRgb(33, 40, 48));
            Assert.Equal(1, renderScene.Resources.LightingBufferUpdateCount);

            geometry.RenderState.MaterialColor = 0x80FFFFFFu;
            geometry.RenderState.MaterialHasTransparency = true;
            renderScene.RebuildDrawBatches();
            GL.BlendFuncSeparate(
                BlendingFactorSrc.SrcAlpha,
                BlendingFactorDest.OneMinusSrcAlpha,
                BlendingFactorSrc.One,
                BlendingFactorDest.OneMinusSrcAlpha);
            FrameRenderer.Render(
                renderer,
                camera,
                renderScene,
                VisualStyleCatalog.Get(VisualStyle.Realistic),
                showGrid: false,
                System.Windows.Media.Color.FromRgb(33, 40, 48));
            var transparent = ReadPixel(32, 32);
            AssertColorNear(transparent, 79, 10, 94, 6);

            camera.ParentTransform.Rotation = OpenTK.Mathematics.Quaternion.FromAxisAngle(Vector3.UnitZ, MathF.PI / 6f);
            FrameRenderer.Render(
                renderer,
                camera,
                renderScene,
                VisualStyleCatalog.Get(VisualStyle.Realistic),
                showGrid: false,
                System.Windows.Media.Color.FromRgb(33, 40, 48));
            Assert.Equal(2, renderScene.Resources.LightingBufferUpdateCount);
        }
        finally
        {
            camera.GPUBuffer?.Dispose();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }
    }

    [Fact]
    public void AdaptiveGridUsesMajorLinesAndCanBeDisabled()
    {
        using var context = new WglOffscreenContext();
        using var framebuffer = new OffscreenFramebuffer(400, 400);
        var scene = new Scene();
        var layer = new ViewerLayer("0");
        scene.Layers.Add(layer);
        AddQuad(scene, layer, "grid-occluder", -2f, -2f, 2f, 2f, 1f, 0xFF00C800u, false, null);
        using var renderer = new RendererContext();
        using var renderScene = renderer.UploadScene(scene);
        var camera = new Camera
        {
            Width = 400,
            Height = 400,
            IsOrtho = true,
            OrthoScale = 1f,
        };
        camera.LocalTransform.Translation = new Vector3(0f, 0f, 10f);

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer.Handle);
        GL.Viewport(0, 0, 400, 400);
        GL.Enable(EnableCap.Blend);
        GL.BlendFuncSeparate(
            BlendingFactorSrc.SrcAlpha,
            BlendingFactorDest.OneMinusSrcAlpha,
            BlendingFactorSrc.One,
            BlendingFactorDest.OneMinusSrcAlpha);
        GL.Enable(EnableCap.DepthTest);
        GL.DepthFunc(DepthFunction.Lequal);
        GL.DepthMask(true);

        var background = System.Windows.Media.Color.FromRgb(33, 40, 48);
        try
        {
            FrameRenderer.Render(
                renderer,
                camera,
                renderScene,
                OpaqueStyle,
                showGrid: true,
                background);
            var minor = ReadPixel(210, 210);
            var major = ReadPixel(250, 210);

            Assert.True(major[0] > minor[0] + 10,
                $"Major grid should be brighter than minor grid. Minor=({minor[0]}, {minor[1]}, {minor[2]}), major=({major[0]}, {major[1]}, {major[2]}).");
            var xAxis = ReadPixel(230, 200);
            var yAxis = ReadPixel(200, 230);
            Assert.True(xAxis[0] > xAxis[1] + 15,
                $"The WCS X axis should be red. Got ({xAxis[0]}, {xAxis[1]}, {xAxis[2]}).");
            Assert.True(yAxis[1] > yAxis[0] + 15,
                $"The WCS Y axis should be green. Got ({yAxis[0]}, {yAxis[1]}, {yAxis[2]}).");
            AssertPixel(ReadPixel(200, 200), 0, 200, 0,
                "Foreground geometry should occlude the grid at z=0.");

            var lightBackground = System.Windows.Media.Color.FromRgb(245, 245, 245);
            FrameRenderer.Render(
                renderer,
                camera,
                renderScene,
                OpaqueStyle,
                showGrid: true,
                lightBackground);
            var lightGrid = ReadPixel(210, 210);
            Assert.True(lightGrid[0] < lightBackground.R - 5,
                $"Grid should remain visible on a light viewport. Got ({lightGrid[0]}, {lightGrid[1]}, {lightGrid[2]}).");

            FrameRenderer.Render(
                renderer,
                camera,
                renderScene,
                OpaqueStyle,
                showGrid: false,
                background);
            AssertPixel(ReadPixel(210, 210), background.R, background.G, background.B,
                "Disabling the grid should leave the empty viewport at its background color.");
        }
        finally
        {
            camera.GPUBuffer?.Dispose();
            scene.Dispose();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        }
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
        bool planar,
        EntityDrawOrderKey? drawOrderKey,
        GeometryRenderRole role = GeometryRenderRole.Standard,
        Vec3? normal = null)
    {
        var entityId = scene.RegisterSceneEntity(handle, "TEST");
        Assert.True(scene.TryGetSceneEntity(entityId, out var entity));
        var geometry = new SceneGeometry
        {
            vertexOffset = scene.Vertices.Count,
            firstIndex = (uint)scene.Indices.Count,
            firstInstance = (uint)scene.InstanceAttributes.Count,
            primitiveType = GeometryPrimitive.Triangles,
            RenderState = new GeometryRenderState { Role = role },
            DrawOrderKey = drawOrderKey,
            IsPlanar2D = planar,
        };
        var faceNormal = normal ?? Vec3.UnitZ;
        scene.Vertices.Add(new ViewerVertex(new Vec3(minX, minY, z), faceNormal));
        scene.Vertices.Add(new ViewerVertex(new Vec3(maxX, minY, z), faceNormal));
        scene.Vertices.Add(new ViewerVertex(new Vec3(maxX, maxY, z), faceNormal));
        scene.Vertices.Add(new ViewerVertex(new Vec3(minX, maxY, z), faceNormal));
        var firstIndex = (uint)scene.Indices.Count;
        scene.Indices.AddRange([0, 1, 2, 0, 2, 3]);
        geometry.vertexCount = 4;
        geometry.indexCount = 6;
        scene.InstanceAttributes.Add(new InstanceAttribute { Color = color, primitiveType = (int)GeometryPrimitive.Triangles });
        geometry.EntityRanges.Add(new EntityGeometryRange(entity!, 0, 4, 0, 6, drawOrderKey: drawOrderKey, isPlanar2D: planar));
        layer.Drawables.Add(geometry);
    }

    private static void AddLine(
        Scene scene,
        ViewerLayer layer,
        string handle,
        float startX,
        float startY,
        float endX,
        float endY,
        float z,
        uint color,
        EntityDrawOrderKey drawOrderKey,
        float lineWidth = 1f,
        GeometryRenderRole role = GeometryRenderRole.Standard,
        bool planar = true)
    {
        var entityId = scene.RegisterSceneEntity(handle, "LINE");
        Assert.True(scene.TryGetSceneEntity(entityId, out var entity));
        var geometry = new SceneGeometry
        {
            vertexOffset = scene.Vertices.Count,
            firstInstance = (uint)scene.InstanceAttributes.Count,
            primitiveType = GeometryPrimitive.Lines,
            RenderState = new GeometryRenderState { Role = role },
            DrawOrderKey = drawOrderKey,
            IsPlanar2D = planar,
        };
        scene.Vertices.Add(new ViewerVertex(new Vec3(startX, startY, z), Vec3.UnitZ));
        scene.Vertices.Add(new ViewerVertex(new Vec3(endX, endY, z), Vec3.UnitZ));
        geometry.vertexCount = 2;
        scene.InstanceAttributes.Add(new InstanceAttribute
        {
            Color = color,
            LineWidth = lineWidth,
            primitiveType = (int)GeometryPrimitive.Lines
        });
        geometry.EntityRanges.Add(new EntityGeometryRange(entity!, 0, 2, 0, 0, drawOrderKey: drawOrderKey, isPlanar2D: planar));
        layer.Drawables.Add(geometry);
    }

    private static byte[] ReadPixel(int x, int y)
    {
        var pixel = new byte[4];
        GL.ReadPixels(x, y, 1, 1, PixelFormat.Rgba, PixelType.UnsignedByte, pixel);
        return pixel;
    }

    private static byte[] ReadPixels(int size)
    {
        var pixels = new byte[size * size * 4];
        GL.ReadPixels(0, 0, size, size, PixelFormat.Rgba, PixelType.UnsignedByte, pixels);
        return pixels;
    }

    private static int InkRowSpan(byte[] pixels)
    {
        const int width = 64;
        const int height = 64;
        var minRow = height;
        var maxRow = -1;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var i = (y * width + x) * 4;
            if (pixels[i] == 33 && pixels[i + 1] == 40 && pixels[i + 2] == 48)
                continue;
            minRow = Math.Min(minRow, y);
            maxRow = Math.Max(maxRow, y);
        }
        return maxRow < minRow ? 0 : maxRow - minRow + 1;
    }

    private static int HorizontalInkSpan(byte[] pixels)
    {
        const int width = 64;
        const int height = 64;
        var minX = width;
        var maxX = -1;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var i = (y * width + x) * 4;
            if (pixels[i] == 33 && pixels[i + 1] == 40 && pixels[i + 2] == 48)
                continue;
            minX = Math.Min(minX, x);
            maxX = Math.Max(maxX, x);
        }
        return maxX < minX ? 0 : maxX - minX + 1;
    }

    private static int CountNonBackground(byte[] pixels)
    {
        var count = 0;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i] != 33 || pixels[i + 1] != 40 || pixels[i + 2] != 48)
                count++;
        }
        return count;
    }

    private static int CountPixelsNear(byte[] pixels, byte red, byte green, byte blue, int tolerance)
    {
        var count = 0;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            if (Math.Abs(pixels[i] - red) <= tolerance &&
                Math.Abs(pixels[i + 1] - green) <= tolerance &&
                Math.Abs(pixels[i + 2] - blue) <= tolerance)
                count++;
        }

        return count;
    }

    private static void AssertPixel(byte[] actual, byte red, byte green, byte blue, string message)
    {
        Assert.True(Math.Abs(actual[0] - red) <= 2 && Math.Abs(actual[1] - green) <= 2 && Math.Abs(actual[2] - blue) <= 2,
            $"{message} Expected RGB ({red}, {green}, {blue}), got ({actual[0]}, {actual[1]}, {actual[2]}).");
    }

    private static void AssertColorNear(byte[] actual, byte red, byte green, byte blue, int tolerance)
    {
        Assert.InRange(Math.Abs(actual[0] - red), 0, tolerance);
        Assert.InRange(Math.Abs(actual[1] - green), 0, tolerance);
        Assert.InRange(Math.Abs(actual[2] - blue), 0, tolerance);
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
            GL.TexImage2D(
                TextureTarget.Texture2D,
                0,
                PixelInternalFormat.Rgba8,
                width,
                height,
                0,
                PixelFormat.Rgba,
                PixelType.UnsignedByte,
                IntPtr.Zero);
            GL.FramebufferTexture2D(
                FramebufferTarget.Framebuffer,
                FramebufferAttachment.ColorAttachment0,
                TextureTarget.Texture2D,
                colorTexture,
                0);

            depthStencil = GL.GenRenderbuffer();
            GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, depthStencil);
            GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.Depth24Stencil8, width, height);
            GL.FramebufferRenderbuffer(
                FramebufferTarget.Framebuffer,
                FramebufferAttachment.DepthStencilAttachment,
                RenderbufferTarget.Renderbuffer,
                depthStencil);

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

        private readonly string className = $"CADViewerControl-{Guid.NewGuid():N}";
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
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not register the hidden WGL test window class.");

            window = CreateWindowEx(0, className, "", 0x80000000, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
            if (window == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create the hidden WGL test window.");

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
                throw CreateWglInitializationException(UseSystemPixelFormats ? "ChoosePixelFormat" : "wglChoosePixelFormat", format);

            var formatSet = UseSystemPixelFormats
                ? SetPixelFormat(deviceContext, format, ref pixelFormat)
                : WglSetPixelFormat(deviceContext, format, ref pixelFormat);
            if (!formatSet)
                throw CreateWglInitializationException(UseSystemPixelFormats ? "SetPixelFormat" : "wglSetPixelFormat", format);

            var legacyContext = WglCreateContext(deviceContext);
            if (legacyContext == IntPtr.Zero)
                throw CreateWglInitializationException("wglCreateContext", format);
            if (!WglMakeCurrent(deviceContext, legacyContext))
                throw CreateWglInitializationException("wglMakeCurrent for the WGL extension bootstrap context", format);

            var createContextAddress = ResolveWglAddress("wglCreateContextAttribsARB");
            if (createContextAddress == IntPtr.Zero)
                throw new InvalidOperationException("The installed OpenGL driver does not expose WGL_ARB_create_context.");

            var createContext = Marshal.GetDelegateForFunctionPointer<CreateContextAttribs>(createContextAddress);
            var attributes = new[]
            {
                WglContextMajorVersion, 4,
                WglContextMinorVersion, 5,
                WglContextProfileMask, WglContextCoreProfileBit,
                0,
            };
            renderContext = createContext(deviceContext, IntPtr.Zero, attributes);
            WglMakeCurrent(IntPtr.Zero, IntPtr.Zero);
            WglDeleteContext(legacyContext);
            if (renderContext == IntPtr.Zero)
                throw CreateWglInitializationException("wglCreateContextAttribsARB for the OpenGL 4.5 core context", format);
            if (!WglMakeCurrent(deviceContext, renderContext))
                throw CreateWglInitializationException("wglMakeCurrent for the OpenGL 4.5 core context", format);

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

        private static Win32Exception CreateWglInitializationException(string operation, int pixelFormat)
        {
            var errorCode = Marshal.GetLastWin32Error();
            var error = new Win32Exception(errorCode);
            return new Win32Exception(
                errorCode,
                $"{operation} failed with Win32 error {errorCode} ({error.Message}); pixel format {pixelFormat}; opengl32.dll: {OpenGlModulePath}.");
        }

        private static string GetModulePath(IntPtr module)
        {
            var path = new System.Text.StringBuilder(512);
            var length = GetModuleFileName(module, path, (uint)path.Capacity);
            if (length == 0)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not get the path of the loaded OpenGL library.");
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
        private static extern IntPtr CreateWindowEx(
            uint extendedStyle,
            string className,
            string windowName,
            uint style,
            int x,
            int y,
            int width,
            int height,
            IntPtr parent,
            IntPtr menu,
            IntPtr instance,
            IntPtr parameter);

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
