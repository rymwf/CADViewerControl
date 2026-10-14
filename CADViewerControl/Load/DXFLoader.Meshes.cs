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
using MAS.DxfViewer3D.Mathematics;
using SceneGraph = MAS.DxfViewer3D.Scene.Scene;
using ViewerLayer = MAS.DxfViewer3D.Scene.Layer;
using ViewerMesh = MAS.DxfViewer3D.Scene.Mesh;
using ViewerVertex = MAS.DxfViewer3D.Scene.Vertex;
using ViewerInstanceAttribute = MAS.DxfViewer3D.Scene.InstanceAttribute;
using ViewerImageTexture = MAS.DxfViewer3D.Scene.SceneImageTexture;
using MAS.DxfViewer3D;

namespace MAS.DxfViewer3D.Load
{
    internal static partial class DXFLoader
    {
        private static bool AddEntity(SceneGraph scene, Face3D face)
        {
            var points = new List<GpuVector3>
            {
                Map(face.FirstVertex), Map(face.SecondVertex), Map(face.ThirdVertex)
            };
            if (!SamePoint(face.ThirdVertex, face.FourthVertex) && !SamePoint(face.FirstVertex, face.FourthVertex))
                points.AddRange([Map(face.FirstVertex), Map(face.ThirdVertex), Map(face.FourthVertex)]);
            return AddTriangles(scene, GetLayer(scene, face.Layer?.Name), points, face);
        }

        private static bool AddEntity(SceneGraph scene, Solid solid)
        {
            var first = Map(solid.FirstVertex, solid.Normal, solid.Elevation);
            var second = Map(solid.SecondVertex, solid.Normal, solid.Elevation);
            var third = Map(solid.ThirdVertex, solid.Normal, solid.Elevation);
            var fourth = Map(solid.FourthVertex, solid.Normal, solid.Elevation);
            var points = new List<GpuVector3> { first, second, third };
            if ((fourth - third).LengthSquared > 1e-12f && (fourth - first).LengthSquared > 1e-12f)
                points.AddRange([second, third, fourth]);
            return AddTriangles(scene, GetLayer(scene, solid.Layer?.Name), points, solid);
        }

        private static bool AddEntity(SceneGraph scene, netDxf.Entities.Mesh dxfMesh)
        {
            var points = new List<GpuVector3>();
            foreach (var face in dxfMesh.Faces)
            {
                if (face.Length < 3)
                    continue;
                if (face.Any(index => index < 0 || index >= dxfMesh.Vertexes.Count))
                    throw new InvalidDataException("Mesh contains a vertex index outside its vertex list.");

                var v0 = Map(dxfMesh.Vertexes[face[0]]);
                var v1 = Map(dxfMesh.Vertexes[face[1]]);
                var v2 = Map(dxfMesh.Vertexes[face[2]]);
                points.AddRange([v0, v1, v2]);
                if (face.Length >= 4)
                    points.AddRange([v0, v2, Map(dxfMesh.Vertexes[face[3]])]);
            }
            return AddTriangles(scene, GetLayer(scene, dxfMesh.Layer?.Name), points, dxfMesh);
        }

