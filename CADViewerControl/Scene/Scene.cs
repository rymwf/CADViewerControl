// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Drawing;
using CadViewer3D.Mathematics;
using CadViewer3D;
using CadViewer3D.Render;

namespace CadViewer3D.Scene
{
    internal class Scene : IDisposable
    {
        public List<Vertex> Vertices { get; set; } = [];
        public List<UInt16> Indices { get; set; } = [];
        public List<InstanceAttribute> InstanceAttributes = [];
        public List<SceneImageTexture> ImageTextures { get; } = [];

        internal SceneLighting Lighting { get; } = new();

        public List<Layer> Layers { get; set; } = [];

        /// <summary>DXF $PDMODE value used by point entities in this scene.</summary>
        internal int PointDisplayMode { get; set; }

        /// <summary>DXF $PDSIZE value used by point entities in this scene.</summary>
        internal float PointDisplaySize { get; set; }

        /// <summary>DXF $FILLMODE value controlling filled 2D entities while loading.</summary>
        internal bool FillMode { get; set; } = true;

        /// <summary>DXF $LWDISPLAY state used by the viewport renderer.</summary>
        internal bool DisplayLineWeight { get; set; } = true;

        internal float CompassArrowTipDistance { get; private set; }

        /// <summary>DXF $LTSCALE global linetype scale applied with each entity's LineTypeScale.</summary>
        internal double GlobalLineTypeScale { get; set; } = 1.0;

        /// <summary>Double-precision RTC world origin subtracted from GPU vertex positions.</summary>
        internal Vec3d OriginOffset { get; set; } = Vec3d.Zero;
        internal bool HasOriginOffset => !OriginOffset.IsZero;

        public AABB AABB = new AABB();

        private Dictionary<string, Layer>? layerIndex;
        private SceneSpatialIndex? spatialIndex;
        private readonly Dictionary<int, SceneEntity> entitiesById = [];
        private readonly Dictionary<string, int> entityIdsByHandle = new(StringComparer.OrdinalIgnoreCase);
        // All IDs below this cursor are occupied. Removing an entity can reopen a lower slot.
        private int nextEntityId;
        private readonly List<SceneGeometry> pickCandidates = [];
        private readonly List<SceneGeometry> infiniteLineGeometries = [];
        private Layer[]? indexedInfiniteLineLayers;
        private int[]? indexedInfiniteLineDrawableCounts;
        private ViewFrustum? lastInfiniteLineFrustum;
        private readonly List<SceneGeometry> silhouetteGeometries = [];
        private Layer[]? indexedSilhouetteLayers;
        private int[]? indexedSilhouetteDrawableCounts;
        private bool hasLastSilhouetteView;
        private Vec3 lastSilhouetteEye;
        private Vec3 lastSilhouetteViewDirection;
        private bool lastSilhouetteIsOrtho;
        private int nextGeometryId;
        private bool hasTransparentMaterials;
        private bool hasTransparentInstances;
        private bool hasWipeouts;

        internal IReadOnlyDictionary<int, SceneEntity> EntityMappings => entitiesById;
        internal IEnumerable<SceneEntity> Entities => entitiesById.Values;
        internal SceneSpatialIndex? SpatialIndex => spatialIndex;
        internal bool HasInfiniteLines
        {
            get
            {
                EnsureInfiniteLineGeometryIndex();
                return infiniteLineGeometries.Count > 0;
            }
        }
        internal bool HasSurfaceSilhouettes
        {
            get
            {
                EnsureSilhouetteGeometryIndex();
                return silhouetteGeometries.Count > 0;
            }
        }
        internal bool HasTransparentMaterials => hasTransparentMaterials;
        internal bool HasTransparentInstances => hasTransparentInstances;
        internal bool HasWipeouts => hasWipeouts;
        internal bool HasOrderedPlanarEntities => spatialIndex?.HasOrderedPlanarEntities == true;
        internal int LastVisibleChunkCount { get; private set; }
        internal int LastVisibleMeshCount { get; private set; }
        internal int LastVisitedSpatialNodeCount { get; private set; }
        internal int LastSubmittedBatchCount { get; private set; }
        internal int InfiniteLineClipPassCount { get; private set; }
        internal int SurfaceSilhouetteUpdatePassCount { get; private set; }

        internal void ReserveEntityCapacity(int count)
        {
            entitiesById.EnsureCapacity(count);
            entityIdsByHandle.EnsureCapacity(count);
        }

        internal int RegisterSceneEntity(string? handle, string? entityType = null, string? layerName = null)
        {
            var id = nextEntityId;
            while (entitiesById.ContainsKey(id))
                id++;
            entitiesById.Add(id, new SceneEntity(
                id,
                string.IsNullOrWhiteSpace(handle) ? null : handle,
                string.IsNullOrWhiteSpace(entityType) ? null : entityType,
                string.IsNullOrWhiteSpace(layerName) ? null : layerName));
            nextEntityId = id + 1;
            if (!string.IsNullOrWhiteSpace(handle))
                entityIdsByHandle.TryAdd(handle, id);
            return id;
        }

        internal bool TryGetSceneEntityId(string handle, out int id) => entityIdsByHandle.TryGetValue(handle, out id);

        internal bool TryGetSceneEntity(int id, out SceneEntity? entity)
        {
            if (entitiesById.TryGetValue(id, out var found))
            {
                entity = found;
                return true;
            }

            entity = null;
            return false;
        }

        internal void SetSceneEntityProperties(int id, IReadOnlyList<ViewerEntityProperty> properties)
        {
            if (!entitiesById.TryGetValue(id, out var entity))
                return;

            entity.Properties = properties;
        }

        internal bool SetEntityVisibility(int id, bool visible)
        {
            if (!entitiesById.TryGetValue(id, out var entity))
                return false;

            entity.Visible = visible;
            return entity.GeometryRanges.Count > 0;
        }

        internal bool TryPickEntity(
            Vec3 rayOrigin,
            Vec3 rayDirection,
            Func<float, float> worldToleranceAtDistance,
            out int entityId,
            float minDistance = 0f,
            float maxDistance = float.PositiveInfinity,
            bool allowSurfaceTrianglePick = true,
            SceneDrawFilter face3DEdges = default)
        {
            entityId = -1;
            if (spatialIndex == null || rayDirection.LengthSquared <= 1e-20f)
                return false;

            rayDirection = rayDirection.Normalized();
            spatialIndex.CollectRayCandidates(
                rayOrigin,
                rayDirection,
                bounds => worldToleranceAtDistance(MaxRayDistance(bounds, rayOrigin, rayDirection)),
                Layers,
                pickCandidates);

            var closestDistance = float.PositiveInfinity;
            EntityDrawOrderKey? bestOrder = null;
            var bestIsPlanar2D = false;
            foreach (var geometry in pickCandidates)
            {
                var role = geometry.RenderState.Role;
                if (role is (GeometryRenderRole.Face3DOutline or GeometryRenderRole.Face3DPoint or GeometryRenderRole.Face3DMaskedPoint) &&
                    !face3DEdges.IsSurfaceEdgeRoleIncluded(role))
                    continue;
                if (!allowSurfaceTrianglePick && !face3DEdges.IncludeFace3DOutlines && geometry.RenderState.IsFace3DFill)
                    continue;
                if (!EntityPicker.TryPickGeometry(
                        geometry,
                        Vertices,
                        Indices,
                        rayOrigin,
                        rayDirection,
                        worldToleranceAtDistance,
                        out var candidateEntityId,
                        out var candidateDistance,
                        out var candidateOrder,
                        out var candidateIsPlanar2D,
                        out _,
                        minDistance,
                        maxDistance,
                        allowSurfaceTrianglePick))
                    continue;

                if (!entitiesById.TryGetValue(candidateEntityId, out var entity) || !entity.Visible)
                    continue;

                var coplanarEps = Math.Max(1e-3f, worldToleranceAtDistance(candidateDistance) * 0.25f);
                var wins = entityId < 0 ||
                           EntityPicker.IsBetterHit(
                               candidateDistance, candidateOrder, candidateIsPlanar2D,
                               closestDistance, bestOrder, bestIsPlanar2D,
                               coplanarEps);
                if (!wins)
                    continue;

                closestDistance = candidateDistance;
                bestOrder = candidateOrder;
                bestIsPlanar2D = candidateIsPlanar2D;
                entityId = candidateEntityId;
            }

            return entityId >= 0;
        }

