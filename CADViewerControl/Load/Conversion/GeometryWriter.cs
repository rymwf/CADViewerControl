// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Globalization;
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
using ViewerInstanceAttribute = CadViewer3D.Scene.InstanceAttribute;

namespace CadViewer3D.Load
{
    internal static class GeometryWriter
    {
        private const double Epsilon = 1e-8;

        internal static string? HandleOf(Entity? entity) =>
            entity == null || entity.Handle == 0
                ? null
                : entity.Handle.ToString("X", CultureInfo.InvariantCulture);

        internal static void AddIssue(
            LoadContext context,
            Entity sourceEntity,
            Entity entity,
            DxfLoadIssueKind kind,
            string message)
        {
            var handle = HandleOf(sourceEntity);
            context.Issues.Add(new DxfLoadIssue(entity.ObjectName, handle, kind, message));
        }

        internal static ViewerLayer GetLayer(SceneGraph scene, string? name)
        {
            var layerName = string.IsNullOrWhiteSpace(name) ? "0" : name;
            var layer = scene.GetLayer(layerName);
            if (layer != null)
                return layer;

            layer = new ViewerLayer(layerName);
            scene.Layers.Add(layer);
            return layer;
        }

        internal static ViewerMesh BeginMesh(
            SceneGraph scene,
            ViewerLayer layer,
            Entity entity,
            GeometryPrimitive primitiveType,
            uint? color = null,
            float? lineWidth = null)
        {
            var mesh = new ViewerMesh()
            {
                vertexOffset = scene.Vertices.Count,
                primitiveType = primitiveType,
                firstInstance = (uint)scene.InstanceAttributes.Count
            };
            mesh.RenderState.AssignedLineType = StyleResolver.MapLineType(entity.LineType);
            mesh.RenderState.Role = entity is Wipeout ? GeometryRenderRole.Wipeout : GeometryRenderRole.Standard;
            layer.Drawables.Add(mesh);

            scene.InstanceAttributes.Add(new ViewerInstanceAttribute
            {
                Color = color ?? StyleResolver.GetEntityColor(entity),
                LineWidth = lineWidth ?? StyleResolver.GetLineWidth(entity.LineWeight, entity.Layer),
                primitiveType = (int)primitiveType
            });
            return mesh;
        }

        internal static bool AddLineStrip(
            SceneGraph scene,
            ViewerLayer layer,
            IReadOnlyList<Vec3> points,
            Entity entity,
            bool close = false,
            uint? color = null,
            float? lineWidth = null,
            LoadContext? context = null,
            XYZ? deferredEntityNormal = null,
            GeometryRenderRole role = GeometryRenderRole.Standard)
        {
            if (points.Count < 2)
                return false;

            // Block bake: keep a continuous path so INSERT can retessellate with inherited LTYPE data.
            if (context?.CaptureBlockStyleInheritance == true && LinetypeApplier.ShouldDeferBlockLinetypePattern(entity))
            {
                var deferred = BeginMesh(scene, layer, entity, GeometryPrimitive.LineStrip, color, lineWidth);
                deferred.RenderState.Role = role;
                foreach (var point in points)
                    scene.Vertices.Add(new ViewerVertex(point));
                if (close)
                    scene.Vertices.Add(new ViewerVertex(points[0]));
                deferred.vertexCount = (uint)(points.Count + (close ? 1 : 0));
                var normal = deferredEntityNormal ??
                             (TryGetEntityPlaneNormal(entity, out var entityNormal) ? entityNormal : XYZ.AxisZ);
                if (color.HasValue || lineWidth.HasValue)
                {
                    context.BlockStyleByGeometry[deferred] = BlockStyleInheritance.FromEntity(
                        entity,
                        hasColorOverride: color.HasValue,
                        hasLineWidthOverride: lineWidth.HasValue);
                }
                context.DeferredBlockLinetypeByGeometry[deferred] = new DeferredBlockLinetypePath(
                    entity.LineTypeScale,
                    normal);
                return true;
            }

            var pattern = LinetypeApplier.BuildSimpleLinetypePattern(scene, entity);
            if (pattern != null)
            {
                if (AddDashedLineStrip(scene, layer, points, entity, pattern, close, color, lineWidth, role))
                    return true;

                // Gap-only / omitted-symbol patterns must not collapse to a continuous stroke.
                // Keep the entity loaded without inventing solid geometry for blank slots.
                if (pattern.All(length => length < -Epsilon))
                    return true;
            }

            var mesh = BeginMesh(scene, layer, entity, GeometryPrimitive.LineStrip, color, lineWidth);
            mesh.RenderState.Role = role;
            if (context?.CaptureBlockStyleInheritance == true && (color.HasValue || lineWidth.HasValue))
            {
                context.BlockStyleByGeometry[mesh] = BlockStyleInheritance.FromEntity(
                    entity,
                    hasColorOverride: color.HasValue,
                    hasLineWidthOverride: lineWidth.HasValue);
            }
            foreach (var point in points)
                scene.Vertices.Add(new ViewerVertex(point));
            if (close)
                scene.Vertices.Add(new ViewerVertex(points[0]));
            mesh.vertexCount = (uint)(points.Count + (close ? 1 : 0));
            return true;
        }

