// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Globalization;
using System.IO;
using System.Text;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CadViewer3D;
using CadViewer3D.Camera;
using CadViewer3D.Load;
using CadViewer3D.Mathematics;
using CadViewer3D.Render.Passes;
using CadViewer3D.Scene;
using CSMath;
using Xunit;
using Scene = CadViewer3D.Scene.Scene;

namespace CADViewerControl.Tests;

public sealed class Batch1CriticalRegressionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CyclicInsertReportsConversionFailedWithoutStackOverflow(bool withAttribute)
    {
        using var tempDir = new TempDir();
        var path = Path.Combine(tempDir.Path, $"cyclic_{(withAttribute ? "attr" : "plain")}.dxf");
        var doc = new CadDocument();

        var blockA = new BlockRecord("BlockA");
        var blockB = new BlockRecord("BlockB");
        doc.BlockRecords.Add(blockA);
        doc.BlockRecords.Add(blockB);

        if (withAttribute)
            blockA.Entities.Add(new AttributeDefinition { Tag = "TAG", Value = "V", Height = 1 });

        blockA.Entities.Add(new Insert(blockB));
        blockB.Entities.Add(new Insert(blockA));
        doc.Entities.Add(new Insert(blockA));

        DxfWriter.Write(path, doc);

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.Contains(
            outcome.Result.Issues,
            issue => issue.Kind == DxfLoadIssueKind.ConversionFailed &&
                     issue.Message.Contains("cyclic", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void SelfReferencingInsertReportsConversionFailedWithoutStackOverflow()
    {
        using var tempDir = new TempDir();
        var path = Path.Combine(tempDir.Path, "self_cyclic.dxf");
        var doc = new CadDocument();

        var self = new BlockRecord("SelfBlock");
        doc.BlockRecords.Add(self);
        self.Entities.Add(new Line(XYZ.Zero, new XYZ(10, 0, 0)));
        self.Entities.Add(new Insert(self) { InsertPoint = new XYZ(2, 0, 0) });
        doc.Entities.Add(new Insert(self));

        DxfWriter.Write(path, doc);

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.Contains(
            outcome.Result.Issues,
            issue => issue.Kind == DxfLoadIssueKind.ConversionFailed &&
                     issue.Message.Contains("cyclic", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ExplodedXClipWithTranslationRotationClipsInLocalSpaceAndPreservesSingleRangeAndBackfaceWinding()
    {
        using var tempDir = new TempDir();
        var path = Path.Combine(tempDir.Path, "exploded_xclip.dxf");
        var doc = new CadDocument();

        var block = new BlockRecord("ClippedWithAttr");
        doc.BlockRecords.Add(block);
        block.Entities.Add(new AttributeDefinition { Tag = "LBL", Value = "X", Height = 1 });
        // -Z facing solid/3dface covering local [0, 20] x [0, 20]
        block.Entities.Add(new Face3D
        {
            FirstCorner = new XYZ(0, 0, 0),
            SecondCorner = new XYZ(0, 20, 0),
            ThirdCorner = new XYZ(20, 20, 0),
            FourthCorner = new XYZ(20, 0, 0)
        });
        // Line spanning local [0, 20] at y=5
        block.Entities.Add(new Line(new XYZ(0, 5, 0), new XYZ(20, 5, 0)));

        var insert = new Insert(block)
        {
            InsertPoint = new XYZ(100, 50, 0),
            Rotation = Math.PI / 2.0
        };
        doc.Entities.Add(insert);
        DxfWriter.Write(path, doc);

        var insertHandle = insert.Handle.ToString("X", CultureInfo.InvariantCulture);
        AttachSpatialFilter(path, insertHandle, new XY(2, 2), new XY(10, 10));

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.Empty(outcome.Result.Issues);

        var clippedMeshes = scene.Layers
            .SelectMany(l => l.Drawables)
            .Where(m => m.EntityRanges.Any(r => r.Entity.Handle == insertHandle))
            .ToArray();
        Assert.NotEmpty(clippedMeshes);
        foreach (var mesh in clippedMeshes)
        {
            Assert.Single(mesh.EntityRanges);
            Assert.Equal(mesh.DrawOrderKey, mesh.EntityRanges[0].DrawOrderKey);
            Assert.Equal(mesh.IsPlanar2D, mesh.EntityRanges[0].IsPlanar2D);
        }

        // Local [2, 10] x [2, 10] rotated +90 deg and translated by (100, 50)
        // maps to world [90, 98] x [52, 60].
        var faceMesh = Assert.Single(clippedMeshes, m => m.primitiveType == GeometryPrimitive.Triangles);
        var triVerts = Enumerable.Range(faceMesh.vertexOffset, (int)faceMesh.vertexCount)
            .Select(i => scene.Vertices[i].Position)
            .ToArray();
        Assert.NotEmpty(triVerts);
        Assert.InRange(triVerts.Min(p => p.X), 89.9f, 90.1f);
        Assert.InRange(triVerts.Max(p => p.X), 97.9f, 98.1f);
        Assert.InRange(triVerts.Min(p => p.Y), 51.9f, 52.1f);
        Assert.InRange(triVerts.Max(p => p.Y), 59.9f, 60.1f);

        // Preserve -Z winding of the source Face3D after clipping.
        var cross = Vec3.Cross(triVerts[1] - triVerts[0], triVerts[2] - triVerts[0]);
        Assert.True(cross.Z < 0f, $"Expected -Z winding after clipping, got Z={cross.Z}");
    }

    [Fact]
    public void RollbackEntityEvictsStaleTextureCacheIndices()
    {
        using var scene = new Scene();
        var context = new LoadContext(
            Directory.GetCurrentDirectory(),
            [],
            new HatchPatternCatalog(Directory.GetCurrentDirectory(), [], CancellationToken.None),
            new FontCatalog(Directory.GetCurrentDirectory(), null, []));

        scene.ImageTextures.Add(new SceneImageTexture(1, 1, [255, 0, 0, 255]));
        scene.ImageTextures.Add(new SceneImageTexture(1, 1, [0, 255, 0, 255]));

        var validMatKey = new MaterialTextureCacheKey("a.png", null, 255, 255);
        var staleMatKey = new MaterialTextureCacheKey("b.png", null, 255, 255);
        context.MaterialTextureCache[validMatKey] = 0;
        context.MaterialTextureCache[staleMatKey] = 1;

        var validGradKey = new HatchGradientTextureKey("LINEAR", 0xFF0000FFu, 0xFFFF0000u, false, 0.5, 0.5, 0, 1);
        var staleGradKey = new HatchGradientTextureKey("LINEAR", 0xFF00FF00u, 0xFFFF0000u, false, 0.5, 0.5, 0, 1);
        context.HatchGradientTextureIndexes[validGradKey] = 0;
        context.HatchGradientTextureIndexes[staleGradKey] = 1;

        GeometryWriter.RollbackEntity(scene, 0, 0, 0, textureCount: 1, [], [], context);

        Assert.Single(scene.ImageTextures);
        Assert.Equal(0, context.MaterialTextureCache[validMatKey]);
        Assert.False(context.MaterialTextureCache.ContainsKey(staleMatKey));
        Assert.Equal(0, context.HatchGradientTextureIndexes[validGradKey]);
        Assert.False(context.HatchGradientTextureIndexes.ContainsKey(staleGradKey));
    }

    [Fact]
    public void MTextCustomBackgroundMaskUsesAnnotationFillAndSurvivesWipeoutColorUpdate()
    {
        using var tempDir = new TempDir();
        var path = Path.Combine(tempDir.Path, "mtext_mask.dxf");
        var doc = new CadDocument();

        var customMask = new MText
        {
            Value = "CUSTOM",
            Height = 10,
            InsertPoint = new XYZ(0, 0, 0),
            BackgroundFillFlags = BackgroundFillFlags.UseBackgroundFillColor,
            BackgroundColor = new ACadSharp.Color(10, 120, 240),
            BackgroundScale = 1.5
        };
        var windowMask = new MText
        {
            Value = "WINDOW",
            Height = 10,
            InsertPoint = new XYZ(0, 50, 0),
            BackgroundFillFlags = BackgroundFillFlags.UseDrawingWindowColor,
            BackgroundScale = 1.5
        };
        doc.Entities.Add(customMask);
        doc.Entities.Add(windowMask);
        DxfWriter.Write(path, doc);

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.Empty(outcome.Result.Issues);

        var customHandle = customMask.Handle.ToString("X", CultureInfo.InvariantCulture);
        var windowHandle = windowMask.Handle.ToString("X", CultureInfo.InvariantCulture);

        var customFillMesh = Assert.Single(
            scene.Layers.SelectMany(l => l.Drawables),
            m => m.primitiveType == GeometryPrimitive.Triangles &&
                 m.EntityRanges.Any(r => r.Entity.Handle == customHandle) &&
                 m.RenderState.Role == GeometryRenderRole.AnnotationFill);
        var windowFillMesh = Assert.Single(
            scene.Layers.SelectMany(l => l.Drawables),
            m => m.primitiveType == GeometryPrimitive.Triangles &&
                 m.EntityRanges.Any(r => r.Entity.Handle == windowHandle) &&
                 m.RenderState.Role == GeometryRenderRole.Wipeout);

        var expectedCustomColor = Common.PackUnorm4x8(10, 120, 240, 255);
        Assert.Equal(expectedCustomColor, scene.InstanceAttributes[(int)customFillMesh.firstInstance].Color);

        var runtimeBg = Common.PackUnorm4x8(33, 44, 55, 255);
        WipeoutPass.UpdateWipeoutInstanceColors(scene, runtimeBg);

        Assert.Equal(expectedCustomColor, scene.InstanceAttributes[(int)customFillMesh.firstInstance].Color);
        Assert.Equal(runtimeBg, scene.InstanceAttributes[(int)windowFillMesh.firstInstance].Color);
    }

    [Fact]
    public void OrthoLeftMouseDownDoesNotStartDragOrCauseHoverOrbitInPerspective()
    {
        var camera = new Camera { IsOrtho = true };
        var controller = new CameraController(camera);
        var initialRotation = camera.ParentTransform.Rotation;

        controller.OnMouseLeftButtonDown(new System.Windows.Point(10, 10));
        Assert.False(controller.IsDragging);

        camera.IsOrtho = false;
        controller.OnMouseMove(new System.Windows.Point(120, 80));
        Assert.Equal(initialRotation, camera.ParentTransform.Rotation);
    }

    [Fact]
    public void ShxShapeFileSupportsUnnamedSubshapeAndBulgeMinus128()
    {
        // Shape 100: unnamed helper subshape drawing a vector east (len=2, dir=0).
        // Shape 1: named "TEST" calling subshape 100 (code 7, 100) then bulge arc with bulge = -128 (0x80).
        byte[] shape100Cmds = [0x20, 0x00];
        byte[] shape1Cmds = [7, 100, 12, 4, 0, 0x80, 0x00];
        var shxBytes = BuildShapeFile(
        [
            (1, "TEST", shape1Cmds),
            (100, "", shape100Cmds)
        ]);

        using var ms = new MemoryStream(shxBytes);
        Assert.True(ShxShapeFile.TryLoad(ms, out var shapeFile));
        Assert.NotNull(shapeFile);
        Assert.True(shapeFile!.TryGetShapeNumber("TEST", out var testNum));
        Assert.Equal(1, testNum);
        Assert.True(shapeFile.TryRender(testNum, out var strokes));
        Assert.NotEmpty(strokes);
    }

    [Fact]
    public void PipelineCameraUniformBlocksAllUseStd140Layout()
    {
        var repoRoot = FindRepoRoot();
        var pipelinePath = Path.Combine(repoRoot, "CADViewerControl", "Render", "Pipeline.cs");
        var lines = File.ReadAllLines(pipelinePath);
        var uboLines = lines.Where(l => l.Contains("uniform UBOCamera", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(uboLines);
        Assert.All(uboLines, line => Assert.Contains("std140", line, StringComparison.Ordinal));
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "CADViewerControl.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate CADViewerControl.sln");
    }

    private static byte[] BuildShapeFile((ushort ShapeNumber, string Name, byte[] Commands)[] shapes)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write("AutoCAD-86 shapes 1.1\r\n\x1A"u8);
        writer.Write(shapes.Min(s => s.ShapeNumber));
        writer.Write(shapes.Max(s => s.ShapeNumber));
        writer.Write((ushort)shapes.Length);
        foreach (var (number, name, commands) in shapes)
        {
            writer.Write(number);
            writer.Write((ushort)(name.Length + 1 + commands.Length));
        }
        foreach (var (_, name, commands) in shapes)
        {
            writer.Write(Encoding.ASCII.GetBytes(name));
            writer.Write((byte)0);
            writer.Write(commands);
        }
        writer.Flush();
        return stream.ToArray();
    }

    private static void AttachSpatialFilter(string path, string insertHandle, XY clipMin, XY clipMax)
    {
        var rawLines = File.ReadAllLines(path).ToList();
        var insertIdx = -1;
        for (var i = 0; i < rawLines.Count - 4; i++)
        {
            if (rawLines[i].Trim() == "0" &&
                rawLines[i + 1].Trim() == "INSERT" &&
                rawLines[i + 2].Trim() == "5" &&
                string.Equals(rawLines[i + 3].Trim(), insertHandle, StringComparison.OrdinalIgnoreCase))
            {
                insertIdx = i;
                break;
            }
        }
        Assert.True(insertIdx >= 0);
        rawLines.InsertRange(insertIdx + 4, ["102", "{ACAD_XDICTIONARY", "360", "F000", "102", "}"]);

        var objectsEnd = rawLines.FindLastIndex(l => l.Trim() == "ENDSEC");
        Assert.True(objectsEnd > 0);
        var filterRecords = new List<string>
        {
            "  0", "DICTIONARY", "  5", "F000", "330", insertHandle, "100", "AcDbDictionary", "281", "1", "  3", "ACAD_FILTER", "360", "F001",
            "  0", "DICTIONARY", "  5", "F001", "330", "F000", "100", "AcDbDictionary", "281", "1", "  3", "SPATIAL", "360", "F002",
            "  0", "SPATIAL_FILTER", "  5", "F002", "330", "F001", "100", "AcDbFilter", "100", "AcDbSpatialFilter",
            " 70", "2",
            " 10", clipMin.X.ToString(CultureInfo.InvariantCulture), " 20", clipMin.Y.ToString(CultureInfo.InvariantCulture),
            " 10", clipMax.X.ToString(CultureInfo.InvariantCulture), " 20", clipMax.Y.ToString(CultureInfo.InvariantCulture),
            "210", "0", "220", "0", "230", "1",
            " 11", "0", " 21", "0", " 31", "0",
            " 71", "1", " 72", "0", " 73", "0",
            " 40", "1", " 40", "0", " 40", "0", " 40", "0",
            " 40", "0", " 40", "1", " 40", "0", " 40", "0",
            " 40", "0", " 40", "0", " 40", "1", " 40", "0",
            " 40", "1", " 40", "0", " 40", "0", " 40", "0",
            " 40", "0", " 40", "1", " 40", "0", " 40", "0",
            " 40", "0", " 40", "0", " 40", "1", " 40", "0"
        };
        rawLines.InsertRange(objectsEnd - 1, filterRecords);
        File.WriteAllText(path, string.Join("\r\n", rawLines), new UTF8Encoding(false));
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("CADViewer_Batch1_").FullName;

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch { }
        }
    }
}
