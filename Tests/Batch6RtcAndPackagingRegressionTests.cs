// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Objects;
using ACadSharp.Tables;
using CSMath;
using CadViewer3D;
using CadViewer3D.Camera;
using CadViewer3D.Load;
using CadViewer3D.Mathematics;
using CadViewer3D.Render;
using CadViewer3D.Render.VisualStyles;
using CadViewer3D.Scene;
using OpenTK.Mathematics;
using Xunit;
using ViewerControl = CadViewer3D.CADViewerControl;

namespace CADViewerControl.Tests;

public sealed class Batch6RtcAndPackagingRegressionTests
{
    [Fact]
    public void LargeCoordinateDrawingRebasesWithSubMillimeterPrecisionAndPreservesWorldProperties()
    {
        const double baseX = 50_000_000.0;
        const double baseY = 30_000_000.0;
        const double baseZ = 100.0;

        var doc = new CadDocument(ACadVersion.AC1027);
        var line = new Line(
            new XYZ(baseX, baseY, baseZ),
            new XYZ(baseX + 0.25, baseY + 0.5, baseZ));
        doc.Entities.Add(line);

        var circle = new Circle
        {
            Center = new XYZ(baseX + 5.0, baseY + 2.0, baseZ),
            Radius = 1.5
        };
        doc.Entities.Add(circle);

        var poly = new LwPolyline { Elevation = baseZ, IsClosed = true };
        poly.Vertices.Add(new LwPolyline.Vertex(new XY(baseX + 10.0, baseY)));
        poly.Vertices.Add(new LwPolyline.Vertex(new XY(baseX + 12.0, baseY)));
        poly.Vertices.Add(new LwPolyline.Vertex(new XY(baseX + 12.0, baseY + 2.0)));
        poly.Vertices.Add(new LwPolyline.Vertex(new XY(baseX + 10.0, baseY + 2.0)));
        doc.Entities.Add(poly);

        var block = new BlockRecord("RtcBlock");
        block.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(1, 0, 0)));
        doc.BlockRecords.Add(block);
        var insert = new Insert(block)
        {
            InsertPoint = new XYZ(baseX + 20.0, baseY + 3.0, baseZ),
            ColumnCount = 2,
            ColumnSpacing = 2.0,
            RowCount = 1
        };
        doc.Entities.Add(insert);

        var ray = new ACadSharp.Entities.Ray
        {
            StartPoint = new XYZ(baseX, baseY, baseZ),
            Direction = new XYZ(1, 0, 0)
        };
        doc.Entities.Add(ray);

        var vport = doc.VPorts.FirstOrDefault(v =>
            v.Name.Equals(VPort.DefaultName, StringComparison.OrdinalIgnoreCase));
        if (vport == null)
        {
            vport = new VPort(VPort.DefaultName);
            doc.VPorts.Add(vport);
        }
        vport.Target = new XYZ(baseX + 1.0, baseY + 2.0, baseZ);
        vport.ViewHeight = 50.0;
        vport.Direction = XYZ.AxisZ;

        var paperVp = new Viewport
        {
            ActiveStatus = 1,
            Center = new XYZ(100, 100, 0),
            Width = 100,
            Height = 80,
            ViewTarget = new XYZ(baseX + 5.0, baseY + 5.0, baseZ),
            ViewHeight = 40.0,
            ViewDirection = XYZ.AxisZ,
            Status = ViewportStatusFlags.CurrentlyAlwaysEnabled
        };
        doc.PaperSpace.Entities.Add(paperVp);

        var path = Path.Combine(Path.GetTempPath(), $"b6-rtc-{Guid.NewGuid():N}.dxf");
        try
        {
            DxfWriter.Write(path, doc);
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<Scene>(outcome.Scene);

            Assert.True(scene.HasOriginOffset);
            Assert.InRange(scene.OriginOffset.X, baseX - 100.0, baseX + 100.0);
            Assert.InRange(scene.OriginOffset.Y, baseY - 100.0, baseY + 100.0);

            // Rebased scene vertices must remain close to the origin with exact relative spacing.
            Assert.True(MathF.Abs(scene.AABB.Center().X) < 200f);
            Assert.True(MathF.Abs(scene.AABB.Center().Y) < 200f);

            var lineEntity = Assert.Single(scene.Entities, e => e.EntityType == "Line");
            var lineRange = Assert.Single(lineEntity.GeometryRanges);
            Assert.Equal(0.25f, lineRange.Bounds.Size().X, 4);
            Assert.Equal(0.50f, lineRange.Bounds.Size().Y, 4);

            // Source property strings preserve original double-precision world coordinates.
            Assert.Contains(lineEntity.Properties, p => p.Name == "StartPoint" && p.Value.Contains("5E+07"));
            Assert.Contains(lineEntity.Properties, p => p.Name == "Length" && p.Value.StartsWith("0.559017", StringComparison.Ordinal));

            // Ray direction must remain unit-length (never shifted by OriginOffset).
            var rayMesh = Assert.Single(
                scene.Layers.SelectMany(l => l.Drawables),
                g => g.InfiniteLine.HasValue);
            Assert.Equal(1f, rayMesh.InfiniteLine!.Value.Direction.Length, 4);
            Assert.Equal(1f, rayMesh.InfiniteLine!.Value.Direction.X, 4);

            // Active viewport target is rebased cleanly relative to OriginOffset.
            Assert.NotNull(outcome.ActiveViewport);
            Assert.Equal((float)(baseX + 1.0 - scene.OriginOffset.X), outcome.ActiveViewport!.TargetX, 3);
            Assert.Equal((float)(baseY + 2.0 - scene.OriginOffset.Y), outcome.ActiveViewport!.TargetY, 3);

            // Paper-space viewport target is rebased cleanly relative to OriginOffset.
            var layout = Assert.Single(outcome.Layouts!);
            var vp = Assert.Single(layout.Viewports);
            Assert.Equal((float)(baseX + 5.0 - scene.OriginOffset.X), vp.TargetX, 3);
            Assert.Equal((float)(baseY + 5.0 - scene.OriginOffset.Y), vp.TargetY, 3);

            // Picking at the rebased line midpoint succeeds.
            var mid = lineRange.Bounds.Center();
            var picked = scene.TryPickEntity(
                new Vec3(mid.X, mid.Y, mid.Z + 10f),
                new Vec3(0, 0, -1),
                _ => 0.05f,
                out var pickedId);
            Assert.True(picked);
            Assert.Equal(lineEntity.Id, pickedId);

            // Insert template array spans 3 units horizontally (1 unit line + 2 unit spacing).
            var insertEntity = Assert.Single(scene.Entities, e => e.EntityType == "Insert");
            Assert.Equal(3.0f, insertEntity.AABB.Size().X, 3);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void SmallCoordinateDrawingKeepsZeroOriginOffset()
    {
        var doc = new CadDocument(ACadVersion.AC1027);
        doc.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(100, 50, 0)));
        var path = Path.Combine(Path.GetTempPath(), $"b6-small-{Guid.NewGuid():N}.dxf");
        try
        {
            DxfWriter.Write(path, doc);
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<Scene>(outcome.Scene);
            Assert.False(scene.HasOriginOffset);
            Assert.Equal(Vec3d.Zero, scene.OriginOffset);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void MoveToPointDoubleSubtractsSceneOriginOffsetInModelSpace()
    {
        RunOnSta(() =>
        {
            var viewer = new ViewerControl();
            var scene = GetPrivateField<Scene>(viewer, "testScene");
            scene.OriginOffset = new Vec3d(50_000_000.0, 30_000_000.0, 10.0);

            viewer.MoveToPoint(50_000_012.5, 30_000_004.25, 13.0);

            var mainCamera = GetPrivateField<CadViewer3D.Camera.Camera>(viewer, "mainCamera");
            Assert.Equal(12.5f, mainCamera.ParentTransform.Translation.X, 4);
            Assert.Equal(4.25f, mainCamera.ParentTransform.Translation.Y, 4);
            Assert.Equal(3.0f, mainCamera.ParentTransform.Translation.Z, 4);
        });
    }

    [Fact]
    public void EntityPropertyCaptureCoversAllMajorEntityTypes()
    {
        void AssertHas(Entity entity, params string[] expectedNames)
        {
            var props = EntityPropertyCapture.Capture(entity);
            Assert.NotEmpty(props);
            foreach (var name in expectedNames)
                Assert.Contains(props, p => p.Name == name && !string.IsNullOrWhiteSpace(p.Value));
        }

        var lw = new LwPolyline { Elevation = 5, ConstantWidth = 0.5, IsClosed = true };
        lw.Vertices.Add(new LwPolyline.Vertex(new XY(0, 0)));
        lw.Vertices.Add(new LwPolyline.Vertex(new XY(10, 0)));
        AssertHas(lw, "VertexCount", "Closed", "Elevation", "ConstantWidth");

        AssertHas(new Ellipse
        {
            Center = new XYZ(1, 2, 0),
            MajorAxisEndPoint = new XYZ(5, 0, 0),
            RadiusRatio = 0.5
        }, "Center", "MajorAxis", "RadiusRatio", "StartParameter", "EndParameter");

        var spline = new ACadSharp.Entities.Spline { Degree = 3 };
        spline.ControlPoints.Add(new XYZ(0, 0, 0));
        spline.ControlPoints.Add(new XYZ(1, 1, 0));
        AssertHas(spline, "Degree", "Closed", "ControlPointCount", "FitPointCount");

        var hatch = new Hatch { Pattern = new ACadSharp.Entities.HatchPattern("ANSI31"), IsSolid = false, IsAssociative = true };
        hatch.Paths.Add(new Hatch.BoundaryPath());
        AssertHas(hatch, "Pattern", "Solid", "Associative", "PathCount");

        AssertHas(new Solid
        {
            FirstCorner = new XYZ(0, 0, 0),
            SecondCorner = new XYZ(1, 0, 0),
            ThirdCorner = new XYZ(0, 1, 0),
            FourthCorner = new XYZ(1, 1, 0)
        }, "FirstCorner", "SecondCorner", "ThirdCorner", "FourthCorner");

        AssertHas(new Face3D
        {
            FirstCorner = new XYZ(0, 0, 0),
            SecondCorner = new XYZ(1, 0, 0),
            ThirdCorner = new XYZ(1, 1, 0),
            FourthCorner = new XYZ(0, 1, 0)
        }, "FirstCorner", "SecondCorner", "ThirdCorner", "FourthCorner");

        AssertHas(new ACadSharp.Entities.Wipeout { InsertPoint = new XYZ(1, 2, 0), Size = new XY(10, 20), ClippingState = true },
            "Position", "Size", "Clipping");

        var imgDef = new ImageDefinition { FileName = "photo.png" };
        AssertHas(new RasterImage(imgDef) { InsertPoint = new XYZ(1, 2, 0), Size = new XY(100, 50) },
            "Position", "Size", "ImagePath");

        var pdfDef = new PdfUnderlayDefinition { File = "plan.pdf", Page = "1" };
        AssertHas(new PdfUnderlay(pdfDef) { InsertPoint = new XYZ(0, 0, 0), XScale = 1, YScale = 1, ZScale = 1 },
            "Position", "File", "Page", "Scale");

        AssertHas(new ACadSharp.Entities.Ray { StartPoint = new XYZ(0, 0, 0), Direction = new XYZ(1, 0, 0) }, "StartPoint", "Direction");
        AssertHas(new ACadSharp.Entities.XLine { FirstPoint = new XYZ(0, 0, 0), Direction = new XYZ(0, 1, 0) }, "FirstPoint", "Direction");

        AssertHas(new DimensionAligned
        {
            Style = new DimensionStyle("Standard"),
            Text = "10",
            FirstPoint = new XYZ(0, 0, 0),
            SecondPoint = new XYZ(10, 0, 0),
            DefinitionPoint = new XYZ(10, 5, 0)
        }, "Style", "Text", "Measurement");

        var leader = new Leader { Style = new DimensionStyle("Standard"), ArrowHeadEnabled = true };
        leader.Vertices.Add(new XYZ(0, 0, 0));
        leader.Vertices.Add(new XYZ(5, 5, 0));
        AssertHas(leader, "VertexCount", "Style", "HasArrowhead");

        var mline = new MLine { Style = new MLineStyle("Standard"), ScaleFactor = 2 };
        mline.Vertices.Add(new MLine.Vertex());
        AssertHas(mline, "Style", "VertexCount", "Closed", "Scale");

        var mleader = new MultiLeader
        {
            Style = new MultiLeaderStyle("Standard"),
            ContentType = LeaderContentType.MText
        };
        mleader.ContextData.TextLabel = "Note";
        AssertHas(mleader, "Style", "ContentType", "Text");

        AssertHas(new Tolerance
        {
            Text = "0.01",
            InsertionPoint = new XYZ(2, 3, 0),
            Style = new DimensionStyle("Standard")
        }, "Text", "Position", "Style");

        AssertHas(new ACadSharp.Entities.Shape(new TextStyle("ltypeshp") { Flags = StyleFlags.IsShape }) { ShapeName = "BOX", InsertionPoint = new XYZ(1, 1, 0), Size = 2.0 },
            "ShapeName", "Position", "Size");

        var table = new TableEntity(new BlockRecord("*T1"))
        {
            InsertPoint = new XYZ(0, 0, 0)
        };
        table.Rows.Add(new TableEntity.Row());
        table.Columns.Add(new TableEntity.Column());
        AssertHas(table, "Block", "Position", "Rows", "Columns");

        var mesh = new Mesh { SubdivisionLevel = 2 };
        mesh.Vertices.Add(new XYZ(0, 0, 0));
        mesh.Faces.Add([0, 0, 0]);
        AssertHas(mesh, "VertexCount", "FaceCount", "SubdivisionLevel");

        var pfm = new ACadSharp.Entities.PolyfaceMesh();
        pfm.Vertices.Add(new VertexFaceMesh(new XYZ(0, 0, 0)));
        pfm.Faces.Add(new VertexFaceRecord { Index1 = 1, Index2 = 1, Index3 = 1 });
        AssertHas(pfm, "VertexCount", "FaceCount");

        var pgm = new ACadSharp.Entities.PolygonMesh { MVertexCount = 2, NVertexCount = 3 };
        pgm.Vertices.Add(new ACadSharp.Entities.PolygonMeshVertex(new XYZ(0, 0, 0)));
        AssertHas(pgm, "MVertexCount", "NVertexCount", "VertexCount");
    }

    private static T GetPrivateField<T>(object instance, string name)
    {
        var field = instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (T)field.GetValue(instance)!;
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
}
