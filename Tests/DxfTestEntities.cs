// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CSMath;

namespace CADViewerControl.Tests;

public enum PointShape : short
{
    Dot = 0,
    None = 1,
    Cross = 2,
    X = 3,
    Tick = 4,
    CircleDot = 32,
    CircleNone = 33,
    CircleCross = 34,
    CircleX = 35,
    CircleTick = 36,
    SquareDot = 64,
    SquareNone = 65,
    SquarePlus = 66,
    SquareX = 67,
    SquareTick = 68,
    CircleSquareDot = 96,
    CircleSquareNone = 97,
    CircleSquareEmpty = CircleSquareNone,
    CircleSquareCross = 98,
    CircleSquareX = 99,
    CircleSquareTick = 100
}

public enum TextAlignment
{
    TopLeft,
    TopCenter,
    TopRight,
    MiddleLeft,
    MiddleCenter,
    MiddleRight,
    BottomLeft,
    BottomCenter,
    BottomRight,
    BaselineLeft,
    BaselineCenter,
    BaselineRight,
    Aligned,
    Middle,
    Fit
}

public enum FontStyle
{
    Regular
}

/// <summary>
/// Keeps fixture call sites readable while storing only ACadSharp's native DXF text fields.
/// </summary>
internal sealed class DxfTestText : TextEntity
{
    public DxfTestText(string value, XY position, double height)
        : this(value, new XYZ(position.X, position.Y, 0), height)
    {
    }

    public DxfTestText(string value, XYZ position, double height)
    {
        Value = value;
        InsertPoint = position;
        Height = height;
    }

    public XYZ Position { get => InsertPoint; set => InsertPoint = value; }

    public new bool HasAlignmentPoint => !AlignmentPoint.Equals(XYZ.Zero);

    public double Width { get => WidthFactor; set => WidthFactor = value; }

    public bool IsBackward
    {
        get => Mirror.HasFlag(TextMirrorFlag.Backward);
        set => Mirror = value ? Mirror | TextMirrorFlag.Backward : Mirror & ~TextMirrorFlag.Backward;
    }

    public bool IsUpsideDown
    {
        get => Mirror.HasFlag(TextMirrorFlag.UpsideDown);
        set => Mirror = value ? Mirror | TextMirrorFlag.UpsideDown : Mirror & ~TextMirrorFlag.UpsideDown;
    }

    public new double ObliqueAngle
    {
        get => base.ObliqueAngle * 180.0 / System.Math.PI;
        set => base.ObliqueAngle = value * System.Math.PI / 180.0;
    }

    public new double Rotation
    {
        get => base.Rotation * 180.0 / System.Math.PI;
        set => base.Rotation = value * System.Math.PI / 180.0;
    }

    public TextAlignment Alignment
    {
        get => FromNative(HorizontalAlignment, VerticalAlignment);
        set
        {
            (HorizontalAlignment, VerticalAlignment) = ToNative(value);
            if (value is not (TextAlignment.BaselineLeft or TextAlignment.Aligned or TextAlignment.Fit))
                AlignmentPoint = InsertPoint;
        }
    }

    private static (TextHorizontalAlignment Horizontal, TextVerticalAlignmentType Vertical) ToNative(TextAlignment alignment)
    {
        return alignment switch
        {
            TextAlignment.TopLeft => (TextHorizontalAlignment.Left, TextVerticalAlignmentType.Top),
            TextAlignment.TopCenter => (TextHorizontalAlignment.Center, TextVerticalAlignmentType.Top),
            TextAlignment.TopRight => (TextHorizontalAlignment.Right, TextVerticalAlignmentType.Top),
            TextAlignment.MiddleLeft => (TextHorizontalAlignment.Left, TextVerticalAlignmentType.Middle),
            TextAlignment.MiddleCenter => (TextHorizontalAlignment.Center, TextVerticalAlignmentType.Middle),
            TextAlignment.MiddleRight => (TextHorizontalAlignment.Right, TextVerticalAlignmentType.Middle),
            TextAlignment.BottomLeft => (TextHorizontalAlignment.Left, TextVerticalAlignmentType.Bottom),
            TextAlignment.BottomCenter => (TextHorizontalAlignment.Center, TextVerticalAlignmentType.Bottom),
            TextAlignment.BottomRight => (TextHorizontalAlignment.Right, TextVerticalAlignmentType.Bottom),
            TextAlignment.BaselineCenter => (TextHorizontalAlignment.Center, TextVerticalAlignmentType.Baseline),
            TextAlignment.BaselineRight => (TextHorizontalAlignment.Right, TextVerticalAlignmentType.Baseline),
            TextAlignment.Aligned => (TextHorizontalAlignment.Aligned, TextVerticalAlignmentType.Baseline),
            TextAlignment.Middle => (TextHorizontalAlignment.Middle, TextVerticalAlignmentType.Baseline),
            TextAlignment.Fit => (TextHorizontalAlignment.Fit, TextVerticalAlignmentType.Baseline),
            _ => (TextHorizontalAlignment.Left, TextVerticalAlignmentType.Baseline)
        };
    }

