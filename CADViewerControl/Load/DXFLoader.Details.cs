using System.Globalization;
using netDxf.Blocks;
using netDxf.Entities;
using CadViewer3D;
using DxfPoint = netDxf.Entities.Point;

namespace CadViewer3D.Load
{
    internal static partial class DXFLoader
    {
        private static IReadOnlyList<ViewerEntityProperty> CaptureEntityProperties(EntityObject entity)
        {
            var properties = new List<ViewerEntityProperty>();

            void Add(string name, string value)
            {
                if (!string.IsNullOrWhiteSpace(value))
                    properties.Add(new ViewerEntityProperty(name, value));
            }

            string Format(double value) => value.ToString("G6", CultureInfo.InvariantCulture);
            string FormatVector3(netDxf.Vector3 point) => $"({Format(point.X)}, {Format(point.Y)}, {Format(point.Z)})";

            switch (entity)
            {
                case Line line:
                    Add("StartPoint", FormatVector3(line.StartPoint));
                    Add("EndPoint", FormatVector3(line.EndPoint));
                    var delta = line.EndPoint - line.StartPoint;
                    Add("Length", Format(Math.Sqrt(delta.X * delta.X + delta.Y * delta.Y + delta.Z * delta.Z)));
                    break;
                case Circle circle:
                    Add("Center", FormatVector3(circle.Center));
                    Add("Radius", Format(circle.Radius));
                    break;
                case Arc arc:
                    Add("Center", FormatVector3(arc.Center));
                    Add("Radius", Format(arc.Radius));
                    Add("StartAngle", Format(arc.StartAngle));
                    Add("EndAngle", Format(arc.EndAngle));
                    break;
                case DxfPoint point:
                    Add("Position", FormatVector3(point.Position));
                    break;
                case Text text:
                    Add("Text", text.Value);
                    Add("Position", FormatVector3(text.Position));
                    Add("Height", Format(text.Height));
                    Add("Rotation", Format(text.Rotation));
                    break;
                case MText mtext:
                    Add("Text", mtext.Value);
                    Add("Position", FormatVector3(mtext.Position));
                    Add("Height", Format(mtext.Height));
                    Add("Rotation", Format(mtext.Rotation));
                    break;
                case Polyline2D polyline:
                    Add("VertexCount", polyline.Vertexes.Count.ToString(CultureInfo.InvariantCulture));
                    Add("Closed", polyline.IsClosed.ToString());
                    break;
                case Polyline3D polyline:
                    Add("VertexCount", polyline.Vertexes.Count.ToString(CultureInfo.InvariantCulture));
                    Add("Closed", polyline.IsClosed.ToString());
                    break;
                case Insert insert:
                    Add("Block", insert.Block?.Name ?? string.Empty);
                    Add("Position", FormatVector3(insert.Position));
                    Add("Rotation", Format(insert.Rotation));
                    break;
            }

            return properties;
        }

        private static IReadOnlyList<ViewerEntityProperty> CaptureEntityProperties(AttributeDefinition attribute)
        {
            var properties = new List<ViewerEntityProperty>
            {
                new("Tag", attribute.Tag),
                new("Text", attribute.Value),
                new("Position", $"({attribute.Position.X.ToString("G6", CultureInfo.InvariantCulture)}, " +
                    $"{attribute.Position.Y.ToString("G6", CultureInfo.InvariantCulture)}, " +
                    $"{attribute.Position.Z.ToString("G6", CultureInfo.InvariantCulture)})"),
                new("Height", attribute.Height.ToString("G6", CultureInfo.InvariantCulture)),
                new("Rotation", attribute.Rotation.ToString("G6", CultureInfo.InvariantCulture))
            };
            return properties.Where(property => !string.IsNullOrWhiteSpace(property.Value)).ToArray();
        }
    }
}
