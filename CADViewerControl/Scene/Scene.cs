using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using System.Drawing;
using CadViewer3D.Mathematics;
using CadViewer3D;

namespace CadViewer3D.Scene
{
    internal class Scene : IDisposable
    {
        public List<Vertex> Vertices { get; set; } = [];
        public List<UInt16> Indices { get; set; } = [];
        public List<InstanceAttribute> InstanceAttributes = [];
        public List<SceneImageTexture> ImageTextures { get; } = [];

        public List<Layer> Layers { get; set; } = [];

        /// <summary>DXF $PDMODE value used by point entities in this scene.</summary>
        internal int PointDisplayMode { get; set; }

        /// <summary>DXF $PDSIZE value used by point entities in this scene.</summary>
        internal float PointDisplaySize { get; set; }

        /// <summary>DXF $FILLMODE value controlling filled 2D entities while loading.</summary>
        internal bool FillMode { get; set; } = true;

        public AABB AABB = new AABB();

        private Dictionary<string, Layer>? layerIndex;
        private SceneSpatialIndex? spatialIndex;
        private readonly Dictionary<int, SceneEntity> entitiesById = [];
        private readonly Dictionary<string, int> entityIdsByHandle = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<SceneGeometry> pickCandidates = [];
        private int nextGeometryId;
        private bool hasTransparentMaterials;
        private bool hasWipeouts;

        internal IReadOnlyDictionary<int, SceneEntity> EntityMappings => entitiesById;
        internal IEnumerable<SceneEntity> Entities => entitiesById.Values;
        internal SceneSpatialIndex? SpatialIndex => spatialIndex;
        internal bool HasInfiniteLines => Layers.Any(layer => layer.Drawables.Any(geometry => geometry.InfiniteLine.HasValue));
        internal bool HasTransparentMaterials => hasTransparentMaterials;
        internal bool HasWipeouts => hasWipeouts;
        internal int LastVisibleChunkCount { get; private set; }
        internal int LastVisibleMeshCount { get; private set; }
        internal int LastVisitedSpatialNodeCount { get; private set; }
        internal int LastSubmittedBatchCount { get; private set; }

