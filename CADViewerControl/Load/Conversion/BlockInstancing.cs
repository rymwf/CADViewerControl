// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Drawing;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Header;
using ACadSharp.Tables;
using CSMath;
using CSMath.Extensions;
using CadViewer3D.Mathematics;
using CadViewer3D.Scene;
using SceneGraph = CadViewer3D.Scene.Scene;
using ViewerLayer = CadViewer3D.Scene.Layer;
using ViewerMesh = CadViewer3D.Scene.SceneGeometry;
using ViewerVertex = CadViewer3D.Scene.Vertex;
using ViewerInstanceAttribute = CadViewer3D.Scene.InstanceAttribute;
using CadViewer3D;

namespace CadViewer3D.Load
{
    internal static class BlockInstancing
    {
        private const double Epsilon = 1e-8;

        internal static bool ConvertInsert(SceneGraph scene, Insert insert,
            Entity sourceEntity,
            LoadContext context)
        {
            if (insert.Block == null)
                return false;

            if (insert.ColumnCount == 0 || insert.RowCount == 0)
            {
                GeometryWriter.AddIssue(
                    context,
                    sourceEntity,
                    insert,
                    DxfLoadIssueKind.ConversionFailed,
                    $"INSERT array row and column counts must be positive (rows={insert.RowCount}, columns={insert.ColumnCount}).");
                return false;
            }

            // Attribute text still goes through explode until attribute baking is implemented.
            if (insert.Attributes.Count > 0 || insert.Block.AttributeDefinitions.Any())
            {
                context.InsertExplodeFallbacks++;
                return AddInsertByExplode(scene, insert, sourceEntity, context);
            }

            var instanceStarted = false;
            try
            {
                var template = GetOrBuildBlockTemplate(insert.Block, context);
                if (template.RequiresExplode)
                {
                    context.InsertExplodeFallbacks++;
                    return AddInsertByExplode(scene, insert, sourceEntity, context);
                }

                context.InsertTemplateInstantiations++;
                var loaded = false;
                for (var row = 0; row < insert.RowCount; row++)
                {
                    for (var column = 0; column < insert.ColumnCount; column++)
                    {
                        context.Cancellation.ThrowIfCancellationRequested();
                        instanceStarted = true;
                        loaded |= InstantiateBlockTemplate(scene, template, insert, sourceEntity, row, column, context);
                    }
                }
                return loaded;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                // The outer entity conversion owns rollback once a cell has started mutating the scene.
                if (instanceStarted)
                    throw;

                System.Diagnostics.Trace.WriteLine($"Block template path failed for '{insert.Block.Name}', falling back to Explode: {exception.Message}");
                context.InsertExplodeFallbacks++;
                return AddInsertByExplode(scene, insert, sourceEntity, context);
            }
        }

        private static bool AddInsertByExplode(
            SceneGraph scene,
            Insert insert,
            Entity sourceEntity,
            LoadContext context)
        {
            var loaded = false;
            var omittedHiddenAttribute = false;
            var parentDrawOrderPath = context.CurrentDrawOrderPath;
            // Keep the phase and spacing in block coordinates even when siblings require Explode.
            BlockTemplate? hatchTemplate = null;
            if (context.FillMode && insert.Block.Entities.Any(entity =>
                    entity is Hatch { IsSolid: false, GradientColor.Enabled: false }))
            {
                // Keep slots for siblings so the template and exploded geometry share draw order.
                var hatches = insert.Block.Entities
                    .Select(entity => entity is Hatch { IsSolid: false, GradientColor.Enabled: false } ? entity : null)
                    .ToArray();
                hatchTemplate = BakeBlockGeometry(hatches, context);
            }

            try
            {
                for (var row = 0; row < insert.RowCount; row++)
                {
                    for (var column = 0; column < insert.ColumnCount; column++)
                    {
                        context.Cancellation.ThrowIfCancellationRequested();
                        var cellInsert = (Insert)insert.Clone();
                        var baseTransform = insert.GetTransform();
                        var arrayOffset = GetInsertArrayOffset(insert, baseTransform, row, column);
                        cellInsert.InsertPoint += arrayOffset;
                        cellInsert.RowCount = 1;
                        cellInsert.ColumnCount = 1;
                        var blockEntities = cellInsert.Block.Entities.ToArray();
                        var cellMatrix = cellInsert.GetTransform().Matrix;
                        var explodedEntities = cellInsert.Explode().ToArray();
                        var attachedAttributeTags = new HashSet<string>(
                            cellInsert.Attributes
                                .Select(attribute => attribute.Tag)
                                .Where(tag => !string.IsNullOrEmpty(tag)),
                            StringComparer.OrdinalIgnoreCase);

                        var cellOrder = row * insert.ColumnCount + column;
                        if (hatchTemplate != null)
                        {
                            context.CurrentDrawOrderPath = parentDrawOrderPath;
                            loaded |= InstantiateBlockTemplate(scene, hatchTemplate, insert, sourceEntity, row, column, context);
                        }

                        for (var explodedIndex = 0; explodedIndex < explodedEntities.Length; explodedIndex++)
                        {
                            var exploded = explodedEntities[explodedIndex];
                            if (exploded is CadWipeoutBase explodedWipeout &&
                                explodedIndex < blockEntities.Length &&
                                blockEntities[explodedIndex] is CadWipeoutBase sourceWipeout)
                            {
                                // ACadSharp's CadWipeoutBase.ApplyTransform translates UVector/VVector as points
                                // instead of direction vectors. Re-apply only the linear part of CSMath.Matrix4
                                // (which stores basis rows in M00..M22 and translation in M30..M32).
                                explodedWipeout.UVector = TransformLinearVector(cellMatrix, sourceWipeout.UVector).RoundZero();
                                explodedWipeout.VVector = TransformLinearVector(cellMatrix, sourceWipeout.VVector).RoundZero();
                            }

                            if (exploded is AttributeDefinition definition)
                            {
                                // Non-constant ATTDEF is block metadata; its instantiated ATTRIB is rendered below.
                                // Constant ATTDEF (DXF group 70 bit 2) has no per-insert ATTRIB in DXF and renders
                                // its default value directly unless an explicit ATTRIB with the same tag exists.
                                if (!definition.Flags.HasFlag(AttributeFlags.Constant) ||
                                    attachedAttributeTags.Contains(definition.Tag))
                                {
                                    continue;
                                }

                                if (!IsAttributeVisible(definition.Flags, context.AttributeVisibility))
                                {
                                    omittedHiddenAttribute = true;
                                    continue;
                                }

                                context.CurrentDrawOrderPath = parentDrawOrderPath?.Append(cellOrder).Append(explodedIndex);
                                var constantText = TextEntityConverter.CreateConstantAttributeText(definition);
                                loaded |= DXFLoader.ConvertNestedEntity(scene, PlaceOnInsertLayer(constantText, insert), sourceEntity, context);
                                continue;
                            }

                            if (hatchTemplate != null && exploded is Hatch { IsSolid: false, GradientColor.Enabled: false })
                                continue;

                            context.CurrentDrawOrderPath = parentDrawOrderPath?.Append(cellOrder).Append(explodedIndex);
                            var entity = PlaceOnInsertLayer(exploded, insert);

                            if (entity is Insert nestedInsert)
                            {
                                loaded |= DXFLoader.ConvertNestedEntity(scene, nestedInsert, sourceEntity, context);
                                continue;
                            }

                            loaded |= DXFLoader.ConvertNestedEntity(scene, entity, sourceEntity, context);
                        }

                        for (var attributeIndex = 0; attributeIndex < cellInsert.Attributes.Count; attributeIndex++)
                        {
                            var attribute = cellInsert.Attributes[attributeIndex];
                            if (!IsAttributeVisible(attribute.Flags, context.AttributeVisibility))
                            {
                                omittedHiddenAttribute = true;
                                continue;
                            }

                            RestoreAttributeAlignmentFromDefinition(cellInsert, attribute);
                            TranslateAttributeByWorldOffset(attribute, arrayOffset);
                            context.CurrentDrawOrderPath = parentDrawOrderPath?.Append(cellOrder).Append(explodedEntities.Length + attributeIndex);
                            loaded |= DXFLoader.ConvertNestedEntity(scene, PlaceOnInsertLayer(attribute, insert), sourceEntity, context);
                        }
                    }
                }
            }
            finally
            {
                context.CurrentDrawOrderPath = parentDrawOrderPath;
            }
            return loaded || omittedHiddenAttribute;
        }