    private static TextAlignment FromNative(TextHorizontalAlignment horizontal, TextVerticalAlignmentType vertical)
    {
        if (vertical == TextVerticalAlignmentType.Baseline)
        {
            return horizontal switch
            {
                TextHorizontalAlignment.Center => TextAlignment.BaselineCenter,
                TextHorizontalAlignment.Right => TextAlignment.BaselineRight,
                TextHorizontalAlignment.Aligned => TextAlignment.Aligned,
                TextHorizontalAlignment.Middle => TextAlignment.Middle,
                TextHorizontalAlignment.Fit => TextAlignment.Fit,
                _ => TextAlignment.BaselineLeft
            };
        }

        return (vertical, horizontal) switch
        {
            (TextVerticalAlignmentType.Top, TextHorizontalAlignment.Center) => TextAlignment.TopCenter,
            (TextVerticalAlignmentType.Top, TextHorizontalAlignment.Right) => TextAlignment.TopRight,
            (TextVerticalAlignmentType.Middle, TextHorizontalAlignment.Center) => TextAlignment.MiddleCenter,
            (TextVerticalAlignmentType.Middle, TextHorizontalAlignment.Right) => TextAlignment.MiddleRight,
            (TextVerticalAlignmentType.Bottom, TextHorizontalAlignment.Center) => TextAlignment.BottomCenter,
            (TextVerticalAlignmentType.Bottom, TextHorizontalAlignment.Right) => TextAlignment.BottomRight,
            (TextVerticalAlignmentType.Top, _) => TextAlignment.TopLeft,
            (TextVerticalAlignmentType.Middle, _) => TextAlignment.MiddleLeft,
            _ => TextAlignment.BottomLeft
        };
    }
}

internal sealed class DxfTestTextStyle : TextStyle
{
    public DxfTestTextStyle(string name, string fontFile) : base(name)
    {
        Filename = fontFile;
    }

    public DxfTestTextStyle(string name, string fontFamily, FontStyle style) : base(name)
    {
        Filename = fontFamily;
    }

    public bool IsVertical
    {
        get => Flags.HasFlag(StyleFlags.VerticalText);
        set => Flags = value ? Flags | StyleFlags.VerticalText : Flags & ~StyleFlags.VerticalText;
    }

    public new double ObliqueAngle
    {
        get => base.ObliqueAngle * 180.0 / System.Math.PI;
        set => base.ObliqueAngle = value * System.Math.PI / 180.0;
    }

    public string BigFont { get => BigFontFilename; set => BigFontFilename = value; }
}

internal sealed class DxfTestBlock : ACadSharp.Tables.BlockRecord
{
    public DxfTestBlock(string name) : base(name) { }

    public XYZ BasePoint { get => BlockEntity.BasePoint; set => BlockEntity.BasePoint = value; }
}

internal sealed class DxfTestLayer : Layer
{
    public DxfTestLayer(string name) : base(name) { }

    public ACadSharp.Transparency Transparency { get; set; } = ACadSharp.Transparency.ByLayer;

    public bool IsVisible { get => IsOn; set => IsOn = value; }

    public bool IsFrozen
    {
        get => Flags.HasFlag(LayerFlags.Frozen);
        set => Flags = value ? Flags | LayerFlags.Frozen : Flags & ~LayerFlags.Frozen;
    }

