// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Drawing;
using System.IO;
using ACadSharp;
using ACadSharp.Entities;
using CSMath;
using CadViewer3D.Mathematics;
using CadViewer3D.Render;
using CadViewer3D.Scene;
using SceneGraph = CadViewer3D.Scene.Scene;
using ViewerLayer = CadViewer3D.Scene.Layer;
using ViewerMesh = CadViewer3D.Scene.SceneGeometry;
using ViewerVertex = CadViewer3D.Scene.Vertex;

namespace CadViewer3D.Load
{
    internal sealed class MeshEntityConverter : IEntityConverter
    {
        public bool TryConvert(SceneGraph scene, Entity entity, Entity sourceEntity, LoadContext context) =>
            entity switch
            {
                Face3D face => ConvertFace3D(scene, face, context),
                Solid solid => ConvertSolid(scene, solid, context),
                Mesh dxfMesh => ConvertMesh(scene, dxfMesh, context),
                PolyfaceMesh polyFaceMesh => ConvertPolyfaceMesh(scene, polyFaceMesh, context),
                PolygonMesh polygonMesh => ConvertPolygonMesh(scene, polygonMesh, context),
                ModelerGeometry modelerGeometry => ConvertModelerGeometry(scene, modelerGeometry, context),
                Wipeout wipeout => ConvertWipeout(scene, wipeout, context),
                _ => false
            };