        internal static bool AddLineSegments(
            SceneGraph scene,
            ViewerLayer layer,
            IReadOnlyList<Vec3> points,
            Entity entity,
            GeometryRenderRole role = GeometryRenderRole.Standard,
            uint? color = null,
            LoadContext? context = null)
        {
            if (points.Count < 2)
                return false;
            var mesh = BeginMesh(scene, layer, entity, GeometryPrimitive.Lines, color);
            mesh.RenderState.Role = role;
            if (context?.CaptureBlockStyleInheritance == true && color.HasValue)
            {
                context.BlockStyleByGeometry[mesh] = BlockStyleInheritance.FromEntity(
                    entity,
                    hasColorOverride: true);
            }
            for (var i = 0; i < points.Count; i++)
                scene.Vertices.Add(new ViewerVertex(points[i]));
            mesh.vertexCount = (uint)points.Count;
            return true;
        }

        internal static bool AddDashedLineStrip(
            SceneGraph scene,
            ViewerLayer layer,
            IReadOnlyList<Vec3> points,
            Entity entity,
            double[] pattern,
            bool close,
            uint? color,
            float? lineWidth = null,
            GeometryRenderRole role = GeometryRenderRole.Standard)
        {
            var path = points.ToList();
            if (close && path.Count > 2)
                path.Add(path[0]);

            var dashes = new List<(Vec3 Start, Vec3 End)>();
            var dots = new List<Vec3>();
            if (!LinetypeApplier.ApplyLinetypePatternToPath(path, pattern, dashes, dots))
            {
                System.Diagnostics.Trace.WriteLine(
                    "Linetype pattern exceeds supported buffer capacity; falling back to continuous line strip.");
                return false;
            }

            var loaded = false;
            if (dashes.Count > 0)
            {
                var mesh = BeginMesh(scene, layer, entity, GeometryPrimitive.Lines, color, lineWidth);
                mesh.RenderState.Role = role;
                foreach (var (start, end) in dashes)
                {
                    scene.Vertices.Add(new ViewerVertex(start));
                    scene.Vertices.Add(new ViewerVertex(end));
                }
                mesh.vertexCount = (uint)(dashes.Count * 2);
                mesh.RenderState.AssignedLineType = LineType.Continuous;
                loaded = true;
            }

            if (dots.Count > 0)
            {
                var mesh = BeginMesh(scene, layer, entity, GeometryPrimitive.Points, color, lineWidth);
                // Match hatch zero-length dashes: native GL points, not AutoCAD PDMODE markers.
                mesh.RenderState.PointMarkerStyle = PointMarkerStyle.Native;
                foreach (var point in dots)
                    scene.Vertices.Add(new ViewerVertex(point));
                mesh.vertexCount = (uint)dots.Count;
                mesh.RenderState.AssignedLineType = LineType.Continuous;
                loaded = true;
            }

            return loaded;
        }