        internal bool HasVisibleGeometry(SceneEntity entity)
        {
            if (!entity.Visible)
                return false;

            if (entity.GeometryRanges.Count == 0)
            {
                var fallbackLayer = !string.IsNullOrWhiteSpace(entity.LayerName) ? GetLayer(entity.LayerName) : null;
                return fallbackLayer == null || (fallbackLayer.Enable && !fallbackLayer.Frozen);
            }

            foreach (var layer in Layers)
            {
                if (!layer.Enable || layer.Frozen)
                    continue;

                foreach (var geometry in layer.Drawables)
                {
                    if (geometry.EntityRanges.Any(range => ReferenceEquals(range.Entity, entity) && range.IsVisible))
                        return true;
                }
            }

            return false;
        }

        private void UnregisterSceneEntity(SceneEntity entity)
        {
            entitiesById.Remove(entity.Id);
            nextEntityId = Math.Min(nextEntityId, entity.Id);
            if (!string.IsNullOrWhiteSpace(entity.Handle))
                entityIdsByHandle.Remove(entity.Handle);
        }

        internal bool RemoveLayer(Layer layer)
        {
            layer.Enable = false;
            if (!Layers.Remove(layer))
                return false;

            layerIndex = null;
            var removedGeometryIds = layer.Drawables.Select(geometry => geometry.Id).ToHashSet();
            var remainingLayerByGeometryId = new Dictionary<int, Layer>();
            foreach (var remainingLayer in Layers)
            foreach (var geometry in remainingLayer.Drawables)
                remainingLayerByGeometryId[geometry.Id] = remainingLayer;

            foreach (var entity in entitiesById.Values.ToArray())
            {
                if (entity.GeometryRanges.Count > 0)
                {
                    var removedCount = entity.GeometryRanges.RemoveAll(range => removedGeometryIds.Contains(range.GeometryId));
                    if (removedCount == 0)
                        continue;

                    if (entity.GeometryRanges.Count == 0)
                    {
                        UnregisterSceneEntity(entity);
                    }
                    else
                    {
                        var bounds = new AABB();
                        foreach (var range in entity.GeometryRanges)
                            bounds.Merge(range.Bounds);
                        entity.AABB = bounds;
                        if (string.Equals(entity.LayerName, layer.Name, StringComparison.OrdinalIgnoreCase))
                        {
                            entity.LayerName = null;
                            foreach (var range in entity.GeometryRanges)
                            {
                                if (remainingLayerByGeometryId.TryGetValue(range.GeometryId, out var remainingLayer))
                                {
                                    entity.LayerName = remainingLayer.Name;
                                    break;
                                }
                            }
                        }
                    }
                }
                else if (string.Equals(entity.LayerName, layer.Name, StringComparison.OrdinalIgnoreCase))
                {
                    UnregisterSceneEntity(entity);
                }
            }

            AABB.Reset();
            foreach (var remainingLayer in Layers)
                AABB.Merge(remainingLayer.AABB);

            RefreshRenderFeatureFlags();
            indexedInfiniteLineLayers = null;
            indexedInfiniteLineDrawableCounts = null;
            lastInfiniteLineFrustum = null;
            indexedSilhouetteLayers = null;
            indexedSilhouetteDrawableCounts = null;
            ResetSurfaceSilhouetteCache();
            if (spatialIndex != null)
                spatialIndex = Layers.Count > 0 ? SceneSpatialIndex.Build(Layers) : null;
            return true;
        }

        internal void RebuildDrawBatches()
        {
            if (spatialIndex == null)
                return;
            spatialIndex.RebuildDrawBatches(Layers);
        }

        internal void RebuildSpatialIndex()
        {
            spatialIndex = Layers.Count > 0 ? SceneSpatialIndex.Build(Layers) : null;
            RefreshRenderFeatureFlags();
        }

        internal void BuildSpatialIndex(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var entity in entitiesById.Values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                entity.GeometryRanges.Clear();
                entity.AABB = new AABB();
            }

            foreach (var layer in Layers)
            foreach (var geometry in layer.Drawables)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (geometry.Id < 0)
                    geometry.Id = nextGeometryId++;

                foreach (var range in geometry.EntityRanges)
                    if (entitiesById.TryGetValue(range.Entity.Id, out var entity) &&
                        ReferenceEquals(entity, range.Entity))
                    {
                        // Coalesced geometry can be shared by several entities, so each range records its drawable ID.
                        range.GeometryId = geometry.Id;
                        AddEntityGeometry(entity, range, layer.Name);
                    }
            }