        private static bool ConvertFace3D(SceneGraph scene, Face3D face, LoadContext context)
        {
            var layer = GeometryWriter.GetLayer(scene, face.Layer?.Name);
            var vertices = new[]
            {
                DxfCoordinateMap.Map(face.FirstCorner), DxfCoordinateMap.Map(face.SecondCorner), DxfCoordinateMap.Map(face.ThirdCorner), DxfCoordinateMap.Map(face.FourthCorner)
            };
            var hasFourthVertex = !DxfCoordinateMap.SamePoint(face.ThirdCorner, face.FourthCorner) &&
                                  !DxfCoordinateMap.SamePoint(face.FirstCorner, face.FourthCorner);
            var triangles = new List<Vec3> { vertices[0], vertices[1], vertices[2] };
            if (hasFourthVertex)
                triangles.AddRange([vertices[0], vertices[2], vertices[3]]);

            GeometryWriter.AddTriangles(scene, layer, triangles, face, generateMeshEdges: false, isFace3DFill: true, context: context);

            var visibleEdges = new List<Vec3>(8);
            List<Vec3>? visiblePoints = null;
            // DXF group 70 masks the four source edges, including repeated corners.
            AddVisibleEdge(InvisibleEdgeFlags.First, vertices[0], vertices[1]);
            AddVisibleEdge(InvisibleEdgeFlags.Second, vertices[1], vertices[2]);
            AddVisibleEdge(InvisibleEdgeFlags.Third, vertices[2], vertices[3]);
            AddVisibleEdge(InvisibleEdgeFlags.Fourth, vertices[3], vertices[0]);
            GeometryWriter.AddLineSegments(scene, layer, visibleEdges, face, GeometryRenderRole.SurfaceMeshEdge);

            if (visiblePoints != null)
            {
                ViewerMesh? pointMesh = null;
                foreach (var point in visiblePoints)
                {
                    // Visible line endpoints already cover these boundary points.
                    if (ContainsMappedPoint(visibleEdges, point))
                        continue;
                    if (pointMesh == null)
                    {
                        pointMesh = GeometryWriter.BeginMesh(scene, layer, face, GeometryPrimitive.Points);
                        pointMesh.RenderState.PointMarkerStyle = PointMarkerStyle.Native;
                    }
                    scene.Vertices.Add(new ViewerVertex(point));
                    pointMesh.vertexCount++;
                }
            }

            return true;

            void AddVisibleEdge(InvisibleEdgeFlags edgeFlag, Vec3 start, Vec3 end)
            {
                if (face.Flags.HasFlag(edgeFlag))
                    return;
                if (SameMappedPoint(start, end))
                {
                    visiblePoints ??= new List<Vec3>(4);
                    if (!ContainsMappedPoint(visiblePoints, start))
                        visiblePoints.Add(start);
                    return;
                }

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

            static bool ContainsMappedPoint(List<Vec3> points, Vec3 candidate)
            {
                foreach (var point in points)
                    if (SameMappedPoint(point, candidate))
                        return true;
                return false;
            }

            static bool SameMappedPoint(Vec3 left, Vec3 right) =>
                (left - right).LengthSquared <= 1e-12f;
        }

        private static bool ConvertSolid(SceneGraph scene, Solid solid, LoadContext context)
        {
            var first = DxfCoordinateMap.Map(new XY(solid.FirstCorner.X, solid.FirstCorner.Y), solid.Normal, solid.FirstCorner.Z);
            var second = DxfCoordinateMap.Map(new XY(solid.SecondCorner.X, solid.SecondCorner.Y), solid.Normal, solid.SecondCorner.Z);
            var third = DxfCoordinateMap.Map(new XY(solid.ThirdCorner.X, solid.ThirdCorner.Y), solid.Normal, solid.ThirdCorner.Z);
            var fourth = DxfCoordinateMap.Map(new XY(solid.FourthCorner.X, solid.FourthCorner.Y), solid.Normal, solid.FourthCorner.Z);
            var layer = GeometryWriter.GetLayer(scene, solid.Layer?.Name);
            var loaded = false;

            if (scene.FillMode)
            {
                var triangles = new List<Vec3> { first, second, third };
                if ((fourth - third).LengthSquared > 1e-12f && (fourth - first).LengthSquared > 1e-12f)
                    triangles.AddRange([second, third, fourth]);
                loaded |= GeometryWriter.AddTriangles(
                    scene,
                    layer,
                    triangles,
                    solid,
                    keepFilledInWireframe: true,
                    fill2D: true,
                    generateMeshEdges: false,
                    context: context);
            }

            var perimeter = new List<Vec3>(8);
            AddBoundaryEdge(first, second);
            AddBoundaryEdge(second, fourth);
            AddBoundaryEdge(fourth, third);
            AddBoundaryEdge(third, first);
            loaded |= GeometryWriter.AddLineSegments(scene, layer, perimeter, solid, GeometryRenderRole.SurfaceMeshEdge);
            return loaded;

            void AddBoundaryEdge(Vec3 start, Vec3 end)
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

            static bool SameMappedPoint(Vec3 left, Vec3 right) =>
                (left - right).LengthSquared <= 1e-12f;
        }

        private static bool ConvertMesh(SceneGraph scene, Mesh dxfMesh, LoadContext context)
        {
            var vertices = dxfMesh.Vertices.Select(DxfCoordinateMap.Map).ToArray();
            var faces = dxfMesh.Faces.Where(face => face.Length >= 3).ToArray();
            foreach (var face in faces)
                if (face.Any(index => index < 0 || index >= vertices.Length))
                    throw new InvalidDataException("Mesh contains a vertex index outside its vertex list.");

            var edges = dxfMesh.Edges.Count > 0
                ? dxfMesh.Edges.Select(edge => (edge.Start, edge.End)).ToList()
                : CollectFaceBoundaryEdges(faces);

            // AutoCAD displays a MESH at its subdivision level (DXF group 91) using
            // Catmull-Clark smoothing; the level-0 control cage only defines the surface.
            if (dxfMesh.SubdivisionLevel > 0)
            {
                if (dxfMesh.Edges.Any(edge => edge.Crease is double crease && crease != 0d))
                {
                    GeometryWriter.AddIssue(context, dxfMesh, dxfMesh, DxfLoadIssueKind.StyleDegraded,
                        "MESH crease values are not evaluated; the level-0 control cage is displayed.");
                }
                else if (dxfMesh.TextureCoordinates.Any())
                {
                    GeometryWriter.AddIssue(context, dxfMesh, dxfMesh, DxfLoadIssueKind.StyleDegraded,
                        "MESH subdivision is skipped for meshes with per-vertex texture coordinates; the level-0 control cage is displayed.");
                }
                else if (MeshSubdivision.TrySubdivide(
                             vertices,
                             faces,
                             edges,
                             dxfMesh.SubdivisionLevel,
                             out var subdividedVertices,
                             out var subdividedFaces,
                             out var subdividedEdges,
                             out var appliedLevels))
                {
                    if (appliedLevels > 0)
                    {
                        vertices = subdividedVertices.ToArray();
                        faces = subdividedFaces.ToArray();
                        // Isolines follow the level-0 topology edges as limit curves on
                        // the smoothed surface, matching AutoCAD's MESH display.
                        edges = subdividedEdges;
                    }
                    if (appliedLevels < dxfMesh.SubdivisionLevel)
                    {
                        GeometryWriter.AddIssue(context, dxfMesh, dxfMesh, DxfLoadIssueKind.StyleDegraded,
                            $"MESH subdivision level {dxfMesh.SubdivisionLevel} exceeds the display geometry budget; level {appliedLevels} is displayed.");
                    }
                }
                else
                {
                    GeometryWriter.AddIssue(context, dxfMesh, dxfMesh, DxfLoadIssueKind.StyleDegraded,
                        "MESH subdivision could not be evaluated; the level-0 control cage is displayed.");
                }
            }

            return AddIndexedSurfaceMesh(
                scene,
                GeometryWriter.GetLayer(scene, dxfMesh.Layer?.Name),
                vertices,
                faces,
                edges,
                dxfMesh,
                context,
                dxfMesh.TextureCoordinates
                    .Select(uv => new Vec2((float)uv.X, (float)uv.Y))
                    .ToArray());
        }

        private static bool ConvertPolyfaceMesh(SceneGraph scene, PolyfaceMesh polyFaceMesh, LoadContext context)
        {
            var layer = GeometryWriter.GetLayer(scene, polyFaceMesh.Layer?.Name);
            var sourceVertices = polyFaceMesh.Vertices
                .Select(vertex => DxfCoordinateMap.Map(vertex.Location))
                .ToArray();
            var visibleEdges = new List<Vec3>();
            var fillLoaded = false;

            foreach (var face in polyFaceMesh.Faces)
            {
                var indexes = new[] { face.Index1, face.Index2, face.Index3, face.Index4 }
                    .Where(index => index != 0)
                    .ToArray();
                var faceVertices = new List<Vec3>();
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
                    var triangles = new List<Vec3> { faceVertices[0], faceVertices[1], faceVertices[2] };
                    if (faceVertices.Count >= 4)
                        triangles.AddRange([faceVertices[0], faceVertices[2], faceVertices[3]]);
                    fillLoaded |= GeometryWriter.AddTriangles(
                        scene,
                        layer,
                        triangles,
                        polyFaceMesh,
                        generateMeshEdges: false,
                        context: context,
                        surfaceMeshFill: true);
                }
            }

            var edgesLoaded = GeometryWriter.AddLineSegments(scene, layer, visibleEdges, polyFaceMesh, GeometryRenderRole.SurfaceMeshEdge);
            return fillLoaded || edgesLoaded;
        }