        internal static bool AddTriangles(
            SceneGraph scene,
            ViewerLayer layer,
            IReadOnlyList<Vec3> points,
            Entity entity,
            uint? color = null,
            bool keepFilledInWireframe = false,
            bool generateMeshEdges = true,
            Entity? styleEntity = null,
            bool inheritLayerStyle = true,
            bool isFace3DFill = false,
            LoadContext? context = null,
            bool surfaceMeshFill = false,
            bool fill2D = false,
            int textureIndex = -1,
            AABB? textureBounds = null,
            IReadOnlyList<Vec2>? textureCoordinates = null,
            bool isWipeout = false,
            CadViewer3D.Scene.EntityDrawOrderKey? drawOrderKey = null,
            bool isPlanar2D = false)
        {
            if (points.Count < 3)
                return false;

            var validPointCount = points.Count - points.Count % 3;
            if (validPointCount < 3)
                return false;

            var mesh = BeginMesh(scene, layer, styleEntity ?? entity, GeometryPrimitive.Triangles, color);
            if (drawOrderKey is { } explicitDrawOrderKey)
                mesh.DrawOrderKey = explicitDrawOrderKey;
            if (isPlanar2D)
                mesh.IsPlanar2D = true;
            mesh.RenderState.TextureIndex = textureIndex;
            if (isWipeout)
                mesh.RenderState.Role = GeometryRenderRole.Wipeout;
            if (!mesh.RenderState.IsWipeout)
            {
                if (isFace3DFill)
                    mesh.RenderState.Role = GeometryRenderRole.Face3DFill;
                else if (fill2D)
                    mesh.RenderState.Role = GeometryRenderRole.Fill2D;
                else if (keepFilledInWireframe)
                    mesh.RenderState.Role = GeometryRenderRole.AnnotationFill;
                else if (surfaceMeshFill)
                    mesh.RenderState.Role = GeometryRenderRole.SurfaceMeshFill;
            }
            mesh.RenderState.EdgePolicy = generateMeshEdges ? GeometryEdgePolicy.Generate : GeometryEdgePolicy.Suppress;
            if (!mesh.RenderState.IsWipeout &&
                mesh.RenderState.Role is not (GeometryRenderRole.AnnotationFill or GeometryRenderRole.Fill2D or
                    GeometryRenderRole.WidePolylineFill) &&
                context != null)
                ApplyMaterial(scene, mesh, styleEntity ?? entity, context);

            var hasExplicitTextureCoordinates = textureCoordinates != null && textureCoordinates.Count >= validPointCount;
            var hasMaterialTexture = mesh.RenderState.MaterialTextureIndex >= 0;
            var hasTextureCoordinates = hasExplicitTextureCoordinates || hasMaterialTexture || textureIndex >= 0;
            var planarBounds = hasExplicitTextureCoordinates
                ? default
                : textureBounds ?? (hasMaterialTexture ? BoundsOf(points) : default);
            for (var i = 0; i < validPointCount; i += 3)
            {
                var a = points[i];
                var b = points[i + 1];
                var c = points[i + 2];
                var normal = Vec3.Cross(b - a, c - a);
                if (normal.LengthSquared < 1e-12f)
                    continue;
                normal = normal.Normalized();
                Vec2 Uv(int vertexIndex, Vec3 point) =>
                    hasExplicitTextureCoordinates
                        ? textureCoordinates![vertexIndex]
                        : ProjectUv(point, planarBounds);
                scene.Vertices.Add(new ViewerVertex(a, normal, hasTextureCoordinates ? Uv(i, a) : default));
                scene.Vertices.Add(new ViewerVertex(b, normal, hasTextureCoordinates ? Uv(i + 1, b) : default));
                scene.Vertices.Add(new ViewerVertex(c, normal, hasTextureCoordinates ? Uv(i + 2, c) : default));
            }

            mesh.vertexCount = (uint)(scene.Vertices.Count - mesh.vertexOffset);
            if (mesh.vertexCount == 0)
            {
                // BeginMesh appended this pair; a degenerate face must not scan all earlier meshes.
                System.Diagnostics.Debug.Assert(ReferenceEquals(layer.Drawables[^1], mesh));
                layer.Drawables.RemoveAt(layer.Drawables.Count - 1);
                scene.InstanceAttributes.RemoveAt(scene.InstanceAttributes.Count - 1);
                return false;
            }
            if (context?.CaptureBlockStyleInheritance == true)
            {
                var inheritanceSource = styleEntity ?? entity;
                var inheritance = BlockStyleInheritance.FromEntity(
                    inheritanceSource,
                    hasColorOverride: color.HasValue);
                context.BlockStyleByGeometry[mesh] = inheritLayerStyle
                    ? inheritance
                    : inheritance with
                    {
                        ColorIsByLayer = false,
                        LineWidthIsByLayer = false,
                        TransparencyFollowsLayer = false
                    };
            }
            return true;
        }

