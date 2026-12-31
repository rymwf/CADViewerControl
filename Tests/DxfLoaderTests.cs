// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Header;
using ACadSharp.IO;
using ACadSharp.Objects;
using ACadSharp.Tables;
using ACadSharp.Types.Units;
using ACadSharp.XData;
using CSMath;
using CSMath.Extensions;
using DxfLineType = CADViewerControl.Tests.DxfTestLineType;
using DxfLayer = CADViewerControl.Tests.DxfTestLayer;
using SceneLayer = CadViewer3D.Scene.Layer;
using AttributeDefinition = CADViewerControl.Tests.DxfTestAttributeDefinition;
using DxfDocument = ACadSharp.CadDocument;
using EntityObject = ACadSharp.Entities.Entity;
using MText = CADViewerControl.Tests.DxfTestMText;
using Text = CADViewerControl.Tests.DxfTestText;
using CadViewer3D;
using CadViewer3D.Camera;
using CadViewer3D.Load;
using CadViewer3D.Scene;
using Xunit;
using DxfPoint = ACadSharp.Entities.Point;
using Lineweight = ACadSharp.LineWeightType;
using GpuMesh = CadViewer3D.Scene.SceneGeometry;
using SceneGraph = CadViewer3D.Scene.Scene;

using CadViewer3D.Render;
using Vec3 = CadViewer3D.Mathematics.Vec3;
using Vec2 = CadViewer3D.Mathematics.Vec2;

namespace CADViewerControl.Tests;

public sealed class DxfLoaderTests
{
    private const double PdfPagePointsPerUnit = 72.0;

    public static IEnumerable<object[]> AllPointStyleCases =>
        Enum.GetValues<PointShape>()
            .Distinct()
            .Select(mode => new object[]
            {
                mode,
                mode == PointShape.None ? -2.0 : mode == PointShape.Cross ? 4.5 : 0.0
            });

    [Theory]
    [MemberData(nameof(AllPointStyleCases))]
    public void PointEntitiesCarryAutoCadDisplayVariablesToScene(PointShape mode, double size)
    {
        var path = Save(document =>
        {
            document.Header.PointDisplayMode = (short)mode;
            document.Header.PointDisplaySize = size;
            document.Entities.Add(new Point(new XYZ(10, 20, 30)));
        });

        DxfLoadOutcome? outcome = null;
        try
        {
            outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);

            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal((int)mode, scene.PointDisplayMode);
            Assert.Equal((float)size, scene.PointDisplaySize);
            var mesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                candidate => candidate.primitiveType == GeometryPrimitive.Points);
            Assert.Equal(1u, mesh.vertexCount);
            Assert.Equal(PointMarkerStyle.AutoCad, mesh.RenderState.PointMarkerStyle);
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void DimensionBlockHelperPointsAreNotRendered()
    {
        var path = Save(document =>
        {
            document.Header.PointDisplayMode = (short)PointShape.CircleCross;
            document.Header.PointDisplaySize = 5;
            document.Entities.Add(new DxfTestAlignedDimension(
                new XY(1, 2),
                new XY(12, 8),
                3));
            document.Entities.Add(new DxfPoint(new XYZ(100, 200, 0)));
        });

        DxfLoadOutcome? outcome = null;
        try
        {
            outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var pointMeshes = scene.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.primitiveType == GeometryPrimitive.Points)
                .ToArray();
            var styledPoints = Assert.Single(pointMeshes,
                mesh => mesh.RenderState.PointMarkerStyle == PointMarkerStyle.AutoCad);

            Assert.Single(pointMeshes);
            Assert.Equal(100f, scene.Vertices[styledPoints.vertexOffset].Position.X);
            Assert.Equal(200f, scene.Vertices[styledPoints.vertexOffset].Position.Y);
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void LoadResetsAndComputesSceneBounds()
    {
        var path = Save(document =>
        {
            document.Entities.Add(new Line(new XYZ(10, 20, 0), new XYZ(30, 40, 0)));
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(1, outcome.Result.LoadedEntityCount);
            Assert.Equal(0, outcome.Result.SkippedEntityCount);
            Assert.Equal(new Vec3(10, 20, 0), outcome.Scene!.AABB.Min);
            Assert.Equal(new Vec3(30, 40, 0), outcome.Scene.AABB.Max);
            Assert.NotNull(outcome.Profile);
            Assert.True(outcome.Profile!.TotalMilliseconds >= 0);
            var profile = outcome.Profile;
            Assert.InRange(profile.EntityRegistrationMilliseconds + profile.PropertyCaptureMilliseconds +
                profile.GeometryConversionMilliseconds, 0L, profile.EntityConversionMilliseconds);
            Assert.Equal(1, outcome.Profile.EntityTypeCounts["Line"]);

            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ToleranceLoadsAsTextGeometry()
    {
        var path = Save(document =>
        {
            var style = new DimensionStyle("ToleranceDimStyle") { TextHeight = 2.5 };
            document.DimensionStyles.Add(style);
            document.Entities.Add(new Tolerance
            {
                Text = "%%c0.05",
                InsertionPoint = new XYZ(5, 5, 0),
                Direction = XYZ.AxisX,
                Style = style,
            });
        });

        DxfLoadOutcome? outcome = null;
        try
        {
            outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(1, outcome.Result.LoadedEntityCount);
            var toleranceEntity = Assert.Single(scene.Entities, entity => entity.EntityType == "Tolerance");
            var geometry = scene.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.EntityRanges.Any(range => range.Entity.Id == toleranceEntity.Id) &&
                    mesh.vertexCount > 0)
                .ToArray();
            Assert.NotEmpty(geometry);
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void DimensionWithoutBlockRendersTextAndReportsStyleDegraded()
    {
        var path = Save(document =>
        {
            var emptyBlock = new DxfTestBlock("EmptyDimensionBlock");
            document.BlockRecords.Add(emptyBlock);
            var dimension = new DxfTestAlignedDimension(new XY(0, 0), new XY(10, 0), 2.5)
            {
                Text = "10",
                TextMiddlePoint = new XYZ(5, 2.5, 0),
            };
            dimension.Block = emptyBlock;
            document.Entities.Add(dimension);
        });

        DxfLoadOutcome? outcome = null;
        try
        {
            outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var issue = Assert.Single(outcome.Result.Issues, item => item.Kind == DxfLoadIssueKind.StyleDegraded);
            Assert.Contains("Dimension block was unavailable", issue.Message, StringComparison.Ordinal);
            var dimensionEntity = Assert.Single(scene.Entities, entity => entity.EntityType == "DimensionAligned");
            var geometry = scene.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.EntityRanges.Any(range => range.Entity.Id == dimensionEntity.Id) &&
                    mesh.vertexCount > 0)
                .ToArray();
            Assert.NotEmpty(geometry);
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void OcsTransformPreservesUnitLengthAndRoundTripsForTiltedAndNonUnitNormals()
    {
        XYZ[] normals =
        [
            new XYZ(0, 0.02, 0.9998),
            new XYZ(0, 0.6, 0.8),
            new XYZ(0, 3, 4),
            new XYZ(0.005, -0.005, 1.0),
            new XYZ(0, 0, -1),
        ];
        var sample = new XYZ(12.5, -7.25, 3.5);

        foreach (var normal in normals)
        {
            var world = DxfGeometryTransform.OcsToWorld(sample, normal);
            var roundTripped = DxfGeometryTransform.WorldToOcs(world, normal);
            var sampleLen = Math.Sqrt(sample.X * sample.X + sample.Y * sample.Y + sample.Z * sample.Z);
            var worldLen = Math.Sqrt(world.X * world.X + world.Y * world.Y + world.Z * world.Z);
            Assert.Equal(sampleLen, worldLen, 6);
            Assert.Equal(sample.X, roundTripped.X, 6);
            Assert.Equal(sample.Y, roundTripped.Y, 6);
            Assert.Equal(sample.Z, roundTripped.Z, 6);
        }
    }

    [Fact]
    public void OcsTransformMatchesAutodeskArbitraryAxisBasisForAsymmetricNormals()
    {
        var cases = new (XYZ Normal, XYZ ExpectedX, XYZ ExpectedY, XYZ ExpectedZ)[]
        {
            (new XYZ(1, 0, 0), new XYZ(0, 1, 0), new XYZ(0, 0, 1), new XYZ(1, 0, 0)),
            (new XYZ(-1, 0, 0), new XYZ(0, -1, 0), new XYZ(0, 0, 1), new XYZ(-1, 0, 0)),
            (new XYZ(1, 1, 1), new XYZ(-1 / Math.Sqrt(2), 1 / Math.Sqrt(2), 0),
                new XYZ(-1 / Math.Sqrt(6), -1 / Math.Sqrt(6), 2 / Math.Sqrt(6)),
                new XYZ(1 / Math.Sqrt(3), 1 / Math.Sqrt(3), 1 / Math.Sqrt(3)))
        };

        foreach (var (normal, expectedX, expectedY, expectedZ) in cases)
        {
            var actualX = DxfGeometryTransform.OcsToWorld(XYZ.AxisX, normal);
            var actualY = DxfGeometryTransform.OcsToWorld(XYZ.AxisY, normal);
            var actualZ = DxfGeometryTransform.OcsToWorld(XYZ.AxisZ, normal);
            AssertNear(expectedX, actualX);
            AssertNear(expectedY, actualY);
            AssertNear(expectedZ, actualZ);

            AssertNear(new XYZ(2, -3, 5), DxfGeometryTransform.WorldToOcs(
                DxfGeometryTransform.OcsToWorld(new XYZ(2, -3, 5), normal), normal));
        }

        static void AssertNear(XYZ expected, XYZ actual)
        {
            Assert.InRange(Math.Abs(expected.X - actual.X), 0, 1e-9);
            Assert.InRange(Math.Abs(expected.Y - actual.Y), 0, 1e-9);
            Assert.InRange(Math.Abs(expected.Z - actual.Z), 0, 1e-9);
        }
    }

    [Fact]
    public void TiltedLwPolylinePreservesEdgeLengthInWorldSpace()
    {
        var path = Save(document =>
        {
            var poly = new LwPolyline
            {
                Normal = new XYZ(0, 0.02, Math.Sqrt(1.0 - 0.02 * 0.02)),
                IsClosed = false,
            };
            poly.Vertices.Add(new LwPolyline.Vertex(new XY(0, 0)));
            poly.Vertices.Add(new LwPolyline.Vertex(new XY(10, 0)));
            document.Entities.Add(poly);
        });

        DxfLoadOutcome? outcome = null;
        try
        {
            outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var entity = Assert.Single(scene.Entities, item => item.EntityType == "LwPolyline");
            var points = EntityPoints(scene, entity.Handle!).ToList();
            Assert.True(points.Count >= 2);
            var dx = points[^1].X - points[0].X;
            var dy = points[^1].Y - points[0].Y;
            var dz = points[^1].Z - points[0].Z;
            var length = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
            Assert.Equal(10f, length, 3);
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void ShapeMissingFileReportsMissingExternalResource()
    {
        const string styleName = "MissingShapeShx";
        const string shapeName = "MYSHAPE";
        var path = Save(document =>
        {
            var style = new DxfTestTextStyle(styleName, "missing_shape_phase.shx");
            style.Flags |= StyleFlags.IsShape;
            document.TextStyles.Add(style);
        });
        InsertRawShapeEntity(path, shapeName, new XYZ(0, 0, 0), 2.5);

        DxfLoadOutcome? outcome = null;
        try
        {
            outcome = DXFLoader.Load(path);
            Assert.Equal(DxfLoadStatus.PartialSuccess, outcome.Result.Status);
            Assert.Equal(1, outcome.Result.SkippedEntityCount);
            var issue = Assert.Single(outcome.Result.Issues, item => item.Kind == DxfLoadIssueKind.MissingExternalResource);
            Assert.Equal(
                "No SHAPEFILE SHX file was found for shape 'MYSHAPE' in the drawing directory or configured SHX search paths; SHAPE geometry was omitted.",
                issue.Message);
            var shapeEntity = Assert.Single(outcome.Scene!.Entities, entity => entity.EntityType == "Shape");
            Assert.NotNull(shapeEntity.Handle);
            Assert.Empty(EntityPoints(outcome.Scene, shapeEntity.Handle));
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void ShapeNameFindsItsDefinitionInDrawingDirectoryShx()
    {
        const string styleName = "ShapeResourceStyle";
        const string shapeName = "MYSHAPE";
        var shapeFileName = UniqueShapeFileName("shape-resource-test");
        var path = Save(document =>
        {
            var style = new DxfTestTextStyle(styleName, shapeFileName);
            style.Flags |= StyleFlags.IsShape;
            document.TextStyles.Add(style);
        });
        var shxPath = Path.Combine(Path.GetDirectoryName(path)!, shapeFileName);
        var roundTripPath = Path.ChangeExtension(path, ".roundtrip.dxf");
        InsertRawShapeEntity(path, shapeName, new XYZ(0, 0, 0), 2.5);

        DxfLoadOutcome? outcome = null;
        try
        {
            File.WriteAllBytes(shxPath, MakeNamedShapeShx(shapeName));

            var source = DxfReader.Read(path);
            Assert.NotNull(source);
            var parsedShape = Assert.Single(source!.Entities.OfType<ACadSharp.Entities.Shape>());
            Assert.Equal(shapeName, parsedShape.ShapeName);
            DxfWriter.Write(roundTripPath, source, configuration: new DxfWriterConfiguration { WriteShapes = true });
            var roundTripped = DxfReader.Read(roundTripPath);
            Assert.NotNull(roundTripped);
            Assert.Equal(shapeName, Assert.Single(roundTripped!.Entities.OfType<ACadSharp.Entities.Shape>()).ShapeName);

            outcome = DXFLoader.Load(path);
            Assert.Empty(outcome.Result.Issues);
            Assert.Equal(0, outcome.Result.SkippedEntityCount);
            Assert.Equal(1, outcome.Result.LoadedEntityCount);
            var shapeEntity = Assert.Single(outcome.Scene!.Entities, entity => entity.EntityType == "Shape");
            var points = EntityPoints(outcome.Scene, shapeEntity.Handle!);
            Assert.Equal(2, points.Length);
            Assert.Contains(points, point => Nearly(point, 0, 0, 0));
            Assert.Contains(points, point => Nearly(point, 2.5f, 1.25f, 0));
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
            File.Delete(roundTripPath);
            File.Delete(shxPath);
        }
    }

    [Fact]
    public void ShapeAppliesSizeScaleObliqueRotationAndExtrusionNormal()
    {
        const string shapeName = "MYSHAPE";
        var shapeFileName = UniqueShapeFileName("shape-transform-test");
        var path = Save(document =>
        {
            var style = new DxfTestTextStyle("ShapeTransformStyle", shapeFileName);
            style.Flags |= StyleFlags.IsShape;
            document.TextStyles.Add(style);
        });
        var shxPath = Path.Combine(Path.GetDirectoryName(path)!, shapeFileName);
        InsertRawShapeEntity(
            path,
            shapeName,
            new XYZ(10, 20, 30),
            2,
            relativeXScale: 2,
            rotationDegrees: 90,
            obliqueAngleDegrees: 45,
            normal: new XYZ(0, 1, 0));

        DxfLoadOutcome? outcome = null;
        try
        {
            File.WriteAllBytes(shxPath, MakeNamedShapeShx(shapeName));
            outcome = DXFLoader.Load(path);

            Assert.Empty(outcome.Result.Issues);
            Assert.Equal(0, outcome.Result.SkippedEntityCount);
            var shapeEntity = Assert.Single(outcome.Scene!.Entities, entity => entity.EntityType == "Shape");
            var points = EntityPoints(outcome.Scene, shapeEntity.Handle!);
            Assert.Equal(2, points.Length);
            Assert.Contains(points, point => Nearly(point, 10, 20, 30));
            Assert.Contains(points, point => Nearly(point, 11, 20, 35));
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
            File.Delete(shxPath);
        }
    }

    [Fact]
    public void ShapeInsideInsertedBlockProducesTransformedGeometry()
    {
        const string shapeName = "MYSHAPE";
        var shapeFileName = UniqueShapeFileName("shape-block-test");
        var block = new DxfTestBlock("ShapeBlock");
        var path = Save(document =>
        {
            var style = new DxfTestTextStyle("ShapeBlockStyle", shapeFileName);
            style.Flags |= StyleFlags.IsShape;
            document.TextStyles.Add(style);
            document.BlockRecords.Add(block);
            document.Entities.Add(new DxfTestInsert(block, new XYZ(5, 10, 0)));
        });
        var shxPath = Path.Combine(Path.GetDirectoryName(path)!, shapeFileName);
        InsertRawShapeEntityIntoBlock(path, block.Name, shapeName, new XYZ(2, 3, 0), 2);
        DxfLoadOutcome? outcome = null;
        try
        {
            File.WriteAllBytes(shxPath, MakeNamedShapeShx(shapeName));
            var parsed = DxfReader.Read(path);
            Assert.NotNull(parsed);
            Assert.NotNull(Assert.Single(parsed!.Entities.OfType<Insert>()).Block);
            Assert.Single(parsed.BlockRecords.Single(item => item.Name == "ShapeBlock").Entities.OfType<ACadSharp.Entities.Shape>());
            outcome = DXFLoader.Load(path);

            Assert.Empty(outcome.Result.Issues);
            Assert.Equal(0, outcome.Result.SkippedEntityCount);
            var points = outcome.Scene!.Layers.SelectMany(layer => layer.Drawables)
                .SelectMany(mesh => outcome.Scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount))
                .Select(vertex => vertex.Position)
                .ToArray();
            Assert.Contains(points, point => Nearly(point, 7, 13, 0));
            Assert.Contains(points, point => Nearly(point, 9, 14, 0));
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
            File.Delete(shxPath);
        }
    }

    [Fact]
    public void ShapeWithNonZeroThicknessReportsUnsupportedGeometry()
    {
        const string shapeName = "MYSHAPE";
        var shapeFileName = UniqueShapeFileName("shape-thickness-test");
        var path = Save(document =>
        {
            var style = new DxfTestTextStyle("ShapeThicknessStyle", shapeFileName);
            style.Flags |= StyleFlags.IsShape;
            document.TextStyles.Add(style);
        });
        var shxPath = Path.Combine(Path.GetDirectoryName(path)!, shapeFileName);
        InsertRawShapeEntity(path, shapeName, new XYZ(0, 0, 0), 1, thickness: 1);

        DxfLoadOutcome? outcome = null;
        try
        {
            File.WriteAllBytes(shxPath, MakeNamedShapeShx(shapeName));
            outcome = DXFLoader.Load(path);

            var issue = Assert.Single(outcome.Result.Issues, item => item.Kind == DxfLoadIssueKind.StyleDegraded);
            Assert.Contains("non-zero thickness", issue.Message, StringComparison.Ordinal);
            Assert.Equal(1, outcome.Result.SkippedEntityCount);
            var shapeEntity = Assert.Single(outcome.Scene!.Entities, entity => entity.EntityType == "Shape");
            Assert.Empty(EntityPoints(outcome.Scene, shapeEntity.Handle!));
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
            File.Delete(shxPath);
        }
    }

    [Fact]
    public void ShapeNameMissingFromExistingShxReportsMissingDefinition()
    {
        const string shapeName = "MYSHAPE";
        var shapeFileName = UniqueShapeFileName("shape-definition-missing");
        var path = Save(document =>
        {
            var style = new DxfTestTextStyle("ShapeDefinitionMissingStyle", shapeFileName);
            style.Flags |= StyleFlags.IsShape;
            document.TextStyles.Add(style);
        });
        var shxPath = Path.Combine(Path.GetDirectoryName(path)!, shapeFileName);
        InsertRawShapeEntity(path, shapeName, new XYZ(0, 0, 0), 1);

        DxfLoadOutcome? outcome = null;
        try
        {
            File.WriteAllBytes(shxPath, MakeNamedShapeShx("OTHER_SHAPE"));
            outcome = DXFLoader.Load(path);
            var issue = Assert.Single(outcome.Result.Issues, item => item.Kind == DxfLoadIssueKind.MissingExternalResource);
            Assert.Equal(
                $"Shape '{shapeName}' was not defined in the SHAPEFILE resources referenced by the drawing; SHAPE geometry was omitted.",
                issue.Message);
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
            File.Delete(shxPath);
        }
    }

    [Fact]
    public void DuplicateShapeDefinitionsReportAmbiguousShxResources()
    {
        const string shapeName = "MYSHAPE";
        var firstFileName = UniqueShapeFileName("shape-first");
        var secondFileName = UniqueShapeFileName("shape-second");
        var path = Save(document =>
        {
            var firstStyle = new DxfTestTextStyle("ShapeFirstStyle", firstFileName);
            firstStyle.Flags |= StyleFlags.IsShape;
            var secondStyle = new DxfTestTextStyle("ShapeSecondStyle", secondFileName);
            secondStyle.Flags |= StyleFlags.IsShape;
            document.TextStyles.Add(firstStyle);
            document.TextStyles.Add(secondStyle);
        });
        var directory = Path.GetDirectoryName(path)!;
        var firstPath = Path.Combine(directory, firstFileName);
        var secondPath = Path.Combine(directory, secondFileName);
        InsertRawShapeEntity(path, shapeName, new XYZ(0, 0, 0), 1);

        DxfLoadOutcome? outcome = null;
        try
        {
            File.WriteAllBytes(firstPath, MakeNamedShapeShx(shapeName));
            File.WriteAllBytes(secondPath, MakeNamedShapeShx(shapeName));
            outcome = DXFLoader.Load(path);
            var issue = Assert.Single(outcome.Result.Issues, item => item.Kind == DxfLoadIssueKind.StyleDegraded);
            Assert.Equal(
                $"Shape '{shapeName}' was found in multiple SHAPEFILE resources ('{firstFileName}', '{secondFileName}'); SHAPE geometry was omitted.",
                issue.Message);
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
            File.Delete(firstPath);
            File.Delete(secondPath);
        }
    }

    [Fact]
    public void InvalidShxResourceReportsUnsupportedFormat()
    {
        const string shapeName = "MYSHAPE";
        var shapeFileName = UniqueShapeFileName("invalid-shape-resource");
        var path = Save(document =>
        {
            var style = new DxfTestTextStyle("InvalidShapeResourceStyle", shapeFileName);
            style.Flags |= StyleFlags.IsShape;
            document.TextStyles.Add(style);
        });
        var shxPath = Path.Combine(Path.GetDirectoryName(path)!, shapeFileName);
        InsertRawShapeEntity(path, shapeName, new XYZ(0, 0, 0), 1);

        DxfLoadOutcome? outcome = null;
        try
        {
            File.WriteAllBytes(shxPath, Encoding.ASCII.GetBytes("not an SHX shape file"));
            outcome = DXFLoader.Load(path);
            var issue = Assert.Single(outcome.Result.Issues, item => item.Kind == DxfLoadIssueKind.StyleDegraded);
            Assert.Equal(
                $"SHAPEFILE resources ('{shapeFileName}') were found for shape '{shapeName}', but none are supported SHX shape files; SHAPE geometry was omitted.",
                issue.Message);
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
            File.Delete(shxPath);
        }
    }

    [Fact]
    public void ShapeWithoutNameReportsMissingShapeName()
    {
        var path = Save(_ => { });
        InsertRawShapeEntity(path, string.Empty, new XYZ(0, 0, 0), 1);

        DxfLoadOutcome? outcome = null;
        try
        {
            outcome = DXFLoader.Load(path);
            var issue = Assert.Single(outcome.Result.Issues, item => item.Kind == DxfLoadIssueKind.StyleDegraded);
            Assert.Equal("SHAPE entity has no shape name; SHAPE geometry was omitted.", issue.Message);
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void ShapeFileReferenceCanResolveWithoutDxfShapeName()
    {
        const string shapeFileName = "shape-file-reference.shx";
        var directory = Path.Combine(Path.GetTempPath(), "CADViewerShapeFileReference_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var shxPath = Path.Combine(directory, shapeFileName);
        var style = new DxfTestTextStyle("ShapeFileReferenceStyle", shapeFileName);
        style.Flags |= StyleFlags.IsShape;

        try
        {
            File.WriteAllBytes(shxPath, MakeNamedShapeShx("MYSHAPE"));
            var catalog = new ShxShapeCatalog(directory, [style], FontOptions.Default);
            var resolution = catalog.Resolve(string.Empty, shapeFileName);

            Assert.Equal(ShxShapeCatalog.ResolutionKind.FileFoundWithoutName, resolution.Kind);
            Assert.Equal(shxPath, resolution.FilePath);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ShapeCatalogPrefersReferencedShxForShapeName()
    {
        const string shapeName = "MYSHAPE";
        const string fileName = "shape-preferred.shx";
        var directory = Path.Combine(Path.GetTempPath(), "CADViewerShapePreferred_" + Guid.NewGuid().ToString("N"));
        var firstDirectory = Path.Combine(directory, "first");
        var secondDirectory = Path.Combine(directory, "second");
        Directory.CreateDirectory(firstDirectory);
        Directory.CreateDirectory(secondDirectory);
        var firstPath = Path.Combine(firstDirectory, fileName);
        var secondPath = Path.Combine(secondDirectory, fileName);
        var firstStyle = new DxfTestTextStyle("ShapePreferredFirstStyle", firstPath);
        firstStyle.Flags |= StyleFlags.IsShape;
        var secondStyle = new DxfTestTextStyle("ShapePreferredSecondStyle", secondPath);
        secondStyle.Flags |= StyleFlags.IsShape;

        try
        {
            File.WriteAllBytes(firstPath, MakeNamedShapeShx(shapeName));
            File.WriteAllBytes(secondPath, MakeNamedShapeShx(shapeName));
            var catalog = new ShxShapeCatalog(directory, [firstStyle, secondStyle], FontOptions.Default);

            var resolution = catalog.Resolve(shapeName, secondPath);
            Assert.Equal(ShxShapeCatalog.ResolutionKind.Found, resolution.Kind);
            Assert.Equal(secondPath, resolution.FilePath);
            Assert.True(catalog.TryRender(shapeName, resolution, out var strokes));
            Assert.NotEmpty(strokes);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void DimensionTypeCodeCanFollowItsSubclassMarker()
    {
        var path = Save(document =>
        {
            document.Entities.Add(new DxfTestAlignedDimension(
                new XY(1, 2),
                new XY(12, 8),
                3));
        });
        var reorderedPath = Path.Combine(Path.GetTempPath(), $"cadviewer-{Guid.NewGuid():N}.dxf");

        try
        {
            var original = DxfReader.Read(path);
            Assert.NotNull(original);
            var expected = Assert.IsType<DimensionAligned>(Assert.Single(original!.Entities.OfType<Dimension>()));

            var lines = File.ReadAllLines(path).ToList();
            var entityStart = -1;
            for (var index = 0; index + 1 < lines.Count; index += 2)
            {
                if (lines[index].Trim() == "0" && lines[index + 1].Trim() == "DIMENSION")
                {
                    entityStart = index;
                    break;
                }
            }
            Assert.True(entityStart >= 0, "The generated DXF should contain the aligned dimension.");

            var entityEnd = entityStart + 2;
            while (entityEnd + 1 < lines.Count && lines[entityEnd].Trim() != "0")
                entityEnd += 2;

            var typeIndex = -1;
            var markerIndex = -1;
            for (var index = entityStart + 2; index + 1 < entityEnd; index += 2)
            {
                var code = int.Parse(lines[index].Trim(), CultureInfo.InvariantCulture);
                if (code == 70)
                    typeIndex = index;
                if (code == 100 && lines[index + 1].Trim() == "AcDbAlignedDimension")
                    markerIndex = index;
            }
            Assert.True(typeIndex >= 0, "The generated DIMENSION should contain group code 70.");
            Assert.True(markerIndex >= 0, "The generated DIMENSION should contain the aligned subclass marker.");

            var typeGroup = lines.GetRange(typeIndex, 2);
            lines.RemoveRange(typeIndex, 2);
            if (typeIndex < markerIndex)
                markerIndex -= 2;
            lines.InsertRange(markerIndex + 2, typeGroup);
            File.WriteAllLines(reorderedPath, lines);

            var reordered = DxfReader.Read(reorderedPath);
            Assert.NotNull(reordered);
            var actual = Assert.IsType<DimensionAligned>(Assert.Single(reordered!.Entities.OfType<Dimension>()));
            Assert.Equal(expected.FirstPoint, actual.FirstPoint);
            Assert.Equal(expected.SecondPoint, actual.SecondPoint);
        }
        finally
        {
            File.Delete(path);
            File.Delete(reorderedPath);
        }
    }

    [Fact]
    public void LoadedEntitiesExposeSourcePropertiesAndCanBePickedByRay()
    {
        var path = Save(document =>
        {
            var layer = new DxfTestLayer("PickLayer");
            document.Layers.Add(layer);
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(10, 0, 0))
            {
                Layer = layer
            });
            document.Entities.Add(new DxfTestFace3D(
                new XYZ(0, 10, 0),
                new XYZ(10, 10, 0),
                new XYZ(10, 20, 0),
                new XYZ(0, 20, 0))
            {
                Layer = layer
            });
        });

        try
        {
            var source = DxfReader.Read(path)!;
            var lineHandle = Handle(source.Entities.OfType<Line>().Single().Handle);
            var faceHandle = Handle(source.Entities.OfType<Face3D>().Single().Handle);
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            Assert.True(scene.TryGetSceneEntityId(lineHandle, out var lineId));
            Assert.True(scene.TryGetSceneEntityId(faceHandle, out var faceId));
            Assert.True(scene.TryGetSceneEntity(lineId, out var lineEntity));
            Assert.True(scene.TryGetSceneEntity(faceId, out var faceEntity));
            Assert.Equal("PickLayer", lineEntity!.LayerName);
            Assert.Contains(lineEntity.Properties, property => property.Name == "StartPoint" && property.Value == "(0, 0, 0)");
            Assert.Contains(lineEntity.Properties, property => property.Name == "EndPoint" && property.Value == "(10, 0, 0)");
            Assert.True(lineEntity.AABB.IsValid);

            Assert.True(scene.TryPickEntity(
                new Vec3(5, 0, 10), -Vec3.UnitZ, _ => 0.1f, out var pickedLineId));
            Assert.Equal(lineId, pickedLineId);
            Assert.True(scene.TryPickEntity(
                new Vec3(5, 12, 10), -Vec3.UnitZ, _ => 0.1f, out var pickedFaceId));
            Assert.Equal(faceId, pickedFaceId);
            Assert.False(scene.TryPickEntity(
                new Vec3(5, 5, 10), -Vec3.UnitZ, _ => 0.1f, out _));

            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Face3DHonorsHiddenEdgesAndLoadsDegenerateVisibleEdges()
    {
        var path = Save(document =>
        {
            document.Entities.Add(new DxfTestFace3D(
                new XYZ(0, 0, 0),
                new XYZ(10, 0, 0),
                new XYZ(10, 10, 0),
                new XYZ(0, 10, 0))
            {
                Flags = InvisibleEdgeFlags.First | InvisibleEdgeFlags.Third
            });
            document.Entities.Add(new DxfTestFace3D(
                new XYZ(0, 20, 0),
                new XYZ(10, 20, 0),
                new XYZ(10, 20, 0),
                new XYZ(0, 20, 0)));
            document.Entities.Add(new DxfTestFace3D(
                new XYZ(0, 40, 0),
                new XYZ(10, 40, 0),
                new XYZ(10, 40, 0),
                new XYZ(0, 40, 0))
            {
                Flags = InvisibleEdgeFlags.First | InvisibleEdgeFlags.Third
            });
        });

        try
        {
            var source = DxfReader.Read(path)!;
            var handles = source.Entities.OfType<Face3D>().Select(face => Handle(face.Handle)).ToArray();
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);

            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(3, outcome.Result.LoadedEntityCount);
            Assert.Equal(0, outcome.Result.SkippedEntityCount);
            Assert.Empty(outcome.Result.Issues);

            var quadFill = EntityPoints(scene, handles[0], GeometryPrimitive.Triangles);
            Assert.Equal(6, quadFill.Length);
            var quadFillMesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.EntityRanges.Any(range => range.Entity.Handle == handles[0]) &&
                        mesh.primitiveType == GeometryPrimitive.Triangles);
            Assert.True(quadFillMesh.RenderState.IsFace3DFill);
            var quadEdges = EntityPoints(scene, handles[0], GeometryPrimitive.Lines);
            Assert.Equal(4, quadEdges.Length);
            var quadEdgePairs = quadEdges.Chunk(2).ToArray();
            Assert.Contains(quadEdgePairs, edge => Nearly(edge[0], 10, 0) && Nearly(edge[1], 10, 10));
            Assert.Contains(quadEdgePairs, edge => Nearly(edge[0], 0, 10) && Nearly(edge[1], 0, 0));
            Assert.DoesNotContain(quadEdgePairs, edge =>
                Nearly(edge[0], 0, 0) && Nearly(edge[1], 10, 10) ||
                Nearly(edge[0], 10, 10) && Nearly(edge[1], 0, 0));

            var degenerateEdges = EntityPoints(scene, handles[1], GeometryPrimitive.Lines);
            Assert.Equal(2, degenerateEdges.Length);
            Assert.Contains(degenerateEdges, point => Nearly(point, 0, 20));
            Assert.Contains(degenerateEdges, point => Nearly(point, 10, 20));
            Assert.Empty(EntityPoints(scene, handles[2], GeometryPrimitive.Lines));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [SkippableFact]
    public void ThreeDFaceFixtureKeepsFillClassificationInSpatialBatches()
    {
        TestAssets.SkipUnlessAvailable();
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "3dface.dxf");
        var outcome = DXFLoader.Load(path);
        var scene = Assert.IsType<SceneGraph>(outcome.Scene);

        try
        {
            var fillMeshes = scene.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.RenderState.IsFace3DFill)
                .ToArray();
            var batches = scene.SpatialIndex!.Chunks.SelectMany(chunk => chunk.Batches).ToArray();

            Assert.NotEmpty(fillMeshes);
            Assert.All(fillMeshes, mesh =>
                Assert.Equal(GeometryPrimitive.Triangles, mesh.primitiveType));
            Assert.Contains(batches, batch => batch.Key.RenderKey.Role == GeometryRenderRole.Face3DFill);
            Assert.Contains(batches, batch => batch.Key.PrimitiveType == GeometryPrimitive.Lines &&
                                              batch.Key.RenderKey.Role != GeometryRenderRole.Face3DFill);
        }
        finally
        {
            scene.Dispose();
        }
    }

    [Fact]
    public void Face3DFillClassificationSurvivesBlockTemplateInsertion()
    {
        var block = new DxfTestBlock("FaceBlock");
        block.Entities.Add(new DxfTestFace3D(
            new XYZ(0, 0, 0),
            new XYZ(10, 0, 0),
            new XYZ(10, 10, 0),
            new XYZ(0, 10, 0)));
        var path = Save(document =>
        {
            document.BlockRecords.Add(block);
            document.Entities.Add(new DxfTestInsert(block, new XYZ(20, 0, 0)));
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            try
            {
                var fillMesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                    mesh => mesh.RenderState.IsFace3DFill);
                Assert.Equal(GeometryPrimitive.Triangles, fillMesh.primitiveType);
                Assert.Contains(scene.SpatialIndex!.Chunks.SelectMany(chunk => chunk.Batches),
                    batch => batch.Key.RenderKey.Role == GeometryRenderRole.Face3DFill);
            }
            finally
            {
                scene.Dispose();
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void CoalescedLinesKeepPerEntityPickingAndVisibilityRanges()
    {
        var path = Save(document =>
        {
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(10, 0, 0)));
            document.Entities.Add(new Line(new XYZ(0, 10, 0), new XYZ(10, 10, 0)));
        });

        try
        {
            var source = DxfReader.Read(path)!;
            var handles = source.Entities.OfType<Line>().Select(line => Handle(line.Handle)).ToArray();
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            Assert.True(scene.TryGetSceneEntityId(handles[0], out var firstId));
            Assert.True(scene.TryGetSceneEntityId(handles[1], out var secondId));
            var packed = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables));
            Assert.Equal(2, packed.EntityRanges.Count);

            Assert.True(scene.TryPickEntity(
                new Vec3(5, 0, 10), -Vec3.UnitZ, _ => 0.1f, out var firstPickedId));
            Assert.Equal(firstId, firstPickedId);
            Assert.True(scene.SetEntityVisibility(firstId, false));
            scene.RebuildDrawBatches();
            Assert.False(packed.EntityRanges[0].IsVisible);
            Assert.True(packed.IsVisible);
            Assert.False(scene.TryPickEntity(
                new Vec3(5, 0, 10), -Vec3.UnitZ, _ => 0.1f, out _));
            Assert.True(scene.TryPickEntity(
                new Vec3(5, 10, 10), -Vec3.UnitZ, _ => 0.1f, out var secondPickedId));
            Assert.Equal(secondId, secondPickedId);

            var visible = new List<OrderedDrawBatch>();
            var arrays = new List<ChunkDrawArraysCommand>();
            var elements = new List<ChunkDrawElementsCommand>();
            var frustum = new ViewFrustum(OpenTkAdapter.FromOpenTk(OpenTK.Mathematics.Matrix4.CreateOrthographicOffCenter(
                -5, 15, -5, 15, -20, 20)));
            scene.SpatialIndex!.CollectVisibleOrderedBatches(frustum, scene.Layers, visible, arrays, elements);
            Assert.Equal(1, visible.Sum(batch => batch.CommandCount));
            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [SkippableFact]
    public void CirclesWithNonPositiveRadiusAreSkipped()
    {
        TestAssets.SkipUnlessAvailable();
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "circle_radius_le_0.dxf");
        var source = DxfReader.Read(path);
        Assert.NotNull(source);
        var sourceCircles = source!.Entities.OfType<Circle>().ToArray();
        Assert.Equal(2, sourceCircles.Length);
        Assert.All(sourceCircles, circle => Assert.True(circle.Radius <= 0));

        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.PartialSuccess, outcome.Result.Status);
            Assert.Equal(0, outcome.Result.LoadedEntityCount);
            Assert.Equal(2, outcome.Result.SkippedEntityCount);
            Assert.Equal(2, outcome.Profile!.EntityTypeCounts["Circle"]);
            Assert.Equal(2, outcome.Result.Issues.Count(issue => issue.Kind == DxfLoadIssueKind.ConversionFailed));
            Assert.Empty(outcome.Scene!.Vertices);
            Assert.Empty(outcome.Scene.Layers.SelectMany(layer => layer.Drawables));
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void ValidUnitRadiusCircleIsNotMistakenForAnInvalidCircle()
    {
        var path = Save(document =>
        {
            document.Entities.Add(new Circle(new XYZ(0, 0, 0), 1));
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(1, outcome.Result.LoadedEntityCount);
            Assert.Equal(0, outcome.Result.SkippedEntityCount);
            Assert.NotEmpty(outcome.Scene!.Vertices);
            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void BinaryDxfDecodesTextAlignmentPointAndCircleRadius()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cadviewer-binary-fields-{Guid.NewGuid():N}.dxf");
        var document = new DxfDocument();
        var text = new Text("BINARY", new XYZ(10, 20, 0), 5)
        {
            Alignment = TextAlignment.Aligned,
            Width = 40,
            Rotation = 30
        };
        var expectedAlignmentPoint = text.Position + new XYZ(
            text.Width * Math.Cos(text.Rotation * Math.PI / 180),
            text.Width * Math.Sin(text.Rotation * Math.PI / 180),
            0);
        text.AlignmentPoint = expectedAlignmentPoint;
        var circle = new Circle(new XYZ(3, 4, 0), 7);
        document.Entities.Add(text);
        document.Entities.Add(circle);

        try
        {
            DxfWriter.Write(path, document, binary: true);
            var loaded = DxfReader.Read(path);
            Assert.NotNull(loaded);

            var loadedText = Assert.Single(loaded!.Entities.OfType<TextEntity>());
            Assert.Equal(expectedAlignmentPoint, loadedText.AlignmentPoint);
            Assert.NotEqual(XYZ.Zero, loadedText.AlignmentPoint);
            Assert.Equal(7, Assert.Single(loaded.Entities.OfType<Circle>()).Radius);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void BinaryDxfLoadsIntoScene()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cadviewer-binary-load-{Guid.NewGuid():N}.dxf");
        var document = new DxfDocument(ACadVersion.AC1032);
        document.Entities.Add(new Line(new XYZ(1, 2, 0), new XYZ(4, 6, 0)));
        DxfLoadOutcome? outcome = null;

        try
        {
            DxfWriter.Write(path, document, binary: true);
            outcome = DXFLoader.Load(path);

            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(1, outcome.Result.LoadedEntityCount);
            Assert.NotEmpty(outcome.Scene!.Vertices);
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(ACadVersion.AC1009)]
    [InlineData(ACadVersion.AC1015)]
    [InlineData(ACadVersion.AC1032)]
    public void LoadsSupportedDxfVersionEndpoints(ACadVersion version)
    {
        var path = Path.Combine(Path.GetTempPath(), $"cadviewer-version-{Guid.NewGuid():N}.dxf");
        var document = new DxfDocument(version);
        document.Entities.Add(new Line(new XYZ(1, 2, 0), new XYZ(4, 6, 0)));
        DxfLoadOutcome? outcome = null;

        try
        {
            DxfWriter.Write(path, document);
            outcome = DXFLoader.Load(path);

            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(1, outcome.Result.LoadedEntityCount);
            Assert.NotEmpty(outcome.Scene!.Vertices);
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(ACadVersion.AC1006)]
    public void RejectsDxfOutsideSupportedVersionRange(ACadVersion olderVersion)
    {
        var olderPath = Path.Combine(Path.GetTempPath(), $"cadviewer-old-version-{Guid.NewGuid():N}.dxf");
        var olderDocument = new DxfDocument(olderVersion);
        olderDocument.Entities.Add(new Line(new XYZ(1, 2, 0), new XYZ(4, 6, 0)));
        var newerPath = Path.Combine(Path.GetTempPath(), $"cadviewer-new-version-{Guid.NewGuid():N}.dxf");
        var currentDocument = new DxfDocument(ACadVersion.AC1032);
        currentDocument.Entities.Add(new Line(new XYZ(1, 2, 0), new XYZ(4, 6, 0)));

        try
        {
            DxfWriter.Write(olderPath, olderDocument);
            DxfWriter.Write(newerPath, currentDocument);
            var newerContents = File.ReadAllText(newerPath);
            var versionIndex = newerContents.IndexOf("AC1032", StringComparison.Ordinal);
            Assert.True(versionIndex >= 0, "Expected the generated DXF to contain its version marker.");
            File.WriteAllText(newerPath,
                newerContents[..versionIndex] + "AC1034" + newerContents[(versionIndex + "AC1032".Length)..]);

            var olderOutcome = DXFLoader.Load(olderPath);
            var newerOutcome = DXFLoader.Load(newerPath);

            Assert.Equal(DxfLoadStatus.Failed, olderOutcome.Result.Status);
            Assert.Equal(DxfLoadErrorCode.UnsupportedVersion, olderOutcome.Result.ErrorCode);
            Assert.Null(olderOutcome.Scene);
            Assert.Equal(DxfLoadStatus.Failed, newerOutcome.Result.Status);
            Assert.Equal(DxfLoadErrorCode.UnsupportedVersion, newerOutcome.Result.ErrorCode);
            Assert.Null(newerOutcome.Scene);
        }
        finally
        {
            File.Delete(olderPath);
            File.Delete(newerPath);
        }
    }

    [Fact]
    public void LoadThrowsWhenCancellationAlreadyRequested()
    {
        var path = Save(document =>
        {
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(1, 0, 0)));
        });

        try
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Assert.ThrowsAny<OperationCanceledException>(() => DXFLoader.Load(path, cts.Token));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void LoadThrowsWhenCancelledDuringEntityConversion()
    {
        var path = Save(document =>
        {
            for (var i = 0; i < 5000; i++)
                document.Entities.Add(new Line(new XYZ(i, 0, 0), new XYZ(i + 1, 1, 0)));
        });

        try
        {
            using var cts = new CancellationTokenSource();
            Exception? loadError = null;
            var thread = new Thread(() =>
            {
                try
                {
                    DXFLoader.Load(path, cts.Token);
                }
                catch (Exception exception)
                {
                    loadError = exception;
                }
            });
            thread.IsBackground = true;
            thread.Start();
            // Let parse/conversion start, then cancel so cooperative entity-loop checks observe it.
            Thread.Sleep(5);
            cts.Cancel();
            Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "Cancelled load did not finish in time.");
            Assert.IsAssignableFrom<OperationCanceledException>(loadError);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RayIsConvertedToFiniteGeometryWithoutSkippingTheEntity()
    {
        var path = Save(document =>
        {
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(1, 0, 0)));
            document.Entities.Add(new Ray(new XYZ(0, 0, 0), new XYZ(1, 0, 0)));
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(2, outcome.Result.LoadedEntityCount);
            Assert.Equal(0, outcome.Result.SkippedEntityCount);
            Assert.Equal(4, outcome.Scene!.Vertices.Count);
            // Same-style line meshes are coalesced; entity→mesh picking maps are best-effort until selection ships.
            Assert.True(outcome.Scene.Layers.SelectMany(layer => layer.Drawables).Sum(mesh => (int)mesh.vertexCount) >= 4);

            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void LoadCoalescesManySameStyleLinesIntoFewerMeshes()
    {
        var path = Save(document =>
        {
            for (var i = 0; i < 200; i++)
                document.Entities.Add(new Line(new XYZ(i, 0, 0), new XYZ(i, 1, 0)));
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(200, outcome.Result.LoadedEntityCount);
            var meshCount = outcome.Scene!.Layers.Sum(layer => layer.Drawables.Count);
            Assert.True(meshCount < 200, $"Expected coalesced mesh count < 200, got {meshCount}.");
            Assert.True(meshCount >= 1);
            Assert.Equal(400, outcome.Scene.Vertices.Count);

            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void LoadDoesNotCoalesceLinesWithDifferentColors()
    {
        var path = Save(document =>
        {
            var red = new Line(new XYZ(0, 0, 0), new XYZ(1, 0, 0))
            {
                Color = new AciColor(System.Drawing.Color.Red)
            };
            var blue = new Line(new XYZ(0, 1, 0), new XYZ(1, 1, 0))
            {
                Color = new AciColor(System.Drawing.Color.Blue)
            };
            document.Entities.Add(red);
            document.Entities.Add(blue);
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(2, outcome.Scene!.Layers.Sum(layer => layer.Drawables.Count));
            Assert.Equal(2, outcome.Scene.EntityMappings.Values.Sum(entity => entity.GeometryRanges.Count));

            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ModelSpaceLoadIgnoresPaperSpaceEntities()
    {
        var path = Save(document =>
        {
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(10, 0, 0)));
            document.PaperSpace.Entities.Add(new Line(new XYZ(100, 100, 0), new XYZ(200, 100, 0)));
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(1, outcome.Result.LoadedEntityCount);
            Assert.Equal(0, outcome.Result.SkippedEntityCount);
            Assert.Equal(new Vec3(0, 0, 0), outcome.Scene!.AABB.Min);
            Assert.Equal(new Vec3(10, 0, 0), outcome.Scene.AABB.Max);
            var layout = Assert.Single(outcome.Layouts!);
            Assert.Single(layout.PaperScene.EntityMappings);
            outcome.Scene.Dispose();
            foreach (var paperLayout in outcome.Layouts!)
            {
                paperLayout.PaperScene.Dispose();
                paperLayout.PaperSheetScene?.Dispose();
                paperLayout.ViewportBorderScene.Dispose();
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void PaperSpaceByBlockEntityWithoutAnInsertUsesDefaultAciColor()
    {
        var path = Save(document =>
        {
            var layer = document.Layers["0"];
            layer.Color = Color.Red;
            document.PaperSpace.Entities.Add(new Circle(new XYZ(10, 20, 0), 3)
            {
                Color = Color.ByBlock,
                Layer = layer
            });
        });

        DxfLoadOutcome? outcome = null;
        try
        {
            outcome = DXFLoader.Load(path);
            var layout = Assert.Single(outcome.Layouts!);
            var mesh = Assert.Single(layout.PaperScene.Layers.SelectMany(layer => layer.Drawables));

            Assert.Equal(0xFFFFFFFFu,
                layout.PaperScene.InstanceAttributes[(int)mesh.firstInstance].Color);
        }
        finally
        {
            DisposeDxfLoadOutcome(outcome);
            File.Delete(path);
        }
    }

    [Fact]
    public void PaperLayoutLoadsPaperEntitiesAndActiveModelViewportsSeparately()
    {
        var path = Save(document =>
        {
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(10, 0, 0)));
            document.PaperSpace.Entities.Add(new Line(new XYZ(100, 100, 0), new XYZ(120, 100, 0)));
            var activeViewport = new Viewport
            {
                Center = new XYZ(50, 40, 0),
                Width = 80,
                Height = 60,
                ViewCenter = new XY(2, 3),
                ViewHeight = 120,
                ViewTarget = new XYZ(10, 20, 30),
                ViewDirection = XYZ.AxisZ
            };
            activeViewport.FrozenLayers.Add(document.Layers["0"]);
            document.PaperSpace.Layout.AddViewport(activeViewport);
            document.PaperSpace.Layout.AddViewport(new Viewport
            {
                Status = ViewportStatusFlags.ViewportOff,
                Center = new XYZ(250, 40, 0),
                Width = 80,
                Height = 60,
                ViewHeight = 120
            });
        });

        DxfLoadOutcome? outcome = null;
        try
        {
            outcome = DXFLoader.Load(path);
            var layout = Assert.Single(outcome.Layouts!);
            var viewport = Assert.Single(layout.Viewports);

            Assert.Equal(1, outcome.Result.LoadedEntityCount);
            Assert.Single(outcome.Scene!.EntityMappings);
            Assert.Single(layout.PaperScene.EntityMappings);
            Assert.Equal(50, viewport.CenterX);
            Assert.Equal(120, viewport.ViewHeight);
            Assert.Equal(10, viewport.TargetX);
            Assert.Equal(30, viewport.TargetZ);
            Assert.Contains("0", viewport.FrozenLayers);
        }
        finally
        {
            DisposeDxfLoadOutcome(outcome);
            File.Delete(path);
        }
    }

    [Fact]
    public void PaperViewportActiveStatusIsReadAndInactiveViewportsAreSkipped()
    {
        var path = Save(document =>
        {
            document.PaperSpace.Layout.AddViewport(new Viewport
            {
                ActiveStatus = 0,
                Center = new XYZ(50, 40, 0),
                Width = 80,
                Height = 60,
                ViewHeight = 120,
                ViewTarget = XYZ.Zero,
                ViewDirection = XYZ.AxisZ
            });
        });

        DxfLoadOutcome? outcome = null;
        try
        {
            var parsedDocument = DxfReader.Read(path);
            var parsedViewport = Assert.Single(parsedDocument.PaperSpace.Viewports, viewport => !viewport.RepresentsPaper);
            Assert.Equal(0, parsedViewport.ActiveStatus);

            outcome = DXFLoader.Load(path);
            Assert.Empty(outcome.Layouts!);
        }
        finally
        {
            DisposeDxfLoadOutcome(outcome);
            File.Delete(path);
        }
    }

    [Fact]
    public void PaperLayoutsAreReturnedInTabOrder()
    {
        var path = Save(document =>
        {
            document.PaperSpace.Layout.TabOrder = 10;
            document.PaperSpace.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(10, 0, 0)));

            var earlierLayout = new ACadSharp.Objects.Layout("Earlier") { TabOrder = 2 };
            document.Layouts.Add(earlierLayout);
            earlierLayout.AssociatedBlock.Entities.Add(new Line(new XYZ(20, 0, 0), new XYZ(30, 0, 0)));
        });

        DxfLoadOutcome? outcome = null;
        try
        {
            outcome = DXFLoader.Load(path);

            Assert.Equal(new[] { "Earlier", "Layout1" }, outcome.Layouts!.Select(layout => layout.Name));
        }
        finally
        {
            DisposeDxfLoadOutcome(outcome);
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("viewport_frozen_layers.dxf", "Layout1")]
    [InlineData("text_in_viewports.dxf", "Layout1")]
    [InlineData("image/viewports.dxf", "Layout1")]
    [InlineData("VP4.dxf", null)]
    [InlineData("Minimal_DXF_AC1021.dxf", null)]
    public void InitialPaperLayoutMatchesSavedTab(string file, string? expectedPaperLayout)
    {
        var outcome = DXFLoader.Load(Path.Combine(TestAssets.ExamplesDxfDirectory!, file));
        try
        {
            Assert.NotNull(outcome.Scene);
            var initial = outcome.Layouts!.SingleOrDefault(layout => layout.IsInitiallyActive);
            Assert.Equal(expectedPaperLayout, initial?.Name);
            if (initial != null)
                Assert.NotEmpty(initial.Viewports);
        }
        finally
        {
            DisposeDxfLoadOutcome(outcome);
        }
    }

    [Theory]
    [InlineData(false, "*Paper_Space", true, "Detail")]
    [InlineData(false, "*PAPER_SPACE", false, "Detail")]
    [InlineData(false, "*Paper_Space1", true, null)]
    [InlineData(true, "*Paper_Space", true, null)]
    [InlineData(null, "*Paper_Space", true, null)]
    public void InitialPaperLayoutUsesUnsuffixedBlockRegardlessOfTabOrder(
        bool? showModelSpace, string blockName, bool hasPaperEntity, string? expectedPaperLayout)
    {
        var document = new CadDocument();
        var current = document.PaperSpace.Layout;
        current.Name = "Detail";
        current.TabOrder = 2;
        if (hasPaperEntity)
            current.AssociatedBlock.Entities.Add(new Line(XYZ.Zero, XYZ.AxisX));
        var first = new ACadSharp.Objects.Layout("Overview", "*Paper_Space0") { TabOrder = 1 };
        document.Layouts.Add(first);
        first.AssociatedBlock.Entities.Add(new Line(XYZ.Zero, XYZ.AxisY));

        var config = new DxfWriterConfiguration();
        if (showModelSpace.HasValue)
            config.AddHeaderVariable("$TILEMODE");
        document.Header.ShowModelSpace = showModelSpace.GetValueOrDefault();
        var path = Path.Combine(Path.GetTempPath(), $"initial-layout-{Guid.NewGuid():N}.dxf");
        DxfLoadOutcome? outcome = null;
        try
        {
            DxfWriter.Write(path, document, configuration: config);
            // The writer protects the reserved block name. Vary only its exact DXF values, preserving *Paper_Space0.
            if (blockName != BlockRecord.PaperSpaceName)
            {
                var lines = File.ReadAllLines(path);
                Assert.Contains(BlockRecord.PaperSpaceName, lines);
                File.WriteAllLines(path, lines.Select(line => line == BlockRecord.PaperSpaceName ? blockName : line));
            }
            outcome = DXFLoader.Load(path);
            Assert.NotNull(outcome.Scene);
            Assert.Equal(new[] { "Overview", "Detail" }, outcome.Layouts!.Select(layout => layout.Name));
            var initial = outcome.Layouts!.SingleOrDefault(layout => layout.IsInitiallyActive);
            Assert.Equal(expectedPaperLayout, initial?.Name);
            if (initial != null)
                Assert.Equal(hasPaperEntity, initial.PaperScene.Vertices.Count > 0);
        }
        finally
        {
            DisposeDxfLoadOutcome(outcome);
            File.Delete(path);
        }
    }

    [Fact]
    public void PaperSpaceNestedBlockGeometryLoadsIntoItsOwnScene()
    {
        var innerBlock = new DxfTestBlock("PaperInnerBlock");
        innerBlock.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(10, 0, 0)));
        var outerBlock = new DxfTestBlock("PaperOuterBlock");
        outerBlock.Entities.Add(new DxfTestInsert(innerBlock, new XYZ(5, 0, 0)));
        var path = Save(document =>
        {
            document.BlockRecords.Add(innerBlock);
            document.BlockRecords.Add(outerBlock);
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(20, 0, 0)));
            document.PaperSpace.Entities.Add(new DxfTestInsert(outerBlock, new XYZ(100, 100, 0)));
        });

        DxfLoadOutcome? outcome = null;
        try
        {
            outcome = DXFLoader.Load(path);
            var layout = Assert.Single(outcome.Layouts!);

            Assert.Single(outcome.Scene!.EntityMappings);
            Assert.Single(layout.PaperScene.EntityMappings);
            Assert.NotEmpty(layout.PaperScene.Layers.SelectMany(layer => layer.Drawables));
            Assert.NotEmpty(outcome.Scene.Layers.SelectMany(layer => layer.Drawables));
        }
        finally
        {
            DisposeDxfLoadOutcome(outcome);
            File.Delete(path);
        }
    }

    [Fact]
    public void LayoutViewportWithInfiniteLinesDoesNotReportRecomputeDegradation()
    {
        var path = Save(document =>
        {
            document.Entities.Add(new Ray(new XYZ(0, 0, 0), XYZ.AxisX));
            document.Entities.Add(new XLine(new XYZ(0, 0, 0), XYZ.AxisY));
            document.PaperSpace.Entities.Add(new Line(new XYZ(10, 10, 0), new XYZ(20, 10, 0)));
            document.PaperSpace.Layout.AddViewport(new Viewport
            {
                Center = new XYZ(50, 40, 0),
                Width = 80,
                Height = 60,
                ViewHeight = 120,
                ViewTarget = XYZ.Zero,
                ViewDirection = XYZ.AxisZ
            });
        });

        DxfLoadOutcome? outcome = null;
        try
        {
            outcome = DXFLoader.Load(path);
            Assert.NotNull(outcome.Scene);
            Assert.DoesNotContain(outcome.Result.Issues, issue =>
                issue.EntityType == "VIEWPORT" &&
                issue.Message.Contains("RAY", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            DisposeDxfLoadOutcome(outcome);
            File.Delete(path);
        }
    }

    [Fact]
    public void NonRectangularViewportClippingProducesADegradationIssue()
    {
        var path = Save(document =>
        {
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(10, 0, 0)));
            document.PaperSpace.Layout.AddViewport(new Viewport
            {
                Center = new XYZ(50, 40, 0),
                Width = 80,
                Height = 60,
                ViewHeight = 120,
                ViewTarget = XYZ.Zero,
                ViewDirection = XYZ.AxisZ,
                Status = ViewportStatusFlags.NonRectangularClipping
            });
        });

        DxfLoadOutcome? outcome = null;
        try
        {
            outcome = DXFLoader.Load(path);

            Assert.Equal(DxfLoadStatus.PartialSuccess, outcome.Result.Status);
            Assert.Contains(outcome.Result.Issues, issue =>
                issue.EntityType == "VIEWPORT" && issue.Kind == DxfLoadIssueKind.StyleDegraded &&
                issue.Message.Contains("non-rectangular", StringComparison.OrdinalIgnoreCase));
            Assert.Single(Assert.Single(outcome.Layouts!).Viewports);
        }
        finally
        {
            DisposeDxfLoadOutcome(outcome);
            File.Delete(path);
        }
    }

    [Fact]
    public void UnresolvedRaysInsideAnInsertCountAsOneSkippedTopLevelEntity()
    {
        var block = new DxfTestBlock("RayBlock");
        block.Entities.Add(new Ray(new XYZ(0, 0, 0), new XYZ(1, 0, 0)));
        block.Entities.Add(new Ray(new XYZ(0, 1, 0), new XYZ(0, 1, 0)));
        var path = Save(document => document.Entities.Add(new DxfTestInsert(block, new XYZ(0, 0, 0))));

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.PartialSuccess, outcome.Result.Status);
            Assert.Equal(0, outcome.Result.LoadedEntityCount);
            Assert.Equal(1, outcome.Result.SkippedEntityCount);
            Assert.False(outcome.Scene!.AABB.IsValid);
            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void InsertWithFiniteGeometryKeepsAnInfiniteChildOutsideTheInitialBounds()
    {
        var block = new DxfTestBlock("MixedGeometryBlock");
        block.Entities.Add(new Line(new XYZ(0, 1, 0), new XYZ(1, 1, 0)));
        block.Entities.Add(new Ray(new XYZ(100, 100, 0), new XYZ(1, 0, 0)));
        var path = Save(document =>
        {
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(10, 0, 0)));
            document.Entities.Add(new DxfTestInsert(block, new XYZ(0, 0, 0)));
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(2, outcome.Result.LoadedEntityCount);
            Assert.Equal(0, outcome.Result.SkippedEntityCount);
            Assert.Contains(outcome.Scene!.Layers.SelectMany(layer => layer.Drawables), mesh => mesh.InfiniteLine.HasValue);
            Assert.DoesNotContain(outcome.Result.Issues, issue => issue.Kind == DxfLoadIssueKind.StyleDegraded);
            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void InsertIsExplodedExactlyOnceWithItsTransform()
    {
        var block = new DxfTestBlock("SingleLineBlock");
        block.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(1, 0, 0)));
        var path = Save(document =>
        {
            document.Entities.Add(new DxfTestInsert(block, new XYZ(10, 20, 0)));
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(1, outcome.Result.LoadedEntityCount);
            Assert.Equal(2, outcome.Scene!.Vertices.Count);
            Assert.Equal(10, outcome.Scene.Vertices[0].Position.X);
            Assert.Equal(20, outcome.Scene.Vertices[0].Position.Y);
            Assert.Equal(11, outcome.Scene.Vertices[1].Position.X);
            Assert.Equal(20, outcome.Scene.Vertices[1].Position.Y);
            var entity = Assert.Single(outcome.Scene.EntityMappings.Values);
            var geometryRange = Assert.Single(entity.GeometryRanges);
            var geometry = Assert.Single(outcome.Scene.Layers.SelectMany(layer => layer.Drawables));
            Assert.False(string.IsNullOrWhiteSpace(entity.Handle));
            Assert.Same(entity, geometryRange.Entity);
            Assert.Equal(entity.Handle, geometryRange.Entity.Handle);
            Assert.Equal(geometry.Id, geometryRange.GeometryId);
            Assert.True(outcome.Scene.TryGetSceneEntityId(entity.Handle!, out var mappedEntityId));
            Assert.Equal(entity.Id, mappedEntityId);

            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [SkippableFact]
    public void MultiInsertWithAttributesLoadsEveryCellAndRoundTripsItsArrayData()
    {
        TestAssets.SkipUnlessAvailable();
        var fixturePath = Path.Combine(TestAssets.ExamplesDxfDirectory!, "multi_insert_with_attribs.dxf");
        var document = DxfReader.Read(fixturePath)!;
        var insert = Assert.Single(document.Entities.OfType<Insert>());

        Assert.Equal((ushort)5, insert.ColumnCount);
        Assert.Equal((ushort)5, insert.RowCount);
        Assert.Equal(10.0, insert.ColumnSpacing);
        Assert.Equal(10.0, insert.RowSpacing);
        Assert.Equal(3, insert.Attributes.Count);

        var clone = Assert.IsType<Insert>(insert.Clone());
        Assert.Equal(insert.ColumnCount, clone.ColumnCount);
        Assert.Equal(insert.RowCount, clone.RowCount);
        Assert.Equal(insert.ColumnSpacing, clone.ColumnSpacing);
        Assert.Equal(insert.RowSpacing, clone.RowSpacing);

        var allCells = insert.Explode();
        var oneCell = insert.Explode(0, 0).ToList();
        Assert.Equal(oneCell.Count * 25, Enumerable.Range(0, insert.RowCount)
            .SelectMany(row => Enumerable.Range(0, insert.ColumnCount).SelectMany(column => insert.Explode(row, column))).Count());
        var transformation = insert.GetTransformation();
        foreach (var attribute in insert.Attributes)
        {
            for (var row = 0; row < insert.RowCount; row++)
            {
                for (var column = 0; column < insert.ColumnCount; column++)
                {
                    var text = Assert.Single(
                        insert.Explode(row, column).OfType<TextEntity>(),
                        entity => entity.Value == attribute.Value);
                    var expectedPosition = attribute.InsertPoint + transformation * new XYZ(
                        column * insert.ColumnSpacing,
                        row * insert.RowSpacing,
                        0);
                    Assert.Equal(expectedPosition.X, text.InsertPoint.X, 3);
                    Assert.Equal(expectedPosition.Y, text.InsertPoint.Y, 3);
                    Assert.Equal(expectedPosition.Z, text.InsertPoint.Z, 3);
                }
            }
        }

        var roundTripPath = Path.Combine(Path.GetTempPath(), $"cadviewer-minsert-roundtrip-{Guid.NewGuid():N}.dxf");
        try
        {
            DxfWriter.Write(roundTripPath, document);
            var roundTripped = DxfReader.Read(roundTripPath)!;
            var roundTrippedInsert = Assert.Single(roundTripped.Entities.OfType<Insert>());
            Assert.Equal(insert.ColumnCount, roundTrippedInsert.ColumnCount);
            Assert.Equal(insert.RowCount, roundTrippedInsert.RowCount);
            Assert.Equal(insert.ColumnSpacing, roundTrippedInsert.ColumnSpacing);
            Assert.Equal(insert.RowSpacing, roundTrippedInsert.RowSpacing);
        }
        finally
        {
            File.Delete(roundTripPath);
        }

        var singleCellDocument = DxfReader.Read(fixturePath)!;
        var singleCellInsert = Assert.Single(singleCellDocument.Entities.OfType<Insert>());
        singleCellInsert.ColumnCount = 1;
        singleCellInsert.RowCount = 1;
        singleCellInsert.ColumnSpacing = 0;
        singleCellInsert.RowSpacing = 0;
        var singleCellPath = Path.Combine(Path.GetTempPath(), $"cadviewer-minsert-single-{Guid.NewGuid():N}.dxf");
        DxfLoadOutcome? singleCellOutcome = null;
        DxfLoadOutcome? arrayOutcome = null;
        try
        {
            DxfWriter.Write(singleCellPath, singleCellDocument);
            singleCellOutcome = DXFLoader.Load(singleCellPath);
            arrayOutcome = DXFLoader.Load(fixturePath);

            Assert.True(singleCellOutcome.Scene != null, singleCellOutcome.Result.ErrorMessage);
            Assert.True(arrayOutcome.Scene != null, arrayOutcome.Result.ErrorMessage);
            Assert.Equal(DxfLoadStatus.Success, arrayOutcome.Result.Status);
            Assert.Equal(1, arrayOutcome.Result.LoadedEntityCount);
            Assert.Equal(0, arrayOutcome.Result.SkippedEntityCount);
            Assert.Equal(1, arrayOutcome.Profile!.InsertExplodeFallbacks);
            var singleTriangleVertices = singleCellOutcome.Scene.Layers
                .SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.primitiveType == GeometryPrimitive.Triangles)
                .Sum(mesh => (int)mesh.vertexCount);
            var arrayTriangleVertices = arrayOutcome.Scene!.Layers
                .SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.primitiveType == GeometryPrimitive.Triangles)
                .Sum(mesh => (int)mesh.vertexCount);
            Assert.Equal(singleTriangleVertices * 25, arrayTriangleVertices);

            var expectedMin = new Vec3(float.MaxValue);
            var expectedMax = new Vec3(float.MinValue);
            var arrayTransformation = insert.GetTransformation();
            for (var row = 0; row < insert.RowCount; row++)
            {
                for (var column = 0; column < insert.ColumnCount; column++)
                {
                    var offset = arrayTransformation * new XYZ(
                        column * insert.ColumnSpacing,
                        row * insert.RowSpacing,
                        0);
                    var delta = new Vec3((float)offset.X, (float)offset.Y, (float)offset.Z);
                    expectedMin = Vec3.ComponentMin(expectedMin, singleCellOutcome.Scene.AABB.Min + delta);
                    expectedMax = Vec3.ComponentMax(expectedMax, singleCellOutcome.Scene.AABB.Max + delta);
                }
            }

            Assert.InRange(Math.Abs(arrayOutcome.Scene.AABB.Min.X - expectedMin.X), 0, 0.01f);
            Assert.InRange(Math.Abs(arrayOutcome.Scene.AABB.Min.Y - expectedMin.Y), 0, 0.01f);
            Assert.InRange(Math.Abs(arrayOutcome.Scene.AABB.Max.X - expectedMax.X), 0, 0.01f);
            Assert.InRange(Math.Abs(arrayOutcome.Scene.AABB.Max.Y - expectedMax.Y), 0, 0.01f);
        }
        finally
        {
            singleCellOutcome?.Scene?.Dispose();
            arrayOutcome?.Scene?.Dispose();
            File.Delete(singleCellPath);
        }
    }

    [Fact]
    public void MultiInsertTemplatePathTransformsEveryArrayCell()
    {
        var block = new DxfTestBlock("ArrayLineBlock");
        block.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(1, 0, 0)));
        var path = Save(document =>
        {
            document.Entities.Add(new DxfTestInsert(block, new XYZ(100, 200, 0))
            {
                ColumnCount = 3,
                RowCount = 2,
                ColumnSpacing = 5,
                RowSpacing = 7,
                Rotation = 90
            });
        });

        try
        {
            var source = DxfReader.Read(path)!;
            var insert = Assert.Single(source.Entities.OfType<Insert>());
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(1, outcome.Result.LoadedEntityCount);
            Assert.Equal(0, outcome.Result.SkippedEntityCount);
            Assert.Equal(1, outcome.Profile!.InsertTemplateInstantiations);
            Assert.Equal(0, outcome.Profile.InsertExplodeFallbacks);
            Assert.Equal(12, outcome.Scene!.Vertices.Count);

            var transformation = insert.GetTransformation();
            for (var row = 0; row < insert.RowCount; row++)
            {
                for (var column = 0; column < insert.ColumnCount; column++)
                {
            var expectedStart = insert.InsertPoint + transformation * new XYZ(
                        column * insert.ColumnSpacing,
                        row * insert.RowSpacing,
                        0);
                    Assert.Contains(
                        outcome.Scene.Vertices,
                        vertex => Nearly(vertex.Position, (float)expectedStart.X, (float)expectedStart.Y));
                }
            }

            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void InsertWithInvalidArrayCountsIsReportedAndSkipped()
    {
        var block = new DxfTestBlock("InvalidArrayBlock");
        block.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(1, 0, 0)));
        var path = Save(document =>
        {
            document.Entities.Add(new DxfTestInsert(block)
            {
                ColumnCount = 0,
                RowCount = 2,
                ColumnSpacing = 5,
                RowSpacing = 7
            });
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.PartialSuccess, outcome.Result.Status);
            Assert.Equal(0, outcome.Result.LoadedEntityCount);
            Assert.Equal(1, outcome.Result.SkippedEntityCount);
            Assert.Contains(
                outcome.Result.Issues,
                issue => issue.Kind == DxfLoadIssueKind.ConversionFailed &&
                         issue.Message.Contains("counts must be positive", StringComparison.Ordinal));
            Assert.False(outcome.Scene!.AABB.IsValid);
            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RepeatedInsertsReuseBlockTemplateGeometry()
    {
        var block = new DxfTestBlock("SharedCircleBlock");
        block.Entities.Add(new Circle(new XYZ(0, 0, 0), 5));
        var path = Save(document =>
        {
            document.Entities.Add(new DxfTestInsert(block, new XYZ(0, 0, 0)));
            document.Entities.Add(new DxfTestInsert(block, new XYZ(100, 0, 0)));
            document.Entities.Add(new DxfTestInsert(block, new XYZ(0, 100, 0)));
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(3, outcome.Result.LoadedEntityCount);
            // Template reuse still emits transformed geometry; coalesce may pack the three circles together.
            Assert.True(outcome.Scene!.Vertices.Count >= 32 * 3);
            Assert.Contains(outcome.Scene.Vertices, vertex => Math.Abs(vertex.Position.X - 105) < 0.1f);
            Assert.Contains(outcome.Scene.Vertices, vertex => Math.Abs(vertex.Position.Y - 105) < 0.1f);
            Assert.True(outcome.Scene.Layers.Sum(layer => layer.Drawables.Count) >= 1);
            Assert.True(outcome.Scene.Layers.Sum(layer => layer.Drawables.Count) <= 3);

            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void PolyfaceBoundsUseTheMeshVertexOffset()
    {
        var polyface = new PolyfaceMesh(
            new[]
            {
                new XYZ(100, 100, 0),
                new XYZ(110, 100, 0),
                new XYZ(110, 110, 0)
            },
            new[] { new short[] { 1, 2, 3 } });
        var path = Save(document =>
        {
            document.Entities.Add(new Line(new XYZ(-100, -100, 0), new XYZ(-90, -100, 0)));
            document.Entities.Add(polyface);
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(new Vec3(-100, -100, 0), outcome.Scene!.AABB.Min);
            Assert.Equal(new Vec3(110, 110, 0), outcome.Scene.AABB.Max);

            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void PolyfaceSkipsInvisibleEdges()
    {
        var polyface = new PolyfaceMesh(
            new[]
            {
                new XYZ(0, 0, 0),
                new XYZ(10, 0, 0),
                new XYZ(10, 10, 0)
            },
            new[] { new short[] { -1, 2, 3 } });
        var path = Save(document => document.Entities.Add(polyface));

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Empty(outcome.Scene!.Indices);
            var meshes = outcome.Scene.Layers.Single(layer => layer.Name == "0").Drawables;
            Assert.Contains(meshes, mesh => mesh.primitiveType == GeometryPrimitive.Lines && mesh.vertexCount == 4);
            Assert.Contains(meshes, mesh => mesh.primitiveType == GeometryPrimitive.Triangles && mesh.vertexCount == 3);
            var edgeMesh = Assert.Single(meshes, mesh => mesh.primitiveType == GeometryPrimitive.Lines);
            Assert.Equal(
                new[]
                {
                    new Vec3(10, 0, 0),
                    new Vec3(10, 10, 0),
                    new Vec3(10, 10, 0),
                    new Vec3(0, 0, 0),
                },
                outcome.Scene.Vertices.Skip(edgeMesh.vertexOffset).Take((int)edgeMesh.vertexCount).Select(vertex => vertex.Position));
            Assert.Equal(2, meshes.Count);

            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SceneEntitiesPreserveTypeAndLayerForEntitySummaries()
    {
        var path = Save(document =>
        {
            var layerA = new DxfTestLayer("LayerA");
            var layerB = new DxfTestLayer("LayerB");
            document.Layers.Add(layerA);
            document.Layers.Add(layerB);
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(10, 0, 0)) { Layer = layerA });
            document.Entities.Add(new Circle(new XYZ(5, 5, 0), 2) { Layer = layerB });
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(2, outcome.Scene!.EntityMappings.Count);

            var byType = outcome.Scene.EntityMappings.Values.ToDictionary(
                mapping => mapping.EntityType!,
                mapping => mapping);

            Assert.Equal("LayerA", byType["Line"].LayerName);
            Assert.False(string.IsNullOrWhiteSpace(byType["Line"].Handle));
            Assert.NotEmpty(byType["Line"].GeometryRanges);
            Assert.True(byType["Line"].AABB.IsValid);

            Assert.Equal("LayerB", byType["Circle"].LayerName);
            Assert.False(string.IsNullOrWhiteSpace(byType["Circle"].Handle));
            Assert.NotEmpty(byType["Circle"].GeometryRanges);
            Assert.True(byType["Circle"].AABB.IsValid);

            var summaries = outcome.Scene.EntityMappings.Values
                .OrderBy(mapping => mapping.Id)
                .Select(mapping => new ViewerEntitySummary
                {
                    Id = mapping.Id,
                    Handle = mapping.Handle,
                    EntityType = mapping.EntityType,
                    LayerName = mapping.LayerName,
                    HasGeometry = mapping.GeometryRanges.Count > 0 && mapping.AABB.IsValid
                })
                .ToArray();

            Assert.Equal(2, summaries.Length);
            Assert.All(summaries, summary => Assert.True(summary.HasGeometry));
            Assert.Contains(summaries, summary => summary.EntityType == "Line" && summary.LayerName == "LayerA");
            Assert.Contains(summaries, summary => summary.EntityType == "Circle" && summary.LayerName == "LayerB");

            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void HidingAnEntityMeshRebuildsBatchesWithoutDroppingSpatialChunks()
    {
        var path = Save(document =>
        {
            var layerA = new DxfTestLayer("LayerA");
            var layerB = new DxfTestLayer("LayerB");
            document.Layers.Add(layerA);
            document.Layers.Add(layerB);
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(10, 0, 0)) { Layer = layerA });
            document.Entities.Add(new Line(new XYZ(0, 5, 0), new XYZ(10, 5, 0)) { Layer = layerB });
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            var scene = outcome.Scene!;
            var lineEntity = Assert.Single(scene.EntityMappings.Values, mapping => mapping.EntityType == "Line" && mapping.LayerName == "LayerA");
            Assert.NotEmpty(lineEntity.GeometryRanges);

            var geometries = scene.Layers.SelectMany(layer => layer.Drawables).ToArray();
            var commandsBefore = geometries.Count(geometry => geometry.IsVisible);
            Assert.Equal(2, commandsBefore);

            Assert.True(scene.SetEntityVisibility(lineEntity.Id, false));

            var meshCountBefore = scene.Layers.Sum(layer => layer.Drawables.Count);
            scene.RebuildDrawBatches();

            Assert.Equal(meshCountBefore, scene.Layers.Sum(layer => layer.Drawables.Count));
            Assert.Equal(1, geometries.Count(geometry => geometry.IsVisible));
            Assert.False(lineEntity.Visible);
            var hiddenGeometryIds = lineEntity.GeometryRanges.Select(range => range.GeometryId).ToHashSet();
            Assert.Contains(
                geometries,
                geometry => hiddenGeometryIds.Contains(geometry.Id) && !geometry.IsVisible);

            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TextGeometryIsAddedToItsOwnLayer()
    {
        var path = Save(document =>
        {
            var textLayer = new DxfTestLayer("TextLayer");
            document.Layers.Add(textLayer);
            var background = new Line(new XYZ(0, 0, 0), new XYZ(10, 0, 0));
            document.Entities.Add(background);
            document.Entities.Add(new Text("A", new XY(0, 0), 10) { Layer = textLayer });
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            var textLayer = outcome.Scene!.Layers.Single(layer => layer.Name == "TextLayer");
            var defaultLayer = outcome.Scene.Layers.Single(layer => layer.Name == "0");
            var textEntity = Assert.Single(outcome.Scene.Entities, entity => entity.EntityType == "Text");
            var textGeometry = textLayer.Drawables.Where(mesh => mesh.EntityRanges.Any(range => range.Entity.Id == textEntity.Id) &&
                mesh.primitiveType is GeometryPrimitive.Lines or GeometryPrimitive.Triangles);
            Assert.NotEmpty(textGeometry);
            Assert.DoesNotContain(defaultLayer.Drawables, mesh => mesh.EntityRanges.Any(range => range.Entity.Id == textEntity.Id));

            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(TextAlignment.BaselineLeft, true, false, 0)]
    [InlineData(TextAlignment.BaselineCenter, true, false, 0)]
    [InlineData(TextAlignment.TopCenter, false, true, 0)]
    [InlineData(TextAlignment.MiddleRight, true, true, 0)]
    [InlineData(TextAlignment.BaselineLeft, true, false, 37)]
    [InlineData(TextAlignment.BaselineCenter, true, false, 123)]
    [InlineData(TextAlignment.TopCenter, false, true, -55)]
    [InlineData(TextAlignment.MiddleRight, true, true, 60)]
    public void TextGenerationFlagsMirrorShxFallbackGeometryAroundItsInsertionPoint(
        TextAlignment alignment,
        bool backward,
        bool upsideDown,
        double rotation)
    {
        var insertionPoint = new XY(10, 20);
        var style = new DxfTestTextStyle("ShxMirror", "txt.shx");
        // One polygon keeps triangle correspondence stable when rotated geometry filters degenerate triangles.
        var original = LoadTextGeometry(new Text("L", insertionPoint, 5)
        {
            Style = style,
            Alignment = alignment,
            Rotation = rotation
        });
        var mirrored = LoadTextGeometry(new Text("L", insertionPoint, 5)
        {
            Style = style,
            Alignment = alignment,
            Rotation = rotation,
            IsBackward = backward,
            IsUpsideDown = upsideDown
        });

        Assert.Equal(original.Length, mirrored.Length);
        Assert.NotEmpty(original);
        var angle = rotation * Math.PI / 180;
        var baseline = new Vec3((float)Math.Cos(angle), (float)Math.Sin(angle), 0);
        var vertical = new Vec3(-baseline.Y, baseline.X, 0);
        var anchor = new Vec3((float)insertionPoint.X, (float)insertionPoint.Y, 0);
        for (var index = 0; index < original.Length; index++)
        {
            var relative = original[index] - anchor;
            var expected = original[index];
            if (backward)
                expected -= 2 * Vec3.Dot(relative, baseline) * baseline;
            if (upsideDown)
                expected -= 2 * Vec3.Dot(relative, vertical) * vertical;
            Assert.InRange(Math.Abs(expected.X - mirrored[index].X), 0, 1e-4f);
            Assert.InRange(Math.Abs(expected.Y - mirrored[index].Y), 0, 1e-4f);
            Assert.Equal(expected.Z, mirrored[index].Z);
        }
    }

    [Fact]
    public void TextTriangleMeshesStayFilledAcrossStylesInsteadOfMeshEdges()
    {
        var path = Save(document =>
        {
            var style = new DxfTestTextStyle("ArialOutline", "arial.ttf");
            document.TextStyles.Add(style);
            document.Entities.Add(new Text("EDGE", new XY(0, 0), 10) { Style = style });
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            var textMeshes = outcome.Scene!.Layers
                .SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.primitiveType == GeometryPrimitive.Triangles)
                .ToArray();
            Assert.NotEmpty(textMeshes);
            Assert.All(textMeshes, mesh =>
            {
                Assert.True(mesh.RenderState.IsAnnotationFill);
                Assert.False(mesh.HasMeshEdges);
            });

            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void CenteredTextUsesItsAlignmentPointAsTheHorizontalCenter()
    {
        var text = new Text("X", new XY(100, 20), 10)
        {
            Alignment = TextAlignment.BaselineCenter,
            Style = new DxfTestTextStyle("CenteredSimplex", "simplex.shx")
        };
        var path = Save(document =>
        {
            document.TextStyles.Add(text.Style!);
            document.Entities.Add(text);
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            var mesh = Assert.Single(outcome.Scene!.Layers.SelectMany(layer => layer.Drawables), item => item.primitiveType == GeometryPrimitive.Lines);
            var vertices = outcome.Scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount).Select(vertex => vertex.Position).ToArray();
            var geometry = FontLoader.GetFontGeometry("X", BundledStrokeFonts.Latin, "FangSong", 10);
            var localXs = Enumerable.Range(0, geometry.ShapeLineSegments.Length / 2)
                .Select(index => geometry.ShapeLineSegments[index * 2])
                .ToArray();
            var textWidth = FontLoader.MeasureWidth("X", BundledStrokeFonts.Latin, "FangSong", 10);
            var centerX = (vertices.Min(vertex => vertex.X) + vertices.Max(vertex => vertex.X)) / 2.0;
            var expectedCenterX = 100 - textWidth / 2 + (localXs.Min() + localXs.Max()) / 2;
            Assert.InRange(Math.Abs(centerX - expectedCenterX), 0, 0.01);
            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TextStyleWithoutFontUsesBundledStrokeFontByDefault()
    {
        var style = new DxfTestTextStyle("NoFont", string.Empty);
        var text = new Text("ABC", XY.Zero, 10) { Style = style };
        var path = Save(document =>
        {
            document.TextStyles.Add(style);
            document.Entities.Add(text);
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            try
            {
                Assert.NotNull(outcome.Scene);
                Assert.Single(
                    outcome.Scene!.Layers.SelectMany(layer => layer.Drawables),
                    drawable => drawable.primitiveType == GeometryPrimitive.Lines);
            }
            finally
            {
                outcome.Scene?.Dispose();
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [SkippableFact]
    public void UncommonPoint4AAUsesTheDrawingPointStyle()
    {
        TestAssets.SkipUnlessAvailable();
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "uncommon.dxf");
        var outcome = DXFLoader.Load(path);
        var scene = Assert.IsType<SceneGraph>(outcome.Scene);

        try
        {
            Assert.Equal(DxfLoadStatus.PartialSuccess, outcome.Result.Status);
            Assert.Equal(35, scene.PointDisplayMode);
            Assert.Equal(0.8f, scene.PointDisplaySize);
            Assert.True(scene.TryGetSceneEntityId("4AA", out var entityId));
            Assert.True(scene.TryGetSceneEntity(entityId, out var entity));
            Assert.Equal("Point", entity!.EntityType);
            var pointGeometry = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables), geometry =>
                geometry.primitiveType == GeometryPrimitive.Points &&
                geometry.RenderState.PointMarkerStyle == PointMarkerStyle.AutoCad &&
                geometry.EntityRanges.Any(range => range.Entity.Id == entityId));
            var point = scene.Vertices[pointGeometry.vertexOffset].Position;
            Assert.Equal(new Vec3(34.343067f, 46.398247f, 0f), point);
        }
        finally
        {
            scene.Dispose();
        }
    }

    [Fact]
    public void ModelSpaceAttributeDefinitionsPreserveLeftCenterAndRightAlignment()
    {
        var alignments = new[]
        {
            (Tag: "LEFT", AnchorX: 100.0, Alignment: TextAlignment.BaselineLeft),
            (Tag: "CENTER", AnchorX: 300.0, Alignment: TextAlignment.BaselineCenter),
            (Tag: "RIGHT", AnchorX: 500.0, Alignment: TextAlignment.BaselineRight)
        };
        var path = Save(document =>
        {
            var style = new DxfTestTextStyle("DefinitionSimplex", "simplex.shx");
            document.TextStyles.Add(style);
            var modelSpace = document.ModelSpace;
            foreach (var (tag, anchorX, alignment) in alignments)
            {
                modelSpace.Entities.Add(new DxfTestAttributeDefinition(tag, 10, DxfTestTextStyle.Default)
                {
                    Value = tag,
                    Position = new XYZ(anchorX, 20, 0),
                    Alignment = alignment,
                    Style = style
                });
            }
        });

        try
        {
            var document = DxfReader.Read(path);
            Assert.NotNull(document);
            var definitions = document!.Layouts[ACadSharp.Objects.Layout.ModelLayoutName].AssociatedBlock.AttributeDefinitions
                .ToDictionary(definition => definition.Tag, StringComparer.OrdinalIgnoreCase);
            var outcome = DXFLoader.Load(path);

            try
            {
                Assert.NotNull(outcome.Scene);
                foreach (var (tag, anchorX, alignment) in alignments)
                {
                    var definition = definitions[tag];
                    Assert.Equal(alignment, definition.GetAlignment());
                    var entity = Assert.Single(outcome.Scene!.Entities, item => item.Handle == Handle(definition.Handle));
                    var bounds = entity.AABB;
                    Assert.True(bounds.IsValid);
                    var geometry = FontLoader.GetFontGeometry(tag, BundledStrokeFonts.Latin, "FangSong", (float)definition.Height);
                    var localXs = geometry.ShapeLineSegments.Where((_, index) => index % 2 == 0).ToArray();
                    var textWidth = FontLoader.MeasureWidth(tag, BundledStrokeFonts.Latin, "FangSong", (float)definition.Height);
                    var baselineStart = alignment switch
                    {
                        TextAlignment.BaselineLeft => anchorX,
                        TextAlignment.BaselineCenter => anchorX - textWidth / 2.0,
                        TextAlignment.BaselineRight => anchorX - textWidth,
                        _ => throw new InvalidOperationException($"Unexpected alignment {alignment}.")
                    };
                    Assert.InRange(Math.Abs(bounds.Min.X - (baselineStart + localXs.Min())), 0, 0.01);
                    Assert.InRange(Math.Abs(bounds.Max.X - (baselineStart + localXs.Max())), 0, 0.01);
                }
            }
            finally
            {
                outcome.Scene?.Dispose();
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ModelSpaceAttributeDefinitionsRenderTagInsteadOfDefaultValue()
    {
        var specs = new[]
        {
            (Tag: "TAG_NORM", Value: "LONG_DEFAULT_VALUE_FOR_NORMAL_ATTDEF", AnchorX: 100.0, Flags: AttributeFlags.None),
            (Tag: "TAG_HID", Value: "LONG_DEFAULT_VALUE_FOR_HIDDEN_ATTDEF", AnchorX: 400.0, Flags: AttributeFlags.Hidden),
            (Tag: "TAG_CON", Value: "LONG_DEFAULT_VALUE_FOR_CONSTANT_ATTDEF", AnchorX: 700.0, Flags: AttributeFlags.Constant)
        };
        var path = Save(document =>
        {
            // Loose ATTDEF entities remain visible and display their Tag in ModelSpace even when
            // $ATTMODE is Off (0) or the definition has Hidden/Constant flags.
            document.Header.AttributeVisibility = AttributeVisibilityMode.None;
            var style = new DxfTestTextStyle("AttdefTagSimplex", "simplex.shx");
            document.TextStyles.Add(style);
            foreach (var (tag, value, anchorX, flags) in specs)
            {
                document.ModelSpace.Entities.Add(new DxfTestAttributeDefinition(tag, 10, style)
                {
                    Value = value,
                    Flags = flags,
                    Position = new XYZ(anchorX, 20, 0),
                    Alignment = TextAlignment.BaselineCenter
                });
            }
        });

        try
        {
            var source = DxfReader.Read(path);
            Assert.NotNull(source);
            var definitions = source!.ModelSpace.AttributeDefinitions
                .ToDictionary(definition => definition.Tag, StringComparer.OrdinalIgnoreCase);
            var outcome = DXFLoader.Load(path);

            try
            {
                Assert.NotNull(outcome.Scene);
                Assert.DoesNotContain(outcome.Result.Issues, issue => issue.Kind != DxfLoadIssueKind.MissingExternalResource);
                foreach (var (tag, value, anchorX, _) in specs)
                {
                    var definition = definitions[tag];
                    var entity = Assert.Single(outcome.Scene!.Entities, item => item.Handle == Handle(definition.Handle));
                    Assert.Equal("AttributeDefinition", entity.EntityType);
                    var bounds = entity.AABB;
                    Assert.True(bounds.IsValid);

                    var tagGeometry = FontLoader.GetFontGeometry(tag, BundledStrokeFonts.Latin, "FangSong", (float)definition.Height);
                    var tagLocalXs = tagGeometry.ShapeLineSegments.Where((_, index) => index % 2 == 0).ToArray();
                    var tagWidth = FontLoader.MeasureWidth(tag, BundledStrokeFonts.Latin, "FangSong", (float)definition.Height);
                    var valueWidth = FontLoader.MeasureWidth(value, BundledStrokeFonts.Latin, "FangSong", (float)definition.Height);
                    Assert.True(valueWidth > tagWidth * 2.0);

                    var baselineStart = anchorX - tagWidth / 2.0;
                    Assert.InRange(Math.Abs(bounds.Min.X - (baselineStart + tagLocalXs.Min())), 0, 0.01);
                    Assert.InRange(Math.Abs(bounds.Max.X - (baselineStart + tagLocalXs.Max())), 0, 0.01);
                }
            }
            finally
            {
                outcome.Scene?.Dispose();
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void PaperSpaceAttributeDefinitionsRenderTagInsteadOfDefaultValue()
    {
        const string tag = "PS_TAG";
        const string defaultValue = "PAPER_SPACE_DEFAULT_VALUE_THAT_MUST_NOT_RENDER";
        var path = Save(document =>
        {
            var style = new DxfTestTextStyle("PaperAttdefSimplex", "simplex.shx");
            document.TextStyles.Add(style);
            document.PaperSpace.Entities.Add(new DxfTestAttributeDefinition(tag, 10, style)
            {
                Value = defaultValue,
                Position = new XYZ(50, 30, 0),
                Alignment = TextAlignment.BaselineLeft
            });
        });

        DxfLoadOutcome? outcome = null;
        try
        {
            var source = DxfReader.Read(path);
            Assert.NotNull(source);
            var definition = Assert.Single(source!.PaperSpace.AttributeDefinitions);
            outcome = DXFLoader.Load(path);

            var layout = Assert.Single(outcome.Layouts!);
            var entity = Assert.Single(layout.PaperScene.Entities, item => item.Handle == Handle(definition.Handle));
            Assert.Equal("AttributeDefinition", entity.EntityType);
            Assert.True(entity.AABB.IsValid);

            var tagGeometry = FontLoader.GetFontGeometry(tag, BundledStrokeFonts.Latin, "FangSong", (float)definition.Height);
            var tagLocalXs = tagGeometry.ShapeLineSegments.Where((_, index) => index % 2 == 0).ToArray();
            var expectedWidth = tagLocalXs.Max() - tagLocalXs.Min();
            var valueWidth = FontLoader.MeasureWidth(defaultValue, BundledStrokeFonts.Latin, "FangSong", (float)definition.Height);
            Assert.True(valueWidth > expectedWidth * 3.0);
            Assert.InRange(Math.Abs((entity.AABB.Max.X - entity.AABB.Min.X) - expectedWidth), 0, 0.01);
        }
        finally
        {
            DisposeDxfLoadOutcome(outcome);
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(AttributeVisibilityMode.None, false, false)]
    [InlineData(AttributeVisibilityMode.Normal, true, false)]
    [InlineData(AttributeVisibilityMode.All, true, true)]
    public void InsertAttributeVisibilityFollowsAttModeAndHiddenFlag(
        AttributeVisibilityMode attMode,
        bool expectVisibleAttribute,
        bool expectHiddenAttribute)
    {
        const string visibleValue = "VIS_ATTR";
        const string hiddenValue = "HID_ATTR_VALUE";
        var path = Save(document =>
        {
            document.Header.AttributeVisibility = attMode;
            var style = new DxfTestTextStyle("AttModeSimplex", "simplex.shx");
            document.TextStyles.Add(style);
            var block = new DxfTestBlock("AttModeBlock");
            block.Entities.Add(new DxfTestAttributeDefinition("VIS", 10, style)
            {
                Value = visibleValue,
                Flags = AttributeFlags.None,
                Position = new XYZ(0, 0, 0)
            });
            block.Entities.Add(new DxfTestAttributeDefinition("HID", 10, style)
            {
                Value = hiddenValue,
                Flags = AttributeFlags.Hidden,
                Position = new XYZ(0, 20, 0)
            });
            document.BlockRecords.Add(block);
            document.Entities.Add(new DxfTestInsert(block, XYZ.Zero));
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            try
            {
                Assert.NotNull(outcome.Scene);
                Assert.DoesNotContain(outcome.Result.Issues, issue => issue.Kind != DxfLoadIssueKind.MissingExternalResource);

                var visibleVertices = FontLoader.GetFontGeometry(visibleValue, BundledStrokeFonts.Latin, "FangSong", 10f).ShapeLineSegments.Length / 2;
                var hiddenVertices = FontLoader.GetFontGeometry(hiddenValue, BundledStrokeFonts.Latin, "FangSong", 10f).ShapeLineSegments.Length / 2;
                var expectedVertices = (expectVisibleAttribute ? visibleVertices : 0) +
                                       (expectHiddenAttribute ? hiddenVertices : 0);

                var entity = Assert.Single(outcome.Scene!.Entities, item => item.EntityType == "Insert");
                var actualVertices = outcome.Scene.EntityMappings.TryGetValue(entity.Id, out var mapping)
                    ? GetTextMeshRanges(outcome.Scene, mapping).SelectMany(range => range).Count()
                    : 0;
                Assert.Equal(expectedVertices, actualVertices);
            }
            finally
            {
                outcome.Scene?.Dispose();
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(AttributeVisibilityMode.Normal, AttributeFlags.Constant, true)]
    [InlineData(AttributeVisibilityMode.Normal, AttributeFlags.Constant | AttributeFlags.Hidden, false)]
    [InlineData(AttributeVisibilityMode.All, AttributeFlags.Constant | AttributeFlags.Hidden, true)]
    [InlineData(AttributeVisibilityMode.None, AttributeFlags.Constant, false)]
    public void InsertConstantAttributeDefinitionRendersDefaultValueWithoutAttribEntity(
        AttributeVisibilityMode attMode,
        AttributeFlags flags,
        bool expectRendered)
    {
        const string tag = "CONST_TAG";
        const string constantValue = "FIXED_BLOCK_VALUE_999";
        var path = Save(document =>
        {
            document.Header.AttributeVisibility = attMode;
            var style = new DxfTestTextStyle("ConstantAttrSimplex", "simplex.shx");
            document.TextStyles.Add(style);
            var targetLayer = new DxfLayer("TitleBlock");
            document.Layers.Add(targetLayer);

            var innerBlock = new DxfTestBlock("ConstantInnerBlock");
            innerBlock.Entities.Add(new DxfTestAttributeDefinition(tag, 10, style)
            {
                Value = constantValue,
                Flags = flags,
                Layer = document.Layers["0"],
                Position = new XYZ(5, 10, 0)
            });
            document.BlockRecords.Add(innerBlock);

            var insert = new DxfTestInsert(innerBlock, new XYZ(100, 200, 0))
            {
                Layer = targetLayer
            };
            // AutoCAD omits ATTRIB sub-entities for constant ATTDEFs inside INSERT.
            insert.Attributes.Clear();
            document.Entities.Add(insert);
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            try
            {
                Assert.NotNull(outcome.Scene);
                Assert.DoesNotContain(outcome.Result.Issues, issue => issue.Kind != DxfLoadIssueKind.MissingExternalResource);

                var entity = Assert.Single(outcome.Scene!.Entities, item => item.EntityType == "Insert");
                var vertices = outcome.Scene.EntityMappings.TryGetValue(entity.Id, out var mapping)
                    ? GetTextMeshRanges(outcome.Scene, mapping).SelectMany(range => range).ToArray()
                    : [];
                if (!expectRendered)
                {
                    Assert.Empty(vertices);
                    return;
                }

                var constantGeometry = FontLoader.GetFontGeometry(constantValue, BundledStrokeFonts.Latin, "FangSong", 10f);
                var expectedVertices = constantGeometry.ShapeLineSegments.Length / 2;
                var tagVertices = FontLoader.GetFontGeometry(tag, BundledStrokeFonts.Latin, "FangSong", 10f).ShapeLineSegments.Length / 2;
                Assert.NotEqual(expectedVertices, tagVertices);
                Assert.Equal(expectedVertices, vertices.Length);

                // Layer 0 constant ATTDEF adopts the INSERT's layer and block translation (100+5, 200+10).
                var titleBlockLayer = Assert.Single(outcome.Scene.Layers, layer => layer.Name == "TitleBlock");
                Assert.NotEmpty(titleBlockLayer.Drawables);
                var localXs = constantGeometry.ShapeLineSegments.Where((_, index) => index % 2 == 0).ToArray();
                var localYs = constantGeometry.ShapeLineSegments.Where((_, index) => index % 2 == 1).ToArray();
                Assert.InRange(Math.Abs(entity.AABB.Min.X - (105.0 + localXs.Min())), 0, 0.01);
                Assert.InRange(Math.Abs(entity.AABB.Max.X - (105.0 + localXs.Max())), 0, 0.01);
                Assert.InRange(Math.Abs(entity.AABB.Min.Y - (210.0 + localYs.Min())), 0, 0.01);
                Assert.InRange(Math.Abs(entity.AABB.Max.Y - (210.0 + localYs.Max())), 0, 0.01);
            }
            finally
            {
                outcome.Scene?.Dispose();
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void InsertConstantAttributeDoesNotDuplicateWhenExplicitAttribIsPresent()
    {
        const string constantValue = "CONST_ONCE";
        var path = Save(document =>
        {
            var style = new DxfTestTextStyle("ConstantDedupSimplex", "simplex.shx");
            document.TextStyles.Add(style);
            var block = new DxfTestBlock("ConstantDedupBlock");
            block.Entities.Add(new DxfTestAttributeDefinition("CONST_TAG", 10, style)
            {
                Value = constantValue,
                Flags = AttributeFlags.Constant,
                Position = XYZ.Zero
            });
            document.BlockRecords.Add(block);
            // DxfTestInsert keeps the auto-populated ATTRIB with the same tag.
            document.Entities.Add(new DxfTestInsert(block, XYZ.Zero));
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            try
            {
                Assert.NotNull(outcome.Scene);
                var entity = Assert.Single(outcome.Scene!.Entities, item => item.EntityType == "Insert");
                var mapping = Assert.Contains(entity.Id, outcome.Scene.EntityMappings);
                var vertices = GetTextMeshRanges(outcome.Scene, mapping).SelectMany(range => range).ToArray();
                var expectedVertices = FontLoader.GetFontGeometry(constantValue, BundledStrokeFonts.Latin, "FangSong", 10f).ShapeLineSegments.Length / 2;
                Assert.Equal(expectedVertices, vertices.Length);
            }
            finally
            {
                outcome.Scene?.Dispose();
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(AttributeVisibilityMode.None, false)]
    [InlineData(AttributeVisibilityMode.Normal, true)]
    public void NestedBlockConstantAttributePropagatesAttModeThroughBlockBake(
        AttributeVisibilityMode attMode,
        bool expectRendered)
    {
        const string constantValue = "NESTED_CONST_VAL";
        var path = Save(document =>
        {
            document.Header.AttributeVisibility = attMode;
            var style = new DxfTestTextStyle("NestedConstSimplex", "simplex.shx");
            document.TextStyles.Add(style);

            var innerBlock = new DxfTestBlock("NestedConstInner");
            innerBlock.Entities.Add(new DxfTestAttributeDefinition("NESTED_TAG", 10, style)
            {
                Value = constantValue,
                Flags = AttributeFlags.Constant,
                Position = XYZ.Zero
            });
            document.BlockRecords.Add(innerBlock);

            var innerInsert = new DxfTestInsert(innerBlock, new XYZ(10, 0, 0));
            innerInsert.Attributes.Clear();

            // Outer block has no direct ATTDEFs, so outer INSERT uses BakeBlockGeometry.
            var outerBlock = new DxfTestBlock("NestedConstOuter");
            outerBlock.Entities.Add(new Line(XYZ.Zero, new XYZ(5, 0, 0)));
            outerBlock.Entities.Add(innerInsert);
            document.BlockRecords.Add(outerBlock);

            document.Entities.Add(new DxfTestInsert(outerBlock, new XYZ(20, 30, 0)));
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            try
            {
                Assert.NotNull(outcome.Scene);
                Assert.DoesNotContain(outcome.Result.Issues, issue => issue.Kind != DxfLoadIssueKind.MissingExternalResource);

                var entity = Assert.Single(outcome.Scene!.Entities, item => item.EntityType == "Insert");
                var mapping = Assert.Contains(entity.Id, outcome.Scene.EntityMappings);
                var vertices = GetTextMeshRanges(outcome.Scene, mapping).SelectMany(range => range).ToArray();
                // Outer block contributes a 2-vertex Line segment in addition to any nested constant ATTDEF strokes.
                const int outerLineVertices = 2;
                var expectedVertices = outerLineVertices + (expectRendered
                    ? FontLoader.GetFontGeometry(constantValue, BundledStrokeFonts.Latin, "FangSong", 10f).ShapeLineSegments.Length / 2
                    : 0);
                Assert.Equal(expectedVertices, vertices.Length);
            }
            finally
            {
                outcome.Scene?.Dispose();
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(TextAlignment.Aligned, 3)]
    [InlineData(TextAlignment.Fit, 5)]
    public void ModelSpaceAttributeDefinitionsFollowRawAlignedAndFitEndpoints(TextAlignment alignment, short horizontalAlignment)
    {
        const string tag = "ALIGNED_ATTDEF";
        var path = Save(document =>
        {
            var definition = new DxfTestAttributeDefinition(tag, 10, DxfTestTextStyle.Default)
            {
                Value = "ATTRIBUTE DEFINITION",
                Position = new XYZ(10, 20, 0),
                Width = 20,
                Alignment = alignment,
                Normal = new XYZ(0, 0, -1)
            };
            document.ModelSpace.Entities.Add(definition);
        });

        try
        {
            var normal = new XYZ(0, 0, -1);
            var source = DxfReader.Read(path);
            Assert.NotNull(source);
            var definition = Assert.Single(source!.ModelSpace.AttributeDefinitions);
            var rawStart = definition.InsertPoint;
            var rawEnd = rawStart + new XYZ(100, 50, 0);
            SetRawEntityGroups(path, "ATTDEF", 2, tag,
                (11, rawEnd.X), (21, rawEnd.Y), (31, rawEnd.Z),
                (72, horizontalAlignment), (210, normal.X), (220, normal.Y), (230, normal.Z));

            var expectedStart = DxfGeometryTransform.OcsToWorld(definition.InsertPoint, normal);
            var expectedEnd = DxfGeometryTransform.OcsToWorld(rawEnd, normal);
            var spans = MeasureAlignedTextSpans(path, expectedStart, expectedEnd, normal);

            Assert.True(spans.AxisSpan > 100, $"Expected {alignment} ATTDEF to span its aligned endpoints, got {spans.AxisSpan:F2}.");
            Assert.True(spans.SideSpan < spans.AxisSpan * 0.3f,
                $"Expected {alignment} ATTDEF height to follow its negative-extrusion normal, got side span {spans.SideSpan:F2} of axis span {spans.AxisSpan:F2}.");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(TextAlignment.Aligned, 3, false)]
    [InlineData(TextAlignment.Fit, 5, false)]
    [InlineData(TextAlignment.Aligned, 3, true)]
    [InlineData(TextAlignment.Fit, 5, true)]
    public void InsertAttributeTextFollowsRawAlignmentPointsAcrossArrayCells(
        TextAlignment alignment,
        short horizontalAlignment,
        bool negativeExtrusion)
    {
        const string value = "INSERT ATTRIBUTE";
        var path = Save(document =>
        {
            var style = new DxfTestTextStyle("AlignedAttributeSimplex", "simplex.shx");
            document.TextStyles.Add(style);
            var block = new DxfTestBlock("AlignedAttributeBlock");
            block.Entities.Add(new DxfTestAttributeDefinition("TAG", 10, style)
            {
                Value = value,
                Position = XYZ.Zero,
                Width = 20,
                Alignment = alignment
            });
            document.BlockRecords.Add(block);
            document.Entities.Add(new DxfTestInsert(block, new XYZ(10, 20, 0))
            {
                ColumnCount = 2,
                ColumnSpacing = 1000
            });
        });

        try
        {
            var source = DxfReader.Read(path);
            Assert.NotNull(source);
            var insert = Assert.Single(source!.Entities.OfType<Insert>());
            var attribute = Assert.Single(insert.Attributes);
            var rawStart = DxfGeometryTransform.WorldToOcs(attribute.InsertPoint, attribute.Normal);
            var rawEnd = rawStart + new XYZ(100, 50, 0);
            SetRawEntityGroups(path, "ATTRIB", 1, value,
                (11, rawEnd.X), (21, rawEnd.Y), (31, rawEnd.Z),
                (50, Math.Atan2(50, 100) * 180 / Math.PI), (72, horizontalAlignment),
                (210, 0), (220, 0), (230, negativeExtrusion ? -1 : 1));

            var parsedSource = DxfReader.Read(path);
            Assert.NotNull(parsedSource);
            var parsedInsert = Assert.Single(parsedSource!.Entities.OfType<Insert>());
            var parsedAttribute = Assert.Single(parsedInsert.Attributes);
            var normal = parsedAttribute.Normal;
            var expectedStart = DxfGeometryTransform.OcsToWorld(parsedAttribute.InsertPoint, normal);
            var expectedEnd = DxfGeometryTransform.OcsToWorld(rawEnd, normal);
            var arrayOffset = parsedInsert.GetTransformation() * new XYZ(parsedInsert.ColumnSpacing, 0, 0);
            Assert.Equal(rawEnd, parsedAttribute.AlignmentPoint);
            if (!negativeExtrusion)
            {
                var explodedSecondCellAttribute = Assert.Single(
                    parsedInsert.Explode(0, 1).OfType<AttributeEntity>(),
                    text => text.Value == value);
                Assert.Equal(expectedEnd + arrayOffset, explodedSecondCellAttribute.AlignmentPoint);
            }

            var outcome = DXFLoader.Load(path);

            try
            {
                Assert.NotNull(outcome.Scene);
                var scene = outcome.Scene!;
                var entity = Assert.Single(scene.EntityMappings.Values);
                var vertices = GetTextMeshRanges(scene, entity).SelectMany(range => range).ToArray();
                Assert.NotEmpty(vertices);

                var axis = new Vec3((float)(expectedEnd.X - expectedStart.X), (float)(expectedEnd.Y - expectedStart.Y), (float)(expectedEnd.Z - expectedStart.Z));
                axis = axis.Normalized();
                var normalVector = new Vec3((float)normal.X, (float)normal.Y, (float)normal.Z);
                var side = Vec3.Cross(normalVector, axis);
                side = side.Normalized();
                var origin = new Vec3((float)expectedStart.X, (float)expectedStart.Y, (float)expectedStart.Z);
                var baselineLength = (expectedEnd - expectedStart).GetLength();
                var sideOffset = Vec3.Dot(new Vec3((float)arrayOffset.X, (float)arrayOffset.Y, (float)arrayOffset.Z), side);

                foreach (var (cellIndex, expectedSideOffset) in new[] { (0, 0f), (1, sideOffset) })
                {
                    var cellVertices = vertices.Where(point =>
                    {
                        var sideProjection = Vec3.Dot(point - origin, side);
                        return Math.Abs(sideProjection - expectedSideOffset) < 100;
                    }).ToArray();
                    Assert.NotEmpty(cellVertices);
                    var cellOffset = new Vec3((float)(arrayOffset.X * cellIndex), (float)(arrayOffset.Y * cellIndex), (float)(arrayOffset.Z * cellIndex));
                    var projections = cellVertices.Select(point => Vec3.Dot(point - origin - cellOffset, axis)).ToArray();
                    Assert.InRange(projections.Min(), -1, 2);
                    Assert.InRange(projections.Max(), baselineLength - 4, baselineLength + 2);
                }
            }
            finally
            {
                outcome.Scene?.Dispose();
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(TextAlignment.Aligned, 3)]
    [InlineData(TextAlignment.Fit, 5)]
    public void InsertAttributeTextFallsBackToSourceWidthWhenRawAlignmentPointIsMissing(TextAlignment alignment, short horizontalAlignment)
    {
        const string value = "ATTRIBUTE WIDTH FALLBACK";
        const double expectedWidth = 80;
        var expectedWidthFactor = expectedWidth / FontLoader.MeasureAdvanceWidth(
            value,
            BundledStrokeFonts.Latin,
            string.Empty,
            10);
        var path = Save(document =>
        {
            var style = new DxfTestTextStyle("FallbackAlignedAttributeSimplex", "simplex.shx");
            document.TextStyles.Add(style);
            var block = new DxfTestBlock("FallbackAlignedAttributeBlock");
            block.Entities.Add(new DxfTestAttributeDefinition("TAG", 10, style)
            {
                Value = value,
                Position = XYZ.Zero,
                WidthFactor = expectedWidthFactor,
                Alignment = alignment
            });
            document.BlockRecords.Add(block);
            document.Entities.Add(new DxfTestInsert(block, XYZ.Zero));
        });

        try
        {
            var source = DxfReader.Read(path);
            Assert.NotNull(source);
            var insert = Assert.Single(source!.Entities.OfType<Insert>());
            var attribute = Assert.Single(insert.Attributes);
            Assert.Equal(expectedWidthFactor, attribute.WidthFactor, 6);
            SetRawEntityGroups(path, "ATTRIB", 1, value, (72, horizontalAlignment));
            RemoveRawEntityGroups(path, "ATTRIB", 1, value, 11, 21, 31);

            var fallbackSource = DxfReader.Read(path);
            Assert.NotNull(fallbackSource);
            var fallbackAttribute = Assert.Single(Assert.Single(fallbackSource!.Entities.OfType<Insert>()).Attributes);
            Assert.True(fallbackAttribute.WidthFactor > 0);

            var outcome = DXFLoader.Load(path);
            try
            {
                Assert.NotNull(outcome.Scene);
                var entity = Assert.Single(outcome.Scene!.EntityMappings.Values);
                var vertices = GetTextMeshRanges(outcome.Scene, entity).SelectMany(range => range).ToArray();
                Assert.NotEmpty(vertices);

                var origin = new Vec3((float)fallbackAttribute.InsertPoint.X, (float)fallbackAttribute.InsertPoint.Y, (float)fallbackAttribute.InsertPoint.Z);
                var projections = vertices.Select(point => Vec3.Dot(point - origin, Vec3.UnitX)).ToArray();
                var width = projections.Max() - projections.Min();
                Assert.InRange(width, (float)(expectedWidth * 0.75), (float)(expectedWidth * 1.25));
            }
            finally
            {
                outcome.Scene?.Dispose();
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(TextAlignment.Aligned, 3)]
    [InlineData(TextAlignment.Fit, 5)]
    public void NestedInsertAttributeTextTransformsRawAlignmentEndpointsWithItsParent(TextAlignment alignment, short horizontalAlignment)
    {
        const string value = "NESTED ATTRIBUTE";
        var path = Save(document =>
        {
            var style = new DxfTestTextStyle("NestedAlignedAttributeSimplex", "simplex.shx");
            document.TextStyles.Add(style);
            var innerBlock = new DxfTestBlock("NestedAlignedAttributeBlock");
            innerBlock.Entities.Add(new DxfTestAttributeDefinition("INNER", 10, style)
            {
                Value = value,
                Position = XYZ.Zero,
                Width = 20,
                Alignment = alignment
            });
            document.BlockRecords.Add(innerBlock);

            var outerBlock = new DxfTestBlock("OuterAlignedAttributeBlock");
            outerBlock.Entities.Add(new DxfTestAttributeDefinition("ROOT", 5, style)
            {
                Value = "ROOT",
                Position = XYZ.Zero
            });
            outerBlock.Entities.Add(new DxfTestInsert(innerBlock, new XYZ(20, 0, 0)));
            document.BlockRecords.Add(outerBlock);
            document.Entities.Add(new DxfTestInsert(outerBlock, new XYZ(100, 200, 0))
            {
                Rotation = 90,
                Scale = new XYZ(2, 1, 1)
            });
        });

        try
        {
            var source = DxfReader.Read(path);
            Assert.NotNull(source);
            var rootInsert = Assert.Single(source!.Entities.OfType<Insert>());
            var nestedInsert = Assert.Single(rootInsert.Block!.Entities.OfType<Insert>());
            var attribute = Assert.Single(nestedInsert.Attributes);
            var rawStart = DxfGeometryTransform.WorldToOcs(attribute.InsertPoint, attribute.Normal);
            var rawEnd = rawStart + new XYZ(100, 50, 0);
            SetRawEntityGroups(path, "ATTRIB", 1, value,
                (11, rawEnd.X), (21, rawEnd.Y), (31, rawEnd.Z),
                (72, horizontalAlignment));

            var insertionTransform = rootInsert.GetTransformation();
            var translation = rootInsert.InsertPoint - insertionTransform * rootInsert.Block.BlockEntity.BasePoint;
            var expectedStart = insertionTransform * attribute.InsertPoint + translation;
            var localEnd = DxfGeometryTransform.OcsToWorld(rawEnd, attribute.Normal);
            var expectedEnd = insertionTransform * localEnd + translation;
            var outcome = DXFLoader.Load(path);

            try
            {
                Assert.NotNull(outcome.Scene);
                var entity = Assert.Single(outcome.Scene!.EntityMappings.Values);
                var vertices = GetTextMeshRanges(outcome.Scene, entity).SelectMany(range => range).ToArray();
                Assert.NotEmpty(vertices);

                var origin = new Vec3((float)expectedStart.X, (float)expectedStart.Y, (float)expectedStart.Z);
                var axis = new Vec3((float)(expectedEnd.X - expectedStart.X), (float)(expectedEnd.Y - expectedStart.Y), (float)(expectedEnd.Z - expectedStart.Z));
                var baselineLength = axis.Length;
                axis = axis.Normalized();
                var side = Vec3.Cross(new Vec3(0, 0, 1), axis);
                side = side.Normalized();
                var nestedVertices = vertices.Where(point =>
                {
                    var sideProjection = Vec3.Dot(point - origin, side);
                    var axisProjection = Vec3.Dot(point - origin, axis);
                    return Math.Abs(sideProjection) < 40 && axisProjection > -10;
                }).ToArray();

                Assert.NotEmpty(nestedVertices);
                var projections = nestedVertices.Select(point => Vec3.Dot(point - origin, axis)).ToArray();
                Assert.True(projections.Max() > baselineLength - 10,
                    $"Nested {alignment} attribute did not reach its transformed endpoint: handle={attribute.Handle}, " +
                    $"source=({attribute.InsertPoint.X:F2},{attribute.InsertPoint.Y:F2}), start=({expectedStart.X:F2},{expectedStart.Y:F2}), " +
                    $"end=({expectedEnd.X:F2},{expectedEnd.Y:F2}), projection=[{projections.Min():F2},{projections.Max():F2}].");
                Assert.True(projections.Max() - projections.Min() > baselineLength * 0.8f,
                    $"Nested {alignment} attribute span was not scaled to its transformed endpoints.");
                Assert.InRange(projections.Max(), baselineLength - 5, baselineLength + 2);
            }
            finally
            {
                outcome.Scene?.Dispose();
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(25.0)]
    public void TopRightTextUsesTheLastGlyphExtentAndProjectsObliqueGlyphsFromTheBaseline(double obliqueAngle)
    {
        var text = new Text("X", new XY(100, 50), 10)
        {
            Alignment = TextAlignment.TopRight,
            Style = new DxfTestTextStyle("TopRightSimplex", "simplex.shx"),
            ObliqueAngle = obliqueAngle
        };
        var path = Save(document =>
        {
            document.TextStyles.Add(text.Style!);
            document.Entities.Add(text);
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            var mesh = Assert.Single(outcome.Scene!.Layers.SelectMany(layer => layer.Drawables), item => item.primitiveType == GeometryPrimitive.Lines);
            var vertices = outcome.Scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount).Select(vertex => vertex.Position).ToArray();
            var geometry = FontLoader.GetFontGeometry("X", BundledStrokeFonts.Latin, "FangSong", 10);
            var localXs = Enumerable.Range(0, geometry.ShapeLineSegments.Length / 2)
                .Select(index => geometry.ShapeLineSegments[index * 2])
                .ToArray();
            var localYs = Enumerable.Range(0, geometry.ShapeLineSegments.Length / 2)
                .Select(index => geometry.ShapeLineSegments[index * 2 + 1])
                .ToArray();
            var textWidth = FontLoader.MeasureWidth("X", BundledStrokeFonts.Latin, "FangSong", 10);
            var shear = Math.Tan(obliqueAngle * Math.PI / 180.0);
            var expectedRightEdge = 100 - textWidth + Enumerable.Range(0, localXs.Length)
                .Max(index => localXs[index] + localYs[index] * shear);
            Assert.InRange(Math.Abs(vertices.Max(vertex => vertex.X) - expectedRightEdge), 0, 0.01);
            Assert.InRange(Math.Abs(vertices.Max(vertex => vertex.Y) - (50 - 10 + localYs.Max())), 0, 0.01);
            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void LegacyMiddleAlignmentUsesTheFontBaselineMetrics()
    {
        const float height = 25f;
        var style = new DxfTestTextStyle("LegacyMiddleSimplex", "simplex.shx");
        var withDescender = LoadMiddleBaseline("Xxp middle", height, style);
        var capitals = LoadMiddleBaseline("XXX", height, style);
        var withDescenderBounds = FontLoader.MeasureBounds("Xxp middle", BundledStrokeFonts.Latin, "FangSong", height);
        var capitalBounds = FontLoader.MeasureBounds("XXX", BundledStrokeFonts.Latin, "FangSong", height);
        var expectedWithDescender = -(withDescenderBounds.Top + withDescenderBounds.Bottom) / 2.0 + withDescenderBounds.Bottom - height;
        var expectedCapitals = -(capitalBounds.Top + capitalBounds.Bottom) / 2.0 + capitalBounds.Bottom - height;

        Assert.InRange(Math.Abs(withDescender - expectedWithDescender), 0, 0.01);
        Assert.InRange(Math.Abs(capitals - expectedCapitals), 0, 0.01);

        double LoadMiddleBaseline(string value, float height, DxfTestTextStyle style)
        {
            var text = new Text(value, XY.Zero, height)
            {
                Alignment = TextAlignment.Middle,
                Style = style
            };
            var vertices = LoadTextGeometry(text);
            return vertices.Max(vertex => vertex.Y) - height;
        }
    }

    [Fact]
    public void MiddleAlignedTextPutsTheBaselineHalfATextHeightBelowTheAlignmentPoint()
    {
        const float height = 25f;
        var style = new DxfTestTextStyle("MiddleSimplex", "simplex.shx");
        var text = new Text("Xpba text", XY.Zero, height)
        {
            Alignment = TextAlignment.MiddleLeft,
            Style = style
        };
        var vertices = LoadTextGeometry(text);
        var renderedBaseline = vertices.Max(vertex => vertex.Y) - height;
        var glyphBounds = FontLoader.MeasureBounds("Xpba text", BundledStrokeFonts.Latin, "FangSong", height);
        var expectedTop = -height / 2.0 + glyphBounds.Bottom - height;

        Assert.InRange(Math.Abs(renderedBaseline - expectedTop), 0, 0.5);
    }

    [Fact]
    public void TopAlignedTextPutsTheBaselineOneTextHeightBelowTheAlignmentPoint()
    {
        const float height = 25f;
        var style = new DxfTestTextStyle("TopSimplex", "simplex.shx");
        var text = new Text("Xpba text", XY.Zero, height)
        {
            Alignment = TextAlignment.TopLeft,
            Style = style
        };
        var vertices = LoadTextGeometry(text);
        var renderedBaseline = vertices.Max(vertex => vertex.Y) - height;
        var glyphBounds = FontLoader.MeasureBounds("Xpba text", BundledStrokeFonts.Latin, "FangSong", height);
        var expectedTop = -FontLoader.GetBaselineAscent("Xpba text", BundledStrokeFonts.Latin, "FangSong", height)
                          + glyphBounds.Bottom - height;

        Assert.InRange(Math.Abs(renderedBaseline - expectedTop), 0, 0.5);
    }

    [Theory]
    [InlineData(TextAlignment.BaselineLeft, "simplex.shx", "Xpba text", 0.0)]
    [InlineData(TextAlignment.BaselineCenter, "Arial", "Xpba text", 25.0)]
    [InlineData(TextAlignment.BaselineRight, "simplex.shx", "Xpba text", 0.0)]
    [InlineData(TextAlignment.BottomLeft, "Arial", "Xpba text", 0.0)]
    [InlineData(TextAlignment.BottomCenter, "simplex.shx", "XXX", 0.0)]
    [InlineData(TextAlignment.BottomRight, "simplex.shx", "X\u4E2Dp", 25.0)]
    [InlineData(TextAlignment.MiddleLeft, "simplex.shx", "Xpba text", 0.0)]
    [InlineData(TextAlignment.MiddleCenter, "Arial", "Xpba text", 0.0)]
    [InlineData(TextAlignment.MiddleRight, "simplex.shx", "Xpba text", -30.0)]
    [InlineData(TextAlignment.TopLeft, "simplex.shx", "Xpba text", 0.0)]
    [InlineData(TextAlignment.TopCenter, "Arial", "X\u4E2Dp", 25.0)]
    [InlineData(TextAlignment.TopRight, "simplex.shx", "Xpba text", 0.0)]
    public void HorizontalTextPlacesTheFontMetricLineAtTheDxfAnchor(
        TextAlignment alignment, string fontFile, string value, double rotation)
    {
        const float height = 25f;
        var text = new Text(value, new XY(12, 30), height)
        {
            Alignment = alignment,
            AlignmentPoint = new XYZ(80, 90, 0),
            Rotation = rotation,
            Style = new DxfTestTextStyle("MetricAlignment", fontFile)
        };

        using var fonts = new FontCatalog(Path.GetTempPath(), FontOptions.Default, []);
        var fontName = fonts.GetFontName(text.Style);
        var cjkFont = fonts.GetCjkFontName(text.Style);
        var (ascent, descent) = FontLoader.MeasureLineMetrics(value, fontName, cjkFont, height, fonts);
        var lineY = text.VerticalAlignment switch
        {
            TextVerticalAlignmentType.Bottom => -descent,
            TextVerticalAlignmentType.Middle => ascent / 2.0,
            TextVerticalAlignmentType.Top => ascent,
            _ => 0.0
        };
        if (text.VerticalAlignment == TextVerticalAlignmentType.Bottom)
            Assert.True(descent > 1, $"The descent {descent} must distinguish Bottom from Baseline.");

        var geometry = FontLoader.GetFontGeometry(value, fontName, cjkFont, height, vertical: false, fonts);
        var glyphYs = geometry.OutlineTriangles.Concat(geometry.ShapeLineSegments)
            .Where((_, index) => index % 2 == 1).ToArray();
        var anchor = alignment == TextAlignment.BaselineLeft ? text.InsertPoint : text.AlignmentPoint;
        var angle = rotation * Math.PI / 180.0;
        var sin = Math.Sin(angle);
        var cos = Math.Cos(angle);
        var vertices = LoadTextGeometry(text);
        var localYs = vertices.Select(vertex => -(vertex.X - anchor.X) * sin + (vertex.Y - anchor.Y) * cos).ToArray();

        Assert.InRange(Math.Abs(localYs.Min() - glyphYs.Min() + lineY), 0, 0.02);
        Assert.InRange(Math.Abs(localYs.Max() - glyphYs.Max() + lineY), 0, 0.02);
    }

    [Theory]
    [InlineData(20.0)]
    [InlineData(-20.0)]
    public void ObliqueTextShearsAroundTheBaseline(double obliqueAngle)
    {
        const float height = 10f;
        var upright = LoadTextGeometry(new Text("A", XY.Zero, height)
        {
            Style = new DxfTestTextStyle("ObliqueUpright", "simplex.shx")
        });
        var slanted = LoadTextGeometry(new Text("A", XY.Zero, height)
        {
            Style = new DxfTestTextStyle("ObliqueSlanted", "simplex.shx"),
            ObliqueAngle = obliqueAngle
        });

        Assert.Equal(upright.Length, slanted.Length);
        var shear = Math.Tan(obliqueAngle * Math.PI / 180.0);
        for (var index = 0; index < upright.Length; index++)
        {
            Assert.InRange(Math.Abs(slanted[index].X - (upright[index].X + upright[index].Y * shear)), 0, 0.15);
            Assert.InRange(Math.Abs(slanted[index].Y - upright[index].Y), 0, 0.01);
        }
    }

    [Theory]
    [InlineData(20.0)]
    [InlineData(-20.0)]
    public void StackedObliqueWalksLowerCharactersOffTheColumnAxis(double obliqueAngle)
    {
        const float height = 10f;
        var meshes = LoadTextMeshes(new Text("II", XY.Zero, height)
        {
            Style = new DxfTestTextStyle(obliqueAngle > 0 ? "StackedObliquePos" : "StackedObliqueNeg", "simplex.shx") { IsVertical = true },
            ObliqueAngle = obliqueAngle
        });
        Assert.Equal(2, meshes.Length);

        var ordered = meshes
            .Select(mesh => (X: mesh.Average(point => point.X), Y: mesh.Average(point => point.Y)))
            .OrderByDescending(glyph => glyph.Y)
            .ToArray();
        var expectedShift = (ordered[1].Y - ordered[0].Y) * Math.Tan(obliqueAngle * Math.PI / 180.0);
        Assert.InRange(ordered[1].X - ordered[0].X, expectedShift - 0.35, expectedShift + 0.35);
    }

    [Fact]
    public void StackedShxTextPlacesCharactersDownFromTheFirstGlyphTop()
    {
        const float height = 10f;
        var style = new DxfTestTextStyle("StackedSimplex", "simplex.shx") { IsVertical = true };
        var meshes = LoadTextMeshes(new Text("ABC", XY.Zero, height) { Style = style });
        Assert.Equal(3, meshes.Length);

        var ordered = meshes
            .Select(mesh => (
                CenterY: mesh.Average(point => point.Y),
                MaxY: mesh.Max(point => point.Y),
                MinX: mesh.Min(point => point.X),
                MaxX: mesh.Max(point => point.X)))
            .OrderByDescending(glyph => glyph.CenterY)
            .ToArray();
        Assert.True(ordered[0].CenterY > ordered[1].CenterY + height * 0.5);
        Assert.True(ordered[1].CenterY > ordered[2].CenterY + height * 0.5);
        var stroke = Math.Max(height * 0.05f, 0.5f);
        var firstGlyph = FontLoader.MeasureVerticalGlyph("A", BundledStrokeFonts.Latin, "FangSong", height);
        // SHX code 14 may place the ink below the cell origin; round caps extend it by half a pen width.
        Assert.InRange(ordered[0].MaxY, firstGlyph.MaxY - 0.05, firstGlyph.MaxY + stroke + 0.05);
        Assert.InRange(ordered.Average(glyph => (glyph.MinX + glyph.MaxX) / 2.0), -stroke, stroke);
        Assert.True(ordered[0].MaxY - ordered[2].CenterY > ordered.Max(glyph => glyph.MaxX) - ordered.Min(glyph => glyph.MinX));
    }

    [Fact]
    public void StackedOutlineTextAdvancesOneEmPerCharacter()
    {
        const float height = 20f;
        var style = new DxfTestTextStyle("StackedArial", "Arial", FontStyle.Regular) { IsVertical = true };
        var meshes = LoadTextMeshes(new Text("AB", XY.Zero, height) { Style = style });
        Assert.Equal(2, meshes.Length);

        var ordered = meshes
            .Select(mesh => mesh.Average(point => point.Y))
            .OrderByDescending(centerY => centerY)
            .ToArray();
        Assert.InRange(ordered[0] - ordered[1], height * 0.85, height * 1.15);
    }

    [Theory]
    [InlineData(TextAlignment.BaselineLeft, 0.0)]
    [InlineData(TextAlignment.BaselineCenter, 0.5)]
    [InlineData(TextAlignment.BaselineRight, 1.0)]
    public void StackedLeftCenterAndRightPlaceTheColumnAtDifferentHeights(TextAlignment alignment, double travelFraction)
    {
        const float height = 10f;
        var style = new DxfTestTextStyle($"Stacked{alignment}", "simplex.shx") { IsVertical = true };
        var meshes = LoadTextMeshes(new Text("ABC", XY.Zero, height)
        {
            Style = style,
            Alignment = alignment
        });
        var travel = 0.0;
        foreach (var character in "ABC")
            travel -= FontLoader.MeasureVerticalGlyph(character.ToString(), BundledStrokeFonts.Latin, "FangSong", height).AdvanceY;
        var firstGlyphTop = FontLoader.MeasureVerticalGlyph("A", BundledStrokeFonts.Latin, "FangSong", height).MaxY;

        var highest = meshes.Max(mesh => mesh.Max(point => point.Y));
        var stroke = Math.Max(height * 0.05, 0.5);
        Assert.True(travel > height * 2, $"Stacked travel {travel} should cover more than two ems.");
        var expectedHighest = firstGlyphTop + travel * travelFraction;
        Assert.InRange(highest, expectedHighest - 0.05, expectedHighest + stroke + 0.05);
    }

    [Fact]
    public void StackedTextUpsideDownReflectsAroundTheInsertionPoint()
    {
        var insertionPoint = new XY(10, 20);
        var style = new DxfTestTextStyle("StackedMirrorSimplex", "simplex.shx") { IsVertical = true };
        var original = LoadTextGeometry(new Text("ABC", insertionPoint, 8)
        {
            Style = style,
            Alignment = TextAlignment.BaselineLeft
        });
        var mirrored = LoadTextGeometry(new Text("ABC", insertionPoint, 8)
        {
            Style = style,
            Alignment = TextAlignment.BaselineLeft,
            IsUpsideDown = true
        });

        Assert.Equal(original.Length, mirrored.Length);
        var anchor = new Vec3((float)insertionPoint.X, (float)insertionPoint.Y, 0);
        for (var index = 0; index < original.Length; index++)
        {
            var point = original[index];
            var expected = new Vec3(point.X, 2 * anchor.Y - point.Y, point.Z);
            Assert.InRange(Math.Abs(expected.X - mirrored[index].X), 0, 1e-3f);
            Assert.InRange(Math.Abs(expected.Y - mirrored[index].Y), 0, 1e-3f);
        }
    }

    [SkippableFact]
    public void DxfSimSunAliasResolvesToTheInstalledLocalizedCjkFont()
    {
        Skip.If(!FontLoader.HasFont("宋体"), "Requires the installed SimSun (宋体) font.");

        using var dxfFont = FontLoader.GetFont("SimSun", 10);
        using var installedFont = FontLoader.GetFont("宋体", 10);

        Assert.Equal(installedFont.FontFamily.Name, dxfFont.FontFamily.Name);
        Assert.Equal(FontLoader.GetFontPath("骑", "宋体", 10), FontLoader.GetFontPath("骑", "SimSun", 10));
    }

    [SkippableFact]
    public void UnspecifiedAndUnavailableFontsFallBackToFangSong()
    {
        Skip.If(!FontLoader.HasFont("仿宋") && !FontLoader.HasFont("FangSong"),
            "Requires the installed FangSong font.");

        using var expected = FontLoader.GetFont("FangSong", 10);
        using var unspecified = FontLoader.GetFont(string.Empty, 10);
        using var unavailable = FontLoader.GetFont("CADViewerMissingFont", 10);

        Assert.Equal(expected.FontFamily.Name, unspecified.FontFamily.Name);
        Assert.Equal(expected.FontFamily.Name, unavailable.FontFamily.Name);
    }

    [Theory]
    [InlineData("HZTXT.SHX", null)]
    [InlineData("txt.shx", "GBCBIG.SHX")]
    public void DxfShxTextStylesUseTheBundledCjkStrokeFallback(string fontFile, string? bigFont)
    {
        var expected = LoadTextStyleGeometry(BundledStrokeFonts.Cjk, null, null, primitive: GeometryPrimitive.Lines);
        var actual = LoadTextStyleGeometry(fontFile, bigFont, null, primitive: GeometryPrimitive.Lines);

        Assert.Equal(expected, actual);
    }

    [SkippableTheory]
    [InlineData("HZTXT.SHX", null, null, "FangSong")]
    [InlineData("txt.shx", "GBCBIG.SHX", null, "FangSong")]
    [InlineData("Arial.ttf", null, null, "Arial")]
    [InlineData("", null, "Arial", "Arial")]
    public void DxfTextStylesUseTheSpecifiedFontOrFangSongFallback(
        string fontFile,
        string? bigFont,
        string? fontFamilyName,
        string expectedFontFamily)
    {
        Skip.If(!FontLoader.HasFont(expectedFontFamily), $"Requires the installed {expectedFontFamily} font.");

        var expected = LoadTextStyleGeometry(string.Empty, null, expectedFontFamily);
        var options = fontFile.EndsWith(".shx", StringComparison.OrdinalIgnoreCase)
            ? new FontOptions(fallbackCjkFontFamily: expectedFontFamily)
            : null;
        var actual = LoadTextStyleGeometry(fontFile, bigFont, fontFamilyName, options);

        Assert.Equal(expected, actual);
    }

    private static Vec3[] LoadTextStyleGeometry(
        string fontFile, string? bigFont, string? fontFamilyName,
        FontOptions? options = null, GeometryPrimitive primitive = GeometryPrimitive.Triangles)
    {
        var path = Save(document =>
        {
            var style = fontFamilyName == null
                ? new DxfTestTextStyle("FontFallback", fontFile)
                : new DxfTestTextStyle("FontFallback", fontFamilyName, FontStyle.Regular);
            if (bigFont != null)
                style.BigFont = bigFont;
            document.TextStyles.Add(style);
            document.Entities.Add(new Text("骑", new XY(0, 0), 10) { Style = style });
        });

        try
        {
            var outcome = DXFLoader.Load(path, fontOptions: options);
            try
            {
                var scene = Assert.IsType<Scene>(outcome.Scene);
                var drawables = scene.Layers.SelectMany(layer => layer.Drawables).ToArray();
                Assert.NotEmpty(drawables);
                Assert.All(drawables, drawable => Assert.Equal(primitive, drawable.primitiveType));
                return scene.Vertices.Select(vertex => vertex.Position).ToArray();
            }
            finally
            {
                outcome.Scene?.Dispose();
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void FontOptionsDefaultMatchesImplicitStrokeFallbacks()
    {
        var style = new DxfTestTextStyle("DefaultFontOptions", "missing-custom.shx");
        var path = Save(document =>
        {
            document.TextStyles.Add(style);
            document.Entities.Add(new Text("A骑", new XY(0, 0), 10) { Style = style });
        });

        try
        {
            var withDefault = DXFLoader.Load(path, fontOptions: FontOptions.Default);
            var withoutOptions = DXFLoader.Load(path);
            try
            {
                Assert.NotNull(withDefault.Scene);
                Assert.NotNull(withoutOptions.Scene);
                Assert.Equal(
                    withoutOptions.Scene!.Vertices.Select(vertex => vertex.Position).ToArray(),
                    withDefault.Scene!.Vertices.Select(vertex => vertex.Position).ToArray());
            }
            finally
            {
                withDefault.Scene?.Dispose();
                withoutOptions.Scene?.Dispose();
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MissingShxWithoutSearchPathsFallsBackToEmbeddedAndReportsIssue()
    {
        var style = new DxfTestTextStyle("MissingShxIssue", "foo.shx");
        var path = Save(document =>
        {
            document.TextStyles.Add(style);
            document.Entities.Add(new Text("X", new XY(0, 0), 10) { Style = style });
        });

        try
        {
            var missing = DXFLoader.Load(path, fontOptions: FontOptions.Default);
            var embeddedStyle = new DxfTestTextStyle("BundledStroke", BundledStrokeFonts.Latin);
            var embeddedPath = Save(document =>
            {
                document.TextStyles.Add(embeddedStyle);
                document.Entities.Add(new Text("X", new XY(0, 0), 10) { Style = embeddedStyle });
            });
            try
            {
                var embedded = DXFLoader.Load(embeddedPath);
                try
                {
                    Assert.NotNull(missing.Scene);
                    Assert.NotNull(embedded.Scene);
                    Assert.Equal(DxfLoadStatus.Success, embedded.Result.Status);
                    Assert.DoesNotContain(
                        embedded.Result.Issues,
                        issue => issue.Kind == DxfLoadIssueKind.MissingExternalResource);
                    Assert.Equal(DxfLoadStatus.PartialSuccess, missing.Result.Status);
                    Assert.Equal(
                        embedded.Scene!.Vertices.Select(vertex => vertex.Position).ToArray(),
                        missing.Scene!.Vertices.Select(vertex => vertex.Position).ToArray());
                    Assert.Contains(
                        missing.Result.Issues,
                        issue => issue.Kind == DxfLoadIssueKind.MissingExternalResource &&
                                 issue.Message.Contains("foo.shx", StringComparison.OrdinalIgnoreCase));
                }
                finally
                {
                    embedded.Scene?.Dispose();
                }
            }
            finally
            {
                missing.Scene?.Dispose();
                File.Delete(embeddedPath);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [SkippableFact]
    public void MissingOutlineFontFallbacksAreNotSharedAcrossLatinAndCjk()
    {
        Skip.If(!FontLoader.HasFont("Arial") || (!FontLoader.HasFont("FangSong") && !FontLoader.HasFont("仿宋")),
            "Requires the installed Arial and FangSong fonts.");

        var issues = new List<DxfLoadIssue>();
        using var catalog = new FontCatalog(Path.GetTempPath(), FontOptions.Default, issues);
        var style = new DxfTestTextStyle("MissingTtf", "CADViewer-missing-outline.ttf");

        // Latin resolution first must not pin CJK to Arial.
        Assert.Equal("Arial", catalog.GetFontName(style));
        Assert.Equal("FangSong", catalog.GetCjkFontName(style));

        var issuesReverse = new List<DxfLoadIssue>();
        using var catalogReverse = new FontCatalog(Path.GetTempPath(), FontOptions.Default, issuesReverse);
        Assert.Equal("FangSong", catalogReverse.GetCjkFontName(style));
        Assert.Equal("Arial", catalogReverse.GetFontName(style));
    }

    [SkippableFact]
    public void PrivateOutlineFontFamilyComesFromTheFileNotTheSharedCollectionTail()
    {
        var windowsFonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        var arialPath = Path.Combine(windowsFonts, "arial.ttf");
        var timesPath = Path.Combine(windowsFonts, "times.ttf");
        Skip.If(!File.Exists(arialPath) || !File.Exists(timesPath), "Requires Windows arial.ttf and times.ttf.");

        var fontDir = Path.Combine(Path.GetTempPath(), "CADViewerPrivateFont_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fontDir);
        var aliasArial = Path.Combine(fontDir, "alias-arial.ttf");
        var decoyTimes = Path.Combine(fontDir, "decoy-times.ttf");
        File.Copy(arialPath, aliasArial, overwrite: true);
        File.Copy(timesPath, decoyTimes, overwrite: true);

        var options = new FontOptions(searchPaths: [fontDir]);
        var issues = new List<DxfLoadIssue>();
        try
        {
            using var catalog = new FontCatalog(fontDir, options, issues);
            // Poison the shared PrivateFontCollection order the way the old [^1] fallback did.
            Assert.Equal("Times New Roman", catalog.FindOutlineFamily(catalog.GetFontName(new DxfTestTextStyle("TimesFirst", "decoy-times.ttf")))?.Name);
            Assert.Equal("Arial", catalog.FindOutlineFamily(catalog.GetFontName(new DxfTestTextStyle("AliasArial", "alias-arial.ttf")))?.Name);
        }
        finally
        {
            Directory.Delete(fontDir, recursive: true);
        }
    }

    [Fact]
    public void UnicodeShxUsesShapeGlyphsForCjkWhenPresent()
    {
        const int cjkCodePoint = 0x4E2D;
        var text = char.ConvertFromUtf32(cjkCodePoint);
        var fontDir = Path.Combine(Path.GetTempPath(), "CADViewerShxCjk_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fontDir);
        var shxPath = Path.Combine(fontDir, "cjk-capable.shx");
        File.WriteAllBytes(shxPath, StrokeFontTests.MakeUnifont(cjkCodePoint));

        var options = new FontOptions(searchPaths: [fontDir]);
        var style = new DxfTestTextStyle("CjkShx", "cjk-capable.shx");
        var drawingPath = Save(document =>
        {
            document.TextStyles.Add(style);
            document.Entities.Add(new Text(text, new XY(0, 0), 10) { Style = style });
        });

        try
        {
            using var catalog = new FontCatalog(Path.GetDirectoryName(drawingPath)!, options, []);
            Assert.Equal("cjk-capable.shx", catalog.GetFontName(style));
            Assert.True(catalog.HasGlyph("cjk-capable.shx", cjkCodePoint));

            var fromShx = FontLoader.GetFontGeometry(text, "cjk-capable.shx", catalog.GetCjkFontName(style), 10, fonts: catalog);
            Assert.Equal(new float[] { 0, 0, 8, 10, 0, 10, 8, 0 }, fromShx.ShapeLineSegments);
            Assert.Empty(fromShx.OutlineTriangles);
        }
        finally
        {
            File.Delete(drawingPath);
            Directory.Delete(fontDir, recursive: true);
        }
    }

    [SkippableFact]
    public void FontOptionsSubstitutionMapsMissingFamilyToInstalledFont()
    {
        Skip.If(!FontLoader.HasFont("Arial"), "Requires the installed Arial font.");

        var style = new DxfTestTextStyle("SubstFont", "CADViewerMissingSubst.ttf");
        var path = Save(document =>
        {
            document.TextStyles.Add(style);
            document.Entities.Add(new Text("AB", new XY(0, 0), 10) { Style = style });
        });

        var options = new FontOptions(
            substitutions: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["CADViewerMissingSubst.ttf"] = "Arial.ttf"
            });

        try
        {
            var substituted = DXFLoader.Load(path, fontOptions: options);
            var arialStyle = new DxfTestTextStyle("ArialStyle", "Arial.ttf");
            var arialPath = Save(document =>
            {
                document.TextStyles.Add(arialStyle);
                document.Entities.Add(new Text("AB", new XY(0, 0), 10) { Style = arialStyle });
            });
            try
            {
                var expected = DXFLoader.Load(arialPath);
                try
                {
                    Assert.NotNull(substituted.Scene);
                    Assert.NotNull(expected.Scene);
                    Assert.Equal(
                        expected.Scene!.Vertices.Select(vertex => vertex.Position).ToArray(),
                        substituted.Scene!.Vertices.Select(vertex => vertex.Position).ToArray());
                }
                finally
                {
                    expected.Scene?.Dispose();
                }
            }
            finally
            {
                substituted.Scene?.Dispose();
                File.Delete(arialPath);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void PrivateOutlineStylesKeepTheirFileIdentityInEitherEntityOrder(bool richMText)
    {
        const string regularFile = "arial.ttf";
        const string boldFile = "arialbd.ttf";
        const float boldInsertionX = 128;
        var windowsFonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        Skip.If(!File.Exists(Path.Combine(windowsFonts, regularFile)) || !File.Exists(Path.Combine(windowsFonts, boldFile)),
            "This test requires both Windows Arial faces.");
        var options = new FontOptions(searchPaths: [windowsFonts]);

        var regular = LoadFaces(false).Regular;
        var bold = LoadFaces(true).Bold;
        Assert.NotEmpty(regular);
        Assert.NotEmpty(bold);
        Assert.False(regular.SequenceEqual(bold));

        foreach (var pair in new[] { LoadFaces(false, true), LoadFaces(true, false) })
        {
            AssertVertices(regular, pair.Regular);
            AssertVertices(bold, pair.Bold);
        }

        (Vec3[] Regular, Vec3[] Bold) LoadFaces(params bool[] boldFaces)
        {
            var regularStyle = new DxfTestTextStyle("RegularFile", regularFile);
            var boldStyle = new DxfTestTextStyle("BoldFile", boldFile);
            var path = Save(document =>
            {
                document.TextStyles.Add(regularStyle);
                document.TextStyles.Add(boldStyle);
                var anchorLayer = new DxfLayer("FontIdentityAnchor");
                document.Layers.Add(anchorLayer);
                document.Entities.Add(new Line(new XYZ(-32, 0, 0), new XYZ(-31, 0, 0)) { Layer = anchorLayer });
                foreach (var isBold in boldFaces)
                {
                    var style = isBold ? boldStyle : regularStyle;
                    var insertion = new XY(isBold ? boldInsertionX : 0, 0);
                    document.Entities.Add(richMText
                        ? new MText(@"{\C1;Wedge}\P{\H0.75x;Quill}", insertion, 10) { Style = style }
                        : new Text("Wedge Quill", insertion, 10) { Style = style });
                }
            });

            try
            {
                var roundTripped = DxfReader.Read(path);
                Assert.Equal(regularFile, roundTripped.TextStyles["RegularFile"].Filename);
                Assert.Equal(boldFile, roundTripped.TextStyles["BoldFile"].Filename);

                var serialized = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal)
                    .Split('\n', StringSplitOptions.TrimEntries);
                var styleRecords = new List<(string Name, string PrimaryFont)>();
                for (var index = 0; index + 1 < serialized.Length; index++)
                {
                    if (serialized[index] != "0" || serialized[index + 1] != "STYLE")
                        continue;

                    var name = string.Empty;
                    var primaryFont = string.Empty;
                    for (var recordIndex = index + 2;
                         recordIndex + 1 < serialized.Length && serialized[recordIndex] != "0";
                         recordIndex += 2)
                    {
                        if (serialized[recordIndex] == "2")
                            name = serialized[recordIndex + 1];
                        else if (serialized[recordIndex] == "3")
                            primaryFont = serialized[recordIndex + 1];
                    }
                    styleRecords.Add((name, primaryFont));
                }

                foreach (var boldFace in boldFaces)
                {
                    var styleName = boldFace ? "BoldFile" : "RegularFile";
                    var primaryFile = boldFace ? boldFile : regularFile;
                    Assert.Contains(styleRecords, record => record.Name == styleName &&
                        string.Equals(record.PrimaryFont, primaryFile, StringComparison.OrdinalIgnoreCase));
                }

                var outcome = DXFLoader.Load(path, fontOptions: options);
                using var scene = Assert.IsType<SceneGraph>(outcome.Scene);
                Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
                Assert.Empty(outcome.Result.Issues);
                var geometries = scene.Layers.SelectMany(layer => layer.Drawables).ToDictionary(mesh => mesh.Id);
                var anchor = Assert.Single(scene.Entities, entity => entity.LayerName == "FontIdentityAnchor");
                var anchorPoints = EntityPoints(anchor).ToArray();
                Assert.Equal(2, anchorPoints.Length);
                var translation = new Vec3(anchorPoints.Min(point => point.X) + 32, anchorPoints.Min(point => point.Y), 0);
                var textEntities = scene.Entities.Where(entity => entity.EntityType is "Text" or "MText")
                    .OrderBy(entity => entity.Id).ToArray();
                Assert.Equal(boldFaces.Length, textEntities.Length);
                var textOutlines = textEntities.Select((entity, index) => EntityPoints(entity, GeometryPrimitive.Triangles)
                    .Select(point => point - translation - new Vec3(boldFaces[index] ? boldInsertionX : 0, 0, 0))
                    .ToArray()).ToArray();
                var regularIndex = Array.IndexOf(boldFaces, false);
                var boldIndex = Array.IndexOf(boldFaces, true);
                return (regularIndex < 0 ? Array.Empty<Vec3>() : textOutlines[regularIndex],
                    boldIndex < 0 ? Array.Empty<Vec3>() : textOutlines[boldIndex]);

                IEnumerable<Vec3> EntityPoints(SceneEntity entity, GeometryPrimitive? primitive = null)
                {
                    foreach (var range in entity.GeometryRanges)
                    {
                        if (!geometries.TryGetValue(range.GeometryId, out var geometry) ||
                            primitive.HasValue && geometry.primitiveType != primitive.Value)
                            continue;

                        for (var index = 0; index < range.VertexCount; index++)
                        {
                            var vertexIndex = geometry.vertexOffset + (int)range.FirstVertex + (int)index;
                            yield return scene.Vertices[vertexIndex].Position;
                        }
                    }
                }
            }
            finally
            {
                File.Delete(path);
            }
        }

        static void AssertVertices(Vec3[] expected, Vec3[] actual)
        {
            Assert.Equal(expected.Length, actual.Length);
            for (var index = 0; index < expected.Length; index++)
                Assert.InRange((expected[index] - actual[index]).Length, 0, 1e-4f);
        }
    }

    [Theory]
    [InlineData(@"styles\legacy.shx", "Arial")]
    [InlineData(@"other\legacy.shx", "Tahoma")]
    [InlineData(@"other\legacy.ttf", "Verdana")]
    public void FontSubstitutionUsesFirstMatchingKeyWithoutFollowingAnOutlineChain(string source, string expected)
    {
        var options = new FontOptions(substitutions: new Dictionary<string, string>
        {
            [@"STYLES\LEGACY.SHX"] = "Arial",
            ["legacy.shx"] = "Tahoma",
            ["legacy"] = "Verdana",
            ["Arial"] = "Times New Roman",
            ["Tahoma"] = "Times New Roman",
            ["Verdana"] = "Times New Roman"
        });
        var issues = new List<DxfLoadIssue>();
        using var catalog = new FontCatalog(Path.GetTempPath(), options, issues);
        var style = new DxfTestTextStyle("Primary", source);
        Assert.Equal(expected, catalog.GetFontName(style));
        Assert.Equal(expected, catalog.GetCjkFontName(style));
        Assert.Equal(expected, catalog.GetCjkFontName(new DxfTestTextStyle("WithBigFont", "times.ttf") { BigFont = source }));
        Assert.Empty(issues);
    }

    [Fact]
    public async Task FontOptionsSnapshotKeepsBackgroundSubstitutionsIsolated()
    {
        const string source = "example.shx";
        const string firstFace = "Arial";
        const string secondFace = "Times New Roman";
        var substitutions = new Dictionary<string, string> { ["EXAMPLE.SHX"] = firstFace };
        var captured = new FontOptions(substitutions: substitutions);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = Task.Run(async () =>
        {
            await release.Task;
            using var catalog = new FontCatalog(Path.GetTempPath(), captured, []);
            return catalog.ResolvePrimaryFontName(source);
        });

        substitutions["EXAMPLE.SHX"] = secondFace;
        var writeError = captured.Substitutions is IDictionary<string, string> exposed
            ? Record.Exception(() => exposed[source] = secondFace)
            : new NotSupportedException();
        var next = new FontOptions(substitutions: substitutions);
        release.SetResult();
        using var nextCatalog = new FontCatalog(Path.GetTempPath(), next, []);
        Assert.IsType<NotSupportedException>(writeError);
        Assert.Equal(firstFace, await pending);
        Assert.Equal(secondFace, nextCatalog.ResolvePrimaryFontName(source));
    }

    [SkippableTheory]
    [InlineData(false, "review-legacy.shx", null)]
    [InlineData(true, "review-legacy.shx", null)]
    [InlineData(true, "review-legacy.shx", "review-bigfont.shx")]
    [InlineData(false, "", null)]
    public void ShxSubstitutionUsesTheReplacementCjkOutlineUnlessBigfontOverridesIt(
        bool richMText, string primaryFile, string? bigFontFile)
    {
        const string primaryFamily = "SimSun";
        const string otherFamily = "FangSong";
        Skip.If(!FontLoader.HasFont(primaryFamily) || !FontLoader.HasFont(otherFamily),
            "This test requires the SimSun and FangSong outline families.");

        var options = new FontOptions(
            substitutions: new Dictionary<string, string>
            {
                ["review-legacy.shx"] = primaryFamily,
                ["simplex.shx"] = primaryFamily,
                ["review-bigfont.shx"] = otherFamily
            },
            fallbackCjkFontFamily: bigFontFile == null ? otherFamily : primaryFamily);

        var expected = LoadGeometry(primaryFamily, bigFontFile == null ? null : otherFamily);
        var wrongFamily = LoadGeometry(primaryFamily, bigFontFile == null ? otherFamily : null);
        Assert.False(expected.SequenceEqual(wrongFamily));
        Assert.Equal(expected, LoadGeometry(primaryFile, bigFontFile, options));

        Vec3[] LoadGeometry(string font, string? bigFont, FontOptions? fontOptions = null)
        {
            var style = new DxfTestTextStyle("ShxSubstitution", font);
            if (bigFont != null)
                style.BigFont = bigFont;

            var path = Save(document =>
            {
                document.TextStyles.Add(style);
                document.Entities.Add(richMText
                    ? new MText(@"A{\H1.25x;中}", new XY(0, 0), 10) { Style = style }
                    : new Text("A中", new XY(0, 0), 10) { Style = style });
            });

            try
            {
                var outcome = DXFLoader.Load(path, fontOptions: fontOptions);
                using var scene = Assert.IsType<SceneGraph>(outcome.Scene);
                Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
                Assert.Empty(outcome.Result.Issues);
                Assert.NotEmpty(scene.Vertices);
                return scene.Vertices.Select(vertex => vertex.Position).ToArray();
            }
            finally
            {
                File.Delete(path);
            }
        }
    }

    [SkippableFact]
    public void FontOptionsFallbackCjkOverridesHardcodedFangSong()
    {
        Skip.If(!FontLoader.HasFont("Arial") || (!FontLoader.HasFont("FangSong") && !FontLoader.HasFont("仿宋")),
            "Requires the installed Arial and FangSong fonts.");

        var style = new DxfTestTextStyle("CjkFallbackStyle", "txt.shx") { BigFont = "GBCBIG.SHX" };
        var path = Save(document =>
        {
            document.TextStyles.Add(style);
            document.Entities.Add(new Text("骑", new XY(0, 0), 10) { Style = style });
        });

        var options = new FontOptions(fallbackCjkFontFamily: "Arial");
        try
        {
            var withArialFallback = DXFLoader.Load(path, fontOptions: options);
            var withDefault = DXFLoader.Load(path, fontOptions: FontOptions.Default);
            try
            {
                Assert.NotNull(withArialFallback.Scene);
                Assert.NotNull(withDefault.Scene);
                Assert.Contains(withDefault.Scene!.Layers.SelectMany(layer => layer.Drawables),
                    drawable => drawable.primitiveType == GeometryPrimitive.Lines);
                Assert.Contains(withArialFallback.Scene!.Layers.SelectMany(layer => layer.Drawables),
                    drawable => drawable.primitiveType == GeometryPrimitive.Triangles);
                Assert.NotEqual(
                    withDefault.Scene!.Vertices.Select(vertex => vertex.Position).ToArray(),
                    withArialFallback.Scene!.Vertices.Select(vertex => vertex.Position).ToArray());
                Assert.Contains(
                    withArialFallback.Result.Issues,
                    issue => issue.Message.Contains("Bigfont SHX", StringComparison.Ordinal));
            }
            finally
            {
                withArialFallback.Scene?.Dispose();
                withDefault.Scene?.Dispose();
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void FontOptionsSearchPathsLoadUnifontShxFromDisk()
    {
        var fontDir = Path.Combine(Path.GetTempPath(), "CADViewerFontSearch_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fontDir);
        var shxPath = Path.Combine(fontDir, "searchpath.shx");
        File.WriteAllBytes(shxPath, StrokeFontTests.MakeUnifont('X'));

        var style = new DxfTestTextStyle("SearchPathShx", "searchpath.shx");
        var drawingPath = Save(document =>
        {
            document.TextStyles.Add(style);
            document.Entities.Add(new Text("X", new XY(0, 0), 10) { Style = style });
        });

        var options = new FontOptions(searchPaths: [fontDir]);
        try
        {
            using var catalog = new FontCatalog(Path.GetDirectoryName(drawingPath)!, options, []);
            Assert.Equal("searchpath.shx", catalog.GetFontName(style));
            Assert.True(catalog.IsShapeFont("searchpath.shx"));
            Assert.IsType<EmbeddedShxFont.Unifont>(catalog.FindStrokeFont("searchpath.shx"));

            var outcome = DXFLoader.Load(drawingPath, fontOptions: options);
            try
            {
                Assert.NotNull(outcome.Scene);
                Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
                Assert.Equal(new Vec3[] { new(0, 0, 0), new(8, 10, 0), new(0, 10, 0), new(8, 0, 0) },
                    outcome.Scene!.Vertices.Select(vertex => vertex.Position));
            }
            finally
            {
                outcome.Scene?.Dispose();
            }
        }
        finally
        {
            File.Delete(drawingPath);
            Directory.Delete(fontDir, recursive: true);
        }
    }

    [Fact]
    public void ExtensionlessStyleNamePrefersMatchingShxFileFromSearchPath()
    {
        var fontDir = Path.Combine(Path.GetTempPath(), "CADViewerExtensionlessShx_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fontDir);
        File.WriteAllBytes(Path.Combine(fontDir, "searchpath.shx"), StrokeFontTests.MakeUnifont('X'));

        var style = new DxfTestTextStyle("ExtensionlessSearchPathShx", "searchpath");
        var drawingPath = Save(document =>
        {
            document.TextStyles.Add(style);
            document.Entities.Add(new Text("X", new XY(0, 0), 10) { Style = style });
        });

        try
        {
            using var catalog = new FontCatalog(Path.GetDirectoryName(drawingPath)!, new FontOptions(searchPaths: [fontDir]), []);
            Assert.Equal("searchpath.shx", catalog.GetFontName(style));
            Assert.True(catalog.IsShapeFont("searchpath.shx"));
            Assert.Equal(BundledStrokeFonts.Cjk, catalog.GetCjkFontName(style));

            using var substitutedCatalog = new FontCatalog(
                Path.GetDirectoryName(drawingPath)!,
                new FontOptions(
                    searchPaths: [fontDir],
                    substitutions: new Dictionary<string, string> { ["searchpath"] = BundledStrokeFonts.Latin }),
                []);
            Assert.Equal(BundledStrokeFonts.Latin, substitutedCatalog.GetFontName(style));

            var outcome = DXFLoader.Load(drawingPath, fontOptions: new FontOptions(searchPaths: [fontDir]));
            try
            {
                Assert.NotNull(outcome.Scene);
                Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
                Assert.Empty(outcome.Result.Issues);
                Assert.Equal(new Vec3[] { new(0, 0, 0), new(8, 10, 0), new(0, 10, 0), new(8, 0, 0) },
                    outcome.Scene!.Vertices.Select(vertex => vertex.Position));
            }
            finally
            {
                outcome.Scene?.Dispose();
            }
        }
        finally
        {
            File.Delete(drawingPath);
            Directory.Delete(fontDir, recursive: true);
        }
    }

    [SkippableFact]
    public void MixedOutlineTextUsesThePrimaryAndAsianFontRuns()
    {
        const string latinFont = "Arial";
        const string cjkFont = "Arial";
        Skip.If(!FontLoader.HasFont(latinFont) || !FontLoader.HasFont(cjkFont),
            $"Requires the installed outline fonts '{latinFont}' and '{cjkFont}'.");

        var style = new DxfTestTextStyle("MixedFontRuns", "Arial.ttf");
        var value = "CAD骑";
        var path = Save(document =>
        {
            document.TextStyles.Add(style);
            document.Entities.Add(new Text(value, new XY(0, 0), 10) { Style = style });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            try
            {
                Assert.NotNull(outcome.Scene);
                var expected = FontLoader.GetFontPath(value, latinFont, cjkFont, 10);
                var expectedVertices = Enumerable.Range(0, expected.Length / 6)
                    .SelectMany(index =>
                    {
                        var offset = index * 6;
                        var ax = expected[offset];
                        var ay = expected[offset + 1];
                        var bx = expected[offset + 2];
                        var by = expected[offset + 3];
                        var cx = expected[offset + 4];
                        var cy = expected[offset + 5];
                        var area = Math.Abs((bx - ax) * (cy - ay) - (by - ay) * (cx - ax));
                        return area < 1e-6f
                            ? Array.Empty<Vec3>()
                            : new[]
                            {
                                new Vec3(ax, ay, 0),
                                new Vec3(bx, by, 0),
                                new Vec3(cx, cy, 0)
                            };
                    })
                    .OrderBy(vertex => vertex.X)
                    .ThenBy(vertex => vertex.Y)
                    .ToArray();
                var actual = outcome.Scene.Vertices.Select(vertex => vertex.Position)
                    .OrderBy(vertex => vertex.X)
                    .ThenBy(vertex => vertex.Y)
                    .ToArray();

                Assert.Equal(expectedVertices, actual);
            }
            finally
            {
                outcome.Scene?.Dispose();
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [SkippableFact]
    public void MixedFontMetricsIncludeBothLatinAndCjkRuns()
    {
        Skip.If(!FontLoader.HasFont("Arial") || !FontLoader.HasFont("FangSong"),
            "Requires the installed Arial and FangSong fonts.");

        var mixedWidth = FontLoader.MeasureAdvanceWidth("A骑", "Arial", "FangSong", 10);
        var latinWidth = FontLoader.MeasureAdvanceWidth("A", "Arial", "FangSong", 10);
        var cjkWidth = FontLoader.MeasureAdvanceWidth("骑", "Arial", "FangSong", 10);

        Assert.InRange(Math.Abs(mixedWidth - (latinWidth + cjkWidth)), 0, 1.0f);
    }

    [SkippableFact]
    public void TextWidthUsesTheLastVisibleGlyphInkEdge()
    {
        Skip.If(!FontLoader.HasFont("Arial") || !FontLoader.HasFont("FangSong"),
            "Requires the installed Arial and FangSong fonts.");

        var text = "A骑";
        var lastVisibleCharacter = "骑";
        var expectedWidth = FontLoader.MeasureAdvanceWidth(text, "Arial", "FangSong", 10)
                            - FontLoader.MeasureAdvanceWidth(lastVisibleCharacter, "Arial", "FangSong", 10)
                            + FontLoader.MeasureBounds(lastVisibleCharacter, "Arial", "FangSong", 10).Right;

        Assert.Equal(expectedWidth, FontLoader.MeasureWidth(text, "Arial", "FangSong", 10));
    }

    [Theory]
    [InlineData("AVATAR", "Arial")]
    [InlineData("A骑字", "Arial")]
    [InlineData(BundledStrokeFonts.Latin, BundledStrokeFonts.Latin)]
    [InlineData("abc   ", BundledStrokeFonts.Latin)]
    [InlineData("😀A", "Arial")]
    public void TextWidthReplacesTheLastVisibleGlyphAdvanceAndKeepsFollowingSpaces(string text, string fontName)
    {
        var visibleRunes = text.EnumerateRunes().Where(rune => !Rune.IsWhiteSpace(rune)).ToArray();
        var lastVisibleCharacter = visibleRunes.Length == 0 ? null : visibleRunes[^1].ToString();
        var advanceWidth = FontLoader.MeasureAdvanceWidth(text, fontName, "FangSong", 10);
        var expectedWidth = string.IsNullOrEmpty(lastVisibleCharacter)
            ? advanceWidth
            : advanceWidth - FontLoader.MeasureAdvanceWidth(lastVisibleCharacter!, fontName, "FangSong", 10)
              + FontLoader.MeasureBounds(lastVisibleCharacter!, fontName, "FangSong", 10).Right;

        Assert.Equal(expectedWidth, FontLoader.MeasureWidth(text, fontName, "FangSong", 10));
    }

    [Theory]
    [InlineData("Arial")]
    [InlineData(BundledStrokeFonts.Latin)]
    public void TextWidthIncludesTrailingAndSpaceOnlyAdvances(string fontName)
    {
        var oneSpace = FontLoader.MeasureWidth(" ", fontName, "FangSong", 10);
        var threeSpaces = FontLoader.MeasureWidth("   ", fontName, "FangSong", 10);
        var word = FontLoader.MeasureWidth("A", fontName, "FangSong", 10);
        var wordWithTrailingSpace = FontLoader.MeasureWidth("A ", fontName, "FangSong", 10);
        var spaceOnlyAdvance = FontLoader.MeasureAdvanceWidth("   ", fontName, "FangSong", 10);

        Assert.True(oneSpace > 0);
        Assert.True(threeSpaces > oneSpace);
        Assert.Equal(spaceOnlyAdvance, threeSpaces);
        Assert.True(wordWithTrailingSpace > FontLoader.MeasureBounds("A", fontName, "FangSong", 10).Right);
    }

    [Fact]
    public void TextHeightUsesFontMetricsRatherThanGlyphBounds()
    {
        var capitalHeight = FontLoader.MeasureHeight("A", "Arial", "FangSong", 10);
        var descenderHeight = FontLoader.MeasureHeight("gj", "Arial", "FangSong", 10);

        Assert.True(capitalHeight > 0);
        Assert.Equal(capitalHeight, descenderHeight);
    }

    [Theory]
    [InlineData(10.0, 1.0, 50.0 / 3.0)]
    [InlineData(10.0, 0.0, 50.0 / 3.0)]
    [InlineData(10.0, 1.25, 20.833333333333332)]
    public void MTextLinePitchIsMeasuredIndependentlyFromGlyphHeight(double textHeight, double spacingFactor, double expected)
    {
        Assert.Equal(expected, DXFLoader.MeasureMTextLinePitch(textHeight, spacingFactor), 6);
    }

    [Fact]
    public void FontOutlinePreservesTheCounterInTheLetterO()
    {
        var path = Save(document =>
        {
            var style = new DxfTestTextStyle("ArialOutline", "arial.ttf");
            document.TextStyles.Add(style);
            document.Entities.Add(new Text("O", new XY(0, 0), 20) { Style = style });
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            var mesh = Assert.Single(outcome.Scene!.Layers.SelectMany(layer => layer.Drawables), item => item.primitiveType == GeometryPrimitive.Triangles);
            var vertices = outcome.Scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount).Select(vertex => vertex.Position).ToArray();
            var center = new Vec2(
                (vertices.Min(vertex => vertex.X) + vertices.Max(vertex => vertex.X)) / 2,
                (vertices.Min(vertex => vertex.Y) + vertices.Max(vertex => vertex.Y)) / 2);

            for (var i = 0; i < vertices.Length; i += 3)
                Assert.False(PointInTriangle(center, vertices[i], vertices[i + 1], vertices[i + 2]));
            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TextDescendersExtendBelowTheBaseline()
    {
        var path = Save(document =>
        {
            document.Entities.Add(new Text("x", new XYZ(0, 0, 0), 20));
            document.Entities.Add(new Text("g", new XYZ(30, 0, 0), 20));
        });

        try
        {
            var source = DxfReader.Read(path)!;
            var xHandle = source.Entities.OfType<TextEntity>().Single(text => text.Value == "x").Handle;
            var gHandle = source.Entities.OfType<TextEntity>().Single(text => text.Value == "g").Handle;
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            var scene = outcome.Scene!;

            float MinY(string handle)
            {
                var points = EntityPoints(
                    scene,
                    handle,
                    GeometryPrimitive.Lines,
                    GeometryPrimitive.Triangles);
                Assert.NotEmpty(points);
                return points.Min(point => point.Y);
            }

            Assert.InRange(MinY(Handle(xHandle)), -0.6f, 0.01f);
            Assert.True(MinY(Handle(gHandle)) < -1f, "The descender in 'g' should extend below the insertion baseline.");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MTextCreatesSeparateTextGeometryForEachLine()
    {
        var path = Save(document =>
        {
            var style = new DxfTestTextStyle("ArialOutline", "arial.ttf");
            document.TextStyles.Add(style);
            document.Entities.Add(new MText(@"First\PSecond", new XY(10, 20), 5)
            {
                AttachmentPoint = MTextAttachmentPoint.MiddleCenter,
                Style = style
            });
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.True(
                outcome.Result.Status == DxfLoadStatus.Success,
                string.Join(Environment.NewLine, outcome.Result.Issues.Select(issue => $"{issue.Kind}: {issue.Message}")));
            Assert.Equal(1, outcome.Result.LoadedEntityCount);
            var textMeshes = outcome.Scene!.Layers.SelectMany(layer => layer.Drawables).Where(mesh => mesh.primitiveType == GeometryPrimitive.Triangles).ToArray();
            Assert.True(textMeshes.Length >= 2);
            var expectedLineBounds = new[] { "First", "Second" }.Select(line =>
            {
                var geometry = FontLoader.GetFontGeometry(line, "Arial", "FangSong", 5);
                var localXs = geometry.OutlineTriangles.Where((_, index) => index % 2 == 0).ToArray();
                var lineOffset = 10 - FontLoader.MeasureWidth(line, "Arial", "FangSong", 5) / 2.0;
                return (MinX: lineOffset + localXs.Min(), MaxX: lineOffset + localXs.Max());
            }).OrderBy(bounds => bounds.MinX).ToArray();
            var actualLineBounds = textMeshes.Select(mesh =>
            {
                var points = outcome.Scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount)
                    .Select(vertex => vertex.Position).ToArray();
                return (MinX: points.Min(point => point.X), MaxX: points.Max(point => point.X));
            }).OrderBy(bounds => bounds.MinX).ToArray();
            Assert.Equal(expectedLineBounds.Length, actualLineBounds.Length);
            for (var index = 0; index < expectedLineBounds.Length; index++)
            {
                Assert.InRange(Math.Abs(actualLineBounds[index].MinX - expectedLineBounds[index].MinX), 0, 0.01);
                Assert.InRange(Math.Abs(actualLineBounds[index].MaxX - expectedLineBounds[index].MaxX), 0, 0.01);
            }
            Assert.True(outcome.Scene.AABB.IsValid);
            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void BundledStrokeFontProducesMeasuredCenterlineSegments()
    {
        const string fontName = BundledStrokeFonts.Latin;
        var face = Assert.IsAssignableFrom<StrokeFont>(BundledStrokeFonts.Find(fontName));
        Assert.True(face.HasGlyph(' '));
        Assert.True(face.HasGlyph('O'));

        const string text = "abc     def            b";
        var geometry = FontLoader.GetFontGeometry(text, fontName, "FangSong", 100);
        var width = FontLoader.MeasureWidth(text, fontName, "FangSong", 100);
        var bounds = FontLoader.MeasureBounds(text, fontName, "FangSong", 100);
        var spacesWidth = FontLoader.MeasureWidth("   ", fontName, "FangSong", 100);

        Assert.Empty(geometry.OutlineTriangles);
        Assert.NotEmpty(geometry.ShapeLineSegments);
        Assert.All(geometry.ShapeLineSegments, coordinate => Assert.True(float.IsFinite(coordinate)));
        Assert.True(width > 0);
        Assert.True(bounds.Width > 0);
        Assert.True(spacesWidth > 0);
    }

    [Fact]
    public void InstalledFontMeasuresSpaceAdvanceDirectly()
    {
        var width = FontLoader.MeasureWidth(" ", "Arial", "FangSong", 10);

        Assert.True(width > 0);
    }

    [Fact]
    public void MTextPreservesRepeatedSpacesWhenWrapped()
    {
        var singleSpace = LoadTextGeometry(new MText("A B", new XY(10, 20), 10, 100));
        var repeatedSpaces = LoadTextGeometry(new MText("A   B", new XY(10, 20), 10, 100));

        Assert.True(
            repeatedSpaces.Max(vertex => vertex.X) > singleSpace.Max(vertex => vertex.X),
            "Repeated spaces must retain their advance width in MTEXT.");
    }

    [Fact]
    public void MTextLeadingSimplexSpacesAffectWrapping()
    {
        const double textHeight = 100;
        const double rectangleWidth = 375.0425161308194;
        var style = new DxfTestTextStyle("LeadingSpaces", "simplex.shx");
        var insertionPoint = new XY(295.9263634883281, 2547.839036974598);
        var spacedText = new MText(new string(' ', 23) + "spc" + new string(' ', 23) + "def", insertionPoint, textHeight, rectangleWidth)
        {
            AttachmentPoint = MTextAttachmentPoint.TopLeft,
            Style = style
        };
        var explicitLines = new MText(@"\Pspc\Pdef", insertionPoint, textHeight, rectangleWidth)
        {
            AttachmentPoint = MTextAttachmentPoint.TopLeft,
            Style = style
        };

        Assert.Equal(LoadTextGeometry(explicitLines), LoadTextGeometry(spacedText));
    }

    [Fact]
    public void MTextAllowsASingleOverlongWordToOverflowTheRectangleWidth()
    {
        const float height = 10;
        var wideGlyphWidth = FontLoader.MeasureBounds("W", "Arial", "FangSong", height).Width;
        var rectangleWidth = wideGlyphWidth * 1.3f;
        var style = new DxfTestTextStyle("ArialWrap", "Arial", FontStyle.Regular);
        var geometry = LoadTextGeometry(new MText("ABCD", new XY(10, 20), height, rectangleWidth)
        {
            Style = style
        });

        Assert.True(
            geometry.Max(vertex => vertex.X) - geometry.Min(vertex => vertex.X) > rectangleWidth + 0.1f,
            "A single word wider than the MTEXT rectangle may overflow instead of breaking mid-word.");
        Assert.True(
            geometry.Max(vertex => vertex.Y) - geometry.Min(vertex => vertex.Y) <= height * 1.5f,
            "An overlong word should stay on one line when there is no word-break opportunity.");
    }

    [Fact]
    public void MTextTopToBottomDrawingDirectionCreatesVerticalText()
    {
        var path = Save(document => document.Entities.Add(new MText("AB", new XY(10, 20), 10)
        {
            DrawingDirection = MTextDrawingDirection.TopToBottom
        }));
        DxfLoadOutcome? outcome = null;

        try
        {
            outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.DoesNotContain(
                outcome.Result.Issues,
                issue => issue.Message.Contains("Vertical MTEXT drawing direction", StringComparison.OrdinalIgnoreCase));

            var vertices = outcome.Scene!.Vertices.Select(vertex => vertex.Position).ToArray();
            var width = vertices.Max(vertex => vertex.X) - vertices.Min(vertex => vertex.X);
            var height = vertices.Max(vertex => vertex.Y) - vertices.Min(vertex => vertex.Y);
            Assert.True(height > width, "Top-to-bottom MTEXT should occupy a vertical text column.");
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("simplex.shx", false)]
    [InlineData("txt.shx", false)]
    [InlineData("simplex.shx", true)]
    [InlineData("txt.shx", true)]
    public void MTextUsesFiveThirdsDefaultPitchForAllFontsAndFormattingPaths(string fontFile, bool richFormatting)
    {
        const double textHeight = 10;
        var style = new DxfTestTextStyle("LinePitch", fontFile);
        var oneLineValue = richFormatting ? @"{\C1;A}" : "A";
        var twoLinesValue = richFormatting ? @"{\C1;A}\P{\C1;A}" : @"A\PA";
        var oneLine = LoadTextGeometry(new MText(oneLineValue, new XY(10, 20), textHeight)
        {
            Style = style
        });
        var twoLines = LoadTextGeometry(new MText(twoLinesValue, new XY(10, 20), textHeight)
        {
            Style = style
        });
        var oneLineHeight = oneLine.Max(vertex => vertex.Y) - oneLine.Min(vertex => vertex.Y);
        var twoLineHeight = twoLines.Max(vertex => vertex.Y) - twoLines.Min(vertex => vertex.Y);

        Assert.InRange(twoLineHeight - oneLineHeight, textHeight * 5.0 / 3.0 - 0.1, textHeight * 5.0 / 3.0 + 0.1);
    }

    [Fact]
    public void MTextInlineColorsAndParagraphAlignmentAreApplied()
    {
        var path = Save(document =>
        {
            var style = new DxfTestTextStyle("ArialOutline", "arial.ttf");
            document.TextStyles.Add(style);
            document.Entities.Add(new MText(
                @"{\C1;Left}\P\pxqr;{\C3;Right}\P\pxqc;{\C5;Center}\P{\C2;\H2x;Large}",
                new XY(10, 20),
                5,
                80) { Style = style });
        });
        DxfLoadOutcome? outcome = null;

        try
        {
            outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            var scene = outcome.Scene!;
            var entity = Assert.Single(scene.Entities, item => item.EntityType == "MText");
            var meshes = scene.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.EntityRanges.Any(range => range.Entity.Id == entity.Id) && mesh.primitiveType == GeometryPrimitive.Triangles)
                .ToArray();

            (float MinX, float MaxX, float MinY, float MaxY) BoundsForAci(short index)
            {
                var color = AciColor.FromCadIndex(index).ToColor();
                var expected = 0xFF000000u | ((uint)color.B << 16) | ((uint)color.G << 8) | color.R;
                var vertices = meshes
                    .Where(mesh => scene.InstanceAttributes[(int)mesh.firstInstance].Color == expected)
                    .SelectMany(mesh => Enumerable.Range(0, (int)mesh.vertexCount)
                        .Select(vertexIndex => scene.Vertices[mesh.vertexOffset + vertexIndex].Position))
                    .ToArray();
                Assert.NotEmpty(vertices);
                return (vertices.Min(vertex => vertex.X), vertices.Max(vertex => vertex.X),
                    vertices.Min(vertex => vertex.Y), vertices.Max(vertex => vertex.Y));
            }

            var left = BoundsForAci(1);
            var right = BoundsForAci(3);
            var center = BoundsForAci(5);
            var large = BoundsForAci(2);

            Assert.True(left.MinX < center.MinX, "Center-aligned text should begin right of the left-aligned text.");
            Assert.True(center.MinX < right.MinX, "Right-aligned text should begin right of the center-aligned text.");
            Assert.True(large.MaxY - large.MinY > (left.MaxY - left.MinY) * 1.7,
                "Inline height scaling should enlarge the matching text run.");
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void MTextInlineWordsHaveNonOverlappingGeometry()
    {
        var path = Save(document =>
        {
            var style = new DxfTestTextStyle("ArialOutline", "arial.ttf");
            document.TextStyles.Add(style);
            document.Entities.Add(new MText(
                @"{\C1;first second third fourth fifth}",
                new XY(10, 20),
                5,
                100) { Style = style });
        });
        DxfLoadOutcome? outcome = null;

        try
        {
            outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            var scene = outcome.Scene!;
            var entity = Assert.Single(scene.Entities, item => item.EntityType == "MText");
            var wordBounds = scene.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.EntityRanges.Any(range => range.Entity.Id == entity.Id) && mesh.primitiveType == GeometryPrimitive.Triangles)
                .Select(mesh => Enumerable.Range(0, (int)mesh.vertexCount)
                    .Select(index => scene.Vertices[mesh.vertexOffset + index].Position)
                    .ToArray())
                .Select(vertices => (
                    MinX: vertices.Min(point => point.X),
                    MaxX: vertices.Max(point => point.X),
                    MinY: vertices.Min(point => point.Y),
                    MaxY: vertices.Max(point => point.Y)))
                .ToArray();

            Assert.Equal(5, wordBounds.Length);
            for (var first = 0; first < wordBounds.Length; first++)
            for (var second = first + 1; second < wordBounds.Length; second++)
            {
                var horizontalOverlap = wordBounds[first].MaxX > wordBounds[second].MinX + 0.01f &&
                                        wordBounds[second].MaxX > wordBounds[first].MinX + 0.01f;
                var verticalOverlap = wordBounds[first].MaxY > wordBounds[second].MinY + 0.01f &&
                                      wordBounds[second].MaxY > wordBounds[first].MinY + 0.01f;
                Assert.False(horizontalOverlap && verticalOverlap,
                    $"Inline text geometry overlaps: {wordBounds[first]} and {wordBounds[second]}.");
            }
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [SkippableFact]
    public void ComplexMTextFixtureRendersInlineAciColors()
    {
        TestAssets.SkipUnlessAvailable();
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "mtext_complex_inline_codes.dxf");
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.NotNull(outcome.Scene);
            var scene = outcome.Scene!;
            var entity = Assert.Single(scene.Entities, item => item.Handle == "9A");
            var textMeshes = scene.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.EntityRanges.Any(range => range.Entity.Id == entity.Id) && mesh.primitiveType == GeometryPrimitive.Triangles)
                .ToArray();

            foreach (short aciIndex in new short[] { 1, 2, 3, 4, 5 })
            {
                var color = AciColor.FromCadIndex(aciIndex).ToColor();
                var expected = 0xFF000000u | ((uint)color.B << 16) | ((uint)color.G << 8) | color.R;
                Assert.Contains(textMeshes, mesh => scene.InstanceAttributes[(int)mesh.firstInstance].Color == expected);
            }

            var wordBounds = textMeshes.Select(mesh =>
            {
                var vertices = Enumerable.Range(0, (int)mesh.vertexCount)
                    .Select(index => scene.Vertices[mesh.vertexOffset + index].Position)
                    .ToArray();
                return (MinX: vertices.Min(vertex => vertex.X), MaxX: vertices.Max(vertex => vertex.X),
                    MinY: vertices.Min(vertex => vertex.Y), MaxY: vertices.Max(vertex => vertex.Y));
            }).ToArray();
            var overlaps = new List<string>();
            for (var left = 0; left < wordBounds.Length; left++)
            for (var right = left + 1; right < wordBounds.Length; right++)
            {
                var overlapX = Math.Min(wordBounds[left].MaxX, wordBounds[right].MaxX) - Math.Max(wordBounds[left].MinX, wordBounds[right].MinX);
                var overlapY = Math.Min(wordBounds[left].MaxY, wordBounds[right].MaxY) - Math.Max(wordBounds[left].MinY, wordBounds[right].MinY);
                if (overlapX > 0.1f && overlapY > 0.1f)
                    overlaps.Add($"{left}/{right}: dx={overlapX:F2}, dy={overlapY:F2}");
            }
            Assert.Empty(overlaps);
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [SkippableFact]
    public void ComplexMTextNegativeNormalMirrorsGlyphsAcrossItsBaseline()
    {
        TestAssets.SkipUnlessAvailable();
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "mtext_complex_inline_codes.dxf");
        var document = DxfReader.Read(path)!;
        var upright = Assert.Single(document.Entities.OfType<ACadSharp.Entities.MText>(), item => Handle(item.Handle) == "9A");
        var mirrored = Assert.Single(document.Entities.OfType<ACadSharp.Entities.MText>(), item => Handle(item.Handle) == "E1");
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.NotNull(outcome.Scene);
            var scene = outcome.Scene!;
            Vec3[] GetTriangleVertices(string handle)
            {
                var entity = Assert.Single(scene.Entities, item => item.Handle == handle);
                return scene.Layers.SelectMany(layer => layer.Drawables)
                    .Where(mesh => mesh.EntityRanges.Any(range => range.Entity.Id == entity.Id) &&
                                   mesh.primitiveType == GeometryPrimitive.Triangles)
                    .SelectMany(mesh => Enumerable.Range(0, (int)mesh.vertexCount)
                        .Select(index => scene.Vertices[mesh.vertexOffset + index].Position))
                    .ToArray();
            }

            var uprightVertices = GetTriangleVertices("9A");
            var mirroredVertices = GetTriangleVertices("E1");

            Assert.Equal(-1, mirrored.Normal.Z);
            Assert.Equal(uprightVertices.Length, mirroredVertices.Length);
            Assert.NotEmpty(uprightVertices);
            for (var index = 0; index < uprightVertices.Length; index++)
            {
                var expected = new Vec3(
                    uprightVertices[index].X - (float)upright.InsertPoint.X + (float)mirrored.InsertPoint.X,
                    (float)mirrored.InsertPoint.Y - (uprightVertices[index].Y - (float)upright.InsertPoint.Y),
                    uprightVertices[index].Z);
                Assert.InRange(Math.Abs(expected.X - mirroredVertices[index].X), 0, 1e-3f);
                Assert.InRange(Math.Abs(expected.Y - mirroredVertices[index].Y), 0, 1e-3f);
                Assert.InRange(Math.Abs(expected.Z - mirroredVertices[index].Z), 0, 1e-3f);
            }
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void TextNegativeNormalMirrorsItsGlyphsAcrossTheEntityPlane()
    {
        var upright = LoadTextGeometry(new Text("L", XY.Zero, 10));
        var reversed = LoadTextGeometry(new Text("L", XY.Zero, 10)
        {
            Normal = new XYZ(0, 0, -1)
        });

        Assert.Equal(upright.Length, reversed.Length);
        Assert.InRange(Math.Abs(reversed.Min(point => point.X) + upright.Max(point => point.X)), 0, 1e-3f);
        Assert.InRange(Math.Abs(reversed.Max(point => point.X) + upright.Min(point => point.X)), 0, 1e-3f);
        Assert.InRange(Math.Abs(reversed.Min(point => point.Y) - upright.Min(point => point.Y)), 0, 1e-3f);
        Assert.InRange(Math.Abs(reversed.Max(point => point.Y) - upright.Max(point => point.Y)), 0, 1e-3f);
    }

    [Fact]
    public void TextWithTiltedNormalRendersInItsThreeDimensionalPlane()
    {
        var vertices = LoadTextGeometry(new Text("L", XY.Zero, 10)
        {
            Normal = new XYZ(0, 1, 0)
        });

        Assert.NotEmpty(vertices);
        Assert.All(vertices, point => Assert.InRange(Math.Abs(point.Y), 0, 1e-3f));
        Assert.True(vertices.Max(point => point.Z) - vertices.Min(point => point.Z) > 1);
    }

    [Fact]
    public void MTextWithTiltedNormalRendersInItsThreeDimensionalPlane()
    {
        var vertices = LoadTextGeometry(new MText("L", XY.Zero, 10)
        {
            Normal = new XYZ(0, 1, 0)
        });

        Assert.NotEmpty(vertices);
        Assert.All(vertices, point => Assert.InRange(Math.Abs(point.Y), 0, 1e-3f));
        Assert.True(vertices.Max(point => point.Z) - vertices.Min(point => point.Z) > 1);
    }

    [Fact]
    public void AlignedTextTransformsItsRawOcsAlignmentPointToWorldCoordinates()
    {
        var path = Save(document =>
            document.Entities.Add(new Text("ABCDEFGHIJKL", XY.Zero, 10)));
        var normal = new XYZ(0, 1, 0);
        var rawInsertion = new XYZ(1, 2, 3);
        var rawAlignment = new XYZ(101, 202, 3);

        try
        {
            // DXF group 10/11 values are OCS; the source fixture's parsed coordinates are compared in WCS.
            var lines = File.ReadAllLines(path).ToList();
            var textStart = Enumerable.Range(0, lines.Count - 1)
                .Single(index => lines[index].Trim() == "0" && lines[index + 1].Trim() == "TEXT");
            var nextEntity = textStart + 2;
            while (nextEntity < lines.Count && lines[nextEntity].Trim() != "0")
                nextEntity += 2;
            var textEnd = nextEntity - 2;

            void SetGroup(int code, double value)
            {
                var formatted = value.ToString("R", CultureInfo.InvariantCulture);
                for (var index = textStart + 2; index <= textEnd; index += 2)
                {
                    if (int.Parse(lines[index].Trim(), CultureInfo.InvariantCulture) != code)
                        continue;

                    lines[index + 1] = formatted;
                    return;
                }

                lines.Insert(textEnd + 2, formatted);
                lines.Insert(textEnd + 2, code.ToString(CultureInfo.InvariantCulture));
                textEnd += 2;
            }

            SetGroup(10, rawInsertion.X);
            SetGroup(20, rawInsertion.Y);
            SetGroup(30, rawInsertion.Z);
            SetGroup(11, rawAlignment.X);
            SetGroup(21, rawAlignment.Y);
            SetGroup(31, rawAlignment.Z);
            SetGroup(72, 3);
            SetGroup(73, 0);
            SetGroup(210, normal.X);
            SetGroup(220, normal.Y);
            SetGroup(230, normal.Z);
            File.WriteAllLines(path, lines);

            var expectedStart = DxfGeometryTransform.OcsToWorld(rawInsertion, normal);
            var expectedEnd = DxfGeometryTransform.OcsToWorld(rawAlignment, normal);

            var spans = MeasureAlignedTextSpans(path, expectedStart, expectedEnd, normal);
            Assert.True(spans.AxisSpan > 180, $"Expected aligned text along OCS X, got {spans.AxisSpan:F2} units.");
            Assert.True(spans.SideSpan < spans.AxisSpan * 0.15f,
                $"Expected text height perpendicular to its baseline, got {spans.SideSpan:F2} of {spans.AxisSpan:F2} units.");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void NegativeExtrusionMapsNonTextPlanarEntitiesThroughTheirOcs()
    {
        var path = Save(document =>
        {
            document.Entities.Add(new DxfTestPolyline2D(
            [
                new DxfTestPolyline2DVertex(1, 2),
                new DxfTestPolyline2DVertex(3, 2)
            ])
            {
                Normal = new XYZ(0, 0, -1)
            });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var points = scene.Vertices.Select(vertex => vertex.Position).ToArray();

            Assert.InRange(points.Min(point => point.X), -3.001, -2.999);
            Assert.InRange(points.Max(point => point.X), -1.001, -0.999);
            Assert.All(points, point => Assert.InRange(Math.Abs(point.Y - 2), 0, 1e-3f));
            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CaretEncodedPrintableCharactersMatchTheirDecodedText(bool multiline)
    {
        var decodedGeometry = LoadTextGeometry("abc!def", multiline);
        Vec3[] encodedGeometry;

        if (multiline)
        {
            encodedGeometry = LoadTextGeometry("abc^adef", multiline: true);
        }
        else
        {
            // The ACadSharp writer escapes literal carets as "^ ". Replace the serialized
            // value so this case exercises a raw DXF caret code rather than the writer escape.
            var path = Save(document => document.Entities.Add(new Text("abc!def", new XY(10, 20), 5)));
            try
            {
                var lines = File.ReadAllLines(path);
                var found = false;
                for (var index = 0; index + 1 < lines.Length; index += 2)
                {
                    if (lines[index].Trim() != "1" || lines[index + 1] != "abc!def")
                        continue;

                    lines[index + 1] = "abc^adef";
                    found = true;
                    break;
                }
                Assert.True(found, "The serialized TEXT value was not found in the DXF fixture.");
                File.WriteAllLines(path, lines);
                encodedGeometry = LoadTextGeometryFromPath(path);
            }
            finally
            {
                File.Delete(path);
            }
        }

        Assert.Equal(decodedGeometry, encodedGeometry);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NonPrintableControlCharactersAreOmittedFromTextGeometry(bool multiline)
    {
        var controlGeometry = LoadTextGeometry("abc\u0001def", multiline);
        var cleanGeometry = LoadTextGeometry("abcdef", multiline);

        Assert.Equal(cleanGeometry, controlGeometry);
    }

    [Fact]
    public void MTextTabsAreRenderedAsSpacesInsteadOfControlGlyphs()
    {
        var tabGeometry = LoadTextGeometry("abc\tdef", multiline: true);
        var spaceGeometry = LoadTextGeometry("abc def", multiline: true);

        Assert.Equal(spaceGeometry, tabGeometry);
    }

    [Fact]
    public void MTextCaretEncodedNewlineCreatesSeparateTextGeometry()
    {
        var encodedGeometry = LoadTextGeometry("First^JSecond", multiline: true);
        var paragraphGeometry = LoadTextGeometry(@"First\PSecond", multiline: true);

        Assert.Equal(paragraphGeometry, encodedGeometry);
    }

    [Fact]
    public void MTextColumnBreakPreservesTextAfterTheFirstColumn()
    {
        var path = Save(document => document.Entities.Add(new MText(@"First\NSecond", new XY(10, 20), 5)));

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(1, outcome.Result.LoadedEntityCount);
            Assert.Equal(0, outcome.Result.SkippedEntityCount);
            var issue = Assert.Single(outcome.Result.Issues, item => item.Kind == DxfLoadIssueKind.StyleDegraded);
            Assert.Contains("column breaks were preserved", issue.Message, StringComparison.Ordinal);

            var columnBreakGeometry = outcome.Scene!.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.primitiveType is GeometryPrimitive.Triangles or GeometryPrimitive.Lines)
                .SelectMany(mesh => outcome.Scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount))
                .Select(vertex => vertex.Position)
                .ToArray();
            Assert.Equal(LoadTextGeometry(@"First\PSecond", multiline: true), columnBreakGeometry);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MTextWithCaretEncodedBackslashLoadsWithoutAStyleDegradation()
    {
        var path = Save(document => document.Entities.Add(new MText(@"\: abc^\def", new XY(0, 0), 5)));

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(1, outcome.Result.LoadedEntityCount);
            Assert.Equal(0, outcome.Result.SkippedEntityCount);
            Assert.DoesNotContain(outcome.Result.Issues, issue => issue.Kind == DxfLoadIssueKind.StyleDegraded);
            Assert.Contains(outcome.Scene!.Layers.SelectMany(layer => layer.Drawables), mesh =>
                mesh.primitiveType is GeometryPrimitive.Lines or GeometryPrimitive.Triangles);
            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MTextUnicodeEscapeDecodesWithoutDegradation()
    {
        var path = Save(document => document.Entities.Add(new MText(@"94\U+00B0", new XY(10, 20), 5)));
        try
        {
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Empty(outcome.Result.Issues);
            var decoded = scene.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.primitiveType is GeometryPrimitive.Triangles or GeometryPrimitive.Lines)
                .SelectMany(mesh => scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount))
                .Select(vertex => vertex.Position)
                .ToArray();
            Assert.Equal(LoadTextGeometry("94°", multiline: true), decoded);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MTextInlineObliqueTrackingBoldItalicAndDecorationsRenderWithoutDegradation()
    {
        static MText ArialMText(string value, MTextAttachmentPoint attachment = MTextAttachmentPoint.TopLeft) =>
            new(value, new XY(0, 0), 10)
            {
                Style = new DxfTestTextStyle("ArialStyle", "arial.ttf"),
                AttachmentPoint = attachment
            };
        var obliquePath = Save(document => document.Entities.Add(ArialMText(@"{\Q15;I}")));
        var plainPath = Save(document => document.Entities.Add(ArialMText(@"{\Q0;I}")));
        var trackedPath = Save(document => document.Entities.Add(ArialMText(@"{\T1.5;ABCD}")));
        var untrackedPath = Save(document => document.Entities.Add(ArialMText(@"{\T1;ABCD}")));
        var boldItalicPath = Save(document => document.Entities.Add(ArialMText(@"{\fArial|b1|i0;test} {\fArial|b0|i1;test}")));
        var regularFontPath = Save(document => document.Entities.Add(ArialMText(@"{\fArial|b0|i0;test} {\fArial|b0|i0;test}")));
        var decoPath = Save(document => document.Entities.Add(ArialMText(@"{\O\C3;AAA}\P{\K\C4;BBB}\P{\L\C5;CCC}", MTextAttachmentPoint.BottomLeft)));
        try
        {
            static (DxfLoadOutcome Outcome, Vec3[] Vertices) LoadTriangles(string dxfPath)
            {
                var outcome = DXFLoader.Load(dxfPath);
                var scene = Assert.IsType<SceneGraph>(outcome.Scene);
                var verts = scene.Layers.SelectMany(layer => layer.Drawables)
                    .Where(mesh => mesh.primitiveType == GeometryPrimitive.Triangles)
                    .SelectMany(mesh => scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount))
                    .Select(v => v.Position)
                    .ToArray();
                return (outcome, verts);
            }

            var (obliqueOut, obliqueVerts) = LoadTriangles(obliquePath);
            var (plainOut, plainVerts) = LoadTriangles(plainPath);
            using (obliqueOut.Scene)
            using (plainOut.Scene)
            {
                Assert.Equal(DxfLoadStatus.Success, obliqueOut.Result.Status);
                Assert.Empty(obliqueOut.Result.Issues);
                var expectedShear = 10f * MathF.Tan(15f * MathF.PI / 180f);
                Assert.True(obliqueVerts.Max(v => v.X) > plainVerts.Max(v => v.X) + expectedShear * 0.8f);
            }

            var (trackedOut, trackedVerts) = LoadTriangles(trackedPath);
            var (untrackedOut, untrackedVerts) = LoadTriangles(untrackedPath);
            using (trackedOut.Scene)
            using (untrackedOut.Scene)
            {
                Assert.Equal(DxfLoadStatus.Success, trackedOut.Result.Status);
                Assert.Empty(trackedOut.Result.Issues);
                var trackedSpan = trackedVerts.Max(v => v.X) - trackedVerts.Min(v => v.X);
                var untrackedSpan = untrackedVerts.Max(v => v.X) - untrackedVerts.Min(v => v.X);
                Assert.True(trackedSpan > untrackedSpan * 1.25f);
            }

            var (boldItalicOut, boldItalicVerts) = LoadTriangles(boldItalicPath);
            var (regularOut, regularVerts) = LoadTriangles(regularFontPath);
            using (boldItalicOut.Scene)
            using (regularOut.Scene)
            {
                Assert.Equal(DxfLoadStatus.Success, boldItalicOut.Result.Status);
                Assert.Empty(boldItalicOut.Result.Issues);
                Assert.NotEqual(regularVerts, boldItalicVerts);
            }

            var decoOut = DXFLoader.Load(decoPath);
            using (var scene = Assert.IsType<SceneGraph>(decoOut.Scene))
            {
                Assert.Equal(DxfLoadStatus.Success, decoOut.Result.Status);
                Assert.Empty(decoOut.Result.Issues);
                var lineSegments = scene.Layers.SelectMany(layer => layer.Drawables)
                    .Where(mesh => mesh.primitiveType == GeometryPrimitive.Lines)
                    .SelectMany(mesh =>
                    {
                        var color = scene.InstanceAttributes[(int)mesh.firstInstance].Color;
                        var verts = scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount).ToArray();
                        var segs = new List<(Vec3 A, Vec3 B, uint Color)>();
                        for (var i = 0; i + 1 < verts.Length; i += 2)
                            segs.Add((verts[i].Position, verts[i + 1].Position, color));
                        return segs;
                    })
                    .ToArray();
                Assert.Equal(3, lineSegments.Length);
                uint PackAci(short index)
                {
                    var c = AciColor.FromCadIndex(index).ToColor();
                    return 0xFF000000u | ((uint)c.B << 16) | ((uint)c.G << 8) | c.R;
                }
                var green = Assert.Single(lineSegments, s => s.Color == PackAci(3));
                var cyan = Assert.Single(lineSegments, s => s.Color == PackAci(4));
                var blue = Assert.Single(lineSegments, s => s.Color == PackAci(5));
                var pitch = (float)DXFLoader.MeasureMTextLinePitch(10, 1);
                var bottomDescent = FontLoader.GetBaselineDescent("CCC", "arial.ttf", "FangSong", 10f);
                // BottomLeft: line 2 (CCC) baseline sits at y = bottomDescent so its cell descent touches y = 0.
                Assert.InRange(Math.Abs(green.A.Y - (2 * pitch + bottomDescent + 12.5f)), 0, 1e-2f);
                Assert.InRange(Math.Abs(cyan.A.Y - (pitch + bottomDescent + 5.0f)), 0, 1e-2f);
                Assert.InRange(Math.Abs(blue.A.Y - (bottomDescent - 2.5f)), 0, 1e-2f);
            }
        }
        finally
        {
            foreach (var p in new[] { obliquePath, plainPath, trackedPath, untrackedPath, boldItalicPath, regularFontPath, decoPath })
                File.Delete(p);
        }
    }

    [Fact]
    public void MTextStackedFractionsRenderNumeratorDenominatorAndBars()
    {
        var path = Save(document =>
        {
            var style = new DxfTestTextStyle("ArialStyle", "arial.ttf");
            document.Entities.Add(new MText(@"{\A1;\H0.7x;\S1/2;}", new XY(0, 0), 10) { Style = style, AttachmentPoint = MTextAttachmentPoint.BottomLeft });
            document.Entities.Add(new MText(@"{\A1;\H0.7x;\S1#2;}", new XY(30, 0), 10) { Style = style, AttachmentPoint = MTextAttachmentPoint.BottomLeft });
            document.Entities.Add(new MText(@"{\A1;\H0.7x;\S1^ 2;}", new XY(60, 0), 10) { Style = style, AttachmentPoint = MTextAttachmentPoint.BottomLeft });
        });
        try
        {
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Empty(outcome.Result.Issues);

            var segments = scene.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.primitiveType == GeometryPrimitive.Lines)
                .SelectMany(mesh =>
                {
                    var verts = scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount).ToArray();
                    var list = new List<(Vec3 A, Vec3 B)>();
                    for (var i = 0; i + 1 < verts.Length; i += 2)
                        list.Add((verts[i].Position, verts[i + 1].Position));
                    return list;
                })
                .ToArray();

            // Horizontal bar for '/' and diagonal slash for '#'; tolerance '^' has no bar.
            Assert.Equal(2, segments.Length);
            var horizontal = Assert.Single(segments, s => Math.Abs(s.A.Y - s.B.Y) < 1e-3f);
            var diagonal = Assert.Single(segments, s => Math.Abs(s.A.Y - s.B.Y) > 1f);
            Assert.True(horizontal.A.X < 20f);
            Assert.True(diagonal.A.X > 20f && diagonal.A.X < 50f);
            Assert.True(diagonal.B.X > diagonal.A.X && diagonal.B.Y > diagonal.A.Y);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MTextParagraphTabStopsAlignBulletItems()
    {
        var path = Save(document => document.Entities.Add(new MText(@"\pxi-3,l4t4;{\A1;•^Ifirst item}", new XY(0, 0), 10)
        {
            Style = new DxfTestTextStyle("ArialStyle", "arial.ttf"),
            AttachmentPoint = MTextAttachmentPoint.TopLeft,
            RectangleWidth = 200
        }));
        try
        {
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Empty(outcome.Result.Issues);
            var wordBounds = scene.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.primitiveType == GeometryPrimitive.Triangles && mesh.vertexCount > 0)
                .Select(mesh =>
                {
                    var verts = scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount).ToArray();
                    return (MinX: verts.Min(v => v.Position.X), MaxX: verts.Max(v => v.Position.X));
                })
                .OrderBy(b => b.MinX)
                .ToArray();
            Assert.True(wordBounds.Length >= 2);
            // Bullet starts near (4 - 3) * 10 = 10; "first" starts near tab stop 4 * 10 = 40.
            Assert.InRange(wordBounds[0].MinX, 8f, 15f);
            Assert.InRange(wordBounds[1].MinX, 38f, 45f);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [SkippableFact]
    public void SampleLayoutPaperSheetUsesRotatedA4Dimensions()
    {
        TestAssets.SkipUnlessSampleAvailable();
        var outcome = DXFLoader.Load(TestAssets.SampleDxfPath!);
        try
        {
            var layout = Assert.Single(outcome.Layouts!, candidate => candidate.Name == "Layout1");
            Assert.True(layout.PaperSheet.IsValid);
            Assert.Equal(0f, layout.PaperSheet.Min.X, 3);
            Assert.Equal(0f, layout.PaperSheet.Min.Y, 3);
            Assert.Equal(297f, layout.PaperSheet.Max.X, 3);
            Assert.Equal(210f, layout.PaperSheet.Max.Y, 3);
            Assert.NotNull(layout.PaperSheetScene);
            Assert.False(layout.PaperGrid.Enabled);
            var viewport = Assert.Single(layout.Viewports);
            Assert.True(viewport.Grid.Enabled);
            Assert.Equal(10f, viewport.Grid.SpacingX, 3);
            Assert.Equal(10f, viewport.Grid.SpacingY, 3);
            Assert.Equal(5, viewport.Grid.MajorFrequency);
            Assert.True(viewport.Grid.Adaptive);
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
    public void LayoutPaperGridReadsPaperViewportStatusAndSpacing()
    {
        var path = Save(document =>
        {
            document.PaperSpace.Layout.PaperWidth = 100;
            document.PaperSpace.Layout.PaperHeight = 60;
            document.PaperSpace.Entities.Add(new Line(new XYZ(10, 10, 0), new XYZ(20, 10, 0)));
            var paperViewport = document.PaperSpace.Layout.PaperViewport ??
                                new Viewport { Center = new XYZ(50, 30, 0), Width = 100, Height = 60 };
            paperViewport.Status = ViewportStatusFlags.GridMode | ViewportStatusFlags.AdaptiveGridDisplay;
            paperViewport.GridSpacing = new XY(5, 7);
            if (document.PaperSpace.Layout.PaperViewport == null)
                document.PaperSpace.Layout.AddViewport(paperViewport);
        });
        try
        {
            var outcome = DXFLoader.Load(path);
            try
            {
                var layout = Assert.Single(outcome.Layouts!);
                Assert.True(layout.PaperGrid.Enabled);
                Assert.Equal(5f, layout.PaperGrid.SpacingX, 3);
                Assert.Equal(7f, layout.PaperGrid.SpacingY, 3);
                Assert.True(layout.PaperGrid.Adaptive);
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
            File.Delete(path);
        }
    }

    [SkippableFact]
    public void SampleDxfMTextInlineFormattingLoadsWithoutDegradation()
    {
        TestAssets.SkipUnlessSampleAvailable();
        var outcome = DXFLoader.Load(TestAssets.SampleDxfPath!);
        using var scene = Assert.IsType<SceneGraph>(outcome.Scene);
        Assert.DoesNotContain(
            outcome.Result.Issues,
            issue => issue.EntityType.Equals("MTEXT", StringComparison.OrdinalIgnoreCase) &&
                     issue.Kind == DxfLoadIssueKind.StyleDegraded);
    }

    [Fact]
    public void InfiniteEntitiesFollowTheCurrentViewFrustum()
    {
        var path = Save(document =>
        {
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(10, 10, 0)));
            document.Entities.Add(new Ray(new XYZ(5, 5, 0), new XYZ(1, 0, 0)));
            document.Entities.Add(new XLine(new XYZ(5, 5, 0), new XYZ(0, 1, 0)));
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(3, outcome.Result.LoadedEntityCount);
            Assert.True(outcome.Scene!.AABB.IsValid);
            Assert.Equal(new Vec3(0, 0, 0), outcome.Scene.AABB.Min);
            Assert.Equal(new Vec3(10, 10, 0), outcome.Scene.AABB.Max);
            Assert.True(outcome.Scene.Vertices.Count >= 6);

            var infiniteMeshes = outcome.Scene.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.InfiniteLine.HasValue)
                .ToArray();
            Assert.Equal(2, infiniteMeshes.Length);

            var changed = new List<GpuMesh>();
            var initialView = new ViewFrustum(OpenTkAdapter.FromOpenTk(OpenTK.Mathematics.Matrix4.CreateOrthographicOffCenter(
                -5, 15, -5, 15, -20, 20)));
            outcome.Scene.UpdateInfiniteLineGeometry(initialView, changed);

            var rayMesh = Assert.Single(infiniteMeshes, mesh => !mesh.InfiniteLine!.Value.BothDirections);
            var rayVertices = outcome.Scene.Vertices.Skip(rayMesh.vertexOffset).Take(2).Select(vertex => vertex.Position).ToArray();
            Assert.Equal(5, rayVertices[0].Y);
            Assert.Equal(5, rayVertices[1].Y);
            Assert.Equal(5, rayVertices[0].X);
            Assert.Equal(15, rayVertices[1].X);

            var movedView = new ViewFrustum(OpenTkAdapter.FromOpenTk(OpenTK.Mathematics.Matrix4.CreateOrthographicOffCenter(
                100, 120, -5, 15, -20, 20)));
            outcome.Scene.UpdateInfiniteLineGeometry(movedView, changed);
            rayVertices = outcome.Scene.Vertices.Skip(rayMesh.vertexOffset).Take(2).Select(vertex => vertex.Position).ToArray();
            Assert.Equal(100, rayVertices[0].X);
            Assert.Equal(120, rayVertices[1].X);

            var xlineMesh = Assert.Single(infiniteMeshes, mesh => mesh.InfiniteLine!.Value.BothDirections);
            var xlineVertices = outcome.Scene.Vertices.Skip(xlineMesh.vertexOffset).Take(2).Select(vertex => vertex.Position).ToArray();
            Assert.Equal(xlineVertices[0], xlineVertices[1]);
            Assert.Equal(new Vec3(5, 5, 0), xlineVertices[0]);

            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void PolygonMeshConvertsToTriangleGeometry()
    {
        var mesh = new PolygonMesh(
            3,
            2,
            new[]
            {
                new XYZ(0, 0, 0), new XYZ(0, 10, 0),
                new XYZ(5, 0, 0), new XYZ(5, 10, 0),
                new XYZ(10, 0, 0), new XYZ(10, 10, 0)
            });
        var path = Save(document => document.Entities.Add(mesh));

        try
        {
            // ACadSharp currently writes the M vertex count to DXF group 72 as well;
            // set N explicitly so this asymmetric reader fixture contains valid dimensions.
            SetRawEntityGroups(path, "POLYLINE", 71, "3", (72, 2));
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(1, outcome.Result.LoadedEntityCount);
            var scene = outcome.Scene!;
            var geometry = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                item => item.RenderState.Role == GeometryRenderRole.SurfaceMeshFill);
            Assert.Equal(6u, geometry.vertexCount);
            Assert.Equal(12u, geometry.indexCount);
            Assert.Equal(14u, geometry.edgeIndexCount);
            Assert.True(scene.Indices.Skip((int)geometry.firstIndex).Take(6)
                .SequenceEqual(new ushort[] { 0, 2, 3, 0, 3, 1 }));
            Assert.Equal(new Vec3(0, 0, 0), outcome.Scene.AABB.Min);
            Assert.Equal(new Vec3(10, 10, 0), outcome.Scene.AABB.Max);
            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public void PolygonMeshClosureFollowsItsMAndNDirections(bool splineFit, bool closeM, bool closeN)
    {
        const short mCount = 3;
        const short nCount = 4;
        var mesh = new ACadSharp.Entities.PolygonMesh
        {
            MVertexCount = mCount,
            NVertexCount = nCount,
            MSmoothSurfaceDensity = mCount,
            NSmoothSurfaceDensity = nCount,
            Flags = (splineFit ? PolylineFlags.SplineFit : PolylineFlags.Default) |
                    (closeM ? PolylineFlags.ClosedPolylineOrClosedPolygonMeshInM : PolylineFlags.Default) |
                    (closeN ? PolylineFlags.ClosedPolygonMeshInN : PolylineFlags.Default)
        };
        // DXF vertex index is m * N + n: consecutive vertices change N first.
        for (var m = 0; m < mCount; m++)
        for (var n = 0; n < nCount; n++)
            mesh.Vertices.Add(new PolygonMeshVertex(new XYZ(m * 10, n * 10, 0))
            {
                Flags = VertexFlags.PolygonMesh3D |
                        (splineFit ? VertexFlags.SplineVertexFromSplineFitting : VertexFlags.Default)
            });
        var path = Save(document => document.Entities.Add(mesh));

        try
        {
            // Set the N count omitted by the writer's incorrect group-72 mapping.
            SetRawEntityGroups(path, "POLYLINE", 71, "3", (72, nCount));
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            var geometry = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                item => item.RenderState.Role == GeometryRenderRole.SurfaceMeshFill);

            // An open 3-by-4 grid has 8 M edges and 9 N edges. Closing M adds
            // four seam edges; closing N adds three. Each cell has two triangles.
            Assert.Equal((uint)(2 * (17 + (closeM ? 4 : 0) + (closeN ? 3 : 0))), geometry.edgeIndexCount);
            Assert.Equal((uint)(6 * (closeM ? 3 : 2) * (closeN ? 4 : 3)), geometry.indexCount);
            var edges = new HashSet<(ushort, ushort)>();
            for (var index = 0; index < geometry.edgeIndexCount; index += 2)
            {
                var first = scene.Indices[(int)geometry.edgeFirstIndex + index];
                var second = scene.Indices[(int)geometry.edgeFirstIndex + index + 1];
                edges.Add(first < second ? (first, second) : (second, first));
            }
            for (var n = 0; n < nCount; n++)
                Assert.Equal(closeM, edges.Contains(((ushort)n, (ushort)(8 + n))));
            for (var m = 0; m < mCount; m++)
                Assert.Equal(closeN, edges.Contains(((ushort)(m * 4), (ushort)(m * 4 + 3))));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void BundledCxfLinetypeReplacesShxResourceAndPreservesShapeGeometry()
    {
        var resources = typeof(DXFLoader).Assembly.GetManifestResourceNames();
        Assert.Contains("CadViewer3D.Load.ltypeshp.cxf", resources);
        Assert.DoesNotContain("CadViewer3D.Load.ltypeshp.shx", resources);
        Assert.False(CxfLinetypeShapes.TryGet(0x42, out _));

        Assert.Equal(new[] { new Vec2(0, -1), new Vec2(0, 1) }, Points(130));
        Assert.Equal(new[] { new Vec2(0, 0), new Vec2(1, 1), new Vec2(2, 0) }, Points(131));
        Assert.Equal(new[] { new Vec2(2, 1), new Vec2(2, -1), new Vec2(0, -1), new Vec2(0, 1), new Vec2(2, 1) }, Points(132));

        var circle = Points(133);
        Assert.Equal(new Vec2(1, 1), circle[0]);
        Assert.Equal(circle[0], circle[^1]);
        Assert.InRange(circle.Min(point => point.X), -1e-5f, 1e-5f);
        Assert.InRange(circle.Max(point => point.X), 2 - 1e-5f, 2 + 1e-5f);
        Assert.All(circle, point => Assert.InRange((point - new Vec2(1, 0)).Length, 1 - 1e-5f, 1 + 1e-5f));

        var bat = Points(134);
        Assert.Equal(new Vec2(0, 0), bat[0]);
        Assert.Equal(new Vec2(-1, 2), bat[1]);
        Assert.Equal(new Vec2(3, 2), bat[^2]);
        Assert.Equal(new Vec2(2, 0), bat[^1]);
        Assert.InRange(bat.Max(point => point.Y), 4 - 1e-5f, 4 + 1e-5f);
        Assert.All(bat.Skip(1).SkipLast(1), point => Assert.InRange((point - new Vec2(1, 2)).Length, 2 - 1e-5f, 2 + 1e-5f));

        static IReadOnlyList<Vec2> Points(short shapeNumber)
        {
            Assert.True(CxfLinetypeShapes.TryGet(shapeNumber, out var strokes));
            return Assert.Single(strokes).Points;
        }
    }

    [Theory]
    [InlineData("ltypeshp.shx", "valid", true, false)]
    [InlineData("custom.shx", "valid", true, false)]
    [InlineData("ltypeshp.shx", "invalid", true, true)]
    [InlineData("custom.shx", "invalid", false, false)]
    [InlineData("ltypeshp.shx", "missing", true, true)]
    [InlineData("custom.shx", "missing", false, false)]
    public void ComplexLinetypeShapeResolverPrefersExternalShxAndLimitsCxfFallback(
        string styleFilename,
        string shapeSource,
        bool expectedFound,
        bool expectedFallback)
    {
        var resourceDirectory = Directory.CreateTempSubdirectory("cadviewer-shapes-");
        var filename = Path.Combine(resourceDirectory.FullName, styleFilename);
        try
        {
            if (shapeSource == "invalid")
                File.WriteAllText(filename, "Not a shape file");
            else if (shapeSource == "valid")
            {
                using var writer = new BinaryWriter(File.Create(filename), Encoding.ASCII);
                writer.Write(Encoding.ASCII.GetBytes("AutoCAD-86 shapes 1.1\r\n\x1A"));
                writer.Write((ushort)130);
                writer.Write((ushort)130);
                writer.Write((ushort)1);
                writer.Write((ushort)130);
                byte[] record = [(byte)'T', 0, 0x30, 0];
                writer.Write((ushort)record.Length);
                writer.Write(record);
            }

            var issues = new List<DxfLoadIssue>();
            using var fonts = new FontCatalog(resourceDirectory.FullName, FontOptions.Default, issues);
            var context = new LoadContext(
                resourceDirectory.FullName,
                issues,
                new HatchPatternCatalog(resourceDirectory.FullName, [], CancellationToken.None),
                fonts);
            var segment = new LineType.Segment
            {
                Flags = LineTypeShapeFlags.Shape,
                ShapeNumber = 130,
                Style = new TextStyle("TEST_TRACK_SHAPE") { Filename = styleFilename }
            };

            var found = ComplexLinetypeGeometry.TryGetShapeStrokes(
                segment,
                context,
                "TEST_TRACKS_CXF",
                out var strokes,
                out var usedFallback);

            Assert.Equal(expectedFound, found);
            Assert.Equal(expectedFallback, usedFallback);
            if (found)
                Assert.NotEmpty(strokes);
        }
        finally
        {
            resourceDirectory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("line", "130")]
    [InlineData("wide-by-layer", "130")]
    [InlineData("nested-by-block", "130")]
    [InlineData("line", "999")]
    public void ComplexLinetypeShapeSourcePreservesStationsAndReportsFallback(string entityPath, string shapeSource)
    {
        var resourceDirectory = Directory.CreateTempSubdirectory("cadviewer-shapes-");
        string? path = null;
        string? generatedPath = null;
        try
        {
            generatedPath = Save(document =>
            {
                var lineType = new DxfLineType("TEST_TRACKS_CXF", Array.Empty<DxfTestLineTypeSegment>());
                document.LineTypes.Add(lineType);
                lineType.AddSegment(new LineType.Segment { Length = 2 });
                lineType.AddSegment(new LineType.Segment
                {
                    Flags = LineTypeShapeFlags.Shape,
                    Length = 4,
                    ShapeNumber = short.Parse(shapeSource, System.Globalization.CultureInfo.InvariantCulture),
                    Offset = new XY(-1, 2),
                    Rotation = Math.PI / 2,
                    Scale = 2
                });
                lineType.AddSegment(new LineType.Segment { Length = -2 });

                if (entityPath == "wide-by-layer")
                {
                    var layer = new DxfLayer("TracksLayer") { LineType = lineType };
                    document.Layers.Add(layer);
                    var polyline = new LwPolyline { Layer = layer, LineType = document.LineTypes[LineType.ByLayerName] };
                    polyline.Vertices.Add(new LwPolyline.Vertex(new XY(0, 0)) { StartWidth = 2, EndWidth = 2 });
                    polyline.Vertices.Add(new LwPolyline.Vertex(new XY(16, 0)) { StartWidth = 2, EndWidth = 2 });
                    document.Entities.Add(polyline);
                }
                else if (entityPath == "nested-by-block")
                {
                    var byBlock = document.LineTypes[LineType.ByBlockName];
                    var inner = new DxfTestBlock("TrackInner");
                    inner.Entities.Add(new Line(XYZ.Zero, new XYZ(16, 0, 0)) { LineType = byBlock });
                    document.BlockRecords.Add(inner);
                    var outer = new DxfTestBlock("TrackOuter");
                    outer.Entities.Add(new DxfTestInsert(inner, XYZ.Zero) { LineType = byBlock });
                    document.BlockRecords.Add(outer);
                    document.Entities.Add(new DxfTestInsert(outer, XYZ.Zero) { LineType = lineType });
                }
                else
                {
                    document.Entities.Add(new Line(XYZ.Zero, new XYZ(16, 0, 0)) { LineType = lineType });
                }
            });
            path = Path.Combine(resourceDirectory.FullName, Path.GetFileName(generatedPath));
            File.Move(generatedPath, path);
            generatedPath = null;

            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var usedFallback = shapeSource == "130";
            var omitted = shapeSource == "999";
            var issueSummary = string.Join(" | ", outcome.Result.Issues.Select(issue => $"{issue.Kind}: {issue.Message}"));
            var expectedStatus = usedFallback || omitted ? DxfLoadStatus.PartialSuccess : DxfLoadStatus.Success;
            Assert.True(outcome.Result.Status == expectedStatus,
                $"Expected {expectedStatus}, got {outcome.Result.Status}. Issues: {issueSummary}");
            var fallbackIssue = outcome.Result.Issues.Any(issue =>
                issue.Kind == DxfLoadIssueKind.StyleDegraded && issue.Message.Contains("ltypeshp.cxf", StringComparison.Ordinal));
            Assert.True(fallbackIssue == usedFallback,
                $"Expected fallback issue {usedFallback}, got {fallbackIssue}. Issues: {issueSummary}");
            var missingResourceIssue = outcome.Result.Issues.Any(issue =>
                issue.Kind == DxfLoadIssueKind.MissingExternalResource && issue.Message.Contains("shape symbols were omitted", StringComparison.Ordinal));
            Assert.True(missingResourceIssue == omitted,
                $"Expected missing-resource issue {omitted}, got {missingResourceIssue}. Issues: {issueSummary}");

            var points = scene.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.primitiveType == GeometryPrimitive.Lines)
                .SelectMany(mesh => MeshPoints(scene, mesh)).ToArray();
            if (entityPath != "wide-by-layer")
                Assert.Equal(new[] { 0f, 2f, 8f, 10f }, points.Where(point => point.Y == 0).Select(point => point.X));

            var placed = points.Where(point => point.Y > 1.5f).ToArray();
            Vec3[] expected = omitted ? [] : usedFallback
                ? [new(7, 2, 0), new(3, 2, 0), new(15, 2, 0), new(11, 2, 0)]
                : [new(5, 2, 0), new(5, 8, 0), new(13, 2, 0), new(13, 8, 0)];
            Assert.Equal(expected.Length, placed.Length);
            for (var index = 0; index < expected.Length; index++)
                Assert.InRange((placed[index] - expected[index]).Length, 0, 1e-4f);
        }
        finally
        {
            if (path != null)
                File.Delete(path);
            if (generatedPath != null)
                File.Delete(generatedPath);
            resourceDirectory.Delete();
        }
    }

    [Fact]
    public void ComplexLinetypeShapeResolverFollowsDrawingSearchPathsAppFontsThenCxfFallback()
    {
        var root = Directory.CreateTempSubdirectory("cadviewer-ltype-priority-");
        try
        {
            var drawingDir = Directory.CreateDirectory(Path.Combine(root.FullName, "drawing")).FullName;
            var relativeSearchDir = Directory.CreateDirectory(Path.Combine(drawingDir, "rel-fonts")).FullName;
            var absoluteSearchDir = Directory.CreateDirectory(Path.Combine(root.FullName, "abs-fonts")).FullName;
            var appFontsDir = Directory.CreateDirectory(Path.Combine(root.FullName, "app-fonts")).FullName;

            LoadContext CreateContext(FontOptions options)
            {
                var issues = new List<DxfLoadIssue>();
                var fonts = new FontCatalog(drawingDir, options, issues);
                return new LoadContext(
                    drawingDir,
                    issues,
                    new HatchPatternCatalog(drawingDir, [], CancellationToken.None),
                    fonts);
            }

            static LineType.Segment CreateSegment(string styleFilename) => new()
            {
                Flags = LineTypeShapeFlags.Shape,
                ShapeNumber = 130,
                Style = new TextStyle("TEST_TRACK_SHAPE") { Filename = styleFilename }
            };

            static Vec2 ResolveEndpoint(
                LineType.Segment segment,
                LoadContext context,
                string appDir,
                out bool usedFallback)
            {
                Assert.True(ComplexLinetypeGeometry.TryGetShapeStrokes(
                    segment, context, "TEST_TRACKS_CXF", appDir, out var strokes, out usedFallback));
                return Assert.Single(strokes).Points[^1];
            }

            var options = new FontOptions(searchPaths: ["rel-fonts", absoluteSearchDir]);
            var ltypeSegment = CreateSegment("ltypeshp.shx");

            // 1. Only app-fonts has ltypeshp.shx -> loads from app-fonts (no CXF fallback).
            WriteMinimalShxShapeFile(Path.Combine(appFontsDir, "ltypeshp.shx"), 130, 0x10);
            using (var fonts = CreateContext(options).Fonts)
            {
                var ctx = new LoadContext(drawingDir, [], new HatchPatternCatalog(drawingDir, [], CancellationToken.None), fonts);
                Assert.Equal(new Vec2(1, 0), ResolveEndpoint(ltypeSegment, ctx, appFontsDir, out var usedFallback));
                Assert.False(usedFallback);
            }

            // 2. Absolute SearchPaths entry beats app-fonts.
            WriteMinimalShxShapeFile(Path.Combine(absoluteSearchDir, "ltypeshp.shx"), 130, 0x20);
            using (var fonts = CreateContext(options).Fonts)
            {
                var ctx = new LoadContext(drawingDir, [], new HatchPatternCatalog(drawingDir, [], CancellationToken.None), fonts);
                Assert.Equal(new Vec2(2, 0), ResolveEndpoint(ltypeSegment, ctx, appFontsDir, out var usedFallback));
                Assert.False(usedFallback);
            }

            // 3. Earlier relative SearchPaths entry beats later absolute SearchPaths entry.
            WriteMinimalShxShapeFile(Path.Combine(relativeSearchDir, "ltypeshp.shx"), 130, 0x30);
            using (var fonts = CreateContext(options).Fonts)
            {
                var ctx = new LoadContext(drawingDir, [], new HatchPatternCatalog(drawingDir, [], CancellationToken.None), fonts);
                Assert.Equal(new Vec2(3, 0), ResolveEndpoint(ltypeSegment, ctx, appFontsDir, out var usedFallback));
                Assert.False(usedFallback);
            }

            // 4. Drawing directory beats SearchPaths and app-fonts.
            WriteMinimalShxShapeFile(Path.Combine(drawingDir, "ltypeshp.shx"), 130, 0x40);
            using (var fonts = CreateContext(options).Fonts)
            {
                var ctx = new LoadContext(drawingDir, [], new HatchPatternCatalog(drawingDir, [], CancellationToken.None), fonts);
                Assert.Equal(new Vec2(4, 0), ResolveEndpoint(ltypeSegment, ctx, appFontsDir, out var usedFallback));
                Assert.False(usedFallback);
            }

            // 5. Corrupt file in drawing directory falls through to next valid SearchPaths candidate.
            File.WriteAllText(Path.Combine(drawingDir, "ltypeshp.shx"), "Not a shape file");
            using (var fonts = CreateContext(options).Fonts)
            {
                var ctx = new LoadContext(drawingDir, [], new HatchPatternCatalog(drawingDir, [], CancellationToken.None), fonts);
                Assert.Equal(new Vec2(3, 0), ResolveEndpoint(ltypeSegment, ctx, appFontsDir, out var usedFallback));
                Assert.False(usedFallback);
            }

            // 6. Missing rooted author path falls back to filename lookup in SearchPaths.
            File.Delete(Path.Combine(drawingDir, "ltypeshp.shx"));
            File.Delete(Path.Combine(relativeSearchDir, "ltypeshp.shx"));
            var rootedSegment = CreateSegment(@"Z:\missing-author-dir\ltypeshp.shx");
            using (var fonts = CreateContext(options).Fonts)
            {
                var ctx = new LoadContext(drawingDir, [], new HatchPatternCatalog(drawingDir, [], CancellationToken.None), fonts);
                Assert.Equal(new Vec2(2, 0), ResolveEndpoint(rootedSegment, ctx, appFontsDir, out var usedFallback));
                Assert.False(usedFallback);
            }

            // 7. Non-ltypeshp custom.shx resolves from SearchPaths and returns false when missing everywhere.
            WriteMinimalShxShapeFile(Path.Combine(absoluteSearchDir, "custom.shx"), 130, 0x50);
            using (var fonts = CreateContext(options).Fonts)
            {
                var ctx = new LoadContext(drawingDir, [], new HatchPatternCatalog(drawingDir, [], CancellationToken.None), fonts);
                Assert.Equal(new Vec2(5, 0), ResolveEndpoint(CreateSegment("custom.shx"), ctx, appFontsDir, out var usedFallback));
                Assert.False(usedFallback);
                Assert.False(ComplexLinetypeGeometry.TryGetShapeStrokes(
                    CreateSegment("nonexistent.shx"), ctx, "CUSTOM_LTYPE", appFontsDir, out _, out usedFallback));
                Assert.False(usedFallback);
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("line")]
    [InlineData("wide-by-layer")]
    [InlineData("nested-by-block")]
    public void ComplexLinetypeUsesCustomShxFromSearchPathsAcrossEntityBranches(string entityPath)
    {
        var root = Directory.CreateTempSubdirectory("cadviewer-ltype-searchpaths-");
        string? generatedPath = null;
        try
        {
            var drawingDir = Directory.CreateDirectory(Path.Combine(root.FullName, "drawing")).FullName;
            var customFontsDir = Directory.CreateDirectory(Path.Combine(root.FullName, "custom-fonts")).FullName;
            WriteMinimalShxShapeFile(Path.Combine(customFontsDir, "ltypeshp.shx"), 130, 0x30);

            generatedPath = Save(document =>
            {
                var lineType = new DxfLineType("TEST_TRACKS_CUSTOM", Array.Empty<DxfTestLineTypeSegment>());
                document.LineTypes.Add(lineType);
                lineType.AddSegment(new LineType.Segment { Length = 2 });
                lineType.AddSegment(new LineType.Segment
                {
                    Flags = LineTypeShapeFlags.Shape,
                    Length = 4,
                    ShapeNumber = 130,
                    Offset = new XY(-1, 2),
                    Rotation = Math.PI / 2,
                    Scale = 2,
                    Style = new TextStyle("LTYPESHP_STYLE") { Filename = "ltypeshp.shx" }
                });
                lineType.AddSegment(new LineType.Segment { Length = -2 });

                if (entityPath == "wide-by-layer")
                {
                    var layer = new DxfLayer("TracksLayer") { LineType = lineType };
                    document.Layers.Add(layer);
                    var polyline = new LwPolyline { Layer = layer, LineType = document.LineTypes[LineType.ByLayerName] };
                    polyline.Vertices.Add(new LwPolyline.Vertex(new XY(0, 0)) { StartWidth = 2, EndWidth = 2 });
                    polyline.Vertices.Add(new LwPolyline.Vertex(new XY(16, 0)) { StartWidth = 2, EndWidth = 2 });
                    document.Entities.Add(polyline);
                }
                else if (entityPath == "nested-by-block")
                {
                    var byBlock = document.LineTypes[LineType.ByBlockName];
                    var inner = new DxfTestBlock("TrackInner");
                    inner.Entities.Add(new Line(XYZ.Zero, new XYZ(16, 0, 0)) { LineType = byBlock });
                    document.BlockRecords.Add(inner);
                    var outer = new DxfTestBlock("TrackOuter");
                    outer.Entities.Add(new DxfTestInsert(inner, XYZ.Zero) { LineType = byBlock });
                    document.BlockRecords.Add(outer);
                    document.Entities.Add(new DxfTestInsert(outer, XYZ.Zero) { LineType = lineType });
                }
                else
                {
                    document.Entities.Add(new Line(XYZ.Zero, new XYZ(16, 0, 0)) { LineType = lineType });
                }
            });

            var drawingPath = Path.Combine(drawingDir, Path.GetFileName(generatedPath));
            File.Move(generatedPath, drawingPath);
            generatedPath = null;

            // With FontOptions.SearchPaths, custom ltypeshp.shx wins over bundled ltypeshp.cxf.
            var customOutcome = DXFLoader.Load(
                drawingPath,
                fontOptions: new FontOptions(searchPaths: [customFontsDir]));
            using (var scene = Assert.IsType<SceneGraph>(customOutcome.Scene))
            {
                var issueSummary = string.Join(" | ", customOutcome.Result.Issues.Select(issue => $"{issue.Kind} {issue.EntityType}#{issue.EntityHandle}: {issue.Message}"));
                Assert.True(customOutcome.Result.Status == DxfLoadStatus.Success,
                    $"Expected Success, got {customOutcome.Result.Status}. Issues: {issueSummary}");
                Assert.Empty(customOutcome.Result.Issues);

                var points = scene.Layers.SelectMany(layer => layer.Drawables)
                    .Where(mesh => mesh.primitiveType == GeometryPrimitive.Lines)
                    .SelectMany(mesh => MeshPoints(scene, mesh)).ToArray();
                var placed = points.Where(point => point.Y > 1.5f).ToArray();
                Vec3[] expectedCustom = [new(5, 2, 0), new(5, 8, 0), new(13, 2, 0), new(13, 8, 0)];
                Assert.Equal(expectedCustom.Length, placed.Length);
                for (var index = 0; index < expectedCustom.Length; index++)
                    Assert.InRange((placed[index] - expectedCustom[index]).Length, 0, 1e-4f);
            }

            // Without SearchPaths, bundled ltypeshp.cxf fallback is used and reported.
            var fallbackOutcome = DXFLoader.Load(drawingPath);
            using (var scene = Assert.IsType<SceneGraph>(fallbackOutcome.Scene))
            {
                Assert.Equal(DxfLoadStatus.PartialSuccess, fallbackOutcome.Result.Status);
                Assert.Contains(fallbackOutcome.Result.Issues, issue =>
                    issue.Kind == DxfLoadIssueKind.StyleDegraded &&
                    issue.Message.Contains("ltypeshp.cxf", StringComparison.Ordinal));

                var points = scene.Layers.SelectMany(layer => layer.Drawables)
                    .Where(mesh => mesh.primitiveType == GeometryPrimitive.Lines)
                    .SelectMany(mesh => MeshPoints(scene, mesh)).ToArray();
                var placed = points.Where(point => point.Y > 1.5f).ToArray();
                Vec3[] expectedCxf = [new(7, 2, 0), new(3, 2, 0), new(15, 2, 0), new(11, 2, 0)];
                Assert.Equal(expectedCxf.Length, placed.Length);
                for (var index = 0; index < expectedCxf.Length; index++)
                    Assert.InRange((placed[index] - expectedCxf[index]).Length, 0, 1e-4f);
            }
        }
        finally
        {
            if (generatedPath != null)
                File.Delete(generatedPath);
            root.Delete(recursive: true);
        }
    }

    private static void WriteMinimalShxShapeFile(string path, ushort shapeNumber, byte vectorCode)
    {
        using var writer = new BinaryWriter(File.Create(path), Encoding.ASCII);
        writer.Write(Encoding.ASCII.GetBytes("AutoCAD-86 shapes 1.1\r\n\x1A"));
        writer.Write(shapeNumber);
        writer.Write(shapeNumber);
        writer.Write((ushort)1);
        writer.Write(shapeNumber);
        byte[] record = [(byte)'T', 0, vectorCode, 0];
        writer.Write((ushort)record.Length);
        writer.Write(record);
    }

    [Fact]
    public void SplineFitPolygonMeshUsesFitVerticesAndSurfaceDensities()
    {
        var mesh = new ACadSharp.Entities.PolygonMesh
        {
            MVertexCount = 2,
            NVertexCount = 2,
            MSmoothSurfaceDensity = 3,
            NSmoothSurfaceDensity = 2,
            Flags = PolylineFlags.SplineFit,
            SmoothSurface = SmoothSurfaceType.Cubic
        };
        mesh.Vertices.AddRange(
        [
            new PolygonMeshVertex(new XYZ(0, 0, 0)) { Flags = VertexFlags.SplineVertexFromSplineFitting },
            new PolygonMeshVertex(new XYZ(0, 10, 0)) { Flags = VertexFlags.SplineVertexFromSplineFitting },
            new PolygonMeshVertex(new XYZ(5, 0, 2)) { Flags = VertexFlags.SplineVertexFromSplineFitting },
            new PolygonMeshVertex(new XYZ(5, 10, -2)) { Flags = VertexFlags.SplineVertexFromSplineFitting },
            new PolygonMeshVertex(new XYZ(10, 0, 0)) { Flags = VertexFlags.SplineVertexFromSplineFitting },
            new PolygonMeshVertex(new XYZ(10, 10, 0)) { Flags = VertexFlags.SplineVertexFromSplineFitting },
            new PolygonMeshVertex(new XYZ(-10, -10, 0)) { Flags = VertexFlags.SplineFrameControlPoint },
            new PolygonMeshVertex(new XYZ(-10, 20, 0)) { Flags = VertexFlags.SplineFrameControlPoint },
            new PolygonMeshVertex(new XYZ(20, -10, 0)) { Flags = VertexFlags.SplineFrameControlPoint },
            new PolygonMeshVertex(new XYZ(20, 20, 0)) { Flags = VertexFlags.SplineFrameControlPoint }
        ]);
        var path = Save(document => document.Entities.Add(mesh));

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var geometry = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                item => item.RenderState.Role == GeometryRenderRole.SurfaceMeshFill);
            var points = MeshPoints(scene, geometry);

            Assert.Equal(6, points.Length);
            Assert.Equal(12u, geometry.indexCount);
            Assert.Equal(14u, geometry.edgeIndexCount);
            Assert.True(scene.Indices.Skip((int)geometry.firstIndex).Take(6)
                .SequenceEqual(new ushort[] { 0, 2, 3, 0, 3, 1 }));
            Assert.DoesNotContain(points, point => Nearly(point, -10, -10, 0));
            Assert.DoesNotContain(points, point => Nearly(point, 20, 20, 0));
            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SplineKeepsItsThreeDimensionalControlGeometry()
    {
        var spline = new Spline(new[]
        {
            new XYZ(0, 0, 0),
            new XYZ(10, 0, 10),
            new XYZ(20, 10, 20)
        });
        var path = Save(document => document.Entities.Add(spline));

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.True(outcome.Scene!.AABB.Max.Z > 0);
            Assert.Contains(outcome.Scene.Vertices, vertex => vertex.Position.Z > 0);
            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SplineFallsBackToControlPointsWhenEvaluationIsInvalid()
    {
        var controlPoints = new[]
        {
            new XYZ(0, 0, 0),
            new XYZ(2, 3, 0),
            new XYZ(4, 0, 0)
        };
        var path = Save(document =>
        {
            var spline = new Spline(controlPoints) { Degree = 10 };
            document.Entities.Add(spline);
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            var entity = Assert.Single(outcome.Scene!.Entities, item => item.EntityType == "Spline");
            var positions = outcome.Scene.Layers
                .SelectMany(layer => layer.Drawables)
                .SelectMany(mesh => mesh.EntityRanges
                    .Where(range => ReferenceEquals(range.Entity, entity))
                    .SelectMany(range => outcome.Scene.Vertices
                        .Skip(mesh.vertexOffset + (int)range.FirstVertex)
                        .Take((int)range.VertexCount)
                        .Select(vertex => vertex.Position)))
                .ToArray();

            Assert.Contains(positions, point =>
                Math.Abs(point.X - 2f) < 1e-4f && Math.Abs(point.Y - 3f) < 1e-4f);
            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ClosedSplineClosesItsRenderedPath()
    {
        var path = Save(document =>
        {
            var spline = new Spline([
                new XYZ(0, 0, 0),
                new XYZ(2, 3, 0),
                new XYZ(4, 0, 0),
                new XYZ(2, -2, 0)])
            {
                Degree = 3,
                IsClosed = true
            };
            document.Entities.Add(spline);
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            var entity = Assert.Single(outcome.Scene!.Entities, item => item.EntityType == "Spline");
            var mesh = Assert.Single(
                outcome.Scene.Layers.SelectMany(layer => layer.Drawables),
                candidate => candidate.EntityRanges.Any(range => ReferenceEquals(range.Entity, entity)));
            var range = Assert.Single(mesh.EntityRanges, candidate => ReferenceEquals(candidate.Entity, entity));
            var first = outcome.Scene.Vertices[mesh.vertexOffset + (int)range.FirstVertex].Position;
            var last = outcome.Scene.Vertices[mesh.vertexOffset + (int)range.FirstVertex + (int)range.VertexCount - 1].Position;

            Assert.True(range.VertexCount > 2);
            Assert.InRange((last - first).Length, 0, 1e-4f);
            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void WipeoutTriangulatesClockwiseBoundaryAndDrawsStandardFrameByDefault()
    {
        var boundary = new ClippingBoundary(new[]
        {
            new XY(10, 10),
            new XY(10, 0),
            new XY(0, 0),
            new XY(0, 10)
        });
        var wipeout = new Wipeout(boundary)
        {
            UVector = new XYZ(1, 0, 0),
            VVector = new XYZ(0, 0, 1),
            InsertPoint = new XYZ(0, 0, 2)
        };
        var path = Save(document => document.Entities.Add(wipeout));

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            var triangles = Assert.Single(outcome.Scene!.Layers.SelectMany(layer => layer.Drawables), mesh => mesh.primitiveType == GeometryPrimitive.Triangles);
            var area = 0.0;
            for (var index = triangles.vertexOffset; index < triangles.vertexOffset + triangles.vertexCount; index += 3)
            {
                var a = outcome.Scene.Vertices[index].Position;
                var b = outcome.Scene.Vertices[index + 1].Position;
                var c = outcome.Scene.Vertices[index + 2].Position;
                area += Vec3.Cross(b - a, c - a).Length / 2.0;
            }
            Assert.Equal(100, area);
            Assert.True(outcome.Scene.AABB.Size().Z > 0);

            var frame = Assert.Single(
                outcome.Scene.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.primitiveType == GeometryPrimitive.Lines);
            Assert.Equal(GeometryRenderRole.Standard, frame.RenderState.Role);
            Assert.False(frame.RenderState.IsWipeout);
            Assert.True(frame.vertexCount >= 8 && frame.vertexCount % 2 == 0,
                $"Expected closed wipeout frame segment pairs, found {frame.vertexCount} vertices.");
            Assert.DoesNotContain(outcome.Result.Issues, issue =>
                issue.Message.Contains("WIPEOUT", StringComparison.Ordinal));
            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void WipeoutClipBoundaryUsesTopLeftPixelCoordinates()
    {
        var wipeout = new Wipeout(new ClippingBoundary(new[]
        {
            new XY(-0.5, -0.5),
            new XY(1.5, -0.5),
            new XY(1.5, 2.5),
            new XY(-0.5, 2.5)
        }))
        {
            ClippingState = true,
            InsertPoint = new XYZ(100, 200, 0),
            UVector = new XYZ(10, 0, 0),
            VVector = new XYZ(0, 20, 0),
            Size = new XY(2, 3)
        };
        var path = Save(document => document.Entities.Add(wipeout));

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            var mesh = Assert.Single(outcome.Scene!.Layers.SelectMany(layer => layer.Drawables),
                candidate => candidate.RenderState.IsWipeout);
            var positions = Enumerable.Range(mesh.vertexOffset, checked((int)mesh.vertexCount))
                .Select(index => outcome.Scene.Vertices[index].Position)
                .ToArray();

            Assert.Equal(100f, positions.Min(point => point.X));
            Assert.Equal(120f, positions.Max(point => point.X));
            Assert.Equal(200f, positions.Min(point => point.Y));
            Assert.Equal(260f, positions.Max(point => point.Y));
            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void WipeoutUsesViewportBackgroundColorForTheMaskFill()
    {
        var boundary = new ClippingBoundary(new[]
        {
            new XY(0, 0),
            new XY(10, 0),
            new XY(10, 10),
            new XY(0, 10)
        });
        var wipeout = new Wipeout(boundary)
        {
            Color = new AciColor(1),
            UVector = new XYZ(1, 0, 0),
            VVector = new XYZ(0, 1, 0),
            InsertPoint = new XYZ(0, 0, 0)
        };
        var path = Save(document => document.Entities.Add(wipeout));

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            var scene = outcome.Scene!;
            var mesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                candidate => candidate.RenderState.IsWipeout);

            Assert.Equal(CadViewer3D.Render.ViewportBackground.DefaultPackedColor,
                scene.InstanceAttributes[(int)mesh.firstInstance].Color);

            var runtimeColor = CadViewer3D.Render.ViewportBackground.PackColor(
                System.Windows.Media.Color.FromRgb(18, 52, 86));
            var changedInstances = CadViewer3D.Render.Passes.WipeoutPass.UpdateWipeoutInstanceColors(scene, runtimeColor);
            Assert.Single(changedInstances);
            Assert.Equal(runtimeColor, scene.InstanceAttributes[(int)mesh.firstInstance].Color);
            Assert.Empty(CadViewer3D.Render.Passes.WipeoutPass.UpdateWipeoutInstanceColors(scene, runtimeColor));

            Assert.Empty(outcome.Result.Issues);
            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void WipeoutHidesFrameWhenWipeoutVariablesDisableDisplay()
    {
        var wipeout = new Wipeout(new ClippingBoundary(new[]
        {
            new XY(0, 0),
            new XY(10, 0),
            new XY(10, 10),
            new XY(0, 10)
        }))
        {
            UVector = new XYZ(1, 0, 0),
            VVector = new XYZ(0, 1, 0),
            InsertPoint = new XYZ(0, 0, 0)
        };
        var path = Save(document =>
        {
            document.RootDictionary.Add("ACAD_WIPEOUT_VARS", new WipeoutVariables { DisplayImageFrame = false });
            document.Entities.Add(wipeout);
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Contains(outcome.Scene!.Layers.SelectMany(layer => layer.Drawables), mesh => mesh.RenderState.IsWipeout);
            Assert.DoesNotContain(
                outcome.Scene.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.primitiveType is GeometryPrimitive.Lines or GeometryPrimitive.LineStrip);
            Assert.Empty(outcome.Result.Issues);
            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RasterImageHidesFrameWhenRasterVariablesDisableDisplay()
    {
        var definition = new ImageDefinition
        {
            Name = "missing",
            FileName = "missing_image_frame_test.png",
            Size = new XY(100, 50)
        };
        var image = new RasterImage(definition)
        {
            InsertPoint = new XYZ(10, 20, 0),
            UVector = new XYZ(1, 0, 0),
            VVector = new XYZ(0, 1, 0),
            Size = new XY(100, 50),
            ClippingState = false,
            ClipBoundaryVertices = [new XY(-0.5, -0.5), new XY(99.5, 49.5)]
        };

        var path = Save(document =>
        {
            document.RootDictionary.Add("ACAD_IMAGE_VARS", new RasterVariables { IsDisplayFrameShown = false });
            document.Entities.Add(image);
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Contains(
                outcome.Scene!.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.primitiveType == GeometryPrimitive.Triangles);
            Assert.DoesNotContain(
                outcome.Scene.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.primitiveType is GeometryPrimitive.Lines or GeometryPrimitive.LineStrip);
            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RasterImageClipsBoundaryToImageExtentsAndHandlesInvertedOverlap()
    {
        var definition = new ImageDefinition
        {
            Name = "clip_test",
            FileName = "missing_clip_overlap.png",
            Size = new XY(100, 100)
        };
        // Normal rectangular clip extending beyond right and top edges of the 100x100 image.
        var normalOversized = new RasterImage(definition)
        {
            InsertPoint = new XYZ(0, 0, 0),
            UVector = new XYZ(1, 0, 0),
            VVector = new XYZ(0, 1, 0),
            Size = new XY(100, 100),
            ClippingState = true,
            ClipMode = ClipMode.Outside,
            ClipBoundaryVertices = [new XY(49.5, -50.5), new XY(149.5, 49.5)]
        };
        // Inverted rectangular clip overlapping the left edge of a second 100x100 image.
        var invertedOverlap = new RasterImage(definition)
        {
            InsertPoint = new XYZ(200, 0, 0),
            UVector = new XYZ(1, 0, 0),
            VVector = new XYZ(0, 1, 0),
            Size = new XY(100, 100),
            ClippingState = true,
            ClipMode = ClipMode.Inside,
            ClipBoundaryVertices = [new XY(-20.5, 19.5), new XY(39.5, 79.5)]
        };

        var path = Save(document =>
        {
            document.RootDictionary.Add("ACAD_IMAGE_VARS", new RasterVariables { IsDisplayFrameShown = false });
            document.Entities.Add(normalOversized);
            document.Entities.Add(invertedOverlap);
        });

        try
        {
            var reloaded = DxfReader.Read(path)!;
            var reloadedImages = reloaded.Entities.OfType<RasterImage>().ToArray();
            Assert.Equal(2, reloadedImages.Length);
            Assert.Equal(ClipMode.Outside, reloadedImages[0].ClipMode);
            Assert.Equal(ClipMode.Inside, reloadedImages[1].ClipMode);

            var outcome = DXFLoader.Load(path);
            Assert.NotNull(outcome.Scene);
            var scene = outcome.Scene!;

            var triangles = scene.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.primitiveType == GeometryPrimitive.Triangles)
                .SelectMany(mesh => Enumerable.Range(0, (int)mesh.vertexCount / 3)
                    .Select(tri => (
                        A: scene.Vertices[mesh.vertexOffset + tri * 3].Position,
                        B: scene.Vertices[mesh.vertexOffset + tri * 3 + 1].Position,
                        C: scene.Vertices[mesh.vertexOffset + tri * 3 + 2].Position)))
                .ToArray();

            var firstImageTris = triangles.Where(tri => tri.A.X < 150f).ToArray();
            Assert.NotEmpty(firstImageTris);
            var firstPositions = firstImageTris.SelectMany(tri => new[] { tri.A, tri.B, tri.C }).ToArray();
            // Clipped to intersection of [50, 150]x[50, 150] with image [0, 100]x[0, 100] -> [50, 100]x[50, 100].
            Assert.InRange(firstPositions.Min(point => point.X), 49.9f, 50.1f);
            Assert.InRange(firstPositions.Max(point => point.X), 99.9f, 100.1f);
            Assert.InRange(firstPositions.Min(point => point.Y), 49.9f, 50.1f);
            Assert.InRange(firstPositions.Max(point => point.Y), 99.9f, 100.1f);

            var secondImageTris = triangles.Where(tri => tri.A.X >= 150f).ToArray();
            Assert.NotEmpty(secondImageTris);
            var secondPositions = secondImageTris.SelectMany(tri => new[] { tri.A, tri.B, tri.C }).ToArray();
            // Never leaks outside [200, 300]x[0, 100], and excludes the overlap hole [200, 240]x[20, 80].
            Assert.InRange(secondPositions.Min(point => point.X), 199.9f, 200.1f);
            Assert.InRange(secondPositions.Max(point => point.X), 299.9f, 300.1f);
            Assert.InRange(secondPositions.Min(point => point.Y), -0.1f, 0.1f);
            Assert.InRange(secondPositions.Max(point => point.Y), 99.9f, 100.1f);
            Assert.DoesNotContain(secondImageTris, tri => PointInTriangle(new Vec2(220f, 50f), tri.A, tri.B, tri.C));
            Assert.Contains(secondImageTris, tri => PointInTriangle(new Vec2(270f, 50f), tri.A, tri.B, tri.C));
            Assert.Contains(secondImageTris, tri => PointInTriangle(new Vec2(220f, 10f), tri.A, tri.B, tri.C));
            Assert.Contains(secondImageTris, tri => PointInTriangle(new Vec2(220f, 90f), tri.A, tri.B, tri.C));

            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void PdfUnderlayRendersFullPageAndAppliesInsertionScaleAndRotation()
    {
        var pdfPath = WriteMinimalPdfFixture();
        var path = Save(document =>
        {
            var definition = new PdfUnderlayDefinition
            {
                Name = "UnderlayPage",
                File = Path.GetFileName(pdfPath),
                Page = "1"
            };
            document.PdfDefinitions.Add(definition);
            document.Entities.Add(new PdfUnderlay(definition)
            {
                Flags = UnderlayDisplayFlags.ShowUnderlay,
                InsertPoint = new XYZ(10, 20, 0),
                Rotation = Math.PI / 2,
                XScale = 2,
                YScale = 3
            });
        });

        DxfLoadOutcome? outcome = null;
        try
        {
            outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Empty(outcome.Result.Issues);
            var texture = Assert.Single(scene.ImageTextures);
            Assert.True(texture.Width > texture.Height);
            Assert.Contains(Enumerable.Range(0, texture.Width * texture.Height), index =>
            {
                var pixelOffset = index * 4;
                return texture.Pixels[pixelOffset] > 240 &&
                       texture.Pixels[pixelOffset + 1] < 16 &&
                       texture.Pixels[pixelOffset + 2] < 16;
            });

            var mesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                candidate => candidate.primitiveType == GeometryPrimitive.Triangles &&
                candidate.RenderState.Role == GeometryRenderRole.PdfUnderlay);
            Assert.Equal((uint)6, mesh.vertexCount);
            var positions = scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount)
                .Select(vertex => vertex.Position)
                .ToArray();
            Assert.InRange(positions.Min(point => point.X), 7.8167f, 8.0167f);
            Assert.InRange(positions.Max(point => point.X), 9.9f, 10.1f);
            Assert.InRange(positions.Min(point => point.Y), 19.9f, 20.1f);
            Assert.InRange(positions.Max(point => point.Y), 22.6777f, 22.8777f);
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
            File.Delete(pdfPath);
        }
    }

    [Fact]
    public void PdfUnderlayAppliesMonochromeContrastAndFadeParameters()
    {
        var pdfPath = WriteMinimalPdfFixture();
        var paths = new List<string>();
        try
        {
            // Exercises the DXF flag/parameter mapping; exact transfer curves and
            // dark-background monochrome behavior are not calibrated against AutoCAD.
            (bool HasChromaticPixels, int MaximumChannelSpread, int MinimumNonRedChannel) Analyze(
                UnderlayDisplayFlags flags,
                byte contrast,
                byte fade)
            {
                var path = Save(document =>
                {
                    var definition = new PdfUnderlayDefinition
                    {
                        Name = "UnderlayPage",
                        File = Path.GetFileName(pdfPath),
                        Page = "1"
                    };
                    document.PdfDefinitions.Add(definition);
                    document.Entities.Add(new PdfUnderlay(definition)
                    {
                        Flags = flags,
                        Contrast = contrast,
                        Fade = fade
                    });
                });
                paths.Add(path);

                var outcome = DXFLoader.Load(path);
                try
                {
                    var scene = Assert.IsType<SceneGraph>(outcome.Scene);
                    Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
                    Assert.Empty(outcome.Result.Issues);
                    var mesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                        candidate => candidate.primitiveType == GeometryPrimitive.Triangles &&
                candidate.RenderState.Role == GeometryRenderRole.PdfUnderlay);
                    var texture = scene.ImageTextures[mesh.RenderState.TextureIndex];
                    var hasChromaticPixels = false;
                    var maximumChannelSpread = 0;
                    var minimumNonRedChannel = 255;
                    for (var offset = 0; offset < texture.Pixels.Length; offset += 4)
                    {
                        var red = texture.Pixels[offset];
                        var green = texture.Pixels[offset + 1];
                        var blue = texture.Pixels[offset + 2];
                        var maximum = Math.Max(red, Math.Max(green, blue));
                        var minimum = Math.Min(red, Math.Min(green, blue));
                        maximumChannelSpread = Math.Max(maximumChannelSpread, maximum - minimum);
                        if (red > green + 20 && red > blue + 20)
                        {
                            hasChromaticPixels = true;
                            minimumNonRedChannel = Math.Min(minimumNonRedChannel, Math.Min(green, blue));
                        }
                    }

                    return (hasChromaticPixels, maximumChannelSpread, minimumNonRedChannel);
                }
                finally
                {
                    outcome.Scene?.Dispose();
                }
            }

            var baseline = Analyze(UnderlayDisplayFlags.ShowUnderlay, 100, 0);
            Assert.True(baseline.HasChromaticPixels);
            Assert.True(baseline.MaximumChannelSpread > 200);

            var monochrome = Analyze(UnderlayDisplayFlags.ShowUnderlay | UnderlayDisplayFlags.Monochrome, 100, 0);
            Assert.True(monochrome.MaximumChannelSpread <= 2);

            var lowContrast = Analyze(UnderlayDisplayFlags.ShowUnderlay, 20, 0);
            Assert.True(lowContrast.HasChromaticPixels);
            Assert.True(lowContrast.MaximumChannelSpread < baseline.MaximumChannelSpread);

            var faded = Analyze(UnderlayDisplayFlags.ShowUnderlay, 100, 80);
            Assert.True(faded.HasChromaticPixels);
            Assert.True(faded.MinimumNonRedChannel > baseline.MinimumNonRedChannel + 100);
        }
        finally
        {
            foreach (var path in paths)
                File.Delete(path);
            File.Delete(pdfPath);
        }
    }

    [Fact]
    public void PdfUnderlayClipsToRectangleWhenClippingIsEnabled()
    {
        var pdfPath = WriteMinimalPdfFixture();
        var path = Save(document =>
        {
            var definition = new PdfUnderlayDefinition
            {
                Name = "UnderlayPage",
                File = Path.GetFileName(pdfPath),
                Page = "1"
            };
            document.PdfDefinitions.Add(definition);
            document.Entities.Add(new PdfUnderlay(definition)
            {
                Flags = UnderlayDisplayFlags.ShowUnderlay | UnderlayDisplayFlags.ClippingOn,
                InsertPoint = new XYZ(10, 20, 0),
                XScale = 2,
                YScale = 3,
                ClipBoundaryVertices =
                [
                    new XY(10 / PdfPagePointsPerUnit, 5 / PdfPagePointsPerUnit),
                    new XY(50 / PdfPagePointsPerUnit, 25 / PdfPagePointsPerUnit)
                ]
            });
        });

        DxfLoadOutcome? outcome = null;
        try
        {
            var reloadedDocument = DxfReader.Read(path);
            var reloadedUnderlay = Assert.Single(reloadedDocument!.Entities.OfType<PdfUnderlay>());
            Assert.Equal(UnderlayDisplayFlags.ShowUnderlay | UnderlayDisplayFlags.ClippingOn, reloadedUnderlay.Flags);
            Assert.Equal(2, reloadedUnderlay.ClipBoundaryVertices.Count);

            outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var triangleMesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                candidate => candidate.primitiveType == GeometryPrimitive.Triangles &&
                candidate.RenderState.Role == GeometryRenderRole.PdfUnderlay);
            var positions = scene.Vertices.Skip(triangleMesh.vertexOffset).Take((int)triangleMesh.vertexCount)
                .Select(vertex => vertex.Position)
                .ToArray();
            Assert.InRange(positions.Min(point => point.X), 10.1778f, 10.3778f);
            Assert.InRange(positions.Max(point => point.X), 11.2889f, 11.4889f);
            Assert.InRange(positions.Min(point => point.Y), 20.1083f, 20.3083f);
            Assert.InRange(positions.Max(point => point.Y), 20.9417f, 21.1417f);
            Assert.Empty(outcome.Result.Issues);
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
            File.Delete(pdfPath);
        }
    }

    [Fact]
    public void PdfUnderlayClipsToPolygonWhenClippingIsEnabled()
    {
        var pdfPath = WriteMinimalPdfFixture();
        var path = Save(document =>
        {
            var definition = new PdfUnderlayDefinition
            {
                Name = "UnderlayPage",
                File = Path.GetFileName(pdfPath),
                Page = "1"
            };
            document.PdfDefinitions.Add(definition);
            document.Entities.Add(new PdfUnderlay(definition)
            {
                Flags = UnderlayDisplayFlags.ShowUnderlay | UnderlayDisplayFlags.ClippingOn,
                ClipBoundaryVertices =
                [
                    new XY(0, 0),
                    new XY(100 / PdfPagePointsPerUnit, 0),
                    new XY(0, 50 / PdfPagePointsPerUnit)
                ]
            });
        });

        DxfLoadOutcome? outcome = null;
        try
        {
            var reloaded = DxfReader.Read(path);
            var underlay = Assert.Single(reloaded!.Entities.OfType<PdfUnderlay>());
            Assert.Equal(3, underlay.ClipBoundaryVertices.Count);

            outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var mesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                candidate => candidate.primitiveType == GeometryPrimitive.Triangles &&
                candidate.RenderState.Role == GeometryRenderRole.PdfUnderlay);
            var triangles = Enumerable.Range(0, (int)mesh.vertexCount / 3)
                .Select(index => (
                    A: scene.Vertices[mesh.vertexOffset + index * 3].Position,
                    B: scene.Vertices[mesh.vertexOffset + index * 3 + 1].Position,
                    C: scene.Vertices[mesh.vertexOffset + index * 3 + 2].Position))
                .ToArray();
            Assert.NotEmpty(triangles);
            Assert.DoesNotContain(triangles, triangle => PointInTriangle(
                new Vec2((float)(75 / PdfPagePointsPerUnit), (float)(40 / PdfPagePointsPerUnit)),
                triangle.A, triangle.B, triangle.C));
            Assert.Contains(triangles, triangle => PointInTriangle(
                new Vec2((float)(20 / PdfPagePointsPerUnit), (float)(10 / PdfPagePointsPerUnit)),
                triangle.A, triangle.B, triangle.C));
            Assert.Empty(outcome.Result.Issues);
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
            File.Delete(pdfPath);
        }
    }

    [Fact]
    public void PdfUnderlayClipInsideModeKeepsAreaOutsideTheClipPolygon()
    {
        var pdfPath = WriteMinimalPdfFixture();
        var path = Save(document =>
        {
            var definition = new PdfUnderlayDefinition
            {
                Name = "UnderlayPage",
                File = Path.GetFileName(pdfPath),
                Page = "1"
            };
            document.PdfDefinitions.Add(definition);
            document.Entities.Add(new PdfUnderlay(definition)
            {
                Flags = UnderlayDisplayFlags.ShowUnderlay |
                        UnderlayDisplayFlags.ClippingOn |
                        UnderlayDisplayFlags.ClipInsideMode,
                ClipBoundaryVertices =
                [
                    new XY(25 / PdfPagePointsPerUnit, 10 / PdfPagePointsPerUnit),
                    new XY(75 / PdfPagePointsPerUnit, 10 / PdfPagePointsPerUnit),
                    new XY(75 / PdfPagePointsPerUnit, 40 / PdfPagePointsPerUnit),
                    new XY(25 / PdfPagePointsPerUnit, 40 / PdfPagePointsPerUnit)
                ]
            });
        });

        DxfLoadOutcome? outcome = null;
        try
        {
            outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var mesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                candidate => candidate.primitiveType == GeometryPrimitive.Triangles &&
                candidate.RenderState.Role == GeometryRenderRole.PdfUnderlay);
            var triangles = Enumerable.Range(0, (int)mesh.vertexCount / 3)
                .Select(index => (
                    A: scene.Vertices[mesh.vertexOffset + index * 3].Position,
                    B: scene.Vertices[mesh.vertexOffset + index * 3 + 1].Position,
                    C: scene.Vertices[mesh.vertexOffset + index * 3 + 2].Position))
                .ToArray();
            Assert.NotEmpty(triangles);
            Assert.DoesNotContain(triangles, triangle => PointInTriangle(
                new Vec2((float)(50 / PdfPagePointsPerUnit), (float)(25 / PdfPagePointsPerUnit)),
                triangle.A, triangle.B, triangle.C));
            Assert.Contains(triangles, triangle => PointInTriangle(
                new Vec2((float)(10 / PdfPagePointsPerUnit), (float)(10 / PdfPagePointsPerUnit)),
                triangle.A, triangle.B, triangle.C));
            Assert.Contains(triangles, triangle => PointInTriangle(
                new Vec2((float)(90 / PdfPagePointsPerUnit), (float)(40 / PdfPagePointsPerUnit)),
                triangle.A, triangle.B, triangle.C));
            Assert.Empty(outcome.Result.Issues);
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
            File.Delete(pdfPath);
        }
    }

    [Fact]
    public void PdfUnderlayIgnoresClipBoundaryWhenClippingIsDisabled()
    {
        var pdfPath = WriteMinimalPdfFixture();
        var path = Save(document =>
        {
            var definition = new PdfUnderlayDefinition
            {
                Name = "UnderlayPage",
                File = Path.GetFileName(pdfPath),
                Page = "1"
            };
            document.PdfDefinitions.Add(definition);
            document.Entities.Add(new PdfUnderlay(definition)
            {
                Flags = UnderlayDisplayFlags.ShowUnderlay,
                InsertPoint = new XYZ(10, 20, 0),
                XScale = 2,
                YScale = 3,
                ClipBoundaryVertices =
                [
                    new XY(10 / PdfPagePointsPerUnit, 5 / PdfPagePointsPerUnit),
                    new XY(50 / PdfPagePointsPerUnit, 25 / PdfPagePointsPerUnit)
                ]
            });
        });

        DxfLoadOutcome? outcome = null;
        try
        {
            outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var triangleMesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                candidate => candidate.primitiveType == GeometryPrimitive.Triangles &&
                candidate.RenderState.Role == GeometryRenderRole.PdfUnderlay);
            var positions = scene.Vertices.Skip(triangleMesh.vertexOffset).Take((int)triangleMesh.vertexCount)
                .Select(vertex => vertex.Position)
                .ToArray();
            Assert.InRange(positions.Min(point => point.X), 9.9f, 10.1f);
            Assert.InRange(positions.Max(point => point.X), 12.6778f, 12.8778f);
            Assert.InRange(positions.Min(point => point.Y), 19.9f, 20.1f);
            Assert.InRange(positions.Max(point => point.Y), 21.9833f, 22.1833f);
            Assert.Empty(outcome.Result.Issues);
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
            File.Delete(pdfPath);
        }
    }

    [Fact]
    public void PdfUnderlayReportsMissingResourceAndShowsAvailableClipBoundary()
    {
        var path = Save(document =>
        {
            var definition = new PdfUnderlayDefinition
            {
                Name = "MissingUnderlay",
                File = "missing-underlay.pdf",
                Page = "1"
            };
            document.PdfDefinitions.Add(definition);
            document.Entities.Add(new PdfUnderlay(definition)
            {
                Flags = UnderlayDisplayFlags.ShowUnderlay | UnderlayDisplayFlags.ClippingOn,
                ClipBoundaryVertices = [new XY(0, 0), new XY(20, 10)]
            });
        });

        DxfLoadOutcome? outcome = null;
        try
        {
            outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            Assert.Contains(outcome.Result.Issues,
                issue => issue.Kind == DxfLoadIssueKind.MissingExternalResource &&
                         issue.Message.Contains("missing-underlay.pdf", StringComparison.Ordinal));
            Assert.Collection(
                outcome.Result.Issues,
                issue => Assert.Equal(DxfLoadIssueKind.MissingExternalResource, issue.Kind),
                issue => Assert.Equal(DxfLoadIssueKind.StyleDegraded, issue.Kind));
            Assert.Contains(scene.Layers.SelectMany(layer => layer.Drawables),
                candidate => candidate.primitiveType == GeometryPrimitive.LineStrip);
            Assert.Empty(scene.ImageTextures);
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void PdfUnderlayDisplayFlagCanHideEntityWithoutLoadingExternalResource()
    {
        var path = Save(document =>
        {
            var definition = new PdfUnderlayDefinition
            {
                Name = "HiddenUnderlay",
                File = "missing-hidden.pdf",
                Page = "1"
            };
            document.PdfDefinitions.Add(definition);
            document.Entities.Add(new PdfUnderlay(definition)
            {
                Flags = UnderlayDisplayFlags.ClippingOn,
                ClipBoundaryVertices = [new XY(0, 0), new XY(20, 10)]
            });
        });

        DxfLoadOutcome? outcome = null;
        try
        {
            outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            Assert.Empty(outcome.Result.Issues);
            Assert.Empty(scene.ImageTextures);
            Assert.Empty(scene.Layers.SelectMany(layer => layer.Drawables));
            Assert.Equal(0, outcome.Result.SkippedEntityCount);
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void PdfReferenceEntityRendersFullPageAndSupportsBlockInsert()
    {
        var pdfPath = WriteMinimalPdfFixture();
        var path = Save(document =>
        {
            var customLayer = new ACadSharp.Tables.Layer("PdfRefLayer");
            document.Layers.Add(customLayer);

            var definition = new PdfUnderlayDefinition
            {
                Name = "PdfRefPage",
                File = Path.GetFileName(pdfPath),
                Page = "1"
            };
            document.PdfDefinitions.Add(definition);
            document.Entities.Add(new PdfUnderlay(definition)
            {
                Flags = UnderlayDisplayFlags.ShowUnderlay,
                InsertPoint = new XYZ(10, 20, 0),
                Rotation = Math.PI / 2,
                XScale = 2,
                YScale = 3
            });

            var blockRecord = new BlockRecord("PdfRefBlock");
            blockRecord.Entities.Add(new PdfUnderlay(definition)
            {
                Flags = UnderlayDisplayFlags.ShowUnderlay,
                InsertPoint = new XYZ(0, 0, 0),
                XScale = 1,
                YScale = 1
            });
            document.BlockRecords.Add(blockRecord);
            document.Entities.Add(new Insert(blockRecord)
            {
                Layer = customLayer,
                InsertPoint = new XYZ(50, 30, 0)
            });
        });

        DxfLoadOutcome? outcome = null;
        try
        {
            var dxfText = File.ReadAllText(path, Encoding.UTF8);
            var newline = dxfText.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            dxfText = System.Text.RegularExpressions.Regex.Replace(
                dxfText,
                @"(?<=^(?:  0|0|  1|1)\r?\n)PDFUNDERLAY(?=\r?\n)",
                "PDFREFERENCE",
                System.Text.RegularExpressions.RegexOptions.Multiline);
            Assert.Contains($"{newline}PDFREFERENCE{newline}", dxfText);
            Assert.DoesNotContain($"{newline}PDFUNDERLAY{newline}", dxfText);
            File.WriteAllText(path, dxfText, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Empty(outcome.Result.Issues);

            var underlayMeshes = scene.Layers.SelectMany(layer => layer.Drawables)
                .Where(candidate => candidate.primitiveType == GeometryPrimitive.Triangles &&
                                    candidate.RenderState.Role == GeometryRenderRole.PdfUnderlay)
                .ToArray();
            Assert.Equal(2, underlayMeshes.Length);

            var boundsList = underlayMeshes
                .Select(mesh =>
                {
                    var positions = scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount)
                        .Select(vertex => vertex.Position)
                        .ToArray();
                    return (
                        MinX: positions.Min(p => p.X),
                        MaxX: positions.Max(p => p.X),
                        MinY: positions.Min(p => p.Y),
                        MaxY: positions.Max(p => p.Y));
                })
                .OrderBy(b => b.MinX)
                .ToArray();

            Assert.InRange(boundsList[0].MinX, 7.8167f, 8.0167f);
            Assert.InRange(boundsList[0].MaxX, 9.9f, 10.1f);
            Assert.InRange(boundsList[0].MinY, 19.9f, 20.1f);
            Assert.InRange(boundsList[0].MaxY, 22.6777f, 22.8777f);

            Assert.InRange(boundsList[1].MinX, 49.9f, 50.1f);
            Assert.InRange(boundsList[1].MaxX, 51.2889f, 51.4889f);
            Assert.InRange(boundsList[1].MinY, 29.9f, 30.1f);
            Assert.InRange(boundsList[1].MaxY, 30.5944f, 30.7944f);
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
            File.Delete(pdfPath);
        }
    }

    [Fact]
    public void PdfReferenceEntityReportsMissingResourceAndDrawsClipBoundary()
    {
        var path = Save(document =>
        {
            var definition = new PdfUnderlayDefinition
            {
                Name = "MissingPdfRef",
                File = "missing-pdf-reference.pdf",
                Page = "1"
            };
            document.PdfDefinitions.Add(definition);
            document.Entities.Add(new PdfUnderlay(definition)
            {
                Flags = UnderlayDisplayFlags.ShowUnderlay | UnderlayDisplayFlags.ClippingOn,
                ClipBoundaryVertices = [new XY(0, 0), new XY(20, 10)]
            });
        });

        DxfLoadOutcome? outcome = null;
        try
        {
            var dxfText = File.ReadAllText(path, Encoding.UTF8);
            var newline = dxfText.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            dxfText = System.Text.RegularExpressions.Regex.Replace(
                dxfText,
                @"(?<=^(?:  0|0|  1|1)\r?\n)PDFUNDERLAY(?=\r?\n)",
                "PDFREFERENCE",
                System.Text.RegularExpressions.RegexOptions.Multiline);
            var marker = $"100{newline}AcDbUnderlayReference{newline}";
            var markerIndex = dxfText.IndexOf(marker, StringComparison.Ordinal);
            Assert.True(markerIndex > 0);
            dxfText = dxfText.Insert(
                markerIndex,
                $"160{newline}8{newline}310{newline}0800000000000000{newline}");
            File.WriteAllText(path, dxfText, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            Assert.Contains(outcome.Result.Issues,
                issue => issue.Kind == DxfLoadIssueKind.MissingExternalResource &&
                         issue.Message.Contains("missing-pdf-reference.pdf", StringComparison.Ordinal));
            Assert.Collection(
                outcome.Result.Issues,
                issue => Assert.Equal(DxfLoadIssueKind.MissingExternalResource, issue.Kind),
                issue => Assert.Equal(DxfLoadIssueKind.StyleDegraded, issue.Kind));
            Assert.Contains(scene.Layers.SelectMany(layer => layer.Drawables),
                candidate => candidate.primitiveType == GeometryPrimitive.LineStrip);
            Assert.Empty(scene.ImageTextures);
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void WipeoutSkipsMaskFillWhenFillModeIsOffButStillDrawsFrame()
    {
        var wipeout = new Wipeout(new ClippingBoundary(new[]
        {
            new XY(0, 0),
            new XY(10, 0),
            new XY(10, 10),
            new XY(0, 10)
        }))
        {
            UVector = new XYZ(1, 0, 0),
            VVector = new XYZ(0, 1, 0),
            InsertPoint = new XYZ(0, 0, 0)
        };
        var path = Save(document =>
        {
            document.Header.FillMode = false;
            document.RootDictionary.Add("ACAD_WIPEOUT_VARS", new WipeoutVariables { DisplayImageFrame = true });
            document.Entities.Add(wipeout);
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.DoesNotContain(
                outcome.Scene!.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.RenderState.IsWipeout);
            var frame = Assert.Single(
                outcome.Scene.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.primitiveType == GeometryPrimitive.Lines);
            Assert.Equal(GeometryRenderRole.Standard, frame.RenderState.Role);
            Assert.Empty(outcome.Result.Issues);
            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [SkippableFact]
    public void WipeoutDoorCorpusKeepsMaskAndNoLongerReportsFrameDegradation()
    {
        TestAssets.SkipUnlessAvailable();
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "wipeout_door.dxf");
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Empty(outcome.Result.Issues);
            Assert.DoesNotContain(outcome.Result.Issues, issue =>
                issue.EntityType.Equals("WIPEOUT", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(outcome.Scene!.Layers.SelectMany(layer => layer.Drawables), mesh => mesh.RenderState.IsWipeout);
            Assert.Contains(
                outcome.Scene.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.primitiveType == GeometryPrimitive.Lines &&
                        !mesh.RenderState.IsWipeout &&
                        mesh.RenderState.Role == GeometryRenderRole.Standard);
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void SolidHatchTessellationPreservesAnInteriorHole()
    {
        var outer = new DxfTestPolyline2D(
            new[] { new XY(0, 0), new XY(100, 0), new XY(100, 100), new XY(0, 100) },
            true);
        var inner = new DxfTestPolyline2D(
            new[] { new XY(25, 25), new XY(75, 25), new XY(75, 75), new XY(25, 75) },
            true);
        var pattern = HatchPattern.Solid;
        var hatch = new Hatch(
            pattern,
            new[]
            {
                new HatchBoundaryPath(new EntityObject[] { outer }),
                new HatchBoundaryPath(new EntityObject[] { inner })
            },
            false);
        var path = Save(document => document.Entities.Add(hatch));

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            var triangles = Assert.Single(outcome.Scene!.Layers.SelectMany(layer => layer.Drawables), mesh => mesh.primitiveType == GeometryPrimitive.Triangles);
            var area = 0.0;
            for (var index = triangles.vertexOffset; index < triangles.vertexOffset + triangles.vertexCount; index += 3)
            {
                var a = outcome.Scene.Vertices[index].Position;
                var b = outcome.Scene.Vertices[index + 1].Position;
                var c = outcome.Scene.Vertices[index + 2].Position;
                area += Math.Abs((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) / 2.0;
            }
            Assert.True(Math.Abs(area - 7500) < 1, $"Expected hatch area 7500, got {area}.");
            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [SkippableTheory]
    [InlineData("25A")]
    [InlineData("266")]
    [InlineData("277")]
    [InlineData("248")]
    [InlineData("293")]
    public void SolidOuterHatchFillsOnlyTheOutermostAreaInHatches1(string hatchHandle)
    {
        TestAssets.SkipUnlessAvailable();
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "hatches_1.dxf");
        var document = DxfReader.Read(path);
        var hatch = Assert.Single(document.Entities.OfType<ACadSharp.Entities.Hatch>(), entity => Handle(entity.Handle) == hatchHandle);
        var contours = hatch.Paths
            .Select(boundary => boundary.GetPoints()
                .Select(point => new XY(point.X, point.Y))
                .ToArray())
            .ToArray();
        var expectedArea = Math.Abs(SignedArea(contours[0]));
        if (contours.Length > 1)
            expectedArea -= Math.Abs(SignedArea(contours[1]));

        var outcome = DXFLoader.Load(path);
        try
        {
            Assert.True(outcome.Scene != null, outcome.Result.ErrorMessage ?? "Expected non-null scene.");
            var mesh = Assert.Single(
                outcome.Scene!.Layers.SelectMany(layer => layer.Drawables),
                candidate => candidate.EntityRanges.Any(range => range.Entity.Handle == hatchHandle) && candidate.primitiveType == GeometryPrimitive.Triangles);
            var area = 0.0;
            for (var index = mesh.vertexOffset; index < mesh.vertexOffset + mesh.vertexCount; index += 3)
            {
                var a = outcome.Scene.Vertices[index].Position;
                var b = outcome.Scene.Vertices[index + 1].Position;
                var c = outcome.Scene.Vertices[index + 2].Position;
                area += Math.Abs((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) / 2.0;
            }

            Assert.InRange(Math.Abs(area - expectedArea), 0, 0.05);
        }
        finally
        {
            outcome.Scene?.Dispose();
        }

        static double SignedArea(IReadOnlyList<XY> contour)
        {
            var area = 0.0;
            for (var index = 0; index < contour.Count; index++)
            {
                var current = contour[index];
                var next = contour[(index + 1) % contour.Count];
                area += current.X * next.Y - next.X * current.Y;
            }
            return area / 2.0;
        }
    }

    [SkippableFact]
    public void ConcurrentDxfLoadsSurviveConcurrentDxfMapCacheClears()
    {
        TestAssets.SkipUnlessAvailable();
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "hatches_1.dxf");
        using var cts = new CancellationTokenSource();
        var clearer = Task.Run(() =>
        {
            while (!cts.IsCancellationRequested)
            {
                DxfMap.ClearCache();
                Thread.SpinWait(20);
            }
        });

        try
        {
            var workers = Enumerable.Range(0, 4)
                .Select(_ => Task.Run(() =>
                {
                    for (var iteration = 0; iteration < 15; iteration++)
                    {
                        var outcome = DXFLoader.Load(path);
                        try
                        {
                            Assert.True(
                                outcome.Scene != null,
                                $"Iteration {iteration} failed: {outcome.Result.ErrorMessage}");
                            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
                        }
                        finally
                        {
                            outcome.Scene?.Dispose();
                        }
                    }
                }))
                .ToArray();

            Task.WaitAll(workers);
        }
        finally
        {
            cts.Cancel();
            clearer.GetAwaiter().GetResult();
        }
    }

    [SkippableTheory]
    [InlineData("hatch_text_box_in_fill.dxf", 150f, 140f, false)]
    [InlineData("hatch_text_box_in_fill.dxf", 200f, 140f, true)]
    [InlineData("hatch_text_box_in_hole.dxf", 250f, 140f, true)]
    [InlineData("hatch_text_box_in_hole.dxf", 260f, 170f, false)]
    [InlineData("hatch_text_box_overlapping_fill_and_hole.dxf", 200f, 140f, false)]
    [InlineData("hatch_text_box_overlapping_fill_and_hole.dxf", 220f, 140f, true)]
    public void AssociatedHatchTextBoxPathsMatchAutoCadFillAcrossFilledAndHoleRegions(
        string fileName,
        float x,
        float y,
        bool expectedFilled)
    {
        TestAssets.SkipUnlessAvailable();
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, fileName);
        var source = DxfReader.Read(path)!;
        var hatch = Assert.Single(source.Entities.OfType<ACadSharp.Entities.Hatch>());
        var textBox = Assert.Single(hatch.Paths,
            boundary => boundary.Flags.HasFlag(BoundaryPathFlags.Textbox));
        Assert.Contains(textBox.Entities, entity => entity.ObjectName == "MTEXT");
        var hatchHandle = hatch.Handle.ToString("X");
        var outcome = DXFLoader.Load(path);

        try
        {
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Empty(outcome.Result.Issues);
            var hatchMeshes = scene.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.primitiveType == GeometryPrimitive.Triangles &&
                               mesh.EntityRanges.Any(range => range.Entity.Handle == hatchHandle))
                .ToArray();
            Assert.NotEmpty(hatchMeshes);

            var coveredByHatch = hatchMeshes.SelectMany(mesh => mesh.EntityRanges
                    .Where(range => range.Entity.Handle == hatchHandle)
                    .SelectMany(range => Enumerable.Range(0, (int)range.VertexCount / 3)
                        .Select(triangle => mesh.vertexOffset + (int)range.FirstVertex + triangle * 3)))
                .Any(first => PointInTriangle(
                    new Vec2(x, y),
                    scene.Vertices[first].Position,
                    scene.Vertices[first + 1].Position,
                    scene.Vertices[first + 2].Position));

            Assert.Equal(expectedFilled, coveredByHatch);
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void UnlinkedOutermostTextboxPathDoesNotAlterAnExistingHatchHole()
    {
        static HatchBoundaryPath Path(Polyline2D boundary, HatchBoundaryPathTypeFlags type)
        {
            var path = new HatchBoundaryPath(new EntityObject[] { boundary });
            typeof(HatchBoundaryPath).GetProperty(nameof(HatchBoundaryPath.PathType))!.SetValue(path, type);
            return path;
        }

        var text = new MText("TEXT", new XY(44, 56), 7);
        var hatch = new Hatch(
            HatchPattern.Solid,
            [
                Path(Rectangle(0, 0, 100, 100), HatchBoundaryPathTypeFlags.External | HatchBoundaryPathTypeFlags.Polyline | HatchBoundaryPathTypeFlags.Derived),
                Path(Rectangle(20, 20, 80, 80), HatchBoundaryPathTypeFlags.External | HatchBoundaryPathTypeFlags.Polyline | HatchBoundaryPathTypeFlags.Derived | HatchBoundaryPathTypeFlags.Outermost),
                Path(Rectangle(40, 40, 60, 60), HatchBoundaryPathTypeFlags.External | HatchBoundaryPathTypeFlags.Polyline | HatchBoundaryPathTypeFlags.Derived | HatchBoundaryPathTypeFlags.Textbox)
            ],
            false);
        var path = Save(document =>
        {
            document.Entities.Add(text);
            document.Entities.Add(hatch);
        });
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.NotNull(outcome.Scene);
            var textEntity = Assert.Single(outcome.Scene!.Entities, entity => entity.EntityType == "MText");
            Assert.NotEmpty(textEntity.GeometryRanges);

            var hatchMesh = Assert.Single(outcome.Scene.Layers.SelectMany(layer => layer.Drawables), mesh => !mesh.EntityRanges.Any(range => range.Entity.Id == textEntity.Id) && mesh.primitiveType == GeometryPrimitive.Triangles);
            var holeCenter = new Vec2(50, 50);
            for (var index = hatchMesh.vertexOffset; index < hatchMesh.vertexOffset + hatchMesh.vertexCount; index += 3)
            {
                Assert.False(PointInTriangle(
                    holeCenter,
                    outcome.Scene.Vertices[index].Position,
                    outcome.Scene.Vertices[index + 1].Position,
                    outcome.Scene.Vertices[index + 2].Position));
            }
        }
        finally
        {
            outcome.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void UnlinkedTextboxPathDoesNotRefillAnExistingHatchHole()
    {
        static HatchBoundaryPath Path(Polyline2D boundary, HatchBoundaryPathTypeFlags type)
        {
            var path = new HatchBoundaryPath(new EntityObject[] { boundary });
            typeof(HatchBoundaryPath).GetProperty(nameof(HatchBoundaryPath.PathType))!.SetValue(path, type);
            return path;
        }

        var hatch = new Hatch(
            HatchPattern.Solid,
            [
                Path(Rectangle(0, 0, 100, 100), HatchBoundaryPathTypeFlags.External | HatchBoundaryPathTypeFlags.Polyline | HatchBoundaryPathTypeFlags.Derived),
                Path(Rectangle(20, 20, 80, 80), HatchBoundaryPathTypeFlags.External | HatchBoundaryPathTypeFlags.Polyline | HatchBoundaryPathTypeFlags.Derived | HatchBoundaryPathTypeFlags.Outermost),
                Path(Rectangle(40, 40, 60, 60), HatchBoundaryPathTypeFlags.External | HatchBoundaryPathTypeFlags.Polyline | HatchBoundaryPathTypeFlags.Derived | HatchBoundaryPathTypeFlags.Textbox | HatchBoundaryPathTypeFlags.Outermost)
            ],
            false);
        var outcome = LoadHatch(hatch, out var path);

        try
        {
            Assert.NotNull(outcome.Scene);
            var hatchMesh = Assert.Single(outcome.Scene!.Layers.SelectMany(layer => layer.Drawables), mesh => mesh.primitiveType == GeometryPrimitive.Triangles);
            var center = new Vec2(50, 50);
            Assert.DoesNotContain(Enumerable.Range(0, (int)hatchMesh.vertexCount / 3), triangle =>
            {
                var index = hatchMesh.vertexOffset + triangle * 3;
                return PointInTriangle(
                    center,
                    outcome.Scene.Vertices[index].Position,
                    outcome.Scene.Vertices[index + 1].Position,
                    outcome.Scene.Vertices[index + 2].Position);
            });
        }
        finally
        {
            outcome.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void UnlinkedTextboxPathDoesNotCutOutExistingHatchFill()
    {
        static HatchBoundaryPath Path(Polyline2D boundary, HatchBoundaryPathTypeFlags type)
        {
            var path = new HatchBoundaryPath(new EntityObject[] { boundary });
            typeof(HatchBoundaryPath).GetProperty(nameof(HatchBoundaryPath.PathType))!.SetValue(path, type);
            return path;
        }

        var hatch = new Hatch(
            HatchPattern.Solid,
            [
                Path(Rectangle(0, 0, 100, 100), HatchBoundaryPathTypeFlags.External | HatchBoundaryPathTypeFlags.Polyline | HatchBoundaryPathTypeFlags.Derived),
                Path(Rectangle(50, 20, 80, 80), HatchBoundaryPathTypeFlags.External | HatchBoundaryPathTypeFlags.Polyline | HatchBoundaryPathTypeFlags.Derived | HatchBoundaryPathTypeFlags.Outermost),
                Path(Rectangle(40, 40, 60, 60), HatchBoundaryPathTypeFlags.External | HatchBoundaryPathTypeFlags.Polyline | HatchBoundaryPathTypeFlags.Derived | HatchBoundaryPathTypeFlags.Textbox | HatchBoundaryPathTypeFlags.Outermost)
            ],
            false);
        var outcome = LoadHatch(hatch, out var path);

        try
        {
            Assert.NotNull(outcome.Scene);
            var hatchMesh = Assert.Single(outcome.Scene!.Layers.SelectMany(layer => layer.Drawables), mesh => mesh.primitiveType == GeometryPrimitive.Triangles);
            var overlappingFillPoint = new Vec2(45, 50);
            Assert.Contains(Enumerable.Range(0, (int)hatchMesh.vertexCount / 3), triangle =>
            {
                var index = hatchMesh.vertexOffset + triangle * 3;
                return PointInTriangle(
                    overlappingFillPoint,
                    outcome.Scene.Vertices[index].Position,
                    outcome.Scene.Vertices[index + 1].Position,
                    outcome.Scene.Vertices[index + 2].Position);
            });
            var existingHolePoint = new Vec2(55, 50);
            Assert.DoesNotContain(Enumerable.Range(0, (int)hatchMesh.vertexCount / 3), triangle =>
            {
                var index = hatchMesh.vertexOffset + triangle * 3;
                return PointInTriangle(
                    existingHolePoint,
                    outcome.Scene.Vertices[index].Position,
                    outcome.Scene.Vertices[index + 1].Position,
                    outcome.Scene.Vertices[index + 2].Position);
            });
        }
        finally
        {
            outcome.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void PatternHatchClipsItsPatternLinesToBoundary()
    {
        var boundary = new DxfTestPolyline2D(
            new[] { new XY(0, 0), new XY(10, 0), new XY(10, 10), new XY(0, 10) },
            true);
        var line = new HatchPatternLineDefinition
        {
            Angle = 0,
            Origin = new XY(0, 0),
            Delta = new XY(0, 5)
        };
        var pattern = new HatchPattern("TEST", new[] { line });
        var hatch = new Hatch(pattern, new[] { new HatchBoundaryPath(new EntityObject[] { boundary }) }, false);
        var path = Save(document => document.Entities.Add(hatch));

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            // Hatch pattern segments may be coalesced into Lines meshes; look for the clipped y=5 span.
            var hasClippedPatternSpan = outcome.Scene!.Layers.SelectMany(layer => layer.Drawables).Any(mesh =>
            {
                if (mesh.vertexCount < 2)
                    return false;
                for (var i = 0; i + 1 < mesh.vertexCount; i += mesh.primitiveType == GeometryPrimitive.Lines ? 2 : 1)
                {
                    var first = outcome.Scene.Vertices[mesh.vertexOffset + i].Position;
                    var second = outcome.Scene.Vertices[mesh.vertexOffset + i + 1].Position;
                    if (Math.Abs(first.Y - 5) < 1e-4 && Math.Abs(second.Y - 5) < 1e-4 &&
                        Math.Abs(first.X - 0) < 1e-4 && Math.Abs(second.X - 10) < 1e-4)
                        return true;
                }
                return false;
            });
            Assert.True(hasClippedPatternSpan);
            Assert.DoesNotContain(outcome.Result.Issues, issue => issue.Kind == DxfLoadIssueKind.StyleDegraded);
            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void PatternHatchDoesNotDrawSegmentsCoincidentWithItsBoundary()
    {
        var boundary = Rectangle(0, 0, 10, 10);
        var line = new HatchPatternLineDefinition
        {
            Angle = 0,
            Origin = new XY(0, 0),
            Delta = new XY(0, 5)
        };
        var hatch = new Hatch(
            new HatchPattern("BOUNDARY_COINCIDENT_TEST", [line]),
            [new HatchBoundaryPath(new EntityObject[] { boundary })],
            false);
        var outcome = LoadHatch(hatch, out var path);

        try
        {
            Assert.Empty(outcome.Result.Issues);
            var mesh = Assert.Single(outcome.Scene!.Layers.SelectMany(layer => layer.Drawables));
            Assert.Equal(GeometryPrimitive.Lines, mesh.primitiveType);
            var vertices = outcome.Scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount)
                .Select(vertex => vertex.Position).ToArray();
            Assert.Equal(new[] { new Vec3(0, 5, 0), new Vec3(10, 5, 0) }, vertices);
        }
        finally
        {
            outcome.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void PatternHatchKeepsInteriorLinesNearBoundariesAtLargeCoordinates()
    {
        const double offset = 1_000_000;
        var boundary = new DxfTestPolyline2D(
            new[]
            {
                new XY(offset, offset),
                new XY(offset + 10, offset),
                new XY(offset + 10, offset + 10),
                new XY(offset, offset + 10)
            },
            true);
        var line = new HatchPatternLineDefinition
        {
            Angle = 0,
            Origin = new XY(0, offset + 0.125),
            Delta = new XY(0, 5)
        };
        var hatch = new Hatch(
            new HatchPattern("LARGE_COORDINATE_BOUNDARY_TEST", [line]),
            [new HatchBoundaryPath(new EntityObject[] { boundary })],
            false);
        var outcome = LoadHatch(hatch, out var path);

        try
        {
            var mesh = Assert.Single(outcome.Scene!.Layers.SelectMany(layer => layer.Drawables));
            Assert.Equal(4u, mesh.vertexCount);
            var vertices = outcome.Scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount)
                .Select(vertex => vertex.Position).ToArray();
            var origin = outcome.Scene.OriginOffset;
            Assert.True(outcome.Scene.HasOriginOffset);
            Assert.Equal(offset, vertices[0].X + origin.X, 4);
            Assert.Equal(offset + 0.125, vertices[0].Y + origin.Y, 4);
            Assert.Equal(0.0, vertices[0].Z + origin.Z, 4);
            Assert.Equal(offset + 10, vertices[1].X + origin.X, 4);
            Assert.Equal(offset + 0.125, vertices[1].Y + origin.Y, 4);
            Assert.Equal(0.0, vertices[1].Z + origin.Z, 4);
            Assert.Equal(offset, vertices[2].X + origin.X, 4);
            Assert.Equal(offset + 5.125, vertices[2].Y + origin.Y, 4);
            Assert.Equal(0.0, vertices[2].Z + origin.Z, 4);
            Assert.Equal(offset + 10, vertices[3].X + origin.X, 4);
            Assert.Equal(offset + 5.125, vertices[3].Y + origin.Y, 4);
            Assert.Equal(0.0, vertices[3].Z + origin.Z, 4);
        }
        finally
        {
            outcome.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void PatternHatchWithNoVisibleLinesDoesNotDrawItsBoundary()
    {
        var line = new HatchPatternLineDefinition
        {
            Angle = 0,
            Origin = new XY(0, 0),
            Delta = new XY(0, 20)
        };
        var pattern = new HatchPattern("OUT_OF_PHASE_TEST", [line])
        {
            Origin = new XY(0, 99)
        };
        var hatch = new Hatch(
            pattern,
            [new HatchBoundaryPath(new EntityObject[] { Rectangle(0, 0, 10, 10) })],
            false);
        var outcome = LoadHatch(hatch, out var path);

        try
        {
            Assert.NotNull(outcome.Scene);
            Assert.Equal(1, outcome.Result.LoadedEntityCount);
            Assert.Empty(outcome.Result.Issues);
            Assert.Empty(outcome.Scene!.Vertices);
            Assert.Empty(outcome.Scene.Layers.SelectMany(layer => layer.Drawables));
        }
        finally
        {
            outcome.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void PatternHatchUsesDeltaYForSpacingAndDeltaXForDashPhase()
    {
        var boundary = Rectangle(0, 0, 20, 12);
        var line = new HatchPatternLineDefinition
        {
            Angle = 0,
            Origin = new XY(0, 0),
            Delta = new XY(2, 4)
        };
        line.DashPattern.AddRange([3, -2]);
        var hatch = new Hatch(
            new HatchPattern("DELTA_TEST", [line]),
            [new HatchBoundaryPath(new EntityObject[] { boundary })],
            false);
        var outcome = LoadHatch(hatch, out var path);

        try
        {
            Assert.NotNull(outcome.Scene);
            var segments = GetLineSegments(outcome.Scene!);
            Assert.Contains(segments, segment => SegmentMatches(segment, 2, 4, 5, 4));
            Assert.Contains(segments, segment => SegmentMatches(segment, 7, 4, 10, 4));
            Assert.DoesNotContain(segments, segment => Math.Abs(segment.Start.Y - 5) < 1e-4);
            Assert.DoesNotContain(outcome.Result.Issues, issue => issue.Kind == DxfLoadIssueKind.StyleDegraded);
        }
        finally
        {
            outcome.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void PatternHatchRendersMultipleLineFamilies()
    {
        static HatchPatternLineDefinition Family(double angle) => new()
        {
            Angle = angle,
            Origin = new XY(0, 0),
            Delta = new XY(0, 5)
        };

        var hatch = new Hatch(
            new HatchPattern("CROSS_TEST", [Family(0), Family(90)]),
            [new HatchBoundaryPath(new EntityObject[] { Rectangle(0, 0, 10, 10) })],
            false);
        var outcome = LoadHatch(hatch, out var path);

        try
        {
            Assert.NotNull(outcome.Scene);
            var segments = GetLineSegments(outcome.Scene!);
            Assert.Contains(segments, segment => SegmentMatches(segment, 0, 5, 10, 5));
            Assert.Contains(segments, segment => SegmentMatches(segment, 5, 0, 5, 10));
        }
        finally
        {
            outcome.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void PatternHatchAppliesPatternScaleRotationAndOrigin()
    {
        var boundary = Rectangle(0, 0, 20, 20);
        var line = new HatchPatternLineDefinition
        {
            Angle = 0,
            Origin = new XY(2, 0),
            Delta = new XY(0, 5)
        };
        line.DashPattern.AddRange([3, -2]);
        var pattern = new HatchPattern("TRANSFORM_TEST", [line])
        {
            Origin = new XY(10, 0),
            Angle = 90,
            Scale = 2
        };
        var hatch = new Hatch(pattern, [new HatchBoundaryPath(new EntityObject[] { boundary })], false);
        var outcome = LoadHatch(hatch, out var path);

        try
        {
            Assert.NotNull(outcome.Scene);
            var segments = GetLineSegments(outcome.Scene!);
            Assert.Contains(segments, segment => SegmentMatches(segment, 10, 4, 10, 10));
            Assert.Contains(segments, segment => SegmentMatches(segment, 10, 14, 10, 20));
        }
        finally
        {
            outcome.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void PatternHatchClipsDashSegmentsAroundInteriorHoles()
    {
        var outer = Rectangle(0, 0, 10, 10);
        var inner = Rectangle(3, 3, 7, 7);
        var line = new HatchPatternLineDefinition
        {
            Angle = 0,
            Origin = new XY(0, 0),
            Delta = new XY(0, 5)
        };
        line.DashPattern.AddRange([20]);
        var hatch = new Hatch(
            new HatchPattern("HOLE_TEST", [line]),
            [
                new HatchBoundaryPath(new EntityObject[] { outer }),
                new HatchBoundaryPath(new EntityObject[] { inner })
            ],
            false);
        var outcome = LoadHatch(hatch, out var path);

        try
        {
            Assert.NotNull(outcome.Scene);
            var segments = GetLineSegments(outcome.Scene!);
            Assert.Contains(segments, segment => SegmentMatches(segment, 0, 5, 3, 5));
            Assert.Contains(segments, segment => SegmentMatches(segment, 7, 5, 10, 5));
            Assert.DoesNotContain(segments, segment =>
                Math.Abs(segment.Start.Y - 5) < 1e-4 &&
                Math.Min(segment.Start.X, segment.End.X) < 7 &&
                Math.Max(segment.Start.X, segment.End.X) > 3);
        }
        finally
        {
            outcome.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void CircularPatternHatchLeavesTheCenterHoleEmpty()
    {
        var line = new HatchPatternLineDefinition
        {
            Angle = 0,
            Origin = new XY(0, 0),
            Delta = new XY(0, 1)
        };
        var hatch = new Hatch(
            new HatchPattern("CIRCLE_HOLE_TEST", [line]),
            [
                new HatchBoundaryPath(new EntityObject[] { new Circle(new XYZ(0, 0, 0), 4) }),
                new HatchBoundaryPath(new EntityObject[] { new Circle(new XYZ(0, 0, 0), 2) })
            ],
            false);
        var outcome = LoadHatch(hatch, out var path);

        try
        {
            Assert.NotNull(outcome.Scene);
            var yZeroSegments = GetLineSegments(outcome.Scene!)
                .Where(segment => Math.Abs(segment.Start.Y) < 1e-4 && Math.Abs(segment.End.Y) < 1e-4)
                .ToArray();
            Assert.Contains(yZeroSegments, segment => SegmentMatches(segment, -4, 0, -2, 0, 0.03f));
            Assert.Contains(yZeroSegments, segment => SegmentMatches(segment, 2, 0, 4, 0, 0.03f));
            Assert.DoesNotContain(yZeroSegments, segment =>
                Math.Min(segment.Start.X, segment.End.X) < 1.9 &&
                Math.Max(segment.Start.X, segment.End.X) > -1.9);
        }
        finally
        {
            outcome.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void ZeroLengthPatternDashesProducePointGeometry()
    {
        var boundary = Rectangle(0, 0, 10, 10);
        var line = new HatchPatternLineDefinition
        {
            Angle = 0,
            Origin = new XY(0, 0),
            Delta = new XY(0, 5)
        };
        line.DashPattern.AddRange([0, -5]);
        var hatch = new Hatch(
            new HatchPattern("DOT_TEST", [line]),
            [new HatchBoundaryPath(new EntityObject[] { boundary })],
            false);
        var outcome = LoadHatch(hatch, out var path);

        try
        {
            Assert.NotNull(outcome.Scene);
            var pointMeshes = outcome.Scene!.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.primitiveType == GeometryPrimitive.Points)
                .ToArray();
            Assert.NotEmpty(pointMeshes);
            Assert.All(pointMeshes, mesh => Assert.Equal(PointMarkerStyle.Native, mesh.RenderState.PointMarkerStyle));
            Assert.Contains(pointMeshes.SelectMany(mesh => Enumerable.Range(0, (int)mesh.vertexCount)
                    .Select(index => outcome.Scene.Vertices[mesh.vertexOffset + index].Position)),
                point => Math.Abs(point.X - 5) < 1e-4 && Math.Abs(point.Y - 5) < 1e-4);
        }
        finally
        {
            outcome.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void PatternHatchReportsMissingDefinitionsAndGenerationLimit()
    {
        var missing = new Hatch(
            new HatchPattern("MISSING_TEST", Array.Empty<HatchPatternLineDefinition>()),
            [new HatchBoundaryPath(new EntityObject[] { Rectangle(0, 0, 10, 10) })],
            false);
        var missingOutcome = LoadHatch(missing, out var missingPath);
        try
        {
            var issue = Assert.Single(missingOutcome.Result.Issues, item => item.Kind == DxfLoadIssueKind.StyleDegraded);
            Assert.Contains("MISSING_TEST", issue.Message);
            Assert.False(string.IsNullOrWhiteSpace(issue.EntityHandle));
        }
        finally
        {
            missingOutcome.Scene?.Dispose();
            File.Delete(missingPath);
        }

        var denseLine = new HatchPatternLineDefinition
        {
            Angle = 0,
            Origin = new XY(0, 0),
            Delta = new XY(0, 1)
        };
        var dense = new Hatch(
            new HatchPattern("DENSE_TEST", [denseLine]),
            [new HatchBoundaryPath(new EntityObject[] { Rectangle(0, 0, 10, 100_050) })],
            false);
        var denseOutcome = LoadHatch(dense, out var densePath);
        try
        {
            var issue = Assert.Single(denseOutcome.Result.Issues, item => item.Kind == DxfLoadIssueKind.StyleDegraded);
            Assert.Contains("DENSE_TEST", issue.Message);
            Assert.Contains(HatchConversion.DefaultMaxHatchPatternSegments.ToString(CultureInfo.InvariantCulture), issue.Message);
            Assert.False(string.IsNullOrWhiteSpace(issue.EntityHandle));
            var generatedLineVertices = denseOutcome.Scene!.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.primitiveType == GeometryPrimitive.Lines)
                .Sum(mesh => (int)mesh.vertexCount);
            Assert.InRange(generatedLineVertices, 1, HatchConversion.DefaultMaxHatchPatternSegments * 2);
        }
        finally
        {
            denseOutcome.Scene?.Dispose();
            File.Delete(densePath);
        }
    }

    [Fact]
    public void PatternHatchReportsUnsupportedLineDefinitions()
    {
        var line = new HatchPatternLineDefinition
        {
            Angle = 0,
            Origin = new XY(0, 0),
            Delta = new XY(1, 0)
        };
        var hatch = new Hatch(
            new HatchPattern("ZERO_SPACING_TEST", [line]),
            [new HatchBoundaryPath(new EntityObject[] { Rectangle(0, 0, 10, 10) })],
            false);
        var outcome = LoadHatch(hatch, out var path);

        try
        {
            var issue = Assert.Single(outcome.Result.Issues, item => item.Kind == DxfLoadIssueKind.StyleDegraded);
            Assert.Contains("ZERO_SPACING_TEST", issue.Message);
            Assert.Contains("could not be interpreted", issue.Message);
            Assert.False(string.IsNullOrWhiteSpace(issue.EntityHandle));
        }
        finally
        {
            outcome.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void SimpleLinetypeDashPatternCreatesVisibleDashSegments()
    {
        var path = Save(document =>
        {
            var dash = new DxfLineType(
                "TEST_DASH",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(5),
                    new DxfTestLineTypeSegment(-5)
                });
            document.LineTypes.Add(dash);
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(20, 0, 0)) { LineType = dash });
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            var mesh = Assert.Single(outcome.Scene!.Layers.SelectMany(layer => layer.Drawables));
            Assert.Equal(GeometryPrimitive.Lines, mesh.primitiveType);
            Assert.Equal(4u, mesh.vertexCount);
            var vertices = outcome.Scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount).ToArray();
            Assert.Equal(0, vertices[0].Position.X);
            Assert.Equal(5, vertices[1].Position.X);
            Assert.Equal(10, vertices[2].Position.X);
            Assert.Equal(15, vertices[3].Position.X);
            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ZeroLengthLinetypeSegmentsCreateDotsAtPatternStations()
    {
        var path = Save(document =>
        {
            var dot = new DxfLineType(
                "TEST_DOT",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(0),
                    new DxfTestLineTypeSegment(-5)
                });
            document.LineTypes.Add(dot);
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(12, 0, 0)) { LineType = dot });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);

            var mesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                candidate => candidate.primitiveType == GeometryPrimitive.Points);
            Assert.Equal(3u, mesh.vertexCount);
            var dots = scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount)
                .Select(vertex => vertex.Position.X).ToArray();
            Assert.Equal(new[] { 0f, 5f, 10f }, dots);
            Assert.Equal(PointMarkerStyle.Native, mesh.RenderState.PointMarkerStyle);

            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MixedZeroPositiveNegativeLinetypeSegmentsProduceDashesAndDots()
    {
        // Pattern [5, 0, -5] over length 20:
        // dash [0,5], point at 5, gap to 10, dash [10,15], point at 15, gap to 20.
        var path = Save(document =>
        {
            var mixed = new DxfLineType(
                "TEST_MIXED",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(5),
                    new DxfTestLineTypeSegment(0),
                    new DxfTestLineTypeSegment(-5)
                });
            document.LineTypes.Add(mixed);
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(20, 0, 0)) { LineType = mixed });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var drawables = scene.Layers.SelectMany(layer => layer.Drawables).ToArray();

            var dashMesh = Assert.Single(drawables, mesh => mesh.primitiveType == GeometryPrimitive.Lines);
            var dashXs = scene.Vertices.Skip(dashMesh.vertexOffset).Take((int)dashMesh.vertexCount)
                .Select(vertex => vertex.Position.X).ToArray();
            Assert.Equal(new[] { 0f, 5f, 10f, 15f }, dashXs);

            var dotMesh = Assert.Single(drawables, mesh => mesh.primitiveType == GeometryPrimitive.Points);
            var dots = scene.Vertices.Skip(dotMesh.vertexOffset).Take((int)dotMesh.vertexCount)
                .Select(vertex => vertex.Position.X).OrderBy(x => x).ToArray();
            Assert.Equal(new[] { 5f, 15f }, dots);

            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void GlobalLtScaleMultipliesEntityLinetypePatternLengths()
    {
        // $LTSCALE=2 and entity scale 1 with [5,-5] over length 40 → effective [10,-10].
        // Expected dashes: [0,10] and [20,30].
        var path = Save(document =>
        {
            document.Header.LineTypeScale = 2.0;
            var dash = new DxfLineType(
                "TEST_LTSCALE_DASH",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(5),
                    new DxfTestLineTypeSegment(-5)
                });
            document.LineTypes.Add(dash);
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(40, 0, 0)) { LineType = dash });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            Assert.Equal(2.0, scene.GlobalLineTypeScale);

            var mesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables));
            Assert.Equal(GeometryPrimitive.Lines, mesh.primitiveType);
            var xs = scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount)
                .Select(vertex => vertex.Position.X).ToArray();
            Assert.Equal(new[] { 0f, 10f, 20f, 30f }, xs);

            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false, 7)]
    [InlineData(true, 12)]
    public void ContinuousPolylineLinetypePreservesDashStationsAtCorners(bool lightweight, int cornerDistance)
    {
        var secondEdgeLength = 25 - cornerDistance;
        var path = Save(document =>
        {
            var dash = new DxfLineType(
                "TEST_PLINE_DASH",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(5),
                    new DxfTestLineTypeSegment(-5)
                });
            document.LineTypes.Add(dash);
            if (lightweight)
            {
                var layer = new DxfLayer("DashedPolylineLayer") { LineType = dash };
                document.Layers.Add(layer);
                var polyline = new LwPolyline
                {
                    Flags = LwPolylineFlags.Plinegen,
                    Layer = layer,
                    LineType = document.LineTypes[LineType.ByLayerName]
                };
                polyline.Vertices.Add(new LwPolyline.Vertex(new XY(0, 0)));
                polyline.Vertices.Add(new LwPolyline.Vertex(new XY(cornerDistance, 0)));
                polyline.Vertices.Add(new LwPolyline.Vertex(new XY(cornerDistance, secondEdgeLength)));
                document.Entities.Add(polyline);
                return;
            }

            document.Entities.Add(new DxfTestPolyline2D(
                [
                    new DxfTestPolyline2DVertex(0, 0),
                    new DxfTestPolyline2DVertex(cornerDistance, 0),
                    new DxfTestPolyline2DVertex(cornerDistance, secondEdgeLength)
                ],
                isClosed: false)
            {
                Flags = PolylineFlags.ContinuousLinetypePattern,
                LineType = dash
            });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            var mesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables));
            Assert.Equal(GeometryPrimitive.Lines, mesh.primitiveType);
            Vec3[] expected = lightweight
                ? [new(0, 0, 0), new(5, 0, 0), new(10, 0, 0), new(12, 0, 0),
                    new(12, 0, 0), new(12, 3, 0), new(12, 8, 0), new(12, 13, 0)]
                : [new(0, 0, 0), new(5, 0, 0), new(7, 3, 0), new(7, 8, 0),
                    new(7, 13, 0), new(7, 18, 0)];
            Assert.Equal(expected, MeshPoints(scene, mesh));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void PatternedRayAndXLineExceedFormer2048CapWithExactActiveCounts()
    {
        // DOT [0,-0.1] → period 0.1. A 0..250 view needs 2501 dots; DASH [0.05,-0.05] needs
        // 2500 visible dash segments (5000 vertices). Capacity must grow past the old 2048 cap
        // without padding duplicate draw vertices.
        var path = Save(document =>
        {
            var dot = new DxfLineType(
                "CAP_DOT",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(0),
                    new DxfTestLineTypeSegment(-0.1)
                });
            var dash = new DxfLineType(
                "CAP_DASH",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(0.05),
                    new DxfTestLineTypeSegment(-0.05)
                });
            document.LineTypes.Add(dot);
            document.LineTypes.Add(dash);
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(1, 0, 0)));
            document.Entities.Add(new Ray(new XYZ(0, 0, 0), new XYZ(1, 0, 0)) { LineType = dot });
            document.Entities.Add(new XLine(new XYZ(0, 10, 0), new XYZ(1, 0, 0)) { LineType = dash });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var rayMesh = Assert.Single(
                scene.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.InfiniteLine is { BothDirections: false } &&
                        mesh.primitiveType == GeometryPrimitive.Points);
            var xlineMesh = Assert.Single(
                scene.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.InfiniteLine is { BothDirections: true } &&
                        mesh.primitiveType == GeometryPrimitive.Lines);

            var changed = new List<GpuMesh>();
            var wideView = new ViewFrustum(OpenTkAdapter.FromOpenTk(OpenTK.Mathematics.Matrix4.CreateOrthographicOffCenter(
                0, 250, -20, 20, -20, 20)));
            scene.UpdateInfiniteLineGeometry(wideView, changed);

            // Frustum clip may exclude an endpoint by a ULP; require >2048 and exact active==distinct.
            Assert.True(rayMesh.vertexCount > 2048);
            Assert.True(rayMesh.InfiniteLine!.Value.ReservedVertexCount >= (int)rayMesh.vertexCount);
            var rayXs = scene.Vertices.Skip(rayMesh.vertexOffset).Take((int)rayMesh.vertexCount)
                .Select(vertex => vertex.Position.X).ToArray();
            Assert.Equal((int)rayMesh.vertexCount, rayXs.Distinct().Count());
            Assert.InRange(rayXs[0], -0.05f, 0.05f);
            Assert.InRange(rayXs[^1], 249.85f, 250.05f);
            for (var i = 1; i < rayXs.Length; i++)
                Assert.InRange(rayXs[i] - rayXs[i - 1], 0.099f, 0.101f);

            Assert.True(xlineMesh.vertexCount > 2048);
            Assert.True(xlineMesh.vertexCount % 2 == 0);
            Assert.True(xlineMesh.InfiniteLine!.Value.ReservedVertexCount >= (int)xlineMesh.vertexCount);
            var dashVertices = scene.Vertices.Skip(xlineMesh.vertexOffset).Take((int)xlineMesh.vertexCount)
                .Select(vertex => vertex.Position).ToArray();
            Assert.Equal((int)xlineMesh.vertexCount, dashVertices.Length);
            Assert.DoesNotContain(
                Enumerable.Range(0, dashVertices.Length / 2),
                index => dashVertices[index * 2] == dashVertices[index * 2 + 1]);
            var wideRayCount = rayMesh.vertexCount;
            var wideXlineCount = xlineMesh.vertexCount;

            var tightView = new ViewFrustum(OpenTkAdapter.FromOpenTk(OpenTK.Mathematics.Matrix4.CreateOrthographicOffCenter(
                0, 1, -20, 20, -20, 20)));
            scene.UpdateInfiniteLineGeometry(tightView, changed);
            Assert.True(rayMesh.vertexCount < 20);
            Assert.True(xlineMesh.vertexCount < 40);
            Assert.Equal(
                (int)rayMesh.vertexCount,
                scene.Vertices.Skip(rayMesh.vertexOffset).Take((int)rayMesh.vertexCount)
                    .Select(vertex => vertex.Position.X).Distinct().Count());

            scene.UpdateInfiniteLineGeometry(wideView, changed);
            Assert.Equal(wideRayCount, rayMesh.vertexCount);
            Assert.Equal(wideXlineCount, xlineMesh.vertexCount);
            Assert.Equal(
                (int)rayMesh.vertexCount,
                scene.Vertices.Skip(rayMesh.vertexOffset).Take((int)rayMesh.vertexCount)
                    .Select(vertex => vertex.Position.X).Distinct().Count());

            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void UnchangedFrustumSkipsPatternedInfiniteLineRegeneration()
    {
        var path = Save(document =>
        {
            var dot = new DxfLineType(
                "CACHE_DOT",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(0),
                    new DxfTestLineTypeSegment(-5)
                });
            document.LineTypes.Add(dot);
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(1, 0, 0)));
            document.Entities.Add(new Ray(new XYZ(0, 0, 0), new XYZ(1, 0, 0)) { LineType = dot });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var rayMesh = Assert.Single(
                scene.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.InfiniteLine is { BothDirections: false } &&
                        mesh.primitiveType == GeometryPrimitive.Points);

            var changed = new List<GpuMesh>();
            var view = new ViewFrustum(OpenTkAdapter.FromOpenTk(OpenTK.Mathematics.Matrix4.CreateOrthographicOffCenter(
                100, 120, -5, 5, -20, 20)));
            scene.UpdateInfiniteLineGeometry(view, changed);
            Assert.Contains(changed, mesh => ReferenceEquals(mesh, rayMesh));
            Assert.Equal(5u, rayMesh.vertexCount);
            var firstXs = scene.Vertices.Skip(rayMesh.vertexOffset).Take((int)rayMesh.vertexCount)
                .Select(vertex => vertex.Position.X).OrderBy(x => x).ToArray();

            changed.Clear();
            var second = scene.UpdateInfiniteLineGeometry(view, changed);
            Assert.Empty(changed);
            Assert.False(second.CapacityGrew);
            Assert.False(second.DrawCommandsChanged);
            Assert.Equal(5u, rayMesh.vertexCount);
            var secondXs = scene.Vertices.Skip(rayMesh.vertexOffset).Take((int)rayMesh.vertexCount)
                .Select(vertex => vertex.Position.X).OrderBy(x => x).ToArray();
            Assert.Equal(firstXs, secondXs);

            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void InfiniteLinetypeCollectorsContinuePastOneHundredThousandCycles()
    {
        var path = Save(document =>
        {
            var dot = new DxfLineType(
                "DOT_OVER_100K",
                [new DxfTestLineTypeSegment(0), new DxfTestLineTypeSegment(-0.001)]);
            var dash = new DxfLineType(
                "DASH_OVER_100K",
                [new DxfTestLineTypeSegment(0.0005), new DxfTestLineTypeSegment(-0.0005)]);
            var wideDot = new DxfLineType(
                "WIDE_DOT_OVER_100K",
                [new DxfTestLineTypeSegment(0), new DxfTestLineTypeSegment(-0.001)]);
            document.LineTypes.Add(dot);
            document.LineTypes.Add(dash);
            document.LineTypes.Add(wideDot);
            document.Entities.Add(new Line(new XYZ(-1, -1, 0), new XYZ(1, 11, 0)));
            document.Entities.Add(new XLine(new XYZ(0, 0, 0), new XYZ(1, 0, 0)) { LineType = dot });
            document.Entities.Add(new XLine(new XYZ(0, 10, 0), new XYZ(1, 0, 0)) { LineType = dash });
            document.Entities.Add(new DxfTestPolyline2D(
                [
                    new DxfTestPolyline2DVertex(0, 5) { StartWidth = 2, EndWidth = 2 },
                    new DxfTestPolyline2DVertex(100.1, 5)
                ])
            {
                LineType = wideDot
            });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var meshes = scene.Layers.SelectMany(layer => layer.Drawables).ToArray();
            var dotXLine = Assert.Single(meshes, mesh =>
                mesh.InfiniteLine is { BothDirections: true } &&
                mesh.primitiveType == GeometryPrimitive.Points &&
                Math.Abs(mesh.InfiniteLine.Value.Origin.Y) < 1e-4f);
            var dashXLine = Assert.Single(meshes, mesh =>
                mesh.InfiniteLine is { BothDirections: true } &&
                mesh.primitiveType == GeometryPrimitive.Lines);
            var wideDots = Assert.Single(meshes, mesh =>
                !mesh.InfiniteLine.HasValue &&
                mesh.primitiveType == GeometryPrimitive.Points);

            var view = new ViewFrustum(OpenTkAdapter.FromOpenTk(OpenTK.Mathematics.Matrix4.CreateOrthographicOffCenter(
                -1, 100, -2, 12, -20, 20)));
            scene.UpdateInfiniteLineGeometry(view, []);

            // The clipped interval contains more than 100,000 periods. The endpoint counts follow
            // [0,-0.001] and [+0.0005,-0.0005], not an arbitrary iteration ceiling.
            Assert.True(dotXLine.vertexCount > 100_000);
            Assert.True(dashXLine.vertexCount > 200_000);
            Assert.True(wideDots.vertexCount > 100_000);
            var dots = scene.Vertices.Skip(wideDots.vertexOffset).Take((int)wideDots.vertexCount)
                .Select(vertex => vertex.Position.X)
                .ToArray();
            Assert.Equal(dots.Length, dots.Distinct().Count());
            Assert.InRange(dots[^1], 100.09f, 100.11f);

            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void InfiniteLinetypeCapacityGrowsGeometricallyAcrossSmallViewChanges()
    {
        var path = Save(document =>
        {
            var dot = new DxfLineType(
                "GROW_CAPACITY_DOT",
                [new DxfTestLineTypeSegment(0), new DxfTestLineTypeSegment(-0.1)]);
            document.LineTypes.Add(dot);
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(1, 0, 0)));
            document.Entities.Add(new Ray(new XYZ(0, 0, 0), new XYZ(1, 0, 0)) { LineType = dot });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var ray = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables), mesh =>
                mesh.InfiniteLine is { BothDirections: false } &&
                mesh.primitiveType == GeometryPrimitive.Points);
            var changed = new List<GpuMesh>();

            scene.UpdateInfiniteLineGeometry(new ViewFrustum(OpenTkAdapter.FromOpenTk(
                GeometryPrimitive.Points == ray.primitiveType
                    ? OpenTK.Mathematics.Matrix4.CreateOrthographicOffCenter(0, 100, -5, 5, -20, 20)
                    : OpenTK.Mathematics.Matrix4.Identity)), changed);
            var firstCapacity = ray.InfiniteLine!.Value.ReservedVertexCount;

            scene.UpdateInfiniteLineGeometry(new ViewFrustum(OpenTkAdapter.FromOpenTk(OpenTK.Mathematics.Matrix4.CreateOrthographicOffCenter(
                0, 100.1f, -5, 5, -20, 20))), changed);
            var secondCapacity = ray.InfiniteLine!.Value.ReservedVertexCount;

            scene.UpdateInfiniteLineGeometry(new ViewFrustum(OpenTkAdapter.FromOpenTk(OpenTK.Mathematics.Matrix4.CreateOrthographicOffCenter(
                0, 100.2f, -5, 5, -20, 20))), changed);
            var thirdCapacity = ray.InfiniteLine!.Value.ReservedVertexCount;

            Assert.True(secondCapacity >= firstCapacity);
            Assert.True(secondCapacity > (int)ray.vertexCount);
            Assert.Equal(secondCapacity, thirdCapacity);

            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RayDotLinetypeRegeneratesPhaseAnchoredAtOrigin()
    {
        // DOT-like [0,-5] on a +X ray from the origin. Phase is measured from the entity origin,
        // so a view of [100,120] yields stations 100,105,110,115,120.
        var path = Save(document =>
        {
            var dot = new DxfLineType(
                "TEST_RAY_DOT",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(0),
                    new DxfTestLineTypeSegment(-5)
                });
            document.LineTypes.Add(dot);
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(1, 0, 0)));
            document.Entities.Add(new Ray(new XYZ(0, 0, 0), new XYZ(1, 0, 0)) { LineType = dot });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var rayMesh = Assert.Single(
                scene.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.InfiniteLine is { BothDirections: false } &&
                        mesh.primitiveType == GeometryPrimitive.Points);
            Assert.True(rayMesh.InfiniteLine!.Value.HasPattern);
            // Initial clip follows drawing bounds (seed Line length 1); active count grows with the view.

            var changed = new List<GpuMesh>();
            var nearView = new ViewFrustum(OpenTkAdapter.FromOpenTk(OpenTK.Mathematics.Matrix4.CreateOrthographicOffCenter(
                -1, 12, -5, 5, -20, 20)));
            scene.UpdateInfiniteLineGeometry(nearView, changed);
            Assert.Equal(3u, rayMesh.vertexCount);
            var nearDots = scene.Vertices.Skip(rayMesh.vertexOffset).Take((int)rayMesh.vertexCount)
                .Select(vertex => vertex.Position.X)
                .OrderBy(x => x)
                .ToArray();
            Assert.Equal(new[] { 0f, 5f, 10f }, nearDots);

            var farView = new ViewFrustum(OpenTkAdapter.FromOpenTk(OpenTK.Mathematics.Matrix4.CreateOrthographicOffCenter(
                100, 120, -5, 5, -20, 20)));
            scene.UpdateInfiniteLineGeometry(farView, changed);
            var farDots = scene.Vertices.Skip(rayMesh.vertexOffset).Take((int)rayMesh.vertexCount)
                .Select(vertex => vertex.Position.X)
                .Where(x => x >= 99.9f && x <= 120.1f)
                .Distinct()
                .OrderBy(x => x)
                .ToArray();
            Assert.Equal(new[] { 100f, 105f, 110f, 115f, 120f }, farDots);

            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [SkippableFact]
    public void SampleRay44FDotStationsFollowSegmentLengthsAndDirection()
    {
        TestAssets.SkipUnlessSampleAvailable();
        // External sample.dxf entity 44F: RAY on ConstructionLines (DOT),
        // LTYPE segments 0 / -6.35, $LTSCALE=1, direction (√2/2, √2/2, 0), origin (0,100,0).
        // Each period advances X and Y by 6.35/√2.
        var fixture = TestAssets.SampleDxfPath!;

        var outcome = DXFLoader.Load(fixture);
        var scene = Assert.IsType<SceneGraph>(outcome.Scene);
        try
        {
            Assert.Equal(1.0, scene.GlobalLineTypeScale, 5);
            var rayMesh = Assert.Single(
                scene.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.InfiniteLine is { BothDirections: false } pattern &&
                        mesh.primitiveType == GeometryPrimitive.Points &&
                        Math.Abs(pattern.Origin.Y - 100f) < 1e-3f);

            var period = 6.349999999999997;
            var step = (float)(period / Math.Sqrt(2.0));
            var changed = new List<GpuMesh>();
            var view = new ViewFrustum(OpenTkAdapter.FromOpenTk(OpenTK.Mathematics.Matrix4.CreateOrthographicOffCenter(
                -1, step * 3 + 1, 99, 100 + step * 3 + 1, -20, 20)));
            scene.UpdateInfiniteLineGeometry(view, changed);

            var stations = scene.Vertices.Skip(rayMesh.vertexOffset).Take((int)rayMesh.vertexCount)
                .Select(vertex => vertex.Position)
                .Where(point => point.X >= -0.1f && point.X <= step * 3 + 0.1f)
                .GroupBy(point => (MathF.Round(point.X, 3), MathF.Round(point.Y, 3)))
                .Select(group => group.First())
                .OrderBy(point => point.X)
                .ToArray();

            Assert.True(stations.Length >= 3);
            Assert.Equal(0f, stations[0].X, 3);
            Assert.Equal(100f, stations[0].Y, 3);
            Assert.Equal(step, stations[1].X, 3);
            Assert.Equal(100f + step, stations[1].Y, 3);
            Assert.Equal(step * 2, stations[2].X, 3);
            Assert.Equal(100f + step * 2, stations[2].Y, 3);
        }
        finally
        {
            scene.Dispose();
        }
    }

    [Fact]
    public void InsertScaleScalesBakedLinetypeDashLengthsWithGeometry()
    {
        // Block-local line length 20 with [5,-5], INSERT uniform scale 2 → world length 40 and
        // dash lengths 10 after the insert transform (pattern applied in block space, then scaled).
        var path = Save(document =>
        {
            var dash = new DxfLineType(
                "TEST_BLOCK_DASH",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(5),
                    new DxfTestLineTypeSegment(-5)
                });
            document.LineTypes.Add(dash);
            var block = new DxfTestBlock("DashBlock");
            block.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(20, 0, 0)) { LineType = dash });
            document.BlockRecords.Add(block);
            document.Entities.Add(new DxfTestInsert(block, XYZ.Zero) { Scale = new XYZ(2, 2, 2) });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var mesh = Assert.Single(
                scene.Layers.SelectMany(layer => layer.Drawables),
                candidate => candidate.primitiveType == GeometryPrimitive.Lines &&
                             !candidate.InfiniteLine.HasValue);
            var xs = scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount)
                .Select(vertex => vertex.Position.X).ToArray();
            Assert.Equal(new[] { 0f, 10f, 20f, 30f }, xs);

            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void EntityGroup48ScaleMultipliesLinetypePatternLengths()
    {
        // Entity LineTypeScale (DXF group 48) = 2 with $LTSCALE default 1 and [5,-5] over length 40
        // → effective [10,-10]. Expected dashes: [0,10] and [20,30].
        var path = Save(document =>
        {
            var dash = new DxfLineType(
                "TEST_ENTITY_SCALE_DASH",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(5),
                    new DxfTestLineTypeSegment(-5)
                });
            document.LineTypes.Add(dash);
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(40, 0, 0))
            {
                LineType = dash,
                LineTypeScale = 2.0
            });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var mesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables));
            var xs = scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount)
                .Select(vertex => vertex.Position.X).ToArray();
            Assert.Equal(new[] { 0f, 10f, 20f, 30f }, xs);

            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ByLayerLinetypeUsesLayerDotPatternStations()
    {
        // Entity LineType ByLayer; layer carries DOT-like [0,-5]. Stations on a 12-unit line: 0,5,10.
        var path = Save(document =>
        {
            var dot = new DxfLineType(
                "TEST_LAYER_DOT",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(0),
                    new DxfTestLineTypeSegment(-5)
                });
            document.LineTypes.Add(dot);
            var layer = new DxfLayer("DotLayer") { LineType = dot };
            document.Layers.Add(layer);
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(12, 0, 0))
            {
                Layer = layer,
                LineType = document.LineTypes[LineType.ByLayerName]
            });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var mesh = Assert.Single(
                scene.Layers.SelectMany(layer => layer.Drawables),
                candidate => candidate.primitiveType == GeometryPrimitive.Points);
            var dots = scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount)
                .Select(vertex => vertex.Position.X).ToArray();
            Assert.Equal(new[] { 0f, 5f, 10f }, dots);

            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void BlockByBlockChildInheritsInsertCustomLinetypeStationsIncludingNestedInsert()
    {
        // DXF ByBlock: while each nested INSERT is also ByBlock, walk outward to the first concrete
        // INSERT LTYPE. Child layer Continuous/DASH must not leak into baked dash stations.
        var path = Save(document =>
        {
            var insertDot = new DxfLineType(
                "INSERT_CUSTOM_DOT",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(0),
                    new DxfTestLineTypeSegment(-5)
                });
            var layerDash = new DxfLineType(
                "CHILD_LAYER_DASH",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(2),
                    new DxfTestLineTypeSegment(-2)
                });
            document.LineTypes.Add(insertDot);
            document.LineTypes.Add(layerDash);
            var childLayer = new DxfLayer("ChildLayer") { LineType = layerDash };
            document.Layers.Add(childLayer);

            var inner = new DxfTestBlock("InnerByBlock");
            inner.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(12, 0, 0))
            {
                Layer = childLayer,
                LineType = document.LineTypes[LineType.ByBlockName]
            });
            document.BlockRecords.Add(inner);

            var outer = new DxfTestBlock("OuterByBlock");
            outer.Entities.Add(new DxfTestInsert(inner, XYZ.Zero)
            {
                LineType = document.LineTypes[LineType.ByBlockName]
            });
            document.BlockRecords.Add(outer);

            document.Entities.Add(new DxfTestInsert(outer, XYZ.Zero) { LineType = insertDot });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var mesh = Assert.Single(
                scene.Layers.SelectMany(layer => layer.Drawables),
                candidate => candidate.primitiveType == GeometryPrimitive.Points &&
                             !candidate.InfiniteLine.HasValue);
            var dots = scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount)
                .Select(vertex => vertex.Position.X)
                .OrderBy(x => x)
                .ToArray();
            Assert.Equal(new[] { 0f, 5f, 10f }, dots);

            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void NestedByBlockChildFollowsNearestConcreteInsertLinetypeNotOuter()
    {
        // AutoCAD ByBlock resolves against the immediate block reference. When the middle INSERT
        // has a concrete LTYPE, the outer INSERT must not override it. Middle DOT [0,-3] over
        // length 12 → stations 0,3,6,9,12 (endpoint included: cursor <= totalLength + Epsilon).
        // Outer DOT [0,-5] would have been 0,5,10 if incorrectly inherited.
        var path = Save(document =>
        {
            var middleDot = new DxfLineType(
                "MIDDLE_DOT",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(0),
                    new DxfTestLineTypeSegment(-3)
                });
            var outerDot = new DxfLineType(
                "OUTER_DOT",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(0),
                    new DxfTestLineTypeSegment(-5)
                });
            document.LineTypes.Add(middleDot);
            document.LineTypes.Add(outerDot);

            var inner = new DxfTestBlock("InnerNearestByBlock");
            inner.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(12, 0, 0))
            {
                LineType = document.LineTypes[LineType.ByBlockName]
            });
            document.BlockRecords.Add(inner);

            var middle = new DxfTestBlock("MiddleConcreteInsert");
            middle.Entities.Add(new DxfTestInsert(inner, XYZ.Zero) { LineType = middleDot });
            document.BlockRecords.Add(middle);

            document.Entities.Add(new DxfTestInsert(middle, XYZ.Zero) { LineType = outerDot });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var mesh = Assert.Single(
                scene.Layers.SelectMany(layer => layer.Drawables),
                candidate => candidate.primitiveType == GeometryPrimitive.Points &&
                             !candidate.InfiniteLine.HasValue);
            var dots = scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount)
                .Select(vertex => vertex.Position.X)
                .OrderBy(x => x)
                .ToArray();
            Assert.Equal(new[] { 0f, 3f, 6f, 9f, 12f }, dots);

            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void NestedByBlockXLineFollowsNearestConcreteInsertLinetypeNotOuter()
    {
        // Parallel to NestedByBlockChildFollowsNearestConcreteInsertLinetypeNotOuter for XLINE:
        // AutoCAD ByBlock resolves against the immediate block reference. Middle DOT [0,-3] wins
        // over outer DOT [0,-5]. Phase is measured from the transformed origin on both sides.
        var path = Save(document =>
        {
            var middleDot = new DxfLineType(
                "MIDDLE_XLINE_DOT",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(0),
                    new DxfTestLineTypeSegment(-3)
                });
            var outerDot = new DxfLineType(
                "OUTER_XLINE_DOT",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(0),
                    new DxfTestLineTypeSegment(-5)
                });
            document.LineTypes.Add(middleDot);
            document.LineTypes.Add(outerDot);

            var inner = new DxfTestBlock("InnerNearestByBlockXLine");
            inner.Entities.Add(new XLine(new XYZ(0, 0, 0), new XYZ(1, 0, 0))
            {
                LineType = document.LineTypes[LineType.ByBlockName]
            });
            document.BlockRecords.Add(inner);

            var middle = new DxfTestBlock("MiddleConcreteInsertXLine");
            middle.Entities.Add(new DxfTestInsert(inner, XYZ.Zero) { LineType = middleDot });
            document.BlockRecords.Add(middle);

            document.Entities.Add(new Line(new XYZ(0, -1, 0), new XYZ(1, -1, 0)));
            document.Entities.Add(new DxfTestInsert(middle, XYZ.Zero) { LineType = outerDot });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var xlineMesh = Assert.Single(
                scene.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.InfiniteLine is { BothDirections: true } &&
                        mesh.primitiveType == GeometryPrimitive.Points);

            var changed = new List<GpuMesh>();
            var negativeView = new ViewFrustum(OpenTkAdapter.FromOpenTk(OpenTK.Mathematics.Matrix4.CreateOrthographicOffCenter(
                -21, -4, -5, 5, -20, 20)));
            scene.UpdateInfiniteLineGeometry(negativeView, changed);
            var negativeDots = scene.Vertices.Skip(xlineMesh.vertexOffset).Take((int)xlineMesh.vertexCount)
                .Select(vertex => vertex.Position.X)
                .Where(x => x >= -20.1f && x <= -4.9f)
                .Distinct()
                .OrderBy(x => x)
                .ToArray();
            // Middle period 3 → -18,-15,-12,-9,-6. Outer period 5 would be -20,-15,-10,-5.
            Assert.Equal(new[] { -18f, -15f, -12f, -9f, -6f }, negativeDots);

            var positiveView = new ViewFrustum(OpenTkAdapter.FromOpenTk(OpenTK.Mathematics.Matrix4.CreateOrthographicOffCenter(
                4, 21, -5, 5, -20, 20)));
            scene.UpdateInfiniteLineGeometry(positiveView, changed);
            var positiveDots = scene.Vertices.Skip(xlineMesh.vertexOffset).Take((int)xlineMesh.vertexCount)
                .Select(vertex => vertex.Position.X)
                .Where(x => x >= 4.9f && x <= 20.1f)
                .Distinct()
                .OrderBy(x => x)
                .ToArray();
            // Middle period 3 → 6,9,12,15,18. Outer period 5 would be 5,10,15,20.
            Assert.Equal(new[] { 6f, 9f, 12f, 15f, 18f }, positiveDots);

            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void BlockByBlockFillGeometryIsNotRetessellatedAsStrokePath()
    {
        // A ByBlock SOLID produces fill triangles plus topology-edge lines; a sibling ByBlock LINE
        // is the only deferred stroke. INSERT-time inheritance must pattern the line without
        // replacing the filled triangles with dash geometry.
        var path = Save(document =>
        {
            var insertDot = new DxfLineType(
                "FILL_SAFE_DOT",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(0),
                    new DxfTestLineTypeSegment(-5)
                });
            document.LineTypes.Add(insertDot);

            var block = new DxfTestBlock("ByBlockFillAndStroke");
            block.Entities.Add(new Solid(
                new XYZ(0, 0, 0),
                new XYZ(4, 0, 0),
                new XYZ(0, 4, 0),
                new XYZ(4, 4, 0))
            {
                LineType = document.LineTypes[LineType.ByBlockName]
            });
            block.Entities.Add(new Line(new XYZ(0, -2, 0), new XYZ(12, -2, 0))
            {
                LineType = document.LineTypes[LineType.ByBlockName]
            });
            document.BlockRecords.Add(block);
            document.Entities.Add(new DxfTestInsert(block, XYZ.Zero) { LineType = insertDot });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);

            var fill = Assert.Single(
                scene.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.primitiveType == GeometryPrimitive.Triangles);
            Assert.True(fill.vertexCount >= 3);

            var dots = Assert.Single(
                scene.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.primitiveType == GeometryPrimitive.Points &&
                        !mesh.InfiniteLine.HasValue);
            var xs = scene.Vertices.Skip(dots.vertexOffset).Take((int)dots.vertexCount)
                .Select(vertex => vertex.Position.X)
                .OrderBy(x => x)
                .ToArray();
            Assert.Equal(new[] { 0f, 5f, 10f }, xs);

            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void BlockByBlockDeferredPathUsesChildGroup48NotInsertScale()
    {
        // Deferred paths pattern with $LTSCALE * child group 48 in block space, then apply the
        // INSERT transform. INSERT group 48 must not replace the child scale.
        // Child LineTypeScale=2, DOT [0,-5], length 25, unit INSERT → period 10 → dots 0,10,20.
        var path = Save(document =>
        {
            var insertDot = new DxfLineType(
                "CHILD48_DOT",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(0),
                    new DxfTestLineTypeSegment(-5)
                });
            document.LineTypes.Add(insertDot);

            var block = new DxfTestBlock("ChildGroup48");
            block.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(25, 0, 0))
            {
                LineType = document.LineTypes[LineType.ByBlockName],
                LineTypeScale = 2.0
            });
            document.BlockRecords.Add(block);
            document.Entities.Add(new DxfTestInsert(block, XYZ.Zero)
            {
                LineType = insertDot,
                LineTypeScale = 7.0
            });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var mesh = Assert.Single(
                scene.Layers.SelectMany(layer => layer.Drawables),
                candidate => candidate.primitiveType == GeometryPrimitive.Points &&
                             !candidate.InfiniteLine.HasValue);
            var dots = scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount)
                .Select(vertex => vertex.Position.X)
                .OrderBy(x => x)
                .ToArray();
            Assert.Equal(new[] { 0f, 10f, 20f }, dots);

            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void BlockByBlockDeferredPathScalesWithInsertGeometryAfterChildGroup48()
    {
        // Same child group-48 rule, then INSERT uniform scale 2 multiplies block-space stations:
        // child scale 1, DOT [0,-5], length 25 → block dots 0,5,10,15,20,25; world 0,10,20,30,40,50.
        var path = Save(document =>
        {
            var insertDot = new DxfLineType(
                "CHILD48_SCALED_DOT",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(0),
                    new DxfTestLineTypeSegment(-5)
                });
            document.LineTypes.Add(insertDot);

            var block = new DxfTestBlock("ChildGroup48Scaled");
            block.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(25, 0, 0))
            {
                LineType = document.LineTypes[LineType.ByBlockName]
            });
            document.BlockRecords.Add(block);
            document.Entities.Add(new DxfTestInsert(block, XYZ.Zero)
            {
                LineType = insertDot,
                Scale = new XYZ(2, 2, 2)
            });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var mesh = Assert.Single(
                scene.Layers.SelectMany(layer => layer.Drawables),
                candidate => candidate.primitiveType == GeometryPrimitive.Points &&
                             !candidate.InfiniteLine.HasValue);
            var dots = scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount)
                .Select(vertex => vertex.Position.X)
                .OrderBy(x => x)
                .ToArray();
            Assert.Equal(6, dots.Length);
            for (var index = 0; index < dots.Length; index++)
                Assert.InRange(dots[index], index * 10f - 1e-3f, index * 10f + 1e-3f);

            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void BlockByBlockComplexTextLinetypeUsesPathDistanceTangentAndOffset()
    {
        // ByBlock child defers until INSERT resolves a complex text LTYPE. Symbol anchor follows
        // group-49 cumulative path distance plus DXF offset/rotation — same rules as model-space.
        // Pattern: text length 4, offset (1,2), relative rotation 0, gap -6. Period 10 on a 10-unit
        // +X line → one placement at distance 4 → block/world anchor (5,2) with unit INSERT.
        var style = new TextStyle("BLOCK_GAS_TEXT")
        {
            Filename = "simplex.shx"
        };
        var lineType = new DxfLineType("BLOCK_GAS_TEXT_LINE", Array.Empty<DxfTestLineTypeSegment>());
        lineType.AddSegment(new LineType.Segment
        {
            Flags = LineTypeShapeFlags.Text,
            Length = 4,
            Offset = new XY(1, 2),
            Rotation = 0,
            Scale = 1,
            Style = style,
            Text = "T"
        });
        lineType.AddSegment(new LineType.Segment { Length = -6 });
        var path = Save(document =>
        {
            document.TextStyles.Add(style);
            document.LineTypes.Add(lineType);

            var block = new DxfTestBlock("ByBlockComplexText");
            block.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(10, 0, 0))
            {
                LineType = document.LineTypes[LineType.ByBlockName]
            });
            document.BlockRecords.Add(block);
            document.Entities.Add(new DxfTestInsert(block, XYZ.Zero) { LineType = lineType });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var textMeshes = scene.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.primitiveType == GeometryPrimitive.Lines)
                .ToArray();
            Assert.NotEmpty(textMeshes);

            var geometry = FontLoader.GetFontGeometry("T", BundledStrokeFonts.Latin, "FangSong", 1);
            var glyphCount = geometry.ShapeLineSegments.Length / 2;
            var expectedVertices = new Vec3[glyphCount];
            for (var index = 0; index < glyphCount; index++)
            {
                var gx = geometry.ShapeLineSegments[index * 2];
                var gy = geometry.ShapeLineSegments[index * 2 + 1];
                expectedVertices[index] = new Vec3((float)(5.0 + gx), (float)(2.0 + gy), 0);
            }

            var textVertices = textMeshes.SelectMany(mesh => MeshPoints(scene, mesh)).ToArray();
            Assert.Equal(expectedVertices.Length, textVertices.Length);
            for (var index = 0; index < expectedVertices.Length; index++)
            {
                Assert.True(Math.Abs(expectedVertices[index].X - textVertices[index].X) < 1e-4f,
                    $"index {index}: expected {expectedVertices[index]}, got {textVertices[index]}");
                Assert.InRange(Math.Abs(expectedVertices[index].Y - textVertices[index].Y), 0, 1e-4f);
            }

            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void LayerZeroByLayerBlockChildAdoptsInsertLayerCustomLinetypeStations()
    {
        // Layer-0 ByLayer children adopt the INSERT layer (DXF block layer-0 rule). Layer 0's own
        // pattern must not remain after the INSERT places the block on another layer.
        var path = Save(document =>
        {
            var layer0Dot = new DxfLineType(
                "LAYER0_DOT",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(0),
                    new DxfTestLineTypeSegment(-3)
                });
            var insertLayerDot = new DxfLineType(
                "INSERT_LAYER_DOT",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(0),
                    new DxfTestLineTypeSegment(-5)
                });
            document.LineTypes.Add(layer0Dot);
            document.LineTypes.Add(insertLayerDot);
            document.Layers["0"].LineType = layer0Dot;
            var insertLayer = new DxfLayer("InsertDotLayer") { LineType = insertLayerDot };
            document.Layers.Add(insertLayer);

            var block = new DxfTestBlock("Layer0ByLayer");
            block.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(12, 0, 0))
            {
                Layer = document.Layers["0"],
                LineType = document.LineTypes[LineType.ByLayerName]
            });
            document.BlockRecords.Add(block);
            document.Entities.Add(new DxfTestInsert(block, XYZ.Zero) { Layer = insertLayer });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var mesh = Assert.Single(
                scene.Layers.SelectMany(layer => layer.Drawables),
                candidate => candidate.primitiveType == GeometryPrimitive.Points &&
                             !candidate.InfiniteLine.HasValue);
            var dots = scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount)
                .Select(vertex => vertex.Position.X)
                .OrderBy(x => x)
                .ToArray();
            Assert.Equal(new[] { 0f, 5f, 10f }, dots);

            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void NestedLayerZeroByLayerRayFollowsNearestNamedInsertLayerLinetypeNotOuter()
    {
        // Layer-0 ByLayer adopts the nearest INSERT that places the piece on a named layer.
        // Middle InsertDotLayer [0,-3] must win over outer OuterDotLayer [0,-5]; layer 0's own
        // pattern must not remain either.
        var path = Save(document =>
        {
            var layer0Dot = new DxfLineType(
                "NESTED_LAYER0_DOT",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(0),
                    new DxfTestLineTypeSegment(-7)
                });
            var middleLayerDot = new DxfLineType(
                "MIDDLE_LAYER_DOT",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(0),
                    new DxfTestLineTypeSegment(-3)
                });
            var outerLayerDot = new DxfLineType(
                "OUTER_LAYER_DOT",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(0),
                    new DxfTestLineTypeSegment(-5)
                });
            document.LineTypes.Add(layer0Dot);
            document.LineTypes.Add(middleLayerDot);
            document.LineTypes.Add(outerLayerDot);
            document.Layers["0"].LineType = layer0Dot;
            var middleLayer = new DxfLayer("MiddleDotLayer") { LineType = middleLayerDot };
            var outerLayer = new DxfLayer("OuterDotLayer") { LineType = outerLayerDot };
            document.Layers.Add(middleLayer);
            document.Layers.Add(outerLayer);

            var inner = new DxfTestBlock("InnerLayer0ByLayerRay");
            inner.Entities.Add(new Ray(new XYZ(0, 0, 0), new XYZ(1, 0, 0))
            {
                Layer = document.Layers["0"],
                LineType = document.LineTypes[LineType.ByLayerName]
            });
            document.BlockRecords.Add(inner);

            var middle = new DxfTestBlock("MiddleNamedLayerInsertRay");
            middle.Entities.Add(new DxfTestInsert(inner, XYZ.Zero) { Layer = middleLayer });
            document.BlockRecords.Add(middle);

            document.Entities.Add(new Line(new XYZ(0, -1, 0), new XYZ(1, -1, 0)));
            document.Entities.Add(new DxfTestInsert(middle, XYZ.Zero) { Layer = outerLayer });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var rayMesh = Assert.Single(
                scene.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.InfiniteLine is { BothDirections: false } &&
                        mesh.primitiveType == GeometryPrimitive.Points);
            Assert.True(rayMesh.InfiniteLine!.Value.HasPattern);

            var changed = new List<GpuMesh>();
            var view = new ViewFrustum(OpenTkAdapter.FromOpenTk(OpenTK.Mathematics.Matrix4.CreateOrthographicOffCenter(
                -1, 21, -5, 5, -20, 20)));
            scene.UpdateInfiniteLineGeometry(view, changed);
            var dots = scene.Vertices.Skip(rayMesh.vertexOffset).Take((int)rayMesh.vertexCount)
                .Select(vertex => vertex.Position.X)
                .Where(x => x >= -0.1f && x <= 20.1f)
                .Distinct()
                .OrderBy(x => x)
                .ToArray();
            // Middle named-layer period 3 → 0,3,6,9,12,15,18. Outer period 5 would be 0,5,10,15,20.
            Assert.Equal(new[] { 0f, 3f, 6f, 9f, 12f, 15f, 18f }, dots);

            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ScaledBlockRayDotLinetypeUsesDirectionalInsertScale()
    {
        // Block-local DOT [0,-5] on +X ray; INSERT uniform scale 2 multiplies group-49 distances
        // (same as finite block-space patterning then transform). View [0,20] → stations 0,10,20.
        var path = Save(document =>
        {
            var dot = new DxfLineType(
                "BLOCK_RAY_DOT",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(0),
                    new DxfTestLineTypeSegment(-5)
                });
            document.LineTypes.Add(dot);
            var block = new DxfTestBlock("ScaledRayDot");
            block.Entities.Add(new Ray(new XYZ(0, 0, 0), new XYZ(1, 0, 0)) { LineType = dot });
            document.BlockRecords.Add(block);
            document.Entities.Add(new Line(new XYZ(0, -1, 0), new XYZ(1, -1, 0)));
            document.Entities.Add(new DxfTestInsert(block, XYZ.Zero) { Scale = new XYZ(2, 2, 2) });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var rayMesh = Assert.Single(
                scene.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.InfiniteLine is { BothDirections: false } &&
                        mesh.primitiveType == GeometryPrimitive.Points);
            Assert.True(rayMesh.InfiniteLine!.Value.HasPattern);

            var changed = new List<GpuMesh>();
            var view = new ViewFrustum(OpenTkAdapter.FromOpenTk(OpenTK.Mathematics.Matrix4.CreateOrthographicOffCenter(
                -1, 21, -5, 5, -20, 20)));
            scene.UpdateInfiniteLineGeometry(view, changed);
            var dots = scene.Vertices.Skip(rayMesh.vertexOffset).Take((int)rayMesh.vertexCount)
                .Select(vertex => vertex.Position.X)
                .Where(x => x >= -0.1f && x <= 20.1f)
                .Distinct()
                .OrderBy(x => x)
                .ToArray();
            Assert.Equal(new[] { 0f, 10f, 20f }, dots);

            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void PatternedBlockXLineRetainsPhaseOnBothSidesOfOriginAcrossViewChanges()
    {
        // XLINE DOT [0,-5] through the origin: phase is measured from the transformed origin, so
        // views on -X and +X both land on the same 5-unit lattice.
        var path = Save(document =>
        {
            var dot = new DxfLineType(
                "BLOCK_XLINE_DOT",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(0),
                    new DxfTestLineTypeSegment(-5)
                });
            document.LineTypes.Add(dot);
            var block = new DxfTestBlock("PatternedXLine");
            block.Entities.Add(new XLine(new XYZ(0, 0, 0), new XYZ(1, 0, 0)) { LineType = dot });
            document.BlockRecords.Add(block);
            document.Entities.Add(new Line(new XYZ(0, -1, 0), new XYZ(1, -1, 0)));
            document.Entities.Add(new DxfTestInsert(block, XYZ.Zero));
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var xlineMesh = Assert.Single(
                scene.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.InfiniteLine is { BothDirections: true } &&
                        mesh.primitiveType == GeometryPrimitive.Points);

            var changed = new List<GpuMesh>();
            var negativeView = new ViewFrustum(OpenTkAdapter.FromOpenTk(OpenTK.Mathematics.Matrix4.CreateOrthographicOffCenter(
                -21, -4, -5, 5, -20, 20)));
            scene.UpdateInfiniteLineGeometry(negativeView, changed);
            var negativeDots = scene.Vertices.Skip(xlineMesh.vertexOffset).Take((int)xlineMesh.vertexCount)
                .Select(vertex => vertex.Position.X)
                .Where(x => x >= -20.1f && x <= -4.9f)
                .Distinct()
                .OrderBy(x => x)
                .ToArray();
            Assert.Equal(new[] { -20f, -15f, -10f, -5f }, negativeDots);

            var positiveView = new ViewFrustum(OpenTkAdapter.FromOpenTk(OpenTK.Mathematics.Matrix4.CreateOrthographicOffCenter(
                4, 21, -5, 5, -20, 20)));
            scene.UpdateInfiniteLineGeometry(positiveView, changed);
            var positiveDots = scene.Vertices.Skip(xlineMesh.vertexOffset).Take((int)xlineMesh.vertexCount)
                .Select(vertex => vertex.Position.X)
                .Where(x => x >= 4.9f && x <= 20.1f)
                .Distinct()
                .OrderBy(x => x)
                .ToArray();
            Assert.Equal(new[] { 5f, 10f, 15f, 20f }, positiveDots);

            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MissingShxComplexLinetypeKeepsBlankSlotAndDashPhase()
    {
        // Pattern [+2, missing SHX length 4, -2]: period stays 8. Unavailable shape leaves a blank
        // slot; dashes remain [0,2], [8,10] — not rephased as if the shape length were filtered out.
        var style = new TextStyle("MISSING_SHAPE_STYLE")
        {
            Filename = "definitely-missing-linetype-shapes.shx"
        };
        var lineType = new DxfLineType("MISSING_SHX_PHASE", Array.Empty<DxfTestLineTypeSegment>());
        lineType.AddSegment(new LineType.Segment { Length = 2 });
        lineType.AddSegment(new LineType.Segment
        {
            Flags = LineTypeShapeFlags.Shape,
            Length = 4,
            ShapeNumber = 1234,
            Scale = 1,
            Style = style
        });
        lineType.AddSegment(new LineType.Segment { Length = -2 });
        var path = Save(document =>
        {
            document.TextStyles.Add(style);
            document.LineTypes.Add(lineType);
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(16, 0, 0)) { LineType = lineType });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            Assert.Equal(DxfLoadStatus.PartialSuccess, outcome.Result.Status);
            Assert.Contains(outcome.Result.Issues, issue =>
                issue.Kind == DxfLoadIssueKind.MissingExternalResource &&
                issue.Message.Contains("MISSING_SHX_PHASE", StringComparison.OrdinalIgnoreCase) &&
                issue.Message.Contains("shape symbols were omitted", StringComparison.OrdinalIgnoreCase));

            var dashMesh = Assert.Single(
                scene.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.primitiveType == GeometryPrimitive.Lines);
            var xs = scene.Vertices.Skip(dashMesh.vertexOffset).Take((int)dashMesh.vertexCount)
                .Select(vertex => vertex.Position.X)
                .ToArray();
            Assert.Equal(new[] { 0f, 2f, 8f, 10f }, xs);
            Assert.DoesNotContain(
                scene.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.primitiveType == GeometryPrimitive.LineStrip &&
                        mesh.vertexCount >= 2);

            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ComplexLinetypeTextOnPolylineUsesPathDistanceTangentAndOffset()
    {
        // Two-leg path (0,0)-(10,0)-(10,10). Text segment length 4 with offset (1,2) and relative
        // rotation 0: anchor is sampled at cumulative distance 4 (end of the text slot) on the first
        // leg, then offset along local tangent/side — not a screen-space guess.
        var style = new TextStyle("PLINE_GAS_TEXT")
        {
            Filename = "simplex.shx"
        };
        var lineType = new DxfLineType("PLINE_GAS_TEXT_LINE", Array.Empty<DxfTestLineTypeSegment>());
        lineType.AddSegment(new LineType.Segment
        {
            Flags = LineTypeShapeFlags.Text,
            Length = 4,
            Offset = new XY(1, 2),
            Rotation = 0,
            Scale = 1,
            Style = style,
            Text = "T"
        });
        lineType.AddSegment(new LineType.Segment { Length = -6 });
        var path = Save(document =>
        {
            document.TextStyles.Add(style);
            document.LineTypes.Add(lineType);
            document.Entities.Add(new DxfTestPolyline2D(
                [
                    new DxfTestPolyline2DVertex(0, 0),
                    new DxfTestPolyline2DVertex(10, 0),
                    new DxfTestPolyline2DVertex(10, 10)
                ],
                isClosed: false)
            {
                LineType = lineType
            });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var textMeshes = scene.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.primitiveType == GeometryPrimitive.Lines)
                .ToArray();
            Assert.NotEmpty(textMeshes);

            // Period = 10 on path length 20 → placements at cumulative distances 4 and 14.
            // d=4 on leg1: point (4,0), tangent (+X), side = Z×tangent = +Y → anchor (5,2).
            // d=14 on leg2: point (10,4), tangent (+Y), side = Z×tangent = -X → anchor (8,5).
            var geometry = FontLoader.GetFontGeometry("T", BundledStrokeFonts.Latin, "FangSong", 1);
            var glyphCount = geometry.ShapeLineSegments.Length / 2;
            var expectedVertices = new Vec3[glyphCount * 2];
            for (var index = 0; index < glyphCount; index++)
            {
                var gx = geometry.ShapeLineSegments[index * 2];
                var gy = geometry.ShapeLineSegments[index * 2 + 1];
                expectedVertices[index] = new Vec3((float)(5.0 + gx), (float)(2.0 + gy), 0);
                // Second placement: local +X is world +Y, local +Y is world -X.
                expectedVertices[glyphCount + index] = new Vec3(
                    (float)(8.0 - gy),
                    (float)(5.0 + gx),
                    0);
            }

            var textVertices = textMeshes.SelectMany(mesh => MeshPoints(scene, mesh)).ToArray();
            Assert.Equal(expectedVertices.Length, textVertices.Length);
            for (var index = 0; index < expectedVertices.Length; index++)
            {
                Assert.True(Math.Abs(expectedVertices[index].X - textVertices[index].X) < 1e-4f,
                    $"index {index}: expected {expectedVertices[index]}, got {textVertices[index]}");
                Assert.InRange(Math.Abs(expectedVertices[index].Y - textVertices[index].Y), 0, 1e-4f);
            }

            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false, 60.0)]
    [InlineData(true, 15.0)]
    public void ComplexLinetypeTextSegmentCreatesTextGeometry(bool rotationIsAbsolute, double expectedRotation)
    {
        var style = new TextStyle("TEST_GAS_TEXT")
        {
            Filename = "simplex.shx"
        };
        var lineType = new DxfLineType("TEST_GAS_TEXT_LINE", Array.Empty<DxfTestLineTypeSegment>());
        lineType.AddSegment(new LineType.Segment
        {
            Flags = rotationIsAbsolute
                ? LineTypeShapeFlags.Text | LineTypeShapeFlags.RotationIsAbsolute
                : LineTypeShapeFlags.Text,
            Length = 4,
            Offset = new XY(1, 2),
            Rotation = 15 * Math.PI / 180.0,
            Scale = 2,
            Style = style,
            Text = "GAS"
        });
        lineType.AddSegment(new LineType.Segment { Length = -10 });
        const double lineLength = 12;
        var diagonal = lineLength / Math.Sqrt(2);
        var line = new Line(new XYZ(0, 0, 0), new XYZ(diagonal, diagonal, 0))
        {
            LineType = lineType,
            LineTypeScale = 1.5
        };
        var path = Save(document =>
        {
            document.TextStyles.Add(style);
            document.LineTypes.Add(lineType);
            document.Entities.Add(line);
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var textMeshes = scene.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.primitiveType == GeometryPrimitive.Lines)
                .ToArray();

            Assert.NotEmpty(textMeshes);
            Assert.All(textMeshes, mesh => Assert.Equal(
                CadViewer3D.Mathematics.LineType.Continuous,
                mesh.RenderState.AssignedLineType));
            var textVertices = textMeshes.SelectMany(mesh => MeshPoints(scene, mesh)).ToArray();
            var geometry = FontLoader.GetFontGeometry("GAS", BundledStrokeFonts.Latin, "FangSong", 3);
            var direction = Math.Sqrt(0.5);
            var anchorX = direction * 7.5 - direction * 3;
            var anchorY = direction * 7.5 + direction * 3;
            var radians = expectedRotation * Math.PI / 180.0;
            var cosine = Math.Cos(radians);
            var sine = Math.Sin(radians);
            var expectedVertices = new Vec3[geometry.ShapeLineSegments.Length / 2];
            for (var index = 0; index < expectedVertices.Length; index++)
            {
                var x = geometry.ShapeLineSegments[index * 2];
                var y = geometry.ShapeLineSegments[index * 2 + 1];
                expectedVertices[index] = new Vec3(
                    (float)(anchorX + x * cosine - y * sine),
                    (float)(anchorY + x * sine + y * cosine),
                    0);
            }

            Assert.Equal(expectedVertices.Length, textVertices.Length);
            for (var index = 0; index < expectedVertices.Length; index++)
            {
                Assert.True(Math.Abs(expectedVertices[index].X - textVertices[index].X) < 1e-4f,
                    $"index {index}: expected {expectedVertices[index]}, got {textVertices[index]}");
                Assert.InRange(Math.Abs(expectedVertices[index].Y - textVertices[index].Y), 0, 1e-4f);
                Assert.Equal(expectedVertices[index].Z, textVertices[index].Z);
            }
            Assert.DoesNotContain(outcome.Result.Issues, issue =>
                issue.Kind == DxfLoadIssueKind.StyleDegraded && issue.Message.Contains("text segments", StringComparison.OrdinalIgnoreCase));

            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void EntityTransparencyIsPreservedInPackedVertexStyle()
    {
        var path = Save(document =>
        {
            var line = new Line(new XYZ(0, 0, 0), new XYZ(10, 0, 0))
            {
                Transparency = new Transparency(50)
            };
            document.Entities.Add(line);
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            var instance = Assert.Single(outcome.Scene!.InstanceAttributes);
            Assert.Equal(128, (int)(instance.Color >> 24));
            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void LayerTransparencyAppliesToByLayerEntityColor()
    {
        var path = Save(document =>
        {
            var layer = new DxfTestLayer("HalfTransparent")
            {
                Transparency = new Transparency(50)
            };
            document.Layers.Add(layer);
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(10, 0, 0)) { Layer = layer });
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            var instance = Assert.Single(outcome.Scene!.InstanceAttributes);
            Assert.Equal(128, (int)(instance.Color >> 24));
            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void FrozenAndInvisibleLayersRetainTheirVisibilityState()
    {
        var path = Save(document =>
        {
            var frozen = new DxfTestLayer("Frozen") { IsFrozen = true };
            var invisible = new DxfTestLayer("Invisible") { IsVisible = false };
            document.Layers.Add(frozen);
            document.Layers.Add(invisible);
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(1, 0, 0)) { Layer = frozen });
            document.Entities.Add(new Line(new XYZ(10, 0, 0), new XYZ(11, 0, 0)) { Layer = invisible });
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.True(outcome.Scene!.Layers.Single(layer => layer.Name == "Frozen").Frozen);
            Assert.False(outcome.Scene.Layers.Single(layer => layer.Name == "Invisible").Enable);
            Assert.Contains(outcome.Scene.Layers.SelectMany(layer => layer.Drawables), mesh => mesh.vertexCount == 2);
            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void InvisibleEntityIsOmittedWithoutDiagnostic()
    {
        var path = Save(document =>
        {
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(10, 0, 0)) { IsInvisible = true });
            document.Entities.Add(new Line(new XYZ(0, 5, 0), new XYZ(10, 5, 0)));
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            using var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Empty(outcome.Result.Issues);
            Assert.Equal(1, outcome.Result.LoadedEntityCount);
            Assert.Equal(1, outcome.Result.SkippedEntityCount);
            var mesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables));
            Assert.Equal(2u, mesh.vertexCount);
            Assert.All(scene.Vertices.Skip((int)mesh.vertexOffset).Take((int)mesh.vertexCount),
                vertex => Assert.Equal(5f, vertex.Position.Y));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [SkippableTheory]
    [InlineData("mtext_columns_R2000.dxf", 1, 3, 20.0, 1.0)]
    [InlineData("mtext_columns_R2007.dxf", 2, 3, 20.0, 1.0)]
    [InlineData("mtext_columns_R2018.dxf", 2, 3, 20.0, 1.0)]
    public void MTextColumnsAreReadFromEmbeddedObjectsAndLegacyXDataIsRetained(
        string fileName,
        int expectedColumnType,
        int expectedColumnCount,
        double expectedWidth,
        double expectedGutter)
    {
        TestAssets.SkipUnlessAvailable();
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, fileName);
        var document = DxfReader.Read(path);
        Assert.NotNull(document);

        var entities = document!.Entities.OfType<ACadSharp.Entities.MText>().ToArray();
        if (fileName == "mtext_columns_R2018.dxf")
        {
            var layouts = entities.Select(entity => entity.ColumnData).ToArray();
            Assert.Contains(layouts, layout => (int)layout.ColumnType == expectedColumnType && layout.ColumnCount == expectedColumnCount);
            Assert.Contains(layouts, layout => layout.ColumnType == ACadSharp.Entities.ColumnType.StaticColumns && layout.ColumnCount == 3 && layout.Heights.Count == 0);
            Assert.Contains(layouts, layout =>
                Math.Abs(layout.Width - expectedWidth) < 1e-6 &&
                Math.Abs(layout.Gutter - expectedGutter) < 1e-6);
            Assert.Contains(layouts, layout => layout.Heights.Count == 3);
            return;
        }

        Assert.Contains(entities, entity =>
            entity.ExtendedData.TryGet("ACAD", out var data) &&
            data.Records.OfType<ExtendedDataString>().Any(record =>
                record.Value == "ACAD_MTEXT_COLUMN_INFO_BEGIN"));
    }

    [SkippableFact]
    public void LegacyLinkedColumnMTextMergesChildColumnsAndEliminatesUnsupportedPlaceholderEntities()
    {
        TestAssets.SkipUnlessAvailable();
        var examples = TestAssets.ExamplesDxfDirectory!;

        foreach (var fileName in new[] { "mtext_columns_R2000.dxf", "mtext_columns_R2007.dxf", "columns_R2007.dxf" })
        {
            var outcome = DXFLoader.Load(Path.Combine(examples, fileName));
            using var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            Assert.Equal(0, outcome.Result.SkippedEntityCount);
            Assert.DoesNotContain(outcome.Result.Issues, issue => issue.Kind == DxfLoadIssueKind.UnsupportedEntity);
            Assert.DoesNotContain(outcome.Result.Issues, issue =>
                issue.Message.Contains("embedded column layout was unavailable", StringComparison.OrdinalIgnoreCase));

            if (fileName == "mtext_columns_R2000.dxf")
            {
                var primaryStatic = Assert.Single(scene.Entities, entity => entity.Handle == "2D");
                var staticVertices = scene.Layers.SelectMany(layer => layer.Drawables)
                    .SelectMany(mesh => mesh.EntityRanges
                        .Where(range => ReferenceEquals(range.Entity, primaryStatic))
                        .SelectMany(range => scene.Vertices.Skip(mesh.vertexOffset + (int)range.FirstVertex)
                            .Take((int)range.VertexCount)
                            .Select(vertex => vertex.Position)))
                    .ToArray();
                Assert.Contains(staticVertices, p => p.X >= 0f && p.X < 20f);
                Assert.Contains(staticVertices, p => p.X >= 21f && p.X < 41f);
                Assert.Contains(staticVertices, p => p.X >= 42f && p.X < 62f);
                Assert.DoesNotContain(scene.Layers.SelectMany(layer => layer.Drawables)
                    .SelectMany(mesh => mesh.EntityRanges),
                    range => range.Entity.Handle is "2E" or "2F" or "31" or "32" or "34" or "35");
            }
        }

        var col2007 = DXFLoader.Load(Path.Combine(examples, "columns_R2007.dxf"));
        var col2018 = DXFLoader.Load(Path.Combine(examples, "columns_R2018.dxf"));
        using (col2007.Scene)
        using (col2018.Scene)
        {
            Assert.Equal(col2018.Result.Issues.Count, col2007.Result.Issues.Count);
            Assert.Equal(0, col2007.Result.SkippedEntityCount);
            Assert.Equal(0, col2018.Result.SkippedEntityCount);
        }
    }

    [Fact]
    public void MTextRichInlineFormattingWorksInsideMultiColumnLayout()
    {
        var path = Save(document =>
        {
            document.Header.Version = ACadVersion.AC1032;
            var style = new DxfTestTextStyle("ArialStyle", "arial.ttf");
            var mtext = new ACadSharp.Entities.MText(@"{\C1;\LFirst col\l}\N{\C5;Second col}")
            {
                Style = style,
                InsertPoint = new XYZ(0, 30, 0),
                Height = 2.5,
                RectangleWidth = 45,
                RectangleHeight = 30,
                AttachmentPoint = ACadSharp.Entities.AttachmentPointType.TopLeft
            };
            mtext.ColumnData.ColumnType = ACadSharp.Entities.ColumnType.StaticColumns;
            mtext.ColumnData.ColumnCount = 2;
            mtext.ColumnData.Width = 20;
            mtext.ColumnData.Gutter = 5;
            document.Entities.Add(mtext);
        });
        try
        {
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Empty(outcome.Result.Issues);

            uint PackAci(short index)
            {
                var c = AciColor.FromCadIndex(index).ToColor();
                return 0xFF000000u | ((uint)c.B << 16) | ((uint)c.G << 8) | c.R;
            }
            var red = PackAci(1);
            var blue = PackAci(5);

            var redTriangles = scene.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.primitiveType == GeometryPrimitive.Triangles &&
                               scene.InstanceAttributes[(int)mesh.firstInstance].Color == red)
                .SelectMany(mesh => scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount))
                .Select(v => v.Position)
                .ToArray();
            var blueTriangles = scene.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.primitiveType == GeometryPrimitive.Triangles &&
                               scene.InstanceAttributes[(int)mesh.firstInstance].Color == blue)
                .SelectMany(mesh => scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount))
                .Select(v => v.Position)
                .ToArray();
            var redUnderline = scene.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.primitiveType == GeometryPrimitive.Lines &&
                               scene.InstanceAttributes[(int)mesh.firstInstance].Color == red)
                .SelectMany(mesh => scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount))
                .Select(v => v.Position)
                .ToArray();

            Assert.NotEmpty(redTriangles);
            Assert.All(redTriangles, p => Assert.True(p.X < 20f));
            Assert.Equal(2, redUnderline.Length);
            Assert.All(redUnderline, p => Assert.True(p.X < 20f));
            Assert.NotEmpty(blueTriangles);
            Assert.All(blueTriangles, p => Assert.True(p.X >= 25f));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void MTextStaticAndAutoHeightColumnCountsRoundTripAndRespectLineCapacity()
    {
        var path = Save(document =>
        {
            document.Header.Version = ACadVersion.AC1032;

            var staticColumns = new ACadSharp.Entities.MText(@"Line 1\PLine 2\PLine 3\PLine 4")
            {
                InsertPoint = new XYZ(0, 100, 0),
                Height = 2.5,
                RectangleWidth = 80,
                RectangleHeight = 7.088535886340386
            };
            staticColumns.ColumnData.ColumnType = ACadSharp.Entities.ColumnType.StaticColumns;
            staticColumns.ColumnData.ColumnCount = 3;
            staticColumns.ColumnData.Width = 23.0;
            staticColumns.ColumnData.Gutter = 5.0;
            document.Entities.Add(staticColumns);

            var shortReversedColumns = new ACadSharp.Entities.MText(@"A\PB\PC")
            {
                InsertPoint = new XYZ(0, 50, 0),
                Height = 2.5,
                RectangleWidth = 50,
                RectangleHeight = 1.0
            };
            shortReversedColumns.ColumnData.ColumnType = ACadSharp.Entities.ColumnType.DynamicColumns;
            shortReversedColumns.ColumnData.ColumnCount = 3;
            shortReversedColumns.ColumnData.Width = 10.0;
            shortReversedColumns.ColumnData.Gutter = 2.0;
            shortReversedColumns.ColumnData.AutoHeight = true;
            shortReversedColumns.ColumnData.FlowReversed = true;
            document.Entities.Add(shortReversedColumns);
        });

        try
        {
            var roundTripped = DxfReader.Read(path);
            Assert.NotNull(roundTripped);
            var mtexts = roundTripped!.Entities.OfType<ACadSharp.Entities.MText>().ToArray();
            Assert.Equal(2, mtexts.Length);
            Assert.Equal(3, mtexts[0].ColumnData.ColumnCount);
            Assert.Empty(mtexts[0].ColumnData.Heights);
            Assert.Equal(3, mtexts[1].ColumnData.ColumnCount);
            Assert.True(mtexts[1].ColumnData.AutoHeight);
            Assert.Empty(mtexts[1].ColumnData.Heights);

            var outcome = DXFLoader.Load(path);
            try
            {
                Assert.NotNull(outcome.Scene);
                var entities = outcome.Scene!.Entities.ToArray();
                Assert.Equal(2, entities.Length);

                // Static columns: 2 lines fit in 7.0885 height (2.5 + 4.1667 = 6.6667 <= 7.0885),
                // so Line 1 & 2 stay in column 0 (x ~ 0) and Line 3 & 4 flow into column 1 (x ~ 28).
                var staticRanges = outcome.Scene.Layers.SelectMany(layer => layer.Drawables)
                    .SelectMany(mesh => mesh.EntityRanges
                        .Where(range => ReferenceEquals(range.Entity, entities[0]))
                        .Select(range => outcome.Scene.Vertices.Skip(mesh.vertexOffset + (int)range.FirstVertex)
                            .Take((int)range.VertexCount)
                            .Select(vertex => vertex.Position)
                            .ToArray()))
                    .Where(vertices => vertices.Length > 0)
                    .ToArray();
                Assert.Equal(4, staticRanges.Length);
                Assert.Equal(2, staticRanges.Count(vertices => vertices.Min(point => point.X) < 5f));
                Assert.Equal(2, staticRanges.Count(vertices => vertices.Min(point => point.X) > 25f && vertices.Min(point => point.X) < 35f));

                // Short reversed columns (height 1.0 < textHeight 2.5): capacity clamps to 1 line per column,
                // and FlowReversed places A in the rightmost column (x ~ 24), B in middle (x ~ 12), C in leftmost (x ~ 0).
                var reversedRanges = outcome.Scene.Layers.SelectMany(layer => layer.Drawables)
                    .SelectMany(mesh => mesh.EntityRanges
                        .Where(range => ReferenceEquals(range.Entity, entities[1]))
                        .Select(range => outcome.Scene.Vertices.Skip(mesh.vertexOffset + (int)range.FirstVertex)
                            .Take((int)range.VertexCount)
                            .Select(vertex => vertex.Position)
                            .ToArray()))
                    .Where(vertices => vertices.Length > 0)
                    .Select(vertices => vertices.Min(point => point.X))
                    .ToArray();
                Assert.Equal(3, reversedRanges.Length);
                Assert.InRange(reversedRanges[0], 23.5f, 25.0f);
                Assert.InRange(reversedRanges[1], 11.5f, 13.0f);
                Assert.InRange(reversedRanges[2], -0.5f, 1.0f);
            }
            finally
            {
                outcome.Scene?.Dispose();
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void LayerZeroBlockGeometryAdoptsTheInsertLayer()
    {
        const uint red = (255u << 24) | 255u;
        const uint yellow = (255u << 24) | (255u << 8) | 255u;
        const uint blue = (255u << 24) | (255u << 16);

        var path = Save(document =>
        {
            var outer = new DxfTestLayer("Outer")
            {
                Color = new AciColor(1),
                LineWeight = LineWeightType.W100
            };
            var kept = new DxfTestLayer("Kept") { Color = new AciColor(5) };
            document.Layers.Add(outer);
            document.Layers.Add(kept);

            var block = new DxfTestBlock("AdoptLayer");
            block.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(1, 0, 0)));
            block.Entities.Add(new Line(new XYZ(0, 1, 0), new XYZ(1, 1, 0))
            {
                Color = new AciColor(2)
            });
            block.Entities.Add(new Line(new XYZ(0, 2, 0), new XYZ(1, 2, 0)) { Layer = kept });
            document.BlockRecords.Add(block);
            document.Entities.Add(new Line(new XYZ(0, 10, 0), new XYZ(1, 10, 0)));
            document.Entities.Add(new DxfTestInsert(block, new XYZ(0, 0, 0)) { Layer = outer });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = outcome.Scene;
            Assert.NotNull(scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);

            var outerLayer = scene!.Layers.Single(layer => layer.Name == "Outer");
            var keptLayer = scene.Layers.Single(layer => layer.Name == "Kept");
            var zero = scene.Layers.Single(layer => layer.Name == "0");
            Assert.Equal(2, zero.Drawables.Sum(mesh => (int)mesh.vertexCount));
            Assert.Equal(2, keptLayer.Drawables.Sum(mesh => (int)mesh.vertexCount));
            Assert.Equal(4, outerLayer.Drawables.Sum(mesh => (int)mesh.vertexCount));

            Assert.Equal(blue, ColorAt(scene, keptLayer, 2));
            Assert.Equal(red, ColorAt(scene, outerLayer, 0));
            Assert.Equal(yellow, ColorAt(scene, outerLayer, 1));

            var zeroWidth = scene.InstanceAttributes[(int)zero.Drawables[0].firstInstance].LineWidth;
            var adoptedWidth = LineWidthAt(scene, outerLayer, 0);
            Assert.True(adoptedWidth > zeroWidth);

            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void NestedLayerZeroFollowsTheFirstNamedInsertLayer()
    {
        const uint red = (255u << 24) | 255u;
        const uint green = (255u << 24) | (255u << 8);

        var path = Save(document =>
        {
            var mid = new DxfTestLayer("Mid") { Color = new AciColor(3) };
            var outer = new DxfTestLayer("Outer") { Color = new AciColor(1) };
            document.Layers.Add(mid);
            document.Layers.Add(outer);

            var hole = new DxfTestBlock("Hole");
            hole.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(1, 0, 0)));
            var through = new DxfTestBlock("Through");
            through.Entities.Add(new DxfTestInsert(hole, new XYZ(0, 0, 0)));
            var stopped = new DxfTestBlock("Stopped");
            stopped.Entities.Add(new DxfTestInsert(hole, new XYZ(0, 5, 0)) { Layer = mid });
            document.BlockRecords.Add(hole);
            document.BlockRecords.Add(through);
            document.BlockRecords.Add(stopped);
            document.Entities.Add(new DxfTestInsert(through, new XYZ(0, 0, 0)) { Layer = outer });
            document.Entities.Add(new DxfTestInsert(stopped, new XYZ(0, 0, 0)) { Layer = outer });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = outcome.Scene;
            Assert.NotNull(scene);
            Assert.Equal(red, ColorAt(scene!, scene.Layers.Single(layer => layer.Name == "Outer"), 0));
            Assert.Equal(green, ColorAt(scene, scene.Layers.Single(layer => layer.Name == "Mid"), 5));
            Assert.Equal(0, scene.Layers.Single(layer => layer.Name == "0").Drawables.Sum(mesh => (int)mesh.vertexCount));
            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ExplodedInsertAlsoAdoptsLayerZero()
    {
        const uint red = (255u << 24) | 255u;

        var path = Save(document =>
        {
            var outer = new DxfTestLayer("Outer") { Color = new AciColor(1) };
            document.Layers.Add(outer);
            var block = new DxfTestBlock("WithAttribute");
            block.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(2, 0, 0)));
            var definition = new DxfTestAttributeDefinition("TAG");
            block.Entities.Add(definition);
            document.BlockRecords.Add(block);
            var insert = new DxfTestInsert(block, new XYZ(4, 0, 0)) { Layer = outer };
            document.Entities.Add(insert);
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = outcome.Scene;
            Assert.NotNull(scene);
            Assert.Equal(1, outcome.Profile!.InsertExplodeFallbacks);
            Assert.Equal(0, scene!.Layers.Single(layer => layer.Name == "0").Drawables.Sum(mesh => (int)mesh.vertexCount));
            var line = scene.Layers.Single(layer => layer.Name == "Outer").Drawables.Single(mesh => mesh.vertexCount == 2);
            Assert.Equal(red, scene.InstanceAttributes[(int)line.firstInstance].Color);
            Assert.InRange(line.AABB.Min.X, 3.9f, 4.1f);
            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void LayerZeroRayAdoptsTheInsertLayer()
    {
        const uint red = (255u << 24) | 255u;
        var path = Save(document =>
        {
            var outer = new DxfTestLayer("Outer") { Color = new AciColor(1) };
            document.Layers.Add(outer);
            var block = new DxfTestBlock("RayAdopt");
            block.Entities.Add(new Ray(new XYZ(0, 0, 0), new XYZ(1, 0, 0)));
            document.BlockRecords.Add(block);
            document.Entities.Add(new Line(new XYZ(-5, -5, 0), new XYZ(5, 5, 0)));
            document.Entities.Add(new DxfTestInsert(block, new XYZ(0, 0, 0)) { Layer = outer });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = outcome.Scene;
            Assert.NotNull(scene);
            Assert.Equal(2, scene!.Layers.Single(layer => layer.Name == "0").Drawables.Sum(mesh => (int)mesh.vertexCount));
            var outerLayer = scene.Layers.Single(layer => layer.Name == "Outer");
            Assert.True(outerLayer.Drawables.Sum(mesh => (int)mesh.vertexCount) > 0);
            Assert.All(outerLayer.Drawables, mesh => Assert.Equal(red, scene.InstanceAttributes[(int)mesh.firstInstance].Color));
            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [SkippableFact]
    public void VisibilityExamplePlacesLayerZeroTextOnTheInsertLayer()
    {
        TestAssets.SkipUnlessAvailable();
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "visibility.dxf");
        var outcome = DXFLoader.Load(path);
        var scene = outcome.Scene;
        Assert.NotNull(scene);
        try
        {
            long Verts(string name) => scene!.Layers.Single(layer => layer.Name == name).Drawables.Sum(mesh => (long)mesh.vertexCount);
            Assert.True(Verts("Layer2") > 0);
            Assert.Equal(Verts("0"), Verts("Layer2"));
            Assert.True(Verts("Layer1") > 0);
            Assert.True(Verts("text-layer") > 0);
        }
        finally
        {
            scene!.Dispose();
        }
    }

    private static uint ColorAt(SceneGraph scene, SceneLayer layer, float y)
    {
        var mesh = layer.Drawables.Single(candidate => Math.Abs(candidate.AABB.Min.Y - y) < 0.1f);
        return scene.InstanceAttributes[(int)mesh.firstInstance].Color;
    }

    private static float LineWidthAt(SceneGraph scene, SceneLayer layer, float y)
    {
        var mesh = layer.Drawables.Single(candidate => Math.Abs(candidate.AABB.Min.Y - y) < 0.1f);
        return scene.InstanceAttributes[(int)mesh.firstInstance].LineWidth;
    }

    [Fact]
    public void ZeroLengthLinetypeFallsBackToContinuousWithAStyleDiagnostic()
    {
        var path = Save(document =>
        {
            var zeroLength = new DxfLineType(
                "ZERO_LENGTH",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(0),
                    new DxfTestLineTypeSegment(0)
                });
            document.LineTypes.Add(zeroLength);
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(10, 0, 0)) { LineType = zeroLength });
        });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            var mesh = Assert.Single(outcome.Scene!.Layers.SelectMany(layer => layer.Drawables));
            Assert.Equal(GeometryPrimitive.LineStrip, mesh.primitiveType);
            Assert.Contains(outcome.Result.Issues, issue => issue.Kind == DxfLoadIssueKind.StyleDegraded && issue.Message.Contains("zero", StringComparison.OrdinalIgnoreCase));
            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SplineFitPolyline3DUsesFittedVerticesWithoutConnectingControlPoints()
    {
        var path = Save(document =>
        {
            var polyline = new Polyline3D(
            [
                new Vertex3D(new XYZ(-1, 0, 0)) { Flags = VertexFlags.SplineFrameControlPoint },
                new Vertex3D(new XYZ(0, 0, 0)) { Flags = VertexFlags.SplineVertexFromSplineFitting },
                new Vertex3D(new XYZ(5, 10, 5)) { Flags = VertexFlags.SplineVertexFromSplineFitting },
                new Vertex3D(new XYZ(10, 0, 10)) { Flags = VertexFlags.SplineVertexFromSplineFitting },
                new Vertex3D(new XYZ(11, 0, 10)) { Flags = VertexFlags.SplineFrameControlPoint }
            ])
            {
                Flags = PolylineFlags.SplineFit
            };
            document.Entities.Add(polyline);
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var mesh = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables));
            var points = MeshPoints(scene, mesh);

            Assert.Equal(3, points.Length);
            Assert.Contains(points, point => Nearly(point, 0, 0, 0));
            Assert.Contains(points, point => Nearly(point, 5, 10, 5));
            Assert.Contains(points, point => Nearly(point, 10, 0, 10));
            Assert.DoesNotContain(points, point => Nearly(point, -1, 0, 0));
            Assert.DoesNotContain(points, point => Nearly(point, 11, 0, 10));
            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [SkippableFact]
    public void SampleDrawingLoadsExtendedEntitiesAndRasterTexture()
    {
        TestAssets.SkipUnlessSampleAvailable();
        var path = TestAssets.SampleDxfPath ?? string.Empty;
        Assert.True(File.Exists(path), $"Sample DXF was not found at {path}.");

        var outcome = LoadSampleDrawingWithoutCompanions(path);

        Assert.NotNull(outcome.Scene);
        Assert.Equal(DxfLoadStatus.PartialSuccess, outcome.Result.Status);
        Assert.True(outcome.Result.LoadedEntityCount > 20);
        Assert.Equal(2, outcome.Result.SkippedEntityCount);
        Assert.Contains(outcome.Result.Issues, issue => issue.Kind == DxfLoadIssueKind.StyleDegraded);
        Assert.Contains(outcome.Result.Issues, issue => issue.Kind == DxfLoadIssueKind.MissingExternalResource);
        Assert.Contains(outcome.Result.Issues, issue =>
            issue.EntityHandle == "18CB" &&
            issue.Kind == DxfLoadIssueKind.MissingExternalResource &&
            issue.Message == "No SHAPEFILE SHX file was found for shape 'MYSHAPE' in the drawing directory or configured SHX search paths; SHAPE geometry was omitted.");
        Assert.Contains(outcome.Result.Issues, issue =>
            issue.EntityHandle == "622" &&
            issue.Kind == DxfLoadIssueKind.MissingExternalResource &&
            issue.Message.Contains("sample.pdf", StringComparison.Ordinal));
        Assert.Equal(3, outcome.Scene!.ImageTextures.Count); // one raster image and two HATCH gradient fills
        Assert.Contains(outcome.Scene.Layers.SelectMany(layer => layer.Drawables), mesh => mesh.RenderState.TextureIndex == 0 && mesh.vertexCount > 0);
        var rasterImage = Assert.Single(
            outcome.Scene.Layers.SelectMany(layer => layer.Drawables),
            mesh => mesh.RenderState.TextureIndex == 0 &&
                    mesh.EntityRanges.Any(range => range.Entity.Handle == "249"));
        Assert.Equal(0u, rasterImage.edgeIndexCount);
        Assert.True(outcome.Scene.AABB.IsValid);
        Assert.Empty(EntityPoints(outcome.Scene, "18CB"));
        Assert.Empty(EntityPoints(outcome.Scene, "622"));

        var splineFitPoints = EntityPoints(outcome.Scene, "1B9A");
        Assert.Contains(splineFitPoints, point => Nearly(point, 500, -450));
        Assert.Contains(splineFitPoints, point => Nearly(point, 650, -350));
        Assert.DoesNotContain(splineFitPoints, point => Nearly(point, 550, -350));
        Assert.DoesNotContain(splineFitPoints, point => Nearly(point, 600, -450));

        var fittedSurface = Assert.Single(
            outcome.Scene.Layers.SelectMany(layer => layer.Drawables),
            mesh => mesh.EntityRanges.Any(range => range.Entity.Handle == "1A66") &&
                    mesh.RenderState.Role == GeometryRenderRole.SurfaceMeshFill);
        Assert.Equal(200u, fittedSurface.vertexCount);
        Assert.Equal(1026u, fittedSurface.indexCount);
        Assert.Equal(740u, fittedSurface.edgeIndexCount);
        Assert.True(outcome.Scene.Indices.Skip((int)fittedSurface.firstIndex).Take(6)
            .SequenceEqual(new ushort[] { 0, 10, 11, 0, 11, 1 }));
        Assert.DoesNotContain(EntityPoints(outcome.Scene, "1A66"), point => Nearly(point, 300, -420, 20));

        var lineTypes = new[] { GeometryPrimitive.LineStrip, GeometryPrimitive.Lines };
        var verticalMlinePoints = EntityPoints(outcome.Scene, "3A8", lineTypes);
        var horizontalMlinePoints = EntityPoints(outcome.Scene, "3A9", lineTypes);
        Assert.Equal(6, verticalMlinePoints.Length);
        Assert.Equal(4, horizontalMlinePoints.Length);
        Assert.Contains(verticalMlinePoints, point => Nearly(point, 130, -57.5f, 0));
        Assert.Contains(verticalMlinePoints, point => Nearly(point, 130, -42.5f, 0));
        Assert.Contains(horizontalMlinePoints, point => Nearly(point, 130, -42.5f, 0));
        Assert.Contains(horizontalMlinePoints, point => Nearly(point, 130, -57.5f, 0));
        Assert.DoesNotContain(horizontalMlinePoints, point => Nearly(point, 110, -42.5f, 0));
        Assert.DoesNotContain(horizontalMlinePoints, point => Nearly(point, 110, -57.5f, 0));

        var battingPoints = EntityPoints(outcome.Scene, "2AB", GeometryPrimitive.Lines);
        Assert.True(battingPoints.Length > 200);
        var battingStart = new Vec3(100, -300, 0);
        var battingDirection = new Vec3(MathF.Sqrt(0.5f), MathF.Sqrt(0.5f), 0);
        var expectedBattingJoin = battingStart + battingDirection * 5.08254f;
        Assert.Equal(2, battingPoints.Count(point =>
        {
            var dx = point.X - expectedBattingJoin.X;
            var dy = point.Y - expectedBattingJoin.Y;
            var dz = point.Z - expectedBattingJoin.Z;
            return MathF.Sqrt(dx * dx + dy * dy + dz * dz) < 1e-3f;
        }));
        Assert.DoesNotContain(outcome.Result.Issues, issue => issue.EntityHandle == "2AB" &&
            issue.Message.Contains("shape symbols were omitted", StringComparison.OrdinalIgnoreCase));

        var gasPoints = EntityPoints(outcome.Scene, "2B1", GeometryPrimitive.Lines,
            GeometryPrimitive.Triangles);
        Assert.NotEmpty(gasPoints);
        Assert.Contains(gasPoints, point => Math.Abs(point.X - point.Y - 500) > 1);
        Assert.DoesNotContain(outcome.Result.Issues, issue => issue.EntityHandle == "2B1" &&
            issue.Message.Contains("text segments", StringComparison.OrdinalIgnoreCase));

        outcome.Scene.Dispose();
    }

    [SkippableFact]
    public void SampleActiveViewportResolvesItsSavedVisualStyle()
    {
        TestAssets.SkipUnlessSampleAvailable();
        var outcome = DXFLoader.Load(TestAssets.SampleDxfPath!);
        try
        {
            Assert.NotNull(outcome.ActiveViewport);
            Assert.Equal(CadViewer3D.VisualStyle.TwoDWireframe, outcome.ActiveViewport!.VisualStyle);
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [SkippableFact]
    public void SampleAnnotationExternalAndFaceEntitiesUseStableRenderRoles()
    {
        TestAssets.SkipUnlessSampleAvailable();
        var outcome = DXFLoader.Load(TestAssets.SampleDxfPath!);
        var scene = Assert.IsType<SceneGraph>(outcome.Scene);
        try
        {
            var drawables = scene.Layers.SelectMany(layer => layer.Drawables).ToArray();
            GeometryRenderRole RoleOf(string handle, GeometryPrimitive primitive) =>
                Assert.Single(drawables, geometry =>
                    geometry.primitiveType == primitive &&
                    geometry.EntityRanges.Any(range => range.Entity.Handle == handle)).RenderState.Role;

            Assert.Equal(GeometryRenderRole.RasterImage, RoleOf("249", GeometryPrimitive.Triangles));
            var pdfUnderlayRoles = drawables
                .Where(geometry => geometry.primitiveType == GeometryPrimitive.Triangles &&
                                   geometry.EntityRanges.Any(range => range.Entity.Handle == "622"))
                .Select(geometry => geometry.RenderState.Role)
                .ToArray();
            Assert.Contains(GeometryRenderRole.PdfUnderlay, pdfUnderlayRoles);
            Assert.Contains(GeometryRenderRole.PdfUnderlayPlaceholder, pdfUnderlayRoles);
            Assert.Equal(GeometryRenderRole.PdfUnderlayFrame, RoleOf("622", GeometryPrimitive.Lines));
            Assert.Equal(GeometryRenderRole.Fill2D, RoleOf("28D", GeometryPrimitive.Triangles));
            Assert.Equal(GeometryRenderRole.WidePolylineFill, RoleOf("23C", GeometryPrimitive.Triangles));
            Assert.Equal(GeometryRenderRole.WidePolylineOutline, RoleOf("23C", GeometryPrimitive.Lines));
            Assert.Equal(GeometryRenderRole.SurfaceMeshEdge, RoleOf("28D", GeometryPrimitive.Lines));
            Assert.Equal(GeometryRenderRole.Face3DFill, RoleOf("23B", GeometryPrimitive.Triangles));
            Assert.Equal(GeometryRenderRole.SurfaceMeshEdge, RoleOf("23B", GeometryPrimitive.Lines));
        }
        finally
        {
            scene.Dispose();
        }
    }

    [Fact]
    public void SampleDrawingRendersItsPdfUnderlayWhenTheCompanionResourceIsAvailable()
    {
        var fixtureDirectory = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        var drawingPath = Path.Combine(fixtureDirectory, "sample.dxf");
        var pdfPath = Path.Combine(fixtureDirectory, "sample.pdf");
        Assert.True(File.Exists(drawingPath), $"Bundled sample DXF fixture was not copied to the test output: {drawingPath}.");
        Assert.True(File.Exists(pdfPath), $"Bundled sample PDF fixture was not copied to the test output: {pdfPath}.");

        var outcome = DXFLoader.Load(drawingPath);
        try
        {
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            Assert.DoesNotContain(outcome.Result.Issues, issue =>
                issue.EntityHandle == "622" && issue.Kind == DxfLoadIssueKind.MissingExternalResource);
            var underlay = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.EntityRanges.Any(range => range.Entity.Handle == "622") &&
                        mesh.RenderState.Role == GeometryRenderRole.PdfUnderlay);
            Assert.Equal(GeometryPrimitive.Triangles, underlay.primitiveType);
            Assert.True(underlay.vertexCount >= 6);
            Assert.True(underlay.RenderState.TextureIndex >= 0);
            Assert.Contains(scene.Layers.SelectMany(layer => layer.Drawables), mesh =>
                mesh.EntityRanges.Any(range => range.Entity.Handle == "622") &&
                mesh.RenderState.Role == GeometryRenderRole.PdfUnderlayPlaceholder &&
                mesh.primitiveType == GeometryPrimitive.Triangles);
            Assert.Contains(scene.Layers.SelectMany(layer => layer.Drawables), mesh =>
                mesh.EntityRanges.Any(range => range.Entity.Handle == "622") &&
                mesh.RenderState.Role == GeometryRenderRole.PdfUnderlayFrame &&
                mesh.primitiveType == GeometryPrimitive.Lines);
            Assert.True(scene.ImageTextures[underlay.RenderState.TextureIndex].Width > 0);
            var positions = scene.Vertices.Skip(underlay.vertexOffset).Take((int)underlay.vertexCount)
                .Select(vertex => vertex.Position)
                .ToArray();
            Assert.InRange(positions.Min(point => point.X), 909.9f, 910.1f);
            Assert.InRange(positions.Max(point => point.X), 966.45f, 966.65f);
            Assert.InRange(positions.Min(point => point.Y), 9.9f, 10.1f);
            Assert.InRange(positions.Max(point => point.Y), 89.8895f, 90.0895f);
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void EmptyDocumentLoadsAsAnEmptyScene()
    {
        var path = Save(_ => { });

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(0, outcome.Result.LoadedEntityCount);
            Assert.False(outcome.Scene!.AABB.IsValid);

            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void InvalidFileFailsWithoutCreatingAUsableScene()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cadviewer-{Guid.NewGuid():N}.dxf");
        File.WriteAllText(path, "not a dxf file");

        try
        {
            var outcome = DXFLoader.Load(path);

            Assert.Null(outcome.Scene);
            Assert.Equal(DxfLoadStatus.Failed, outcome.Result.Status);
            Assert.NotEmpty(outcome.Result.ErrorMessage ?? string.Empty);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ScreenLineweightMatchesAutoCadModelSpaceTable()
    {
        // Measured in AutoCAD 2026 model space at 96 DPI with the default display scale:
        // <= 0.25 mm stays a 1 px hairline; heavier standard weights step through odd pixel widths.
        var expected = new (int Weight, float Pixels)[]
        {
            (0, 1f), (5, 1f), (9, 1f), (13, 1f), (15, 1f), (18, 1f), (20, 1f), (25, 1f),
            (30, 3f), (35, 3f),
            (40, 5f), (50, 5f), (53, 5f),
            (60, 7f), (70, 7f),
            (80, 9f), (90, 9f),
            (100, 11f), (106, 11f),
            (120, 13f), (140, 13f),
            (158, 15f), (200, 15f), (211, 15f)
        };

        foreach (var (weight, pixels) in expected)
            Assert.Equal(pixels, LineweightMapping.ToScreenPixels(weight));

        Assert.Equal(LineweightMapping.HairlinePixels, LineweightMapping.ToScreenPixels(0));
        Assert.Equal(LineweightMapping.MaxPixels, LineweightMapping.ToScreenPixels(211));
    }

    [Fact]
    public void ExplicitAndByLayerLineweightsBecomeDistinctScreenPixels()
    {
        var path = Save(document =>
        {
            var layer = new DxfTestLayer("thick") { LineWeight = Lineweight.W100 };
            document.Layers.Add(layer);
            document.Entities.Add(new Line(XYZ.Zero, new XYZ(10, 0, 0))
            {
                LineWeight = Lineweight.W0
            });
            document.Entities.Add(new Line(new XYZ(0, 2, 0), new XYZ(10, 2, 0))
            {
                Layer = layer,
                LineWeight = Lineweight.ByLayer
            });
            document.Entities.Add(new Line(new XYZ(0, 4, 0), new XYZ(10, 4, 0))
            {
                LineWeight = Lineweight.W211
            });
        });

        DxfLoadOutcome? outcome = null;
        try
        {
            outcome = DXFLoader.Load(path);
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            var widths = LineWidths(outcome.Scene!).OrderBy(width => width).ToArray();
            Assert.Equal(
            [
                LineweightMapping.ToScreenPixels(0),
                LineweightMapping.ToScreenPixels(100),
                LineweightMapping.ToScreenPixels(211)
            ],
            widths);
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [SkippableFact]
    public void ValidLineweightsSampleKeepsTheStandardTable()
    {
        TestAssets.SkipUnlessAvailable();
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "valid_lineweights.dxf");
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            var widths = LineWidths(outcome.Scene!).Distinct().OrderBy(width => width).ToArray();
            Assert.Equal(
            [
                LineweightMapping.ToScreenPixels(0),
                LineweightMapping.ToScreenPixels(30),
                LineweightMapping.ToScreenPixels(40),
                LineweightMapping.ToScreenPixels(60),
                LineweightMapping.ToScreenPixels(80),
                LineweightMapping.ToScreenPixels(100),
                LineweightMapping.ToScreenPixels(120),
                LineweightMapping.ToScreenPixels(158)
            ], widths);
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Fact]
    public void DxfLineweightDisplaySettingFollowsTheDrawingHeader()
    {
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "columns_R2018.dxf");
        var outcome = DXFLoader.Load(path);
        try
        {
            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.NotNull(outcome.Scene);
            Assert.False(outcome.Scene!.DisplayLineWeight);
            Assert.All(outcome.Layouts!, layout =>
            {
                Assert.False(layout.PaperScene.DisplayLineWeight);
                Assert.False(layout.ViewportBorderScene.DisplayLineWeight);
            });
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DxfLineweightDisplaySettingPropagatesToPaperLayoutScenes(bool displayLineWeight)
    {
        var path = Save(document =>
        {
            document.Header.DisplayLineWeight = displayLineWeight;
            document.PaperSpace.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(10, 0, 0)));
        });

        DxfLoadOutcome? outcome = null;
        try
        {
            outcome = DXFLoader.Load(path);
            var layout = Assert.Single(outcome.Layouts!);
            Assert.Equal(displayLineWeight, outcome.Scene!.DisplayLineWeight);
            Assert.Equal(displayLineWeight, layout.PaperScene.DisplayLineWeight);
            Assert.Equal(displayLineWeight, layout.ViewportBorderScene.DisplayLineWeight);
        }
        finally
        {
            DisposeDxfLoadOutcome(outcome);
            File.Delete(path);
        }
    }

    [Fact]
    public void CameraUniformAppendsViewportHeightAfterTheGridPrefix()
    {
        Assert.Equal(128, Marshal.OffsetOf<UBOCameraData>(nameof(UBOCameraData.eyePos)).ToInt32());
        Assert.Equal(140, Marshal.OffsetOf<UBOCameraData>(nameof(UBOCameraData.viewportWidth)).ToInt32());
        Assert.Equal(160, Marshal.OffsetOf<UBOCameraData>(nameof(UBOCameraData.viewportHeight)).ToInt32());
    }

    private static IEnumerable<float> LineWidths(SceneGraph scene) =>
        scene.Layers.SelectMany(layer => layer.Drawables)
            .Where(mesh => mesh.primitiveType is GeometryPrimitive.Lines
                or GeometryPrimitive.LineStrip
                or GeometryPrimitive.LineLoop)
            .Select(mesh => scene.InstanceAttributes[(int)mesh.firstInstance].LineWidth);

    [Fact]
    public void ZeroWidthPolylineStaysOnTheCenterline()
    {
        var path = Save(document =>
        {
            document.Entities.Add(new DxfTestPolyline2D(
            [
                new DxfTestPolyline2DVertex(0, -10, 1),
                new DxfTestPolyline2DVertex(0, 10)
            ]));
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            Assert.DoesNotContain(scene.Layers.SelectMany(layer => layer.Drawables), mesh => mesh.primitiveType == GeometryPrimitive.Triangles);
            var line = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables));
            var vertices = MeshPoints(scene, line);
            Assert.Contains(vertices, point => point.X > 9);
            Assert.InRange(vertices.Max(point => point.Y), 9.9, 10.1);
            Assert.InRange(vertices.Min(point => point.Y), -10.1, -9.9);
            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FillModeControlsSolidFillAndKeepsOnlyTheFourSourceBoundaryEdges(bool fillMode)
    {
        var path = Save(document =>
        {
            document.Header.FillMode = fillMode;
            document.Entities.Add(new Solid(
                new XYZ(0, 0, 0),
                new XYZ(10, 0, 0),
                new XYZ(0, 10, 0),
                new XYZ(10, 10, 0)));
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var geometries = scene.Layers.SelectMany(layer => layer.Drawables).ToArray();
            var fills = geometries.Where(mesh => mesh.primitiveType == GeometryPrimitive.Triangles).ToArray();
            var lines = Assert.Single(geometries, mesh => mesh.primitiveType == GeometryPrimitive.Lines);

            Assert.Equal(fillMode ? 1 : 0, fills.Length);
            Assert.Equal(8u, lines.vertexCount);
            if (fillMode)
            {
                Assert.Equal(6u, fills[0].vertexCount);
                Assert.Equal(GeometryEdgePolicy.Suppress, fills[0].RenderState.EdgePolicy);
                Assert.Equal(GeometryRenderRole.Fill2D, fills[0].RenderState.Role);
            }
            Assert.Equal(GeometryRenderRole.SurfaceMeshEdge, lines.RenderState.Role);

            var points = MeshPoints(scene, lines);
            Assert.True(ContainsSegment(points, 0, 0, 10, 0));
            Assert.True(ContainsSegment(points, 10, 0, 10, 10));
            Assert.True(ContainsSegment(points, 10, 10, 0, 10));
            Assert.True(ContainsSegment(points, 0, 10, 0, 0));
            Assert.False(ContainsSegment(points, 10, 0, 0, 10));
            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }

        static bool ContainsSegment(IReadOnlyList<Vec3> points, float x1, float y1, float x2, float y2)
        {
            for (var index = 0; index + 1 < points.Count; index += 2)
            {
                if (Nearly(points[index], x1, y1) && Nearly(points[index + 1], x2, y2) ||
                    Nearly(points[index], x2, y2) && Nearly(points[index + 1], x1, y1))
                    return true;
            }

            return false;
        }
    }

    [Fact]
    public void MissingFillModeHeaderKeepsTheEnabledDefault()
    {
        var path = Save(document =>
        {
            document.Header.FillMode = false;
            document.Entities.Add(new Solid(
                new XYZ(0, 0, 0),
                new XYZ(10, 0, 0),
                new XYZ(0, 10, 0),
                new XYZ(10, 10, 0)));
        });

        try
        {
            var lines = File.ReadAllLines(path).ToList();
            var fillModeIndex = Enumerable.Range(0, Math.Max(0, lines.Count - 3))
                .Where(index => lines[index].Trim() == "9" && lines[index + 1].Trim() == "$FILLMODE")
                .Select(index => index)
                .FirstOrDefault(-1);
            Assert.True(fillModeIndex >= 0, "The test DXF did not serialize its $FILLMODE header variable.");
            lines.RemoveRange(fillModeIndex, 4);
            File.WriteAllLines(path, lines, Encoding.ASCII);

            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);

            Assert.True(scene.FillMode);
            Assert.Contains(scene.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.primitiveType == GeometryPrimitive.Triangles);
            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ThreeCornerSolidHasThreeNondegenerateBoundaryEdges()
    {
        var path = Save(document =>
        {
            document.Header.FillMode = false;
            document.Entities.Add(new Solid(
                new XYZ(0, 0, 0),
                new XYZ(10, 0, 0),
                new XYZ(0, 10, 0)));
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var line = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.primitiveType == GeometryPrimitive.Lines);

            Assert.Equal(6u, line.vertexCount);
            Assert.DoesNotContain(scene.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.primitiveType == GeometryPrimitive.Triangles);
            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FillModeControlsSolidAndPatternHatchGeometry(bool fillMode)
    {
        var solidBoundary = new DxfTestPolyline2D(
            new[] { new XY(0, 0), new XY(10, 0), new XY(10, 10), new XY(0, 10) },
            true);
        var patternBoundary = new DxfTestPolyline2D(
            new[] { new XY(20, 0), new XY(30, 0), new XY(30, 10), new XY(20, 10) },
            true);
        var independentBoundary = new DxfTestPolyline2D(
            new[] { new XY(40, 0), new XY(50, 0), new XY(50, 10), new XY(40, 10) },
            true);
        var pattern = new HatchPattern("FILLMODE_TEST", [new HatchPatternLineDefinition
        {
            Angle = 0,
            Origin = new XY(20, 0),
            Delta = new XY(0, 5)
        }]);
        var path = Save(document =>
        {
            document.Header.FillMode = fillMode;
            document.Entities.Add(new Hatch(
                HatchPattern.Solid,
                [new HatchBoundaryPath(new EntityObject[] { solidBoundary })],
                false));
            document.Entities.Add(new Hatch(
                pattern,
                [new HatchBoundaryPath(new EntityObject[] { patternBoundary })],
                false));
            document.Entities.Add(independentBoundary);
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var geometries = scene.Layers.SelectMany(layer => layer.Drawables).ToArray();

            Assert.Equal(fillMode, geometries.Any(mesh => mesh.primitiveType == GeometryPrimitive.Triangles));
            Assert.Equal(fillMode, geometries.Any(mesh => mesh.primitiveType == GeometryPrimitive.Lines));
            Assert.Contains(geometries, mesh => mesh.primitiveType == GeometryPrimitive.LineStrip);
            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FillModeControlsWidePolylineFillAndPreservesItsWidthBounds(bool fillMode)
    {
        var path = Save(document =>
        {
            document.Header.FillMode = fillMode;
            document.Entities.Add(new DxfTestPolyline2D(
            [
                new DxfTestPolyline2DVertex(0, 0) { StartWidth = 6, EndWidth = 2 },
                new DxfTestPolyline2DVertex(10, 0)
            ]));
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var geometries = scene.Layers.SelectMany(layer => layer.Drawables).ToArray();
            var triangles = geometries.Where(mesh => mesh.primitiveType == GeometryPrimitive.Triangles).ToArray();
            var lines = geometries.Where(mesh => mesh.primitiveType == GeometryPrimitive.Lines).ToArray();

            Assert.Equal(fillMode, triangles.Length > 0);
            var outline = Assert.Single(lines);
            Assert.Equal(GeometryRenderRole.WidePolylineOutline, outline.RenderState.Role);
            var outlinePoints = MeshPoints(scene, outline);
            Assert.Contains(outlinePoints, point => Nearly(point, 0, 3));
            Assert.Contains(outlinePoints, point => Nearly(point, 0, -3));
            Assert.Contains(outlinePoints, point => Nearly(point, 10, 1));
            Assert.Contains(outlinePoints, point => Nearly(point, 10, -1));
            Assert.Equal(8, outlinePoints.Length);
            if (fillMode)
            {
                var fill = Assert.Single(triangles);
                Assert.Equal(GeometryRenderRole.WidePolylineFill, fill.RenderState.Role);
                var fillPoints = MeshPoints(scene, fill);
                Assert.Contains(fillPoints, point => Nearly(point, 0, 3));
                Assert.Contains(fillPoints, point => Nearly(point, 0, -3));
                Assert.Contains(fillPoints, point => Nearly(point, 10, 1));
                Assert.Contains(fillPoints, point => Nearly(point, 10, -1));
                Assert.Equal(40, TriangleArea(fillPoints), 3);
            }
            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void FillModeDisabledWidePolylineOutlineUsesExistingBulgeOffsets()
    {
        var path = Save(document =>
        {
            document.Header.FillMode = false;
            document.Entities.Add(new DxfTestPolyline2D(
            [
                new DxfTestPolyline2DVertex(0, -10, 1) { StartWidth = 4, EndWidth = 4 },
                new DxfTestPolyline2DVertex(0, 10)
            ]));
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var line = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.primitiveType == GeometryPrimitive.Lines);
            Assert.Equal(GeometryRenderRole.WidePolylineOutline, line.RenderState.Role);
            var points = MeshPoints(scene, line);

            Assert.DoesNotContain(scene.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.primitiveType == GeometryPrimitive.Triangles);
            Assert.InRange(points.Min(point => point.X), -0.05, 0.05);
            Assert.InRange(points.Max(point => point.X), 11.65, 12.05);
            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void FillModePropagatesIntoBlockTemplates()
    {
        var block = new DxfTestBlock("FillModeSolidBlock");
        block.Entities.Add(new Solid(
            new XYZ(0, 0, 0),
            new XYZ(10, 0, 0),
            new XYZ(0, 10, 0),
            new XYZ(10, 10, 0)));
        var path = Save(document =>
        {
            document.Header.FillMode = false;
            document.BlockRecords.Add(block);
            document.Entities.Add(new DxfTestInsert(block, XYZ.Zero));
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);

            Assert.DoesNotContain(scene.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.primitiveType == GeometryPrimitive.Triangles);
            var line = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.primitiveType == GeometryPrimitive.Lines);
            Assert.Equal(8u, line.vertexCount);
            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FillModeDoesNotGateFace3DFill(bool fillMode)
    {
        var path = Save(document =>
        {
            document.Header.FillMode = fillMode;
            document.Entities.Add(new DxfTestFace3D(
                new XYZ(0, 0, 0),
                new XYZ(10, 0, 0),
                new XYZ(0, 10, 0)));
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);

            Assert.Contains(scene.Layers.SelectMany(layer => layer.Drawables), mesh => mesh.RenderState.IsFace3DFill);
            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void WidePolylineTaperIsAFilledTrapezoid()
    {
        var path = Save(document =>
        {
            document.Entities.Add(new DxfTestPolyline2D(
            [
                new DxfTestPolyline2DVertex(0, 0) { StartWidth = 6, EndWidth = 2 },
                new DxfTestPolyline2DVertex(10, 0)
            ]));
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var drawables = scene.Layers.SelectMany(layer => layer.Drawables).ToArray();
            var mesh = Assert.Single(drawables, candidate => candidate.primitiveType == GeometryPrimitive.Triangles);
            Assert.Equal(GeometryRenderRole.WidePolylineFill, mesh.RenderState.Role);
            var outline = Assert.Single(drawables, candidate => candidate.primitiveType == GeometryPrimitive.Lines);
            Assert.Equal(GeometryRenderRole.WidePolylineOutline, outline.RenderState.Role);
            Assert.Equal(GeometryEdgePolicy.Suppress, mesh.RenderState.EdgePolicy);
            var vertices = MeshPoints(scene, mesh);
            Assert.All(vertices, point => Assert.True(point.Z == 0));
            Assert.Contains(vertices, point => Nearly(point, 0, 3));
            Assert.Contains(vertices, point => Nearly(point, 0, -3));
            Assert.Contains(vertices, point => Nearly(point, 10, 1));
            Assert.Contains(vertices, point => Nearly(point, 10, -1));
            Assert.Equal(40, TriangleArea(vertices), 3);
            Assert.All(
                scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount),
                vertex => Assert.True(vertex.Normal.Z > 0.9f));
            var outlinePoints = MeshPoints(scene, outline);
            Assert.Equal(8, outlinePoints.Length);
            Assert.Contains(outlinePoints, point => Nearly(point, 0, 3));
            Assert.Contains(outlinePoints, point => Nearly(point, 0, -3));
            Assert.Contains(outlinePoints, point => Nearly(point, 10, 1));
            Assert.Contains(outlinePoints, point => Nearly(point, 10, -1));
            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void WidePolylineBulgeOffsetsAlongTheArc()
    {
        var path = Save(document =>
        {
            document.Entities.Add(new DxfTestPolyline2D(
            [
                new DxfTestPolyline2DVertex(0, -10, 1) { StartWidth = 4, EndWidth = 4 },
                new DxfTestPolyline2DVertex(0, 10)
            ]));
            document.Entities.Add(new DxfTestPolyline2D(
            [
                new DxfTestPolyline2DVertex(0, -10, -1) { StartWidth = 4, EndWidth = 4 },
                new DxfTestPolyline2DVertex(0, 10)
            ]));
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var fills = scene.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.primitiveType == GeometryPrimitive.Triangles)
                .Select(mesh => MeshPoints(scene, mesh))
                .ToArray();
            Assert.Equal(2, fills.Length);
            var positive = fills.Single(points => points.Max(point => point.X) > 1);
            var negative = fills.Single(points => points.Min(point => point.X) < -1);
            AssertBand(positive, outerX: 12);
            AssertBand(negative, outerX: -12);
            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }

        static void AssertBand(Vec3[] points, float outerX)
        {
            // The apex is between samples, so it falls a fraction inside the true outer radius.
            // The butt caps are vertices, so they sit on the chord at x = 0 and y = ±12.
            if (outerX > 0)
            {
                Assert.InRange(points.Min(point => point.X), -0.05, 0.05);
                Assert.InRange(points.Max(point => point.X), outerX - 0.35, outerX + 0.05);
            }
            else
            {
                Assert.InRange(points.Max(point => point.X), -0.05, 0.05);
                Assert.InRange(points.Min(point => point.X), outerX - 0.05, outerX + 0.35);
            }

            Assert.InRange(points.Min(point => point.Y), -12.05, -11.95);
            Assert.InRange(points.Max(point => point.Y), 11.95, 12.05);
            Assert.InRange(TriangleArea(points), 0.97 * 40 * Math.PI, 1.01 * 40 * Math.PI);
        }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void WidePolylineLinetypeDashGapAndDotFollowCenterPath(bool useLwPolyline, bool fillMode)
    {
        // Center-path LTYPE [5,0,-5] over length 20 with constant width 2.
        // Positive dash → width-preserving ribbon, zero → native point, negative → empty gap.
        // Not claiming AutoCAD visual equivalence (AutoCAD is not installed in this environment).
        var path = Save(document =>
        {
            document.Header.FillMode = fillMode;
            var pattern = new DxfLineType(
                "WIDE_MIXED",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(5),
                    new DxfTestLineTypeSegment(0),
                    new DxfTestLineTypeSegment(-5)
                });
            document.LineTypes.Add(pattern);
            if (useLwPolyline)
            {
                var lw = new LwPolyline
                {
                    LineType = pattern
                };
                lw.Vertices.Add(new LwPolyline.Vertex(new XY(0, 0)) { StartWidth = 2, EndWidth = 2 });
                lw.Vertices.Add(new LwPolyline.Vertex(new XY(20, 0)) { StartWidth = 2, EndWidth = 2 });
                document.Entities.Add(lw);
            }
            else
            {
                document.Entities.Add(new DxfTestPolyline2D(
                [
                    new DxfTestPolyline2DVertex(0, 0) { StartWidth = 2, EndWidth = 2 },
                    new DxfTestPolyline2DVertex(20, 0)
                ])
                {
                    LineType = pattern
                });
            }
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var drawables = scene.Layers.SelectMany(layer => layer.Drawables).ToArray();

            var dots = Assert.Single(drawables, mesh => mesh.primitiveType == GeometryPrimitive.Points);
            var dotXs = scene.Vertices.Skip(dots.vertexOffset).Take((int)dots.vertexCount)
                .Select(vertex => vertex.Position.X).OrderBy(x => x).ToArray();
            Assert.Equal(new[] { 5f, 15f }, dotXs);

            if (fillMode)
            {
                var fill = Assert.Single(drawables, mesh => mesh.primitiveType == GeometryPrimitive.Triangles);
                var points = MeshPoints(scene, fill);
                Assert.Contains(points, point => Nearly(point, 0, 1));
                Assert.Contains(points, point => Nearly(point, 0, -1));
                Assert.Contains(points, point => Nearly(point, 5, 1));
                Assert.Contains(points, point => Nearly(point, 10, 1));
                Assert.Contains(points, point => Nearly(point, 15, 1));
                Assert.DoesNotContain(points, point => point.X > 5.1f && point.X < 9.9f);
                Assert.DoesNotContain(points, point => point.X > 15.1f);
            }
            else
            {
                var outline = Assert.Single(drawables, mesh => mesh.primitiveType == GeometryPrimitive.Lines);
                var points = MeshPoints(scene, outline);
                Assert.Contains(points, point => Nearly(point, 0, 1));
                Assert.Contains(points, point => Nearly(point, 5, 1));
                Assert.Contains(points, point => Nearly(point, 10, 1));
                Assert.Contains(points, point => Nearly(point, 15, -1));
                Assert.DoesNotContain(points, point => point.X > 5.1f && point.X < 9.9f);
            }

            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void WidePolylineLinetypeHonorsGroup48AndGlobalScaleWithBulge()
    {
        // $LTSCALE=2, entity group 48=2 → effective [20,-20] on a unit-bulge semicircle of chord 20.
        // Arc length = π*10 ≈ 31.4, so one dash covers the first 20 of path distance.
        var path = Save(document =>
        {
            document.Header.LineTypeScale = 2.0;
            var dash = new DxfLineType(
                "WIDE_SCALED_BULGE",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(5),
                    new DxfTestLineTypeSegment(-5)
                });
            document.LineTypes.Add(dash);
            document.Entities.Add(new DxfTestPolyline2D(
            [
                new DxfTestPolyline2DVertex(0, -10, 1) { StartWidth = 2, EndWidth = 2 },
                new DxfTestPolyline2DVertex(0, 10)
            ])
            {
                LineType = dash,
                LineTypeScale = 2.0
            });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var fill = Assert.Single(
                scene.Layers.SelectMany(layer => layer.Drawables),
                mesh => mesh.primitiveType == GeometryPrimitive.Triangles);
            var points = MeshPoints(scene, fill);
            Assert.True(points.Length >= 6);
            // Width-2 ribbon at the southern start reaches Y≈-11; effective dash length 20 along the
            // radius-10 semicircle stops before the northern tip at (0,10).
            Assert.Contains(points, point => point.Y < -10.5f);
            Assert.DoesNotContain(points, point => Math.Abs(point.X) < 0.2f && point.Y > 9.5f);
            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void WidePolylineDashCrossingCornerKeepsEachSegmentCrossSection()
    {
        // The [15,-5] dash crosses the (10,0) corner. The vertical segment has tangent +Y,
        // unit left normal -X, and half-width 1, so its section at y=5 is x=9..11.
        var path = Save(document =>
        {
            document.Header.FillMode = false;
            var dash = new DxfLineType(
                "CORNER_WIDTH_DASH",
                [new DxfTestLineTypeSegment(15), new DxfTestLineTypeSegment(-5)]);
            document.LineTypes.Add(dash);
            document.Entities.Add(new DxfTestPolyline2D(
                [
                    new DxfTestPolyline2DVertex(0, 0) { StartWidth = 2, EndWidth = 2 },
                    new DxfTestPolyline2DVertex(10, 0) { StartWidth = 2, EndWidth = 2 },
                    new DxfTestPolyline2DVertex(10, 10)
                ])
            {
                LineType = dash
            });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var outline = Assert.Single(scene.Layers.SelectMany(layer => layer.Drawables), mesh =>
                mesh.primitiveType == GeometryPrimitive.Lines);
            var points = MeshPoints(scene, outline);

            Assert.Contains(points, point => Nearly(point, 9, 5));
            Assert.Contains(points, point => Nearly(point, 11, 5));
            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void NestedByBlockWidePolylineFollowsNearestInsertLinetypeAndScale()
    {
        // Wide ByBlock child resolves against the nearest concrete INSERT. Middle [5,-5] wins over
        // outer [2,-2]; INSERT uniform scale 2 multiplies block-space stations after child group 48.
        var path = Save(document =>
        {
            var middle = new DxfLineType(
                "MIDDLE_WIDE_DASH",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(5),
                    new DxfTestLineTypeSegment(-5)
                });
            var outer = new DxfLineType(
                "OUTER_WIDE_DASH",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(2),
                    new DxfTestLineTypeSegment(-2)
                });
            document.LineTypes.Add(middle);
            document.LineTypes.Add(outer);

            var inner = new DxfTestBlock("InnerWideByBlock");
            inner.Entities.Add(new DxfTestPolyline2D(
            [
                new DxfTestPolyline2DVertex(0, 0) { StartWidth = 2, EndWidth = 2 },
                new DxfTestPolyline2DVertex(20, 0)
            ])
            {
                LineType = document.LineTypes[LineType.ByBlockName]
            });

            var middleBlock = new DxfTestBlock("MiddleWideInsert");
            middleBlock.Entities.Add(new DxfTestInsert(inner, XYZ.Zero) { LineType = middle });

            document.BlockRecords.Add(inner);
            document.BlockRecords.Add(middleBlock);
            document.Entities.Add(new DxfTestInsert(middleBlock, XYZ.Zero)
            {
                LineType = outer,
                Scale = new XYZ(2, 2, 2)
            });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var drawables = scene.Layers.SelectMany(layer => layer.Drawables).ToArray();
            var fill = Assert.Single(drawables, mesh => mesh.primitiveType == GeometryPrimitive.Triangles);
            Assert.Equal(GeometryRenderRole.WidePolylineFill, fill.RenderState.Role);
            var outline = Assert.Single(drawables, mesh => mesh.primitiveType == GeometryPrimitive.Lines);
            Assert.Equal(GeometryRenderRole.WidePolylineOutline, outline.RenderState.Role);
            var points = MeshPoints(scene, fill);
            // Block-space dash [0,5] then gap; INSERT scale 2 → world dash [0,10], gap to 20, dash [20,30], ...
            // Path length in world is 40, so visible ribbon Xs cover [0,10] and [20,30].
            Assert.Contains(points, point => Nearly(point, 0, 2) || Math.Abs(point.X) < 0.2f);
            Assert.Contains(points, point => point.X > 9.5f && point.X < 10.5f);
            Assert.Contains(points, point => point.X > 19.5f && point.X < 30.5f);
            Assert.DoesNotContain(points, point => point.X > 10.5f && point.X < 19.5f);
            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void LayerZeroByLayerWidePolylineAdoptsInsertLayerLinetype()
    {
        var path = Save(document =>
        {
            var layer0Dash = new DxfLineType(
                "LAYER0_WIDE_DASH",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(2),
                    new DxfTestLineTypeSegment(-2)
                });
            var insertDash = new DxfLineType(
                "INSERT_WIDE_DASH",
                new DxfTestLineTypeSegment[]
                {
                    new DxfTestLineTypeSegment(5),
                    new DxfTestLineTypeSegment(-5)
                });
            document.LineTypes.Add(layer0Dash);
            document.LineTypes.Add(insertDash);
            document.Layers["0"].LineType = layer0Dash;
            var insertLayer = new DxfLayer("WideInsertLayer") { LineType = insertDash };
            document.Layers.Add(insertLayer);

            var block = new DxfTestBlock("Layer0Wide");
            block.Entities.Add(new DxfTestPolyline2D(
            [
                new DxfTestPolyline2DVertex(0, 0) { StartWidth = 2, EndWidth = 2 },
                new DxfTestPolyline2DVertex(20, 0)
            ])
            {
                Layer = document.Layers["0"],
                LineType = document.LineTypes[LineType.ByLayerName]
            });
            document.BlockRecords.Add(block);
            document.Entities.Add(new DxfTestInsert(block, XYZ.Zero) { Layer = insertLayer });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var drawables = scene.Layers.SelectMany(layer => layer.Drawables).ToArray();
            var fill = Assert.Single(drawables, mesh => mesh.primitiveType == GeometryPrimitive.Triangles);
            Assert.Equal(GeometryRenderRole.WidePolylineFill, fill.RenderState.Role);
            var outline = Assert.Single(drawables, mesh => mesh.primitiveType == GeometryPrimitive.Lines);
            Assert.Equal(GeometryRenderRole.WidePolylineOutline, outline.RenderState.Role);
            var points = MeshPoints(scene, fill);
            Assert.Contains(points, point => Nearly(point, 0, 1));
            Assert.Contains(points, point => Nearly(point, 5, 1));
            Assert.Contains(points, point => Nearly(point, 10, 1));
            Assert.DoesNotContain(points, point => point.X > 5.1f && point.X < 9.9f);
            scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [SkippableFact]
    public void Vp4WidePolylinesDcAndDeMatchDrawingExtents()
    {
        TestAssets.SkipUnlessAvailable();
        var path = Path.Combine(TestAssets.ExamplesDxfDirectory!, "VP4.dxf");
        var outcome = DXFLoader.Load(path);

        try
        {
            var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var drawables = scene.Layers.SelectMany(layer => layer.Drawables).ToArray();
            var dc = Assert.Single(drawables, mesh =>
                mesh.primitiveType == GeometryPrimitive.Triangles &&
                mesh.EntityRanges.Any(range => range.Entity.Handle == "DC"));
            Assert.Equal(GeometryPrimitive.Triangles, dc.primitiveType);
            var dcPoints = MeshPoints(scene, dc);
            Assert.Contains(dcPoints, point => Nearly(point, 191.4f, 201f));
            Assert.Contains(dcPoints, point => Nearly(point, 191.4f, 195f));
            Assert.Contains(dcPoints, point => Nearly(point, 230.183035f, 199f));
            Assert.Contains(dcPoints, point => Nearly(point, 230.183035f, 197f));
            Assert.Equal(155.132, TriangleArea(dcPoints), 2);

            var deFill = Assert.Single(
                drawables,
                mesh => mesh.EntityRanges.Any(range => range.Entity.Handle == "DE") && mesh.primitiveType == GeometryPrimitive.Triangles);
            Assert.Equal(GeometryRenderRole.WidePolylineFill, deFill.RenderState.Role);
            var dePoints = MeshPoints(scene, deFill);
            const float chordX = 374.8749f;
            const float y0 = 374f;
            const float y1 = 433.89767f;
            var radius = (y1 - y0) / 2f;
            Assert.InRange(dePoints.Min(point => point.X), chordX - 0.05f, chordX + 0.05f);
            Assert.InRange(dePoints.Max(point => point.X), chordX + radius + 2f - 0.35f, chordX + radius + 2f + 0.05f);
            Assert.InRange(dePoints.Min(point => point.Y), y0 - 2f - 0.05f, y0 - 2f + 0.05f);
            Assert.InRange(dePoints.Max(point => point.Y), y1 + 2f - 0.05f, y1 + 2f + 0.05f);
            Assert.InRange(TriangleArea(dePoints), 0.97 * 4 * Math.PI * radius, 1.01 * 4 * Math.PI * radius);

            var deCenterline = Assert.Single(drawables, mesh =>
                mesh.EntityRanges.Any(range => range.Entity.Handle == "DE") &&
                mesh.RenderState.Role == GeometryRenderRole.Standard);
            var centerlinePoints = MeshPoints(scene, deCenterline);
            Assert.Contains(centerlinePoints, point => Nearly(point, 294f, y0));
            Assert.Contains(centerlinePoints, point => Nearly(point, chordX, y0));
            Assert.Contains(centerlinePoints, point => Nearly(point, chordX, y1));
            Assert.Contains(centerlinePoints, point => Nearly(point, 292.5642f, y1));
            Assert.DoesNotContain(centerlinePoints, point => point.X > chordX + 1f);

            var deOutline = Assert.Single(drawables, mesh =>
                mesh.EntityRanges.Any(range => range.Entity.Handle == "DE") &&
                mesh.primitiveType == GeometryPrimitive.Lines &&
                mesh.RenderState.Role == GeometryRenderRole.WidePolylineOutline);
            Assert.Equal(GeometryRenderRole.WidePolylineOutline, deOutline.RenderState.Role);
            var outlinePoints = EntityPoints(scene, "DE", GeometryRenderRole.WidePolylineOutline, GeometryPrimitive.Lines);
            Assert.InRange(outlinePoints.Min(point => point.X), chordX - 0.05f, chordX + 0.05f);
            Assert.InRange(outlinePoints.Max(point => point.X), chordX + radius + 2f - 0.35f, chordX + radius + 2f + 0.05f);
            Assert.InRange(outlinePoints.Min(point => point.Y), y0 - 2f - 0.05f, y0 - 2f + 0.05f);
            Assert.InRange(outlinePoints.Max(point => point.Y), y1 + 2f - 0.05f, y1 + 2f + 0.05f);
            Assert.DoesNotContain(outlinePoints, point => Nearly(point, 294f, y0));
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    private static Vec3[] EntityPoints(SceneGraph scene, string handle, GeometryRenderRole role, params GeometryPrimitive[] types)
    {
        Assert.True(scene.TryGetSceneEntityId(handle, out var id));
        var accepted = types.Length == 0 ? null : types.ToHashSet();
        var points = new List<Vec3>();
        foreach (var mesh in scene.Layers.SelectMany(layer => layer.Drawables))
        {
            if (mesh.RenderState.Role != role)
                continue;
            if (accepted != null && !accepted.Contains(mesh.primitiveType))
                continue;
            foreach (var range in mesh.EntityRanges.Where(range => range.Entity.Id == id))
            {
                if (range.VertexCount == 0)
                    continue;
                points.AddRange(scene.Vertices
                    .Skip(mesh.vertexOffset + (int)range.FirstVertex)
                    .Take((int)range.VertexCount)
                    .Select(vertex => vertex.Position));
            }
        }

        return points.ToArray();
    }

    private static Vec3[] EntityPoints(SceneGraph scene, string handle, params GeometryPrimitive[] types)
    {
        Assert.True(scene.TryGetSceneEntityId(handle, out var id));
        var accepted = types.Length == 0 ? null : types.ToHashSet();
        var points = new List<Vec3>();
        foreach (var mesh in scene.Layers.SelectMany(layer => layer.Drawables))
        {
            if (accepted != null && !accepted.Contains(mesh.primitiveType))
                continue;
            foreach (var range in mesh.EntityRanges.Where(range => range.Entity.Id == id))
            {
                if (range.VertexCount == 0)
                    continue;
                points.AddRange(scene.Vertices
                    .Skip(mesh.vertexOffset + (int)range.FirstVertex)
                    .Take((int)range.VertexCount)
                    .Select(vertex => vertex.Position));
            }
        }

        return points.ToArray();
    }

    private static Vec3[] MeshPoints(SceneGraph scene, GpuMesh mesh)
    {
        return scene.Vertices.Skip(mesh.vertexOffset).Take((int)mesh.vertexCount).Select(vertex => vertex.Position).ToArray();
    }

    private static double TriangleArea(IReadOnlyList<Vec3> vertices)
    {
        var area = 0.0;
        for (var index = 0; index + 2 < vertices.Count; index += 3)
        {
            var a = vertices[index];
            var b = vertices[index + 1];
            var c = vertices[index + 2];
            area += Vec3.Cross(b - a, c - a).Length / 2.0;
        }

        return area;
    }

    private static bool Nearly(Vec3 point, float x, float y)
    {
        return Math.Abs(point.X - x) < 0.01f && Math.Abs(point.Y - y) < 0.01f && Math.Abs(point.Z) < 0.01f;
    }

    private static bool Nearly(Vec3 point, float x, float y, float z)
    {
        return Math.Abs(point.X - x) < 0.01f && Math.Abs(point.Y - y) < 0.01f && Math.Abs(point.Z - z) < 0.01f;
    }

    private static void SetRawEntityGroups(
        string path,
        string entityType,
        int matchGroupCode,
        string matchValue,
        params (int GroupCode, double Value)[] groups)
    {
        var lines = File.ReadAllLines(path).ToList();
        for (var entityStart = 0; entityStart + 1 < lines.Count; entityStart += 2)
        {
            if (lines[entityStart].Trim() != "0" ||
                !lines[entityStart + 1].Trim().Equals(entityType, StringComparison.OrdinalIgnoreCase))
                continue;

            var entityEnd = entityStart + 2;
            while (entityEnd + 1 < lines.Count && lines[entityEnd].Trim() != "0")
                entityEnd += 2;

            var matches = false;
            for (var index = entityStart + 2; index < entityEnd; index += 2)
            {
                if (int.Parse(lines[index].Trim(), CultureInfo.InvariantCulture) == matchGroupCode &&
                    lines[index + 1].Trim().Equals(matchValue, StringComparison.OrdinalIgnoreCase))
                {
                    matches = true;
                    break;
                }
            }
            if (!matches)
                continue;

            foreach (var (groupCode, value) in groups)
            {
                var found = false;
                for (var index = entityStart + 2; index < entityEnd; index += 2)
                {
                    if (int.Parse(lines[index].Trim(), CultureInfo.InvariantCulture) != groupCode)
                        continue;

                    lines[index + 1] = value.ToString("R", CultureInfo.InvariantCulture);
                    found = true;
                    break;
                }

                if (!found)
                {
                    lines.Insert(entityEnd, value.ToString("R", CultureInfo.InvariantCulture));
                    lines.Insert(entityEnd, groupCode.ToString(CultureInfo.InvariantCulture));
                    entityEnd += 2;
                }
            }

            File.WriteAllLines(path, lines);
            return;
        }

        throw new InvalidOperationException($"Could not find {entityType} entity matching group {matchGroupCode}='{matchValue}'.");
    }

    private static string Handle(ulong handle) => handle.ToString("X", CultureInfo.InvariantCulture);

    private static void InsertRawShapeEntity(
        string path,
        string shapeName,
        XYZ insertionPoint,
        double size,
        double relativeXScale = 1,
        double rotationDegrees = 0,
        double obliqueAngleDegrees = 0,
        XYZ? normal = null,
        double thickness = 0)
    {
        var lines = File.ReadAllLines(path).ToList();
        var entityEnd = -1;
        for (var index = 0; index + 1 < lines.Count; index++)
        {
            if (lines[index].Trim() == "2" && lines[index + 1].Trim() == "ENTITIES" &&
                index > 0 && lines[index - 1].Trim() == "SECTION")
            {
                for (var end = index + 2; end + 1 < lines.Count; end++)
                {
                    if (lines[end].Trim() == "0" && lines[end + 1].Trim() == "ENDSEC")
                    {
                        entityEnd = end;
                        break;
                    }
                }

                break;
            }
        }

        Assert.True(entityEnd >= 0, "The generated DXF should expose an ENTITIES section.");

        var shapeLines = RawShapeEntityLines(shapeName, insertionPoint, size, relativeXScale, rotationDegrees, obliqueAngleDegrees, normal, thickness);
        lines.InsertRange(entityEnd, shapeLines);
        File.WriteAllLines(path, lines);
    }

    private static void InsertRawShapeEntityIntoBlock(
        string path,
        string blockName,
        string shapeName,
        XYZ insertionPoint,
        double size,
        double relativeXScale = 1,
        double rotationDegrees = 0,
        double obliqueAngleDegrees = 0,
        XYZ? normal = null,
        double thickness = 0)
    {
        var lines = File.ReadAllLines(path).ToList();
        var blockEnd = -1;
        for (var index = 0; index + 1 < lines.Count; index++)
        {
            if (lines[index].Trim() != "0" || lines[index + 1].Trim() != "BLOCK")
                continue;

            var blockStart = index + 2;
            var blockRecordName = string.Empty;
            while (blockStart + 1 < lines.Count && lines[blockStart].Trim() != "0")
            {
                if (lines[blockStart].Trim() == "2")
                    blockRecordName = lines[blockStart + 1].Trim();
                blockStart += 2;
            }
            if (!blockRecordName.Equals(blockName, StringComparison.OrdinalIgnoreCase))
                continue;

            for (var end = blockStart; end + 1 < lines.Count; end += 2)
            {
                if (lines[end].Trim() == "0" && lines[end + 1].Trim() == "ENDBLK")
                {
                    blockEnd = end;
                    break;
                }
            }
            break;
        }

        Assert.True(blockEnd >= 0, $"The generated DXF should contain block '{blockName}'.");
        lines.InsertRange(blockEnd, RawShapeEntityLines(
            shapeName, insertionPoint, size, relativeXScale, rotationDegrees, obliqueAngleDegrees, normal, thickness));
        File.WriteAllLines(path, lines);
    }

    private static string[] RawShapeEntityLines(
        string shapeName,
        XYZ insertionPoint,
        double size,
        double relativeXScale,
        double rotationDegrees,
        double obliqueAngleDegrees,
        XYZ? normal,
        double thickness)
    {
        var extrusion = normal ?? XYZ.AxisZ;
        return new[]
        {
            "  0", "SHAPE", "  5", Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(), "100", "AcDbEntity", "  8", "0", "100", "AcDbShape",
            " 10", insertionPoint.X.ToString(CultureInfo.InvariantCulture),
            " 20", insertionPoint.Y.ToString(CultureInfo.InvariantCulture),
            " 30", insertionPoint.Z.ToString(CultureInfo.InvariantCulture),
            " 39", thickness.ToString(CultureInfo.InvariantCulture),
            " 40", size.ToString(CultureInfo.InvariantCulture),
            " 41", relativeXScale.ToString(CultureInfo.InvariantCulture),
            " 50", rotationDegrees.ToString(CultureInfo.InvariantCulture),
            " 51", obliqueAngleDegrees.ToString(CultureInfo.InvariantCulture),
            "  2", shapeName,
            "210", extrusion.X.ToString(CultureInfo.InvariantCulture),
            "220", extrusion.Y.ToString(CultureInfo.InvariantCulture),
            "230", extrusion.Z.ToString(CultureInfo.InvariantCulture),
        };
    }

    private static byte[] MakeNamedShapeShx(string shapeName)
    {
        var nameBytes = Encoding.ASCII.GetBytes(shapeName);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write(Encoding.ASCII.GetBytes("AutoCAD-86 shapes 1.0\r\n"));
        writer.Write((byte)0x1A);
        writer.Write((ushort)1);
        writer.Write((ushort)1);
        writer.Write((ushort)1);
        writer.Write((ushort)1);
        writer.Write((ushort)(nameBytes.Length + 1 + 2));
        writer.Write(nameBytes);
        writer.Write((byte)0);
        writer.Write((byte)0x11);
        writer.Write((byte)0);
        return stream.ToArray();
    }

    private static string UniqueShapeFileName(string prefix) =>
        $"{prefix}-{Guid.NewGuid():N}.shx";

    private static void DisposeDxfLoadOutcome(DxfLoadOutcome? outcome)
    {
        outcome?.Scene?.Dispose();
        foreach (var layout in outcome?.Layouts ?? [])
        {
            layout.PaperScene.Dispose();
            layout.PaperSheetScene?.Dispose();
            layout.ViewportBorderScene.Dispose();
        }
    }

    [Theory]
    [InlineData("simplex.shx")]
    [InlineData("txt.shx")]
    [InlineData("arial.ttf")]
    public void MTextInlineVerticalAlignmentAlignsMixedHeightRuns(string fontFile)
    {
        var path = Save(document =>
        {
            var style = new DxfTestTextStyle("InlineVerticalAlignment", fontFile);
            document.TextStyles.Add(style);
            var text = $@"{{\C1;\H2x;A}}{{\C3;\A0;A}}{{\C5;\A1;A}}{{\C4;\A2;A}}{{\C2;A}}{{\C7;{new string('A', 200)}}}";
            document.Entities.Add(new MText(
                text, new XY(10, 20), 5, 100) { Style = style });
        });
        DxfLoadOutcome? outcome = null;

        try
        {
            outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            var scene = outcome.Scene!;
            var entity = Assert.Single(scene.Entities, item => item.EntityType == "MText");
            var meshes = scene.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.EntityRanges.Any(range => range.Entity.Id == entity.Id) &&
                               mesh.primitiveType is GeometryPrimitive.Lines or GeometryPrimitive.Triangles)
                .ToArray();

            (float MinY, float MaxY) Bounds(short aciIndex)
            {
                var color = AciColor.FromCadIndex(aciIndex).ToColor();
                var packedColor = 0xFF000000u | ((uint)color.B << 16) | ((uint)color.G << 8) | color.R;
                var vertices = meshes
                    .Where(mesh => scene.InstanceAttributes[(int)mesh.firstInstance].Color == packedColor)
                    .SelectMany(mesh => Enumerable.Range(0, (int)mesh.vertexCount)
                        .Select(index => scene.Vertices[mesh.vertexOffset + index].Position))
                    .ToArray();
                Assert.NotEmpty(vertices);
                return (vertices.Min(vertex => vertex.Y), vertices.Max(vertex => vertex.Y));
            }

            var baseline = Bounds(2);
            var bottom = Bounds(3);
            var center = Bounds(5);
            var top = Bounds(4);
            var large = Bounds(1);
            var wrapped = Bounds(7);

            Assert.InRange(Math.Abs(bottom.MinY - baseline.MinY), 0, 0.1f);
            Assert.InRange(center.MinY - bottom.MinY, 2.4f, 2.6f);
            Assert.InRange(top.MinY - bottom.MinY, 4.9f, 5.1f);
            Assert.InRange(large.MaxY - baseline.MaxY, 4.9f, 5.1f);
            Assert.True(wrapped.MaxY - wrapped.MinY > 10);
            Assert.DoesNotContain(outcome.Result.Issues, issue => issue.Kind == DxfLoadIssueKind.StyleDegraded);
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Fact]
    public void MTextInlineVerticalAlignmentPreservesSingleRunGeometryAndEscapedCodes()
    {
        var plainGeometry = LoadTextGeometry(new MText("5.5105", XY.Zero, 5));
        var alignedGeometry = LoadTextGeometry(new MText(@"\A1;5.5105", XY.Zero, 5));
        var escapedGeometry = LoadTextGeometry(new MText(@"\\A1;5.5105", XY.Zero, 5));
        var expectedMalformedGeometry = LoadTextGeometry(new MText("Body1withoutTerminator", XY.Zero, 5));

        Assert.Equal(plainGeometry, alignedGeometry);
        Assert.True(escapedGeometry.Length > plainGeometry.Length);

        var malformedPath = Save(document => document.Entities.Add(new MText(@"Body\A1withoutTerminator", XY.Zero, 5)));
        DxfLoadOutcome? outcome = null;
        try
        {
            outcome = DXFLoader.Load(malformedPath);

            Assert.NotNull(outcome.Scene);
            Assert.Equal(1, outcome.Result.LoadedEntityCount);
            Assert.Equal(0, outcome.Result.SkippedEntityCount);
            var entity = Assert.Single(outcome.Scene!.Entities, item => item.EntityType == "MText");
            var actualMalformedGeometry = GetTextMeshRanges(outcome.Scene, entity).SelectMany(vertices => vertices).ToArray();
            Assert.Equal(expectedMalformedGeometry, actualMalformedGeometry);
            Assert.Contains(outcome.Result.Issues, issue =>
                issue.Kind == DxfLoadIssueKind.StyleDegraded && issue.EntityType == "MTEXT");
            Assert.Contains(outcome.Scene!.Layers.SelectMany(layer => layer.Drawables), mesh =>
                mesh.primitiveType is GeometryPrimitive.Lines or GeometryPrimitive.Triangles);
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(malformedPath);
        }
    }

    [Fact]
    public void MTextInlineVerticalAlignmentTransformsThroughNestedRotatedBlocks()
    {
        var innerBlock = new DxfTestBlock("InlineAlignmentInner");
        var outerBlock = new DxfTestBlock("InlineAlignmentOuter");
        var path = Save(document =>
        {
            var style = new DxfTestTextStyle("InlineAlignmentBlockStyle", "simplex.shx");
            document.TextStyles.Add(style);
            innerBlock.Entities.Add(new MText(
                @"{\C1;\H2x;A}{\C3;\A0;A}{\C5;\A1;A}{\C4;\A2;A}{\C2;A}",
                XY.Zero, 5, 100) { Style = style });
            outerBlock.Entities.Add(new DxfTestInsert(innerBlock, XYZ.Zero) { Rotation = Math.PI / 4 });
            document.BlockRecords.Add(innerBlock);
            document.BlockRecords.Add(outerBlock);
            document.Entities.Add(new DxfTestInsert(outerBlock, XYZ.Zero) { Rotation = Math.PI / 4 });
        });
        DxfLoadOutcome? outcome = null;

        try
        {
            outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            var scene = outcome.Scene!;
            var meshes = scene.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.primitiveType is GeometryPrimitive.Lines or GeometryPrimitive.Triangles)
                .ToArray();

            (float MinX, float MaxX) Bounds(short aciIndex)
            {
                var color = AciColor.FromCadIndex(aciIndex).ToColor();
                var packedColor = 0xFF000000u | ((uint)color.B << 16) | ((uint)color.G << 8) | color.R;
                var vertices = meshes
                    .Where(mesh => scene.InstanceAttributes[(int)mesh.firstInstance].Color == packedColor)
                    .SelectMany(mesh => Enumerable.Range(0, (int)mesh.vertexCount)
                        .Select(index => scene.Vertices[mesh.vertexOffset + index].Position))
                    .ToArray();
                Assert.NotEmpty(vertices);
                return (vertices.Min(vertex => vertex.X), vertices.Max(vertex => vertex.X));
            }

            var baseline = Bounds(2);
            var bottom = Bounds(3);
            var center = Bounds(5);
            var top = Bounds(4);

            Assert.InRange(Math.Abs(bottom.MinX - baseline.MinX), 0, 0.1f);
            Assert.InRange(Math.Abs(center.MinX - bottom.MinX), 2.4f, 2.6f);
            Assert.InRange(Math.Abs(top.MinX - bottom.MinX), 4.9f, 5.1f);
            Assert.DoesNotContain(outcome.Result.Issues, issue => issue.Kind == DxfLoadIssueKind.StyleDegraded);
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("simplex.shx")]
    [InlineData("arial.ttf")]
    public void MTextInlineVerticalAlignmentPersistsAcrossExplicitParagraphs(string fontFile)
    {
        var path = Save(document =>
        {
            var style = new DxfTestTextStyle("InlineAlignmentParagraphStyle", fontFile);
            document.TextStyles.Add(style);
            document.Entities.Add(new MText(
                @"\C1;\H2x;A\H0.5x;\A1;\C2;A\P\C3;\H2x;A\H0.5x;\C4;A",
                XY.Zero, 5, 100) { Style = style });
        });
        DxfLoadOutcome? outcome = null;

        try
        {
            outcome = DXFLoader.Load(path);

            Assert.NotNull(outcome.Scene);
            var scene = outcome.Scene!;
            var entity = Assert.Single(scene.Entities, item => item.EntityType == "MText");
            var meshes = scene.Layers.SelectMany(layer => layer.Drawables)
                .Where(mesh => mesh.EntityRanges.Any(range => range.Entity.Id == entity.Id) &&
                               mesh.primitiveType is GeometryPrimitive.Lines or GeometryPrimitive.Triangles)
                .ToArray();

            float MinimumY(short aciIndex)
            {
                var color = AciColor.FromCadIndex(aciIndex).ToColor();
                var packedColor = 0xFF000000u | ((uint)color.B << 16) | ((uint)color.G << 8) | color.R;
                var vertices = meshes
                    .Where(mesh => scene.InstanceAttributes[(int)mesh.firstInstance].Color == packedColor)
                    .SelectMany(mesh => Enumerable.Range(0, (int)mesh.vertexCount)
                        .Select(index => scene.Vertices[mesh.vertexOffset + index].Position))
                    .ToArray();
                Assert.NotEmpty(vertices);
                return vertices.Min(vertex => vertex.Y);
            }

            Assert.InRange(MinimumY(2) - MinimumY(1), 2.4f, 2.6f);
            Assert.InRange(MinimumY(4) - MinimumY(3), 2.4f, 2.6f);
            Assert.DoesNotContain(outcome.Result.Issues, issue => issue.Kind == DxfLoadIssueKind.StyleDegraded);
        }
        finally
        {
            outcome?.Scene?.Dispose();
            File.Delete(path);
        }
    }

    private static string Save(Action<CadDocument> configure)
    {
        var document = new CadDocument();
        configure(document);
        foreach (var source in document.Entities.OfType<DxfTestText>().ToArray())
        {
            // The DXF writer omits inherited justification codes on adapter subclasses, so serialize the native type.
            var native = new TextEntity
            {
                Color = source.Color,
                Height = source.Height,
                HorizontalAlignment = source.HorizontalAlignment,
                InsertPoint = source.InsertPoint,
                Layer = source.Layer,
                LineType = source.LineType,
                LineTypeScale = source.LineTypeScale,
                LineWeight = source.LineWeight,
                Mirror = source.Mirror,
                Normal = source.Normal,
                ObliqueAngle = ((TextEntity)source).ObliqueAngle,
                Rotation = ((TextEntity)source).Rotation,
                Style = source.Style,
                Thickness = source.Thickness,
                Transparency = source.Transparency,
                Value = source.Value,
                VerticalAlignment = source.VerticalAlignment,
                WidthFactor = source.WidthFactor
            };
            if (source.HasAlignmentPoint)
                native.AlignmentPoint = source.AlignmentPoint;

            document.Entities.Remove(source);
            document.Entities.Add(native);
        }
        foreach (var source in document.Entities.OfType<DxfTestMText>().ToArray())
        {
            // Keep the DXF writer on ACadSharp's native type when adapters expose legacy enum aliases.
            var adapter = (ACadSharp.Entities.MText)source;
            var native = new ACadSharp.Entities.MText
            {
                AlignmentPoint = adapter.AlignmentPoint,
                AttachmentPoint = adapter.AttachmentPoint,
                BackgroundColor = adapter.BackgroundColor,
                BackgroundFillFlags = adapter.BackgroundFillFlags,
                BackgroundScale = adapter.BackgroundScale,
                BackgroundTransparency = adapter.BackgroundTransparency,
                Color = adapter.Color,
                DrawingDirection = adapter.DrawingDirection,
                Height = adapter.Height,
                HorizontalWidth = adapter.HorizontalWidth,
                InsertPoint = adapter.InsertPoint,
                IsAnnotative = adapter.IsAnnotative,
                Layer = adapter.Layer,
                LineSpacing = adapter.LineSpacing,
                LineSpacingStyle = adapter.LineSpacingStyle,
                LineType = adapter.LineType,
                LineTypeScale = adapter.LineTypeScale,
                LineWeight = adapter.LineWeight,
                Normal = adapter.Normal,
                RectangleHeight = adapter.RectangleHeight,
                RectangleWidth = adapter.RectangleWidth,
                Style = adapter.Style,
                Transparency = adapter.Transparency,
                Value = adapter.Value
            };
            document.Entities.Remove(source);
            document.Entities.Add(native);
        }
        foreach (var layer in document.Layers.OfType<DxfTestLayer>())
        {
            if (!layer.Transparency.IsByLayer && !layer.Transparency.IsByBlock)
            {
                var extendedData = new ExtendedData([new ExtendedDataInteger32(Transparency.ToAlphaValue(layer.Transparency))]);
                extendedData.AddControlStrings();
                layer.ExtendedData.Add("AcCmTransparency", extendedData);
            }
        }
        var path = Path.Combine(Path.GetTempPath(), $"cadviewer-{Guid.NewGuid():N}.dxf");
        var writerConfiguration = new DxfWriterConfiguration();
        writerConfiguration.AddHeaderVariable("$FILLMODE");
        DxfWriter.Write(path, document, configuration: writerConfiguration);
        return path;
    }

    private static string WriteMinimalPdfFixture()
    {
        const string pageContent = "1 0 0 rg\n10 10 20 20 re f\n";
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 50] /Resources << >> /Contents 4 0 R >>",
            $"<< /Length {Encoding.ASCII.GetByteCount(pageContent)} >>\nstream\n{pageContent}endstream"
        };

        using var stream = new MemoryStream();
        void WriteAscii(string value) => stream.Write(Encoding.ASCII.GetBytes(value));

        WriteAscii("%PDF-1.4\n");
        var offsets = new long[objects.Length + 1];
        for (var index = 0; index < objects.Length; index++)
        {
            offsets[index + 1] = stream.Position;
            WriteAscii($"{index + 1} 0 obj\n{objects[index]}\nendobj\n");
        }

        var xrefOffset = stream.Position;
        WriteAscii($"xref\n0 {offsets.Length}\n0000000000 65535 f \n");
        for (var index = 1; index < offsets.Length; index++)
            WriteAscii($"{offsets[index]:D10} 00000 n \n");
        WriteAscii($"trailer\n<< /Size {offsets.Length} /Root 1 0 R >>\nstartxref\n{xrefOffset}\n%%EOF\n");

        var path = Path.Combine(Path.GetTempPath(), $"cadviewer-underlay-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, stream.ToArray());
        return path;
    }

    private static DxfLoadOutcome LoadSampleDrawingWithoutCompanions(string samplePath)
    {
        var imagePath = Path.Combine(Path.GetDirectoryName(samplePath)!, "image.jpg");
        Assert.True(File.Exists(imagePath), $"Sample raster image was not found at {imagePath}.");
        var directory = Path.Combine(Path.GetTempPath(), $"cadviewer-sample-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var drawingPath = Path.Combine(directory, "sample.dxf");
            File.Copy(samplePath, drawingPath);
            File.Copy(imagePath, Path.Combine(directory, "image.jpg"));
            return DXFLoader.Load(drawingPath);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void RemoveRawEntityGroups(
        string path,
        string entityType,
        int matchGroupCode,
        string matchValue,
        params int[] groupCodes)
    {
        var lines = File.ReadAllLines(path).ToList();
        for (var entityStart = 0; entityStart + 1 < lines.Count; entityStart += 2)
        {
            if (lines[entityStart].Trim() != "0" ||
                !lines[entityStart + 1].Trim().Equals(entityType, StringComparison.OrdinalIgnoreCase))
                continue;

            var entityEnd = entityStart + 2;
            while (entityEnd + 1 < lines.Count && lines[entityEnd].Trim() != "0")
                entityEnd += 2;

            var matches = false;
            for (var index = entityStart + 2; index < entityEnd; index += 2)
            {
                if (int.Parse(lines[index].Trim(), CultureInfo.InvariantCulture) == matchGroupCode &&
                    lines[index + 1].Trim().Equals(matchValue, StringComparison.OrdinalIgnoreCase))
                {
                    matches = true;
                    break;
                }
            }
            if (!matches)
                continue;

            for (var index = entityStart + 2; index < entityEnd;)
            {
                if (groupCodes.Contains(int.Parse(lines[index].Trim(), CultureInfo.InvariantCulture)))
                {
                    lines.RemoveAt(index + 1);
                    lines.RemoveAt(index);
                    entityEnd -= 2;
                }
                else
                {
                    index += 2;
                }
            }

            File.WriteAllLines(path, lines);
            return;
        }

        throw new InvalidOperationException($"Could not find {entityType} entity matching group {matchGroupCode}='{matchValue}'.");
    }

    private static (float AxisSpan, float SideSpan) MeasureAlignedTextSpans(
        string path,
        XYZ expectedStart,
        XYZ expectedEnd,
        XYZ normal)
    {
        var outcome = DXFLoader.Load(path);
        Assert.True(outcome.Scene != null, outcome.Result.ErrorMessage ?? "The aligned text DXF did not load.");
        var scene = Assert.IsType<SceneGraph>(outcome.Scene);
        try
        {
            var entity = Assert.Single(scene.EntityMappings.Values);
            var vertices = GetTextMeshRanges(scene, entity).SelectMany(range => range).ToArray();
            Assert.NotEmpty(vertices);
            static Vec3 ToGpu(XYZ point) => new((float)point.X, (float)point.Y, (float)point.Z);

            var axis = ToGpu(expectedEnd - expectedStart);
            axis = axis.Normalized();
            var side = Vec3.Cross(ToGpu(normal), axis);
            side = side.Normalized();
            var origin = ToGpu(expectedStart);
            var axisValues = vertices.Select(point => Vec3.Dot(point - origin, axis)).ToArray();
            var sideValues = vertices.Select(point => Vec3.Dot(point - origin, side)).ToArray();
            return (axisValues.Max() - axisValues.Min(), sideValues.Max() - sideValues.Min());
        }
        finally
        {
            scene.Dispose();
        }
    }

    private static Vec3[] LoadTextGeometryFromPath(string path)
    {
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.NotNull(outcome.Scene);
            Assert.Equal(1, outcome.Result.LoadedEntityCount);
            var entity = Assert.Single(outcome.Scene!.EntityMappings.Values);
            return GetTextMeshRanges(outcome.Scene, entity).SelectMany(vertices => vertices).ToArray();
        }
        finally
        {
            outcome.Scene?.Dispose();
        }
    }

    private static Vec3[] LoadTextGeometry(string value, bool multiline)
    {
        EntityObject text = multiline
            ? new MText(value, new XY(10, 20), 5)
            : new Text(value, new XY(10, 20), 5);
        return LoadTextGeometry(text);
    }

    private static Vec3[] LoadTextGeometry(Text text) => LoadTextGeometry((EntityObject)text);

    private static Vec3[][] LoadTextMeshes(Text text)
    {
        var path = Save(document =>
        {
            if (text.Style != null)
                text.Style = RegisterTextStyle(document, text.Style);
            document.Entities.Add(text);
        });
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.NotNull(outcome.Scene);
            Assert.Equal(1, outcome.Result.LoadedEntityCount);
            var entity = Assert.Single(outcome.Scene!.EntityMappings.Values);
            return GetTextMeshRanges(outcome.Scene, entity);
        }
        finally
        {
            outcome.Scene?.Dispose();
            File.Delete(path);
        }
    }

    private static Vec3[] LoadTextGeometry(EntityObject text)
    {
        var path = Save(document =>
        {
            if (text is Text singleLineText && singleLineText.Style != null)
                singleLineText.Style = RegisterTextStyle(document, singleLineText.Style);
            if (text is MText multiLineText && multiLineText.Style != null)
                multiLineText.Style = RegisterTextStyle(document, multiLineText.Style);
            document.Entities.Add(text);
        });
        var outcome = DXFLoader.Load(path);

        try
        {
            Assert.NotNull(outcome.Scene);
            Assert.Equal(1, outcome.Result.LoadedEntityCount);
            var entity = Assert.Single(outcome.Scene!.EntityMappings.Values);
            return GetTextMeshRanges(outcome.Scene, entity).SelectMany(vertices => vertices).ToArray();
        }
        finally
        {
            outcome.Scene?.Dispose();
            File.Delete(path);
        }
    }

    private static Vec3[][] GetTextMeshRanges(SceneGraph scene, SceneEntity entity)
    {
        return scene.Layers.SelectMany(layer => layer.Drawables)
            .SelectMany(geometry => geometry.EntityRanges
                .Where(range => ReferenceEquals(range.Entity, entity))
                .Select(range => scene.Vertices.Skip(geometry.vertexOffset + (int)range.FirstVertex)
                    .Take((int)range.VertexCount)
                    .Select(vertex => vertex.Position)
                    .ToArray()))
            .Where(vertices => vertices.Length > 0)
            .ToArray();
    }

    private static TextStyle RegisterTextStyle(DxfDocument document, TextStyle source)
    {
        var copy = new TextStyle(source.Name)
        {
            BigFontFilename = source.BigFontFilename,
            Filename = source.Filename,
            Flags = source.Flags,
            Height = source.Height,
            LastHeight = source.LastHeight,
            MirrorFlag = source.MirrorFlag,
            ObliqueAngle = source.ObliqueAngle,
            TrueType = source.TrueType,
            Width = source.Width
        };

        var registered = document.TextStyles.TryAdd(copy);
        registered.BigFontFilename = copy.BigFontFilename;
        registered.Filename = copy.Filename;
        registered.Flags = copy.Flags;
        registered.Height = copy.Height;
        registered.LastHeight = copy.LastHeight;
        registered.MirrorFlag = copy.MirrorFlag;
        registered.ObliqueAngle = copy.ObliqueAngle;
        registered.TrueType = copy.TrueType;
        registered.Width = copy.Width;
        return registered;
    }

    private static DxfLoadOutcome LoadHatch(Hatch hatch, out string path)
    {
        path = Save(document => document.Entities.Add(hatch));
        return DXFLoader.Load(path);
    }

    private static Polyline2D Rectangle(double minX, double minY, double maxX, double maxY) => new DxfTestPolyline2D(
        [
            new XY(minX, minY),
            new XY(maxX, minY),
            new XY(maxX, maxY),
            new XY(minX, maxY)
        ],
        true);

    private static List<(Vec3 Start, Vec3 End)> GetLineSegments(SceneGraph scene)
    {
        var segments = new List<(Vec3 Start, Vec3 End)>();
        foreach (var mesh in scene.Layers.SelectMany(layer => layer.Drawables)
                     .Where(mesh => mesh.primitiveType == GeometryPrimitive.Lines))
        {
            for (var i = 0; i + 1 < (int)mesh.vertexCount; i += 2)
            {
                segments.Add((
                    scene.Vertices[mesh.vertexOffset + i].Position,
                    scene.Vertices[mesh.vertexOffset + i + 1].Position));
            }
        }
        return segments;
    }

    [Fact]
    public void LwPolylineConstantWidthAndPolyline2DDefaultWidthsEmitWideFill()
    {
        var lw = new LwPolyline { ConstantWidth = 2.0 };
        lw.Vertices.Add(new LwPolyline.Vertex(new XY(0, 0)));
        lw.Vertices.Add(new LwPolyline.Vertex(new XY(10, 0)));

        var poly2d = new Polyline2D { StartWidth = 2.0, EndWidth = 4.0 };
        poly2d.Vertices.Add(new Vertex2D(new XYZ(0, 10, 0)));
        poly2d.Vertices.Add(new Vertex2D(new XYZ(10, 10, 0)));

        var path = Save(document =>
        {
            document.Entities.Add(lw);
            document.Entities.Add(poly2d);
        });
        // ACadSharp's DxfWriter omits Polyline2D default StartWidth/EndWidth (groups 40/41),
        // while DxfReader parses them via DxfClassMap. Inject them to match AutoCAD DXF output.
        var dxfText = File.ReadAllText(path);
        var marker = "100\nAcDb2dPolyline\n";
        var eol = dxfText.Contains("\r\n") ? "\r\n" : "\n";
        marker = marker.Replace("\n", eol);
        Assert.Contains(marker, dxfText);
        dxfText = dxfText.Replace(marker, marker + $" 40{eol}2.0{eol} 41{eol}4.0{eol}");
        File.WriteAllText(path, dxfText);
        try
        {
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            Assert.Empty(outcome.Result.Issues);

            double WideFillArea(string handle)
            {
                var area = 0.0;
                foreach (var mesh in scene.Layers.SelectMany(l => l.Drawables)
                             .Where(m => m.primitiveType == GeometryPrimitive.Triangles &&
                                         m.RenderState.Role == GeometryRenderRole.WidePolylineFill))
                {
                    foreach (var range in mesh.EntityRanges.Where(r => r.Entity.Handle == handle))
                    {
                        var first = mesh.vertexOffset + (int)range.FirstVertex;
                        for (var i = first; i + 2 < first + (int)range.VertexCount; i += 3)
                        {
                            var a = scene.Vertices[i].Position;
                            var b = scene.Vertices[i + 1].Position;
                            var c = scene.Vertices[i + 2].Position;
                            area += Math.Abs((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) / 2.0;
                        }
                    }
                }
                return area;
            }

            Assert.InRange(Math.Abs(WideFillArea(Handle(lw.Handle)) - 20.0), 0, 0.1);
            Assert.InRange(Math.Abs(WideFillArea(Handle(poly2d.Handle)) - 30.0), 0, 0.1);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void ProjectUvMapsXyXzAndYzPlanesOntoTwoLargestAxes()
    {
        var tempDir = Directory.CreateTempSubdirectory("cadviewer-uv-");
        var texturePath = Path.Combine(tempDir.FullName, "white.png");
        File.WriteAllBytes(texturePath, Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="));
        try
        {
            using var scene = new SceneGraph();
            var layer = new SceneLayer("0");
            scene.Layers.Add(layer);
            var issues = new List<DxfLoadIssue>();
            using var fonts = new FontCatalog(tempDir.FullName, FontOptions.Default, issues);
            var context = new LoadContext(
                tempDir.FullName,
                issues,
                new HatchPatternCatalog(tempDir.FullName, [], CancellationToken.None),
                fonts);
            var material = new Material("UvTestMat")
            {
                DiffuseMapFileName = texturePath,
                ChannelFlags = MaterialChannelFlags.UseDiffuse,
                DiffuseColorMethod = ColorMethod.Override,
                DiffuseColor = new Color(255, 255, 255),
                DiffuseColorFactor = 1
            };

            void AssertPlaneUv(string name, Vec3[] triangles)
            {
                var before = layer.Drawables.Count;
                var entity = new Face3D { Material = material };
                Assert.True(GeometryWriter.AddTriangles(scene, layer, triangles, entity, generateMeshEdges: false, context: context));
                Assert.Equal(before + 1, layer.Drawables.Count);
                var mesh = layer.Drawables[^1];
                Assert.True(mesh.RenderState.MaterialTextureIndex >= 0);
                var uvs = new List<Vec2>();
                for (var i = mesh.vertexOffset; i < mesh.vertexOffset + (int)mesh.vertexCount; i++)
                    uvs.Add(scene.Vertices[i].TexCoord);
                Assert.True(uvs.Max(uv => uv.X) - uvs.Min(uv => uv.X) > 0.5f, $"UV X span too small for {name}");
                Assert.True(uvs.Max(uv => uv.Y) - uvs.Min(uv => uv.Y) > 0.5f, $"UV Y span too small for {name}");
            }

            AssertPlaneUv("XY", [new(0, 0, 0), new(10, 0, 0), new(10, 10, 0), new(0, 0, 0), new(10, 10, 0), new(0, 10, 0)]);
            AssertPlaneUv("XZ", [new(0, 0, 0), new(10, 0, 0), new(10, 0, 10), new(0, 0, 0), new(10, 0, 10), new(0, 0, 10)]);
            AssertPlaneUv("YZ", [new(0, 0, 0), new(0, 10, 0), new(0, 10, 10), new(0, 0, 0), new(0, 10, 10), new(0, 0, 10)]);
            Assert.Empty(issues);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void HighVertexDashedPolylineCompletesAndCapacityOverflowFallsBackToContinuous()
    {
        var dashed = new DxfLineType("HIGH_VERTEX_DASH", [new DxfTestLineTypeSegment(1.0), new DxfTestLineTypeSegment(-1.0)]);
        var polyline = new LwPolyline { LineType = dashed };
        for (var i = 0; i < 5000; i++)
            polyline.Vertices.Add(new LwPolyline.Vertex(new XY(i * 2.0, 0)));

        var path = Save(document =>
        {
            document.LineTypes.Add(dashed);
            document.Entities.Add(polyline);
        });
        try
        {
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            Assert.Empty(outcome.Result.Issues);
            var dashes = scene.Layers.SelectMany(l => l.Drawables)
                .Where(m => m.primitiveType == GeometryPrimitive.Lines &&
                            m.EntityRanges.Any(r => r.Entity.Handle == Handle(polyline.Handle)))
                .ToArray();
            Assert.NotEmpty(dashes);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }

        // Direct check: capacity overflow in AddDashedLineStrip returns false instead of dropping silently.
        using var overflowScene = new SceneGraph();
        var layer = new SceneLayer("0");
        overflowScene.Layers.Add(layer);
        var ok = GeometryWriter.AddDashedLineStrip(
            overflowScene,
            layer,
            [new Vec3(0, 0, 0), new Vec3(10_000_000_000f, 0, 0)],
            new Line(XYZ.Zero, new XYZ(10_000_000_000, 0, 0)),
            [1.0, -1.0],
            close: false,
            color: null);
        Assert.False(ok);
        Assert.Empty(overflowScene.Vertices);
    }

    [Fact]
    public void ComplexLinetypeSkipsPastEndGlyphsAndHonorsShapeRotationIsAbsolute()
    {
        var tempDir = Directory.CreateTempSubdirectory("cadviewer-cxf-abs-");
        try
        {
            // Short line with text complex linetype: no glyph vertices beyond end of line.
            var textStyle = new TextStyle("SHORT_TEXT_STYLE") { Filename = "simplex.shx" };
            var textLineType = new DxfLineType("SHORT_TEXT_LT", Array.Empty<DxfTestLineTypeSegment>());
            textLineType.AddSegment(new LineType.Segment { Length = 2 });
            textLineType.AddSegment(new LineType.Segment
            {
                Flags = LineTypeShapeFlags.Text,
                Length = -1,
                Offset = new XY(0, 0.5),
                Scale = 1,
                Style = textStyle,
                Text = "A"
            });
            textLineType.AddSegment(new LineType.Segment { Length = 7 });
            var shortLine = new Line(XYZ.Zero, new XYZ(2.5, 0, 0)) { LineType = textLineType };

            // Vertical line with custom asymmetric horizontal SHX shape (0x10 = east vector).
            WriteMinimalShxShapeFile(Path.Combine(tempDir.FullName, "asym.shx"), 130, 0x10);
            var shapeStyle = new TextStyle("ASYM_SHAPE_STYLE") { Filename = "asym.shx" };

            var absShapeLt = new DxfLineType("ABS_SHAPE_LT", Array.Empty<DxfTestLineTypeSegment>());
            absShapeLt.AddSegment(new LineType.Segment { Length = 4 });
            absShapeLt.AddSegment(new LineType.Segment
            {
                Flags = LineTypeShapeFlags.Shape | LineTypeShapeFlags.RotationIsAbsolute,
                Length = -2,
                ShapeNumber = 130,
                Scale = 2,
                Rotation = 0,
                Style = shapeStyle
            });
            absShapeLt.AddSegment(new LineType.Segment { Length = 4 });

            var relShapeLt = new DxfLineType("REL_SHAPE_LT", Array.Empty<DxfTestLineTypeSegment>());
            relShapeLt.AddSegment(new LineType.Segment { Length = 4 });
            relShapeLt.AddSegment(new LineType.Segment
            {
                Flags = LineTypeShapeFlags.Shape,
                Length = -2,
                ShapeNumber = 130,
                Scale = 2,
                Rotation = 0,
                Style = shapeStyle
            });
            relShapeLt.AddSegment(new LineType.Segment { Length = 4 });

            var absLine = new Line(new XYZ(0, 0, 0), new XYZ(0, 20, 0)) { LineType = absShapeLt };
            var relLine = new Line(new XYZ(10, 0, 0), new XYZ(10, 20, 0)) { LineType = relShapeLt };

            var generated = Save(document =>
            {
                document.TextStyles.Add(textStyle);
                document.TextStyles.Add(shapeStyle);
                document.LineTypes.Add(textLineType);
                document.LineTypes.Add(absShapeLt);
                document.LineTypes.Add(relShapeLt);
                document.Entities.Add(shortLine);
                document.Entities.Add(absLine);
                document.Entities.Add(relLine);
            });
            var path = Path.Combine(tempDir.FullName, Path.GetFileName(generated));
            File.Move(generated, path);

            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<SceneGraph>(outcome.Scene);

            Vec3[] RangePoints(string handle)
            {
                var list = new List<Vec3>();
                foreach (var mesh in scene.Layers.SelectMany(l => l.Drawables)
                             .Where(m => m.primitiveType == GeometryPrimitive.Lines))
                {
                    foreach (var range in mesh.EntityRanges.Where(r => r.Entity.Handle == handle))
                    {
                        var first = mesh.vertexOffset + (int)range.FirstVertex;
                        for (var i = first; i < first + (int)range.VertexCount; i++)
                            list.Add(scene.Vertices[i].Position);
                    }
                }
                return [.. list];
            }

            // Text station is at 2 + 1 = 3.0 > line length 2.5, so only the [0, 2] dash may be emitted.
            var shortPoints = RangePoints(Handle(shortLine.Handle));
            Assert.NotEmpty(shortPoints);
            Assert.All(shortPoints, p => Assert.True(p.X <= 2.01f && Math.Abs(p.Y) < 1e-3f, $"Unexpected past-the-end glyph vertex ({p.X}, {p.Y})"));

            var absShapeSegs = RangePoints(Handle(absLine.Handle))
                .Chunk(2)
                .Where(pair => pair.Length == 2 && Math.Abs(pair[0].X - pair[1].X) > 1e-3f)
                .ToArray();
            Assert.NotEmpty(absShapeSegs);
            Assert.All(absShapeSegs, pair =>
                Assert.True(Math.Abs(pair[1].X - pair[0].X) > Math.Abs(pair[1].Y - pair[0].Y)));

            var relShapeSegs = RangePoints(Handle(relLine.Handle))
                .Chunk(2)
                .Where(pair => pair.Length == 2 && Math.Abs(pair[0].Y - pair[1].Y) > 1e-3f && Math.Abs(pair[0].Y - pair[1].Y) < 3.0f)
                .ToArray();
            Assert.NotEmpty(relShapeSegs);
            Assert.All(relShapeSegs, pair =>
                Assert.True(Math.Abs(pair[1].Y - pair[0].Y) > Math.Abs(pair[1].X - pair[0].X)));
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void NestedByBlockColorLineWeightAndTopLevelByBlockResolveCorrectly()
    {
        var path = Save(document =>
        {
            var inner = new DxfTestBlock("ByBlockStyleInner");
            inner.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(10, 0, 0))
            {
                Color = ACadSharp.Color.ByBlock,
                LineWeight = Lineweight.ByBlock
            });
            document.BlockRecords.Add(inner);

            var middle = new DxfTestBlock("ByBlockStyleMiddle");
            middle.Entities.Add(new DxfTestInsert(inner, XYZ.Zero)
            {
                Color = new ACadSharp.Color(0, 200, 0),
                LineWeight = Lineweight.W50
            });
            document.BlockRecords.Add(middle);

            // Outer red/W100 must NOT override the concrete middle green/W50.
            var outerInsert = new DxfTestInsert(middle, XYZ.Zero)
            {
                Color = new ACadSharp.Color(255, 0, 0),
                LineWeight = Lineweight.W100
            };
            document.Entities.Add(outerInsert);

            // Top-level unresolved ByBlock INSERT resolves child color to ACI 7 white (255,255,255).
            var topLevelInsert = new DxfTestInsert(inner, new XYZ(0, 10, 0))
            {
                Color = ACadSharp.Color.ByBlock
            };
            document.Entities.Add(topLevelInsert);
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            Assert.Empty(outcome.Result.Issues);

            var lineMeshes = scene.Layers.SelectMany(l => l.Drawables)
                .Where(m => m.primitiveType is GeometryPrimitive.Lines or GeometryPrimitive.LineStrip)
                .ToArray();

            var lower = lineMeshes.First(m => Math.Abs(scene.Vertices[m.vertexOffset].Position.Y) < 1e-3f);
            var lowerAttr = scene.InstanceAttributes[(int)lower.firstInstance];
            Assert.Equal(0u, lowerAttr.Color & 0xFFu);
            Assert.Equal(200u, (lowerAttr.Color >> 8) & 0xFFu);
            Assert.Equal(0u, (lowerAttr.Color >> 16) & 0xFFu);
            Assert.Equal(LineweightMapping.ToScreenPixels((int)Lineweight.W50), lowerAttr.LineWidth);

            var upper = lineMeshes.First(m => Math.Abs(scene.Vertices[m.vertexOffset].Position.Y - 10f) < 1e-3f);
            var upperAttr = scene.InstanceAttributes[(int)upper.firstInstance];
            Assert.Equal(0x00FFFFFFu, upperAttr.Color & 0x00FFFFFFu);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void IndependentByBlockTransparencyAndXLineStyleInheritance()
    {
        var path = Save(document =>
        {
            var block = new DxfTestBlock("IndepTransBlock");
            // Explicit red + ByBlock transparency -> keeps red, inherits INSERT alpha.
            block.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(10, 0, 0))
            {
                Color = new ACadSharp.Color(255, 0, 0),
                Transparency = Transparency.ByBlock
            });
            // ByBlock color + explicit 50% transparency -> inherits INSERT green, keeps ~50% alpha.
            block.Entities.Add(new Line(new XYZ(0, 5, 0), new XYZ(10, 5, 0))
            {
                Color = ACadSharp.Color.ByBlock,
                Transparency = new Transparency(50)
            });
            // XLINE with explicit red + ByBlock weight -> keeps red, inherits INSERT W60.
            block.Entities.Add(new XLine(new XYZ(0, 2, 0), new XYZ(1, 0, 0))
            {
                Color = new ACadSharp.Color(255, 0, 0),
                LineWeight = Lineweight.ByBlock
            });
            document.BlockRecords.Add(block);

            document.Entities.Add(new DxfTestInsert(block, XYZ.Zero)
            {
                Color = new ACadSharp.Color(0, 255, 0),
                Transparency = new Transparency(60),
                LineWeight = Lineweight.W60
            });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            Assert.Empty(outcome.Result.Issues);

            var expectedInsertAlpha = (uint)Math.Round(40 * 255.0 / 100.0);
            var expectedChildAlpha = (uint)Math.Round(50 * 255.0 / 100.0);

            var finiteLines = scene.Layers.SelectMany(l => l.Drawables)
                .Where(m => !m.InfiniteLine.HasValue && m.primitiveType is GeometryPrimitive.Lines or GeometryPrimitive.LineStrip)
                .ToArray();

            var redLine = finiteLines.First(m => Math.Abs(scene.Vertices[m.vertexOffset].Position.Y) < 1e-3f);
            var redAttr = scene.InstanceAttributes[(int)redLine.firstInstance];
            Assert.Equal(255u, redAttr.Color & 0xFFu);
            Assert.Equal(0u, (redAttr.Color >> 8) & 0xFFu);
            Assert.Equal(expectedInsertAlpha, redAttr.Color >> 24);

            var greenLine = finiteLines.First(m => Math.Abs(scene.Vertices[m.vertexOffset].Position.Y - 5f) < 1e-3f);
            var greenAttr = scene.InstanceAttributes[(int)greenLine.firstInstance];
            Assert.Equal(0u, greenAttr.Color & 0xFFu);
            Assert.Equal(255u, (greenAttr.Color >> 8) & 0xFFu);
            Assert.Equal(expectedChildAlpha, greenAttr.Color >> 24);

            var xline = Assert.Single(scene.Layers.SelectMany(l => l.Drawables), m => m.InfiniteLine.HasValue);
            var xlineAttr = scene.InstanceAttributes[(int)xline.firstInstance];
            Assert.Equal(255u, xlineAttr.Color & 0xFFu);
            Assert.Equal(0u, (xlineAttr.Color >> 8) & 0xFFu);
            Assert.Equal(LineweightMapping.ToScreenPixels((int)Lineweight.W60), xlineAttr.LineWidth);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ExplodedAttributedBlockInheritsByBlockAndRespectsSortOrderAndTiltedMinsert()
    {
        var path = Save(document =>
        {
            var dashed = new DxfLineType("EXPLODE_DASH", [new DxfTestLineTypeSegment(2.0), new DxfTestLineTypeSegment(-2.0)]);
            document.LineTypes.Add(dashed);

            var block = new DxfTestBlock("ExplodeAttrBlock");
            var firstLine = new Line(new XYZ(0, 0, 0), new XYZ(8, 0, 0))
            {
                Color = ACadSharp.Color.ByBlock,
                LineWeight = Lineweight.ByBlock,
                LineType = document.LineTypes[LineType.ByBlockName],
                Transparency = Transparency.ByBlock
            };
            var secondLine = new Line(new XYZ(0, 2, 0), new XYZ(8, 2, 0))
            {
                Color = new ACadSharp.Color(0, 0, 255)
            };
            block.Entities.Add(firstLine);
            block.Entities.Add(secondLine);
            block.Entities.Add(new ACadSharp.Entities.AttributeDefinition { Tag = "TAG", Value = "V", Height = 1 });

            // Reverse draw order via SORTENTSTABLE: secondLine before firstLine.
            var sortTable = block.CreateSortEntitiesTable();
            sortTable.Add(secondLine, 1);
            sortTable.Add(firstLine, 2);
            document.BlockRecords.Add(block);

            var normal = new XYZ(0, 1, 1).Normalize();
            var insert = new DxfTestInsert(block, new XYZ(1, 2, 3))
            {
                Normal = normal,
                RowCount = 2,
                ColumnCount = 2,
                RowSpacing = 5,
                ColumnSpacing = 10,
                Color = new ACadSharp.Color(255, 128, 0),
                LineWeight = Lineweight.W50,
                LineType = dashed,
                Transparency = new Transparency(40)
            };
            document.Entities.Add(insert);
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            Assert.Empty(outcome.Result.Issues);

            var expectedAlpha = (uint)Math.Round(60 * 255.0 / 100.0);
            var inheritedMesh = scene.Layers.SelectMany(l => l.Drawables)
                .FirstOrDefault(m =>
                    m.primitiveType == GeometryPrimitive.Lines &&
                    scene.InstanceAttributes[(int)m.firstInstance].Color == CadViewer3D.Mathematics.Common.PackUnorm4x8(255, 128, 0, (int)expectedAlpha));
            Assert.NotNull(inheritedMesh);
            Assert.Equal(LineweightMapping.ToScreenPixels((int)Lineweight.W50),
                scene.InstanceAttributes[(int)inheritedMesh!.firstInstance].LineWidth);

            // Verify tilted MINSERT cells match transform * (local + (col*10, row*5, 0)).
            var doc = DxfReader.Read(path);
            var readInsert = doc.Entities.OfType<Insert>().Single();
            var baseTransform = readInsert.GetTransform();
            var expectedCell11 = baseTransform.ApplyTransform(new XYZ(10, 5, 0));
            var allPoints = scene.Vertices.Select(v => v.Position).ToArray();
            Assert.Contains(allPoints, p =>
                Math.Abs(p.X - (float)expectedCell11.X) < 1e-2f &&
                Math.Abs(p.Y - (float)expectedCell11.Y) < 1e-2f &&
                Math.Abs(p.Z - (float)expectedCell11.Z) < 1e-2f);

            // Verify SORTENTSTABLE placed blue secondLine before orange firstLine in cell 0.
            var blueMesh = scene.Layers.SelectMany(l => l.Drawables)
                .First(m => (scene.InstanceAttributes[(int)m.firstInstance].Color & 0x00FFFFFFu) == (CadViewer3D.Mathematics.Common.PackUnorm4x8(0, 0, 255, 255) & 0x00FFFFFFu));
            var blueKey = blueMesh.EntityRanges.Select(r => r.DrawOrderKey).Where(k => k is not null).Min();
            var orangeKey = inheritedMesh.EntityRanges.Select(r => r.DrawOrderKey).Where(k => k is not null).Min();
            Assert.NotNull(blueKey);
            Assert.NotNull(orangeKey);
            Assert.True(
                blueKey!.CompareTo(orangeKey!) < 0,
                $"Expected blue [{string.Join(",", blueKey.Components)}] < orange [{string.Join(",", orangeKey!.Components)}]");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void PeriodicClosedAndUnclampedSplinesAvoidZeroAndEndpointSpikes()
    {
        var periodic = new Spline([
            new XYZ(10, 10, 0),
            new XYZ(20, 10, 0),
            new XYZ(20, 20, 0),
            new XYZ(10, 20, 0)])
        {
            Degree = 3,
            Flags = SplineFlags.Closed | SplineFlags.Periodic
        };

        var periodicPoints = SplineTessellation.GetSplinePoints(periodic);
        Assert.True(periodicPoints.Count >= 8);
        Assert.All(periodicPoints, p =>
        {
            Assert.InRange(p.X, 9.5, 20.5);
            Assert.InRange(p.Y, 9.5, 20.5);
        });

        // Unclamped open cubic spline with 4 control points and knots [0..7].
        // Active domain is [knots[3], knots[4]] = [3, 4], so endpoints lie strictly inside the convex hull
        // (not spiking to (30, 0, 0)).
        var unclamped = new Spline([
            new XYZ(0, 0, 0),
            new XYZ(10, 10, 0),
            new XYZ(20, 10, 0),
            new XYZ(30, 0, 0)])
        {
            Degree = 3
        };
        unclamped.Knots.AddRange([0, 1, 2, 3, 4, 5, 6, 7]);
        var unclampedPoints = SplineTessellation.GetSplinePoints(unclamped);
        Assert.True(unclampedPoints.Count >= 2);
        Assert.True(unclampedPoints[0].X > 5.0 && unclampedPoints[0].Y > 5.0,
            $"Unexpected unclamped start spike: {unclampedPoints[0]}");
        Assert.True(unclampedPoints[^1].X < 25.0 && unclampedPoints[^1].Y > 5.0,
            $"Unexpected unclamped end spike: {unclampedPoints[^1]}");
    }

    [Fact]
    public void FitPointsOnlyAndSCurveSplinesEvaluateSmoothly()
    {
        var fitOnly = new Spline([]) { Degree = 3, KnotParametrization = KnotParametrization.Chord };
        fitOnly.FitPoints.AddRange([
            new XYZ(0, 0, 0),
            new XYZ(5, 6, 0),
            new XYZ(10, -4, 0),
            new XYZ(15, 2, 0)]);
        var fitPoints = SplineTessellation.GetSplinePoints(fitOnly);
        Assert.True(fitPoints.Count > 8, $"Expected smooth fit-point spline, got {fitPoints.Count} points");
        Assert.True(fitPoints.Max(p => p.Y) > 5.5);
        Assert.True(fitPoints.Min(p => p.Y) < -3.5);

        var sCurve = new Spline([
            new XYZ(0, 0, 0),
            new XYZ(3, 10, 0),
            new XYZ(7, -10, 0),
            new XYZ(10, 0, 0)])
        {
            Degree = 3
        };
        sCurve.Knots.AddRange([0, 0, 0, 0, 1, 1, 1, 1]);
        var sCurvePoints = SplineTessellation.GetSplinePoints(sCurve);
        Assert.True(sCurvePoints.Count >= 8, $"S-curve collapsed to {sCurvePoints.Count} points");
        Assert.True(sCurvePoints.Max(p => p.Y) > 2.5);
        Assert.True(sCurvePoints.Min(p => p.Y) < -2.5);
    }

    [Fact]
    public void PolyfaceMeshRespectsPerFaceColorAndLayer()
    {
        var polyface = new PolyfaceMesh(
            [
                new XYZ(0, 0, 0),
                new XYZ(5, 0, 0),
                new XYZ(5, 5, 0),
                new XYZ(10, 0, 0),
                new XYZ(15, 0, 0),
                new XYZ(15, 5, 0)
            ],
            [
                new short[] { 1, 2, 3 },
                new short[] { 4, 5, 6 }
            ]);
        var redLayer = new DxfLayer("FACE_RED") { Color = new ACadSharp.Color(255, 0, 0) };
        var blueLayer = new DxfLayer("FACE_BLUE") { Color = new ACadSharp.Color(0, 0, 255) };
        var faces = polyface.Faces.ToArray();
        faces[0].Layer = redLayer;
        faces[0].Color = new ACadSharp.Color(255, 10, 20);
        faces[1].Layer = blueLayer;
        faces[1].Color = ACadSharp.Color.ByLayer;

        var tempDir = Directory.CreateTempSubdirectory("cadviewer-polyface-");
        try
        {
            using var scene = new SceneGraph();
            var issues = new List<DxfLoadIssue>();
            using var fonts = new FontCatalog(tempDir.FullName, FontOptions.Default, issues);
            var context = new LoadContext(
                tempDir.FullName,
                issues,
                new HatchPatternCatalog(tempDir.FullName, [], CancellationToken.None),
                fonts);

            Assert.Equal(EntityConversionStatus.Converted, EntityConverterRegistry.Default.TryConvert(scene, polyface, polyface, context));
            var redMesh = Assert.Single(scene.Layers.Single(l => l.Name == "FACE_RED").Drawables,
                m => m.primitiveType == GeometryPrimitive.Triangles);
            var redColor = scene.InstanceAttributes[(int)redMesh.firstInstance].Color;
            Assert.Equal(CadViewer3D.Mathematics.Common.PackUnorm4x8(255, 10, 20, 255), redColor);

            var blueMesh = Assert.Single(scene.Layers.Single(l => l.Name == "FACE_BLUE").Drawables,
                m => m.primitiveType == GeometryPrimitive.Triangles);
            var blueColor = scene.InstanceAttributes[(int)blueMesh.firstInstance].Color;
            Assert.Equal(CadViewer3D.Mathematics.Common.PackUnorm4x8(0, 0, 255, 255), blueColor);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void NonUniformAndMirroredInsertsTransformNormalsAndFlipWinding()
    {
        var path = Save(document =>
        {
            var block = new DxfTestBlock("SlopedFaceBlock");
            // 45-degree sloped triangle: normal = normalize(1, 0, 1).
            block.Entities.Add(new Face3D
            {
                FirstCorner = new XYZ(0, 0, 1),
                SecondCorner = new XYZ(1, 0, 0),
                ThirdCorner = new XYZ(0, 1, 1),
                FourthCorner = new XYZ(0, 1, 1)
            });
            document.BlockRecords.Add(block);

            document.Entities.Add(new DxfTestInsert(block, XYZ.Zero) { XScale = 4, YScale = 1, ZScale = 1 });
            document.Entities.Add(new DxfTestInsert(block, new XYZ(10, 0, 0)) { XScale = -1, YScale = 1, ZScale = 1 });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            Assert.Empty(outcome.Result.Issues);

            var tris = scene.Layers.SelectMany(l => l.Drawables)
                .Where(m => m.primitiveType == GeometryPrimitive.Triangles)
                .ToArray();
            Assert.Equal(2, tris.Length);

            var scaled = tris.First(m => scene.Vertices[m.vertexOffset].Position.X < 5f);
            var sn = scene.Vertices[scaled.vertexOffset].Normal;
            // Inverse-transpose of diag(4,1,1) applied to (1,0,1) => normalize(1/4, 0, 1).
            var expectedLen = MathF.Sqrt(0.0625f + 1f);
            Assert.InRange(MathF.Abs(sn.X - 0.25f / expectedLen), 0, 1e-3f);
            Assert.InRange(MathF.Abs(sn.Z - 1f / expectedLen), 0, 1e-3f);

            var mirrored = tris.First(m => scene.Vertices[m.vertexOffset].Position.X > 5f);
            var mv0 = scene.Vertices[mirrored.vertexOffset];
            var mv1 = scene.Vertices[mirrored.vertexOffset + 1];
            var mv2 = scene.Vertices[mirrored.vertexOffset + 2];
            var geomNormal = Vec3.Cross(mv1.Position - mv0.Position, mv2.Position - mv0.Position);
            Assert.True(Vec3.Dot(geomNormal, mv0.Normal) > 0f,
                $"Mirrored triangle winding {geomNormal} disagrees with normal {mv0.Normal}");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ScaledMinsertUsesUnscaledOcsSpacingAndAttributeAlignmentUsesOcs()
    {
        var path = Save(document =>
        {
            var block = new DxfTestBlock("UnscaledMinsertBlock");
            block.Entities.Add(new Line(XYZ.Zero, new XYZ(1, 0, 0)));
            document.BlockRecords.Add(block);

            document.Entities.Add(new DxfTestInsert(block, XYZ.Zero)
            {
                XScale = 2,
                YScale = 3,
                ColumnCount = 2,
                RowCount = 2,
                ColumnSpacing = 10,
                RowSpacing = 5
            });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            Assert.Empty(outcome.Result.Issues);

            // Unscaled OCS spacing: cells start at (0,0), (10,0), (0,5), (10,5) (NOT (20,0)/(0,15)).
            var pts = scene.Vertices.Select(v => v.Position).ToArray();
            Assert.Contains(pts, p => Nearly(p, 10, 0));
            Assert.Contains(pts, p => Nearly(p, 0, 5));
            Assert.Contains(pts, p => Nearly(p, 10, 5));
            Assert.DoesNotContain(pts, p => Math.Abs(p.X - 20f) < 1e-2f);
            Assert.DoesNotContain(pts, p => Math.Abs(p.Y - 15f) < 1e-2f);
        }
        finally
        {
            File.Delete(path);
        }

        // Verify RestoreAttributeAlignmentFromDefinition converts WCS direction into attribute OCS.
        var tiltedNormal = new XYZ(0, 1, 0);
        var attBlock = new BlockRecord("TiltedAttBlock");
        attBlock.Entities.Add(new ACadSharp.Entities.AttributeDefinition
        {
            Tag = "T",
            InsertPoint = XYZ.Zero,
            AlignmentPoint = new XYZ(10, 0, 0),
            Normal = tiltedNormal,
            HorizontalAlignment = TextHorizontalAlignment.Aligned
        });
        var attInsert = new Insert(attBlock) { InsertPoint = XYZ.Zero };
        var attr = new AttributeEntity
        {
            Tag = "T",
            InsertPoint = XYZ.Zero,
            AlignmentPoint = XYZ.Zero,
            Normal = tiltedNormal,
            HorizontalAlignment = TextHorizontalAlignment.Aligned
        };
        var restore = typeof(BlockInstancing).GetMethod(
            "RestoreAttributeAlignmentFromDefinition",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        restore.Invoke(null, [attInsert, attr]);
        var expectedWorldSpan = DxfGeometryTransform.OcsToWorld(new XYZ(10, 0, 0), tiltedNormal) -
                                DxfGeometryTransform.OcsToWorld(XYZ.Zero, tiltedNormal);
        var actualWorldSpan = DxfGeometryTransform.OcsToWorld(attr.AlignmentPoint, tiltedNormal) -
                              DxfGeometryTransform.OcsToWorld(attr.InsertPoint, tiltedNormal);
        Assert.InRange(Math.Abs(actualWorldSpan.X - expectedWorldSpan.X), 0, 1e-6);
        Assert.InRange(Math.Abs(actualWorldSpan.Y - expectedWorldSpan.Y), 0, 1e-6);
        Assert.InRange(Math.Abs(actualWorldSpan.Z - expectedWorldSpan.Z), 0, 1e-6);
    }

    [Fact]
    public void PaperLayoutAssociatesAttributesFiltersBorderLayersAndValidatesViewDirection()
    {
        var path = Save(document =>
        {
            var offLayer = new DxfLayer("VP_OFF") { IsOn = false };
            document.Layers.Add(offLayer);
            var layout = new Layout("LayoutTest") { TabOrder = 1 };
            var paperBlock = layout.AssociatedBlock;

            // Viewport on OFF layer + invalid zero ViewDirection viewport.
            var hiddenVp = new Viewport
            {
                Layer = offLayer,
                Center = new XYZ(50, 50, 0),
                Width = 40,
                Height = 30,
                ViewHeight = 20,
                ViewDirection = XYZ.AxisZ,
                ActiveStatus = 1
            };
            var badVp = new Viewport
            {
                Center = new XYZ(10, 10, 0),
                Width = 10,
                Height = 10,
                ViewHeight = 10,
                ViewDirection = XYZ.Zero,
                ActiveStatus = 1
            };
            paperBlock.Entities.Add(hiddenVp);
            paperBlock.Entities.Add(badVp);

            // Paper-space INSERT followed by top-level ATTRIB.
            var block = new DxfTestBlock("PaperAttrBlock");
            block.Entities.Add(new ACadSharp.Entities.AttributeDefinition { Tag = "PN", Value = "DEF", Height = 2 });
            document.BlockRecords.Add(block);
            var insert = new DxfTestInsert(block, new XYZ(10, 10, 0));
            paperBlock.Entities.Add(insert);
            paperBlock.Entities.Add(new AttributeEntity
            {
                Tag = "PN",
                Value = "A1",
                Height = 2,
                InsertPoint = new XYZ(10, 10, 0)
            });
            paperBlock.Entities.Add(new Seqend());

            document.Layouts.Add(layout);
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var layoutScene = Assert.Single(outcome.Layouts!);
            try
            {
                // Invalid ViewDirection viewport reported and skipped.
                Assert.Single(layoutScene.Viewports);
                Assert.Contains(outcome.Result.Issues, i => i.EntityType == "VIEWPORT" && i.Kind == DxfLoadIssueKind.StyleDegraded);

                // Border scene inherits document layer OFF state.
                var borderLayer = layoutScene.ViewportBorderScene.Layers.Single(l => l.Name == "VP_OFF");
                Assert.False(borderLayer.Enable);

                // Sequential top-level ATTRIB in paper space produced text geometry.
                Assert.NotEmpty(layoutScene.PaperScene.Vertices);
            }
            finally
            {
                layoutScene.PaperScene.Dispose();
                layoutScene.PaperSheetScene?.Dispose();
                layoutScene.ViewportBorderScene.Dispose();
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void WidePolylineClosedSquareAndOpenLShapeMiterWithoutInternalCaps()
    {
        var path = Save(document =>
        {
            var square = new LwPolyline { ConstantWidth = 2.0, IsClosed = true };
            square.Vertices.Add(new LwPolyline.Vertex(new XY(0, 0)));
            square.Vertices.Add(new LwPolyline.Vertex(new XY(10, 0)));
            square.Vertices.Add(new LwPolyline.Vertex(new XY(10, 10)));
            square.Vertices.Add(new LwPolyline.Vertex(new XY(0, 10)));
            document.Entities.Add(square);

            var lShape = new LwPolyline { ConstantWidth = 2.0, IsClosed = false };
            lShape.Vertices.Add(new LwPolyline.Vertex(new XY(30, 0)));
            lShape.Vertices.Add(new LwPolyline.Vertex(new XY(40, 0)));
            lShape.Vertices.Add(new LwPolyline.Vertex(new XY(40, 10)));
            document.Entities.Add(lShape);
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            Assert.Empty(outcome.Result.Issues);

            // Closed 10x10 square with width 2: outer 12x12 - inner 8x8 = 80, 8 outline segments (no corner cross-caps).
            var fills = scene.Layers.SelectMany(l => l.Drawables)
                .Where(m => m.RenderState.Role == GeometryRenderRole.WidePolylineFill)
                .ToArray();
            var squareFill = fills.First(m => scene.Vertices[m.vertexOffset].Position.X < 20f);
            Assert.InRange(Math.Abs(TriangleArea(MeshPoints(scene, squareFill)) - 80.0), 0, 0.1);
            var squareFillPts = MeshPoints(scene, squareFill);
            Assert.Contains(squareFillPts, p => Nearly(p, -1, -1));
            Assert.Contains(squareFillPts, p => Nearly(p, 11, 11));

            // Coalesced WidePolylineOutline holds both entities; verify per-X-range vertex counts.
            var outlineVerts = scene.Layers.SelectMany(l => l.Drawables)
                .Where(m => m.RenderState.Role == GeometryRenderRole.WidePolylineOutline)
                .SelectMany(m => MeshPoints(scene, m))
                .ToArray();
            Assert.Equal(16, outlineVerts.Count(p => p.X < 20f));
            Assert.Equal(12, outlineVerts.Count(p => p.X > 20f));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void BlockColorOverridePreservedAndStyleResolverDefaultsToAci7()
    {
        // Item 20: ByBlock / ByLayer without a layer resolves to ACI 7 white (255,255,255,255).
        Assert.Equal(0xFFFFFFFFu, StyleResolver.GetColor(ACadSharp.Color.ByBlock, null));
        Assert.Equal(0xFFFFFFFFu, StyleResolver.GetColor(ACadSharp.Color.ByLayer, null));

        // Item 19: Explicit color override (e.g., Wipeout background) inside a red ByBlock INSERT is NOT overwritten.
        var path = Save(document =>
        {
            var block = new DxfTestBlock("WipeoutOverrideBlock");
            var boundary = new ClippingBoundary([new XY(-0.5, -0.5), new XY(0.5, 0.5)]);
            var wipeout = new Wipeout(boundary)
            {
                Color = ACadSharp.Color.ByBlock,
                InsertPoint = XYZ.Zero,
                UVector = new XYZ(10, 0, 0),
                VVector = new XYZ(0, 10, 0),
                Size = new XY(1, 1)
            };
            block.Entities.Add(wipeout);
            document.BlockRecords.Add(block);

            document.Entities.Add(new DxfTestInsert(block, XYZ.Zero) { Color = new ACadSharp.Color(255, 0, 0) });
        });

        try
        {
            var outcome = DXFLoader.Load(path);
            using var scene = Assert.IsType<SceneGraph>(outcome.Scene);
            var wipeoutFill = Assert.Single(scene.Layers.SelectMany(l => l.Drawables),
                m => m.RenderState.IsWipeout && m.primitiveType == GeometryPrimitive.Triangles);
            Assert.Equal(
                ViewportBackground.DefaultPackedColor,
                scene.InstanceAttributes[(int)wipeoutFill.firstInstance].Color);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SortEntitiesTableUsesLinearLookupAndPreservesReversedOrder()
    {
        var block = new BlockRecord("LargeSortBlock");
        var sortTable = block.CreateSortEntitiesTable();
        const int count = 2000;
        var lines = new Line[count];
        for (var i = 0; i < count; i++)
        {
            var line = new Line(new XYZ(0, i, 0), new XYZ(1, i, 0));
            lines[i] = line;
            block.Entities.Add(line);
            sortTable.Add(line, (ulong)(count - i));
        }

        var ordered = BlockInstancing.GetBlockEntitiesInDrawOrder(block);
        Assert.Equal(count, ordered.Length);
        Assert.Same(lines[^1], ordered[0]);
        Assert.Same(lines[0], ordered[^1]);
    }

    private static bool SegmentMatches(
        (Vec3 Start, Vec3 End) segment,
        float startX,
        float startY,
        float endX,
        float endY,
        float tolerance = 1e-4f)
    {
        bool Near(Vec3 point, float x, float y) =>
            Math.Abs(point.X - x) < tolerance && Math.Abs(point.Y - y) < tolerance;

        return Near(segment.Start, startX, startY) && Near(segment.End, endX, endY) ||
               Near(segment.Start, endX, endY) && Near(segment.End, startX, startY);
    }

    private static bool PointInTriangle(
        Vec2 point,
        Vec3 a,
        Vec3 b,
        Vec3 c)
    {
        static float Cross(Vec2 p1, Vec2 p2, Vec2 p3)
        {
            return (p2.X - p1.X) * (p3.Y - p1.Y) - (p2.Y - p1.Y) * (p3.X - p1.X);
        }

        var va = new Vec2(a.X, a.Y);
        var vb = new Vec2(b.X, b.Y);
        var vc = new Vec2(c.X, c.Y);
        var first = Cross(va, vb, point);
        var second = Cross(vb, vc, point);
        var third = Cross(vc, va, point);
        return first >= -1e-5f && second >= -1e-5f && third >= -1e-5f ||
               first <= 1e-5f && second <= 1e-5f && third <= 1e-5f;
    }
}

public sealed class SceneTests
{
    [Fact]
    public void UpdateAabbRecomputesAfterSceneContentsChange()
    {
        var scene = new Scene();
        var firstLayer = new SceneLayer("first");
        scene.Layers.Add(firstLayer);
        scene.Vertices.Add(new CadViewer3D.Scene.Vertex(100, 100, 0));
        var firstMesh = new GpuMesh { vertexOffset = 0, vertexCount = 1 };
        firstLayer.Drawables.Add(firstMesh);
        scene.UpdateAABB();

        scene.Reset();
        var secondLayer = new SceneLayer("second");
        scene.Layers.Add(secondLayer);
        scene.Vertices.Add(new CadViewer3D.Scene.Vertex(-5, -6, 0));
        var secondMesh = new GpuMesh { vertexOffset = 0, vertexCount = 1 };
        secondLayer.Drawables.Add(secondMesh);
        scene.UpdateAABB();

        Assert.Equal(new Vec3(-5, -6, 0), scene.AABB.Min);
        Assert.Equal(new Vec3(-5, -6, 0), scene.AABB.Max);
        scene.Dispose();
    }
}