        private static bool ConvertPolygonMesh(SceneGraph scene, PolygonMesh polygonMesh, LoadContext context)
        {
            var sourceVertices = polygonMesh.Vertices.ToArray();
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

            var vertices = meshVertices.Select(vertex => DxfCoordinateMap.Map(vertex.Location)).ToArray();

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
                GeometryWriter.GetLayer(scene, polygonMesh.Layer?.Name),
                vertices,
                faces,
                edges,
                polygonMesh,
                context);
        }

        private static bool ConvertModelerGeometry(SceneGraph scene, ModelerGeometry modelerGeometry, LoadContext context)
        {
            var provider = new ProxyModelerGeometryProvider();
            if (!provider.TryGetGeometry(modelerGeometry, out var data))
            {
                GeometryWriter.AddIssue(context, modelerGeometry, modelerGeometry, DxfLoadIssueKind.StyleDegraded,
                    "No supported proxy or wireframe geometry is available; SAT/SAB modeler data was not evaluated.");
                return false;
            }

            var layer = GeometryWriter.GetLayer(scene, modelerGeometry.Layer?.Name);
            var loaded = false;
            if (data.Vertices.Count >= 3 && data.Faces.Count > 0)
            {
                var vertices = data.Vertices.Select(DxfCoordinateMap.Map).ToArray();
                var edges = CollectFaceBoundaryEdges(data.Faces);
                loaded |= AddIndexedSurfaceMesh(scene, layer, vertices, data.Faces, edges, modelerGeometry, context);
            }

            foreach (var (wirePoints, closed) in data.Wires)
            {
                var firstDrawable = layer.Drawables.Count;
                if (!GeometryWriter.AddLineStrip(scene, layer, wirePoints.Select(DxfCoordinateMap.Map).ToArray(), modelerGeometry, close: closed))
                    continue;
                for (var index = firstDrawable; index < layer.Drawables.Count; index++)
                    layer.Drawables[index].RenderState.Role = GeometryRenderRole.SurfaceMeshEdge;
                loaded = true;
            }

            if (modelerGeometry.AcisData is { Length: > 0 })
                GeometryWriter.AddIssue(context, modelerGeometry, modelerGeometry, DxfLoadIssueKind.StyleDegraded,
                    "The SAT/SAB modeler payload was displayed from proxy geometry; exact ACIS surfaces and material mapping were not evaluated.");
            else if (data.Faces.Count > 0)
                GeometryWriter.AddIssue(context, modelerGeometry, modelerGeometry, DxfLoadIssueKind.StyleDegraded,
                    "The modeler entity was displayed from proxy faces; no ACIS surface evaluation was performed.");
            else if (data.Wires.Count > 0 && data.Faces.Count == 0)
                GeometryWriter.AddIssue(context, modelerGeometry, modelerGeometry, DxfLoadIssueKind.StyleDegraded,
                    "Only wireframe proxy geometry is available; shaded surfaces and hidden-face occlusion are unavailable.");

            return loaded;
        }