        internal static AABB BoundsOf(IReadOnlyList<Vec3> points)
        {
            var bounds = new AABB();
            foreach (var point in points)
                bounds.Merge(point);
            return bounds;
        }

        internal static Vec2 ProjectUv(Vec3 point, AABB bounds)
        {
            var size = bounds.Size();
            // Project onto the two largest extent axes (drop the smallest / normal axis).
            if (size.Z <= size.X && size.Z <= size.Y)
                return new Vec2(
                    size.X > 1e-6f ? (point.X - bounds.Min.X) / size.X : 0,
                    size.Y > 1e-6f ? (point.Y - bounds.Min.Y) / size.Y : 0);
            if (size.Y <= size.X && size.Y <= size.Z)
                return new Vec2(
                    size.X > 1e-6f ? (point.X - bounds.Min.X) / size.X : 0,
                    size.Z > 1e-6f ? (point.Z - bounds.Min.Z) / size.Z : 0);
            return new Vec2(
                size.Y > 1e-6f ? (point.Y - bounds.Min.Y) / size.Y : 0,
                size.Z > 1e-6f ? (point.Z - bounds.Min.Z) / size.Z : 0);
        }

        internal static void ApplyMaterial(SceneGraph scene, ViewerMesh mesh, Entity entity, LoadContext context)
        {
            MaterialSceneBinder.Apply(
                scene,
                mesh,
                entity,
                context.CurrentSourceEntity,
                context.BaseDirectory,
                context.Issues,
                context.MaterialTextureCache);
        }

        internal static void AssignSceneEntity(
            SceneGraph scene,
            LoadContext context,
            ViewerLayer[] originalLayers,
            int[] originalMeshCounts,
            Entity sourceEntity)
        {
            scene.TryGetSceneEntity(context.CurrentSceneEntityId, out var sceneEntity);

            var planar2D = false;
            if (HasPlanarEntitySemantics(sourceEntity))
            {
                var newMeshes = new List<ViewerMesh>();
                for (var layerIndex = 0; layerIndex < scene.Layers.Count; layerIndex++)
                {
                    var layer = scene.Layers[layerIndex];
                    var firstMesh = layerIndex < originalLayers.Length && ReferenceEquals(layer, originalLayers[layerIndex])
                        ? originalMeshCounts[layerIndex]
                        : 0;
                    for (var meshIndex = firstMesh; meshIndex < layer.Drawables.Count; meshIndex++)
                        newMeshes.Add(layer.Drawables[meshIndex]);
                }
                planar2D = IsPlanar2DEntity(scene, sourceEntity, newMeshes);
            }
            var newMeshOrder = 0;

            for (var layerIndex = 0; layerIndex < scene.Layers.Count; layerIndex++)
            {
                var layer = scene.Layers[layerIndex];
                var firstMesh = layerIndex < originalLayers.Length && ReferenceEquals(layer, originalLayers[layerIndex])
                    ? originalMeshCounts[layerIndex]
                    : 0;
                for (var meshIndex = firstMesh; meshIndex < layer.Drawables.Count; meshIndex++)
                {
                    var geometry = layer.Drawables[meshIndex];
                    if (geometry.DrawOrderKey == null && context.CurrentDrawOrderPath is { } currentDrawOrderPath)
                        geometry.DrawOrderKey = currentDrawOrderPath.Append(newMeshOrder);
                    if (sourceEntity is not Insert)
                        geometry.IsPlanar2D = planar2D;
                    newMeshOrder++;

                    if (context.CaptureBlockStyleInheritance)
                        context.BlockStyleByGeometry.TryAdd(geometry, context.CurrentBlockStyleInheritance);

                    if (sceneEntity == null || geometry.vertexCount == 0 && geometry.indexCount == 0)
                        continue;

                    var alreadyAssigned = false;
                    foreach (var range in geometry.EntityRanges)
                    {
                        if (ReferenceEquals(range.Entity, sceneEntity) &&
                            SameDrawOrderPath(range.DrawOrderKey, geometry.DrawOrderKey))
                        {
                            alreadyAssigned = true;
                            break;
                        }
                    }
                    if (!alreadyAssigned)
                        geometry.EntityRanges.Add(new CadViewer3D.Scene.EntityGeometryRange(
                            sceneEntity,
                            0,
                            geometry.vertexCount,
                            0,
                            geometry.indexCount,
                            drawOrderKey: geometry.DrawOrderKey,
                            isPlanar2D: geometry.IsPlanar2D));
                    sceneEntity.LayerName ??= layer.Name;
                }
            }
        }