        private static bool IsAttributeVisible(AttributeFlags flags, AttributeVisibilityMode mode) =>
            mode switch
            {
                AttributeVisibilityMode.None => false,
                AttributeVisibilityMode.All => true,
                _ => !flags.HasFlag(AttributeFlags.Hidden)
            };

        private static void TranslateAttributeByWorldOffset(AttributeEntity attribute, XYZ worldOffset)
        {
            var ocsOffset = DxfGeometryTransform.WorldToOcs(worldOffset, attribute.Normal);
            attribute.InsertPoint += ocsOffset;
            if (attribute.HorizontalAlignment != TextHorizontalAlignment.Left ||
                attribute.VerticalAlignment != TextVerticalAlignmentType.Baseline)
            {
                attribute.AlignmentPoint += ocsOffset;
            }
        }

        private static void RestoreAttributeAlignmentFromDefinition(Insert insert, AttributeEntity attribute)
        {
            if (TextPathGeometry.HasAlignmentPoint(attribute) ||
                attribute.HorizontalAlignment is not (TextHorizontalAlignment.Aligned or TextHorizontalAlignment.Fit))
            {
                return;
            }

            var definition = insert.Block.AttributeDefinitions.FirstOrDefault(item =>
                string.Equals(item.Tag, attribute.Tag, StringComparison.OrdinalIgnoreCase));
            if (definition == null || !TextPathGeometry.HasAlignmentPoint(definition))
                return;

            // ATTRIB may omit group 11 even when its ATTDEF provides the aligned pen span.
            var transform = insert.GetTransform();
            var definitionStart = DxfGeometryTransform.OcsToWorld(definition.InsertPoint, definition.Normal);
            var definitionEnd = DxfGeometryTransform.OcsToWorld(definition.AlignmentPoint, definition.Normal);
            var direction = transform.ApplyTransform(definitionEnd) - transform.ApplyTransform(definitionStart);
            attribute.AlignmentPoint = attribute.InsertPoint + direction;
        }

        private static Entity PlaceOnInsertLayer(Entity entity, Insert insert)
        {
            if (!StyleResolver.IsLayerZero(entity.Layer?.Name))
                return entity;

            var target = insert.Layer;
            if (target == null || StyleResolver.IsLayerZero(target.Name))
                return entity;

            // Explode is expected to return clones. Copy first if this entity is still owned by the block.
            var placed = entity.Owner == null ? entity : (Entity)entity.Clone();
            placed.Layer = target;
            return placed;
        }

        private static BlockTemplate GetOrBuildBlockTemplate(BlockRecord block, LoadContext context)
        {
            if (context.BlockTemplates.TryGetValue(block.Name, out var cached))
                return cached;

            if (!context.BlockTemplatesInProgress.Add(block.Name))
                throw new InvalidOperationException($"Block '{block.Name}' contains a cyclic insert reference.");

            try
            {
                var template = BuildBlockTemplate(block, context);
                context.BlockTemplates[block.Name] = template;
                return template;
            }
            finally
            {
                context.BlockTemplatesInProgress.Remove(block.Name);
            }
        }

        private static BlockTemplate BuildBlockTemplate(BlockRecord block, LoadContext context) =>
            BakeBlockGeometry(GetBlockEntitiesInDrawOrder(block), context);

        private static BlockTemplate BakeBlockGeometry(Entity?[] orderedEntities, LoadContext context)
        {
            var bakeScene = new SceneGraph
            {
                FillMode = context.FillMode,
                GlobalLineTypeScale = context.GlobalLineTypeScale
            };
            var bakeIssues = new List<DxfLoadIssue>();
            // Nested inserts reuse the parent cache so each block definition is baked once.
            var bakeContext = new LoadContext(
                context.BaseDirectory,
                bakeIssues,
                context.HatchPatterns,
                context.Fonts,
                context.Cancellation,
                context.BlockTemplates,
                context.BlockTemplatesInProgress,
                context.XClipFilters,
                context.GradientShiftOptions,
                context.ShapeFiles,
                context.MaxHatchPatternSegments);
            bakeContext.FillMode = context.FillMode;
            bakeContext.DisplayWipeoutFrames = context.DisplayWipeoutFrames;
            bakeContext.DisplayImageFrames = context.DisplayImageFrames;
            bakeContext.DisplayXClipFrames = context.DisplayXClipFrames;
            bakeContext.GlobalLineTypeScale = context.GlobalLineTypeScale;
            bakeContext.AttributeVisibility = context.AttributeVisibility;
            bakeContext.CaptureBlockStyleInheritance = true;
            bakeContext.MTextLinkedColumns = MTextEntityConverter.BuildLinkedColumnIndex(orderedEntities);

            // Share document layers by name; bake scene creates layers on demand via GetLayer.
            for (var entityIndex = 0; entityIndex < orderedEntities.Length; entityIndex++)
            {
                context.Cancellation.ThrowIfCancellationRequested();
                var entity = orderedEntities[entityIndex];
                if (entity == null)
                    continue;
                bakeContext.CurrentSceneEntityId = -1;
                bakeContext.CurrentEntityHandle = null;
                bakeContext.CurrentDrawOrderPath = new EntityDrawOrderKey(entityIndex);
                bakeContext.CurrentBlockStyleInheritance = BlockStyleInheritance.FromEntity(entity);
                DXFLoader.ConvertNestedEntity(bakeScene, entity, entity, bakeContext);
            }

            // Embedded images keep complex texture ownership across nested bakes; use Explode for those blocks.
            if (bakeScene.ImageTextures.Count > 0)
            {
                bakeScene.ImageTextures.Clear();
                bakeScene.Dispose();
                return new BlockTemplate { RequiresExplode = true };
            }

            if (bakeScene.Layers.SelectMany(layer => layer.Drawables)
                .Any(geometry => geometry.RenderState.MaterialIsByBlock ||
                                 geometry.RenderState.HasMaterial && geometry.RenderState.MaterialFollowsLayer))
            {
                bakeScene.Dispose();
                return new BlockTemplate { RequiresExplode = true };
            }

            var template = new BlockTemplate();
            template.Issues.AddRange(bakeIssues);
            template.Lights.AddRange(bakeScene.Lighting.Lights);

            foreach (var layer in bakeScene.Layers)
            {
                foreach (var mesh in layer.Drawables)
                {
                    var instance = bakeScene.InstanceAttributes[(int)mesh.firstInstance];
                    var vertices = new List<ViewerVertex>((int)mesh.vertexCount);
                    for (var i = 0; i < mesh.vertexCount; i++)
                        vertices.Add(bakeScene.Vertices[mesh.vertexOffset + i]);

                    var indices = new List<ushort>((int)mesh.indexCount);
                    for (var i = 0; i < mesh.indexCount; i++)
                        indices.Add(bakeScene.Indices[(int)mesh.firstIndex + i]);

                    var deferred = bakeContext.DeferredBlockLinetypeByGeometry.TryGetValue(mesh, out var deferredPath)
                        ? deferredPath
                        : (DeferredBlockLinetypePath?)null;
                    template.GeometryPieces.Add(new BlockGeometryPiece
                    {
                        LayerName = layer.Name,
                        PrimitiveType = mesh.primitiveType,
                        RenderState = mesh.RenderState.Clone(),
                        StyleInheritance = bakeContext.BlockStyleByGeometry[mesh],
                        Vertices = vertices,
                        Indices = indices,
                        Color = instance.Color,
                        LineWidth = instance.LineWidth,
                        DrawOrderKey = mesh.DrawOrderKey,
                        IsPlanar2D = mesh.IsPlanar2D,
                        ExplicitEdgeIndices = mesh.ExplicitEdgeIndices is null ? null : new List<ushort>(mesh.ExplicitEdgeIndices),
                        HasExplicitEdgeTopology = mesh.HasExplicitEdgeTopology,
                        SurfaceFaces = mesh.SurfaceFaces?.Clone(),
                        IsDeferredLinetypePath = deferred.HasValue,
                        LineTypeScale = deferred?.LineTypeScale ?? 1.0,
                        EntityNormal = deferred?.EntityNormal ?? XYZ.AxisZ,
                        WidePolyline = deferred?.WidePolyline,
                    });
                }
            }

            foreach (var pending in bakeContext.PendingInfiniteLines)
            {
                template.InfiniteLines.Add(new BlockInfiniteLine
                {
                    LayerName = pending.Layer.Name,
                    Origin = pending.Origin,
                    Direction = pending.Direction,
                    BothDirections = pending.BothDirections,
                    StyleInheritance = pending.StyleInheritance ?? BlockStyleInheritance.FromEntity(
                        pending.Source,
                        hasColorOverride: pending.ColorOverride.HasValue,
                        hasLineWidthOverride: pending.LineWidthOverride.HasValue),
                    ResolvedColor = pending.ColorOverride,
                    ResolvedLineWidth = pending.LineWidthOverride,
                    ResolvedLineType = pending.LineTypeOverride,
                    StyleSource = pending.Source,
                    LineTypeScale = pending.LineTypeScale,
                    PatternScale = pending.PatternScale
                });
            }

            bakeScene.Dispose();
            return template;
        }

