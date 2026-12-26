// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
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
using DxfColor = ACadSharp.Color;

namespace CADViewerControl.Tests;

public sealed class Batch3BAnnotationAndTableRegressionTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("CADViewer_Batch3B_");
    private int nextId;

    [Fact]
    public void DimensionFallbackRendersLinesArrowheadsPrefixesAndMText()
    {
        var path = Save(doc =>
        {
            var dimStyle = new DimensionStyle("FallbackStyle")
            {
                TextHeight = 2.5,
                ArrowSize = 2.0,
                ScaleFactor = 1.0,
                DimensionLineColor = new DxfColor(1),
                TextColor = new DxfColor(3)
            };
            doc.DimensionStyles.Add(dimStyle);

            var linear = new DimensionLinear
            {
                FirstPoint = new XYZ(0, 0, 0),
                SecondPoint = new XYZ(20, 0, 0),
                DefinitionPoint = new XYZ(20, 10, 0),
                TextMiddlePoint = new XYZ(10, 12, 0),
                Rotation = 0,
                Style = dimStyle,
                Text = @"<>{\C2;mm}"
            };
            doc.Entities.Add(linear);

            var radius = new DimensionRadius
            {
                DefinitionPoint = new XYZ(0, 30, 0),
                AngleVertex = new XYZ(15, 30, 0),
                TextMiddlePoint = new XYZ(7.5, 33, 0),
                Style = dimStyle
            };
            doc.Entities.Add(radius);

            var diameter = new DimensionDiameter
            {
                DefinitionPoint = new XYZ(0, 50, 0),
                AngleVertex = new XYZ(20, 50, 0),
                TextMiddlePoint = new XYZ(10, 53, 0),
                Style = dimStyle
            };
            doc.Entities.Add(diameter);
        });

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.Contains(outcome.Result.Issues, i => i.Message.Contains("Dimension block was unavailable", StringComparison.Ordinal));

        var red = Common.PackUnorm4x8(255, 0, 0, 255);
        var green = Common.PackUnorm4x8(0, 255, 0, 255);
        var yellow = Common.PackUnorm4x8(255, 255, 0, 255);

        var dims = scene.Entities.Where(e => e.EntityType != null && e.EntityType.StartsWith("Dimension", StringComparison.Ordinal)).ToArray();
        Assert.Equal(3, dims.Length);

        var linearDrawables = GetEntityDrawables(scene, dims[0]);
        Assert.Contains(linearDrawables, d => d.RenderState.Role == GeometryRenderRole.Standard && GetColor(scene, d) == red);
        Assert.Contains(linearDrawables, d => d.RenderState.Role == GeometryRenderRole.AnnotationFill && GetColor(scene, d) == red);
        Assert.Contains(linearDrawables, d => GetColor(scene, d) == green);
        Assert.Contains(linearDrawables, d => GetColor(scene, d) == yellow);

        // Radius & diameter each emit dimension line + arrowhead triangles.
        Assert.Contains(GetEntityDrawables(scene, dims[1]), d => d.RenderState.Role == GeometryRenderRole.AnnotationFill);
        Assert.Contains(GetEntityDrawables(scene, dims[2]), d => d.RenderState.Role == GeometryRenderRole.AnnotationFill);
    }

    [Fact]
    public void DimensionBlockHonorsInsertionPointAndPreservesNestedByBlock()
    {
        var path = Save(doc =>
        {
            var dimBlock = new BlockRecord("*D100");
            dimBlock.Entities.Add(new Line(XYZ.Zero, new XYZ(10, 0, 0)) { Color = DxfColor.ByBlock });
            doc.BlockRecords.Add(dimBlock);

            var dim = new DimensionAligned(new XYZ(0, 0, 0), new XYZ(10, 0, 0))
            {
                Block = dimBlock,
                InsertionPoint = new XYZ(50, 20, 0),
                Color = DxfColor.ByBlock
            };

            var outerBlock = new BlockRecord("OuterDimBlock");
            outerBlock.Entities.Add(dim);
            doc.BlockRecords.Add(outerBlock);

            doc.Entities.Add(new Insert(outerBlock) { Color = new DxfColor(5) }); // Blue outer INSERT.
        });

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        var blue = Common.PackUnorm4x8(0, 0, 255, 255);
        var insert = Assert.Single(scene.Entities, e => e.EntityType == "Insert");
        var pts = GetEntityPoints(scene, insert);
        Assert.NotEmpty(pts);
        Assert.InRange(pts.Min(p => p.X), 49.5f, 50.5f);
        Assert.InRange(pts.Max(p => p.X), 59.5f, 60.5f);
        Assert.InRange(pts.Min(p => p.Y), 19.5f, 20.5f);
        Assert.Contains(GetEntityDrawables(scene, insert), d => GetColor(scene, d) == blue);
    }

    [Fact]
    public void LeaderSupportsSplineDimScaleThreeToOneArrowAndNoneBlock()
    {
        var doc = new CadDocument();
        var noneBlock = new BlockRecord("_NONE");
        doc.BlockRecords.Add(noneBlock);

        var scaledStyle = new DimensionStyle("ScaledLeader") { ArrowSize = 2.0, ScaleFactor = 3.0 };
        var noneStyle = new DimensionStyle("NoneLeader") { ArrowSize = 2.0, ScaleFactor = 1.0, LeaderArrow = noneBlock };
        doc.DimensionStyles.Add(scaledStyle);
        doc.DimensionStyles.Add(noneStyle);

        var splineLeader = new Leader
        {
            PathType = LeaderPathType.Spline,
            ArrowHeadEnabled = true,
            Style = scaledStyle
        };
        splineLeader.Vertices.AddRange([new XYZ(0, 0, 0), new XYZ(10, 10, 0), new XYZ(25, 0, 0)]);
        doc.Entities.Add(splineLeader);

        var noneLeader = new Leader
        {
            PathType = LeaderPathType.StraightLineSegments,
            ArrowHeadEnabled = true,
            Style = noneStyle
        };
        noneLeader.Vertices.AddRange([new XYZ(40, 0, 0), new XYZ(50, 10, 0)]);
        doc.Entities.Add(noneLeader);

        using var scene = new Scene();
        var issues = new List<DxfLoadIssue>();
        using var fonts = new FontCatalog(directory.FullName, FontOptions.Default, issues);
        var context = new LoadContext(directory.FullName, issues, new HatchPatternCatalog(directory.FullName, [], CancellationToken.None), fonts);

        context.CurrentSceneEntityId = scene.RegisterSceneEntity("1", "Leader", "0");
        Assert.True(DXFLoader.ConvertNestedEntity(scene, splineLeader, splineLeader, context));
        context.CurrentSceneEntityId = scene.RegisterSceneEntity("2", "Leader", "0");
        Assert.True(DXFLoader.ConvertNestedEntity(scene, noneLeader, noneLeader, context));

        Assert.Empty(issues);
        var entities = scene.Entities.ToArray();
        var e1 = entities[0];
        var e2 = entities[1];

        var splineLine = Assert.Single(GetEntityDrawables(scene, e1), d => d.primitiveType == GeometryPrimitive.LineStrip);
        Assert.True(splineLine.vertexCount > 3, $"Expected tessellated spline leader (vertices={splineLine.vertexCount}).");

        // 3:1 arrow at DIMSCALE=3, ArrowSize=2 => length=6, width=2 (halfWidth=1).
        var arrowPts = GetRolePoints(scene, e1, GeometryRenderRole.AnnotationFill);
        Assert.Equal(3, arrowPts.Length);
        var length = (arrowPts[0] - (arrowPts[1] + arrowPts[2]) * 0.5f).Length;
        var width = (arrowPts[1] - arrowPts[2]).Length;
        Assert.InRange(length, 5.9f, 6.1f);
        Assert.InRange(width, 1.9f, 2.1f);

        Assert.Empty(GetRolePoints(scene, e2, GeometryRenderRole.AnnotationFill));
    }

    [Fact]
    public void MultiLeaderHandlesToleranceInvisibleSplineOverridesNoDuplicateDoglegNoneArrowAndFrame()
    {
        var doc = new CadDocument();
        var noneBlock = new BlockRecord("_NONE");
        doc.BlockRecords.Add(noneBlock);

        var ml = new MultiLeader
        {
            ContentType = LeaderContentType.Tolerance,
            Arrowhead = noneBlock,
            PropertyOverrideFlags = MultiLeaderPropertyOverrideFlags.Arrowhead |
                                    MultiLeaderPropertyOverrideFlags.EnableLanding |
                                    MultiLeaderPropertyOverrideFlags.EnableDogleg |
                                    MultiLeaderPropertyOverrideFlags.TextFrame,
            EnableLanding = true,
            EnableDogleg = true,
            TextFrame = true
        };
        ml.ContextData.TextLabel = "%%v0.1%%vA";
        ml.ContextData.TextLocation = new XYZ(40, 20, 0);
        ml.ContextData.TextNormal = XYZ.AxisZ;
        ml.ContextData.Direction = XYZ.AxisX;

        var root = new MultiLeaderObjectContextData.LeaderRoot
        {
            ConnectionPoint = new XYZ(20, 20, 0),
            Direction = XYZ.AxisX,
            LandingDistance = 10
        };
        var line1 = new MultiLeaderObjectContextData.LeaderLine
        {
            OverrideFlags = LeaderLinePropertOverrideFlags.LineColor | LeaderLinePropertOverrideFlags.PathType,
            LineColor = new DxfColor(1),
            PathType = MultiLeaderPathType.Spline
        };
        line1.Points.Add(new XYZ(0, 0, 0));
        line1.Points.Add(new XYZ(10, 15, 0));
        var line2 = new MultiLeaderObjectContextData.LeaderLine
        {
            OverrideFlags = LeaderLinePropertOverrideFlags.LineColor,
            LineColor = new DxfColor(3)
        };
        line2.Points.Add(new XYZ(0, 30, 0));
        var lineInvisible = new MultiLeaderObjectContextData.LeaderLine
        {
            OverrideFlags = LeaderLinePropertOverrideFlags.PathType | LeaderLinePropertOverrideFlags.LineColor,
            LineColor = new DxfColor(6),
            PathType = MultiLeaderPathType.Invisible
        };
        lineInvisible.Points.Add(new XYZ(-50, -50, 0));
        root.Lines.Add(line1);
        root.Lines.Add(line2);
        root.Lines.Add(lineInvisible);
        ml.ContextData.LeaderRoots.Add(root);

        using var scene = new Scene();
        var issues = new List<DxfLoadIssue>();
        using var fonts = new FontCatalog(directory.FullName, FontOptions.Default, issues);
        var context = new LoadContext(directory.FullName, issues, new HatchPatternCatalog(directory.FullName, [], CancellationToken.None), fonts);
        context.CurrentSceneEntityId = scene.RegisterSceneEntity("1", "MultiLeader", "0");
        Assert.True(DXFLoader.ConvertNestedEntity(scene, ml, ml, context));

        Assert.DoesNotContain(issues, i => i.Message.Contains("Custom MULTILEADER arrowhead", StringComparison.Ordinal));
        var entity = Assert.Single(scene.Entities, e => e.EntityType == "MultiLeader");
        var drawables = GetEntityDrawables(scene, entity);

        // Red spline line, green line, single dogleg (no magenta invisible line).
        var red = Common.PackUnorm4x8(255, 0, 0, 255);
        var green = Common.PackUnorm4x8(0, 255, 0, 255);
        var magenta = Common.PackUnorm4x8(255, 0, 255, 255);
        Assert.Contains(drawables, d => GetColor(scene, d) == red && d.vertexCount > 3);
        Assert.Contains(drawables, d => GetColor(scene, d) == green);
        Assert.DoesNotContain(drawables, d => GetColor(scene, d) == magenta);

        // Dogleg segment from (20,20) to (30,20) emitted only once.
        var doglegCount = drawables.Count(d =>
        {
            if (d.primitiveType != GeometryPrimitive.LineStrip || d.vertexCount != 2)
                return false;
            var a = scene.Vertices[d.vertexOffset].Position;
            var b = scene.Vertices[d.vertexOffset + 1].Position;
            return Math.Abs(a.X - 20f) < 1e-3f && Math.Abs(b.X - 30f) < 1e-3f;
        });
        Assert.Equal(1, doglegCount);

        // Tolerance content rendered with AnnotationLine frame.
        Assert.Contains(drawables, d => d.RenderState.Role == GeometryRenderRole.AnnotationLine);
    }

    [Fact]
    public void ToleranceUsesStyleColorsGapDedupesSharedBordersAndHasPlanarSemantics()
    {
        var path = Save(doc =>
        {
            var style = new DimensionStyle("TolStyle")
            {
                TextHeight = 2.0,
                ScaleFactor = 1.0,
                DimensionLineColor = new DxfColor(1),
                TextColor = new DxfColor(3),
                DimensionLineGap = 1.0
            };
            doc.DimensionStyles.Add(style);
            doc.Entities.Add(new Tolerance
            {
                Text = "%%v0.1%%vA^J%%v0.2%%vB",
                Style = style,
                InsertionPoint = XYZ.Zero,
                Direction = XYZ.AxisX,
                Normal = XYZ.AxisZ
            });
        });

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        var entity = Assert.Single(scene.Entities, e => e.EntityType == "Tolerance");
        var drawables = GetEntityDrawables(scene, entity);

        var red = Common.PackUnorm4x8(255, 0, 0, 255);
        var green = Common.PackUnorm4x8(0, 255, 0, 255);
        var frameDrawable = Assert.Single(drawables, d => d.RenderState.Role == GeometryRenderRole.AnnotationLine && GetColor(scene, d) == red);
        Assert.Contains(drawables, d => d.RenderState.Role == GeometryRenderRole.AnnotationLine && GetColor(scene, d) == green);
        Assert.All(drawables, d => Assert.True(d.IsPlanar2D));

        // Verify no duplicate horizontal border segment at the shared row boundary (y = -2).
        var segments = new HashSet<string>();
        var duplicateFound = false;
        foreach (var r in frameDrawable.EntityRanges.Where(r => r.Entity.Id == entity.Id))
        {
            for (var i = 0; i + 1 < (int)r.VertexCount; i += 2)
            {
                var p0 = scene.Vertices[frameDrawable.vertexOffset + (int)r.FirstVertex + i].Position;
                var p1 = scene.Vertices[frameDrawable.vertexOffset + (int)r.FirstVertex + i + 1].Position;
                var k1 = $"{Math.Round(p0.X, 3)},{Math.Round(p0.Y, 3)}";
                var k2 = $"{Math.Round(p1.X, 3)},{Math.Round(p1.Y, 3)}";
                var edgeKey = string.CompareOrdinal(k1, k2) <= 0 ? $"{k1}|{k2}" : $"{k2}|{k1}";
                if (!segments.Add(edgeKey))
                    duplicateFound = true;
            }
        }
        Assert.False(duplicateFound, "Expected adjacent Tolerance rows not to duplicate shared horizontal border.");
    }

    [Fact]
    public void TableEntityWithoutCachedBlockSynthesizesGridMergesAndCellText()
    {
        var doc = new CadDocument();
        var table = new TableEntity
        {
            InsertPoint = new XYZ(10, 50, 0),
            Color = new DxfColor(2)
        };
        table.Columns.Add(new TableEntity.Column { Width = 20 });
        table.Columns.Add(new TableEntity.Column { Width = 30 });
        var row0 = new TableEntity.Row { Height = 10 };
        var titleCell = new TableEntity.Cell();
        var titleContent = new TableEntity.CellContent();
        titleContent.CadValue.SetValue("TITLE");
        titleCell.Contents.Add(titleContent);
        row0.Cells.Add(titleCell);
        row0.Cells.Add(new TableEntity.Cell());

        var row1 = new TableEntity.Row { Height = 8 };
        var c10 = new TableEntity.Cell();
        var c10Content = new TableEntity.CellContent();
        c10Content.CadValue.SetValue("A");
        c10.Contents.Add(c10Content);
        var c11 = new TableEntity.Cell();
        var c11Content = new TableEntity.CellContent();
        c11Content.CadValue.SetValue("B");
        c11.Contents.Add(c11Content);
        row1.Cells.Add(c10);
        row1.Cells.Add(c11);

        table.Rows.Add(row0);
        table.Rows.Add(row1);
        table.MergedCellRanges.Add(new TableEntity.CellRange
        {
            TopRowIndex = 0,
            BottomRowIndex = 0,
            LeftColumnIndex = 0,
            RightColumnIndex = 1
        });

        using var scene = new Scene();
        var issues = new List<DxfLoadIssue>();
        using var fonts = new FontCatalog(directory.FullName, FontOptions.Default, issues);
        var context = new LoadContext(directory.FullName, issues, new HatchPatternCatalog(directory.FullName, [], CancellationToken.None), fonts);
        context.CurrentSceneEntityId = scene.RegisterSceneEntity("1", "Table", "0");
        Assert.True(DXFLoader.ConvertNestedEntity(scene, table, table, context));

        Assert.Contains(issues, i => i.Kind == DxfLoadIssueKind.StyleDegraded && i.Message.Contains("TABLE block cache", StringComparison.Ordinal));
        var entity = Assert.Single(scene.Entities, e => e.EntityType == "Table");
        var grid = GetEntityDrawables(scene, entity).First(d => d.RenderState.Role == GeometryRenderRole.AnnotationLine && d.primitiveType == GeometryPrimitive.Lines);

        // Merged title row (0,0)-(0,1) must NOT have an interior vertical line at x = 30 between y = 40..50.
        var hasInteriorDividerInMergedRow = false;
        for (var i = 0; i + 1 < (int)grid.vertexCount; i += 2)
        {
            var a = scene.Vertices[grid.vertexOffset + i].Position;
            var b = scene.Vertices[grid.vertexOffset + i + 1].Position;
            if (Math.Abs(a.X - 30f) < 1e-2f && Math.Abs(b.X - 30f) < 1e-2f &&
                Math.Max(a.Y, b.Y) > 45f && Math.Min(a.Y, b.Y) < 49f)
            {
                hasInteriorDividerInMergedRow = true;
            }
        }
        Assert.False(hasInteriorDividerInMergedRow, "Expected merged header row to omit interior vertical border.");

        // Cell text must be synthesized inside the table bounds [10..60] x [32..50].
        var allPts = GetEntityPoints(scene, entity);
        Assert.InRange(allPts.Min(p => p.X), 9.9f, 10.1f);
        Assert.InRange(allPts.Max(p => p.X), 59.9f, 60.1f);
        Assert.InRange(allPts.Min(p => p.Y), 31.9f, 32.1f);
        Assert.InRange(allPts.Max(p => p.Y), 49.9f, 50.1f);
    }

    public void Dispose()
    {
        try
        {
            if (directory.Exists)
                directory.Delete(recursive: true);
        }
        catch
        {
        }
    }

    private string Save(Action<CadDocument> build)
    {
        var doc = new CadDocument();
        build(doc);
        var path = Path.Combine(directory.FullName, $"b3b-{++nextId}.dxf");
        using var writer = new DxfWriter(path, doc);
        writer.Write();
        return path;
    }

    private static uint GetColor(Scene scene, SceneGeometry d) =>
        scene.InstanceAttributes[(int)d.firstInstance].Color;

    private static SceneGeometry[] GetEntityDrawables(Scene scene, SceneEntity entity) =>
        scene.Layers.SelectMany(l => l.Drawables)
            .Where(d => d.EntityRanges.Any(r => r.Entity.Id == entity.Id))
            .ToArray();

    private static Vec3[] GetEntityPoints(Scene scene, SceneEntity entity) =>
        scene.Layers.SelectMany(l => l.Drawables)
            .SelectMany(d => d.EntityRanges
                .Where(r => r.Entity.Id == entity.Id)
                .SelectMany(r => ReadRangePoints(scene, d, r)))
            .ToArray();

    private static Vec3[] GetRolePoints(Scene scene, SceneEntity entity, GeometryRenderRole role) =>
        scene.Layers.SelectMany(l => l.Drawables)
            .Where(d => d.RenderState.Role == role)
            .SelectMany(d => d.EntityRanges
                .Where(r => r.Entity.Id == entity.Id)
                .SelectMany(r => ReadRangePoints(scene, d, r)))
            .ToArray();

    private static IEnumerable<Vec3> ReadRangePoints(Scene scene, SceneGeometry d, EntityGeometryRange r)
    {
        if (r.IndexCount > 0)
        {
            for (var i = 0; i < (int)r.IndexCount; i++)
                yield return scene.Vertices[d.vertexOffset + scene.Indices[(int)(d.firstIndex + r.FirstIndex) + i]].Position;
        }
        else
        {
            for (var i = 0; i < (int)r.VertexCount; i++)
                yield return scene.Vertices[d.vertexOffset + (int)r.FirstVertex + i].Position;
        }
    }
}
