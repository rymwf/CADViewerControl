// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Globalization;
using System.IO;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Objects;
using ACadSharp.Tables;
using CadViewer3D;
using CadViewer3D.Load;
using CadViewer3D.Mathematics;
using CadViewer3D.Scene;
using CSMath;
using Xunit;
using DxfHatch = ACadSharp.Entities.Hatch;
using DxfPattern = ACadSharp.Entities.HatchPattern;
using Scene = CadViewer3D.Scene.Scene;

namespace CADViewerControl.Tests;

public sealed class Batch2LoaderAndGeometryRegressionTests
{
    [Fact]
    public void ResolvePathBlocksUncTraversalAndMalformedPaths()
    {
        using var tempDir = new TempDir();
        Assert.Null(DXFLoader.ResolvePath(tempDir.Path, @"\\attacker\share\evil.png"));
        Assert.Null(DXFLoader.ResolvePath(tempDir.Path, "//attacker/share/evil.png"));
        Assert.Null(DXFLoader.ResolvePath(tempDir.Path, @"..\..\Windows\System32\drivers\etc\hosts"));
        Assert.Null(DXFLoader.ResolvePath(tempDir.Path, "bad\0path.png"));
        Assert.Null(DXFLoader.ResolvePath(tempDir.Path, "   "));

        var valid = Path.Combine(tempDir.Path, "ok.png");
        File.WriteAllBytes(valid, [1, 2, 3]);
        Assert.Equal(Path.GetFullPath(valid), DXFLoader.ResolvePath(tempDir.Path, "ok.png"));
        Assert.Equal(Path.GetFullPath(valid), DXFLoader.ResolvePath(tempDir.Path, @"C:\missing\dir\ok.png"));
    }

    [Fact]
    public void InsertGetTransformAppliesBasePointBeforeScaleAndRotation()
    {
        var block = new BlockRecord("BasePtBlock");
        block.BlockEntity.BasePoint = new XYZ(10, 0, 0);
        var insert = new Insert(block)
        {
            InsertPoint = new XYZ(100, 200, 0),
            Rotation = Math.PI / 2.0,
            XScale = 2.0,
            YScale = 3.0,
            ZScale = 1.0
        };

        var mapped = insert.GetTransform().ApplyTransform(new XYZ(10, 0, 0));
        Assert.InRange(mapped.X, 99.999, 100.001);
        Assert.InRange(mapped.Y, 199.999, 200.001);

        var mappedOffset = insert.GetTransform().ApplyTransform(new XYZ(15, 0, 0));
        // (15-10, 0) * scale(2,3) = (10, 0) -> rot 90 deg = (0, 10) -> + (100, 200) = (100, 210)
        Assert.InRange(mappedOffset.X, 99.999, 100.001);
        Assert.InRange(mappedOffset.Y, 209.999, 210.001);
    }

    [Fact]
    public void EllipseApplyTransformHandlesRotationTranslationAndNonUniformScale()
    {
        var ellipse = new Ellipse
        {
            Center = new XYZ(0, 0, 0),
            MajorAxisEndPoint = new XYZ(10, 0, 0),
            RadiusRatio = 0.5,
            Normal = XYZ.AxisZ
        };
        var t = new CSMath.Transform(
            CSMath.Transform.CreateTranslation(new XYZ(50, 60, 0)).Matrix
            * CSMath.Transform.CreateRotation(XYZ.AxisZ, Math.PI / 2.0).Matrix
            * CSMath.Transform.CreateScaling(new XYZ(1, 4, 1)).Matrix);
        ellipse.ApplyTransform(t);

        Assert.InRange(ellipse.Center.X, 49.999, 50.001);
        Assert.InRange(ellipse.Center.Y, 59.999, 60.001);
        // Local (10,0)->(10,0)->(0,10); local (0,5)->(0,20)->(-20,0).
        // New major axis length must be 20, minor 10 => ratio = 0.5.
        var majorLen = Math.Sqrt(
            ellipse.MajorAxisEndPoint.X * ellipse.MajorAxisEndPoint.X +
            ellipse.MajorAxisEndPoint.Y * ellipse.MajorAxisEndPoint.Y +
            ellipse.MajorAxisEndPoint.Z * ellipse.MajorAxisEndPoint.Z);
        Assert.InRange(majorLen, 19.999, 20.001);
        Assert.InRange(ellipse.RadiusRatio, 0.499, 0.501);
    }