    public ACadSharp.LineWeightType Lineweight { get => LineWeight; set => LineWeight = value; }
}

internal sealed class DxfTestAttributeDefinition : AttributeDefinition
{
    public DxfTestAttributeDefinition(string tag) : this(tag, 1, TextStyle.Default) { }

    public DxfTestAttributeDefinition(string tag, double height, TextStyle style)
    {
        Tag = tag;
        Height = height;
        Style = style;
    }

    public XYZ Position { get => InsertPoint; set => InsertPoint = value; }

    public double Width { get => WidthFactor; set => WidthFactor = value; }

    public TextAlignment Alignment
    {
        get => new DxfTestText(string.Empty, XYZ.Zero, 1)
        {
            HorizontalAlignment = HorizontalAlignment,
            VerticalAlignment = VerticalAlignment
        }.Alignment;
        set
        {
            var text = new DxfTestText(string.Empty, XYZ.Zero, 1) { Alignment = value };
            HorizontalAlignment = text.HorizontalAlignment;
            VerticalAlignment = text.VerticalAlignment;
            if (value is not (TextAlignment.BaselineLeft or TextAlignment.Aligned or TextAlignment.Fit))
                AlignmentPoint = InsertPoint;
        }
    }
}

internal static class DxfTestAttributeExtensions
{
    public static TextAlignment GetAlignment(this AttributeDefinition definition) =>
        new DxfTestText(string.Empty, XYZ.Zero, 1)
        {
            HorizontalAlignment = definition.HorizontalAlignment,
            VerticalAlignment = definition.VerticalAlignment
        }.Alignment;
}

internal sealed class DxfTestInsert : Insert
{
    public DxfTestInsert(ACadSharp.Tables.BlockRecord block, XYZ position = default) : base(block)
    {
        InsertPoint = position;
    }

    public XYZ Position { get => InsertPoint; set => InsertPoint = value; }

    public XYZ Scale { get => new(XScale, YScale, ZScale); set { XScale = value.X; YScale = value.Y; ZScale = value.Z; } }
}

internal sealed class DxfTestPolyline2D : Polyline2D
{
    public DxfTestPolyline2D(IEnumerable<XY> vertices, bool isClosed)
        : base(vertices.Select(vertex => new Vertex2D(new XYZ(vertex.X, vertex.Y, 0))), isClosed)
    {
    }

    public DxfTestPolyline2D(IEnumerable<Vertex2D> vertices, bool isClosed) : base(vertices, isClosed) { }

    public DxfTestPolyline2D(IEnumerable<DxfTestPolyline2DVertex> vertices) : base(vertices, false) { }

    public DxfTestPolyline2D(IEnumerable<DxfTestPolyline2DVertex> vertices, bool isClosed) : base(vertices, isClosed) { }
}

internal sealed class DxfTestPolyline2DVertex : Vertex2D
{
    public DxfTestPolyline2DVertex(double x, double y, double bulge = 0) : base(new XYZ(x, y, 0))
    {
        Bulge = bulge;
    }
}

internal sealed class DxfTestFace3D : Face3D
{
    public DxfTestFace3D(XYZ first, XYZ second, XYZ third, XYZ? fourth = null)
    {
        FirstCorner = first;
        SecondCorner = second;
        ThirdCorner = third;
        FourthCorner = fourth ?? third;
    }
}

internal sealed class DxfTestAlignedDimension : DimensionAligned
{
    public DxfTestAlignedDimension(XY first, XY second, double offset)
        : base(new XYZ(first.X, first.Y, 0), new XYZ(second.X, second.Y, 0))
    {
        Offset = offset;
    }

    public XYZ FirstReferencePoint { get => FirstPoint; set => FirstPoint = value; }

    public XYZ SecondReferencePoint { get => SecondPoint; set => SecondPoint = value; }
}

internal sealed class DxfTestMText : MText
{
    public DxfTestMText(string value, XY position, double height, double width = 0)
    {
        Value = value;
        InsertPoint = new XYZ(position.X, position.Y, 0);
        Height = height;
        RectangleWidth = width;
    }

