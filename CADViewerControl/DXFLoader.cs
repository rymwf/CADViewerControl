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

namespace OpenTK.Wpf
{
    /// <summary>Converts model-space netDxf entities into the viewer scene.</summary>
    internal static class DXFLoader
    {
        private const int Precision = 32;
        private const double Epsilon = 1e-8;

        private sealed class LoadContext
        {
            internal LoadContext(string baseDirectory, List<DxfLoadIssue> issues)
            {
                BaseDirectory = baseDirectory;
                Issues = issues;
            }

            internal string BaseDirectory { get; }
            internal List<DxfLoadIssue> Issues { get; }
            internal List<PendingInfiniteLine> PendingInfiniteLines { get; } = [];
            internal int CurrentSceneEntityId { get; set; } = -1;
            internal string? CurrentEntityHandle { get; set; }
        }

        private sealed class PendingInfiniteLine
        {
            internal PendingInfiniteLine(
                EntityObject source,
                EntityObject rootEntity,
                int sceneEntityId,
                string? entityHandle,
                Layer layer,
                netDxf.Vector3 origin,
                netDxf.Vector3 direction,
                bool bothDirections)
            {
                Source = source;
                RootEntity = rootEntity;
                SceneEntityId = sceneEntityId;
                EntityHandle = entityHandle;
                Layer = layer;
                Origin = origin;
                Direction = direction;
                BothDirections = bothDirections;
            }

            internal EntityObject Source { get; }
            internal EntityObject RootEntity { get; }
            internal int SceneEntityId { get; }
            internal string? EntityHandle { get; }
            internal bool RootHasFiniteGeometry { get; set; }
            internal Layer Layer { get; }
            internal netDxf.Vector3 Origin { get; }
            internal netDxf.Vector3 Direction { get; }
            internal bool BothDirections { get; }
        }

        private static GpuVector3 Map(netDxf.Vector3 value)
        {
            return new GpuVector3((float)value.X, (float)value.Y, (float)value.Z);
        }

        private static GpuVector3 Map(netDxf.Vector2 value, netDxf.Vector3 normal, double elevation)
        {
            return Map(netDxf.MathHelper.Transform(value, normal, elevation));
        }

        private static GpuVector3 Map(netDxf.Vector2 value)
        {
            return new GpuVector3((float)value.X, (float)value.Y, 0f);
        }

        private static uint GetColor(
            netDxf.AciColor color,
            netDxf.Tables.Layer? layer,
            netDxf.Transparency? transparency = null)
        {
            var value = color.ToColor();
            if (color.IsByLayer && layer != null)
                value = System.Drawing.Color.FromArgb(layer.Color.R, layer.Color.G, layer.Color.B);

            var effectiveTransparency = transparency == null || transparency.IsByLayer || transparency.IsByBlock
                ? (int)(layer?.Transparency.Value ?? 0)
                : transparency.Value;
            var alpha = (int)Math.Round((100 - Math.Clamp(effectiveTransparency, 0, 90)) * 255.0 / 100.0);
            return Common.PackUnorm4x8(value.R, value.G, value.B, alpha);
        }

        private static int GetAlpha(netDxf.Tables.Layer? layer, netDxf.Transparency? transparency)
        {
            var effectiveTransparency = transparency == null || transparency.IsByLayer || transparency.IsByBlock
                ? (int)(layer?.Transparency.Value ?? 0)
                : transparency.Value;
            return (int)Math.Round((100 - Math.Clamp(effectiveTransparency, 0, 90)) * 255.0 / 100.0);
        }

        private static float GetLineWidth(Lineweight lineweight)
        {
            return lineweight > 0 ? (float)lineweight * 10f : 1f;
        }

        private static LineType MapLineType(Linetype? lineType)
        {
            if (lineType == null || lineType.IsByLayer)
                return LineType.ByLayer;
            if (lineType.IsByBlock)
                return LineType.ByBlock;

            return lineType.Name.ToUpperInvariant() switch
            {
                "CENTER" or "CENTERX2" or "CENTER2" => LineType.Center,
                "DASHDOT" or "DASHDOT2" or "DASHDOTX2" => LineType.DashDot,
                "DASHED" or "DASHED2" or "DASHEDX2" => LineType.Dashed,
                "DOT" or "DOT2" or "DOTX2" => LineType.Dot,
                "GAS_LINE" or "GASLINE" => LineType.GasLine,
                "FENCELINE1" or "FENCELINE2" or "FENCE" => LineType.Fence,
                "BATTMAN" or "BATTING" or "BATTING_LINE" => LineType.Batting,
                _ => LineType.Continuous
            };
        }

        internal static DxfLoadOutcome Load(string file)
        {
            var scene = new Scene();
            var issues = new List<DxfLoadIssue>();
            var loadedEntityCount = 0;
            var skippedEntityCount = 0;

            try
            {
                if (!string.Equals(Path.GetExtension(file), ".dxf", StringComparison.OrdinalIgnoreCase))
                    return Failed(scene, "Only DXF files can be loaded.");

                var dxfVersion = DxfDocument.CheckDxfFileVersion(file);
                System.Diagnostics.Trace.WriteLine($"current dxf version {dxfVersion}");
                if (dxfVersion < netDxf.Header.DxfVersion.AutoCad2000)
                    return Failed(scene, $"DXF version {dxfVersion} is older than AutoCAD 2000.");

                var document = DxfDocument.Load(file);
                if (document == null)
                    return Failed(scene, $"Failed to load DXF file '{file}'.");

                document.Entities.ActiveLayout = Layout.ModelSpaceName;

                foreach (var dxfLayer in document.Layers)
                {
                    var layer = new Layer(dxfLayer.Name)
                    {
                        LineType = MapLineType(dxfLayer.Linetype),
                        Enable = dxfLayer.IsVisible,
                        Frozen = dxfLayer.IsFrozen
                    };
                    scene.Layers.Add(layer);
                }

                var context = new LoadContext(Path.GetDirectoryName(Path.GetFullPath(file))!, issues);
                foreach (var entity in document.Entities.All)
                {
                    context.CurrentSceneEntityId = scene.RegisterSceneEntity(entity.Handle);
                    context.CurrentEntityHandle = entity.Handle;
                    var firstVertex = scene.Vertices.Count;
                    var firstPendingLine = context.PendingInfiniteLines.Count;
                    var firstTexture = scene.ImageTextures.Count;
                    if (AddEntity(scene, entity, entity, context))
                        loadedEntityCount++;
                    else
                        skippedEntityCount++;

                    // Infinite children count with their owning top-level entity, including block inserts.
                    var rootHasFiniteGeometry = scene.Vertices.Count > firstVertex || scene.ImageTextures.Count > firstTexture;
                    for (var i = firstPendingLine; i < context.PendingInfiniteLines.Count; i++)
                        context.PendingInfiniteLines[i].RootHasFiniteGeometry = rootHasFiniteGeometry;
                }
                context.CurrentSceneEntityId = -1;
                context.CurrentEntityHandle = null;

                // Infinite entities are clipped after finite geometry has established a useful drawing extent.
                scene.UpdateAABB();
                var unresolvedInfiniteCount = ResolvePendingInfiniteLines(scene, context);
                loadedEntityCount -= unresolvedInfiniteCount;
                skippedEntityCount += unresolvedInfiniteCount;
                scene.UpdateAABB();
                scene.BuildSpatialIndex();

                var status = issues.Count == 0 ? DxfLoadStatus.Success : DxfLoadStatus.PartialSuccess;
                return new DxfLoadOutcome(
                    scene,
                    new DxfLoadResult(status, loadedEntityCount, skippedEntityCount, issues));
            }
            catch (Exception exception)
            {
                System.Diagnostics.Trace.WriteLine($"DXF load failed: {exception.Message}");
                return Failed(scene, exception.Message, loadedEntityCount, skippedEntityCount, issues);
            }
        }

        private static DxfLoadOutcome Failed(
            Scene scene,
            string message,
            int loadedEntityCount = 0,
            int skippedEntityCount = 0,
            IEnumerable<DxfLoadIssue>? issues = null)
        {
            scene.Dispose();
            return new DxfLoadOutcome(
                null,
                new DxfLoadResult(
                    DxfLoadStatus.Failed,
                    loadedEntityCount,
                    skippedEntityCount,
                    issues,
                    message));
        }