        internal static Entity[] GetBlockEntitiesInDrawOrder(
            BlockRecord block,
            bool excludeAttributeDefinitions = true)
        {
            var entities = block.Entities
                .Where(entity => (entity is not AttributeDefinition || !excludeAttributeDefinitions) &&
                                 entity is not AttributeEntity and not Seqend)
                .Select((entity, index) => (entity, index));

            // SORTENTS flags no longer control display order. A readable SORTENTSTABLE
            // is the explicit draw-order source; without one, retain record order.
            var sortEntitiesTable = block.SortEntitiesTable;
            if (sortEntitiesTable == null)
                return entities.Select(item => item.entity).ToArray();

            return entities
                .Select(item =>
                {
                    var sortHandle = sortEntitiesTable.GetSorterHandle(item.entity);
                    return (item.entity, item.index, sortHandle: sortHandle == 0 ? ulong.MaxValue : sortHandle);
                })
                .OrderBy(item => item.sortHandle)
                .ThenBy(item => item.index)
                .Select(item => item.entity)
                .ToArray();
        }

        private static bool InstantiateBlockTemplate(
            SceneGraph scene,
            BlockTemplate template,
            Insert insert,
            Entity sourceEntity,
            int rowIndex,
            int columnIndex,
            LoadContext context)
        {
            foreach (var issue in template.Issues)
            {
                context.Issues.Add(new DxfLoadIssue(
                    issue.EntityType,
                    GeometryWriter.HandleOf(sourceEntity) ?? issue.EntityHandle,
                    issue.Kind,
                    issue.Message));
            }

            var transform = insert.GetTransform();
            // MINSERT spacing is in block coordinates and follows the same transform as the block geometry.
            var arrayOffset = GetInsertArrayOffset(insert, transform, rowIndex, columnIndex);
            var clipFilter = context.XClipFilters.TryGetValue(GeometryWriter.HandleOf(insert) ?? string.Empty, out var xclip) && xclip.Enabled
                ? xclip
                : null;
            var clipBoundary = clipFilter is null
                ? null
                : clipFilter.Boundary.Select(point => new Vec2((float)point.X, (float)point.Y)).ToArray();
            var excludedBoundary = clipFilter?.ExcludedBoundary is { } excluded
                ? excluded.Select(point => new Vec2((float)point.X, (float)point.Y)).ToArray()
                : null;

            var loaded = false;
            var cellOrder = rowIndex * insert.ColumnCount + columnIndex;
            foreach (var light in template.Lights)
            {
                var position = TransformPoint(transform, arrayOffset, new XYZ(light.Position.X, light.Position.Y, light.Position.Z));
                var target = TransformPoint(transform, arrayOffset, new XYZ(light.Target.X, light.Target.Y, light.Target.Z));
                scene.Lighting.Lights.Add(light with
                {
                    Position = new Vec3((float)position.X, (float)position.Y, (float)position.Z),
                    Target = new Vec3((float)target.X, (float)target.Y, (float)target.Z)
                });
                loaded = true;
            }

            foreach (var piece in template.GeometryPieces)
            {
                var resolveByBlockAtThisInsert = piece.StyleInheritance.LineTypeIsByBlock &&
                                                !StyleResolver.IsByBlockLineType(insert.LineType);
                var shouldRetessellate = (!context.CaptureBlockStyleInheritance || resolveByBlockAtThisInsert) &&
                                          LinetypeApplier.NeedsInheritedBlockLinetypeRetessellation(piece);
                var primitiveType = piece.PrimitiveType;
                var vertices = piece.Vertices;
                var indices = piece.Indices;
                if (clipBoundary is not null && !(shouldRetessellate && piece.WidePolyline is not null))
                {
                    var clipped = ClipBlockMesh(piece, clipBoundary, excludedBoundary);
                    primitiveType = clipped.PrimitiveType;
                    vertices = clipped.Vertices;
                    indices = clipped.Indices;
                    if (vertices.Count == 0 && !(shouldRetessellate && piece.WidePolyline is not null))
                        continue;
                }

                var layerName = StyleResolver.EffectiveBlockLayerName(piece.LayerName, insert);
                var adoptsLayer = StyleResolver.AdoptsInsertLayer(piece.LayerName, layerName);
                var layer = GeometryWriter.GetLayer(scene, layerName);
                var color = piece.StyleInheritance.ColorIsByBlock
                    ? StyleResolver.GetColor(insert.Color, insert.Layer, insert.Transparency)
                    : adoptsLayer && piece.StyleInheritance.ColorIsByLayer
                        ? StyleResolver.InheritByLayerColor(piece.Color, piece.StyleInheritance.TransparencyFollowsLayer, insert.Layer)
                        : piece.Color;
                var lineWidth = piece.StyleInheritance.LineWidthIsByBlock
                    ? StyleResolver.GetLineWidth(insert.LineWeight, insert.Layer)
                    : adoptsLayer && piece.StyleInheritance.LineWidthIsByLayer
                        ? StyleResolver.GetLineWidth(LineWeightType.ByLayer, insert.Layer)
                        : piece.LineWidth;
                var styleInheritance = piece.StyleInheritance.ResolveLayerAdoption(adoptsLayer);
                EntityDrawOrderKey? drawOrderKey = context.CurrentDrawOrderPath is { } parentOrder && piece.DrawOrderKey is { } pieceOrder
                    ? parentOrder.Append(cellOrder).Append(pieceOrder)
                    : null;

                // ByBlock / layer-0 ByLayer keep a continuous bake path; retessellate with the
                // inherited custom LTYPE in block space, then apply the INSERT transform (so scale
                // matches explicit block-local patterning).
                // Nested bake: keep deferring while the INSERT itself is ByBlock (walk outward).
                // A concrete or ByLayer INSERT is the nearest style stop and retessellates here so
                // an outer INSERT cannot override it (AutoCAD ByBlock → immediate block reference).
                if (shouldRetessellate &&
                    TryAddInheritedBlockLinetypeGeometry(
                        scene,
                        layer,
                        piece,
                        vertices,
                        insert,
                        transform,
                        arrayOffset,
                        color,
                        lineWidth,
                        styleInheritance,
                        drawOrderKey,
                        context,
                        clipBoundary,
                        excludedBoundary))
                {
                    loaded = true;
                    continue;
                }

                var renderState = piece.RenderState.Clone();
                renderState.AssignedLineType = piece.StyleInheritance.LineTypeIsByBlock
                    ? StyleResolver.MapLineType(insert.LineType)
                    : piece.RenderState.AssignedLineType;
                if (insert is TableEntity &&
                    primitiveType is GeometryPrimitive.Lines or GeometryPrimitive.LineStrip or GeometryPrimitive.LineLoop)
                {
                    // ACAD_TABLE cached block linework is annotation geometry: Sketchy and other
                    // visual style edge effects keep table borders/grid stable in AutoCAD.
                    renderState.Role = GeometryRenderRole.AnnotationLine;
                }
                var geometry = new ViewerMesh()
                {
                    vertexOffset = scene.Vertices.Count,
                    firstIndex = (uint)scene.Indices.Count,
                    primitiveType = primitiveType,
                    firstInstance = (uint)scene.InstanceAttributes.Count,
                    RenderState = renderState,
                    ExplicitEdgeIndices = piece.ExplicitEdgeIndices is null ? null : new List<ushort>(piece.ExplicitEdgeIndices),
                    HasExplicitEdgeTopology = piece.HasExplicitEdgeTopology,
                    SurfaceFaces = clipBoundary is null ? piece.SurfaceFaces?.Clone() : null,
                    DrawOrderKey = drawOrderKey,
                    IsPlanar2D = piece.IsPlanar2D,
                };
                layer.Drawables.Add(geometry);
                if (context.CaptureBlockStyleInheritance)
                {
                    context.BlockStyleByGeometry[geometry] = styleInheritance;
                    // Nested bake must keep deferred stroke markers until the outer INSERT resolves LTYPE.
                    if (piece.IsDeferredLinetypePath)
                    {
                        context.DeferredBlockLinetypeByGeometry[geometry] = new DeferredBlockLinetypePath(
                            piece.LineTypeScale,
                            piece.EntityNormal,
                            piece.WidePolyline);
                    }
                }

                foreach (var vertex in vertices)
                {
                    scene.Vertices.Add(new ViewerVertex(
                        TransformPoint(transform, arrayOffset, vertex.Position),
                        TransformDirection(transform, vertex.Normal),
                        vertex.TexCoord));
                }

                geometry.vertexCount = (uint)vertices.Count;
                if (indices.Count > 0)
                {
                    scene.Indices.AddRange(indices);
                    geometry.indexCount = (uint)indices.Count;
                }

                scene.InstanceAttributes.Add(new ViewerInstanceAttribute
                {
                    Color = color,
                    LineWidth = lineWidth,
                    primitiveType = (int)primitiveType
                });
                loaded = true;
            }

            foreach (var infinite in template.InfiniteLines)
            {
                var layerName = StyleResolver.EffectiveBlockLayerName(infinite.LayerName, insert);
                var adoptsLayer = StyleResolver.AdoptsInsertLayer(infinite.LayerName, layerName);
                var layer = GeometryWriter.GetLayer(scene, layerName);
                // ByBlock color/weight still retarget StyleSource onto the INSERT for unresolved
                // inheritance. LTYPE resolution uses LineTypeOverride + captured group 48 so a
                // nested concrete INSERT (or named-layer adopt) is not overridden by an outer one.
                var styleSource = infinite.StyleInheritance.ColorIsByBlock ||
                                  infinite.StyleInheritance.LineWidthIsByBlock ||
                                  infinite.StyleInheritance.LineTypeIsByBlock
                    ? (Entity)insert
                    : infinite.StyleSource;
                var colorOverride = infinite.ResolvedColor;
                var lineWidthOverride = infinite.ResolvedLineWidth;
                if (adoptsLayer && infinite.StyleInheritance.ColorIsByLayer && !infinite.StyleInheritance.ColorIsByBlock)
                {
                    colorOverride = StyleResolver.GetColor(
                        ACadSharp.Color.ByLayer,
                        insert.Layer,
                        infinite.StyleInheritance.TransparencyFollowsLayer ? Transparency.ByLayer : infinite.StyleSource.Transparency);
                }

                if (adoptsLayer && infinite.StyleInheritance.LineWidthIsByLayer && !infinite.StyleInheritance.LineWidthIsByBlock)
                    lineWidthOverride = StyleResolver.GetLineWidth(LineWeightType.ByLayer, insert.Layer);

                var originalDirection = infinite.Direction;
                var transformedDirection = TransformDirection(transform, infinite.Direction);
                var originalLength = originalDirection.GetLength();
                var transformedLength = transformedDirection.GetLength();
                // Directional scale carries INSERT (and nested) scale into LTYPE group-49 distances
                // after the unit direction used for phase is normalized.
                var directionalScale = originalLength > Epsilon ? transformedLength / originalLength : 1.0;
                var patternScale = directionalScale * (double.IsFinite(infinite.PatternScale) && infinite.PatternScale > Epsilon
                    ? infinite.PatternScale
                    : 1.0);

                // Preserve a LineType already resolved at an inner nesting level.
                var lineTypeOverride = infinite.ResolvedLineType;
                var styleInheritance = infinite.StyleInheritance.ResolveLayerAdoption(adoptsLayer);
                if (infinite.StyleInheritance.LineTypeIsByBlock)
                {
                    // Nested bake: keep deferring while this INSERT is ByBlock (walk outward).
                    // A concrete or ByLayer INSERT is the nearest style stop — capture its LTYPE
                    // and clear inheritance so an outer INSERT cannot override it.
                    if (!StyleResolver.IsByBlockLineType(insert.LineType))
                    {
                        lineTypeOverride = StyleResolver.ResolveLinetype(insert);
                        styleInheritance = styleInheritance.WithResolvedLineType();
                    }
                }
                else if (adoptsLayer &&
                         infinite.StyleInheritance.LineTypeIsByLayer &&
                         !infinite.StyleInheritance.LineTypeIsByBlock)
                {
                    // Layer-0 ByLayer adopts this INSERT's named layer LTYPE and stops here.
                    // When the INSERT remains on layer 0, adoptsLayer is false and we keep deferring.
                    lineTypeOverride = insert.Layer?.LineType;
                    styleInheritance = styleInheritance.WithResolvedLineType();
                }

                context.PendingInfiniteLines.Add(new PendingInfiniteLine(
                    styleSource,
                    sourceEntity,
                    context.CurrentSceneEntityId,
                    context.CurrentEntityHandle,
                    layer,
                    TransformPoint(transform, arrayOffset, infinite.Origin),
                    transformedDirection,
                    infinite.BothDirections,
                    colorOverride,
                    lineWidthOverride,
                    styleInheritance,
                    patternScale,
                    lineTypeOverride,
                    infinite.LineTypeScale));
                loaded = true;
            }

            if (clipBoundary is { Length: >= 2 } && context.DisplayXClipFrames)
            {
                AddXClipFrame(
                    scene,
                    insert,
                    transform,
                    arrayOffset,
                    clipBoundary,
                    excludedBoundary,
                    cellOrder,
                    context);
                loaded = true;
            }

            // A valid filter may remove every drawable child; the INSERT was still
            // handled successfully and should not be reported as an unsupported entity.
            return loaded || clipBoundary is not null;
        }