        internal int RegisterSceneEntity(string? handle, string? entityType = null, string? layerName = null)
        {
            var id = entitiesById.Count;
            entitiesById.Add(id, new SceneEntity(
                id,
                string.IsNullOrWhiteSpace(handle) ? null : handle,
                string.IsNullOrWhiteSpace(entityType) ? null : entityType,
                string.IsNullOrWhiteSpace(layerName) ? null : layerName));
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

        internal void SetSceneEntityProperties(int id, IEnumerable<ViewerEntityProperty> properties)
        {
            if (!entitiesById.TryGetValue(id, out var entity))
                return;

            entity.Properties.Clear();
            entity.Properties.AddRange(properties);
        }

        internal bool SetEntityVisibility(int id, bool visible)
        {
            if (!entitiesById.TryGetValue(id, out var entity))
                return false;

            entity.Visible = visible;
            return entity.GeometryRanges.Count > 0;
        }

        internal bool TryPickEntity(
            Vector3 rayOrigin,
            Vector3 rayDirection,
            Func<float, float> worldToleranceAtDistance,
            out int entityId)
        {
            entityId = -1;
            if (spatialIndex == null || rayDirection.LengthSquared <= 1e-20f)
                return false;

            rayDirection.Normalize();
            spatialIndex.CollectRayCandidates(
                rayOrigin,
                rayDirection,
                bounds => worldToleranceAtDistance(MaxRayDistance(bounds, rayOrigin, rayDirection)),
                Layers,
                pickCandidates);

            var closestDistance = float.PositiveInfinity;
            foreach (var geometry in pickCandidates)
            {
                if (!EntityPicker.TryPickGeometry(
                        geometry,
                        Vertices,
                        Indices,
                        rayOrigin,
                        rayDirection,
                        worldToleranceAtDistance,
                        out var candidateEntityId,
                        out var candidateDistance))
                    continue;

                if (candidateDistance >= closestDistance ||
                    !entitiesById.TryGetValue(candidateEntityId, out var entity) ||
                    !entity.Visible)
                    continue;

                closestDistance = candidateDistance;
                entityId = candidateEntityId;
            }

            return entityId >= 0;
        }

        /// <summary>Rebuilds draw commands after entity visibility changes without rebuilding the BVH.</summary>
        internal void RebuildDrawBatches()
        {
            if (spatialIndex == null)
                return;
            spatialIndex.RebuildDrawBatches(Layers);
        }

        internal void BuildSpatialIndex()
        {
            foreach (var entity in entitiesById.Values)
            {
                entity.GeometryRanges.Clear();
                entity.AABB = new AABB();
            }

            foreach (var layer in Layers)
            foreach (var geometry in layer.Drawables)
            {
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

            spatialIndex = SceneSpatialIndex.Build(Layers);
        }

        private static void AddEntityGeometry(SceneEntity entity, EntityGeometryRange range, string layerName)
        {
            entity.GeometryRanges.Add(range);
            var entityBounds = entity.AABB;
            entityBounds.Merge(range.Bounds);
            entity.AABB = entityBounds;
            entity.LayerName ??= layerName;
        }

        private static float MaxRayDistance(AABB bounds, Vector3 rayOrigin, Vector3 rayDirection)
        {
            var maxDistance = 0f;
            for (var corner = 0; corner < 8; corner++)
            {
                var point = new Vector3(
                    (corner & 1) == 0 ? bounds.Min.X : bounds.Max.X,
                    (corner & 2) == 0 ? bounds.Min.Y : bounds.Max.Y,
                    (corner & 4) == 0 ? bounds.Min.Z : bounds.Max.Z);
                maxDistance = Math.Max(maxDistance, Vector3.Dot(point - rayOrigin, rayDirection));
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
            layerIndex = null;
            AABB.Reset();
            entitiesById.Clear();
            entityIdsByHandle.Clear();
            nextGeometryId = 0;
            LastVisibleChunkCount = 0;
            LastVisibleMeshCount = 0;
            LastVisitedSpatialNodeCount = 0;
            LastSubmittedBatchCount = 0;
            hasTransparentMaterials = false;
            hasWipeouts = false;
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
        public void UpdateAABB()
        {
            AABB.Reset();
            foreach (var layer in Layers)
            {
                layer.AABB.Reset();
                foreach (var geometry in layer.Drawables)
                {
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

        private static bool IsTriangleMesh(PrimitiveType type) =>
            type is PrimitiveType.Triangles or PrimitiveType.TriangleStrip or PrimitiveType.TriangleFan;

        private bool NeedsMeshEdgeRebuild()
        {
            foreach (var layer in Layers)
            foreach (var geometry in layer.Drawables)
            {
                if (geometry.RenderState.EdgePolicy == GeometryEdgePolicy.Suppress ||
                    geometry.RenderState.IsAnnotationFill || geometry.RenderState.IsWipeout)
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
                UpdateAABB();
                MeshEdgeBuilder.BuildAll(this);
                BuildSpatialIndex();
            }
        }

        internal void RefreshRenderFeatureFlags()
        {
            hasTransparentMaterials = false;
            hasWipeouts = false;
            foreach (var geometry in Layers.SelectMany(layer => layer.Drawables))
            {
                hasTransparentMaterials |= geometry.RenderState.MaterialHasTransparency;
                hasWipeouts |= geometry.RenderState.IsWipeout;
                if (hasTransparentMaterials && hasWipeouts)
                    break;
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

        /// <summary>Updates the two vertices used to represent each infinite DXF line in the current view.</summary>
        internal void UpdateInfiniteLineGeometry(ViewFrustum frustum, List<SceneGeometry> changedGeometry)
        {
            changedGeometry.Clear();
            if (!frustum.IsValid)
                return;

            foreach (var layer in Layers)
            foreach (var geometry in layer.Drawables)
            {
                if (geometry.InfiniteLine is not { } infiniteLine || geometry.vertexCount < 2 || geometry.vertexOffset < 0 ||
                    geometry.vertexOffset + 1 >= Vertices.Count)
                    continue;

                var visible = frustum.ClipLine(
                        infiniteLine.Origin,
                        infiniteLine.Direction,
                        infiniteLine.BothDirections,
                        out var start,
                        out var end);
                if (!visible)
                    start = end = infiniteLine.Origin;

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
            }
        }

        /// <summary>Selects which spatial batches participate in a render pass.</summary>
        internal readonly struct SceneDrawFilter
        {
            public bool IncludeSolidFaces { get; init; }
            public bool IncludeNativeLines { get; init; }
            public bool IncludeMeshEdges { get; init; }
            public bool ExcludeFace3DFill { get; init; }
            public bool ExcludeSurfaceMeshFill { get; init; }
            public bool ExcludeMaterialFaces { get; init; }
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
                if (ExcludeMaterialFaces && batch.Key.RenderKey.HasMaterial)
                    return false;
                if (WipeoutFilter is bool wipeoutOnly && (role == GeometryRenderRole.Wipeout) != wipeoutOnly)
                    return false;

                // The 3DFACE perimeter is separate native line geometry, so filtering affects only its fill.
                if (ExcludeFace3DFill && role == GeometryRenderRole.Face3DFill)
                    return false;
                if (ExcludeSurfaceMeshFill && role == GeometryRenderRole.SurfaceMeshFill)
                    return false;

                if (batch.Key.Kind == DrawBatchKind.MeshEdges)
                    return IncludeMeshEdges;

                if (role == GeometryRenderRole.SurfaceMeshEdge)
                    return IncludeMeshEdges;

                if (IsLinePrimitive(batch.Key.PrimitiveType))
                    return IncludeNativeLines;

                if (role == GeometryRenderRole.AnnotationFill)
                    return IncludeSolidFaces || IncludeFilledAnnotations;

                return IncludeSolidFaces;
            }

            private static bool IsLinePrimitive(PrimitiveType type) =>
                type is PrimitiveType.Points or PrimitiveType.Lines or PrimitiveType.LineStrip or PrimitiveType.LineLoop or
                        PrimitiveType.LinesAdjacency or PrimitiveType.LineStripAdjacency;
        }

        public void Dispose()
        {
            Reset();
        }

        public static void BuildCube(Scene scene)
        {
            Vector3 a = (-1, -1, -1);
            Vector3 b = (1, 1, 1);

            Vector3[] pos = {
                a,
                (b.X, a.Y, a.Z),
                (b.X, b.Y, a.Z),
                (a.X, b.Y, a.Z),

                (a.X, a.Y, b.Z),
                (b.X, a.Y, b.Z),
                b,
                (a.X, b.Y, b.Z),
            };

            Vector3[] Positions = [
                pos[0], pos[2], pos[1], pos[0], pos[3], pos[2],  //-z
                pos[4], pos[5], pos[6], pos[4], pos[6], pos[7],  // z
                pos[0], pos[4], pos[7], pos[0], pos[7], pos[3],  //-x
                pos[1], pos[2], pos[6], pos[1], pos[6], pos[5],  //+x
                pos[0], pos[5], pos[4], pos[0], pos[1], pos[5],  //-y
                pos[3], pos[7], pos[6], pos[3], pos[6], pos[2],  //+y
            ];

            Vector3[] Normals = [
                (0, 0, -1), (0, 0, -1), (0, 0, -1), (0, 0, -1), (0, 0, -1), (0, 0, -1),  //
                (0, 0, 1), (0, 0, 1), (0, 0, 1), (0, 0, 1), (0, 0, 1), (0, 0, 1),   //
                (-1, 0, 0), (-1, 0, 0), (-1, 0, 0), (-1, 0, 0), (-1, 0, 0), (-1, 0, 0),  //
                (1, 0, 0), (1, 0, 0), (1, 0, 0), (1, 0, 0), (1, 0, 0), (1, 0, 0),   //
                (0, -1, 0), (0, -1, 0), (0, -1, 0), (0, -1, 0), (0, -1, 0), (0, -1, 0),  //
                (0, 1, 0), (0, 1, 0), (0, 1, 0), (0, 1, 0), (0, 1, 0), (0, 1, 0),   //
            ];

            for (var i = 0; i < Positions.Length; i++)
                scene.Vertices.Add(new Vertex(Positions[i], Normals[i]));

            Layer layer = new Layer();
            scene.Layers.Add(layer);

            var instanceAttribute = new InstanceAttribute();
            instanceAttribute.primitiveType = (int)PrimitiveType.Triangles;
            scene.InstanceAttributes.Add(instanceAttribute);

            SceneGeometry mesh = new();
            mesh.vertexCount = (uint)scene.Vertices.Count;
            mesh.primitiveType = PrimitiveType.Triangles;
            layer.Drawables.Add(mesh);
        }
        public static void BuildTriangle(Scene scene)
        {
            scene.Vertices.Add(new Vertex(new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, 1f)));
            scene.Vertices.Add(new Vertex(new Vector3(1f, 0f, 0f), new Vector3(0f, 0f, 1f)));
            scene.Vertices.Add(new Vertex(new Vector3(0f, 1f, 0f), new Vector3(0f, 0f, 1f)));

            var instanceAttribute = new InstanceAttribute();
            instanceAttribute.primitiveType = (int)PrimitiveType.Triangles;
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
            scene.Vertices.Add(new Vertex(new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, 1f)));
            scene.Vertices.Add(new Vertex(new Vector3(100f, 0f, 0f), new Vector3(0f, 0f, 1f)));
            scene.Vertices.Add(new Vertex(new Vector3(100f, 100f, 0f), new Vector3(0f, 0f, 1f)));
            scene.Vertices.Add(new Vertex(new Vector3(0f, 100f, 0f), new Vector3(0f, 0f, 1f)));

            var instanceAttribute = new InstanceAttribute();
            instanceAttribute.primitiveType = (int)PrimitiveType.LineLoop;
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
                mesh.primitiveType = PrimitiveType.LineLoop;
                mesh.vertexCount = 4;

                layer.Drawables.Add(mesh);
            }
        }
        public static void BuildLine(Scene scene, Vector3 a,Vector3 b, Vector3 color)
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
            mesh.primitiveType = PrimitiveType.Lines;
            mesh.vertexOffset = scene.Vertices.Count;
            mesh.firstInstance = (UInt32)scene.InstanceAttributes.Count;

            scene.Vertices.Add(new Vertex(a));
            scene.Vertices.Add(new Vertex(b));

            var instanceAttribute = new InstanceAttribute();
            instanceAttribute.Color = Common.PackUnorm4x8(color.X, color.Y, color.Z, 1f);
            instanceAttribute.primitiveType = (int)PrimitiveType.Lines;
            scene.InstanceAttributes.Add(instanceAttribute);

            mesh.vertexCount = 2;
            layer.Drawables.Add(mesh);
        }
        public static void BuildAxis(Scene scene)
        {
            BuildLine(scene, (0, 0, 0), (1000, 0, 0), (1, 0, 0));
            BuildLine(scene, (0, 0, 0), (0, 1000, 0), (0, 1, 0));
            BuildLine(scene, (0, 0, 0), (0, 0, 1000), (0, 0, 1));
        }

        /// <summary>Wire-sphere compass glyph around the origin (AutoCAD COMPASS).</summary>
        public static void BuildCompass(Scene scene, float radius = 200f, int segments = 32)
        {
            Layer layer;
            if (scene.Layers.Count > 0)
                layer = scene.Layers[0];
            else
            {
                layer = new Layer();
                scene.Layers.Add(layer);
            }

            void AddRing(Func<int, Vector3> pointAt)
            {
                var mesh = new SceneGeometry()
                {
                    primitiveType = PrimitiveType.LineLoop,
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
                    primitiveType = (int)PrimitiveType.LineLoop,
                });
            }

            AddRing(i =>
            {
                var a = i * (MathF.PI * 2f / segments);
                return new Vector3(MathF.Cos(a) * radius, MathF.Sin(a) * radius, 0);
            });
            AddRing(i =>
            {
                var a = i * (MathF.PI * 2f / segments);
                return new Vector3(MathF.Cos(a) * radius, 0, MathF.Sin(a) * radius);
            });
            AddRing(i =>
            {
                var a = i * (MathF.PI * 2f / segments);
                return new Vector3(0, MathF.Cos(a) * radius, MathF.Sin(a) * radius);
            });
        }
        public static void BuildLineStrip(Scene scene, Vector3[] points)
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
            mesh.primitiveType = PrimitiveType.LineStrip;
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
            List<Vector3> points2 = [];
            foreach (var p in points)
                points2.Add(new Vector3(p.X, p.Y, 0));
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
            mesh.primitiveType = PrimitiveType.Triangles;
            //mesh.primitiveType = PrimitiveType.LineStrip;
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
        public static void BuildTriangles(Scene scene, Vector2[] points)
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
            mesh.primitiveType = PrimitiveType.Triangles;
            //mesh.primitiveType = PrimitiveType.LineStrip;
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
        public static void BuildTriangles(Scene scene, Vector3[] points, uint col)
        {
            if (scene.Layers.Count == 0)
                scene.Layers.Add(new Layer());
            BuildTriangles(scene, scene.Layers[0], points, col);
        }

        public static void BuildTriangles(Scene scene, Layer layer, Vector3[] points, uint col)
        {

            SceneGeometry mesh = new();
            mesh.primitiveType = PrimitiveType.Triangles;
            //mesh.primitiveType = PrimitiveType.LineStrip;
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