        private static bool ConvertWipeout(SceneGraph scene, Wipeout wipeout, LoadContext context)
        {
            var points = wipeout.ClipBoundaryVertices;
            if (points == null || points.Count == 0)
                return false;

            if (points.Count < 2)
                points = [new XY(-0.5, -0.5), new XY(wipeout.Size.X - 0.5, wipeout.Size.Y - 0.5)];
            if (points.Count == 2)
            {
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

            var layer = GeometryWriter.GetLayer(scene, wipeout.Layer?.Name);
            var imageOrigin = wipeout.InsertPoint +
                wipeout.UVector * 0.5 -
                wipeout.VVector * 0.5;
            var imageHeight = wipeout.Size.Y;
            Vec3 MapBoundaryPoint(XY point)
            {
                var wcs = imageOrigin +
                    wipeout.UVector * point.X +
                    wipeout.VVector * (imageHeight - point.Y);
                return DxfCoordinateMap.Map(wcs);
            }

            var loaded = false;
            // AutoCAD: FILLMODE=0 suppresses wipeout fill; frames still follow WIPEOUTFRAME.
            if (scene.FillMode)
            {
                // TriangulatePolygon returns clip-space XY in Vec3.X/Y; remap with wipeout U/V.
                var triangles = TriangulatePolygon(points, new XYZ(0, 0, 1), 0)
                    .Select(point => MapBoundaryPoint(new XY(point.X, point.Y)))
                    .ToList();
                loaded |= GeometryWriter.AddTriangles(
                    scene,
                    layer,
                    triangles,
                    wipeout,
                    ViewportBackground.DefaultPackedColor,
                    generateMeshEdges: false);
            }

            // AutoCAD WIPEOUTFRAME 1/2: display frame. Role must stay Standard (not Wipeout)
            // so the outline stays on the native-line path instead of WipeoutPass.
            if (context.DisplayWipeoutFrames)
            {
                var frameSegments = new List<Vec3>(points.Count * 2);
                for (var index = 0; index < points.Count; index++)
                {
                    frameSegments.Add(MapBoundaryPoint(points[index]));
                    frameSegments.Add(MapBoundaryPoint(points[(index + 1) % points.Count]));
                }
                loaded |= GeometryWriter.AddLineSegments(
                    scene,
                    layer,
                    frameSegments,
                    wipeout,
                    GeometryRenderRole.Standard);
            }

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
            IReadOnlyList<Vec3> vertices,
            IReadOnlyList<int[]> faces,
            IReadOnlyList<(int Start, int End)> edgeTopology,
            Entity entity,
            LoadContext context,
            IReadOnlyList<Vec2>? sourceTextureCoordinates = null)
        {
            if (vertices.Count < 3 || vertices.Count > ushort.MaxValue + 1)
            {
                if (vertices.Count > ushort.MaxValue + 1)
                    throw new InvalidDataException("Mesh exceeds the viewer's 16-bit index limit.");
                return false;
            }

            var triangles = new List<ushort>();
            var surfaceFaceVertices = new List<ushort>();
            var surfaceFaceCounts = new List<int>();
            var normalSums = new Vec3[vertices.Count];
            foreach (var face in faces)
            {
                if (face.Length < 3)
                    continue;
                if (face.Any(index => index < 0 || index >= vertices.Count))
                    throw new InvalidDataException("Mesh contains a face index outside its vertex list.");

                var faceTriangleStart = triangles.Count;
                for (var index = 1; index + 1 < face.Length; index++)
                {
                    var first = face[0];
                    var second = face[index];
                    var third = face[index + 1];
                    var normal = Vec3.Cross(vertices[second] - vertices[first], vertices[third] - vertices[first]);
                    if (normal.LengthSquared <= 1e-12f)
                        continue;
                    normalSums[first] += normal;
                    normalSums[second] += normal;
                    normalSums[third] += normal;
                    triangles.Add((ushort)first);
                    triangles.Add((ushort)second);
                    triangles.Add((ushort)third);
                }

                if (triangles.Count > faceTriangleStart)
                {
                    surfaceFaceCounts.Add(face.Length);
                    foreach (var vertexIndex in face)
                        surfaceFaceVertices.Add((ushort)vertexIndex);
                }
            }

            if (triangles.Count == 0)
                return false;

            var mesh = GeometryWriter.BeginMesh(scene, layer, entity, GeometryPrimitive.Triangles);
            mesh.RenderState.Role = GeometryRenderRole.SurfaceMeshFill;
            mesh.RenderState.EdgePolicy = GeometryEdgePolicy.Generate;
            GeometryWriter.ApplyMaterial(scene, mesh, entity, context);
            mesh.HasExplicitEdgeTopology = true;
            if (surfaceFaceCounts.Count > 0)
            {
                mesh.SurfaceFaces = new SurfaceFaceTopology
                {
                    VertexIndices = surfaceFaceVertices.ToArray(),
                    FaceVertexCounts = surfaceFaceCounts.ToArray(),
                };
            }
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
            var planarBounds = mesh.RenderState.MaterialTextureIndex >= 0 ? GeometryWriter.BoundsOf(vertices) : default;
            foreach (var (position, index) in vertices.Select((position, index) => (position, index)))
            {
                var normal = normalSums[index];
                if (normal.LengthSquared <= 1e-12f)
                    normal = Vec3.UnitZ;
                else
                    normal = normal.Normalized();
                var uv = useSourceTextureCoordinates
                    ? sourceTextureCoordinates![index]
                    : mesh.RenderState.MaterialTextureIndex >= 0 ? GeometryWriter.ProjectUv(position, planarBounds) : default;
                scene.Vertices.Add(new ViewerVertex(position, normal, uv));
            }
            mesh.vertexCount = (uint)vertices.Count;
            mesh.firstIndex = (uint)scene.Indices.Count;
            scene.Indices.AddRange(triangles);
            mesh.indexCount = (uint)triangles.Count;
            return true;
        }

        private static List<Vec3> TriangulatePolygon(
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
                .Select(pair => DxfCoordinateMap.Map(new XY(pair[0], pair[1]), normal, elevation))
                .ToList();
        }
    }
}