using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Objects;
using ACadSharp.Tables;
using CSMath;
using GpuVector3 = OpenTK.Mathematics.Vector3;
using CadViewer3D.Mathematics;
using CadViewer3D.Render;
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
                Map(face.FirstCorner), Map(face.SecondCorner), Map(face.ThirdCorner), Map(face.FourthCorner)
            };
            var hasFourthVertex = !SamePoint(face.ThirdCorner, face.FourthCorner) &&
                                  !SamePoint(face.FirstCorner, face.FourthCorner);
            var triangles = new List<GpuVector3> { vertices[0], vertices[1], vertices[2] };
            if (hasFourthVertex)
                triangles.AddRange([vertices[0], vertices[2], vertices[3]]);

            // The DXF perimeter carries hidden-edge flags; deriving lines from triangles adds the fill diagonal.
            AddTriangles(scene, layer, triangles, face, generateMeshEdges: false, isFace3DFill: true);

            var visibleEdges = new List<GpuVector3>(8);
            AddVisibleEdge(InvisibleEdgeFlags.First, vertices[0], vertices[1]);
            AddVisibleEdge(InvisibleEdgeFlags.Second, vertices[1], vertices[2]);
            if (hasFourthVertex)
            {
                AddVisibleEdge(InvisibleEdgeFlags.Third, vertices[2], vertices[3]);
                AddVisibleEdge(InvisibleEdgeFlags.Fourth, vertices[3], vertices[0]);
            }
            else
            {
                AddVisibleEdge(InvisibleEdgeFlags.Third, vertices[2], vertices[0]);
            }
            AddLineSegments(scene, layer, visibleEdges, face);

            // An empty result can be a valid zero-area or fully hidden face, not an unsupported entity.
            return true;

            void AddVisibleEdge(InvisibleEdgeFlags edgeFlag, GpuVector3 start, GpuVector3 end)
            {
                if (face.Flags.HasFlag(edgeFlag) || (end - start).LengthSquared <= 1e-12f)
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
            // ACadSharp represents both SOLID and TRACE as four OCS corners, with elevation in each corner's Z.
            var first = Map(new XY(solid.FirstCorner.X, solid.FirstCorner.Y), solid.Normal, solid.FirstCorner.Z);
            var second = Map(new XY(solid.SecondCorner.X, solid.SecondCorner.Y), solid.Normal, solid.SecondCorner.Z);
            var third = Map(new XY(solid.ThirdCorner.X, solid.ThirdCorner.Y), solid.Normal, solid.ThirdCorner.Z);
            var fourth = Map(new XY(solid.FourthCorner.X, solid.FourthCorner.Y), solid.Normal, solid.FourthCorner.Z);
            var points = new List<GpuVector3> { first, second, third };
            if ((fourth - third).LengthSquared > 1e-12f && (fourth - first).LengthSquared > 1e-12f)
                points.AddRange([second, third, fourth]);
            return AddTriangles(scene, GetLayer(scene, solid.Layer?.Name), points, solid);
        }

        private static bool AddEntity(SceneGraph scene, Mesh dxfMesh)
        {
            var points = new List<GpuVector3>();
            foreach (var face in dxfMesh.Faces)
            {
                if (face.Length < 3)
                    continue;
                if (face.Any(index => index < 0 || index >= dxfMesh.Vertices.Count))
                    throw new InvalidDataException("Mesh contains a vertex index outside its vertex list.");

                var v0 = Map(dxfMesh.Vertices[face[0]]);
                var v1 = Map(dxfMesh.Vertices[face[1]]);
                var v2 = Map(dxfMesh.Vertices[face[2]]);
                points.AddRange([v0, v1, v2]);
                if (face.Length >= 4)
                    points.AddRange([v0, v2, Map(dxfMesh.Vertices[face[3]])]);
            }
            return AddTriangles(scene, GetLayer(scene, dxfMesh.Layer?.Name), points, dxfMesh);
        }

        private static bool AddEntity(SceneGraph scene, PolyfaceMesh polyFaceMesh)
        {
            var layer = GetLayer(scene, polyFaceMesh.Layer?.Name);
            var sourceVertices = polyFaceMesh.Vertices
                .Select(vertex => Map(vertex.Location))
                .ToArray();
            var visibleEdges = new List<GpuVector3>();
            var fillLoaded = false;

            foreach (var face in polyFaceMesh.Faces)
            {
                // A zero fourth index omits that corner; remove it before closing the triangle perimeter.
                var indexes = new[] { face.Index1, face.Index2, face.Index3, face.Index4 }
                    .Where(index => index != 0)
                    .ToArray();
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
                    faceVertices.Add(sourceVertices[currentIndex]);
                    if (current > 0)
                    {
                        visibleEdges.Add(sourceVertices[currentIndex]);
                        visibleEdges.Add(sourceVertices[nextIndex]);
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
            Entity sourceEntity,
            LoadContext context)
        {
            var layer = GetLayer(scene, sourceEntity.Layer?.Name);
            var styleElements = mline.Style?.Elements.ToArray() ?? [];
            if (styleElements.Length == 0 || mline.Vertices.Count < 2)
                return false;

            var loaded = false;
            for (var elementIndex = 0; elementIndex < styleElements.Length; elementIndex++)
            {
                var points = new List<GpuVector3>(mline.Vertices.Count);
                foreach (var vertex in mline.Vertices)
                {
                    var offset = vertex.Segments.Count > elementIndex && vertex.Segments[elementIndex].Parameters.Count > 0
                        ? vertex.Segments[elementIndex].Parameters[0]
                        : styleElements[elementIndex].Offset * mline.ScaleFactor;
                    points.Add(Map(vertex.Position + vertex.Miter * offset));
                }
                loaded |= AddLineStrip(scene, layer, points, sourceEntity);
            }

            return loaded;
        }

        private static bool AddEntity(SceneGraph scene, PolygonMesh polygonMesh)
        {
            var vertices = polygonMesh.Vertices.Select(vertex => Map(vertex.Location)).ToArray();
            var columns = polygonMesh.MVertexCount;
            var rows = polygonMesh.NVertexCount;
            if (columns < 2 || rows < 2 || vertices.Length < columns * rows)
                return false;

            var closeColumns = polygonMesh.Flags.HasFlag(PolylineFlags.ClosedPolylineOrClosedPolygonMeshInM);
            var closeRows = polygonMesh.Flags.HasFlag(PolylineFlags.ClosedPolygonMeshInN);
            var columnCells = closeColumns ? columns : columns - 1;
            var rowCells = closeRows ? rows : rows - 1;
            var triangles = new List<GpuVector3>(rowCells * columnCells * 6);
            for (var row = 0; row < rowCells; row++)
            {
                var nextRow = (row + 1) % rows;
                for (var column = 0; column < columnCells; column++)
                {
                    var nextColumn = (column + 1) % columns;
                    var a = vertices[row * columns + column];
                    var b = vertices[row * columns + nextColumn];
                    var c = vertices[nextRow * columns + nextColumn];
                    var d = vertices[nextRow * columns + column];
                    triangles.AddRange([a, b, c, a, c, d]);
                }
            }

            return AddTriangles(scene, GetLayer(scene, polygonMesh.Layer?.Name), triangles, polygonMesh);
        }


        private static bool AddEntity(SceneGraph scene, Wipeout wipeout, LoadContext context)
        {
            var points = wipeout.ClipBoundaryVertices;
            if (points == null || points.Count == 0)
                return false;

            if (points.Count < 2)
                points = [new XY(-0.5, -0.5), new XY(wipeout.Size.X - 0.5, wipeout.Size.Y - 0.5)];
            if (points.Count == 2)
            {
                // DXF rectangular wipeouts store opposite clipping corners instead of a closed polygon.
                var first = points[0];
                var second = points[1];
                points =
                [
                    new XY(first.X, first.Y),
                    new XY(second.X, first.Y),
                    new XY(second.X, second.Y),
                    new XY(first.X, second.Y)
                ];
            }
            if (points.Count < 3)
                return false;

            var layer = GetLayer(scene, wipeout.Layer?.Name);
            var triangulated = TriangulatePolygon(points, new XYZ(0, 0, 1), 0);
            // WIPEOUT/IMAGE clipping points use a local pixel coordinate system:
            // (0, 0) is the image's top-left corner, X follows U, and Y grows
            // opposite V. InsertPoint is the lower-left WCS corner. This is the
            // WCS conversion used by the IMAGE/WIPEOUT format, including the
            // half-pixel edge offsets.
            var imageOrigin = wipeout.InsertPoint +
                wipeout.UVector * 0.5 -
                wipeout.VVector * 0.5;
            var imageHeight = wipeout.Size.Y;
            var triangles = triangulated.Select(point =>
            {
                var wcs = imageOrigin +
                    wipeout.UVector * point.X +
                    wipeout.VVector * (imageHeight - point.Y);
                return Map(wcs);
            }).ToList();
            var loaded = AddTriangles(scene, layer, triangles, wipeout, ViewportBackground.DefaultPackedColor);
            if (loaded)
                AddIssue(context, wipeout, wipeout, DxfLoadIssueKind.StyleDegraded,
                    "WIPEOUT is rendered as an opaque viewport-background mask; its DXF frame is not drawn.");
            return loaded;
        }

        private static List<GpuVector3> TriangulatePolygon(
            IReadOnlyList<XY> points,
            XYZ normal,
            double elevation)
        {
            var contours = new List<List<PointF>>
            {
                points.Select(point => new PointF((float)point.X, (float)point.Y)).ToList()
            };
            Common.Triangulate(contours, LibTessDotNet.WindingRule.EvenOdd, out var tessellated);
            return tessellated.Chunk(2)
                .Select(pair => Map(new XY(pair[0], pair[1]), normal, elevation))
                .ToList();
        }


    }
}