        private static bool AddEntity(
            Scene scene,
            EntityObject entity,
            EntityObject sourceEntity,
            LoadContext context)
        {
            if (entity == null)
                return false;

            if (!entity.IsVisible)
            {
                AddIssue(context, sourceEntity, entity, DxfLoadIssueKind.StyleDegraded,
                    "Entity is invisible or belongs to an invisible or frozen layer and was omitted.");
                return false;
            }

            var vertexCount = scene.Vertices.Count;
            var indexCount = scene.Indices.Count;
            var instanceCount = scene.InstanceAttributes.Count;
            var layers = scene.Layers.ToArray();
            var meshCounts = layers.Select(layer => layer.Meshes.Count).ToArray();
            var pendingCount = context.PendingInfiniteLines.Count;
            var textureCount = scene.ImageTextures.Count;
            var issueCount = context.Issues.Count;

            try
            {
                var loaded = AddEntityCore(scene, entity, sourceEntity, context);
                if (loaded)
                {
                    AssignSceneEntity(scene, context, layers, meshCounts);
                    AddLinetypeDiagnostic(sourceEntity, context, issueCount);
                }
                if (!loaded)
                {
                    RollbackEntity(scene, vertexCount, indexCount, instanceCount, textureCount, layers, meshCounts);
                    if (context.PendingInfiniteLines.Count > pendingCount)
                        context.PendingInfiniteLines.RemoveRange(pendingCount, context.PendingInfiniteLines.Count - pendingCount);
                    if (context.Issues.Count == issueCount)
                        AddIssue(context, sourceEntity, entity, DxfLoadIssueKind.UnsupportedEntity, "Entity type is not supported.");
                }
                return loaded;
            }
            catch (Exception exception)
            {
                RollbackEntity(scene, vertexCount, indexCount, instanceCount, textureCount, layers, meshCounts);
                if (context.PendingInfiniteLines.Count > pendingCount)
                    context.PendingInfiniteLines.RemoveRange(pendingCount, context.PendingInfiniteLines.Count - pendingCount);
                if (context.Issues.Count > issueCount)
                    context.Issues.RemoveRange(issueCount, context.Issues.Count - issueCount);
                AddIssue(context, sourceEntity, entity, DxfLoadIssueKind.ConversionFailed, exception.Message);
                return false;
            }
        }

        private static void AssignSceneEntity(Scene scene, LoadContext context, Layer[] originalLayers, int[] originalMeshCounts)
        {
            if (context.CurrentSceneEntityId < 0)
                return;

            for (var layerIndex = 0; layerIndex < scene.Layers.Count; layerIndex++)
            {
                var layer = scene.Layers[layerIndex];
                var firstMesh = layerIndex < originalLayers.Length && ReferenceEquals(layer, originalLayers[layerIndex])
                    ? originalMeshCounts[layerIndex]
                    : 0;
                for (var meshIndex = firstMesh; meshIndex < layer.Meshes.Count; meshIndex++)
                {
                    layer.Meshes[meshIndex].SceneEntityId = context.CurrentSceneEntityId;
                    layer.Meshes[meshIndex].EntityHandle = context.CurrentEntityHandle;
                }
            }
        }

        private static void RollbackEntity(
            Scene scene,
            int vertexCount,
            int indexCount,
            int instanceCount,
            int textureCount,
            Layer[] layers,
            int[] meshCounts)
        {
            scene.Vertices.RemoveRange(vertexCount, scene.Vertices.Count - vertexCount);
            scene.Indices.RemoveRange(indexCount, scene.Indices.Count - indexCount);
            scene.InstanceAttributes.RemoveRange(instanceCount, scene.InstanceAttributes.Count - instanceCount);
            for (var i = scene.ImageTextures.Count - 1; i >= textureCount; i--)
            {
                scene.ImageTextures[i].Dispose();
                scene.ImageTextures.RemoveAt(i);
            }

            for (var i = scene.Layers.Count - 1; i >= layers.Length; i--)
            {
                scene.Layers[i].Dispose();
                scene.Layers.RemoveAt(i);
            }

            for (var i = 0; i < layers.Length; i++)
            {
                var meshes = layers[i].Meshes;
                if (meshes.Count > meshCounts[i])
                    meshes.RemoveRange(meshCounts[i], meshes.Count - meshCounts[i]);
            }
        }

        private static void AddIssue(
            LoadContext context,
            EntityObject sourceEntity,
            EntityObject entity,
            DxfLoadIssueKind kind,
            string message)
        {
            var handle = string.IsNullOrWhiteSpace(sourceEntity.Handle) ? null : sourceEntity.Handle;
            context.Issues.Add(new DxfLoadIssue(entity.CodeName, handle, kind, message));
        }

        private static void AddLinetypeDiagnostic(EntityObject entity, LoadContext context, int issueCount)
        {
            if (context.Issues.Count != issueCount)
                return;
            var lineType = ResolveLinetype(entity);
            if (lineType?.Segments.Any(segment => segment is not LinetypeSimpleSegment) == true)
                AddIssue(context, entity, entity, DxfLoadIssueKind.StyleDegraded,
                    $"Complex linetype '{lineType.Name}' contains text or shape segments; those segments were omitted.");
            else if (lineType?.Segments.Count > 0 && lineType.Segments.All(segment => Math.Abs(segment.Length) <= Epsilon))
                AddIssue(context, entity, entity, DxfLoadIssueKind.StyleDegraded,
                    $"Linetype '{lineType.Name}' has no non-zero segment lengths; it was rendered continuously.");
        }

        private static Linetype? ResolveLinetype(EntityObject entity)
        {
            if (entity.Linetype == null || entity.Linetype.IsByLayer)
                return entity.Layer?.Linetype;
            if (entity.Linetype.IsByBlock)
                return entity.Layer?.Linetype;
            return entity.Linetype;
        }

        private static bool AddEntityCore(
            Scene scene,
            EntityObject entity,
            EntityObject sourceEntity,
            LoadContext context)
        {
            return entity.Type switch
            {
                EntityType.Arc => AddEntity(scene, (Arc)entity),
                EntityType.Circle => AddEntity(scene, (Circle)entity),
                EntityType.Dimension => AddEntity(scene, (Dimension)entity, context),
                EntityType.Ellipse => AddEntity(scene, (Ellipse)entity),
                EntityType.Face3D => AddEntity(scene, (Face3D)entity),
                EntityType.Hatch => AddEntity(scene, (Hatch)entity, context),
                EntityType.Image => AddEntity(scene, (DxfImage)entity, context),
                EntityType.Insert => AddEntity(scene, (Insert)entity, sourceEntity, context),
                EntityType.Leader => AddEntity(scene, (Leader)entity, context),
                EntityType.Line => AddEntity(scene, (Line)entity),
                EntityType.Mesh => AddEntity(scene, (netDxf.Entities.Mesh)entity),
                EntityType.MLine => AddEntity(scene, (MLine)entity, sourceEntity, context),
                EntityType.MText => AddEntity(scene, (MText)entity, context),
                EntityType.Point => AddEntity(scene, (DxfPoint)entity),
                EntityType.PolyfaceMesh => AddEntity(scene, (PolyfaceMesh)entity),
                EntityType.PolygonMesh => AddEntity(scene, (PolygonMesh)entity),
                EntityType.Polyline2D => AddEntity(scene, (Polyline2D)entity),
                EntityType.Polyline3D => AddEntity(scene, (Polyline3D)entity),
                EntityType.Ray => AddEntity(scene, (Ray)entity, sourceEntity, context),
                EntityType.Shape => AddEntity(scene, (Shape)entity, context),
                EntityType.Solid => AddEntity(scene, (Solid)entity),
                EntityType.Spline => AddEntity(scene, (Spline)entity),
                EntityType.Text => AddEntity(scene, (Text)entity),
                EntityType.Tolerance => AddEntity(scene, (Tolerance)entity),
                EntityType.Trace => AddEntity(scene, (DxfTrace)entity),
                EntityType.Underlay => AddEntity(scene, (Underlay)entity, context),
                EntityType.Viewport => false,
                EntityType.Wipeout => AddEntity(scene, (Wipeout)entity, context),
                EntityType.XLine => AddEntity(scene, (XLine)entity, sourceEntity, context),
                _ => false
            };
        }

