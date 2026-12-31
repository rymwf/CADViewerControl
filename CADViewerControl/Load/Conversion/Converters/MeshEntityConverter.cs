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
        public EntityConversionStatus TryConvert(SceneGraph scene, Entity entity, Entity sourceEntity, LoadContext context) =>
            entity switch
            {
                Face3D face => ConvertFace3D(scene, face, context) ? EntityConversionStatus.Converted : EntityConversionStatus.NoGeometry,
                Solid solid => ConvertSolid(scene, solid, context) ? EntityConversionStatus.Converted : EntityConversionStatus.NoGeometry,
                Mesh dxfMesh => ConvertMesh(scene, dxfMesh, context) ? EntityConversionStatus.Converted : EntityConversionStatus.NoGeometry,
                PolyfaceMesh polyFaceMesh => ConvertPolyfaceMesh(scene, polyFaceMesh, context) ? EntityConversionStatus.Converted : EntityConversionStatus.NoGeometry,
                PolygonMesh polygonMesh => ConvertPolygonMesh(scene, polygonMesh, context) ? EntityConversionStatus.Converted : EntityConversionStatus.NoGeometry,
                ModelerGeometry modelerGeometry => ConvertModelerGeometry(scene, modelerGeometry, context) ? EntityConversionStatus.Converted : EntityConversionStatus.NoGeometry,
                Wipeout wipeout => ConvertWipeout(scene, wipeout, context) ? EntityConversionStatus.Converted : EntityConversionStatus.NoGeometry,
                _ => EntityConversionStatus.NotHandled
            };

        private static bool ConvertFace3D(SceneGraph scene, Face3D face, LoadContext context)
        {
            var layer = GeometryWriter.GetLayer(scene, face.Layer?.Name);
            var a = DxfCoordinateMap.Map(face.FirstCorner);
            var b = DxfCoordinateMap.Map(face.SecondCorner);
            var c = DxfCoordinateMap.Map(face.ThirdCorner);
            var d = DxfCoordinateMap.Map(face.FourthCorner);
            var hasFourthVertex = !DxfCoordinateMap.SamePoint(face.ThirdCorner, face.FourthCorner) &&
                                  !DxfCoordinateMap.SamePoint(face.FirstCorner, face.FourthCorner);
            var triangles = context.FaceTriangles;
            triangles.Clear();
            triangles.Add(a);
            triangles.Add(b);
            triangles.Add(c);
            if (hasFourthVertex)
            {
                triangles.Add(a);
                triangles.Add(c);
                triangles.Add(d);
            }

            var hasFill = GeometryWriter.AddTriangles(scene, layer, triangles, face, generateMeshEdges: false, isFace3DFill: true, context: context);
            if (hasFill && face.Flags != 0)
            {
                // Retain only masked source sides for silhouette-capable styles. The fill can
                // omit degenerate triangles, so locate endpoints in the actual emitted vertices.
                var fill = layer.Drawables[^1];
                AddMaskedSide(InvisibleEdgeFlags.First, a, b);
                AddMaskedSide(InvisibleEdgeFlags.Second, b, c);
                AddMaskedSide(InvisibleEdgeFlags.Third, c, d);
                AddMaskedSide(InvisibleEdgeFlags.Fourth, d, a);

                void AddMaskedSide(InvisibleEdgeFlags flag, Vec3 start, Vec3 end)
                {
                    if ((face.Flags & flag) == 0 || SameMappedPoint(start, end))
                        return;
                    int first = -1, second = -1;
                    for (var i = 0; i < fill.vertexCount; i++)
                    {
                        var point = scene.Vertices[fill.vertexOffset + i].Position;
                        if (point == start) first = i;
                        if (point == end) second = i;
                    }
                    if (first < 0 || second < 0)
                        return;
                    fill.ExplicitEdgeIndices ??= [];
                    fill.ExplicitEdgeIndices.Add((ushort)first);
                    fill.ExplicitEdgeIndices.Add((ushort)second);
                }
            }

            var visibleEdges = context.FaceEdges;
            visibleEdges.Clear();
            List<Vec3>? visiblePoints = null;
            // DXF group 70 masks the four source edges, including repeated corners.
            AddVisibleEdge(InvisibleEdgeFlags.First, a, b);
            AddVisibleEdge(InvisibleEdgeFlags.Second, b, c);
            AddVisibleEdge(InvisibleEdgeFlags.Third, c, d);
            AddVisibleEdge(InvisibleEdgeFlags.Fourth, d, a);
            GeometryWriter.AddLineSegments(scene, layer, visibleEdges, face, GeometryRenderRole.SurfaceMeshEdge);

            // In outline styles AutoCAD also shows a face collapsed to a segment when
            // both nonzero sides are masked. Keep the native isolated points below.
            if (!hasFill && visibleEdges.Count == 0 && face.Flags != 0)
            {
                var end = !SameMappedPoint(a, b) ? b : !SameMappedPoint(a, c) ? c : d;
                if (!SameMappedPoint(a, end) && OnSegmentEnd(b) && OnSegmentEnd(c) && OnSegmentEnd(d))
                {
                    var outline = GeometryWriter.BeginMesh(scene, layer, face, GeometryPrimitive.LineStrip);
                    outline.RenderState.Role = GeometryRenderRole.Face3DOutline;
                    scene.Vertices.Add(new ViewerVertex(a));
                    scene.Vertices.Add(new ViewerVertex(end));
                    outline.vertexCount = 2;
                }
                else if (SameMappedPoint(a, end) && visiblePoints == null)
                {
                    // All four corners coincide and every source side is hidden.
                    var point = GeometryWriter.BeginMesh(scene, layer, face, GeometryPrimitive.Points);
                    point.RenderState.Role = GeometryRenderRole.Face3DMaskedPoint;
                    scene.Vertices.Add(new ViewerVertex(a));
                    point.vertexCount = 1;
                }

                bool OnSegmentEnd(Vec3 point) => SameMappedPoint(point, a) || SameMappedPoint(point, end);
            }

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
                        pointMesh.RenderState.Role = GeometryRenderRole.Face3DPoint;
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
                    triangles.AddRange([second, fourth, third]);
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
            var sourceVertices = polyFaceMesh.Vertices
                .Select(vertex => DxfCoordinateMap.Map(vertex.Location))
                .ToArray();
            var groupOrder = new List<(string LayerName, uint? ColorOverride)>();
            var groups = new Dictionary<(string LayerName, uint? ColorOverride), (List<Vec3> Triangles, List<Vec3> Edges)>();

            foreach (var face in polyFaceMesh.Faces)
            {
                var indexes = new[] { face.Index1, face.Index2, face.Index3, face.Index4 }
                    .Where(index => index != 0)
                    .ToArray();

                var effectiveLayerName = !string.IsNullOrWhiteSpace(face.Layer?.Name)
                    ? face.Layer!.Name
                    : polyFaceMesh.Layer?.Name ?? "0";
                var effectiveDxfLayer = face.Layer ?? polyFaceMesh.Layer;
                uint? faceColorOverride = null;
                if (!face.Color.IsByLayer && !face.Color.IsByBlock)
                {
                    faceColorOverride = StyleResolver.GetColor(face.Color, effectiveDxfLayer, face.Transparency);
                }
                else if (face.Color.IsByLayer && face.Layer != null &&
                         !string.Equals(face.Layer.Name, polyFaceMesh.Layer?.Name, StringComparison.OrdinalIgnoreCase))
                {
                    faceColorOverride = StyleResolver.GetColor(ACadSharp.Color.ByLayer, face.Layer, face.Transparency);
                }

                var key = (effectiveLayerName, faceColorOverride);
                if (!groups.TryGetValue(key, out var group))
                {
                    group = ([], []);
                    groups[key] = group;
                    groupOrder.Add(key);
                }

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
                        group.Edges.Add(sourceVertices[currentIndex]);
                        group.Edges.Add(sourceVertices[nextIndex]);
                    }
                }

                if (faceVertices.Count >= 3)
                {
                    group.Triangles.Add(faceVertices[0]);
                    group.Triangles.Add(faceVertices[1]);
                    group.Triangles.Add(faceVertices[2]);
                    if (faceVertices.Count >= 4)
                    {
                        group.Triangles.Add(faceVertices[0]);
                        group.Triangles.Add(faceVertices[2]);
                        group.Triangles.Add(faceVertices[3]);
                    }
                }
            }

            var fillLoaded = false;
            var edgesLoaded = false;
            foreach (var key in groupOrder)
            {
                var (triangles, edges) = groups[key];
                var groupLayer = GeometryWriter.GetLayer(scene, key.LayerName);
                if (triangles.Count >= 3)
                {
                    fillLoaded |= GeometryWriter.AddTriangles(
                        scene,
                        groupLayer,
                        triangles,
                        polyFaceMesh,
                        color: key.ColorOverride,
                        generateMeshEdges: false,
                        context: context,
                        surfaceMeshFill: true);
                }
                if (edges.Count >= 2)
                {
                    edgesLoaded |= GeometryWriter.AddLineSegments(
                        scene,
                        groupLayer,
                        edges,
                        polyFaceMesh,
                        GeometryRenderRole.SurfaceMeshEdge,
                        color: key.ColorOverride,
                        context: context);
                }
            }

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
                var edges = CollectFaceBoundaryEdges(data.Faces, data.FaceHoles);
                loaded |= AddIndexedSurfaceMesh(scene, layer, vertices, data.Faces, edges, modelerGeometry, context, faceHoles: data.FaceHoles);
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
                // Triangulate in clip-space XY before mapping to world/RTC space via wipeout U/V
                // so OriginOffset is subtracted exactly once.
                var contours = new List<List<PointF>>
                {
                    points.Select(point => new PointF((float)point.X, (float)point.Y)).ToList()
                };
                Common.Triangulate(contours, LibTessDotNet.WindingRule.EvenOdd, out var tessellated);
                var triangles = tessellated.Chunk(2)
                    .Select(pair => MapBoundaryPoint(new XY(pair[0], pair[1])))
                    .ToList();
                loaded |= GeometryWriter.AddTriangles(
                    scene,
                    layer,
                    triangles,
                    wipeout,
                    ViewportBackground.DefaultPackedColor,
                    generateMeshEdges: false,
                    context: context);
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

        private static List<(int Start, int End)> CollectFaceBoundaryEdges(
            IReadOnlyList<int[]> faces,
            IReadOnlyDictionary<int, List<int[]>>? faceHoles = null)
        {
            var edges = new List<(int Start, int End)>();
            for (var faceIndex = 0; faceIndex < faces.Count; faceIndex++)
            {
                var face = faces[faceIndex];
                for (var index = 0; index < face.Length; index++)
                    edges.Add((face[index], face[(index + 1) % face.Length]));

                if (faceHoles != null && faceHoles.TryGetValue(faceIndex, out var holes))
                {
                    foreach (var hole in holes)
                    {
                        for (var index = 0; index < hole.Length; index++)
                            edges.Add((hole[index], hole[(index + 1) % hole.Length]));
                    }
                }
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
            IReadOnlyList<Vec2>? sourceTextureCoordinates = null,
            IReadOnlyDictionary<int, List<int[]>>? faceHoles = null)
        {
            if (vertices.Count < 3)
                return false;

            foreach (var (start, end) in edgeTopology)
            {
                if (start < 0 || end < 0 || start >= vertices.Count || end >= vertices.Count)
                    throw new InvalidDataException("Mesh edge contains a vertex index outside its vertex list.");
            }

            var workingVertices = new List<Vec3>(vertices);
            var hasSourceUvs = sourceTextureCoordinates?.Count == vertices.Count;
            var workingUvs = hasSourceUvs ? new List<Vec2>(sourceTextureCoordinates!) : null;
            var normalSums = new List<Vec3>(vertices.Count);
            for (var i = 0; i < vertices.Count; i++)
                normalSums.Add(Vec3.Zero);

            var globalTriangles = new List<(int A, int B, int C)>();
            var faceRecords = new List<(int[] Outer, int TriStart, int TriCount)>();

            for (var faceIndex = 0; faceIndex < faces.Count; faceIndex++)
            {
                var face = faces[faceIndex];
                if (face.Length < 3)
                    continue;
                if (face.Any(index => index < 0 || index >= vertices.Count))
                    throw new InvalidDataException("Mesh contains a face index outside its vertex list.");

                List<int[]>? holes = null;
                if (faceHoles != null && faceHoles.TryGetValue(faceIndex, out var rawHoles) && rawHoles.Count > 0)
                {
                    foreach (var hole in rawHoles)
                    {
                        if (hole.Any(index => index < 0 || index >= vertices.Count))
                            throw new InvalidDataException("Mesh contains a hole index outside its vertex list.");
                    }
                    holes = rawHoles;
                }

                var triStart = globalTriangles.Count;
                if (face.Length == 3 && holes == null)
                {
                    var a = face[0];
                    var b = face[1];
                    var c = face[2];
                    var normal = Vec3.Cross(workingVertices[b] - workingVertices[a], workingVertices[c] - workingVertices[a]);
                    if (normal.LengthSquared > 1e-12f)
                    {
                        normalSums[a] += normal;
                        normalSums[b] += normal;
                        normalSums[c] += normal;
                        globalTriangles.Add((a, b, c));
                    }
                }
                else if (face.Length == 4 && holes == null && IsConvexQuad(workingVertices, face))
                {
                    for (var index = 1; index + 1 < 4; index++)
                    {
                        var a = face[0];
                        var b = face[index];
                        var c = face[index + 1];
                        var normal = Vec3.Cross(workingVertices[b] - workingVertices[a], workingVertices[c] - workingVertices[a]);
                        if (normal.LengthSquared <= 1e-12f)
                            continue;
                        normalSums[a] += normal;
                        normalSums[b] += normal;
                        normalSums[c] += normal;
                        globalTriangles.Add((a, b, c));
                    }
                }
                else
                {
                    TriangulateIndexedFace3D(face, holes, workingVertices, workingUvs, normalSums, globalTriangles);
                }

                var triCount = globalTriangles.Count - triStart;
                if (triCount > 0)
                    faceRecords.Add((face, triStart, triCount));
            }

            if (globalTriangles.Count == 0)
                return false;

            const int MaxChunkVertices = ushort.MaxValue + 1;
            var planarBounds = GeometryWriter.BoundsOf(workingVertices);

            Vec3 ResolveNormal(int index)
            {
                var n = normalSums[index];
                return n.LengthSquared <= 1e-12f ? Vec3.UnitZ : n.Normalized();
            }

            if (workingVertices.Count <= MaxChunkVertices)
            {
                var mesh = GeometryWriter.BeginMesh(scene, layer, entity, GeometryPrimitive.Triangles);
                mesh.RenderState.Role = GeometryRenderRole.SurfaceMeshFill;
                mesh.RenderState.EdgePolicy = GeometryEdgePolicy.Generate;
                GeometryWriter.ApplyMaterial(scene, mesh, entity, context);
                mesh.HasExplicitEdgeTopology = true;

                var surfaceFaceVertices = new List<ushort>();
                var surfaceFaceCounts = new List<int>(faceRecords.Count);
                foreach (var (outer, _, _) in faceRecords)
                {
                    surfaceFaceCounts.Add(outer.Length);
                    foreach (var vertexIndex in outer)
                        surfaceFaceVertices.Add((ushort)vertexIndex);
                }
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
                    if (start == end)
                        continue;
                    mesh.ExplicitEdgeIndices.Add((ushort)start);
                    mesh.ExplicitEdgeIndices.Add((ushort)end);
                }

                var useMaterialTexture = mesh.RenderState.MaterialTextureIndex >= 0;
                var useUvs = useMaterialTexture && workingUvs != null && workingUvs.Count == workingVertices.Count;
                for (var index = 0; index < workingVertices.Count; index++)
                {
                    var position = workingVertices[index];
                    var uv = useUvs
                        ? workingUvs![index]
                        : useMaterialTexture ? GeometryWriter.ProjectUv(position, planarBounds) : default;
                    scene.Vertices.Add(new ViewerVertex(position, ResolveNormal(index), uv));
                }
                mesh.vertexCount = (uint)workingVertices.Count;
                mesh.firstIndex = (uint)scene.Indices.Count;
                foreach (var (a, b, c) in globalTriangles)
                {
                    scene.Indices.Add((ushort)a);
                    scene.Indices.Add((ushort)b);
                    scene.Indices.Add((ushort)c);
                }
                mesh.indexCount = (uint)(globalTriangles.Count * 3);
                return true;
            }

            // Multi-chunk path for meshes exceeding the 16-bit vertex index limit.
            var emittedEdges = new bool[edgeTopology.Count];
            var chunkIndex = 0;
            var faceCursor = 0;
            while (faceCursor < faceRecords.Count)
            {
                var localMap = new Dictionary<int, ushort>();
                var localVerts = new List<int>();
                var localTriangles = new List<ushort>();
                var localFaceVerts = new List<ushort>();
                var localFaceCounts = new List<int>();
                var needed = new HashSet<int>();

                while (faceCursor < faceRecords.Count)
                {
                    var (outer, triStart, triCount) = faceRecords[faceCursor];
                    needed.Clear();
                    foreach (var v in outer)
                    {
                        if (!localMap.ContainsKey(v))
                            needed.Add(v);
                    }
                    for (var ti = triStart; ti < triStart + triCount; ti++)
                    {
                        var (a, b, c) = globalTriangles[ti];
                        if (!localMap.ContainsKey(a)) needed.Add(a);
                        if (!localMap.ContainsKey(b)) needed.Add(b);
                        if (!localMap.ContainsKey(c)) needed.Add(c);
                    }
                    if (localVerts.Count > 0 && localVerts.Count + needed.Count > MaxChunkVertices)
                        break;

                    ushort MapVertex(int globalIdx)
                    {
                        if (!localMap.TryGetValue(globalIdx, out var localIdx))
                        {
                            localIdx = (ushort)localVerts.Count;
                            localMap[globalIdx] = localIdx;
                            localVerts.Add(globalIdx);
                        }
                        return localIdx;
                    }

                    localFaceCounts.Add(outer.Length);
                    foreach (var v in outer)
                        localFaceVerts.Add(MapVertex(v));
                    for (var ti = triStart; ti < triStart + triCount; ti++)
                    {
                        var (a, b, c) = globalTriangles[ti];
                        localTriangles.Add(MapVertex(a));
                        localTriangles.Add(MapVertex(b));
                        localTriangles.Add(MapVertex(c));
                    }
                    faceCursor++;
                }

                if (localTriangles.Count == 0)
                    break;

                var chunkMesh = GeometryWriter.BeginMesh(scene, layer, entity, GeometryPrimitive.Triangles);
                chunkMesh.RenderState.Role = GeometryRenderRole.SurfaceMeshFill;
                chunkMesh.RenderState.EdgePolicy = GeometryEdgePolicy.Generate;
                GeometryWriter.ApplyMaterial(scene, chunkMesh, entity, context);
                chunkMesh.HasExplicitEdgeTopology = true;
                chunkMesh.SurfaceFaces = new SurfaceFaceTopology
                {
                    VertexIndices = localFaceVerts.ToArray(),
                    FaceVertexCounts = localFaceCounts.ToArray(),
                };
                chunkMesh.ExplicitEdgeIndices = [];
                for (var ei = 0; ei < edgeTopology.Count; ei++)
                {
                    if (emittedEdges[ei])
                        continue;
                    var (start, end) = edgeTopology[ei];
                    if (start == end)
                    {
                        emittedEdges[ei] = true;
                        continue;
                    }
                    if (localMap.TryGetValue(start, out var ls) && localMap.TryGetValue(end, out var le))
                    {
                        chunkMesh.ExplicitEdgeIndices.Add(ls);
                        chunkMesh.ExplicitEdgeIndices.Add(le);
                        emittedEdges[ei] = true;
                    }
                }

                var useMaterialTexture = chunkMesh.RenderState.MaterialTextureIndex >= 0;
                var useUvs = useMaterialTexture && workingUvs != null && workingUvs.Count == workingVertices.Count;
                foreach (var globalIdx in localVerts)
                {
                    var position = workingVertices[globalIdx];
                    var uv = useUvs
                        ? workingUvs![globalIdx]
                        : useMaterialTexture ? GeometryWriter.ProjectUv(position, planarBounds) : default;
                    scene.Vertices.Add(new ViewerVertex(position, ResolveNormal(globalIdx), uv));
                }
                chunkMesh.vertexCount = (uint)localVerts.Count;
                chunkMesh.firstIndex = (uint)scene.Indices.Count;
                scene.Indices.AddRange(localTriangles);
                chunkMesh.indexCount = (uint)localTriangles.Count;
                chunkIndex++;
            }

            // Emit any cross-chunk boundary edges that did not fit inside a single chunk.
            var remainingEdges = new List<Vec3>();
            for (var ei = 0; ei < edgeTopology.Count; ei++)
            {
                if (emittedEdges[ei])
                    continue;
                var (start, end) = edgeTopology[ei];
                if (start == end)
                    continue;
                remainingEdges.Add(workingVertices[start]);
                remainingEdges.Add(workingVertices[end]);
            }
            if (remainingEdges.Count >= 2)
                GeometryWriter.AddLineSegments(scene, layer, remainingEdges, entity, GeometryRenderRole.SurfaceMeshEdge, context: context);

            return chunkIndex > 0;
        }

        private static bool IsConvexQuad(IReadOnlyList<Vec3> vertices, int[] face)
        {
            var n0 = Vec3.Cross(vertices[face[1]] - vertices[face[0]], vertices[face[2]] - vertices[face[1]]);
            var n1 = Vec3.Cross(vertices[face[2]] - vertices[face[1]], vertices[face[3]] - vertices[face[2]]);
            var n2 = Vec3.Cross(vertices[face[3]] - vertices[face[2]], vertices[face[0]] - vertices[face[3]]);
            var n3 = Vec3.Cross(vertices[face[0]] - vertices[face[3]], vertices[face[1]] - vertices[face[0]]);
            var refNormal = n0;
            if (n1.LengthSquared > refNormal.LengthSquared) refNormal = n1;
            if (n2.LengthSquared > refNormal.LengthSquared) refNormal = n2;
            if (n3.LengthSquared > refNormal.LengthSquared) refNormal = n3;
            if (refNormal.LengthSquared <= 1e-12f)
                return false;
            return Vec3.Dot(n0, refNormal) >= -1e-6f &&
                   Vec3.Dot(n1, refNormal) >= -1e-6f &&
                   Vec3.Dot(n2, refNormal) >= -1e-6f &&
                   Vec3.Dot(n3, refNormal) >= -1e-6f;
        }

        private static void TriangulateIndexedFace3D(
            int[] outer,
            List<int[]>? holes,
            List<Vec3> workingVertices,
            List<Vec2>? workingUvs,
            List<Vec3> normalSums,
            List<(int A, int B, int C)> outputTriangles)
        {
            // Newell's method yields a robust plane normal even for concave 3D polygons.
            var faceNormal = Vec3.Zero;
            for (var i = 0; i < outer.Length; i++)
            {
                var curr = workingVertices[outer[i]];
                var next = workingVertices[outer[(i + 1) % outer.Length]];
                faceNormal += new Vec3(
                    (curr.Y - next.Y) * (curr.Z + next.Z),
                    (curr.Z - next.Z) * (curr.X + next.X),
                    (curr.X - next.X) * (curr.Y + next.Y));
            }
            if (faceNormal.LengthSquared <= 1e-12f)
                return;
            faceNormal = faceNormal.Normalized();

            var reference = MathF.Abs(faceNormal.X) < 0.9f ? Vec3.UnitX : Vec3.UnitY;
            var uAxis = Vec3.Cross(reference, faceNormal).Normalized();
            var vAxis = Vec3.Cross(faceNormal, uAxis).Normalized();
            var origin = workingVertices[outer[0]];

            var tess = new LibTessDotNet.Tess();
            void AddLoop(int[] loop)
            {
                var contour = new LibTessDotNet.ContourVertex[loop.Length];
                for (var i = 0; i < loop.Length; i++)
                {
                    var d = workingVertices[loop[i]] - origin;
                    contour[i].Position = new LibTessDotNet.Vec3(Vec3.Dot(d, uAxis), Vec3.Dot(d, vAxis), 0f);
                    contour[i].Data = loop[i];
                }
                tess.AddContour(contour, LibTessDotNet.ContourOrientation.Original);
            }

            AddLoop(outer);
            if (holes != null)
            {
                foreach (var hole in holes)
                {
                    if (hole.Length >= 3)
                        AddLoop(hole);
                }
            }

            tess.Tessellate(LibTessDotNet.WindingRule.EvenOdd, LibTessDotNet.ElementType.Polygons, 3);
            var elements = tess.Elements;
            var tessVerts = tess.Vertices;

            int ResolveVertex(int tessIndex)
            {
                var tv = tessVerts[tessIndex];
                if (tv.Data is int originalIndex)
                    return originalIndex;
                var pos = origin + uAxis * tv.Position.X + vAxis * tv.Position.Y;
                var newIndex = workingVertices.Count;
                workingVertices.Add(pos);
                normalSums.Add(Vec3.Zero);
                if (workingUvs != null)
                    workingUvs.Add(default);
                tv.Data = newIndex;
                return newIndex;
            }

            for (var i = 0; i + 2 < elements.Length; i += 3)
            {
                var a = ResolveVertex(elements[i]);
                var b = ResolveVertex(elements[i + 1]);
                var c = ResolveVertex(elements[i + 2]);
                if (a == b || b == c || a == c)
                    continue;
                var triNormal = Vec3.Cross(workingVertices[b] - workingVertices[a], workingVertices[c] - workingVertices[a]);
                if (triNormal.LengthSquared <= 1e-12f)
                    continue;
                if (Vec3.Dot(triNormal, faceNormal) < 0f)
                {
                    (b, c) = (c, b);
                    triNormal = -triNormal;
                }
                normalSums[a] += triNormal;
                normalSums[b] += triNormal;
                normalSums[c] += triNormal;
                outputTriangles.Add((a, b, c));
            }
        }
    }
}