        private static void AddXClipFrame(
            SceneGraph scene,
            Insert insert,
            CSMath.Transform transform,
            XYZ arrayOffset,
            IReadOnlyList<Vec2> boundary,
            IReadOnlyList<Vec2>? excludedBoundary,
            int cellOrder,
            LoadContext context)
        {
            var layer = GeometryWriter.GetLayer(scene, insert.Layer?.Name);
            // Inverted filters carry a synthetic outer polygon for clipping math and retain
            // the user-authored exclusion contour separately. AutoCAD displays the exclusion
            // contour as the XCLIP frame. The synthetic contour is not a user-visible frame.
            var visibleBoundary = excludedBoundary is { Count: >= 3 }
                ? excludedBoundary
                : boundary;
            AddXClipFrameLoop(
                scene,
                layer,
                transform,
                arrayOffset,
                visibleBoundary,
                cellOrder,
                context);
        }

        private static void AddXClipFrameLoop(
            SceneGraph scene,
            ViewerLayer layer,
            CSMath.Transform transform,
            XYZ arrayOffset,
            IReadOnlyList<Vec2> boundary,
            int cellOrder,
            LoadContext context)
        {
            var drawOrderKey = context.CurrentDrawOrderPath?.Append(cellOrder).Append(int.MaxValue);
            var frame = new ViewerMesh
            {
                vertexOffset = scene.Vertices.Count,
                primitiveType = GeometryPrimitive.LineLoop,
                firstInstance = (uint)scene.InstanceAttributes.Count,
                RenderState = new GeometryRenderState
                {
                    AssignedLineType = CadViewer3D.Mathematics.LineType.Continuous
                },
                DrawOrderKey = drawOrderKey,
                IsPlanar2D = true
            };
            layer.Drawables.Add(frame);

            foreach (var point in boundary)
            {
                var world = TransformPoint(transform, arrayOffset, new Vec3((float)point.X, (float)point.Y, 0));
                scene.Vertices.Add(new ViewerVertex(world, Vec3.UnitZ));
            }

            frame.vertexCount = (uint)boundary.Count;
            scene.InstanceAttributes.Add(new ViewerInstanceAttribute
            {
                Color = 0xffffffff,
                LineWidth = 1,
                primitiveType = (int)GeometryPrimitive.LineLoop
            });
        }