        private static Layer GetLayer(Scene scene, string? name)
        {
            var layerName = string.IsNullOrWhiteSpace(name) ? "0" : name;
            var layer = scene.GetLayer(layerName);
            if (layer != null)
                return layer;

            layer = new Layer(layerName);
            scene.Layers.Add(layer);
            return layer;
        }

        private static Mesh BeginMesh(
            Scene scene,
            Layer layer,
            EntityObject entity,
            PrimitiveType primitiveType,
            uint? color = null)
        {
            var mesh = new Mesh(layer)
            {
                vertexOffset = scene.Vertices.Count,
                primitiveType = primitiveType,
                firstInstance = (uint)scene.InstanceAttributes.Count,
                LineType = MapLineType(entity.Linetype)
            };
            layer.Meshes.Add(mesh);

            scene.InstanceAttributes.Add(new InstanceAttribute
            {
                Color = color ?? GetColor(entity.Color, entity.Layer, entity.Transparency),
                LineWidth = GetLineWidth(entity.Lineweight),
                primitiveType = (int)primitiveType
            });
            return mesh;
        }

        private static bool AddLineStrip(
            Scene scene,
            Layer layer,
            IReadOnlyList<GpuVector3> points,
            EntityObject entity,
            bool close = false,
            uint? color = null)
        {
            if (points.Count < 2)
                return false;

            var segments = ResolveLinetype(entity)?.Segments;
            if (segments != null && segments.Count > 0 && segments.Any(segment => Math.Abs(segment.Length) > Epsilon))
            {
                var pattern = segments
                    .Where(segment => segment is LinetypeSimpleSegment)
                    .Select(segment => segment.Length * Math.Max(Math.Abs(entity.LinetypeScale), 1e-6))
                    .ToArray();
                if (pattern.Length > 0 && pattern.Any(length => length < 0))
                    return AddDashedLineStrip(scene, layer, points, entity, pattern, close, color);
            }

            var mesh = BeginMesh(scene, layer, entity, PrimitiveType.LineStrip, color);
            foreach (var point in points)
                scene.Vertices.Add(new Vertex(point));
            if (close)
                scene.Vertices.Add(new Vertex(points[0]));
            mesh.vertexCount = (uint)(points.Count + (close ? 1 : 0));
            return true;
        }

        private static bool AddLineSegments(
            Scene scene,
            Layer layer,
            IReadOnlyList<GpuVector3> points,
            EntityObject entity)
        {
            if (points.Count < 2)
                return false;
            var mesh = BeginMesh(scene, layer, entity, PrimitiveType.Lines);
            foreach (var point in points)
                scene.Vertices.Add(new Vertex(point));
            mesh.vertexCount = (uint)points.Count;
            return true;
        }

        private static bool AddDashedLineStrip(
            Scene scene,
            Layer layer,
            IReadOnlyList<GpuVector3> points,
            EntityObject entity,
            double[] pattern,
            bool close,
            uint? color)
        {
            var path = points.ToList();
            if (close && path.Count > 2)
                path.Add(path[0]);
            var totalLength = 0.0;
            for (var i = 1; i < path.Count; i++)
                totalLength += (path[i] - path[i - 1]).Length;
            if (totalLength <= Epsilon)
                return false;

            var positiveUnits = pattern.Where(length => length > Epsilon).ToArray();
            var dotLength = positiveUnits.Length == 0 ? totalLength / 256.0 : positiveUnits.Average() * 0.05;
            var patternIndex = 0;
            var remaining = Math.Max(Math.Abs(pattern[patternIndex]), Epsilon);
            var drawnSegments = new List<(GpuVector3 Start, GpuVector3 End)>();
            for (var i = 1; i < path.Count; i++)
            {
                var start = path[i - 1];
                var end = path[i];
                var segmentLength = (end - start).Length;
                if (segmentLength <= Epsilon)
                    continue;
                var direction = (end - start) / segmentLength;
                var distance = 0.0;
                while (distance < segmentLength - Epsilon)
                {
                    var isDash = pattern[patternIndex] >= 0;
                    var step = pattern[patternIndex] == 0 ? Math.Min(dotLength, segmentLength - distance) : Math.Min(remaining, segmentLength - distance);
                    if (isDash)
                    {
                        var dashEnd = Math.Min(distance + Math.Max(step, dotLength), segmentLength);
                        drawnSegments.Add((start + direction * (float)distance, start + direction * (float)dashEnd));
                    }
                    distance += Math.Max(step, dotLength);
                    remaining -= Math.Max(step, dotLength);
                    if (remaining <= Epsilon)
                    {
                        patternIndex = (patternIndex + 1) % pattern.Length;
                        remaining = Math.Abs(pattern[patternIndex]);
                        if (remaining <= Epsilon)
                            remaining = dotLength;
                    }
                }
            }

            if (drawnSegments.Count == 0)
                return true;
            var mesh = BeginMesh(scene, layer, entity, PrimitiveType.Lines, color);
            foreach (var (start, end) in drawnSegments)
            {
                scene.Vertices.Add(new Vertex(start));
                scene.Vertices.Add(new Vertex(end));
            }
            mesh.vertexCount = (uint)(drawnSegments.Count * 2);
            mesh.LineType = LineType.Continuous;
            return true;
        }

        private static bool AddTriangles(
            Scene scene,
            Layer layer,
            IReadOnlyList<GpuVector3> points,
            EntityObject entity,
            uint? color = null)
        {
            if (points.Count < 3)
                return false;

            var validPointCount = points.Count - points.Count % 3;
            if (validPointCount < 3)
                return false;

            var mesh = BeginMesh(scene, layer, entity, PrimitiveType.Triangles, color);
            for (var i = 0; i < validPointCount; i += 3)
            {
                var a = points[i];
                var b = points[i + 1];
                var c = points[i + 2];
                var normal = GpuVector3.Cross(b - a, c - a);
                if (normal.LengthSquared < 1e-12f)
                    continue;
                normal.Normalize();
                scene.Vertices.Add(new Vertex(a, normal));
                scene.Vertices.Add(new Vertex(b, normal));
                scene.Vertices.Add(new Vertex(c, normal));
            }

            mesh.vertexCount = (uint)(scene.Vertices.Count - mesh.vertexOffset);
            if (mesh.vertexCount == 0)
            {
                layer.Meshes.Remove(mesh);
                scene.InstanceAttributes.RemoveAt(scene.InstanceAttributes.Count - 1);
                return false;
            }
            return true;
        }

        private static bool AddEntity(Scene scene, DxfPoint point)
        {
            var layer = GetLayer(scene, point.Layer?.Name);
            var mesh = BeginMesh(scene, layer, point, PrimitiveType.Points);
            scene.Vertices.Add(new Vertex(Map(point.Position)));
            mesh.vertexCount = 1;
            return true;
        }

        private static bool AddEntity(Scene scene, Line line)
        {
            var layer = GetLayer(scene, line.Layer?.Name);
            return AddLineStrip(scene, layer, [Map(line.StartPoint), Map(line.EndPoint)], line);
        }

        private static bool AddEntity(Scene scene, Arc arc)
        {
            return AddPolylineGeometry(scene, arc.ToPolyline2D(Precision), arc);
        }

        private static bool AddEntity(Scene scene, Circle circle)
        {
            return AddPolylineGeometry(scene, circle.ToPolyline2D(Precision), circle);
        }

        private static bool AddEntity(Scene scene, Ellipse ellipse)
        {
            return AddPolylineGeometry(scene, ellipse.ToPolyline2D(Precision), ellipse);
        }

        private static bool AddPolylineGeometry(Scene scene, Polyline2D polyline, EntityObject styleSource)
        {
            var vertices = polyline.PolygonalVertexes(Precision);
            var points = vertices.Select(vertex => Map(vertex, polyline.Normal, polyline.Elevation)).ToList();
            var layer = GetLayer(scene, styleSource.Layer?.Name ?? polyline.Layer?.Name);
            return AddLineStrip(scene, layer, points, styleSource, polyline.IsClosed);
        }

        private static bool AddEntity(Scene scene, Polyline2D polyline)
        {
            return AddPolylineGeometry(scene, polyline, polyline);
        }

        private static bool AddEntity(Scene scene, Polyline3D polyline)
        {
            var vertices = polyline.PolygonalVertexes(Precision);
            var points = vertices.Select(Map).ToList();
            var layer = GetLayer(scene, polyline.Layer?.Name);
            return AddLineStrip(scene, layer, points, polyline, polyline.IsClosed);
        }

