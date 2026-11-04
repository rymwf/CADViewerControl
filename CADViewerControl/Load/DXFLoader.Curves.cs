using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using netDxf;
using netDxf.Entities;
using netDxf.Tables;
using netDxf.Objects;
using GpuVector3 = OpenTK.Mathematics.Vector3;
using DxfPoint = netDxf.Entities.Point;
using DxfTrace = netDxf.Entities.Trace;
using DxfImage = netDxf.Entities.Image;
using CadViewer3D.Mathematics;
using SceneGraph = CadViewer3D.Scene.Scene;
using ViewerLayer = CadViewer3D.Scene.Layer;
using ViewerMesh = CadViewer3D.Scene.Mesh;
using ViewerVertex = CadViewer3D.Scene.Vertex;
using ViewerInstanceAttribute = CadViewer3D.Scene.InstanceAttribute;
using ViewerImageTexture = CadViewer3D.Scene.SceneImageTexture;
using CadViewer3D;

namespace CadViewer3D.Load
{
    internal static partial class DXFLoader
    {
        private static bool AddEntity(SceneGraph scene, DxfPoint point)
        {
            var layer = GetLayer(scene, point.Layer?.Name);
            var mesh = BeginMesh(scene, layer, point, PrimitiveType.Points);
            scene.Vertices.Add(new ViewerVertex(Map(point.Position)));
            mesh.vertexCount = 1;
            return true;
        }

        private static bool AddEntity(SceneGraph scene, Line line)
        {
            var layer = GetLayer(scene, line.Layer?.Name);
            return AddLineStrip(scene, layer, [Map(line.StartPoint), Map(line.EndPoint)], line);
        }

        private static bool AddEntity(SceneGraph scene, Arc arc)
        {
            return AddPolylineGeometry(scene, arc.ToPolyline2D(Precision), arc);
        }

        private static bool AddEntity(SceneGraph scene, Circle circle, LoadContext context)
        {
            // netDxf replaces raw non-positive radii with its default, so retain and check the original handle too.
            if (circle.Radius <= 0 ||
                (!string.IsNullOrWhiteSpace(circle.Handle) && context.InvalidCircleHandles.Contains(circle.Handle)))
            {
                AddIssue(context, circle, circle, DxfLoadIssueKind.ConversionFailed,
                    "Circle with a non-positive DXF radius was skipped.");
                return false;
            }

            return AddPolylineGeometry(scene, circle.ToPolyline2D(Precision), circle);
        }

        private static bool AddEntity(SceneGraph scene, Ellipse ellipse)
        {
            return AddPolylineGeometry(scene, ellipse.ToPolyline2D(Precision), ellipse);
        }

        private static bool AddPolylineGeometry(SceneGraph scene, Polyline2D polyline, EntityObject styleSource)
        {
            var vertices = polyline.PolygonalVertexes(Precision);
            var points = vertices.Select(vertex => Map(vertex, polyline.Normal, polyline.Elevation)).ToList();
            var layer = GetLayer(scene, styleSource.Layer?.Name ?? polyline.Layer?.Name);
            return AddLineStrip(scene, layer, points, styleSource, polyline.IsClosed);
        }

        private static bool AddEntity(SceneGraph scene, Polyline2D polyline)
        {
            return AddPolylineGeometry(scene, polyline, polyline);
        }

        private static bool AddEntity(SceneGraph scene, Polyline3D polyline)
        {
            var vertices = polyline.PolygonalVertexes(Precision);
            var points = vertices.Select(Map).ToList();
            var layer = GetLayer(scene, polyline.Layer?.Name);
            return AddLineStrip(scene, layer, points, polyline, polyline.IsClosed);
        }


        private static bool AddEntity(SceneGraph scene, Spline spline)
        {
            var points = spline.PolygonalVertexes(Precision).Select(Map).ToList();
            return AddLineStrip(scene, GetLayer(scene, spline.Layer?.Name), points, spline);
        }


        private static bool AddEntity(SceneGraph scene, Ray ray, EntityObject rootEntity, LoadContext context)
        {
            context.PendingInfiniteLines.Add(new PendingInfiniteLine(
                ray, rootEntity, context.CurrentSceneEntityId, context.CurrentEntityHandle,
                GetLayer(scene, ray.Layer?.Name), ray.Origin, ray.Direction, false));
            return true;
        }

        private static bool AddEntity(SceneGraph scene, XLine xline, EntityObject rootEntity, LoadContext context)
        {
            context.PendingInfiniteLines.Add(new PendingInfiniteLine(
                xline, rootEntity, context.CurrentSceneEntityId, context.CurrentEntityHandle,
                GetLayer(scene, xline.Layer?.Name), xline.Origin, xline.Direction, true));
            return true;
        }


    }
}
