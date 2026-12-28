// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Globalization;
using ACadSharp.Entities;
using CSMath;
using CadViewer3D;

namespace CadViewer3D.Load
{
    internal static class EntityPropertyCapture
    {
        internal static IReadOnlyList<ViewerEntityProperty> Capture(Entity entity)
        {
            // Copy WCS values now; formatting every corner of a large face model eagerly
            // creates millions of strings that are only needed when inspecting a face.
            if (entity is Face3D face)
                return new FaceProperties(face.FirstCorner, face.SecondCorner, face.ThirdCorner, face.FourthCorner);

            var properties = new List<ViewerEntityProperty>();

            void Add(string name, string? value)
            {
                if (!string.IsNullOrWhiteSpace(value))
                    properties.Add(new ViewerEntityProperty(name, value));
            }

            string Format(double value) => value.ToString("G6", CultureInfo.InvariantCulture);
            string FormatVector2(XY point) => $"({Format(point.X)}, {Format(point.Y)})";

            switch (entity)
            {
                case Line line:
                    Add("StartPoint", FormatVector3(line.StartPoint));
                    Add("EndPoint", FormatVector3(line.EndPoint));
                    var delta = line.EndPoint - line.StartPoint;
                    Add("Length", Format(Math.Sqrt(delta.X * delta.X + delta.Y * delta.Y + delta.Z * delta.Z)));
                    break;
                case Arc arc:
                    Add("Center", FormatVector3(arc.Center));
                    Add("Radius", Format(arc.Radius));
                    Add("StartAngle", Format(arc.StartAngle));
                    Add("EndAngle", Format(arc.EndAngle));
                    break;
                case Circle circle:
                    Add("Center", FormatVector3(circle.Center));
                    Add("Radius", Format(circle.Radius));
                    break;
                case Ellipse ellipse:
                    Add("Center", FormatVector3(ellipse.Center));
                    Add("MajorAxis", FormatVector3(ellipse.MajorAxisEndPoint));
                    Add("RadiusRatio", Format(ellipse.RadiusRatio));
                    Add("StartParameter", Format(ellipse.StartParameter));
                    Add("EndParameter", Format(ellipse.EndParameter));
                    break;
                case Spline spline:
                    Add("Degree", spline.Degree.ToString(CultureInfo.InvariantCulture));
                    Add("Closed", spline.IsClosed.ToString());
                    Add("ControlPointCount", spline.ControlPoints.Count.ToString(CultureInfo.InvariantCulture));
                    Add("FitPointCount", spline.FitPoints.Count.ToString(CultureInfo.InvariantCulture));
                    break;
                case LwPolyline lwPolyline:
                    Add("VertexCount", lwPolyline.Vertices.Count.ToString(CultureInfo.InvariantCulture));
                    Add("Closed", lwPolyline.IsClosed.ToString());
                    Add("Elevation", Format(lwPolyline.Elevation));
                    if (lwPolyline.ConstantWidth > 0)
                        Add("ConstantWidth", Format(lwPolyline.ConstantWidth));
                    break;
                case Polyline2D polyline:
                    Add("VertexCount", polyline.Vertices.Count.ToString(CultureInfo.InvariantCulture));
                    Add("Closed", polyline.IsClosed.ToString());
                    break;
                case Polyline3D polyline:
                    Add("VertexCount", polyline.Vertices.Count.ToString(CultureInfo.InvariantCulture));
                    Add("Closed", polyline.IsClosed.ToString());
                    break;
                case Hatch hatch:
                    Add("Pattern", hatch.Pattern?.Name);
                    Add("Solid", hatch.IsSolid.ToString());
                    Add("Associative", hatch.IsAssociative.ToString());
                    Add("PathCount", hatch.Paths.Count.ToString(CultureInfo.InvariantCulture));
                    break;
                case Solid solid:
                    Add("FirstCorner", FormatVector3(solid.FirstCorner));
                    Add("SecondCorner", FormatVector3(solid.SecondCorner));
                    Add("ThirdCorner", FormatVector3(solid.ThirdCorner));
                    Add("FourthCorner", FormatVector3(solid.FourthCorner));
                    break;
                case Wipeout wipeout:
                    Add("Position", FormatVector3(wipeout.InsertPoint));
                    Add("Size", FormatVector2(wipeout.Size));
                    Add("Clipping", wipeout.ClippingState.ToString());
                    break;
                case RasterImage image:
                    Add("Position", FormatVector3(image.InsertPoint));
                    Add("Size", FormatVector2(image.Size));
                    Add("ImagePath", image.Definition?.FileName);
                    break;
                case PdfUnderlay underlay:
                    Add("Position", FormatVector3(underlay.InsertPoint));
                    Add("File", underlay.Definition?.File);
                    Add("Page", underlay.Definition?.Page);
                    Add("Scale", $"({Format(underlay.XScale)}, {Format(underlay.YScale)}, {Format(underlay.ZScale)})");
                    break;
                case Ray ray:
                    Add("StartPoint", FormatVector3(ray.StartPoint));
                    Add("Direction", FormatVector3(ray.Direction));
                    break;
                case XLine xline:
                    Add("FirstPoint", FormatVector3(xline.FirstPoint));
                    Add("Direction", FormatVector3(xline.Direction));
                    break;
                case ACadSharp.Entities.Point point:
                    Add("Position", FormatVector3(point.Location));
                    break;
                case AttributeBase attribute:
                    Add("Tag", attribute.Tag);
                    Add("Text", attribute.Value);
                    Add("Position", FormatVector3(attribute.InsertPoint));
                    Add("Height", Format(attribute.Height));
                    Add("Rotation", Format(attribute.Rotation));
                    break;
                case TextEntity text:
                    Add("Text", text.Value);
                    Add("Position", FormatVector3(text.InsertPoint));
                    Add("Height", Format(text.Height));
                    Add("Rotation", Format(text.Rotation));
                    break;
                case MText mtext:
                    Add("Text", mtext.Value);
                    Add("Position", FormatVector3(mtext.InsertPoint));
                    Add("Height", Format(mtext.Height));
                    Add("Rotation", Format(mtext.Rotation));
                    break;
                case Dimension dimension:
                    Add("Style", dimension.Style?.Name);
                    Add("Text", dimension.Text);
                    try
                    {
                        var measurement = dimension.Measurement;
                        if (double.IsFinite(measurement))
                            Add("Measurement", Format(measurement));
                    }
                    catch
                    {
                        // Ignore incomplete dimension definitions during metadata capture.
                    }
                    break;
                case Leader leader:
                    Add("VertexCount", leader.Vertices.Count.ToString(CultureInfo.InvariantCulture));
                    Add("Style", leader.Style?.Name);
                    Add("HasArrowhead", leader.ArrowHeadEnabled.ToString());
                    break;
                case MLine mline:
                    Add("Style", mline.Style?.Name);
                    Add("VertexCount", mline.Vertices.Count.ToString(CultureInfo.InvariantCulture));
                    Add("Closed", mline.Flags.HasFlag(MLineFlags.Closed).ToString());
                    Add("Scale", Format(mline.ScaleFactor));
                    break;
                case MultiLeader multiLeader:
                    Add("Style", multiLeader.Style?.Name);
                    Add("ContentType", multiLeader.ContentType.ToString());
                    Add("Text", multiLeader.ContextData?.TextLabel);
                    break;
                case Tolerance tolerance:
                    Add("Text", tolerance.Text);
                    Add("Position", FormatVector3(tolerance.InsertionPoint));
                    Add("Style", tolerance.Style?.Name);
                    break;
                case Shape shape:
                    Add("ShapeName", shape.ShapeName);
                    Add("Position", FormatVector3(shape.InsertionPoint));
                    Add("Size", Format(shape.Size));
                    break;
                case TableEntity table:
                    Add("Block", table.Block?.Name);
                    Add("Position", FormatVector3(table.InsertPoint));
                    Add("Rows", table.Rows.Count.ToString(CultureInfo.InvariantCulture));
                    Add("Columns", table.Columns.Count.ToString(CultureInfo.InvariantCulture));
                    break;
                case Insert insert:
                    Add("Block", insert.Block?.Name);
                    Add("Position", FormatVector3(insert.InsertPoint));
                    Add("Rotation", Format(insert.Rotation));
                    break;
                case Mesh mesh:
                    Add("VertexCount", mesh.Vertices.Count.ToString(CultureInfo.InvariantCulture));
                    Add("FaceCount", mesh.Faces.Count.ToString(CultureInfo.InvariantCulture));
                    Add("SubdivisionLevel", mesh.SubdivisionLevel.ToString(CultureInfo.InvariantCulture));
                    break;
                case PolyfaceMesh polyfaceMesh:
                    Add("VertexCount", polyfaceMesh.Vertices.Count.ToString(CultureInfo.InvariantCulture));
                    Add("FaceCount", polyfaceMesh.Faces.Count.ToString(CultureInfo.InvariantCulture));
                    break;
                case PolygonMesh polygonMesh:
                    Add("MVertexCount", polygonMesh.MVertexCount.ToString(CultureInfo.InvariantCulture));
                    Add("NVertexCount", polygonMesh.NVertexCount.ToString(CultureInfo.InvariantCulture));
                    Add("VertexCount", polygonMesh.Vertices.Count.ToString(CultureInfo.InvariantCulture));
                    break;
                case ModelerGeometry modeler:
                    Add("Version", modeler.ModelerFormatVersion.ToString(CultureInfo.InvariantCulture));
                    break;
            }

            return properties;
        }

        internal static IReadOnlyList<ViewerEntityProperty> Capture(AttributeDefinition attribute) =>
            Capture((Entity)attribute);

        private static string FormatVector3(XYZ point) =>
            string.Create(CultureInfo.InvariantCulture, $"({point.X:G6}, {point.Y:G6}, {point.Z:G6})");

        private sealed class FaceProperties(XYZ a, XYZ b, XYZ c, XYZ d) : IReadOnlyList<ViewerEntityProperty>
        {
            public int Count => 4;

            public ViewerEntityProperty this[int index] => index switch
            {
                0 => new("FirstCorner", FormatVector3(a)),
                1 => new("SecondCorner", FormatVector3(b)),
                2 => new("ThirdCorner", FormatVector3(c)),
                3 => new("FourthCorner", FormatVector3(d)),
                _ => throw new ArgumentOutOfRangeException(nameof(index))
            };

            public IEnumerator<ViewerEntityProperty> GetEnumerator()
            {
                for (var i = 0; i < Count; i++)
                    yield return this[i];
            }

            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        }
    }
}