        private static bool AddEntity(Scene scene, Face3D face)
        {
            var points = new List<GpuVector3>
            {
                Map(face.FirstVertex), Map(face.SecondVertex), Map(face.ThirdVertex)
            };
            if (!SamePoint(face.ThirdVertex, face.FourthVertex) && !SamePoint(face.FirstVertex, face.FourthVertex))
                points.AddRange([Map(face.FirstVertex), Map(face.ThirdVertex), Map(face.FourthVertex)]);
            return AddTriangles(scene, GetLayer(scene, face.Layer?.Name), points, face);
        }

        private static bool AddEntity(Scene scene, Solid solid)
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

        private static bool AddEntity(Scene scene, netDxf.Entities.Mesh dxfMesh)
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

        private static bool AddEntity(Scene scene, PolyfaceMesh polyFaceMesh)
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
            Scene scene,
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
            Scene scene,
            MLine mline,
            EntityObject sourceEntity,
            LoadContext context)
        {
            var loaded = false;
            foreach (var entity in mline.Explode())
                loaded |= AddEntity(scene, entity, sourceEntity, context);
            return loaded;
        }

        private static bool AddEntity(Scene scene, PolygonMesh polygonMesh)
        {
            // netDxf already handles U/V wrapping and converts each grid cell to a Mesh.
            return AddEntity(scene, polygonMesh.ToMesh());
        }

        private static bool AddEntity(Scene scene, Spline spline)
        {
            var points = spline.PolygonalVertexes(Precision).Select(Map).ToList();
            return AddLineStrip(scene, GetLayer(scene, spline.Layer?.Name), points, spline);
        }

