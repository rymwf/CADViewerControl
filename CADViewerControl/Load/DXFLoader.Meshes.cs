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
using CadViewer3D.Scene;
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
        private static bool AddEntity(SceneGraph scene, Face3D face, LoadContext context)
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
            AddTriangles(scene, layer, triangles, face, generateMeshEdges: false, isFace3DFill: true, context: context);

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

        private static bool AddEntity(SceneGraph scene, Solid solid, LoadContext context)
        {
            // ACadSharp represents both SOLID and TRACE as four OCS corners, with elevation in each corner's Z.
            var first = Map(new XY(solid.FirstCorner.X, solid.FirstCorner.Y), solid.Normal, solid.FirstCorner.Z);
            var second = Map(new XY(solid.SecondCorner.X, solid.SecondCorner.Y), solid.Normal, solid.SecondCorner.Z);
            var third = Map(new XY(solid.ThirdCorner.X, solid.ThirdCorner.Y), solid.Normal, solid.ThirdCorner.Z);
            var fourth = Map(new XY(solid.FourthCorner.X, solid.FourthCorner.Y), solid.Normal, solid.FourthCorner.Z);
            var layer = GetLayer(scene, solid.Layer?.Name);
            var loaded = false;

            if (scene.FillMode)
            {
                var triangles = new List<GpuVector3> { first, second, third };
                if ((fourth - third).LengthSquared > 1e-12f && (fourth - first).LengthSquared > 1e-12f)
                    triangles.AddRange([second, third, fourth]);
                loaded |= AddTriangles(
                    scene,
                    layer,
                    triangles,
                    solid,
                    generateMeshEdges: false,
                    context: context);
            }

            // DXF SOLID/TRACE corner codes are ordered 10, 11, 12, 13, but the
            // perimeter walks 10 -> 11 -> 13 -> 12. The 11 -> 12 shared fill
            // diagonal is not an entity edge. Three-corner SOLIDs repeat corner 12
            // as corner 13, so the degenerate fourth edge is omitted.
            var perimeter = new List<GpuVector3>(8);
            AddBoundaryEdge(first, second);
            AddBoundaryEdge(second, fourth);
            AddBoundaryEdge(fourth, third);
            AddBoundaryEdge(third, first);
            loaded |= AddLineSegments(scene, layer, perimeter, solid);
            return loaded;

            void AddBoundaryEdge(GpuVector3 start, GpuVector3 end)
            {
                if ((end - start).LengthSquared <= 1e-12f)
                    return;

                for (var index = 0; index < perimeter.Count; index += 2)
                {
                    var existingStart = perimeter[index];
                    var existingEnd = perimeter[index + 1];
                    if ((SameMappedPoint(start, existingStart) && SameMappedPoint(end, existingEnd)) ||
                        (SameMappedPoint(start, existingEnd) && SameMappedPoint(end, existingStart)))
                        return;
                }

                perimeter.Add(start);
                perimeter.Add(end);
            }

            static bool SameMappedPoint(GpuVector3 left, GpuVector3 right) =>
                (left - right).LengthSquared <= 1e-12f;
        }

        private static bool AddEntity(SceneGraph scene, Mesh dxfMesh, LoadContext context)
        {
            var vertices = dxfMesh.Vertices.Select(Map).ToArray();
            var faces = dxfMesh.Faces.Where(face => face.Length >= 3).ToArray();
            foreach (var face in faces)
                if (face.Any(index => index < 0 || index >= vertices.Length))
                    throw new InvalidDataException("Mesh contains a vertex index outside its vertex list.");

            var edges = dxfMesh.Edges.Count > 0
                ? dxfMesh.Edges.Select(edge => (edge.Start, edge.End)).ToList()
                : CollectFaceBoundaryEdges(faces);
            return AddIndexedSurfaceMesh(
                scene,
                GetLayer(scene, dxfMesh.Layer?.Name),
                vertices,
                faces,
                edges,
                dxfMesh,
                context,
                dxfMesh.TextureCoordinates
                    .Select(uv => new OpenTK.Mathematics.Vector2((float)uv.X, (float)uv.Y))
                    .ToArray());
        }

        private static bool AddEntity(SceneGraph scene, PolyfaceMesh polyFaceMesh, LoadContext context)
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
                    fillLoaded |= AddTriangles(
                        scene,
                        layer,
                        triangles,
                        polyFaceMesh,
                        generateMeshEdges: false,
                        context: context,
                        surfaceMeshFill: true);
                }
            }

            var edgesLoaded = AddLineSegments(scene, layer, visibleEdges, polyFaceMesh, GeometryRenderRole.SurfaceMeshEdge);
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

            var segmentCount = mline.Flags.HasFlag(MLineFlags.Closed)
                ? mline.Vertices.Count
                : mline.Vertices.Count - 1;
            var loaded = false;
            for (var elementIndex = 0; elementIndex < styleElements.Length; elementIndex++)
            {
                var linePath = new List<GpuVector3>();

                void FlushLinePath()
                {
                    if (linePath.Count >= 2)
                        loaded |= AddLineStrip(scene, layer, linePath, sourceEntity);
                    linePath.Clear();
                }

                void AppendLine(GpuVector3 start, GpuVector3 end)
                {
                    if (NearlySame(start, end))
                        return;

                    if (linePath.Count > 0 && NearlySame(linePath[^1], start))
                    {
                        if (!NearlySame(linePath[^1], end))
                            linePath.Add(end);
                        return;
                    }

                    FlushLinePath();
                    linePath.Add(start);
                    linePath.Add(end);
                }

                MLine.Vertex.Segment? SegmentAt(MLine.Vertex vertex) =>
                    vertex.Segments.Count > elementIndex ? vertex.Segments[elementIndex] : null;

                for (var segmentIndex = 0; segmentIndex < segmentCount; segmentIndex++)
                {
                    var vertex = mline.Vertices[segmentIndex];
                    var nextVertex = mline.Vertices[(segmentIndex + 1) % mline.Vertices.Count];
                    var vertexSegment = SegmentAt(vertex);
                    var nextVertexSegment = SegmentAt(nextVertex);
                    IReadOnlyList<double> parameters = vertexSegment == null
                        ? Array.Empty<double>()
                        : vertexSegment.Parameters;
                    IReadOnlyList<double> nextParameters = nextVertexSegment == null
                        ? Array.Empty<double>()
                        : nextVertexSegment.Parameters;
                    var defaultOffset = styleElements[elementIndex].Offset * mline.ScaleFactor;
                    var offset = parameters.Count > 0 ? parameters[0] : defaultOffset;
                    var nextOffset = nextParameters.Count > 0 ? nextParameters[0] : defaultOffset;
                    var lineStart = Map(vertex.Position + vertex.Miter * offset);
                    var lineEnd = Map(nextVertex.Position + nextVertex.Miter * nextOffset);

                    var direction = Map(vertex.Direction);
                    if (direction.LengthSquared <= 1e-12f)
                    {
                        direction = lineEnd - lineStart;
                        if (direction.LengthSquared <= 1e-12f)
                            continue;
                    }
                    direction.Normalize();

                    var lineStartOffset = parameters.Count > 1 && double.IsFinite(parameters[1])
                        ? parameters[1]
                        : 0;
                    lineStart += direction * (float)lineStartOffset;
                    var lineLength = OpenTK.Mathematics.Vector3.Dot(lineEnd - lineStart, direction);
                    if (!float.IsFinite(lineLength) || lineLength <= Epsilon)
                    {
                        FlushLinePath();
                        continue;
                    }

                    if (parameters.Count <= 2)
                    {
                        AppendLine(lineStart, lineEnd);
                        continue;
                    }

                    var distance = 0.0;
                    var isVisible = true;
                    for (var parameterIndex = 2; parameterIndex < parameters.Count; parameterIndex++)
                    {
                        var parameter = parameters[parameterIndex];
                        if (!double.IsFinite(parameter))
                            continue;

                        var boundary = Math.Clamp(parameter, distance, lineLength);
                        if (isVisible && boundary - distance > Epsilon)
                        {
                            var dashStart = lineStart + direction * (float)distance;
                            var dashEnd = boundary >= lineLength - Epsilon
                                ? lineEnd
                                : lineStart + direction * (float)boundary;
                            AppendLine(dashStart, dashEnd);
                        }

                        if (isVisible)
                            FlushLinePath();
                        distance = boundary;
                        isVisible = !isVisible;
                    }

                    if (isVisible && lineLength - distance > Epsilon)
                        AppendLine(lineStart + direction * (float)distance, lineEnd);
                    else
                        FlushLinePath();
                }

                FlushLinePath();
            }

            return loaded;
        }

        private static bool AddEntity(SceneGraph scene, PolygonMesh polygonMesh, LoadContext context)
        {
            var sourceVertices = polygonMesh.Vertices.ToArray();
            // DXF POLYLINE mesh vertices are stored as M rows with N varying inside each row.
            var columns = polygonMesh.NVertexCount;
            var rows = polygonMesh.MVertexCount;
            var meshVertices = sourceVertices;
            if (polygonMesh.Flags.HasFlag(PolylineFlags.SplineFit))
            {
                var splineFitVertices = sourceVertices
                    .Where(vertex => vertex.Flags.HasFlag(VertexFlags.SplineVertexFromSplineFitting))
                    .ToArray();
                if (splineFitVertices.Length > 0)
                {
                    columns = polygonMesh.NSmoothSurfaceDensity;
                    rows = polygonMesh.MSmoothSurfaceDensity;
                    meshVertices = splineFitVertices;
                }
            }

            if (columns < 2 || rows < 2 || meshVertices.Length < columns * rows)
                return false;

            var vertices = meshVertices.Select(vertex => Map(vertex.Location)).ToArray();

            var closeColumns = polygonMesh.Flags.HasFlag(PolylineFlags.ClosedPolygonMeshInN);
            var closeRows = polygonMesh.Flags.HasFlag(PolylineFlags.ClosedPolylineOrClosedPolygonMeshInM);
            var columnCells = closeColumns ? columns : columns - 1;
            var rowCells = closeRows ? rows : rows - 1;
            var faces = new List<int[]>(rowCells * columnCells);
            for (var row = 0; row < rowCells; row++)
            {
                var nextRow = (row + 1) % rows;
                for (var column = 0; column < columnCells; column++)
                {
                    var nextColumn = (column + 1) % columns;
                    // Walk +M then +N so the right-hand normal faces the side of
                    // increasing M×N (for the common XY grid that is +Z).
                    faces.Add([
                        row * columns + column,
                        nextRow * columns + column,
                        nextRow * columns + nextColumn,
                        row * columns + nextColumn
                    ]);
                }
            }

            var edges = new List<(int Start, int End)>();
            for (var row = 0; row < rows; row++)
            {
                var nextRow = (row + 1) % rows;
                for (var column = 0; column < columns; column++)
                {
                    var nextColumn = (column + 1) % columns;
                    if (column < columns - 1 || closeColumns)
                        edges.Add((row * columns + column, row * columns + nextColumn));
                    if (row < rows - 1 || closeRows)
                        edges.Add((row * columns + column, nextRow * columns + column));
                }
            }

            return AddIndexedSurfaceMesh(
                scene,
                GetLayer(scene, polygonMesh.Layer?.Name),
                vertices,
                faces,
                edges,
                polygonMesh,
                context);
        }

        private static bool AddEntity(SceneGraph scene, ModelerGeometry modelerGeometry, LoadContext context)
        {
            var provider = new ProxyModelerGeometryProvider();
            if (!provider.TryGetGeometry(modelerGeometry, out var data))
            {
                AddIssue(context, modelerGeometry, modelerGeometry, DxfLoadIssueKind.StyleDegraded,
                    "No supported proxy or wireframe geometry is available; SAT/SAB modeler data was not evaluated.");
                return false;
            }

            var layer = GetLayer(scene, modelerGeometry.Layer?.Name);
            var loaded = false;
            if (data.Vertices.Count >= 3 && data.Faces.Count > 0)
            {
                var vertices = data.Vertices.Select(Map).ToArray();
                var edges = CollectFaceBoundaryEdges(data.Faces);
                loaded |= AddIndexedSurfaceMesh(scene, layer, vertices, data.Faces, edges, modelerGeometry, context);
            }

            foreach (var (wirePoints, closed) in data.Wires)
            {
                var firstDrawable = layer.Drawables.Count;
                if (!AddLineStrip(scene, layer, wirePoints.Select(Map).ToArray(), modelerGeometry, close: closed))
                    continue;
                for (var index = firstDrawable; index < layer.Drawables.Count; index++)
                    layer.Drawables[index].RenderState.Role = GeometryRenderRole.SurfaceMeshEdge;
                loaded = true;
            }

            if (modelerGeometry.AcisData is { Length: > 0 })
                AddIssue(context, modelerGeometry, modelerGeometry, DxfLoadIssueKind.StyleDegraded,
                    "The SAT/SAB modeler payload was displayed from proxy geometry; exact ACIS surfaces and material mapping were not evaluated.");
            else if (data.Faces.Count > 0)
                AddIssue(context, modelerGeometry, modelerGeometry, DxfLoadIssueKind.StyleDegraded,
                    "The modeler entity was displayed from proxy faces; no ACIS surface evaluation was performed.");
            else if (data.Wires.Count > 0 && data.Faces.Count == 0)
                AddIssue(context, modelerGeometry, modelerGeometry, DxfLoadIssueKind.StyleDegraded,
                    "Only wireframe proxy geometry is available; shaded surfaces and hidden-face occlusion are unavailable.");

            return loaded;
        }

        private static List<(int Start, int End)> CollectFaceBoundaryEdges(IEnumerable<int[]> faces)
        {
            var edges = new List<(int Start, int End)>();
            foreach (var face in faces)
            {
                for (var index = 0; index < face.Length; index++)
                    edges.Add((face[index], face[(index + 1) % face.Length]));
            }
            return edges;
        }

        private static bool AddIndexedSurfaceMesh(
            SceneGraph scene,
            ViewerLayer layer,
            IReadOnlyList<GpuVector3> vertices,
            IReadOnlyList<int[]> faces,
            IReadOnlyList<(int Start, int End)> edgeTopology,
            Entity entity,
            LoadContext context,
            IReadOnlyList<OpenTK.Mathematics.Vector2>? sourceTextureCoordinates = null)
        {
            if (vertices.Count < 3 || vertices.Count > ushort.MaxValue + 1)
            {
                if (vertices.Count > ushort.MaxValue + 1)
                    throw new InvalidDataException("Mesh exceeds the viewer's 16-bit index limit.");
                return false;
            }

            var triangles = new List<ushort>();
            var normalSums = new GpuVector3[vertices.Count];
            foreach (var face in faces)
            {
                if (face.Length < 3)
                    continue;
                if (face.Any(index => index < 0 || index >= vertices.Count))
                    throw new InvalidDataException("Mesh contains a face index outside its vertex list.");

                for (var index = 1; index + 1 < face.Length; index++)
                {
                    var first = face[0];
                    var second = face[index];
                    var third = face[index + 1];
                    var normal = GpuVector3.Cross(vertices[second] - vertices[first], vertices[third] - vertices[first]);
                    if (normal.LengthSquared <= 1e-12f)
                        continue;
                    normalSums[first] += normal;
                    normalSums[second] += normal;
                    normalSums[third] += normal;
                    triangles.Add((ushort)first);
                    triangles.Add((ushort)second);
                    triangles.Add((ushort)third);
                }
            }

            if (triangles.Count == 0)
                return false;

            var mesh = BeginMesh(scene, layer, entity, PrimitiveType.Triangles);
            mesh.RenderState.Role = GeometryRenderRole.SurfaceMeshFill;
            mesh.RenderState.EdgePolicy = GeometryEdgePolicy.Generate;
            ApplyMaterial(scene, mesh, entity, context);
            mesh.HasExplicitEdgeTopology = true;
            mesh.ExplicitEdgeIndices = [];
            foreach (var (start, end) in edgeTopology)
            {
                if (start < 0 || end < 0 || start >= vertices.Count || end >= vertices.Count)
                    throw new InvalidDataException("Mesh edge contains a vertex index outside its vertex list.");
                if (start == end)
                    continue;
                mesh.ExplicitEdgeIndices.Add((ushort)start);
                mesh.ExplicitEdgeIndices.Add((ushort)end);
            }

            var useSourceTextureCoordinates = mesh.RenderState.MaterialTextureIndex >= 0 &&
                                              sourceTextureCoordinates?.Count == vertices.Count;
            var planarBounds = mesh.RenderState.MaterialTextureIndex >= 0 ? BoundsOf(vertices) : default;
            foreach (var (position, index) in vertices.Select((position, index) => (position, index)))
            {
                var normal = normalSums[index];
                if (normal.LengthSquared <= 1e-12f)
                    normal = GpuVector3.UnitZ;
                else
                    normal.Normalize();
                var uv = useSourceTextureCoordinates
                    ? sourceTextureCoordinates![index]
                    : mesh.RenderState.MaterialTextureIndex >= 0 ? ProjectUv(position, planarBounds) : default;
                scene.Vertices.Add(new ViewerVertex(position, normal, uv));
            }
            mesh.vertexCount = (uint)vertices.Count;
            mesh.firstIndex = (uint)scene.Indices.Count;
            scene.Indices.AddRange(triangles);
            mesh.indexCount = (uint)triangles.Count;
            return true;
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