        /// <summary>
        /// Retessellates a continuous block-baked path with the INSERT-inherited custom LTYPE.
        /// Pattern is applied in block space, then vertices are transformed so INSERT scale matches
        /// explicit block-local dash patterning.
        /// </summary>
        private static bool TryAddInheritedBlockLinetypeGeometry(
            SceneGraph scene,
            ViewerLayer layer,
            BlockGeometryPiece piece,
            IReadOnlyList<ViewerVertex> blockVertices,
            Insert insert,
            CSMath.Transform transform,
            XYZ arrayOffset,
            uint color,
            float lineWidth,
            BlockStyleInheritance styleInheritance,
            EntityDrawOrderKey? drawOrderKey,
            LoadContext context,
            IReadOnlyList<Vec2>? clipBoundary = null,
            IReadOnlyList<Vec2>? excludedBoundary = null)
        {
            ACadSharp.Tables.LineType? lineType;
            if (piece.StyleInheritance.LineTypeIsByBlock)
                lineType = StyleResolver.ResolveLinetype(insert);
            else if (piece.StyleInheritance.LineTypeIsByLayer && StyleResolver.IsLayerZero(piece.LayerName))
                lineType = insert.Layer?.LineType;
            else
                return false;

            if (piece.WidePolyline is null && blockVertices.Count < 2)
                return false;

            // Pattern in block space with $LTSCALE * child group 48 (not INSERT group 48), then
            // transform — same scale composition as explicit block-local patterning.
            var scale = StyleResolver.EffectiveLineTypeScale(scene, piece.LineTypeScale);
            var path = new List<Vec3>(blockVertices.Count);
            foreach (var vertex in blockVertices)
                path.Add(vertex.Position);

            Vec3 TransformInherited(Vec3 point) =>
                TransformPoint(transform, arrayOffset, point);

            // Nested bake may resolve ByBlock at this INSERT; clear LTYPE inheritance so an outer
            // INSERT cannot retessellate with a different style. Color/weight ByBlock still propagate.
            var bakedStyle = styleInheritance.WithResolvedLineType();
            void RegisterInheritedMesh(ViewerMesh mesh)
            {
                if (context.CaptureBlockStyleInheritance)
                    context.BlockStyleByGeometry[mesh] = bakedStyle;
            }

            var drawableStart = layer.Drawables.Count;
            if (piece.WidePolyline is { } wideSpec)
            {
                var generatedScene = new SceneGraph
                {
                    FillMode = scene.FillMode,
                    GlobalLineTypeScale = scene.GlobalLineTypeScale
                };
                var generatedLayer = new ViewerLayer(layer.Name);
                generatedScene.Layers.Add(generatedLayer);
                var wideLoaded = WidePolylineGeometry.AddPatternedWidePolyline(
                    generatedScene,
                    generatedLayer,
                    wideSpec.Vertices,
                    wideSpec.IsClosed,
                    piece.EntityNormal,
                    wideSpec.Elevation,
                    insert,
                    context,
                    lineType,
                    scale,
                    colorOverride: color,
                    lineWidthOverride: lineWidth,
                    drawOrderKey: drawOrderKey,
                    renderStateTemplate: piece.RenderState);

                foreach (var generated in generatedLayer.Drawables)
                {
                    var generatedVertices = generatedScene.Vertices
                        .Skip(generated.vertexOffset)
                        .Take((int)generated.vertexCount)
                        .ToArray();
                    var clipped = clipBoundary is null
                        ? new ClippedBlockMesh
                    {
                        PrimitiveType = generated.primitiveType,
                            Vertices = generatedVertices.ToList(),
                            Indices = []
                        }
                        : ClipBlockMesh(
                            generated.primitiveType,
                            generatedVertices,
                            clipBoundary,
                            excludedBoundary);
                    if (clipped.Vertices.Count == 0)
                        continue;

                    var mesh = new ViewerMesh
                    {
                        vertexOffset = scene.Vertices.Count,
                        primitiveType = clipped.PrimitiveType,
                        firstInstance = (uint)scene.InstanceAttributes.Count,
                        RenderState = generated.RenderState.Clone(),
                        DrawOrderKey = drawOrderKey,
                        IsPlanar2D = generated.IsPlanar2D,
                    };
                    layer.Drawables.Add(mesh);
                    if (context.CaptureBlockStyleInheritance)
                        context.BlockStyleByGeometry[mesh] = bakedStyle;

                    var sourceInstanceIndex = (int)generated.firstInstance;
                    if (sourceInstanceIndex >= 0 && sourceInstanceIndex < generatedScene.InstanceAttributes.Count)
                        scene.InstanceAttributes.Add(generatedScene.InstanceAttributes[sourceInstanceIndex]);
                    else
                        scene.InstanceAttributes.Add(new ViewerInstanceAttribute
                        {
                            Color = color,
                            LineWidth = lineWidth,
                            primitiveType = (int)clipped.PrimitiveType
                        });

                    foreach (var vertex in clipped.Vertices)
                    {
                        scene.Vertices.Add(new ViewerVertex(
                            TransformInherited(vertex.Position),
                            TransformDirection(transform, vertex.Normal),
                            vertex.TexCoord));
                    }

                    mesh.vertexCount = (uint)clipped.Vertices.Count;
                    wideLoaded = true;
                }

                generatedScene.Dispose();
                if (wideLoaded && context.CaptureBlockStyleInheritance)
                {
                    for (var i = drawableStart; i < layer.Drawables.Count; i++)
                        context.BlockStyleByGeometry[layer.Drawables[i]] = bakedStyle;
                }

                return wideLoaded;
            }

            var complexSegments = lineType?.Segments
                .Where(segment => segment.IsShape || segment.IsText)
                .ToArray() ?? [];
            if (complexSegments.Length > 0 &&
                ComplexLinetypeGeometry.TryAddLineTypeComplexGeometry(
                    scene,
                    layer,
                    insert,
                    path,
                    piece.EntityNormal,
                    lineType!,
                    complexSegments,
                    context,
                    lineTypeScaleOverride: scale,
                    colorOverride: color,
                    lineWidthOverride: lineWidth,
                    transformPoint: TransformInherited,
                    drawOrderKey: drawOrderKey,
                    isPlanar2D: piece.IsPlanar2D,
                    renderStateTemplate: piece.RenderState))
            {
                if (context.CaptureBlockStyleInheritance)
                {
                    for (var i = drawableStart; i < layer.Drawables.Count; i++)
                        context.BlockStyleByGeometry[layer.Drawables[i]] = bakedStyle;
                }

                return true;
            }

            var pattern = LinetypeApplier.BuildSimpleLinetypePattern(lineType, scale);
            if (pattern == null)
                return false;

            var dashes = new List<(Vec3 Start, Vec3 End)>();
            var dots = new List<Vec3>();
            if (!LinetypeApplier.ApplyLinetypePatternToPath(path, pattern, dashes, dots))
            {
                System.Diagnostics.Trace.WriteLine(
                    "Inherited linetype pattern exceeds supported buffer capacity; omitting the affected block path.");
                return true;
            }
            if (dashes.Count == 0 && dots.Count == 0)
            {
                // Gap-only inherited pattern: keep the insert loaded without a continuous stroke.
                return pattern.All(length => length < -Epsilon);
            }

            var loaded = false;
            if (dashes.Count > 0)
            {
                var mesh = new ViewerMesh()
                {
                    vertexOffset = scene.Vertices.Count,
                    primitiveType = GeometryPrimitive.Lines,
                    firstInstance = (uint)scene.InstanceAttributes.Count,
                    RenderState = piece.RenderState.Clone(),
                    DrawOrderKey = drawOrderKey,
                    IsPlanar2D = piece.IsPlanar2D,
                };
                mesh.RenderState.AssignedLineType = CadViewer3D.Mathematics.LineType.Continuous;
                layer.Drawables.Add(mesh);
                RegisterInheritedMesh(mesh);

                foreach (var (start, end) in dashes)
                {
                    scene.Vertices.Add(new ViewerVertex(TransformInherited(start)));
                    scene.Vertices.Add(new ViewerVertex(TransformInherited(end)));
                }

                mesh.vertexCount = (uint)(dashes.Count * 2);
                scene.InstanceAttributes.Add(new ViewerInstanceAttribute
                {
                    Color = color,
                    LineWidth = lineWidth,
                    primitiveType = (int)GeometryPrimitive.Lines
                });
                loaded = true;
            }

            if (dots.Count > 0)
            {
                var mesh = new ViewerMesh()
                {
                    vertexOffset = scene.Vertices.Count,
                    primitiveType = GeometryPrimitive.Points,
                    firstInstance = (uint)scene.InstanceAttributes.Count,
                    RenderState = piece.RenderState.Clone(),
                    DrawOrderKey = drawOrderKey,
                    IsPlanar2D = piece.IsPlanar2D,
                };
                mesh.RenderState.AssignedLineType = CadViewer3D.Mathematics.LineType.Continuous;
                mesh.RenderState.PointMarkerStyle = CadViewer3D.Scene.PointMarkerStyle.Native;
                layer.Drawables.Add(mesh);
                RegisterInheritedMesh(mesh);

                foreach (var point in dots)
                    scene.Vertices.Add(new ViewerVertex(TransformInherited(point)));

                mesh.vertexCount = (uint)dots.Count;
                scene.InstanceAttributes.Add(new ViewerInstanceAttribute
                {
                    Color = color,
                    LineWidth = lineWidth,
                    primitiveType = (int)GeometryPrimitive.Points
                });
                loaded = true;
            }

            return loaded;
        }