    [Fact]
    public void BinaryDxfPreservesLightingUnitsVPortVisualStyleAndXClip()
    {
        using var tempDir = new TempDir();
        var path = Path.Combine(tempDir.Path, "bin_meta.dxf");
        var doc = new CadDocument();
        doc.Header.LightingUnits = 2;

        var vport = doc.VPorts.First(v => v.Name.Equals(VPort.DefaultName, StringComparison.OrdinalIgnoreCase));
        var visualStyle = new ACadSharp.Objects.VisualStyle("Hidden") { Type = 6 };
        doc.RootDictionary.TryGetEntry("ACAD_VISUALSTYLE", out CadDictionary vsDict);
        if (vsDict == null)
        {
            vsDict = new CadDictionary("ACAD_VISUALSTYLE");
            doc.RootDictionary.Add(vsDict);
        }
        vsDict.Add(visualStyle);
        vport.VisualStyle = visualStyle;

        var block = new BlockRecord("BinClipped");
        block.Entities.Add(new Line(new XYZ(0, 5, 0), new XYZ(20, 5, 0)));
        doc.BlockRecords.Add(block);
        var insert = new Insert(block) { InsertPoint = XYZ.Zero };
        var dict = insert.CreateExtendedDictionary();
        var filterDict = new CadDictionary("ACAD_FILTER");
        dict.Add(filterDict);
        var sf = new SpatialFilter(SpatialFilter.SpatialFilterEntryName)
        {
            DisplayBoundary = true,
            Normal = XYZ.AxisZ,
            Origin = XYZ.Zero,
            InverseInsertTransform = CSMath.Matrix4.Identity
        };
        sf.BoundaryPoints.Add(new XY(4, 0));
        sf.BoundaryPoints.Add(new XY(12, 10));
        filterDict.Add(sf);
        doc.Entities.Add(insert);

        DxfWriter.Write(path, doc, binary: true);

        var readDoc = DxfReader.Read(path);
        Assert.True(readDoc.Header.HasLightingUnits);
        Assert.Equal(2, readDoc.Header.LightingUnits);

        var readVport = readDoc.VPorts.First(v => v.Name.Equals(VPort.DefaultName, StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(readVport.VisualStyle);
        Assert.Equal(CadViewer3D.VisualStyle.Hidden, DxfVisualStyleResolver.Resolve(readDoc));

        var xclips = XClipConversion.ReadXClipFilters(readDoc, CancellationToken.None);
        Assert.NotEmpty(xclips);
    }

    [Fact]
    public void TopLevelByBlockLinetypeResolvesToContinuousInsteadOfLayerLinetype()
    {
        var layer = new ACadSharp.Tables.Layer("DASHED_LAYER") { LineType = new ACadSharp.Tables.LineType("DASHED") };
        var line = new Line { Layer = layer, LineType = ACadSharp.Tables.LineType.ByBlock };
        var resolved = StyleResolver.ResolveLinetype(line);
        Assert.Equal(ACadSharp.Tables.LineType.Continuous.Name, resolved?.Name);
    }

    [Fact]
    public void SolidTwoTriangleWindingIsConsistentPositiveZ()
    {
        using var tempDir = new TempDir();
        var path = Path.Combine(tempDir.Path, "solid_winding.dxf");
        var doc = new CadDocument();
        doc.Entities.Add(new Solid
        {
            FirstCorner = new XYZ(0, 0, 0),
            SecondCorner = new XYZ(10, 0, 0),
            ThirdCorner = new XYZ(0, 10, 0),
            FourthCorner = new XYZ(10, 10, 0)
        });
        DxfWriter.Write(path, doc);

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        var mesh = Assert.Single(scene.Layers.SelectMany(l => l.Drawables), m => m.primitiveType == GeometryPrimitive.Triangles);
        Assert.Equal(6u, mesh.vertexCount);
        var n0 = Vec3.Cross(
            scene.Vertices[mesh.vertexOffset + 1].Position - scene.Vertices[mesh.vertexOffset].Position,
            scene.Vertices[mesh.vertexOffset + 2].Position - scene.Vertices[mesh.vertexOffset].Position);
        var n1 = Vec3.Cross(
            scene.Vertices[mesh.vertexOffset + 4].Position - scene.Vertices[mesh.vertexOffset + 3].Position,
            scene.Vertices[mesh.vertexOffset + 5].Position - scene.Vertices[mesh.vertexOffset + 3].Position);
        Assert.True(n0.Z > 0f && n1.Z > 0f, $"Expected consistent +Z winding, got n0.Z={n0.Z}, n1.Z={n1.Z}");
    }

    [Fact]
    public void LargeCoordinatePatternHatchClipsAccuratelyInDoublePrecision()
    {
        using var tempDir = new TempDir();
        var path = Path.Combine(tempDir.Path, "utm_hatch.dxf");
        var doc = new CadDocument();
        var originX = 500000.0;
        var originY = 4500000.0;
        var poly = new DxfHatch.BoundaryPath.Polyline
        {
            IsClosed = true
        };
        poly.Vertices.Add(new XYZ(originX, originY, 0));
        poly.Vertices.Add(new XYZ(originX + 10, originY, 0));
        poly.Vertices.Add(new XYZ(originX + 10, originY + 10, 0));
        poly.Vertices.Add(new XYZ(originX, originY + 10, 0));
        var bp = new DxfHatch.BoundaryPath();
        bp.Edges.Add(poly);

        var hatch = new DxfHatch
        {
            IsSolid = false,
            Pattern = new DxfPattern("UTM_LINES"),
            PatternType = HatchPatternType.UserDefined,
            PatternScale = 1,
            Paths = [bp]
        };
        hatch.Pattern.Lines.Add(new DxfPattern.Line
        {
            BasePoint = new XY(originX, originY + 0.5),
            Offset = new XY(0, 2)
        });
        doc.Entities.Add(hatch);
        DxfWriter.Write(path, doc);

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.Empty(outcome.Result.Issues);
        var lineMesh = Assert.Single(scene.Layers.SelectMany(l => l.Drawables), m => m.primitiveType == GeometryPrimitive.Lines);
        Assert.Equal(10u, lineMesh.vertexCount); // 5 horizontal lines at y + 0.5, 2.5, 4.5, 6.5, 8.5
    }

    [Fact]
    public void XRefInsertReportsMissingExternalResourceAndMinsertDoesNotDuplicateIssues()
    {
        using var tempDir = new TempDir();
        var path = Path.Combine(tempDir.Path, "xref_minsert.dxf");
        var doc = new CadDocument();

        var xref = new BlockRecord("ExternalPlan");
        xref.Flags |= ACadSharp.Blocks.BlockTypeFlags.XRef;
        xref.BlockEntity.XRefPath = "missing_plan.dwg";
        doc.BlockRecords.Add(xref);
        doc.Entities.Add(new Insert(xref));

        var badBlock = new BlockRecord("BadMinsert");
        var missingPoly = new DxfHatch.BoundaryPath.Polyline { IsClosed = true };
        missingPoly.Vertices.Add(new XYZ(0, 0, 0));
        missingPoly.Vertices.Add(new XYZ(5, 0, 0));
        missingPoly.Vertices.Add(new XYZ(5, 5, 0));
        missingPoly.Vertices.Add(new XYZ(0, 5, 0));
        var missingBp = new DxfHatch.BoundaryPath();
        missingBp.Edges.Add(missingPoly);
        badBlock.Entities.Add(new DxfHatch
        {
            IsSolid = false,
            Pattern = new DxfPattern("MISSING_PAT"),
            PatternType = HatchPatternType.Predefined,
            PatternScale = 1,
            Paths = [missingBp]
        });
        doc.BlockRecords.Add(badBlock);
        doc.Entities.Add(new Insert(badBlock) { RowCount = 2, ColumnCount = 3, RowSpacing = 10, ColumnSpacing = 10 });

        DxfWriter.Write(path, doc);

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.Contains(outcome.Result.Issues, i => i.Kind == DxfLoadIssueKind.MissingExternalResource && i.Message.Contains("ExternalPlan"));
        Assert.Single(outcome.Result.Issues, i => i.EntityType == "HATCH");
    }

    [Fact]
    public void RasterImageWithShowImageDisabledSkipsFillMesh()
    {
        using var tempDir = new TempDir();
        var path = Path.Combine(tempDir.Path, "hidden_image.dxf");
        var doc = new CadDocument();
        var def = new ImageDefinition { Name = "img", FileName = "missing.png", Size = new XY(10, 10) };
        var image = new RasterImage(def)
        {
            InsertPoint = XYZ.Zero,
            UVector = XYZ.AxisX,
            VVector = XYZ.AxisY,
            Size = new XY(10, 10),
            Flags = ImageDisplayFlags.None
        };
        doc.Entities.Add(image);
        DxfWriter.Write(path, doc);

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.DoesNotContain(scene.Layers.SelectMany(l => l.Drawables), m => m.RenderState.Role == GeometryRenderRole.RasterImage);
    }

    [Fact]
    public void MeshEdgeBuilderTreatsSplitNormalSeamAsInteriorEdge()
    {
        using var scene = new Scene();
        var layer = new CadViewer3D.Scene.Layer("0");
        scene.Layers.Add(layer);

        // Two coplanar triangles sharing edge (1,0,0)-(0,1,0) via split vertex indices (1,2) vs (3,4)
        scene.Vertices.Add(new CadViewer3D.Scene.Vertex(new Vec3(0, 0, 0), Vec3.UnitZ));
        scene.Vertices.Add(new CadViewer3D.Scene.Vertex(new Vec3(1, 0, 0), Vec3.UnitZ));
        scene.Vertices.Add(new CadViewer3D.Scene.Vertex(new Vec3(0, 1, 0), Vec3.UnitZ));
        scene.Vertices.Add(new CadViewer3D.Scene.Vertex(new Vec3(1, 0, 0), new Vec3(0, 0, 1)));
        scene.Vertices.Add(new CadViewer3D.Scene.Vertex(new Vec3(0, 1, 0), new Vec3(0, 0, 1)));
        scene.Vertices.Add(new CadViewer3D.Scene.Vertex(new Vec3(1, 1, 0), Vec3.UnitZ));
        scene.Indices.AddRange([0, 1, 2, 3, 5, 4]);

        var mesh = new SceneGeometry
        {
            vertexOffset = 0,
            vertexCount = 6,
            firstIndex = 0,
            indexCount = 6,
            primitiveType = GeometryPrimitive.Triangles,
            RenderState = new GeometryRenderState
            {
                Role = GeometryRenderRole.SurfaceMeshFill,
                EdgePolicy = GeometryEdgePolicy.Generate
            }
        };
        layer.Drawables.Add(mesh);

        MeshEdgeBuilder.BuildAll(scene);
        // The shared coplanar diagonal should NOT be emitted as a facet/silhouette boundary edge.
        Assert.True(mesh.silhouetteEdgeIndexCount == 8, $"Expected 4 outer boundary edges (8 indices), got {mesh.silhouetteEdgeIndexCount}");
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("CADViewer_Batch2_").FullName;

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch { }
        }
    }
}