        private static bool AddEntity(SceneGraph scene, PolyfaceMesh polyFaceMesh)
        {
            var layer = GetLayer(scene, polyFaceMesh.Layer?.Name);
            var sourceVertices = polyFaceMesh.Vertexes.ToArray();
            var visibleEdges = new List<GpuVector3>();
            var fillLoaded = false;

            foreach (var face in polyFaceMesh.Faces)
            {
                var indexes = face.VertexIndexes;
                var faceVertices = new List<GpuVector3>();
                for (var i = 0; i < indexes.Length; i++)
                {
                    var current = indexes[i];
                    var next = indexes[(i + 1) % indexes.Length];
                    var currentIndex = Math.Abs((int)current) - 1;
                    var nextIndex = Math.Abs((int)next) - 1;
                    if (current != 0 && (currentIndex < 0 || currentIndex >= sourceVertices.Length) ||
                        next != 0 && (nextIndex < 0 || nextIndex >= sourceVertices.Length))
                        throw new InvalidDataException("Polyface mesh contains a vertex index outside its vertex list.");
                    if (current != 0)
                        faceVertices.Add(Map(sourceVertices[currentIndex]));
                    if (current > 0 && next != 0)
                    {
                        visibleEdges.Add(Map(sourceVertices[currentIndex]));
                        visibleEdges.Add(Map(sourceVertices[nextIndex]));
                    }
                }

                if (faceVertices.Count >= 3)
                {
                    var triangles = new List<GpuVector3> { faceVertices[0], faceVertices[1], faceVertices[2] };
                    if (faceVertices.Count >= 4)
                        triangles.AddRange([faceVertices[0], faceVertices[2], faceVertices[3]]);
                    fillLoaded |= AddTriangles(scene, layer, triangles, polyFaceMesh);
                }
            }

            var edgesLoaded = AddLineSegments(scene, layer, visibleEdges, polyFaceMesh);
            return fillLoaded || edgesLoaded;
        }

        private static bool AddEntity(
            SceneGraph scene,
            Insert insert,
            EntityObject sourceEntity,
            LoadContext context)
        {
            var loaded = false;
            foreach (var entity in insert.Explode())
                loaded |= AddEntity(scene, entity, sourceEntity, context);
            return loaded;
        }

        private static bool AddEntity(
            SceneGraph scene,
            MLine mline,
            EntityObject sourceEntity,
            LoadContext context)
        {
            var loaded = false;
            foreach (var entity in mline.Explode())
                loaded |= AddEntity(scene, entity, sourceEntity, context);
            return loaded;
        }

        private static bool AddEntity(SceneGraph scene, PolygonMesh polygonMesh)
        {
            // netDxf already handles U/V wrapping and converts each grid cell to a Mesh.
            return AddEntity(scene, polygonMesh.ToMesh());
        }


        private static bool AddEntity(SceneGraph scene, DxfTrace trace)
        {
            var points = new[]
            {
                Map(trace.FirstVertex, trace.Normal, trace.Elevation),
                Map(trace.SecondVertex, trace.Normal, trace.Elevation),
                Map(trace.ThirdVertex, trace.Normal, trace.Elevation),
                Map(trace.FourthVertex, trace.Normal, trace.Elevation)
            };
            return AddTriangles(scene, GetLayer(scene, trace.Layer?.Name), [points[0], points[1], points[2], points[0], points[2], points[3]], trace);
        }

        private static bool AddEntity(SceneGraph scene, Wipeout wipeout, LoadContext context)
        {
            var boundary = wipeout.ClippingBoundary;
            if (boundary?.Vertexes == null || boundary.Vertexes.Count < 3)
                return false;
            var layer = GetLayer(scene, wipeout.Layer?.Name);
            var triangles = TriangulatePolygon(boundary.Vertexes, wipeout.Normal, wipeout.Elevation);
            var loaded = AddTriangles(scene, layer, triangles, wipeout, Common.PackUnorm4x8(255, 255, 255, GetAlpha(wipeout.Layer, wipeout.Transparency)));
            if (loaded)
                AddIssue(context, wipeout, wipeout, DxfLoadIssueKind.StyleDegraded,
                    "WIPEOUT is rendered as opaque white fill; background masking and draw order are not preserved.");
            return loaded;
        }

        private static List<GpuVector3> TriangulatePolygon(
            IReadOnlyList<netDxf.Vector2> points,
            netDxf.Vector3 normal,
            double elevation)
        {
            var contours = new List<List<PointF>>
            {
                points.Select(point => new PointF((float)point.X, (float)point.Y)).ToList()
            };
            Common.Triangulate(contours, LibTessDotNet.WindingRule.EvenOdd, out var tessellated);
            return tessellated.Chunk(2)
                .Select(pair => Map(new netDxf.Vector2(pair[0], pair[1]), normal, elevation))
                .ToList();
        }


    }
}