        private sealed class ClippedBlockMesh
        {
            internal required GeometryPrimitive PrimitiveType { get; init; }
            internal required List<ViewerVertex> Vertices { get; init; }
            internal required List<ushort> Indices { get; init; }
        }

        private static ClippedBlockMesh ClipBlockMesh(
            BlockGeometryPiece piece,
            IReadOnlyList<Vec2> boundary,
            IReadOnlyList<Vec2>? excludedBoundary)
        {
            if (piece.Indices.Count > 0 &&
                piece.PrimitiveType is GeometryPrimitive.Triangles or GeometryPrimitive.TriangleStrip or GeometryPrimitive.TriangleFan)
            {
                var indexedVertices = new List<ViewerVertex>();
                foreach (var (first, second, third) in EnumerateTriangles(piece))
                    AppendClippedTriangle(indexedVertices, first, second, third, boundary, excludedBoundary);
                return new ClippedBlockMesh
                    {
                        PrimitiveType = GeometryPrimitive.Triangles,
                    Vertices = indexedVertices,
                    Indices = []
                };
            }

            return ClipBlockMesh(piece.PrimitiveType, piece.Vertices, boundary, excludedBoundary);
        }

        private static ClippedBlockMesh ClipBlockMesh(
            GeometryPrimitive primitiveType,
            IReadOnlyList<ViewerVertex> sourceVertices,
            IReadOnlyList<Vec2> boundary,
            IReadOnlyList<Vec2>? excludedBoundary)
        {
            var vertices = new List<ViewerVertex>();
            switch (primitiveType)
            {
                case GeometryPrimitive.Points:
                    foreach (var vertex in sourceVertices)
                    {
                        if (IsInsideXClip(vertex.Position, boundary, excludedBoundary))
                            vertices.Add(vertex);
                    }
                    return new ClippedBlockMesh
                    {
                        PrimitiveType = GeometryPrimitive.Points,
                        Vertices = vertices,
                        Indices = []
                    };

                case GeometryPrimitive.Lines:
                    for (var i = 0; i + 1 < sourceVertices.Count; i += 2)
                        AppendClippedSegment(vertices, sourceVertices[i], sourceVertices[i + 1], boundary, excludedBoundary);
                    return new ClippedBlockMesh
                    {
                        PrimitiveType = GeometryPrimitive.Lines,
                        Vertices = vertices,
                        Indices = []
                    };

                case GeometryPrimitive.LineStrip:
                case GeometryPrimitive.LineLoop:
                    if (sourceVertices.Count >= 2)
                    {
                        for (var i = 1; i < sourceVertices.Count; i++)
                            AppendClippedSegment(vertices, sourceVertices[i - 1], sourceVertices[i], boundary, excludedBoundary);
                        if (primitiveType == GeometryPrimitive.LineLoop)
                            AppendClippedSegment(vertices, sourceVertices[^1], sourceVertices[0], boundary, excludedBoundary);
                    }
                    return new ClippedBlockMesh
                    {
                        PrimitiveType = GeometryPrimitive.Lines,
                        Vertices = vertices,
                        Indices = []
                    };

                case GeometryPrimitive.Triangles:
                case GeometryPrimitive.TriangleStrip:
                case GeometryPrimitive.TriangleFan:
                    foreach (var (first, second, third) in EnumerateTriangles(primitiveType, sourceVertices))
                        AppendClippedTriangle(vertices, first, second, third, boundary, excludedBoundary);
                    return new ClippedBlockMesh
                    {
                        PrimitiveType = GeometryPrimitive.Triangles,
                        Vertices = vertices,
                        Indices = []
                    };

                default:
                    foreach (var vertex in sourceVertices)
                    {
                        if (IsInsideXClip(vertex.Position, boundary, excludedBoundary))
                            vertices.Add(vertex);
                    }
                    return new ClippedBlockMesh
                    {
                        PrimitiveType = primitiveType,
                        Vertices = vertices,
                        Indices = []
                    };
            }
        }