        private static bool AddEntity(Scene scene, Text text)
        {
            var layer = GetLayer(scene, text.Layer?.Name);
            var fontName = GetFontName(text.Style);
            var height = (float)text.Height;
            var widthFactor = text.WidthFactor;
            var glyphBounds = FontLoader.MeasureBounds(text.Value, fontName, height);
            var width = glyphBounds.Width * widthFactor;
            if ((text.Alignment == TextAlignment.Fit || text.Alignment == TextAlignment.Aligned) && text.Width > 0 && width > Epsilon)
            {
                var scale = text.Width / width;
                if (text.Alignment == TextAlignment.Aligned)
                    height *= (float)scale;
                else
                    widthFactor *= scale;
                width = text.Width;
                glyphBounds = FontLoader.MeasureBounds(text.Value, fontName, height);
            }

            var horizontalOffset = text.Alignment switch
            {
                TextAlignment.TopCenter or TextAlignment.MiddleCenter or TextAlignment.BottomCenter or TextAlignment.BaselineCenter or TextAlignment.Middle => -(glyphBounds.Left * widthFactor + width / 2.0),
                TextAlignment.TopRight or TextAlignment.MiddleRight or TextAlignment.BottomRight or TextAlignment.BaselineRight => -(glyphBounds.Left * widthFactor + width),
                TextAlignment.TopLeft or TextAlignment.MiddleLeft or TextAlignment.BottomLeft => -glyphBounds.Left * widthFactor,
                _ => 0.0
            };
            var glyphHeight = glyphBounds.Height;
            var verticalOffset = text.Alignment switch
            {
                TextAlignment.TopLeft or TextAlignment.TopCenter or TextAlignment.TopRight => -glyphHeight,
                TextAlignment.MiddleLeft or TextAlignment.MiddleCenter or TextAlignment.MiddleRight or TextAlignment.Middle => -glyphHeight / 2.0,
                _ => 0.0
            };

            // TEXT's insertion point is its selected justification anchor; glyph tessellation uses a left baseline origin.
            var angle = Common.Deg2Rad(text.Rotation);
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);
            var position = new netDxf.Vector3(
                text.Position.X + horizontalOffset * cos - verticalOffset * sin,
                text.Position.Y + horizontalOffset * sin + verticalOffset * cos,
                text.Position.Z);
            return AddTextPath(scene, layer, text.Value, position, height, text.Rotation, widthFactor, GetColor(text.Color, text.Layer, text.Transparency), text.Style);
        }

        private static bool AddEntity(Scene scene, MText mtext, LoadContext context)
        {
            var layer = GetLayer(scene, mtext.Layer?.Name);
            var plainText = mtext.PlainText();
            if (string.IsNullOrEmpty(plainText))
                return false;

            var inlineFormatting = mtext.Value.Replace("\\P", string.Empty, StringComparison.OrdinalIgnoreCase);
            if (inlineFormatting.Contains('\\') || inlineFormatting.Contains('{') || inlineFormatting.Contains('}'))
                AddIssue(context, mtext, mtext, DxfLoadIssueKind.StyleDegraded, "MTEXT inline formatting was reduced to plain text.");

            var lineSpacing = mtext.Height * (mtext.LineSpacingFactor > 0 ? mtext.LineSpacingFactor : 1.0);
            var fontName = GetFontName(mtext.Style);
            var lines = WrapMText(plainText, fontName, (float)mtext.Height, (float)mtext.RectangleWidth);
            if (mtext.DrawingDirection == MTextDrawingDirection.TopToBottom ||
                mtext.DrawingDirection == MTextDrawingDirection.ByStyle && mtext.Style?.IsVertical == true)
                AddIssue(context, mtext, mtext, DxfLoadIssueKind.StyleDegraded, "Vertical MTEXT drawing direction is rendered left to right.");

            var widthFactor = mtext.Style?.WidthFactor ?? 1.0;
            var lineBounds = lines.Select(line => FontLoader.MeasureBounds(line, fontName, (float)mtext.Height)).ToArray();
            var glyphHeight = lineBounds.Max(bounds => bounds.Height);
            var minLeft = lineBounds.Min(bounds => bounds.Left * (float)widthFactor);
            var maxRight = lineBounds.Max(bounds => bounds.Right * (float)widthFactor);
            var lineCount = lines.Count;
            var anchor = mtext.AttachmentPoint.ToString();
            var horizontalOffset = anchor.EndsWith("Center", StringComparison.Ordinal) ? -(minLeft + maxRight) / 2.0
                : anchor.EndsWith("Right", StringComparison.Ordinal) ? -maxRight
                : -minLeft;
            var verticalOffset = anchor.StartsWith("Top", StringComparison.Ordinal) ? -glyphHeight
                : anchor.StartsWith("Middle", StringComparison.Ordinal) ? ((lineCount - 1) * lineSpacing - glyphHeight) / 2.0
                : (lineCount - 1) * lineSpacing;
            var angle = Common.Deg2Rad(mtext.Rotation);
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);
            var loaded = false;
            for (var i = 0; i < lines.Count; i++)
            {
                var localX = horizontalOffset;
                var localY = verticalOffset - i * lineSpacing;
                var position = new netDxf.Vector3(
                    mtext.Position.X + localX * cos - localY * sin,
                    mtext.Position.Y + localX * sin + localY * cos,
                    mtext.Position.Z);
                loaded |= AddTextPath(scene, layer, lines[i], position, mtext.Height, mtext.Rotation, widthFactor, GetColor(mtext.Color, mtext.Layer, mtext.Transparency), mtext.Style);
            }
            return loaded;
        }

        private static List<string> WrapMText(string value, string fontName, float height, float rectangleWidth)
        {
            var wrapped = new List<string>();
            foreach (var paragraph in value.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
            {
                if (rectangleWidth <= 0 || string.IsNullOrEmpty(paragraph))
                {
                    wrapped.Add(paragraph);
                    continue;
                }

                var current = string.Empty;
                foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    var candidate = string.IsNullOrEmpty(current) ? word : $"{current} {word}";
                    if (current.Length > 0 && FontLoader.MeasureWidth(candidate, fontName, height) > rectangleWidth)
                    {
                        wrapped.Add(current);
                        current = word;
                    }
                    else
                    {
                        current = candidate;
                    }
                }
                wrapped.Add(current);
            }
            return wrapped;
        }

        private static bool AddTextPath(
            Scene scene,
            Layer layer,
            string value,
            netDxf.Vector3 position,
            double height,
            double rotation,
            double widthFactor,
            uint color,
            TextStyle? style)
        {
            if (string.IsNullOrWhiteSpace(value) || height <= 0)
                return false;

            var path = FontLoader.GetFontPath(value, GetFontName(style), (float)height);
            if (path.Length < 6)
                return false;

            var angle = Common.Deg2Rad(rotation);
            var cos = (float)Math.Cos(angle);
            var sin = (float)Math.Sin(angle);
            var points = new List<GpuVector3>(path.Length / 2);
            for (var i = 0; i < path.Length; i += 2)
            {
                var x = path[i] * (float)widthFactor;
                var y = path[i + 1];
                points.Add(Map(new netDxf.Vector3(
                    position.X + x * cos - y * sin,
                    position.Y + x * sin + y * cos,
                    position.Z)));
            }
            return AddTriangles(scene, layer, points, new Line(), color);
        }

        private static string GetFontName(TextStyle? style)
        {
            var font = style?.FontFile;
            if (string.Equals(font, "simplex.shx", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(font, "txt.shx", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(font, "romans.shx", StringComparison.OrdinalIgnoreCase))
                return "Arial";
            return string.IsNullOrWhiteSpace(style?.FontFamilyName) ? "Arial" : style.FontFamilyName;
        }

        private static bool AddEntity(Scene scene, Hatch hatch, LoadContext context)
        {
            var contours = new List<List<PointF>>();
            foreach (var boundary in hatch.BoundaryPaths)
            {
                // Loaded DXF paths may contain only edges; Update rebuilds those edges from Entities and clears them.
                var points = new List<netDxf.Vector2>();
                foreach (var edge in boundary.Edges)
                    AppendBoundaryEdge(points, edge);
                if (points.Count == 0)
                {
                    foreach (var entity in boundary.Entities)
                        AppendBoundaryEntity(points, entity);
                }
                RemoveAdjacentDuplicates(points);
                if (points.Count >= 3)
                    contours.Add(points.Select(p => new PointF((float)p.X, (float)p.Y)).ToList());
            }

            if (contours.Count == 0)
                return false;

            var layer = GetLayer(scene, hatch.Layer?.Name);
            var fill = hatch.Pattern?.Fill ?? HatchFillType.PatternFill;
            if (fill == HatchFillType.SolidFill)
            {
                LibTessDotNet.WindingRule windingRule;
                if (hatch.Pattern?.Style == HatchStyle.Outer)
                    windingRule = LibTessDotNet.WindingRule.Positive;
                else if (hatch.Pattern?.Style == HatchStyle.Ignore)
                    windingRule = LibTessDotNet.WindingRule.AbsGeqTwo;
                else
                    windingRule = LibTessDotNet.WindingRule.EvenOdd;
                Common.Triangulate(contours, windingRule, out var tessellated);
                var triangles = tessellated.Chunk(2)
                    .Select(pair => Map(new netDxf.Vector2(pair[0], pair[1]), hatch.Normal, hatch.Elevation))
                    .ToList();
                AddTriangles(scene, layer, triangles, hatch);
            }

            var lineCount = fill == HatchFillType.PatternFill ? AddHatchPatternLines(scene, layer, hatch, contours) : 0;
            if (fill == HatchFillType.PatternFill)
            {
                if (lineCount == 0)
                {
                    foreach (var contour in contours)
                    {
                        var points = contour.Select(p => Map(new netDxf.Vector2(p.X, p.Y), hatch.Normal, hatch.Elevation)).ToList();
                        AddLineStrip(scene, layer, points, hatch, true);
                    }
                }
                AddIssue(context, hatch, hatch, DxfLoadIssueKind.StyleDegraded,
                    lineCount == 0
                        ? "HATCH pattern definition is unavailable; only its boundary was rendered."
                        : "HATCH pattern is approximated by clipped pattern lines; dash segments are not preserved.");
            }
            return true;
        }

        private static int AddHatchPatternLines(Scene scene, Layer layer, Hatch hatch, List<List<PointF>> contours)
        {
            if (hatch.Pattern == null || hatch.Pattern.LineDefinitions.Count == 0)
                return 0;

            var minX = contours.SelectMany(c => c).Min(p => p.X);
            var maxX = contours.SelectMany(c => c).Max(p => p.X);
            var minY = contours.SelectMany(c => c).Min(p => p.Y);
            var maxY = contours.SelectMany(c => c).Max(p => p.Y);
            var diagonal = Math.Sqrt((maxX - minX) * (maxX - minX) + (maxY - minY) * (maxY - minY));
            var count = 0;
            foreach (var definition in hatch.Pattern.LineDefinitions)
            {
                if (count >= 1024)
                    break;
                var angle = Common.Deg2Rad(definition.Angle + hatch.Pattern.Angle);
                var direction = new PointF((float)Math.Cos(angle), (float)Math.Sin(angle));
                var normal = new PointF(-direction.Y, direction.X);
                var spacing = (float)(Math.Sqrt(definition.Delta.X * definition.Delta.X + definition.Delta.Y * definition.Delta.Y) * Math.Abs(hatch.Pattern.Scale));
                if (spacing < 1e-4f)
                    spacing = (float)Math.Max(diagonal / 16.0, 1.0);
                var anchor = new PointF(
                    (float)(hatch.Pattern.Origin.X + definition.Origin.X),
                    (float)(hatch.Pattern.Origin.Y + definition.Origin.Y));
                var minOffset = float.PositiveInfinity;
                var maxOffset = float.NegativeInfinity;
                foreach (var corner in new[] { new PointF(minX, minY), new PointF(minX, maxY), new PointF(maxX, minY), new PointF(maxX, maxY) })
                {
                    var projection = (corner.X - anchor.X) * normal.X + (corner.Y - anchor.Y) * normal.Y;
                    minOffset = Math.Min(minOffset, projection);
                    maxOffset = Math.Max(maxOffset, projection);
                }
                var firstOffset = Math.Floor(minOffset / spacing) * spacing;
                for (var offset = firstOffset; offset <= maxOffset && count < 1024; offset += spacing)
                {
                    var c = new PointF((float)(anchor.X + normal.X * offset), (float)(anchor.Y + normal.Y * offset));
                    foreach (var (start, end) in ClipLineToContours(c, direction, contours))
                    {
                        AddLineStrip(
                            scene,
                            layer,
                            [Map(new netDxf.Vector2(start.X, start.Y), hatch.Normal, hatch.Elevation), Map(new netDxf.Vector2(end.X, end.Y), hatch.Normal, hatch.Elevation)],
                            hatch);
                        count++;
                        if (count >= 1024)
                            break;
                    }
                }
            }
            return count;
        }

        private static IEnumerable<(PointF Start, PointF End)> ClipLineToContours(
            PointF origin,
            PointF direction,
            IReadOnlyList<List<PointF>> contours)
        {
            var intersections = new List<double>();
            foreach (var contour in contours)
            {
                for (var i = 0; i < contour.Count; i++)
                {
                    var a = contour[i];
                    var b = contour[(i + 1) % contour.Count];
                    var edgeX = b.X - a.X;
                    var edgeY = b.Y - a.Y;
                    var denominator = direction.X * edgeY - direction.Y * edgeX;
                    if (Math.Abs(denominator) < Epsilon)
                        continue;
                    var ax = a.X - origin.X;
                    var ay = a.Y - origin.Y;
                    var t = (ax * edgeY - ay * edgeX) / denominator;
                    var u = (ax * direction.Y - ay * direction.X) / denominator;
                    if (u >= -Epsilon && u <= 1 + Epsilon)
                        intersections.Add(t);
                }
            }

            intersections.Sort();
            var unique = new List<double>();
            foreach (var value in intersections)
            {
                if (unique.Count == 0 || Math.Abs(unique[^1] - value) > Epsilon)
                    unique.Add(value);
            }
            for (var i = 1; i < unique.Count; i++)
            {
                var startT = unique[i - 1];
                var endT = unique[i];
                if (endT - startT <= Epsilon)
                    continue;
                var middleT = (startT + endT) * 0.5;
                var middle = new PointF(
                    (float)(origin.X + middleT * direction.X),
                    (float)(origin.Y + middleT * direction.Y));
                if (!IsInsideContours(middle, contours))
                    continue;
                yield return (
                    new PointF((float)(origin.X + startT * direction.X), (float)(origin.Y + startT * direction.Y)),
                    new PointF((float)(origin.X + endT * direction.X), (float)(origin.Y + endT * direction.Y)));
            }
        }

        private static bool IsInsideContours(PointF point, IReadOnlyList<List<PointF>> contours)
        {
            var inside = false;
            foreach (var contour in contours)
            {
                var contourInside = false;
                for (int i = 0, j = contour.Count - 1; i < contour.Count; j = i++)
                {
                    var a = contour[i];
                    var b = contour[j];
                    if ((a.Y > point.Y) != (b.Y > point.Y) &&
                        point.X < (b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X)
                        contourInside = !contourInside;
                }
                if (contourInside)
                    inside = !inside;
            }
            return inside;
        }

        private static bool ClipLineToBounds(
            PointF center,
            PointF direction,
            float minX,
            float minY,
            float maxX,
            float maxY,
            out PointF start,
            out PointF end)
        {
            var low = double.NegativeInfinity;
            var high = double.PositiveInfinity;
            if (!ClipParameter(center.X, direction.X, minX, maxX, ref low, ref high) ||
                !ClipParameter(center.Y, direction.Y, minY, maxY, ref low, ref high) ||
                high - low < Epsilon)
            {
                start = end = default;
                return false;
            }
            start = new PointF((float)(center.X + low * direction.X), (float)(center.Y + low * direction.Y));
            end = new PointF((float)(center.X + high * direction.X), (float)(center.Y + high * direction.Y));
            return true;
        }

        private static bool ClipParameter(float center, float direction, float min, float max, ref double low, ref double high)
        {
            if (Math.Abs(direction) < Epsilon)
                return center >= min && center <= max;
            var a = (min - center) / direction;
            var b = (max - center) / direction;
            if (a > b)
                (a, b) = (b, a);
            low = Math.Max(low, a);
            high = Math.Min(high, b);
            return low <= high;
        }

        private static void AppendBoundaryEdge(List<netDxf.Vector2> points, HatchBoundaryPath.Edge edge)
        {
            switch (edge)
            {
                case HatchBoundaryPath.Line line:
                    AppendPoint(points, line.Start);
                    AppendPoint(points, line.End);
                    break;
                case HatchBoundaryPath.Arc arc:
                    AppendArc(points, arc.Center, arc.Radius, arc.StartAngle, arc.EndAngle, arc.IsCounterclockwise);
                    break;
                case HatchBoundaryPath.Ellipse ellipse:
                    AppendEllipse(points, ellipse.Center, ellipse.EndMajorAxis, ellipse.MinorRatio, ellipse.StartAngle, ellipse.EndAngle, ellipse.IsCounterclockwise);
                    break;
                case HatchBoundaryPath.Polyline polyline:
                    foreach (var child in polyline.Explode())
                        AppendBoundaryEdge(points, child);
                    break;
                case HatchBoundaryPath.Spline spline:
                    if (spline.ConvertTo() is Spline splineEntity)
                        foreach (var point in splineEntity.PolygonalVertexes(Precision))
                            AppendPoint(points, new netDxf.Vector2(point.X, point.Y));
                    break;
            }
        }

        private static void AppendBoundaryEntity(List<netDxf.Vector2> points, EntityObject entity)
        {
            switch (entity)
            {
                case Line line:
                    AppendPoint(points, new netDxf.Vector2(line.StartPoint.X, line.StartPoint.Y));
                    AppendPoint(points, new netDxf.Vector2(line.EndPoint.X, line.EndPoint.Y));
                    break;
                case Circle circle:
                    AppendArc(points, new netDxf.Vector2(circle.Center.X, circle.Center.Y), circle.Radius, 0, 360, true);
                    break;
                case Arc arc:
                    AppendArc(points, new netDxf.Vector2(arc.Center.X, arc.Center.Y), arc.Radius, arc.StartAngle, arc.EndAngle, true);
                    break;
                case Ellipse ellipse:
                    foreach (var point in ellipse.ToPolyline2D(Precision).PolygonalVertexes(Precision))
                        AppendPoint(points, point);
                    break;
                case Polyline2D polyline:
                    foreach (var point in polyline.PolygonalVertexes(Precision))
                        AppendPoint(points, point);
                    break;
                case Spline spline:
                    foreach (var point in spline.PolygonalVertexes(Precision))
                        AppendPoint(points, new netDxf.Vector2(point.X, point.Y));
                    break;
            }
        }

        private static void AppendArc(
            List<netDxf.Vector2> points,
            netDxf.Vector2 center,
            double radius,
            double startAngle,
            double endAngle,
            bool counterClockwise)
        {
            var start = Common.Deg2Rad(startAngle);
            var end = Common.Deg2Rad(endAngle);
            var delta = end - start;
            if (counterClockwise)
            {
                while (delta < 0) delta += Math.PI * 2;
            }
            else
            {
                while (delta > 0) delta -= Math.PI * 2;
            }
            var count = Math.Max(2, (int)Math.Ceiling(Math.Abs(delta) / (Math.PI * 2) * Precision));
            for (var i = 0; i <= count; i++)
            {
                var angle = start + delta * i / count;
                AppendPoint(points, new netDxf.Vector2(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle)));
            }
        }

        private static void AppendEllipse(
            List<netDxf.Vector2> points,
            netDxf.Vector2 center,
            netDxf.Vector2 majorAxis,
            double minorRatio,
            double startAngle,
            double endAngle,
            bool counterClockwise)
        {
            var start = Common.Deg2Rad(startAngle);
            var end = Common.Deg2Rad(endAngle);
            var delta = end - start;
            if (counterClockwise)
            {
                while (delta < 0) delta += Math.PI * 2;
            }
            else
            {
                while (delta > 0) delta -= Math.PI * 2;
            }
            var minorAxis = new netDxf.Vector2(-majorAxis.Y * minorRatio, majorAxis.X * minorRatio);
            var count = Math.Max(4, (int)Math.Ceiling(Math.Abs(delta) / (Math.PI * 2) * Precision));
            for (var i = 0; i <= count; i++)
            {
                var angle = start + delta * i / count;
                AppendPoint(points, new netDxf.Vector2(
                    center.X + majorAxis.X * Math.Cos(angle) + minorAxis.X * Math.Sin(angle),
                    center.Y + majorAxis.Y * Math.Cos(angle) + minorAxis.Y * Math.Sin(angle)));
            }
        }

        private static void AppendPoint(List<netDxf.Vector2> points, netDxf.Vector2 point)
        {
            if (points.Count == 0 || Math.Abs(points[^1].X - point.X) > Epsilon || Math.Abs(points[^1].Y - point.Y) > Epsilon)
                points.Add(point);
        }

        private static void RemoveAdjacentDuplicates(List<netDxf.Vector2> points)
        {
            for (var i = points.Count - 1; i > 0; i--)
            {
                if (Math.Abs(points[i - 1].X - points[i].X) <= Epsilon && Math.Abs(points[i - 1].Y - points[i].Y) <= Epsilon)
                    points.RemoveAt(i);
            }
            if (points.Count > 1 && Math.Abs(points[0].X - points[^1].X) <= Epsilon && Math.Abs(points[0].Y - points[^1].Y) <= Epsilon)
                points.RemoveAt(points.Count - 1);
        }

        private static bool AddEntity(Scene scene, Leader leader, LoadContext context)
        {
            var layer = GetLayer(scene, leader.Layer?.Name);
            var points = leader.Vertexes.Select(point => Map(new netDxf.Vector2(point.X, point.Y), leader.Normal, leader.Elevation)).ToList();
            var loaded = AddLineStrip(scene, layer, points, leader, false, GetColor(leader.LineColor, leader.Layer, leader.Transparency));
            if (loaded && leader.ShowArrowhead && points.Count >= 2)
            {
                var tip = points[0];
                var basePoint = points[1];
                var direction = tip - basePoint;
                if (direction.LengthSquared > 1e-12f)
                {
                    direction.Normalize();
                    var side = GpuVector3.Cross(direction, GpuVector3.UnitZ);
                    if (side.LengthSquared < 1e-12f)
                        side = GpuVector3.UnitY;
                    side.Normalize();
                    var size = Math.Max(1f, (float)(leader.Style?.ArrowSize ?? 1.0));
                    AddTriangles(scene, layer, [tip, tip - direction * size + side * size * 0.4f, tip - direction * size - side * size * 0.4f], leader, GetColor(leader.LineColor, leader.Layer, leader.Transparency));
                }
            }
            if (leader.Annotation != null)
                loaded |= AddEntity(scene, leader.Annotation, leader, context);
            return loaded;
        }

        private static bool AddEntity(Scene scene, Tolerance tolerance)
        {
            var value = tolerance.ToStringRepresentation();
            return AddTextPath(
                scene,
                GetLayer(scene, tolerance.Layer?.Name),
                value,
                tolerance.Position,
                tolerance.TextHeight,
                tolerance.Rotation,
                1.0,
                GetColor(tolerance.Color, tolerance.Layer, tolerance.Transparency),
                tolerance.Style?.TextStyle ?? TextStyle.Default);
        }

        private static bool AddEntity(Scene scene, Dimension dimension, LoadContext context)
        {
            dimension.Update();
            if (dimension.Block != null && dimension.Block.Entities.Count > 0)
            {
                var loaded = false;
                foreach (var child in dimension.Block.Entities)
                    loaded |= AddEntity(scene, child, dimension, context);
                return loaded;
            }

            var text = string.IsNullOrWhiteSpace(dimension.UserText)
                ? dimension.Measurement.ToString("G", System.Globalization.CultureInfo.InvariantCulture)
                : dimension.UserText;
            AddIssue(context, dimension, dimension, DxfLoadIssueKind.StyleDegraded, "Dimension block was unavailable; only dimension text was rendered.");
            return AddTextPath(
                scene,
                GetLayer(scene, dimension.Layer?.Name),
                text,
                new netDxf.Vector3(dimension.TextReferencePoint.X, dimension.TextReferencePoint.Y, dimension.Elevation),
                dimension.Style?.TextHeight > 0 ? dimension.Style.TextHeight : 1,
                dimension.TextRotation,
                1.0,
                GetColor(dimension.Color, dimension.Layer, dimension.Transparency),
                dimension.Style?.TextStyle ?? TextStyle.Default);
        }

        private static bool AddEntity(Scene scene, DxfTrace trace)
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

        private static bool AddEntity(Scene scene, Wipeout wipeout, LoadContext context)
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

        private static bool AddEntity(Scene scene, Shape shape, LoadContext context)
        {
            var layer = GetLayer(scene, shape.Layer?.Name);
            var size = (float)Math.Max(shape.Size, 1.0);
            var center = Map(shape.Position);
            var right = new GpuVector3((float)Math.Cos(Common.Deg2Rad(shape.Rotation)), (float)Math.Sin(Common.Deg2Rad(shape.Rotation)), 0) * size;
            var up = new GpuVector3(-right.Y, right.X, 0) * size;
            var points = new[] { center - right - up, center + right - up, center + right + up, center - right + up };
            var loaded = AddLineStrip(scene, layer, points, shape, true);
            var shapeFile = shape.Style?.File;
            if (string.IsNullOrWhiteSpace(shapeFile) || !File.Exists(ResolvePath(context.BaseDirectory, shapeFile)))
                AddIssue(context, shape, shape, DxfLoadIssueKind.MissingExternalResource, $"SHX shape file '{shapeFile}' is unavailable; a placeholder outline was used.");
            else
                AddIssue(context, shape, shape, DxfLoadIssueKind.StyleDegraded, "SHX shape geometry is represented by a placeholder outline.");
            return loaded;
        }

        private static bool AddEntity(Scene scene, Ray ray, EntityObject rootEntity, LoadContext context)
        {
            context.PendingInfiniteLines.Add(new PendingInfiniteLine(
                ray, rootEntity, context.CurrentSceneEntityId, context.CurrentEntityHandle,
                GetLayer(scene, ray.Layer?.Name), ray.Origin, ray.Direction, false));
            return true;
        }

        private static bool AddEntity(Scene scene, XLine xline, EntityObject rootEntity, LoadContext context)
        {
            context.PendingInfiniteLines.Add(new PendingInfiniteLine(
                xline, rootEntity, context.CurrentSceneEntityId, context.CurrentEntityHandle,
                GetLayer(scene, xline.Layer?.Name), xline.Origin, xline.Direction, true));
            return true;
        }

        private static int ResolvePendingInfiniteLines(Scene scene, LoadContext context)
        {
            if (context.PendingInfiniteLines.Count == 0)
                return 0;

            var hasDrawingBounds = scene.AABB.IsValid;
            var min = default(GpuVector3);
            var max = default(GpuVector3);
            if (hasDrawingBounds)
            {
                var size = scene.AABB.Size();
                var margin = Math.Max(1f, Math.Max(size.X, Math.Max(size.Y, size.Z)) * 0.05f);
                min = scene.AABB.Min - new GpuVector3(margin);
                max = scene.AABB.Max + new GpuVector3(margin);
            }
            var unresolvedRoots = new HashSet<EntityObject>(ReferenceEqualityComparer.Instance);
            var resolvedRoots = new HashSet<EntityObject>(ReferenceEqualityComparer.Instance);
            var rootsWithFiniteGeometry = new HashSet<EntityObject>(
                context.PendingInfiniteLines.Where(pending => pending.RootHasFiniteGeometry).Select(pending => pending.RootEntity),
                ReferenceEqualityComparer.Instance);

            foreach (var pending in context.PendingInfiniteLines)
            {
                if (!hasDrawingBounds)
                {
                    AddIssue(context, pending.Source, pending.Source, DxfLoadIssueKind.StyleDegraded, "Infinite entity was skipped because no finite drawing bounds were available for clipping.");
                    unresolvedRoots.Add(pending.RootEntity);
                    continue;
                }

                var direction = Map(pending.Direction);
                if (direction.LengthSquared < 1e-12f)
                {
                    AddIssue(context, pending.Source, pending.Source, DxfLoadIssueKind.ConversionFailed, "Infinite line has a zero direction vector.");
                    unresolvedRoots.Add(pending.RootEntity);
                    continue;
                }
                direction.Normalize();
                var origin = Map(pending.Origin);
                if (!ClipInfiniteLine(origin, direction, min, max, pending.BothDirections, out var start, out var end))
                {
                    AddIssue(context, pending.Source, pending.Source, DxfLoadIssueKind.StyleDegraded, "Infinite entity did not intersect the finite drawing bounds and was skipped.");
                    unresolvedRoots.Add(pending.RootEntity);
                    continue;
                }
                var firstMesh = pending.Layer.Meshes.Count;
                if (AddLineStrip(scene, pending.Layer, [start, end], pending.Source))
                {
                    for (var meshIndex = firstMesh; meshIndex < pending.Layer.Meshes.Count; meshIndex++)
                    {
                        pending.Layer.Meshes[meshIndex].SceneEntityId = pending.SceneEntityId;
                        pending.Layer.Meshes[meshIndex].EntityHandle = pending.EntityHandle;
                    }
                    resolvedRoots.Add(pending.RootEntity);
                }
            }
            context.PendingInfiniteLines.Clear();
            return unresolvedRoots.Count(root => !rootsWithFiniteGeometry.Contains(root) && !resolvedRoots.Contains(root));
        }

        private static bool ClipInfiniteLine(
            GpuVector3 origin,
            GpuVector3 direction,
            GpuVector3 min,
            GpuVector3 max,
            bool bothDirections,
            out GpuVector3 start,
            out GpuVector3 end)
        {
            var low = bothDirections ? double.NegativeInfinity : 0.0;
            var high = double.PositiveInfinity;
            if (!ClipAxis(origin.X, direction.X, min.X, max.X, ref low, ref high) ||
                !ClipAxis(origin.Y, direction.Y, min.Y, max.Y, ref low, ref high) ||
                !ClipAxis(origin.Z, direction.Z, min.Z, max.Z, ref low, ref high) ||
                !double.IsFinite(low) || !double.IsFinite(high) || high - low <= Epsilon)
            {
                start = end = default;
                return false;
            }
            start = origin + direction * (float)low;
            end = origin + direction * (float)high;
            return true;
        }

        private static bool ClipAxis(float origin, float direction, float min, float max, ref double low, ref double high)
        {
            if (Math.Abs(direction) < Epsilon)
                return origin >= min && origin <= max;
            var first = (min - origin) / direction;
            var second = (max - origin) / direction;
            if (first > second)
                (first, second) = (second, first);
            low = Math.Max(low, first);
            high = Math.Min(high, second);
            return low <= high;
        }

        private static bool AddEntity(Scene scene, DxfImage image, LoadContext context)
        {
            var resourcePath = image.Definition == null ? null : ResolvePath(context.BaseDirectory, image.Definition.File);
            SceneImageTexture? texture = null;
            if (!string.IsNullOrWhiteSpace(resourcePath) && File.Exists(resourcePath))
            {
                try
                {
                    texture = LoadImageTexture(resourcePath, image);
                }
                catch (Exception exception)
                {
                    AddIssue(context, image, image, DxfLoadIssueKind.MissingExternalResource, $"Image '{resourcePath}' could not be decoded: {exception.Message}");
                }
            }
            else
            {
                AddIssue(context, image, image, DxfLoadIssueKind.MissingExternalResource, $"Image resource '{image.Definition?.File}' was not found.");
            }

            var layer = GetLayer(scene, image.Layer?.Name);
            var width = image.Width > 0 ? image.Width : image.Definition?.Width ?? 1;
            var height = image.Height > 0 ? image.Height : image.Definition?.Height ?? 1;
            var definitionWidth = Math.Max(1, image.Definition?.Width ?? (int)width);
            var definitionHeight = Math.Max(1, image.Definition?.Height ?? (int)height);
            var textureIndex = -1;
            if (texture != null)
            {
                textureIndex = scene.ImageTextures.Count;
                scene.ImageTextures.Add(texture);
            }

            var uvTriangles = new List<(GpuVector3 Position, OpenTK.Mathematics.Vector2 Uv)>();
            var clipBoundary = image.Clipping ? image.ClippingBoundary?.Vertexes : null;
            if (clipBoundary != null && clipBoundary.Count >= 3)
            {
                var contour = clipBoundary.Select(point => new PointF((float)(point.X / definitionWidth), (float)(point.Y / definitionHeight))).ToList();
                Common.Triangulate([contour], LibTessDotNet.WindingRule.Positive, out var tessellated);
                foreach (var pair in tessellated.Chunk(2))
                {
                    var uv = new OpenTK.Mathematics.Vector2(pair[0], pair[1]);
                    uvTriangles.Add((ImagePosition(image, width, height, uv.X, uv.Y), uv));
                }
            }
            else
            {
                var uv00 = new OpenTK.Mathematics.Vector2(0, 0);
                var uv10 = new OpenTK.Mathematics.Vector2(1, 0);
                var uv11 = new OpenTK.Mathematics.Vector2(1, 1);
                var uv01 = new OpenTK.Mathematics.Vector2(0, 1);
                uvTriangles.AddRange([
                    (ImagePosition(image, width, height, uv00.X, uv00.Y), uv00),
                    (ImagePosition(image, width, height, uv10.X, uv10.Y), uv10),
                    (ImagePosition(image, width, height, uv11.X, uv11.Y), uv11),
                    (ImagePosition(image, width, height, uv00.X, uv00.Y), uv00),
                    (ImagePosition(image, width, height, uv11.X, uv11.Y), uv11),
                    (ImagePosition(image, width, height, uv01.X, uv01.Y), uv01)
                ]);
            }

            if (uvTriangles.Count < 3)
                return false;

            var mesh = BeginMesh(
                scene,
                layer,
                image,
                PrimitiveType.Triangles,
                textureIndex >= 0
                    ? Common.PackUnorm4x8(255, 255, 255, GetAlpha(image.Layer, image.Transparency))
                    : Common.PackUnorm4x8(180, 180, 180, GetAlpha(image.Layer, image.Transparency)));
            mesh.TextureIndex = textureIndex;
            foreach (var (position, uv) in uvTriangles)
                scene.Vertices.Add(new Vertex(position, OpenTK.Mathematics.Vector3.UnitZ, uv));
            mesh.vertexCount = (uint)uvTriangles.Count;
            if (textureIndex < 0)
                AddIssue(context, image, image, DxfLoadIssueKind.StyleDegraded, "Image placement was rendered as a footprint because its raster resource could not be loaded.");
            return true;
        }

        private static GpuVector3 ImagePosition(DxfImage image, double width, double height, float u, float v)
        {
            return Map(new netDxf.Vector3(
                image.Position.X + image.Uvector.X * width * u + image.Vvector.X * height * v,
                image.Position.Y + image.Uvector.Y * width * u + image.Vvector.Y * height * v,
                image.Position.Z));
        }

        private static SceneImageTexture LoadImageTexture(string path, DxfImage image)
        {
            using var source = new Bitmap(path);
            using var bitmap = new Bitmap(source.Width, source.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
                graphics.DrawImage(source, 0, 0, source.Width, source.Height);

            var bounds = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
            var data = bitmap.LockBits(bounds, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                var sourcePixels = new byte[Math.Abs(data.Stride) * data.Height];
                Marshal.Copy(data.Scan0, sourcePixels, 0, sourcePixels.Length);
                var rgba = new byte[bitmap.Width * bitmap.Height * 4];
                var contrast = Math.Clamp((image.Contrast + 50.0) / 100.0, 0.0, 2.0);
                var brightness = (image.Brightness - 50.0) * 2.55;
                var fade = Math.Clamp(image.Fade / 100.0, 0.0, 1.0);
                for (var y = 0; y < bitmap.Height; y++)
                {
                    var sourceY = data.Stride >= 0 ? y : bitmap.Height - 1 - y;
                    var destinationY = bitmap.Height - 1 - y;
                    for (var x = 0; x < bitmap.Width; x++)
                    {
                        var sourceOffset = sourceY * Math.Abs(data.Stride) + x * 4;
                        var targetOffset = (destinationY * bitmap.Width + x) * 4;
                        var blue = AdjustPixel(sourcePixels[sourceOffset], contrast, brightness, fade);
                        var green = AdjustPixel(sourcePixels[sourceOffset + 1], contrast, brightness, fade);
                        var red = AdjustPixel(sourcePixels[sourceOffset + 2], contrast, brightness, fade);
                        rgba[targetOffset] = red;
                        rgba[targetOffset + 1] = green;
                        rgba[targetOffset + 2] = blue;
                        rgba[targetOffset + 3] = sourcePixels[sourceOffset + 3];
                    }
                }
                return new SceneImageTexture(bitmap.Width, bitmap.Height, rgba);
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
        }

        private static byte AdjustPixel(byte value, double contrast, double brightness, double fade)
        {
            var adjusted = Math.Clamp(((value - 127.5) * contrast) + 127.5 + brightness, 0.0, 255.0);
            adjusted = adjusted * (1.0 - fade) + 255.0 * fade;
            return (byte)Math.Clamp((int)Math.Round(adjusted), 0, 255);
        }

        private static bool AddEntity(Scene scene, Underlay underlay, LoadContext context)
        {
            var resourcePath = underlay.Definition == null ? null : ResolvePath(context.BaseDirectory, underlay.Definition.File);
            if (string.IsNullOrWhiteSpace(resourcePath) || !File.Exists(resourcePath))
                AddIssue(context, underlay, underlay, DxfLoadIssueKind.MissingExternalResource, $"Underlay resource '{underlay.Definition?.File}' was not found.");
            AddIssue(context, underlay, underlay, DxfLoadIssueKind.StyleDegraded, $"{underlay.Definition?.Type} underlay is shown as a placement placeholder.");

            var scale = underlay.Scale;
            var local = underlay.ClippingBoundary?.Vertexes?.ToList();
            if (local == null || local.Count < 3)
                local = [new netDxf.Vector2(0, 0), new netDxf.Vector2(1, 0), new netDxf.Vector2(1, 1), new netDxf.Vector2(0, 1)];
            var angle = Common.Deg2Rad(underlay.Rotation);
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);
            var points = local.Select(point => Map(new netDxf.Vector3(
                underlay.Position.X + point.X * scale.X * cos - point.Y * scale.Y * sin,
                underlay.Position.Y + point.X * scale.X * sin + point.Y * scale.Y * cos,
                underlay.Position.Z))).ToList();
            return AddLineStrip(scene, GetLayer(scene, underlay.Layer?.Name), points, underlay, true);
        }

        private static string? ResolvePath(string baseDirectory, string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;
            return Path.GetFullPath(path.Trim().Trim('"'), baseDirectory);
        }

        private static bool SamePoint(netDxf.Vector3 a, netDxf.Vector3 b)
        {
            return Math.Abs(a.X - b.X) <= Epsilon && Math.Abs(a.Y - b.Y) <= Epsilon && Math.Abs(a.Z - b.Z) <= Epsilon;
        }
    }
}
