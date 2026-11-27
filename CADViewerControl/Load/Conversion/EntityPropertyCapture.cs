// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Globalization;
using ACadSharp.Entities;
using ACadSharp.Tables;
using CSMath;
using CadViewer3D;

namespace CadViewer3D.Load
{
    internal static class EntityPropertyCapture
    {
        internal static IReadOnlyList<ViewerEntityProperty> Capture(Entity entity)
        {
            var properties = new List<ViewerEntityProperty>();

            void Add(string name, string value)
            {
                if (!string.IsNullOrWhiteSpace(value))
                    properties.Add(new ViewerEntityProperty(name, value));
            }

            string Format(double value) => value.ToString("G6", CultureInfo.InvariantCulture);
            string FormatVector3(XYZ point) => $"({Format(point.X)}, {Format(point.Y)}, {Format(point.Z)})";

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
                case ACadSharp.Entities.Point point:
                    Add("Position", FormatVector3(point.Location));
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
                case Polyline2D polyline:
                    Add("VertexCount", polyline.Vertices.Count.ToString(CultureInfo.InvariantCulture));
                    Add("Closed", polyline.IsClosed.ToString());
                    break;
                case Polyline3D polyline:
                    Add("VertexCount", polyline.Vertices.Count.ToString(CultureInfo.InvariantCulture));
                    Add("Closed", polyline.IsClosed.ToString());
                    break;
                case Insert insert:
                    Add("Block", insert.Block?.Name ?? string.Empty);
                    Add("Position", FormatVector3(insert.InsertPoint));
                    Add("Rotation", Format(insert.Rotation));
                    break;
            }

            return properties;
        }

        internal static IReadOnlyList<ViewerEntityProperty> Capture(AttributeDefinition attribute)
        {
            var properties = new List<ViewerEntityProperty>
            {
                new("Tag", attribute.Tag),
                new("Text", attribute.Value),
                new("Position", $"({attribute.InsertPoint.X.ToString("G6", CultureInfo.InvariantCulture)}, " +
                    $"{attribute.InsertPoint.Y.ToString("G6", CultureInfo.InvariantCulture)}, " +
                    $"{attribute.InsertPoint.Z.ToString("G6", CultureInfo.InvariantCulture)})"),
                new("Height", attribute.Height.ToString("G6", CultureInfo.InvariantCulture)),
                new("Rotation", attribute.Rotation.ToString("G6", CultureInfo.InvariantCulture))
            };
            return properties.Where(property => !string.IsNullOrWhiteSpace(property.Value)).ToArray();
        }
    }
}