        private static IEnumerable<(ViewerVertex First, ViewerVertex Second, ViewerVertex Third)> EnumerateTriangles(
            GeometryPrimitive primitiveType,
            IReadOnlyList<ViewerVertex> vertices)
        {
            switch (primitiveType)
            {
                case GeometryPrimitive.Triangles:
                    for (var i = 0; i + 2 < vertices.Count; i += 3)
                        yield return (vertices[i], vertices[i + 1], vertices[i + 2]);
                    break;
                case GeometryPrimitive.TriangleStrip:
                    for (var i = 2; i < vertices.Count; i++)
                        yield return (i % 2 == 0
                            ? (vertices[i - 2], vertices[i - 1], vertices[i])
                            : (vertices[i - 1], vertices[i - 2], vertices[i]));
                    break;
                case GeometryPrimitive.TriangleFan:
                    for (var i = 2; i < vertices.Count; i++)
                        yield return (vertices[0], vertices[i - 1], vertices[i]);
                    break;
            }
        }

        private static IEnumerable<(ViewerVertex First, ViewerVertex Second, ViewerVertex Third)> EnumerateTriangles(
            BlockGeometryPiece piece)
        {
            ViewerVertex GetVertex(int index) =>
                index >= 0 && index < piece.Vertices.Count
                    ? piece.Vertices[index]
                    : default;

            if (piece.Indices.Count > 0)
            {
                switch (piece.PrimitiveType)
                {
                    case GeometryPrimitive.Triangles:
                        for (var i = 0; i + 2 < piece.Indices.Count; i += 3)
                            yield return (GetVertex(piece.Indices[i]), GetVertex(piece.Indices[i + 1]), GetVertex(piece.Indices[i + 2]));
                        yield break;
                    case GeometryPrimitive.TriangleStrip:
                        for (var i = 2; i < piece.Indices.Count; i++)
                        {
                            var a = GetVertex(piece.Indices[i - 2]);
                            var b = GetVertex(piece.Indices[i - 1]);
                            var c = GetVertex(piece.Indices[i]);
                            yield return (i % 2 == 0 ? a : b, i % 2 == 0 ? b : a, c);
                        }
                        yield break;
                    case GeometryPrimitive.TriangleFan:
                        for (var i = 2; i < piece.Indices.Count; i++)
                            yield return (GetVertex(piece.Indices[0]), GetVertex(piece.Indices[i - 1]), GetVertex(piece.Indices[i]));
                        yield break;
                }
            }

            switch (piece.PrimitiveType)
            {
                case GeometryPrimitive.Triangles:
                    for (var i = 0; i + 2 < piece.Vertices.Count; i += 3)
                        yield return (piece.Vertices[i], piece.Vertices[i + 1], piece.Vertices[i + 2]);
                    break;
                case GeometryPrimitive.TriangleStrip:
                    for (var i = 2; i < piece.Vertices.Count; i++)
                        yield return (i % 2 == 0
                            ? (piece.Vertices[i - 2], piece.Vertices[i - 1], piece.Vertices[i])
                            : (piece.Vertices[i - 1], piece.Vertices[i - 2], piece.Vertices[i]));
                    break;
                case GeometryPrimitive.TriangleFan:
                    for (var i = 2; i < piece.Vertices.Count; i++)
                        yield return (piece.Vertices[0], piece.Vertices[i - 1], piece.Vertices[i]);
                    break;
            }
        }

        private static void AppendClippedSegment(
            List<ViewerVertex> output,
            ViewerVertex first,
            ViewerVertex second,
            IReadOnlyList<Vec2> boundary,
            IReadOnlyList<Vec2>? excludedBoundary)
        {
            var start = first.Position;
            var end = second.Position;
            var direction = end - start;
            var parameters = new List<double> { 0, 1 };
            var boundaryCount = excludedBoundary is null ? 1 : 2;
            for (var boundaryIndex = 0; boundaryIndex < boundaryCount; boundaryIndex++)
            {
                var clipPath = boundaryIndex == 0 ? boundary : excludedBoundary!;
                for (var i = 0; i < clipPath.Count; i++)
                {
                    var a = clipPath[i];
                    var b = clipPath[(i + 1) % clipPath.Count];
                    var edge = b - a;
                    var denominator = direction.X * edge.Y - direction.Y * edge.X;
                    if (Math.Abs(denominator) <= Epsilon)
                        continue;
                    var offset = a - new Vec2(start.X, start.Y);
                    var t = (offset.X * edge.Y - offset.Y * edge.X) / denominator;
                    var u = (offset.X * direction.Y - offset.Y * direction.X) / denominator;
                    if (t > Epsilon && t < 1 - Epsilon && u >= -Epsilon && u <= 1 + Epsilon)
                        parameters.Add(t);
                }
            }

            parameters.Sort();
            for (var i = 1; i < parameters.Count; i++)
            {
                var low = parameters[i - 1];
                var high = parameters[i];
                if (high - low <= Epsilon)
                    continue;
                var middle = (low + high) * 0.5;
                var middlePoint = start + direction * (float)middle;
                if (!IsInsideXClip(middlePoint, boundary, excludedBoundary))
                    continue;
                output.Add(InterpolateVertex(first, second, (float)low));
                output.Add(InterpolateVertex(first, second, (float)high));
            }
        }