            spatialIndex = SceneSpatialIndex.Build(Layers, cancellationToken: cancellationToken);
        }

        private static void AddEntityGeometry(SceneEntity entity, EntityGeometryRange range, string layerName)
        {
            entity.GeometryRanges.Add(range);
            var entityBounds = entity.AABB;
            entityBounds.Merge(range.Bounds);
            entity.AABB = entityBounds;
            entity.LayerName ??= layerName;
        }

        private static float MaxRayDistance(AABB bounds, Vec3 rayOrigin, Vec3 rayDirection)
        {
            var maxDistance = 0f;
            for (var corner = 0; corner < 8; corner++)
            {
                var point = new Vec3(
                    (corner & 1) == 0 ? bounds.Min.X : bounds.Max.X,
                    (corner & 2) == 0 ? bounds.Min.Y : bounds.Max.Y,
                    (corner & 4) == 0 ? bounds.Min.Z : bounds.Max.Z);
                maxDistance = Math.Max(maxDistance, Vec3.Dot(point - rayOrigin, rayDirection));
            }
            return maxDistance;
        }

        public void Reset()
        {
            spatialIndex = null;

            Vertices.Clear();
            Indices.Clear();
            InstanceAttributes.Clear();
            ImageTextures.Clear();
            Layers.Clear();
            PointDisplayMode = 0;
            PointDisplaySize = 0;
            OriginOffset = Vec3d.Zero;
            layerIndex = null;
            AABB.Reset();
            entitiesById.Clear();
            entityIdsByHandle.Clear();
            nextEntityId = 0;
            nextGeometryId = 0;
            LastVisibleChunkCount = 0;
            LastVisibleMeshCount = 0;
            LastVisitedSpatialNodeCount = 0;
            LastSubmittedBatchCount = 0;
            hasTransparentMaterials = false;
            hasTransparentInstances = false;
            hasWipeouts = false;
            pickCandidates.Clear();
            infiniteLineGeometries.Clear();
            indexedInfiniteLineLayers = null;
            indexedInfiniteLineDrawableCounts = null;
            lastInfiniteLineFrustum = null;
            InfiniteLineClipPassCount = 0;
            ResetSurfaceSilhouetteCache();
            SurfaceSilhouetteUpdatePassCount = 0;
        }

        public Layer GetLayer(string name)
        {
            if (layerIndex == null || layerIndex.Count != Layers.Count)
            {
                layerIndex = new Dictionary<string, Layer>(Layers.Count, StringComparer.OrdinalIgnoreCase);
                foreach (var layer in Layers)
                    layerIndex[layer.Name] = layer;
            }

            return layerIndex.TryGetValue(name, out var match) ? match : null!;
        }
        public void UpdateAABB(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AABB.Reset();
            foreach (var layer in Layers)
            {
                layer.AABB.Reset();
                foreach (var geometry in layer.Drawables)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    geometry.AABB.Reset();
                    if (geometry.InfiniteLine.HasValue)
                    {
                        // Infinite geometry stays out of drawing bounds, while its clipped seed still bounds its entity.
                        foreach (var range in geometry.EntityRanges)
                            range.Bounds = BoundsOf(geometry, range);
                    }
                    else if (geometry.indexCount > 0)
                    {
                        for (int i = 0; i < geometry.indexCount; ++i)
                        {
                            var vertexIndex = geometry.vertexOffset + Indices[(int)geometry.firstIndex + i];
                            geometry.AABB.Merge(Vertices[vertexIndex].Position);
                        }
                    }
                    else
                    {
                        for (int i = 0; i < geometry.vertexCount; ++i)
                            geometry.AABB.Merge(Vertices[(int)geometry.vertexOffset + i].Position);
                    }

                    if (!geometry.InfiniteLine.HasValue)
                        foreach (var range in geometry.EntityRanges)
                            range.Bounds = BoundsOf(geometry, range);

                    layer.AABB.Merge(geometry.AABB);
                }
                AABB.Merge(layer.AABB);
            }
        }

        /// <summary>
        /// Computes bounds covering finite geometry on enabled, unfrozen layers whose owning entities are visible.
        /// Falls back to <see cref="AABB"/> when no visible finite geometry exists.
        /// </summary>
        internal AABB ComputeVisibleAABB()
        {
            var visible = new AABB();
            foreach (var layer in Layers)
            {
                if (!layer.Enable || layer.Frozen)
                    continue;

                MergeVisibleLayerBounds(layer, ref visible);
            }

            return visible.IsValid ? visible : AABB;
        }

        /// <summary>
        /// Computes bounds covering visible finite geometry on a specific layer, falling back to <see cref="Layer.AABB"/>.
        /// </summary>
        internal AABB ComputeVisibleLayerAABB(Layer layer)
        {
            var visible = new AABB();
            MergeVisibleLayerBounds(layer, ref visible);
            return visible.IsValid ? visible : layer.AABB;
        }

        private static void MergeVisibleLayerBounds(Layer layer, ref AABB target)
        {
            foreach (var geometry in layer.Drawables)
            {
                if (geometry.InfiniteLine.HasValue)
                    continue;

                if (geometry.EntityRanges.Count == 0)
                {
                    if (geometry.AABB.IsValid)
                        target.Merge(geometry.AABB);
                    continue;
                }

                foreach (var range in geometry.EntityRanges)
                {
                    if (!range.Entity.Visible)
                        continue;

                    if (range.Bounds.IsValid)
                        target.Merge(range.Bounds);
                }
            }
        }

        private AABB BoundsOf(SceneGeometry geometry, EntityGeometryRange range)
        {
            var bounds = new AABB();
            if (range.IndexCount > 0)
            {
                for (var i = 0u; i < range.IndexCount; i++)
                {
                    var vertexIndex = geometry.vertexOffset + Indices[(int)geometry.firstIndex + (int)range.FirstIndex + (int)i];
                    bounds.Merge(Vertices[vertexIndex].Position);
                }
            }
            else
            {
                for (var i = 0u; i < range.VertexCount; i++)
                    bounds.Merge(Vertices[geometry.vertexOffset + (int)range.FirstVertex + (int)i].Position);
            }

            return bounds;
        }

        private static bool IsTriangleMesh(GeometryPrimitive type) =>
            type is GeometryPrimitive.Triangles or GeometryPrimitive.TriangleStrip or GeometryPrimitive.TriangleFan;

        private bool NeedsMeshEdgeRebuild()
        {
            foreach (var layer in Layers)
            foreach (var geometry in layer.Drawables)
            {
                if (geometry.RenderState.EdgePolicy == GeometryEdgePolicy.Suppress ||
                    geometry.RenderState.SuppressesMeshEdges)
                    continue;
                if (IsTriangleMesh(geometry.primitiveType) && geometry.vertexCount >= 3 &&
                    !geometry.HasMeshEdges && !geometry.HasExplicitEdgeTopology)
                    return true;
            }
            return false;
        }

        internal void PrepareForRendering()
        {
            RefreshRenderFeatureFlags();
            if (spatialIndex == null || NeedsMeshEdgeRebuild())
            {
                ResetSurfaceSilhouetteCache();
                UpdateAABB();
                MeshEdgeBuilder.BuildAll(this);
                BuildSpatialIndex();
            }
        }

        private void ResetSurfaceSilhouetteCache()
        {
            silhouetteGeometries.Clear();
            indexedSilhouetteLayers = null;
            indexedSilhouetteDrawableCounts = null;
            hasLastSilhouetteView = false;
        }

        internal void RefreshRenderFeatureFlags()
        {
            hasTransparentMaterials = false;
            hasTransparentInstances = false;
            hasWipeouts = false;
            foreach (var layer in Layers)
            foreach (var geometry in layer.Drawables)
            {
                hasTransparentMaterials |= geometry.RenderState.MaterialHasTransparency;
                hasWipeouts |= geometry.RenderState.IsWipeout;
                var geometryHasTransparentInstance = false;
                var first = checked((int)geometry.firstInstance);
                var count = checked((int)geometry.instanceCount);
                for (var offset = 0; offset < count; offset++)
                {
                    var instanceIndex = first + offset;
                    if ((uint)instanceIndex >= (uint)InstanceAttributes.Count)
                        break;
                    var color = InstanceAttributes[instanceIndex].Color;
                    if (((color >> 24) & 0xFF) < 255)
                    {
                        geometryHasTransparentInstance = true;
                        break;
                    }
                }

                geometry.RenderState.HasTransparentInstance = geometryHasTransparentInstance;
                hasTransparentInstances |= geometryHasTransparentInstance;
            }
        }

        internal List<ChunkDrawBatch> CollectVisibleBatches(
            ViewFrustum frustum,
            List<ChunkDrawBatch> output)
        {
            if (spatialIndex == null)
            {
                output.Clear();
                return output;
            }

            spatialIndex.CollectVisibleBatches(
                frustum,
                Layers,
                output,
                out var visitedNodes,
                out var visibleChunks,
                out var visibleMeshes);
            LastVisitedSpatialNodeCount = visitedNodes;
            LastVisibleChunkCount = visibleChunks;
            LastVisibleMeshCount = visibleMeshes;
            return output;
        }

        internal void RecordSubmittedBatchCount(int count) => LastSubmittedBatchCount = count;

        // Reused across patterned infinite-line updates to avoid per-frame list allocations.
        private readonly List<Vec3> infiniteDotScratch = [];
        private readonly List<(Vec3 Start, Vec3 End)> infiniteDashScratch = [];

        /// <summary>
        /// Updates infinite DXF RAY/XLINE geometry for the current view.
        /// Continuous lines keep two endpoints; patterned lines refill capacity-backed buffers
        /// with dash/dot stations whose phase is anchored at the entity origin. Unchanged clip
        /// intervals skip regeneration. Capacity grows on demand; failures keep prior geometry.
        /// </summary>
        internal InfiniteLineUpdateResult UpdateInfiniteLineGeometry(
            ViewFrustum frustum,
            List<SceneGeometry> changedGeometry)
        {
            changedGeometry.Clear();
            var capacityGrew = false;
            var drawCommandsChanged = false;
            EnsureInfiniteLineGeometryIndex();
            if (!frustum.IsValid || infiniteLineGeometries.Count == 0)
                return new InfiniteLineUpdateResult(capacityGrew, drawCommandsChanged);

            if (lastInfiniteLineFrustum is { } previousFrustum && previousFrustum.HasSamePlanes(frustum))
                return new InfiniteLineUpdateResult(capacityGrew, drawCommandsChanged);

            InfiniteLineClipPassCount++;
            var allGeometryUpdated = true;
            foreach (var geometry in infiniteLineGeometries)
            {
                if (geometry.InfiniteLine is not { } infiniteLine || geometry.vertexOffset < 0)
                {
                    allGeometryUpdated = false;
                    continue;
                }

                var capacity = Math.Max(2, infiniteLine.ReservedVertexCount);
                if (geometry.vertexOffset > Vertices.Count ||
                    capacity > Vertices.Count - geometry.vertexOffset &&
                    (int)geometry.vertexCount > Vertices.Count - geometry.vertexOffset)
                {
                    allGeometryUpdated = false;
                    continue;
                }

                var visible = frustum.ClipLine(
                        infiniteLine.Origin,
                        infiniteLine.Direction,
                        infiniteLine.BothDirections,
                        out var start,
                        out var end);
                if (!visible)
                    start = end = infiniteLine.Origin;

                if (!infiniteLine.HasPattern)
                {
                    if (geometry.vertexCount < 2)
                    {
                        allGeometryUpdated = false;
                        continue;
                    }

                    var first = Vertices[geometry.vertexOffset];
                    var second = Vertices[geometry.vertexOffset + 1];
                    if (first.Position == start && second.Position == end)
                        continue;

                    // Keep the fixed draw command but collapse an off-screen line to a point.
                    first.Position = start;
                    second.Position = end;
                    Vertices[geometry.vertexOffset] = first;
                    Vertices[geometry.vertexOffset + 1] = second;
                    changedGeometry.Add(geometry);
                    continue;
                }

                var pattern = infiniteLine.Pattern!;
                var direction = infiniteLine.Direction;
                var origin = infiniteLine.Origin;
                var startParameter = Vec3.Dot(start - origin, direction);
                var endParameter = Vec3.Dot(end - origin, direction);
                if (endParameter < startParameter)
                    (startParameter, endParameter) = (endParameter, startParameter);

                if (geometry.InfiniteClipStartParameter is { } cachedStart &&
                    geometry.InfiniteClipEndParameter is { } cachedEnd &&
                    NearlyEqualParameter(cachedStart, startParameter) &&
                    NearlyEqualParameter(cachedEnd, endParameter))
                    continue;

                if (geometry.primitiveType == GeometryPrimitive.Points)
                {
                    infiniteDotScratch.Clear();
                    if (!TryCollectInfinitePatternDots(
                            origin, direction, startParameter, endParameter, pattern, infiniteDotScratch))
                    {
                        ReportInfiniteCapacityFailure(geometry);
                        allGeometryUpdated = false;
                        continue;
                    }

                    var required = Math.Max(1, infiniteDotScratch.Count);
                    var previousCount = geometry.vertexCount;
                    var previousOffset = geometry.vertexOffset;
                    if (!TryEnsureInfiniteCapacity(geometry, ref infiniteLine, required, out var grew))
                    {
                        ReportInfiniteCapacityFailure(geometry);
                        allGeometryUpdated = false;
                        continue;
                    }

                    capacityGrew |= grew;
                    WriteInfiniteDots(geometry, infiniteDotScratch);
                    geometry.InfiniteClipStartParameter = startParameter;
                    geometry.InfiniteClipEndParameter = endParameter;
                    if (grew || geometry.vertexCount != previousCount || geometry.vertexOffset != previousOffset)
                    {
                        UpdateInfiniteEntityRanges(geometry);
                        drawCommandsChanged = true;
                    }

                    changedGeometry.Add(geometry);
                    continue;
                }

                if (geometry.primitiveType != GeometryPrimitive.Lines)
                {
                    allGeometryUpdated = false;
                    continue;
                }

                infiniteDashScratch.Clear();
                if (!TryCollectInfinitePatternDashes(
                        origin, direction, startParameter, endParameter, pattern, infiniteDashScratch))
                {
                    ReportInfiniteCapacityFailure(geometry);
                    allGeometryUpdated = false;
                    continue;
                }

                var requiredVertices = Math.Max(2, infiniteDashScratch.Count * 2);
                var previousDashCount = geometry.vertexCount;
                var previousDashOffset = geometry.vertexOffset;
                if (!TryEnsureInfiniteCapacity(geometry, ref infiniteLine, requiredVertices, out var dashGrew))
                {
                    ReportInfiniteCapacityFailure(geometry);
                    allGeometryUpdated = false;
                    continue;
                }

                capacityGrew |= dashGrew;
                WriteInfiniteDashes(geometry, infiniteDashScratch);
                geometry.InfiniteClipStartParameter = startParameter;
                geometry.InfiniteClipEndParameter = endParameter;
                if (dashGrew || geometry.vertexCount != previousDashCount || geometry.vertexOffset != previousDashOffset)
                {
                    UpdateInfiniteEntityRanges(geometry);
                    drawCommandsChanged = true;
                }

                changedGeometry.Add(geometry);
            }

            lastInfiniteLineFrustum = allGeometryUpdated ? frustum : null;

            return new InfiniteLineUpdateResult(capacityGrew, drawCommandsChanged);
        }

        /// <summary>
        /// Selects the active silhouette edges for the current view. The candidate
        /// topology is fixed at load; only the silhouette index range is refilled when
        /// the camera direction (or perspective eye) changes.
        /// </summary>
        internal void UpdateSurfaceSilhouetteGeometry(
            Vec3 eyePosition,
            Vec3 viewDirection,
            bool isOrtho,
            List<SceneGeometry> changedGeometry)
        {
            changedGeometry.Clear();
            EnsureSilhouetteGeometryIndex();
            if (silhouetteGeometries.Count == 0 || viewDirection.LengthSquared <= 1e-20f)
                return;

            var direction = viewDirection.Normalized();
            if (hasLastSilhouetteView &&
                lastSilhouetteIsOrtho == isOrtho &&
                SameVector(lastSilhouetteViewDirection, direction) &&
                (isOrtho || SameVector(lastSilhouetteEye, eyePosition)))
                return;

            SurfaceSilhouetteUpdatePassCount++;
            var orthoToEye = new Vec3(-direction.X, -direction.Y, -direction.Z);
            foreach (var geometry in silhouetteGeometries)
            {
                if (geometry.SurfaceSilhouette is not { } topology ||
                    geometry.silhouetteEdgeIndexCount < 2 ||
                    geometry.vertexOffset < 0)
                    continue;

                var firstIndex = (int)geometry.silhouetteEdgeFirstIndex;
                var indexCount = (int)geometry.silhouetteEdgeIndexCount;
                if (firstIndex < 0 || indexCount < 2 || firstIndex + indexCount > Indices.Count)
                    continue;

                var changed = false;
                for (var edge = 0; edge < topology.EdgeCount; edge++)
                {
                    var a = topology.VertexIndices[edge * 2];
                    var b = topology.VertexIndices[edge * 2 + 1];
                    var secondNormal = topology.FaceNormals[edge * 2 + 1];
                    bool active;
                    if (secondNormal.LengthSquared <= 1e-12f)
                    {
                        active = true;
                    }
                    else
                    {
                        Vec3 toEye;
                        if (isOrtho)
                        {
                            toEye = orthoToEye;
                        }
                        else
                        {
                            var firstPosition = Vertices[geometry.vertexOffset + a].Position;
                            var secondPosition = Vertices[geometry.vertexOffset + b].Position;
                            var midpoint = new Vec3(
                                (firstPosition.X + secondPosition.X) * 0.5f,
                                (firstPosition.Y + secondPosition.Y) * 0.5f,
                                (firstPosition.Z + secondPosition.Z) * 0.5f);
                            toEye = (eyePosition - midpoint).Normalized();
                        }

                        var firstFacing = Vec3.Dot(topology.FaceNormals[edge * 2], toEye);
                        var secondFacing = Vec3.Dot(secondNormal, toEye);
                        active = firstFacing * secondFacing <= 0f;
                    }

                    var writeSecond = active ? b : a;
                    var slot = firstIndex + edge * 2;
                    if (Indices[slot] != a)
                    {
                        Indices[slot] = a;
                        changed = true;
                    }
                    if (Indices[slot + 1] != writeSecond)
                    {
                        Indices[slot + 1] = writeSecond;
                        changed = true;
                    }
                }

                if (changed)
                    changedGeometry.Add(geometry);
            }

            hasLastSilhouetteView = true;
            lastSilhouetteEye = eyePosition;
            lastSilhouetteViewDirection = direction;
            lastSilhouetteIsOrtho = isOrtho;
        }

        private static bool SameVector(Vec3 left, Vec3 right) =>
            left.X == right.X && left.Y == right.Y && left.Z == right.Z;

        private void EnsureSilhouetteGeometryIndex()
        {
            if (indexedSilhouetteLayers is { } indexedLayers &&
                indexedSilhouetteDrawableCounts is { } indexedCounts &&
                indexedLayers.Length == Layers.Count)
            {
                var unchanged = true;
                for (var i = 0; i < indexedLayers.Length; i++)
                {
                    if (!ReferenceEquals(indexedLayers[i], Layers[i]) ||
                        indexedCounts[i] != Layers[i].Drawables.Count)
                    {
                        unchanged = false;
                        break;
                    }
                }

                if (unchanged)
                    return;
            }

            silhouetteGeometries.Clear();
            indexedSilhouetteLayers = Layers.ToArray();
            indexedSilhouetteDrawableCounts = new int[indexedSilhouetteLayers.Length];
            for (var i = 0; i < indexedSilhouetteLayers.Length; i++)
            {
                var layer = indexedSilhouetteLayers[i];
                indexedSilhouetteDrawableCounts[i] = layer.Drawables.Count;
                foreach (var geometry in layer.Drawables)
                {
                    if (geometry.SurfaceSilhouette != null)
                        silhouetteGeometries.Add(geometry);
                }
            }

            hasLastSilhouetteView = false;
        }

        private void EnsureInfiniteLineGeometryIndex()
        {
            if (indexedInfiniteLineLayers is { } indexedLayers &&
                indexedInfiniteLineDrawableCounts is { } indexedCounts &&
                indexedLayers.Length == Layers.Count)
            {
                var unchanged = true;
                for (var i = 0; i < indexedLayers.Length; i++)
                {
                    if (!ReferenceEquals(indexedLayers[i], Layers[i]) ||
                        indexedCounts[i] != Layers[i].Drawables.Count)
                    {
                        unchanged = false;
                        break;
                    }
                }

                if (unchanged)
                    return;
            }

            infiniteLineGeometries.Clear();
            indexedInfiniteLineLayers = Layers.ToArray();
            indexedInfiniteLineDrawableCounts = new int[indexedInfiniteLineLayers.Length];
            for (var i = 0; i < indexedInfiniteLineLayers.Length; i++)
            {
                var layer = indexedInfiniteLineLayers[i];
                indexedInfiniteLineDrawableCounts[i] = layer.Drawables.Count;
                foreach (var geometry in layer.Drawables)
                {
                    if (geometry.InfiniteLine.HasValue)
                        infiniteLineGeometries.Add(geometry);
                }
            }

            lastInfiniteLineFrustum = null;
        }

        private static bool NearlyEqualParameter(double a, double b) =>
            Math.Abs(a - b) <= 1e-8;

        private static void ReportInfiniteCapacityFailure(SceneGeometry geometry)
        {
            if (geometry.InfiniteCapacityGrowthFailed)
                return;
            geometry.InfiniteCapacityGrowthFailed = true;
            System.Diagnostics.Trace.WriteLine(
                "Patterned infinite line capacity growth failed; keeping the previous valid geometry.");
        }

        private bool TryEnsureInfiniteCapacity(
            SceneGeometry geometry,
            ref InfiniteLineDefinition infiniteLine,
            int requiredCapacity,
            out bool grew)
        {
            grew = false;
            if (requiredCapacity <= 0 || requiredCapacity > Array.MaxLength)
                return false;

            var currentCapacity = Math.Max((int)geometry.vertexCount, infiniteLine.ReservedVertexCount);
            if (requiredCapacity <= currentCapacity &&
                geometry.vertexOffset >= 0 &&
                currentCapacity <= Vertices.Count - geometry.vertexOffset)
                return true;

            var newCapacity = Math.Max(2, currentCapacity);
            while (newCapacity < requiredCapacity)
            {
                if (newCapacity > Array.MaxLength / 2)
                {
                    newCapacity = Array.MaxLength;
                    break;
                }

                newCapacity *= 2;
            }

            if (newCapacity < requiredCapacity)
                return false;

            var newOffset = -1;
            try
            {
                newOffset = Vertices.Count;
                var newCount = (long)newOffset + newCapacity;
                if (newCount > Array.MaxLength)
                    return false;

                Vertices.EnsureCapacity((int)newCount);

                var color = Vertices.Count > 0 && geometry.vertexOffset >= 0 && geometry.vertexOffset < Vertices.Count
                    ? Vertices[geometry.vertexOffset]
                    : default;
                for (var i = 0; i < newCapacity; i++)
                    Vertices.Add(color);

                geometry.vertexOffset = newOffset;
                infiniteLine = infiniteLine with { ReservedVertexCount = newCapacity };
                geometry.InfiniteLine = infiniteLine;
                grew = true;
                return true;
            }
            catch (Exception exception) when (
                exception is OutOfMemoryException or OverflowException or ArgumentOutOfRangeException)
            {
                if (newOffset >= 0 && Vertices.Count > newOffset)
                    Vertices.RemoveRange(newOffset, Vertices.Count - newOffset);
                return false;
            }
        }

        private void WriteInfiniteDots(SceneGeometry geometry, List<Vec3> dots)
        {
            for (var i = 0; i < dots.Count; i++)
            {
                var vertex = Vertices[geometry.vertexOffset + i];
                vertex.Position = dots[i];
                Vertices[geometry.vertexOffset + i] = vertex;
            }

            geometry.vertexCount = (uint)dots.Count;
        }

        private void WriteInfiniteDashes(SceneGeometry geometry, List<(Vec3 Start, Vec3 End)> dashes)
        {
            for (var i = 0; i < dashes.Count; i++)
            {
                var first = Vertices[geometry.vertexOffset + i * 2];
                var second = Vertices[geometry.vertexOffset + i * 2 + 1];
                first.Position = dashes[i].Start;
                second.Position = dashes[i].End;
                Vertices[geometry.vertexOffset + i * 2] = first;
                Vertices[geometry.vertexOffset + i * 2 + 1] = second;
            }

            geometry.vertexCount = (uint)(dashes.Count * 2);
        }

        private static void UpdateInfiniteEntityRanges(SceneGeometry geometry)
        {
            foreach (var range in geometry.EntityRanges)
                range.VertexCount = geometry.vertexCount;
        }

        private static bool TryCollectInfinitePatternDots(
            Vec3 origin,
            Vec3 direction,
            double startParameter,
            double endParameter,
            IReadOnlyList<double> pattern,
            List<Vec3> dots)
        {
            var period = 0.0;
            foreach (var length in pattern)
                period += Math.Abs(length);
            if (!double.IsFinite(period))
                return false;
            if (period <= 1e-8)
                return true;

            var dotsPerCycle = pattern.Count(length => Math.Abs(length) <= 1e-8);
            if (dotsPerCycle == 0)
                return true;

            var cycleStart = Math.Floor(startParameter / period) * period;
            if (!double.IsFinite(cycleStart))
                return false;

            if (!TryPrepareInfinitePatternOutput(
                    dots, cycleStart, endParameter, period, pattern.Count, dotsPerCycle, Array.MaxLength, out var maximumCycles))
                return false;

            try
            {
                var cycles = 0;
                while (cycleStart <= endParameter + 1e-8)
                {
                    if (cycles++ >= maximumCycles)
                        return FailInfinitePatternCollection(dots);

                    var cursor = cycleStart;
                    foreach (var dash in pattern)
                    {
                        var length = Math.Abs(dash);
                        if (length <= 1e-8)
                        {
                            if (cursor >= startParameter - 1e-8 && cursor <= endParameter + 1e-8)
                                dots.Add(origin + direction * (float)cursor);

                            continue;
                        }

                        cursor += length;
                    }

                    var nextCycle = cycleStart + period;
                    if (!double.IsFinite(nextCycle) || nextCycle <= cycleStart)
                        return FailInfinitePatternCollection(dots);
                    cycleStart = nextCycle;
                }

                return true;
            }
            catch (Exception exception) when (
                exception is OutOfMemoryException or OverflowException or ArgumentOutOfRangeException)
            {
                return FailInfinitePatternCollection(dots);
            }
        }

        private static bool TryCollectInfinitePatternDashes(
            Vec3 origin,
            Vec3 direction,
            double startParameter,
            double endParameter,
            IReadOnlyList<double> pattern,
            List<(Vec3 Start, Vec3 End)> dashes)
        {
            var period = 0.0;
            foreach (var length in pattern)
                period += Math.Abs(length);
            if (!double.IsFinite(period))
                return false;
            if (period <= 1e-8)
                return true;

            var dashesPerCycle = pattern.Count(length => length > 1e-8);
            if (dashesPerCycle == 0)
                return true;

            var cycleStart = Math.Floor(startParameter / period) * period;
            if (!double.IsFinite(cycleStart))
                return false;

            if (!TryPrepareInfinitePatternOutput(
                    dashes, cycleStart, endParameter, period, pattern.Count, dashesPerCycle,
                    Array.MaxLength / 2, out var maximumCycles))
                return false;

            try
            {
                var cycles = 0;
                while (cycleStart <= endParameter + 1e-8)
                {
                    if (cycles++ >= maximumCycles)
                        return FailInfinitePatternCollection(dashes);

                    var cursor = cycleStart;
                    foreach (var dash in pattern)
                    {
                        var length = Math.Abs(dash);
                        if (length <= 1e-8)
                            continue;

                        var next = cursor + length;
                        if (dash > 1e-8)
                        {
                            var clippedStart = Math.Max(cursor, startParameter);
                            var clippedEnd = Math.Min(next, endParameter);
                            if (clippedEnd - clippedStart > 1e-8)
                                dashes.Add((
                                    origin + direction * (float)clippedStart,
                                    origin + direction * (float)clippedEnd));
                        }

                        cursor = next;
                    }

                    var nextCycle = cycleStart + period;
                    if (!double.IsFinite(nextCycle) || nextCycle <= cycleStart)
                        return FailInfinitePatternCollection(dashes);
                    cycleStart = nextCycle;
                }

                return true;
            }
            catch (Exception exception) when (
                exception is OutOfMemoryException or OverflowException or ArgumentOutOfRangeException)
            {
                return FailInfinitePatternCollection(dashes);
            }
        }

        private static bool TryPrepareInfinitePatternOutput<T>(
            List<T> output,
            double cycleStart,
            double endParameter,
            double period,
            int patternElementCount,
            int outputElementsPerCycle,
            int maximumOutputCount,
            out int maximumCycles)
        {
            maximumCycles = 0;
            var remaining = endParameter + 1e-8 - cycleStart;
            if (!double.IsFinite(remaining) || remaining < 0)
                return false;

            var cycleCount = Math.Ceiling(remaining / period) + 1;
            if (!double.IsFinite(cycleCount) || cycleCount > Array.MaxLength)
                return false;

            var requiredOutputCount = (long)cycleCount * outputElementsPerCycle;
            var iterationCount = (long)cycleCount * patternElementCount;
            if (requiredOutputCount > maximumOutputCount - (long)output.Count ||
                iterationCount > Array.MaxLength)
                return false;

            maximumCycles = (int)cycleCount;
            try
            {
                output.EnsureCapacity(output.Count + (int)requiredOutputCount);
                return true;
            }
            catch (Exception exception) when (
                exception is OutOfMemoryException or OverflowException or ArgumentOutOfRangeException)
            {
                output.Clear();
                return false;
            }
        }

        private static bool FailInfinitePatternCollection<T>(List<T> output)
        {
            output.Clear();
            return false;
        }

        /// <summary>Selects which spatial batches participate in a render pass.</summary>
        internal readonly struct SceneDrawFilter
        {
            public bool IncludeSolidFaces { get; init; }
            public bool IncludeNativeLines { get; init; }
            public bool IncludeMeshEdges { get; init; }
            public bool IncludeSurfaceMeshIsolines { get; init; }
            public bool IncludeSurfaceMeshFacetEdges { get; init; }
            public bool IncludeSurfaceMeshSilhouettes { get; init; }
            public bool IncludeFace3DOutlines { get; init; }
            public bool IncludeFace3DPoints { get; init; }
            public bool IncludeFace3DMaskedPoints { get; init; }
            public bool ExcludeFace3DFill { get; init; }
            public bool ExcludeSurfaceMeshFill { get; init; }
            public bool? TransparentMaterialFilter { get; init; }
            public bool? TransparentEntityFilter { get; init; }
            public bool? AnyTransparentFilter { get; init; }
            public bool IncludeMaterialTransparencyInFilter { get; init; }
            public bool ExcludeAnnotationFill { get; init; }
            public bool ExcludeFill2D { get; init; }
            public bool ExcludeWidePolylineFill { get; init; }
            public bool ExcludeWidePolylineOutline { get; init; }
            public bool ExcludePdfUnderlay { get; init; }
            public bool ExcludePdfUnderlayPlaceholder { get; init; }
            /// <summary>Restricts FilledAnnotationsOnly-style passes to the wide polyline ribbon fill.</summary>
            public bool OnlyWidePolylineFill { get; init; }
            /// <summary>Restricts line passes to the wide polyline ribbon outline.</summary>
            public bool OnlyWidePolylineOutline { get; init; }
            /// <summary>TEXT/MTEXT fills that remain shaded when FaceMode is None.</summary>
            public bool IncludeFilledAnnotations { get; init; }
            /// <summary>Null includes both; true or false restricts the pass to that mesh class.</summary>
            public bool? WipeoutFilter { get; init; }

            public static SceneDrawFilter AllGeometry => new()
            {
                IncludeSolidFaces = true,
                IncludeNativeLines = true,
                IncludeMeshEdges = false,
                IncludeFilledAnnotations = true,
            };

            public static SceneDrawFilter FacesAndNativeLines => new()
            {
                IncludeSolidFaces = true,
                IncludeNativeLines = true,
                IncludeMeshEdges = false,
                IncludeFilledAnnotations = true,
                WipeoutFilter = false,
            };

            /// <summary>Shaded bodies + curves without TEXT/MTEXT fills (drawn in a stable pass).</summary>
            public static SceneDrawFilter FacesAndNativeLinesWithoutAnnotations => new()
            {
                IncludeSolidFaces = true,
                IncludeNativeLines = true,
                IncludeMeshEdges = false,
                IncludeFilledAnnotations = false,
                WipeoutFilter = false,
            };

            public static SceneDrawFilter NativeLinesOnly => new()
            {
                IncludeSolidFaces = false,
                IncludeNativeLines = true,
                IncludeMeshEdges = false,
                IncludeFilledAnnotations = false,
                WipeoutFilter = false,
            };

            /// <summary>Wireframe / Hidden: CAD curves as lines, annotation glyphs still filled.</summary>
            public static SceneDrawFilter NativeLinesAndFilledAnnotations => new()
            {
                IncludeSolidFaces = false,
                IncludeNativeLines = true,
                IncludeMeshEdges = false,
                IncludeFilledAnnotations = true,
                WipeoutFilter = false,
            };

            public static SceneDrawFilter FilledAnnotationsOnly => new()
            {
                IncludeSolidFaces = false,
                IncludeNativeLines = false,
                IncludeMeshEdges = false,
                IncludeFilledAnnotations = true,
                WipeoutFilter = false,
            };

            public static SceneDrawFilter MeshEdgesOnly => new()
            {
                IncludeSolidFaces = false,
                IncludeNativeLines = false,
                IncludeMeshEdges = true,
                IncludeSurfaceMeshIsolines = true,
                IncludeSurfaceMeshFacetEdges = true,
                IncludeSurfaceMeshSilhouettes = true,
                IncludeFilledAnnotations = false,
                WipeoutFilter = false,
            };

            public static SceneDrawFilter SolidFacesOnly => new()
            {
                IncludeSolidFaces = true,
                IncludeNativeLines = false,
                IncludeMeshEdges = false,
                // Depth pre-pass should occlude with annotation fills too.
                IncludeFilledAnnotations = true,
                WipeoutFilter = false,
            };

            public static SceneDrawFilter WipeoutsOnly => new()
            {
                IncludeSolidFaces = true,
                WipeoutFilter = true,
            };

            public bool Accepts(ChunkDrawBatch batch)
            {
                var role = batch.Key.RenderKey.Role;
                if (OnlyWidePolylineFill && role != GeometryRenderRole.WidePolylineFill)
                    return false;
                if (OnlyWidePolylineOutline && role != GeometryRenderRole.WidePolylineOutline)
                    return false;
                if (TransparentMaterialFilter is bool transparentOnly)
                {
                    var isTransparentMaterial = batch.Key.RenderKey.HasMaterial && batch.Key.RenderKey.MaterialHasTransparency;
                    if (isTransparentMaterial != transparentOnly)
                        return false;
                }
                if (TransparentEntityFilter is bool transparentEntityOnly)
                {
                    if (batch.Key.RenderKey.HasTransparentInstance != transparentEntityOnly)
                        return false;
                }
                if (AnyTransparentFilter is bool anyTransparentOnly)
                {
                    var isTransparent = batch.Key.RenderKey.HasTransparentInstance ||
                                        (IncludeMaterialTransparencyInFilter &&
                                         batch.Key.RenderKey.HasMaterial &&
                                         batch.Key.RenderKey.MaterialHasTransparency);
                    if (isTransparent != anyTransparentOnly)
                        return false;
                }
                if (WipeoutFilter is bool wipeoutOnly && (role == GeometryRenderRole.Wipeout) != wipeoutOnly)
                    return false;

                // The 3DFACE perimeter is separate native line geometry, so filtering affects only its fill.
                if (ExcludeFace3DFill && role == GeometryRenderRole.Face3DFill)
                    return false;
                if (ExcludeSurfaceMeshFill && role == GeometryRenderRole.SurfaceMeshFill)
                    return false;
                if (ExcludeFill2D && role == GeometryRenderRole.Fill2D)
                    return false;
                if (ExcludeWidePolylineFill && role == GeometryRenderRole.WidePolylineFill)
                    return false;
                if (ExcludeWidePolylineOutline && role == GeometryRenderRole.WidePolylineOutline)
                    return false;
                if (ExcludePdfUnderlay && role == GeometryRenderRole.PdfUnderlay)
                    return false;
                if (ExcludePdfUnderlayPlaceholder && role == GeometryRenderRole.PdfUnderlayPlaceholder)
                    return false;
                if (ExcludeAnnotationFill && IsAnnotationFamilyRole(role))
                    return false;
                if (role == GeometryRenderRole.AnnotationLine)
                    return IncludeFilledAnnotations;

                if (batch.Key.Kind == DrawBatchKind.MeshEdges)
                    return IncludeMeshEdges && IsSurfaceEdgeRoleIncluded(role);

                if (role is GeometryRenderRole.Face3DOutline or GeometryRenderRole.Face3DPoint or GeometryRenderRole.Face3DMaskedPoint or
                    GeometryRenderRole.SurfaceMeshIsoline or
                    GeometryRenderRole.SurfaceMeshFacetEdge or
                    GeometryRenderRole.SurfaceMeshSilhouetteEdge)
                    return IncludeMeshEdges && IsSurfaceEdgeRoleIncluded(role);

                if (role == GeometryRenderRole.SurfaceMeshEdge)
                    return IncludeMeshEdges;

                if (IsLinePrimitive(batch.Key.PrimitiveType))
                    return IncludeNativeLines;

                if (IsAnnotationFamilyRole(role))
                    return IncludeSolidFaces || IncludeFilledAnnotations;

                return IncludeSolidFaces;
            }

            internal bool IsSurfaceEdgeRoleIncluded(GeometryRenderRole role) => role switch
            {
                GeometryRenderRole.Face3DOutline => IncludeFace3DOutlines,
                GeometryRenderRole.Face3DPoint => IncludeFace3DPoints,
                GeometryRenderRole.Face3DMaskedPoint => IncludeFace3DMaskedPoints,
                GeometryRenderRole.SurfaceMeshIsoline => IncludeSurfaceMeshIsolines,
                GeometryRenderRole.SurfaceMeshFacetEdge => IncludeSurfaceMeshFacetEdges,
                GeometryRenderRole.SurfaceMeshSilhouetteEdge => IncludeSurfaceMeshSilhouettes,
                _ => true
            };

            internal static bool IsAnnotationFamilyRole(GeometryRenderRole role) =>
                role is GeometryRenderRole.AnnotationFill or GeometryRenderRole.AnnotationLine or
                    GeometryRenderRole.Fill2D or GeometryRenderRole.RasterImage or GeometryRenderRole.PdfUnderlay or
                    GeometryRenderRole.WidePolylineFill;

            private static bool IsLinePrimitive(GeometryPrimitive type) =>
                type is GeometryPrimitive.Points or GeometryPrimitive.Lines or GeometryPrimitive.LineStrip or GeometryPrimitive.LineLoop or
                        GeometryPrimitive.LinesAdjacency or GeometryPrimitive.LineStripAdjacency;
        }

        public void Dispose()
        {
            Reset();
        }

        public static void BuildCube(Scene scene)
        {
            var a = new Vec3(-1, -1, -1);
            var b = new Vec3(1, 1, 1);

            Vec3[] pos = {
                a,
                new Vec3(b.X, a.Y, a.Z),
                new Vec3(b.X, b.Y, a.Z),
                new Vec3(a.X, b.Y, a.Z),

                new Vec3(a.X, a.Y, b.Z),
                new Vec3(b.X, a.Y, b.Z),
                b,
                new Vec3(a.X, b.Y, b.Z),
            };

            Vec3[] Positions = [
                pos[0], pos[2], pos[1], pos[0], pos[3], pos[2],  //-z
                pos[4], pos[5], pos[6], pos[4], pos[6], pos[7],  // z
                pos[0], pos[4], pos[7], pos[0], pos[7], pos[3],  //-x
                pos[1], pos[2], pos[6], pos[1], pos[6], pos[5],  //+x
                pos[0], pos[5], pos[4], pos[0], pos[1], pos[5],  //-y
                pos[3], pos[7], pos[6], pos[3], pos[6], pos[2],  //+y
            ];

            Vec3[] Normals = [
                new Vec3(0, 0, -1), new Vec3(0, 0, -1), new Vec3(0, 0, -1), new Vec3(0, 0, -1), new Vec3(0, 0, -1), new Vec3(0, 0, -1),  //
                new Vec3(0, 0, 1), new Vec3(0, 0, 1), new Vec3(0, 0, 1), new Vec3(0, 0, 1), new Vec3(0, 0, 1), new Vec3(0, 0, 1),   //
                new Vec3(-1, 0, 0), new Vec3(-1, 0, 0), new Vec3(-1, 0, 0), new Vec3(-1, 0, 0), new Vec3(-1, 0, 0), new Vec3(-1, 0, 0),  //
                new Vec3(1, 0, 0), new Vec3(1, 0, 0), new Vec3(1, 0, 0), new Vec3(1, 0, 0), new Vec3(1, 0, 0), new Vec3(1, 0, 0),   //
                new Vec3(0, -1, 0), new Vec3(0, -1, 0), new Vec3(0, -1, 0), new Vec3(0, -1, 0), new Vec3(0, -1, 0), new Vec3(0, -1, 0),  //
                new Vec3(0, 1, 0), new Vec3(0, 1, 0), new Vec3(0, 1, 0), new Vec3(0, 1, 0), new Vec3(0, 1, 0), new Vec3(0, 1, 0),   //
            ];

            for (var i = 0; i < Positions.Length; i++)
                scene.Vertices.Add(new Vertex(Positions[i], Normals[i]));

            Layer layer = new Layer();
            scene.Layers.Add(layer);

            var instanceAttribute = new InstanceAttribute();
            instanceAttribute.primitiveType = (int)GeometryPrimitive.Triangles;
            scene.InstanceAttributes.Add(instanceAttribute);

            SceneGeometry mesh = new();
            mesh.vertexCount = (uint)scene.Vertices.Count;
            mesh.primitiveType = GeometryPrimitive.Triangles;
            layer.Drawables.Add(mesh);
        }
        public static void BuildTriangle(Scene scene)
        {
            scene.Vertices.Add(new Vertex(new Vec3(0f, 0f, 0f), new Vec3(0f, 0f, 1f)));
            scene.Vertices.Add(new Vertex(new Vec3(1f, 0f, 0f), new Vec3(0f, 0f, 1f)));
            scene.Vertices.Add(new Vertex(new Vec3(0f, 1f, 0f), new Vec3(0f, 0f, 1f)));

            var instanceAttribute = new InstanceAttribute();
            instanceAttribute.primitiveType = (int)GeometryPrimitive.Triangles;
            scene.InstanceAttributes.Add(instanceAttribute);

            Layer layer;
            if (scene.Layers.Count > 0)
                layer = scene.Layers[0];
            else
            {
                layer = new Layer();
                scene.Layers.Add(layer);
            }

            SceneGeometry mesh = new();
            mesh.vertexCount = 3;
            layer.Drawables.Add(mesh);
        }
        public static void BuildQuad(Scene scene)
        {
            scene.Vertices.Add(new Vertex(new Vec3(0f, 0f, 0f), new Vec3(0f, 0f, 1f)));
            scene.Vertices.Add(new Vertex(new Vec3(100f, 0f, 0f), new Vec3(0f, 0f, 1f)));
            scene.Vertices.Add(new Vertex(new Vec3(100f, 100f, 0f), new Vec3(0f, 0f, 1f)));
            scene.Vertices.Add(new Vertex(new Vec3(0f, 100f, 0f), new Vec3(0f, 0f, 1f)));

            var instanceAttribute = new InstanceAttribute();
            instanceAttribute.primitiveType = (int)GeometryPrimitive.LineLoop;
            scene.InstanceAttributes.Add(instanceAttribute);

            Layer layer;
            if (scene.Layers.Count > 0)
                layer = scene.Layers[0];
            else
            {
                layer = new Layer();
                scene.Layers.Add(layer);
            }

            //
            //{
            //    SubMesh subMesh = new SubMesh();
            //    subMesh.firstIndex = 0;
            //    subMesh.indexCount = 3;
            //    scene.SubMeshes.Add(subMesh);
            //    subMesh.firstIndex = 3;
            //    scene.SubMeshes.Add(subMesh);
            //}
            {
                SceneGeometry mesh = new();
                mesh.primitiveType = GeometryPrimitive.LineLoop;
                mesh.vertexCount = 4;

                layer.Drawables.Add(mesh);
            }
        }
        public static void BuildLine(Scene scene, Vec3 a,Vec3 b, Vec3 color)
        {
            Layer layer;
            if (scene.Layers.Count > 0)
                layer = scene.Layers[0];
            else
            {
                layer = new Layer();
                scene.Layers.Add(layer);
            }

            SceneGeometry mesh = new();
            mesh.primitiveType = GeometryPrimitive.Lines;
            mesh.vertexOffset = scene.Vertices.Count;
            mesh.firstInstance = (UInt32)scene.InstanceAttributes.Count;

            scene.Vertices.Add(new Vertex(a));
            scene.Vertices.Add(new Vertex(b));

            var instanceAttribute = new InstanceAttribute();
            instanceAttribute.Color = Common.PackUnorm4x8(color.X, color.Y, color.Z, 1f);
            instanceAttribute.primitiveType = (int)GeometryPrimitive.Lines;
            scene.InstanceAttributes.Add(instanceAttribute);

            mesh.vertexCount = 2;
            layer.Drawables.Add(mesh);
        }
        public static void BuildAxis(Scene scene)
        {
            BuildLine(scene, Vec3.Zero, new Vec3(1000, 0, 0), Vec3.UnitX);
            BuildLine(scene, Vec3.Zero, new Vec3(0, 1000, 0), Vec3.UnitY);
            BuildLine(scene, Vec3.Zero, new Vec3(0, 0, 1000), Vec3.UnitZ);
        }

        /// <summary>Three-plane wire compass with positive, color-coded XYZ axis arrows.</summary>
        public static void BuildCompass(Scene scene, float radius = 200f, int segments = 32)
        {
            scene.CompassArrowTipDistance = radius * CompassAxisArrowTipFraction;

            Layer layer;
            if (scene.Layers.Count > 0)
                layer = scene.Layers[0];
            else
            {
                layer = new Layer();
                scene.Layers.Add(layer);
            }

            void AddRing(Func<int, Vec3> pointAt)
            {
                var mesh = new SceneGeometry()
                {
                    primitiveType = GeometryPrimitive.LineLoop,
                    vertexOffset = scene.Vertices.Count,
                    firstInstance = (uint)scene.InstanceAttributes.Count,
                };
                for (var i = 0; i < segments; i++)
                    scene.Vertices.Add(new Vertex(pointAt(i)));
                mesh.vertexCount = (uint)segments;
                layer.Drawables.Add(mesh);

                scene.InstanceAttributes.Add(new InstanceAttribute
                {
                    Color = Common.PackUnorm4x8(180, 180, 220, 255),
                    primitiveType = (int)GeometryPrimitive.LineLoop,
                });
            }

            AddRing(i =>
            {
                var a = i * (MathF.PI * 2f / segments);
                return new Vec3(MathF.Cos(a) * radius, MathF.Sin(a) * radius, 0);
            });
            AddRing(i =>
            {
                var a = i * (MathF.PI * 2f / segments);
                return new Vec3(MathF.Cos(a) * radius, 0, MathF.Sin(a) * radius);
            });
            AddRing(i =>
            {
                var a = i * (MathF.PI * 2f / segments);
                return new Vec3(0, MathF.Cos(a) * radius, MathF.Sin(a) * radius);
            });

            AddAxis(Vec3.UnitX, Vec3.UnitY, Common.PackUnorm4x8(255, 0, 0, 255));
            AddAxis(Vec3.UnitY, Vec3.UnitZ, Common.PackUnorm4x8(0, 255, 0, 255));
            AddAxis(Vec3.UnitZ, Vec3.UnitX, Common.PackUnorm4x8(0, 0, 255, 255));

            void AddAxis(Vec3 direction, Vec3 wingDirection, uint color)
            {
                var axisBase = direction * (radius * CompassAxisShaftFraction);
                var arrowTip = direction * (radius * CompassAxisArrowTipFraction);
                var wingOffset = wingDirection * (radius * CompassAxisArrowWingFraction);
                var leftWing = axisBase - wingOffset;
                var rightWing = axisBase + wingOffset;

                var mesh = new SceneGeometry
                {
                    primitiveType = GeometryPrimitive.Lines,
                    vertexOffset = scene.Vertices.Count,
                    firstInstance = (uint)scene.InstanceAttributes.Count,
                    vertexCount = 6,
                };
                scene.Vertices.Add(new Vertex(Vec3.Zero));
                scene.Vertices.Add(new Vertex(axisBase));
                scene.Vertices.Add(new Vertex(leftWing));
                scene.Vertices.Add(new Vertex(arrowTip));
                scene.Vertices.Add(new Vertex(arrowTip));
                scene.Vertices.Add(new Vertex(rightWing));
                layer.Drawables.Add(mesh);
                scene.InstanceAttributes.Add(new InstanceAttribute
                {
                    Color = color,
                    primitiveType = (int)GeometryPrimitive.Lines,
                });
            }
        }

        internal const float CompassAxisShaftFraction = 0.70f;
        internal const float CompassAxisArrowTipFraction = 0.82f;
        internal const float CompassAxisArrowWingFraction = 0.05f;
        public static void BuildLineStrip(Scene scene, Vec3[] points)
        {
            //
            Layer layer;
            if (scene.Layers.Count > 0)
                layer = scene.Layers[0];
            else
            {
                layer = new Layer();
                scene.Layers.Add(layer);
            }

            SceneGeometry mesh = new();
            mesh.primitiveType = GeometryPrimitive.LineStrip;
            mesh.vertexOffset = scene.Vertices.Count;
            mesh.firstInstance = (UInt32)scene.InstanceAttributes.Count;

            foreach (var p in points)
            {
                scene.Vertices.Add(new Vertex(p));
            }

            var instanceAttribute = new InstanceAttribute();
            instanceAttribute.Color = Common.PackUnorm4x8(255, 255, 255, 255);
            instanceAttribute.primitiveType = (int)mesh.primitiveType;
            scene.InstanceAttributes.Add(instanceAttribute);

            mesh.vertexCount = (uint)points.Count();
            layer.Drawables.Add(mesh);
        }
        public static void BuildLineStrip(Scene scene, PointF[] points)
        {
            List<Vec3> points2 = [];
            foreach (var p in points)
                points2.Add(new Vec3(p.X, p.Y, 0));
            var arr = points2.ToArray();
            BuildLineStrip(scene, arr);
        }
        public static void BuildTriangles(Scene scene, float[] points)
        {
            Layer layer;
            if (scene.Layers.Count > 0)
                layer = scene.Layers[0];
            else
            {
                layer = new Layer();
                scene.Layers.Add(layer);
            }

            SceneGeometry mesh = new();
            mesh.primitiveType = GeometryPrimitive.Triangles;
            //mesh.primitiveType = GeometryPrimitive.LineStrip;
            mesh.vertexOffset = scene.Vertices.Count;
            mesh.firstInstance = (UInt32)scene.InstanceAttributes.Count;

            for (int i = 0; i < points.Count(); i += 2)
            {
                scene.Vertices.Add(new Vertex(points[i], points[i + 1], 0));
            }

            var instanceAttribute = new InstanceAttribute();
            instanceAttribute.Color = Common.PackUnorm4x8(255, 255, 255, 255);
            instanceAttribute.primitiveType = (int)mesh.primitiveType;
            scene.InstanceAttributes.Add(instanceAttribute);

            mesh.vertexCount = (uint)(scene.Vertices.Count - mesh.vertexOffset);
            layer.Drawables.Add(mesh);
        }
        public static void BuildTriangles(Scene scene, Vec2[] points)
        {
            Layer layer;
            if (scene.Layers.Count > 0)
                layer = scene.Layers[0];
            else
            {
                layer = new Layer();
                scene.Layers.Add(layer);
            }

            SceneGeometry mesh = new();
            mesh.primitiveType = GeometryPrimitive.Triangles;
            //mesh.primitiveType = GeometryPrimitive.LineStrip;
            mesh.vertexOffset = scene.Vertices.Count;
            mesh.firstInstance = (UInt32)scene.InstanceAttributes.Count;

            foreach (var p in points)
                scene.Vertices.Add(new Vertex(p.X, p.Y, 0));

            var instanceAttribute = new InstanceAttribute();
            instanceAttribute.Color = Common.PackUnorm4x8(255, 255, 255, 255);
            instanceAttribute.primitiveType = (int)mesh.primitiveType;
            scene.InstanceAttributes.Add(instanceAttribute);

            mesh.vertexCount = (uint)(scene.Vertices.Count - mesh.vertexOffset);
            layer.Drawables.Add(mesh);
        }
        public static void BuildTriangles(Scene scene, Vec3[] points, uint col)
        {
            if (scene.Layers.Count == 0)
                scene.Layers.Add(new Layer());
            BuildTriangles(scene, scene.Layers[0], points, col);
        }

        public static void BuildTriangles(Scene scene, Layer layer, Vec3[] points, uint col)
        {

            SceneGeometry mesh = new();
            mesh.primitiveType = GeometryPrimitive.Triangles;
            //mesh.primitiveType = GeometryPrimitive.LineStrip;
            mesh.vertexOffset = scene.Vertices.Count;
            mesh.firstInstance = (UInt32)scene.InstanceAttributes.Count;

            foreach (var p in points)
                scene.Vertices.Add(new Vertex(p.X, p.Y, p.Z));

            var instanceAttribute = new InstanceAttribute();
            instanceAttribute.Color = col;
            instanceAttribute.primitiveType = (int)mesh.primitiveType;
            scene.InstanceAttributes.Add(instanceAttribute);

            mesh.vertexCount = (uint)(scene.Vertices.Count - mesh.vertexOffset);
            layer.Drawables.Add(mesh);
        }
    }
}