        internal static bool SameDrawOrderPath(EntityDrawOrderKey? left, EntityDrawOrderKey? right)
        {
            if (left == null || right == null)
                return left == right;
            return left.CompareTo(right) == 0;
        }

        internal static bool IsPlanar2DEntity(SceneGraph scene, Entity entity, IReadOnlyList<ViewerMesh> meshes)
        {
            if (meshes.Count == 0 || !HasPlanarEntitySemantics(entity))
                return false;

            var positions = new List<Vec3>();
            foreach (var mesh in meshes)
            {
                if (mesh.indexCount > 0)
                {
                    for (var index = 0; index < mesh.indexCount; index++)
                    {
                        var vertexIndex = mesh.vertexOffset + scene.Indices[(int)mesh.firstIndex + index];
                        positions.Add(scene.Vertices[vertexIndex].Position);
                    }
                }
                else
                {
                    for (var index = 0; index < mesh.vertexCount; index++)
                        positions.Add(scene.Vertices[mesh.vertexOffset + (int)index].Position);
                }
            }

            if (positions.Count < 2 || positions.Any(point =>
                    !float.IsFinite(point.X) || !float.IsFinite(point.Y) || !float.IsFinite(point.Z)))
                return false;

            var scale = Math.Max(1d, positions.Max(point => Math.Max(Math.Abs((double)point.X),
                Math.Max(Math.Abs((double)point.Y), Math.Abs((double)point.Z)))));
            var floatScale = (float)Math.Min(scale, float.MaxValue);
            var roundingUnit = MathF.BitIncrement(floatScale) - floatScale;
            if (!float.IsFinite(roundingUnit))
                roundingUnit = floatScale - MathF.BitDecrement(floatScale);
            var planeTolerance = Math.Max(double.Epsilon, roundingUnit * 32d);

            // WipeoutPass replays planar 2D entities with DepthMask(false) grouped by Z elevation.
            // Restrict planar classification to constant WCS-Z geometry so vertical or inclined 3D
            // planes (e.g. an LWPOLYLINE rotated out of XY) remain in the depth-buffered 3D path.
            return LiesOnPlane(positions, positions[0], 0d, 0d, 1d, planeTolerance);
        }

        private static bool HasPlanarEntitySemantics(Entity entity) => entity switch
        {
            Line line => Math.Abs(line.Thickness) <= Epsilon,
            Circle circle => Math.Abs(circle.Thickness) <= Epsilon,
            Ellipse => true,
            LwPolyline polyline => Math.Abs(polyline.Thickness) <= Epsilon,
            Polyline2D polyline => Math.Abs(polyline.Thickness) <= Epsilon,
            TextEntity => true,
            MText => true,
            Dimension => true,
            Hatch => true,
            Leader => true,
            MLine => true,
            MultiLeader => true,
            Solid solid => Math.Abs(solid.Thickness) <= Epsilon,
            Spline spline => spline.Flags.HasFlag(SplineFlags.Planar),
            RasterImage => true,
            Wipeout => true,
            PdfUnderlay => true,
            Tolerance => true,
            Shape => true,
            _ => false,
        };

