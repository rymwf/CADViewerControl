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
using ViewerMesh = CadViewer3D.Scene.SceneGeometry;
using ViewerVertex = CadViewer3D.Scene.Vertex;
using ViewerInstanceAttribute = CadViewer3D.Scene.InstanceAttribute;
using ViewerImageTexture = CadViewer3D.Scene.SceneImageTexture;
using CadViewer3D;

namespace CadViewer3D.Load
{
    internal static partial class DXFLoader
    {
        private static bool AddEntity(SceneGraph scene, Face3D face)
        {
            var layer = GetLayer(scene, face.Layer?.Name);
            var vertices = new[]
            {
                Map(face.FirstVertex), Map(face.SecondVertex), Map(face.ThirdVertex), Map(face.FourthVertex)
            };
            var hasFourthVertex = !SamePoint(face.ThirdVertex, face.FourthVertex) &&
                                  !SamePoint(face.FirstVertex, face.FourthVertex);
            var triangles = new List<GpuVector3> { vertices[0], vertices[1], vertices[2] };
            if (hasFourthVertex)
                triangles.AddRange([vertices[0], vertices[2], vertices[3]]);

            // The DXF perimeter carries hidden-edge flags; deriving lines from triangles adds the fill diagonal.
            AddTriangles(scene, layer, triangles, face, generateMeshEdges: false, isFace3DFill: true);

            var visibleEdges = new List<GpuVector3>(8);
            AddVisibleEdge(Face3DEdgeFlags.First, vertices[0], vertices[1]);
            AddVisibleEdge(Face3DEdgeFlags.Second, vertices[1], vertices[2]);
            AddVisibleEdge(Face3DEdgeFlags.Third, vertices[2], vertices[3]);
            AddVisibleEdge(Face3DEdgeFlags.Fourth, vertices[3], vertices[0]);
            AddLineSegments(scene, layer, visibleEdges, face);

            // An empty result can be a valid zero-area or fully hidden face, not an unsupported entity.
            return true;

            void AddVisibleEdge(Face3DEdgeFlags edgeFlag, GpuVector3 start, GpuVector3 end)
            {
                if ((face.EdgeFlags & edgeFlag) != 0 || (end - start).LengthSquared <= 1e-12f)
                    return;

                for (var index = 0; index < visibleEdges.Count; index += 2)
                {
                    var existingStart = visibleEdges[index];
                    var existingEnd = visibleEdges[index + 1];
                    if ((SameMappedPoint(start, existingStart) && SameMappedPoint(end, existingEnd)) ||
                        (SameMappedPoint(start, existingEnd) && SameMappedPoint(end, existingStart)))
                    {
                        return;
                    }
                }

                visibleEdges.Add(start);
                visibleEdges.Add(end);
            }

            static bool SameMappedPoint(GpuVector3 left, GpuVector3 right) =>
                (left - right).LengthSquared <= 1e-12f;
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
                    fillLoaded |= AddTriangles(scene, layer, triangles, polyFaceMesh, generateMeshEdges: false);
                }
            }

            var edgesLoaded = AddLineSegments(scene, layer, visibleEdges, polyFaceMesh);
            return fillLoaded || edgesLoaded;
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
            if (boundary?.Vertexes == null || boundary.Vertexes.Count == 0)
                return false;

            IReadOnlyList<netDxf.Vector2> points = boundary.Vertexes;
            if (points.Count == 2)
            {
                // DXF rectangular wipeouts store opposite clipping corners instead of a closed polygon.
                var first = points[0];
                var second = points[1];
                points = new[]
                {
                    new netDxf.Vector2(first.X, first.Y),
                    new netDxf.Vector2(second.X, first.Y),
                    new netDxf.Vector2(second.X, second.Y),
                    new netDxf.Vector2(first.X, second.Y)
                };
            }
            if (points.Count < 3)
                return false;

            var layer = GetLayer(scene, wipeout.Layer?.Name);
            var triangles = TriangulatePolygon(points, wipeout.Normal, wipeout.Elevation);
            var loaded = AddTriangles(scene, layer, triangles, wipeout, Common.PackUnorm4x8(255, 255, 255, GetAlpha(wipeout.Layer, wipeout.Transparency)));
            if (loaded)
                AddIssue(context, wipeout, wipeout, DxfLoadIssueKind.StyleDegraded,
                    "WIPEOUT is rendered as a transparent clipping mask; its DXF frame is not drawn.");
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