    public new MTextAttachmentPoint AttachmentPoint
    {
        get => (MTextAttachmentPoint)base.AttachmentPoint;
        set => base.AttachmentPoint = (AttachmentPointType)value;
    }

    public new MTextDrawingDirection DrawingDirection
    {
        get => (MTextDrawingDirection)base.DrawingDirection;
        set => base.DrawingDirection = (DrawingDirectionType)value;
    }
}

internal enum MTextAttachmentPoint : short
{
    TopLeft = 1, TopCenter, TopRight, MiddleLeft, MiddleCenter, MiddleRight, BottomLeft, BottomCenter, BottomRight
}

internal enum MTextDrawingDirection : short
{
    LeftToRight = 1, RightToLeft, TopToBottom, BottomToTop, ByStyle
}

// These small adapters keep geometry fixtures readable while using ACadSharp's native model types.
internal sealed class Ray : ACadSharp.Entities.Ray
{
    public Ray(XYZ start, XYZ direction) { StartPoint = start; Direction = direction; }
}

internal sealed class XLine : ACadSharp.Entities.XLine
{
    public XLine(XYZ point, XYZ direction) { FirstPoint = point; Direction = direction; }
}

internal sealed class PolyfaceMesh : ACadSharp.Entities.PolyfaceMesh
{
    public PolyfaceMesh(IEnumerable<XYZ> vertices, IEnumerable<short[]> faces)
    {
        foreach (var vertex in vertices)
            Vertices.Add(new VertexFaceMesh(vertex));

        foreach (var face in faces)
        {
            Faces.Add(new VertexFaceRecord
            {
                Index1 = face.ElementAtOrDefault(0),
                Index2 = face.ElementAtOrDefault(1),
                Index3 = face.ElementAtOrDefault(2),
                Index4 = face.ElementAtOrDefault(3)
            });
        }
    }
}

internal sealed class PolygonMesh : ACadSharp.Entities.PolygonMesh
{
    public PolygonMesh(short mCount, short nCount, IEnumerable<XYZ> vertices)
    {
        MVertexCount = mCount;
        NVertexCount = nCount;
        foreach (var vertex in vertices)
            Vertices.Add(new PolygonMeshVertex(vertex));
    }
}

internal sealed class Spline : ACadSharp.Entities.Spline
{
    public Spline(IEnumerable<XYZ> controlPoints) => ControlPoints.AddRange(controlPoints);
}

internal sealed class ClippingBoundary
{
    public ClippingBoundary(IEnumerable<XY> vertices) => Vertices = vertices.ToArray();

    public IReadOnlyList<XY> Vertices { get; }
}

internal sealed class Wipeout : ACadSharp.Entities.Wipeout
{
    public Wipeout(ClippingBoundary boundary)
    {
        foreach (var vertex in boundary.Vertices)
            ClipBoundaryVertices.Add(vertex);
    }
}

internal sealed class HatchBoundaryPath : ACadSharp.Entities.Hatch.BoundaryPath
{
    public HatchBoundaryPath(IEnumerable<Entity> entities) : base(entities) { }

    public HatchBoundaryPathTypeFlags PathType
    {
        get => (HatchBoundaryPathTypeFlags)Flags;
        set => Flags = (BoundaryPathFlags)value;
    }
}

[Flags]
internal enum HatchBoundaryPathTypeFlags
{
    External = (int)BoundaryPathFlags.External,
    Polyline = (int)BoundaryPathFlags.Polyline,
    Derived = (int)BoundaryPathFlags.Derived,
    Textbox = (int)BoundaryPathFlags.Textbox,
    Outermost = (int)BoundaryPathFlags.Outermost
}

internal sealed class HatchPatternLineDefinition : ACadSharp.Entities.HatchPattern.Line
{
    public new double Angle
    {
        get => base.Angle * 180.0 / System.Math.PI;
        set => base.Angle = value * System.Math.PI / 180.0;
    }

    public XY Origin { get => BasePoint; set => BasePoint = value; }

    public XY Delta
    {
        get => Rotate(Offset, -base.Angle);
        set => Offset = Rotate(value, base.Angle);
    }

    public List<double> DashPattern => DashLengths;