        internal static bool TryGetEntityPlaneNormal(Entity entity, out XYZ normal)
        {
            normal = entity switch
            {
                Line value => value.Normal,
                Arc value => value.Normal,
                Circle value => value.Normal,
                Ellipse value => value.Normal,
                LwPolyline value => value.Normal,
                Polyline2D value => value.Normal,
                TextEntity value => value.Normal,
                MText value => value.Normal,
                Dimension value => value.Normal,
                Hatch value => value.Normal,
                Leader value => value.Normal,
                MLine value => value.Normal,
                Solid value => value.Normal,
                Spline value => value.Normal,
                PdfUnderlay value => value.Normal,
                Tolerance value => value.Normal,
                Shape value => value.Normal,
                _ => XYZ.Zero,
            };
            return double.IsFinite(normal.X) && double.IsFinite(normal.Y) && double.IsFinite(normal.Z) &&
                   Math.Sqrt(normal.X * normal.X + normal.Y * normal.Y + normal.Z * normal.Z) > Epsilon;
        }

        private static bool LiesOnPlane(
            IReadOnlyList<Vec3> positions,
            Vec3 origin,
            double normalX,
            double normalY,
            double normalZ,
            double tolerance)
        {
            var length = Math.Sqrt(normalX * normalX + normalY * normalY + normalZ * normalZ);
            if (!double.IsFinite(length) || length <= Epsilon)
                return false;
            normalX /= length;
            normalY /= length;
            normalZ /= length;

            foreach (var point in positions)
            {
                var distance = ((double)point.X - origin.X) * normalX +
                               ((double)point.Y - origin.Y) * normalY +
                               ((double)point.Z - origin.Z) * normalZ;
                if (!double.IsFinite(distance) || Math.Abs(distance) > tolerance)
                    return false;
            }
            return true;
        }


        internal static void RollbackEntity(
            SceneGraph scene,
            int vertexCount,
            int indexCount,
            int instanceCount,
            int textureCount,
            ViewerLayer[] layers,
            int[] meshCounts,
            LoadContext context)
        {
            scene.Vertices.RemoveRange(vertexCount, scene.Vertices.Count - vertexCount);
            scene.Indices.RemoveRange(indexCount, scene.Indices.Count - indexCount);
            scene.InstanceAttributes.RemoveRange(instanceCount, scene.InstanceAttributes.Count - instanceCount);
            for (var i = scene.ImageTextures.Count - 1; i >= textureCount; i--)
                scene.ImageTextures.RemoveAt(i);
            if (context.MaterialTextureCache.Count > 0)
            {
                List<MaterialTextureCacheKey>? staleKeys = null;
                foreach (var pair in context.MaterialTextureCache)
                {
                    if (pair.Value >= textureCount)
                        (staleKeys ??= []).Add(pair.Key);
                }
                if (staleKeys != null)
                {
                    foreach (var key in staleKeys)
                        context.MaterialTextureCache.Remove(key);
                }
            }
            if (context.HatchGradientTextureIndexes.Count > 0)
            {
                List<HatchGradientTextureKey>? staleGradientKeys = null;
                foreach (var pair in context.HatchGradientTextureIndexes)
                {
                    if (pair.Value >= textureCount)
                        (staleGradientKeys ??= []).Add(pair.Key);
                }
                if (staleGradientKeys != null)
                {
                    foreach (var key in staleGradientKeys)
                        context.HatchGradientTextureIndexes.Remove(key);
                }
            }

            for (var i = scene.Layers.Count - 1; i >= layers.Length; i--)
            {
                foreach (var geometry in scene.Layers[i].Drawables)
                {
                    context.BlockStyleByGeometry.Remove(geometry);
                    context.DeferredBlockLinetypeByGeometry.Remove(geometry);
                }
                scene.Layers.RemoveAt(i);
            }

            for (var i = 0; i < layers.Length; i++)
            {
                var meshes = layers[i].Drawables;
                for (var geometryIndex = meshCounts[i]; geometryIndex < meshes.Count; geometryIndex++)
                {
                    context.BlockStyleByGeometry.Remove(meshes[geometryIndex]);
                    context.DeferredBlockLinetypeByGeometry.Remove(meshes[geometryIndex]);
                }
                if (meshes.Count > meshCounts[i])
                    meshes.RemoveRange(meshCounts[i], meshes.Count - meshCounts[i]);
            }
        }
    }
}