        private static void AppendClippedTriangle(
            List<ViewerVertex> output,
            ViewerVertex first,
            ViewerVertex second,
            ViewerVertex third,
            IReadOnlyList<Vec2> boundary,
            IReadOnlyList<Vec2>? excludedBoundary)
        {
            var a = new PointF(first.Position.X, first.Position.Y);
            var b = new PointF(second.Position.X, second.Position.Y);
            var c = new PointF(third.Position.X, third.Position.Y);
            var triangleArea = Cross(b, c, a);
            if (Math.Abs(triangleArea) <= Epsilon)
                return;
            if (triangleArea < 0)
            {
                (second, third) = (third, second);
                (b, c) = (c, b);
            }

            var contour = boundary.Select(point => new PointF(point.X, point.Y)).ToList();
            if (SignedArea(contour) < 0)
                contour.Reverse();

            var contours = new List<List<PointF>>
            {
                new() { a, b, c },
                contour
            };
            if (excludedBoundary is not null)
            {
                var exclusionContour = excludedBoundary.Select(point => new PointF(point.X, point.Y)).ToList();
                if (SignedArea(exclusionContour) > 0)
                    exclusionContour.Reverse();
                contours.Add(exclusionContour);
            }

            try
            {
                // The reversed exclusion contour cancels one winding count inside the original clip path.
                Common.Triangulate(contours, LibTessDotNet.WindingRule.AbsGeqTwo, out var clipped);
                for (var i = 0; i + 5 < clipped.Count; i += 6)
                {
                    var one = new PointF(clipped[i], clipped[i + 1]);
                    var two = new PointF(clipped[i + 2], clipped[i + 3]);
                    var three = new PointF(clipped[i + 4], clipped[i + 5]);
                    output.Add(InterpolateTriangle(first, second, third, one));
                    output.Add(InterpolateTriangle(first, second, third, two));
                    output.Add(InterpolateTriangle(first, second, third, three));
                }
            }
            catch (InvalidOperationException)
            {
                // Malformed/self-intersecting clip paths are still useful for linework;
                // omit the affected fill rather than aborting the complete DXF load.
            }
        }

        private static ViewerVertex InterpolateVertex(ViewerVertex first, ViewerVertex second, float amount)
        {
            var position = first.Position + (second.Position - first.Position) * amount;
            var normal = first.Normal + (second.Normal - first.Normal) * amount;
            if (normal.LengthSquared > 1e-12f)
                normal = normal.Normalized();
            else
                normal = Vec3.UnitZ;
            var texCoord = first.TexCoord + (second.TexCoord - first.TexCoord) * amount;
            return new ViewerVertex(position, normal, texCoord);
        }

        private static ViewerVertex InterpolateTriangle(
            ViewerVertex first,
            ViewerVertex second,
            ViewerVertex third,
            PointF point)
        {
            var denominator = Cross(
                new PointF(second.Position.X, second.Position.Y),
                new PointF(third.Position.X, third.Position.Y),
                new PointF(first.Position.X, first.Position.Y));
            if (Math.Abs(denominator) <= Epsilon)
                return first;

            var p = new PointF(point.X, point.Y);
            var firstWeight = Cross(
                new PointF(second.Position.X, second.Position.Y),
                new PointF(third.Position.X, third.Position.Y),
                p) / denominator;
            var secondWeight = Cross(
                new PointF(third.Position.X, third.Position.Y),
                new PointF(first.Position.X, first.Position.Y),
                p) / denominator;
            var thirdWeight = 1 - firstWeight - secondWeight;
            var firstAmount = (float)firstWeight;
            var secondAmount = (float)secondWeight;
            var thirdAmount = (float)thirdWeight;
            var position = first.Position * firstAmount + second.Position * secondAmount + third.Position * thirdAmount;
            var normal = first.Normal * firstAmount + second.Normal * secondAmount + third.Normal * thirdAmount;
            if (normal.LengthSquared > 1e-12f)
                normal = normal.Normalized();
            else
                normal = Vec3.UnitZ;
            var texCoord = first.TexCoord * firstAmount + second.TexCoord * secondAmount + third.TexCoord * thirdAmount;
            return new ViewerVertex(position, normal, texCoord);
        }

        private static bool IsInsideXClip(
            Vec3 point,
            IReadOnlyList<Vec2> boundary,
            IReadOnlyList<Vec2>? excludedBoundary)
        {
            var p = new Vec2(point.X, point.Y);
            return IsInsideXClipPolygon(p, boundary) &&
                   (excludedBoundary is null || !IsInsideXClipPolygon(p, excludedBoundary));
        }

        private static bool IsInsideXClipPolygon(Vec2 p, IReadOnlyList<Vec2> boundary)
        {
            var inside = false;
            for (var i = 0; i < boundary.Count; i++)
            {
                var a = boundary[i];
                var b = boundary[(i + 1) % boundary.Count];
                if (PointOnSegment(p, a, b))
                    return true;
                if ((a.Y > p.Y) != (b.Y > p.Y) &&
                    p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X)
                    inside = !inside;
            }
            return inside;
        }

        private static bool PointOnSegment(Vec2 point, Vec2 first, Vec2 second)
        {
            var direction = second - first;
            var offset = point - first;
            var cross = direction.X * offset.Y - direction.Y * offset.X;
            if (Math.Abs(cross) > Epsilon)
                return false;
            var dot = offset.X * direction.X + offset.Y * direction.Y;
            return dot >= -Epsilon && dot <= direction.LengthSquared + Epsilon;
        }

        private static double SignedArea(IReadOnlyList<PointF> points)
        {
            var area = 0.0;
            for (var i = 0; i < points.Count; i++)
            {
                var current = points[i];
                var next = points[(i + 1) % points.Count];
                area += current.X * next.Y - next.X * current.Y;
            }
            return area / 2;
        }

        private static double Cross(PointF first, PointF second, PointF third) =>
            (second.X - first.X) * (third.Y - first.Y) -
            (second.Y - first.Y) * (third.X - first.X);

        private static XYZ GetInsertArrayOffset(Insert insert, CSMath.Transform transform, int row, int column)
        {
            var localOffset = new XYZ(column * insert.ColumnSpacing, row * insert.RowSpacing, 0.0);
            return transform.ApplyTransform(localOffset) - transform.ApplyTransform(XYZ.Zero);
        }

        private static Vec3 TransformPoint(CSMath.Transform transform, XYZ offset, Vec3 point)
        {
            var local = new XYZ(point.X, point.Y, point.Z);
            var world = transform.ApplyTransform(local) + offset;
            return new Vec3((float)world.X, (float)world.Y, (float)world.Z);
        }

        private static XYZ TransformPoint(CSMath.Transform transform, XYZ offset, XYZ point)
        {
            return transform.ApplyTransform(point) + offset;
        }

        private static Vec3 TransformDirection(CSMath.Transform transform, Vec3 direction)
        {
            var local = new XYZ(direction.X, direction.Y, direction.Z);
            var world = transform.ApplyTransform(local) - transform.ApplyTransform(XYZ.Zero);
            var result = new Vec3((float)world.X, (float)world.Y, (float)world.Z);
            if (result.LengthSquared > 1e-12f)
                result = result.Normalized();
            else
                result = Vec3.UnitZ;
            return result;
        }

        private static XYZ TransformDirection(CSMath.Transform transform, XYZ direction)
        {
            return TransformLinearVector(transform.Matrix, direction);
        }

        private static XYZ TransformLinearVector(CSMath.Matrix4 matrix, XYZ vector) =>
            new(
                matrix.M00 * vector.X + matrix.M10 * vector.Y + matrix.M20 * vector.Z,
                matrix.M01 * vector.X + matrix.M11 * vector.Y + matrix.M21 * vector.Z,
                matrix.M02 * vector.X + matrix.M12 * vector.Y + matrix.M22 * vector.Z);
    }
}
