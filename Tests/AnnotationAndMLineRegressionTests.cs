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
using DxfLineType = ACadSharp.Tables.LineType;
using DxfLayer = ACadSharp.Tables.Layer;
using ViewerLineType = CadViewer3D.Mathematics.LineType;

namespace CADViewerControl.Tests;

public sealed class AnnotationAndMLineRegressionTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("CADViewer_AnnotMLine_");
    private int nextId;

    [Fact]
    public void LeaderDoesNotDuplicateOwnedAssociatedAnnotation()
    {
        var document = new CadDocument();
        var mtext = new MText
        {
            Value = "NOTE",
            InsertPoint = new XYZ(20, 20, 0),
            Height = 5
        };
        document.Entities.Add(mtext);

        var leader = new Leader
        {
            ArrowHeadEnabled = true,
            Vertices = [new XYZ(0, 0, 0), new XYZ(10, 20, 0), new XYZ(18, 20, 0)]
        };
        // Set AssociatedAnnotation (group 340) via internal setter.
        typeof(Leader).GetProperty(nameof(Leader.AssociatedAnnotation))!.SetValue(leader, mtext);
        document.Entities.Add(leader);

        var path = SaveDocument(document);
        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);

        var leaderEntity = Assert.Single(scene.Entities, e => e.EntityType == "Leader");
        var mtextEntity = Assert.Single(scene.Entities, e => e.EntityType == "MText");

        var leaderDrawables = scene.Layers.SelectMany(l => l.Drawables)
            .Where(m => m.EntityRanges.Any(r => r.Entity.Id == leaderEntity.Id))
            .ToArray();
        // Leader should have its line strip + arrowhead triangle (3 vertices), NOT duplicated MTEXT glyphs.
        var leaderTriangleVertices = leaderDrawables
            .Where(m => m.primitiveType == GeometryPrimitive.Triangles)
            .Sum(m => m.EntityRanges.Where(r => r.Entity.Id == leaderEntity.Id).Sum(r => (int)r.VertexCount));
        Assert.Equal(3, leaderTriangleVertices);

        var mtextVertices = GetEntityPoints(scene, mtextEntity);
        Assert.NotEmpty(mtextVertices);
    }

    [Fact]
    public void MultiLeaderRendersBlockContentWithAttributesAndHandlesZeroNormalArrowhead()
    {
        var document = new CadDocument();
        var style = new TextStyle("MLStyle") { Filename = "simplex.shx" };
        document.TextStyles.Add(style);

        var contentBlock = new BlockRecord("MLeaderTagBlock");
        contentBlock.Entities.Add(new Circle { Center = XYZ.Zero, Radius = 5 });
        var attDef = new AttributeDefinition
        {
            Tag = "ID",
            Value = "DEFAULT",
            InsertPoint = new XYZ(-2, -1, 0),
            Height = 2.5,
            Style = style
        };
        contentBlock.Entities.Add(attDef);
        document.BlockRecords.Add(contentBlock);

        var multiLeader = new MultiLeader
        {
            ContentType = LeaderContentType.Block,
            ArrowheadSize = 2.0,
            BlockContent = contentBlock
        };
        multiLeader.ContextData.BlockContent = contentBlock;
        multiLeader.ContextData.BlockContentLocation = new XYZ(30, 40, 0);
        multiLeader.ContextData.BlockContentScale = new XYZ(1, 1, 1);
        multiLeader.ContextData.BlockContentNormal = XYZ.Zero;
        multiLeader.ContextData.TextNormal = XYZ.Zero;
        multiLeader.ContextData.ArrowheadSize = 2.0;
        multiLeader.BlockAttributes.Add(new MultiLeader.BlockAttribute
        {
            AttributeDefinition = attDef,
            Text = "A1"
        });
        var root = new MultiLeaderObjectContextData.LeaderRoot
        {
            ConnectionPoint = new XYZ(25, 40, 0),
            Direction = XYZ.AxisX,
            LandingDistance = 5
        };
        var line = new MultiLeaderObjectContextData.LeaderLine();
        line.Points.Add(new XYZ(25, 10, 0));
        line.Points.Add(new XYZ(25, 40, 0));
        root.Lines.Add(line);
        multiLeader.ContextData.LeaderRoots.Add(root);
        document.Entities.Add(multiLeader);

        // Convert directly via LoadContext to test zero-normal + BlockAttributes without writer loss.
        using var scene = new Scene();
        var issues = new List<DxfLoadIssue>();
        using var fonts = new FontCatalog(directory.FullName, FontOptions.Default, issues);
        var context = new LoadContext(directory.FullName, issues, new HatchPatternCatalog(directory.FullName, [], CancellationToken.None), fonts);
        context.CurrentSceneEntityId = scene.RegisterSceneEntity("1", "MultiLeader", "0");
        Assert.True(DXFLoader.ConvertNestedEntity(scene, multiLeader, multiLeader, context));

        var entity = Assert.Single(scene.Entities, e => e.EntityType == "MultiLeader");
        var pts = GetEntityPoints(scene, entity);
        Assert.NotEmpty(pts);

        // Block circle + attribute text should be centered around (30, 40, 0).
        Assert.Contains(pts, p => Math.Abs(p.X - 35f) < 0.5f && Math.Abs(p.Y - 40f) < 0.5f);
        // Arrowhead triangle at tip (25, 10, 0) must be non-degenerate (distinct X coordinates).
        var arrowMesh = Assert.Single(scene.Layers.SelectMany(l => l.Drawables),
            m => m.primitiveType == GeometryPrimitive.Triangles &&
                 m.EntityRanges.Any(r => r.Entity.Id == entity.Id));
        var arrowPts = Enumerable.Range(arrowMesh.vertexOffset, (int)arrowMesh.vertexCount)
            .Select(i => scene.Vertices[i].Position)
            .ToArray();
        Assert.Equal(3, arrowPts.Length);
        Assert.True(arrowPts.Max(p => p.X) - arrowPts.Min(p => p.X) > 0.5f);
    }

    [Fact]
    public void ToleranceRendersFeatureControlFrameDividersAndResolvesInlineShxFont()
    {
        // Build a synthetic SHX unifont with a single distinctive diagonal glyph for 'j' (0,0 -> 10,10).
        var customFontPath = Path.Combine(directory.FullName, "custom_tol.shx");
        using (var stream = new MemoryStream())
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write("AutoCAD-86 unifont 1.0\r\n"u8);
            writer.Write(new byte[] { 0x1A, 0, 0, 0, 0, 0, 0, 0, 10, 0, 0, 0, 0, 0 });
            writer.Write((ushort)'j');
            byte[] commands = [8, 10, 10, 0];
            writer.Write((ushort)(commands.Length + 1));
            writer.Write((byte)0);
            writer.Write(commands);
            writer.Flush();
            File.WriteAllBytes(customFontPath, stream.ToArray());
        }

        var path = Save(document =>
        {
            var textStyle = new TextStyle("TolStyle") { Filename = "simplex.shx" };
            document.TextStyles.Add(textStyle);
            var dimStyle = new DimensionStyle("TolDimStyle")
            {
                TextHeight = 2.0,
                ScaleFactor = 2.0,
                Style = textStyle
            };
            document.DimensionStyles.Add(dimStyle);
            document.Entities.Add(new Tolerance
            {
                Text = @"{\Fcustom_tol;j}%%v0.05%%vA",
                InsertionPoint = new XYZ(10, 20, 0),
                Direction = XYZ.AxisX,
                Style = dimStyle
            });
        });

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.DoesNotContain(
            outcome.Result.Issues,
            i => i.Kind == DxfLoadIssueKind.MissingExternalResource &&
                 i.Message.Contains("custom_tol", StringComparison.OrdinalIgnoreCase));

        var entity = Assert.Single(scene.Entities, e => e.EntityType == "Tolerance");
        var lineMeshes = scene.Layers.SelectMany(l => l.Drawables)
            .Where(m => m.primitiveType == GeometryPrimitive.Lines &&
                        m.EntityRanges.Any(r => r.Entity.Id == entity.Id))
            .ToArray();
        var frameVerts = lineMeshes.SelectMany(m =>
                Enumerable.Range(m.vertexOffset, (int)m.vertexCount).Select(i => scene.Vertices[i].Position))
            .ToArray();

        // Effective textHeight = 2.0 * 2.0 = 4.0 -> rowHeight = 8.0 centered on Y = 20 -> [16, 24].
        Assert.Contains(frameVerts, p => Math.Abs(p.Y - 16f) < 0.05f);
        Assert.Contains(frameVerts, p => Math.Abs(p.Y - 24f) < 0.05f);
        // Must have outer box (4 edges) + 2 interior dividers = 6 segments (12 vertices) minimum.
        var frameLines = scene.Layers.SelectMany(l => l.Drawables)
            .Where(m => m.primitiveType == GeometryPrimitive.Lines &&
                        m.RenderState.Role == GeometryRenderRole.AnnotationLine &&
                        m.EntityRanges.Any(r => r.Entity.Id == entity.Id))
            .ToArray();
        Assert.True(frameLines.Sum(m => (int)m.vertexCount) >= 12);

        // Verify the custom SHX glyph stroke for 'j' (a 45-degree diagonal segment with dx ≈ 4, dy ≈ 4) was rendered.
        var hasCustomDiagonal = false;
        foreach (var mesh in frameLines)
        {
            for (var i = 0; i + 1 < mesh.vertexCount; i += 2)
            {
                var p0 = scene.Vertices[mesh.vertexOffset + i].Position;
                var p1 = scene.Vertices[mesh.vertexOffset + i + 1].Position;
                if (Math.Abs((p1.X - p0.X) - 4f) < 0.1f && Math.Abs((p1.Y - p0.Y) - 4f) < 0.1f)
                {
                    hasCustomDiagonal = true;
                    break;
                }
            }
            if (hasCustomDiagonal)
                break;
        }
        Assert.True(hasCustomDiagonal, "Expected TOLERANCE inline \\Fcustom_tol; run to render the external SHX glyph stroke.");
    }

    [Fact]
    public void ToleranceReportsMissingInlineFontWithoutSpecialCasing()
    {
        var path = Save(document =>
        {
            var textStyle = new TextStyle("TolStyle") { Filename = "simplex.shx" };
            document.TextStyles.Add(textStyle);
            var dimStyle = new DimensionStyle("TolDimStyle")
            {
                TextHeight = 2.0,
                ScaleFactor = 2.0,
                Style = textStyle
            };
            document.DimensionStyles.Add(dimStyle);
            document.Entities.Add(new Tolerance
            {
                Text = @"{\Fmissing_tol_font;j}%%v0.05%%vA",
                InsertionPoint = new XYZ(10, 20, 0),
                Direction = XYZ.AxisX,
                Style = dimStyle
            });
        });

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        Assert.Contains(
            outcome.Result.Issues,
            i => i.Kind == DxfLoadIssueKind.MissingExternalResource &&
                 i.Message.Contains("missing_tol_font", StringComparison.OrdinalIgnoreCase));

        var entity = Assert.Single(scene.Entities, e => e.EntityType == "Tolerance");
        var frameLines = scene.Layers.SelectMany(l => l.Drawables)
            .Where(m => m.primitiveType == GeometryPrimitive.Lines &&
                        m.RenderState.Role == GeometryRenderRole.AnnotationLine &&
                        m.EntityRanges.Any(r => r.Entity.Id == entity.Id))
            .ToArray();
        Assert.True(frameLines.Sum(m => (int)m.vertexCount) >= 12);
    }

    [Fact]
    public void DimensionWithoutBlockSubstitutesMeasurementAppliesDimScaleAndCentersOnAnchor()
    {
        var path = Save(document =>
        {
            var textStyle = new TextStyle("DimText") { Filename = "simplex.shx" };
            document.TextStyles.Add(textStyle);
            var dimStyle = new DimensionStyle("ScaledDim")
            {
                TextHeight = 2.5,
                ScaleFactor = 2.0,
                DecimalPlaces = 1,
                Style = textStyle
            };
            document.DimensionStyles.Add(dimStyle);
            var emptyBlock = new BlockRecord("*D_EMPTY");
            document.BlockRecords.Add(emptyBlock);
            var dim = new DimensionAligned
            {
                FirstPoint = new XYZ(0, 0, 0),
                SecondPoint = new XYZ(12.3, 0, 0),
                Text = "R<>",
                TextMiddlePoint = new XYZ(50, 20, 0),
                AttachmentPoint = AttachmentPointType.MiddleCenter,
                Style = dimStyle,
                Block = emptyBlock
            };
            document.Entities.Add(dim);
        });

        var outcome = DXFLoader.Load(path);
        using var scene = Assert.IsType<Scene>(outcome.Scene);
        var entity = Assert.Single(scene.Entities, e => e.EntityType == "DimensionAligned");
        var pts = scene.Layers.SelectMany(l => l.Drawables)
            .Where(d => d.RenderState.Role == GeometryRenderRole.AnnotationLine)
            .SelectMany(d => d.EntityRanges
                .Where(r => r.Entity.Id == entity.Id)
                .SelectMany(r => Enumerable.Range(d.vertexOffset + (int)r.FirstVertex, (int)r.VertexCount)
                    .Select(i => scene.Vertices[i].Position)))
            .ToArray();
        Assert.NotEmpty(pts);

        // Effective height = 2.5 * 2.0 = 5.0 (not 2.5).
        var height = pts.Max(p => p.Y) - pts.Min(p => p.Y);
        Assert.InRange(height, 4.0f, 6.0f);
        // Centered on (50, 20).
        var midX = (pts.Min(p => p.X) + pts.Max(p => p.X)) * 0.5f;
        var midY = (pts.Min(p => p.Y) + pts.Max(p => p.Y)) * 0.5f;
        Assert.InRange(midX, 48.0f, 52.0f);
        Assert.InRange(midY, 18.0f, 22.0f);
    }

    [Fact]
    public void DimensionBlockChildInheritsLayerZeroAndByBlockStyleFromDimension()
    {
        var document = new CadDocument();
        var dimLayer = new DxfLayer("DIM_LAYER") { Color = new Color(3) };
        document.Layers.Add(dimLayer);
        var dashed = new DxfLineType("DASHED");
        dashed.AddSegment(new DxfLineType.Segment { Length = 4.0 });
        dashed.AddSegment(new DxfLineType.Segment { Length = -2.0 });
        document.LineTypes.Add(dashed);

        var dimBlock = new BlockRecord("*D_INHERIT");
        var childLine = new Line(new XYZ(0, 0, 0), new XYZ(40, 0, 0))
        {
            Layer = document.Layers["0"],
            Color = Color.ByBlock,
            LineType = DxfLineType.ByBlock,
            LineWeight = LineWeightType.ByBlock,
            Transparency = Transparency.ByBlock
        };
        dimBlock.Entities.Add(childLine);
        document.BlockRecords.Add(dimBlock);

        var dim = new DimensionAligned
        {
            Layer = dimLayer,
            Color = new Color(1),
            LineType = dashed,
            LineWeight = LineWeightType.W50,
            Transparency = new Transparency(50),
            Block = dimBlock
        };
        document.Entities.Add(dim);

        using var scene = new Scene();
        var issues = new List<DxfLoadIssue>();
        using var fonts = new FontCatalog(directory.FullName, FontOptions.Default, issues);
        var context = new LoadContext(directory.FullName, issues, new HatchPatternCatalog(directory.FullName, [], CancellationToken.None), fonts);
        context.CurrentSceneEntityId = scene.RegisterSceneEntity("2", "DimensionAligned", dimLayer.Name);
        Assert.Equal(EntityConversionStatus.Converted, new DimensionEntityConverter().TryConvert(scene, dim, dim, context));

        var inheritedLayer = Assert.Single(scene.Layers, l => l.Name == "DIM_LAYER");
        var mesh = Assert.Single(inheritedLayer.Drawables);
        Assert.Equal(GeometryPrimitive.Lines, mesh.primitiveType);
        // AddDashedLineStrip tessellates DASHED into individual Line segments and marks AssignedLineType=Continuous.
        Assert.Equal(ViewerLineType.Continuous, mesh.RenderState.AssignedLineType);
        Assert.True(mesh.vertexCount > 2, "Inherited DASHED linetype should subdivide the dimension line.");
        var dashLength = (scene.Vertices[mesh.vertexOffset + 1].Position - scene.Vertices[mesh.vertexOffset].Position).Length;
        Assert.InRange(dashLength, 3.9f, 4.1f);
        var attr = scene.InstanceAttributes[(int)mesh.firstInstance];
        Assert.Equal(StyleResolver.GetColor(new Color(1), dimLayer, new Transparency(50)), attr.Color);
        Assert.True(attr.LineWidth > 1f);
    }

    [Fact]
    public void MLineRendersFillPerElementStyleJointsAndEndCaps()
    {
        var document = new CadDocument();
        var dashed = new DxfLineType("DASHED");
        dashed.AddSegment(new DxfLineType.Segment { Length = 4.0 });
        dashed.AddSegment(new DxfLineType.Segment { Length = -2.0 });
        document.LineTypes.Add(dashed);

        var style = new MLineStyle("WALL")
        {
            Flags = MLineStyleFlags.FillOn | MLineStyleFlags.DisplayJoints |
                    MLineStyleFlags.StartSquareCap | MLineStyleFlags.EndRoundCap,
            FillColor = new Color(2)
        };
        style.AddElement(new MLineStyle.Element { Offset = 2.0, Color = new Color(1), LineType = DxfLineType.ByLayer });
        style.AddElement(new MLineStyle.Element { Offset = 0.0, Color = new Color(3), LineType = dashed });
        style.AddElement(new MLineStyle.Element { Offset = -2.0, Color = new Color(5), LineType = DxfLineType.ByLayer });
        document.MLineStyles.Add(style);

        var mline = new MLine { Style = style, ScaleFactor = 1.0 };
        mline.Vertices.Add(new MLine.Vertex
        {
            Position = new XYZ(0, 0, 0),
            Direction = XYZ.AxisX,
            Miter = XYZ.AxisY
        });
        mline.Vertices.Add(new MLine.Vertex
        {
            Position = new XYZ(20, 0, 0),
            Direction = XYZ.AxisY,
            Miter = new XYZ(-1 / Math.Sqrt(2), 1 / Math.Sqrt(2), 0)
        });
        mline.Vertices.Add(new MLine.Vertex
        {
            Position = new XYZ(20, 20, 0),
            Direction = XYZ.AxisY,
            Miter = -XYZ.AxisX
        });
        document.Entities.Add(mline);

        using var scene = new Scene();
        scene.FillMode = true;
        var issues = new List<DxfLoadIssue>();
        using var fonts = new FontCatalog(directory.FullName, FontOptions.Default, issues);
        var context = new LoadContext(directory.FullName, issues, new HatchPatternCatalog(directory.FullName, [], CancellationToken.None), fonts);
        context.CurrentSceneEntityId = scene.RegisterSceneEntity("3", "MLine", "0");
        Assert.Equal(EntityConversionStatus.Converted, new CurveEntityConverter().TryConvert(scene, mline, mline, context));

        var drawables = scene.Layers.SelectMany(l => l.Drawables).ToList();
        var fillIndex = drawables.FindIndex(m => m.RenderState.Role == GeometryRenderRole.Fill2D);
        Assert.True(fillIndex >= 0, "FillOn should emit Fill2D triangles.");
        var strokeIndex = drawables.FindIndex(m => m.RenderState.Role == GeometryRenderRole.CurveStroke);
        Assert.True(strokeIndex > fillIndex, "MLINE fill must be emitted before element strokes.");

        var red = Common.PackUnorm4x8(255, 0, 0, 255);
        var green = Common.PackUnorm4x8(0, 255, 0, 255);
        var blue = Common.PackUnorm4x8(0, 0, 255, 255);
        var strokeColors = drawables.Where(m => m.RenderState.Role == GeometryRenderRole.CurveStroke)
            .Select(m => scene.InstanceAttributes[(int)m.firstInstance].Color)
            .ToHashSet();
        Assert.Contains(red, strokeColors);
        Assert.Contains(green, strokeColors);
        Assert.Contains(blue, strokeColors);

        // End round cap at (20, 20) bulges along +Y to Y ≈ 22.
        var allPts = drawables.SelectMany(m =>
            Enumerable.Range(m.vertexOffset, (int)m.vertexCount).Select(i => scene.Vertices[i].Position)).ToArray();
        Assert.Contains(allPts, p => p.Y > 21.8f);
        // Dashed middle element produces subdivided Lines geometry.
        Assert.Contains(drawables, m => m.primitiveType == GeometryPrimitive.Lines &&
            scene.InstanceAttributes[(int)m.firstInstance].Color == green && m.vertexCount > 4);
    }

    private string Save(Action<CadDocument> build)
    {
        var document = new CadDocument();
        build(document);
        return SaveDocument(document);
    }

    private string SaveDocument(CadDocument document)
    {
        var path = Path.Combine(directory.FullName, $"annot-{++nextId}.dxf");
        using var writer = new DxfWriter(path, document);
        writer.Write();
        return path;
    }

    private static Vec3[] GetEntityPoints(Scene scene, SceneEntity entity) =>
        scene.Layers
            .SelectMany(layer => layer.Drawables)
            .SelectMany(mesh => mesh.EntityRanges
                .Where(range => range.Entity.Id == entity.Id)
                .SelectMany(range => Enumerable.Range((int)(mesh.vertexOffset + range.FirstVertex), (int)range.VertexCount)
                    .Select(index => scene.Vertices[index].Position)))
            .ToArray();

    public void Dispose() => directory.Delete(recursive: true);
}