    private static XY Rotate(XY vector, double angle)
    {
        var cosine = System.Math.Cos(angle);
        var sine = System.Math.Sin(angle);
        return new XY(vector.X * cosine - vector.Y * sine, vector.X * sine + vector.Y * cosine);
    }
}

internal sealed class HatchPattern : ACadSharp.Entities.HatchPattern
{
    private readonly List<HatchPatternLineDefinition> _definitions;

    public HatchPattern(string name, IEnumerable<HatchPatternLineDefinition> lines) : base(name)
    {
        _definitions = lines.ToList();
        base.Lines.AddRange(_definitions);
    }

    public static new HatchPattern Solid => new("SOLID", Array.Empty<HatchPatternLineDefinition>());

    public XY Origin { get; set; }

    public double Angle { get; set; }

    public double Scale { get; set; } = 1;

    public new List<HatchPatternLineDefinition> Lines => _definitions;
}

internal sealed class Hatch : ACadSharp.Entities.Hatch
{
    public Hatch() { }

    public Hatch(HatchPattern pattern, IEnumerable<HatchBoundaryPath> paths, bool isAssociative)
    {
        Pattern = pattern;
        Paths.AddRange(paths);
        IsAssociative = isAssociative;
        IsSolid = string.Equals(pattern.Name, "SOLID", StringComparison.OrdinalIgnoreCase);
        PatternAngle = pattern.Angle * System.Math.PI / 180.0;
        PatternScale = pattern.Scale;
        PatternType = IsSolid ? HatchPatternType.SolidFill : HatchPatternType.PatternFill;
        if (pattern.Origin != XY.Zero)
        {
            var origin = new ACadSharp.XData.ExtendedData([new ACadSharp.XData.ExtendedDataCoordinate(new XYZ(pattern.Origin.X, pattern.Origin.Y, 0))]);
            origin.AddControlStrings();
            ExtendedData.Add("ACAD", origin);
        }
    }

    public List<HatchBoundaryPath> BoundaryPaths => Paths.Cast<HatchBoundaryPath>().ToList();
}

internal static class DxfTestEntityExtensions
{
    public static DxfTestTransform GetTransformation(this Insert insert) => new(insert.GetTransform());

    public static IEnumerable<Entity> Explode(this Insert insert, int row, int column)
    {
        var baseTransform = insert.GetTransform();
        var origin = baseTransform.ApplyTransform(XYZ.Zero);
        var offset = baseTransform.ApplyTransform(new XYZ(column * insert.ColumnSpacing, row * insert.RowSpacing, 0)) - origin;
        var translation = Transform.CreateTranslation(offset);
        foreach (var entity in insert.Explode())
        {
            entity.ApplyTransform(translation);
            yield return entity;
        }

        foreach (var attribute in insert.Attributes)
        {
            var clone = (Entity)attribute.Clone();
            clone.ApplyTransform(translation);
            yield return clone;
        }
    }
}

internal readonly struct DxfTestTransform
{
    private readonly Transform _transform;

    public DxfTestTransform(Transform transform) => _transform = transform;

    public static XYZ operator *(DxfTestTransform transform, XYZ point) =>
        transform._transform.ApplyTransform(point) - transform._transform.Translation;
}

internal sealed class DxfTestLineType : LineType
{
    public DxfTestLineType(string name, IEnumerable<DxfTestLineTypeSegment> segments) : base(name)
    {
        foreach (var segment in segments)
            AddSegment(new Segment { Length = segment.Length });
    }
}

internal sealed class DxfTestLineTypeSegment
{
    public DxfTestLineTypeSegment(double length) => Length = length;

    public double Length { get; }
}

internal readonly struct AciColor
{
    private readonly ACadSharp.Color _color;

    public AciColor(short index) => _color = new ACadSharp.Color(index);

    public AciColor(System.Drawing.Color color) => _color = new ACadSharp.Color(color.R, color.G, color.B);

    public static AciColor FromCadIndex(int index) => new((short)index);

    public System.Drawing.Color ToColor() => System.Drawing.Color.FromArgb(_color.R, _color.G, _color.B);

    public static implicit operator ACadSharp.Color(AciColor color) => color._color;
}
