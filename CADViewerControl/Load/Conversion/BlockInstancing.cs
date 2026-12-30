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

        private sealed class CyclicBlockReferenceException(string blockName)
            : InvalidOperationException($"Block '{blockName}' contains a cyclic insert reference.");

        internal static bool ConvertInsert(SceneGraph scene, Insert insert,
            Entity sourceEntity,
            LoadContext context)
        {
            if (insert.Block == null)
                return false;

            if (insert.Block.Entities.Count == 0 &&
                (insert.Block.Flags.HasFlag(ACadSharp.Blocks.BlockTypeFlags.XRef) ||
                 !string.IsNullOrWhiteSpace(insert.Block.BlockEntity?.XRefPath)))
            {
                GeometryWriter.AddIssue(
                    context,
                    sourceEntity,
                    insert,
                    DxfLoadIssueKind.MissingExternalResource,
                    $"External reference block '{insert.Block.Name}' ('{insert.Block.BlockEntity?.XRefPath}') is not loaded.");
                return true;
            }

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

            if (context.BlockTemplatesInProgress.Contains(insert.Block.Name) ||
                context.ExplodingBlocksInProgress.Contains(insert.Block.Name))
            {
                GeometryWriter.AddIssue(
                    context,
                    sourceEntity,
                    insert,
                    DxfLoadIssueKind.ConversionFailed,
                    $"Block '{insert.Block.Name}' contains a cyclic insert reference.");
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
            catch (CyclicBlockReferenceException cyclic)
            {
                if (instanceStarted)
                    throw;

                GeometryWriter.AddIssue(
                    context,
                    sourceEntity,
                    insert,
                    DxfLoadIssueKind.ConversionFailed,
                    cyclic.Message);
                return false;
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
            if (!context.ExplodingBlocksInProgress.Add(insert.Block.Name))
            {
                GeometryWriter.AddIssue(
                    context,
                    sourceEntity,
                    insert,
                    DxfLoadIssueKind.ConversionFailed,
                    $"Block '{insert.Block.Name}' contains a cyclic insert reference.");
                return false;
            }

            var loaded = false;
            var omittedHiddenAttribute = false;
            var hasClipBoundary = false;
            var isTopLevel = !context.CaptureBlockStyleInheritance;
            var parentDrawOrderPath = context.CurrentDrawOrderPath;
            try
            {
            var orderedBlockEntities = GetBlockEntitiesInDrawOrder(insert.Block, excludeAttributeDefinitions: false);

            var clipFilter = context.TryGetXClipFilter(insert, out var xclip) && xclip.Enabled
                ? xclip
                : null;
            var clipBoundary = clipFilter is null
                ? null
                : clipFilter.Boundary.Select(point => new Vec2((float)point.X, (float)point.Y)).ToArray();
            hasClipBoundary = clipBoundary is not null;
            var excludedBoundary = clipFilter?.ExcludedBoundary is { } excluded
                ? excluded.Select(point => new Vec2((float)point.X, (float)point.Y)).ToArray()
                : null;

            // Keep the phase and spacing in block coordinates even when siblings require Explode.
            BlockTemplate? hatchTemplate = null;
            if (context.FillMode && orderedBlockEntities.Any(entity =>
                    entity is Hatch { IsSolid: false, GradientColor.Enabled: false }))
            {
                // Keep slots for siblings so the template and exploded geometry share SORTENTSTABLE draw order.
                var hatches = orderedBlockEntities
                    .Select(entity => entity is Hatch { IsSolid: false, GradientColor.Enabled: false } ? entity : null)
                    .ToArray();
                hatchTemplate = BakeBlockGeometry(hatches, context);
            }

            for (var row = 0; row < insert.RowCount; row++)
                {
                    for (var column = 0; column < insert.ColumnCount; column++)
                    {
                        context.Cancellation.ThrowIfCancellationRequested();
                        var cellInsert = (Insert)insert.Clone();
                        var baseTransform = insert.GetTransform();
                        var arrayOffset = GetInsertArrayOffset(insert, baseTransform, row, column);
                        // InsertPoint is stored in OCS; convert the world-space MINSERT array offset first.
                        cellInsert.InsertPoint += DxfGeometryTransform.WorldToOcs(arrayOffset, insert.Normal);
                        cellInsert.RowCount = 1;
                        cellInsert.ColumnCount = 1;
                        var cellTransform = cellInsert.GetTransform();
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

                        var layerDrawableCounts = clipBoundary is not null
                            ? scene.Layers.ToDictionary<ViewerLayer, ViewerLayer, int>(layer => layer, layer => layer.Drawables.Count, ReferenceEqualityComparer.Instance)
                            : null;
                        var pendingInfiniteStart = context.PendingInfiniteLines.Count;

                        // Explode each entity directly in SORTENTSTABLE / record order so BlockRecord.Clone()
                        // (which reorders via GetSortedEntities/OrderBy Handle) cannot desync draw-order slots.
                        for (var drawOrderSlot = 0; drawOrderSlot < orderedBlockEntities.Length; drawOrderSlot++)
                        {
                            var sourceChild = orderedBlockEntities[drawOrderSlot];
                            var exploded = ExplodeBlockEntity(sourceChild, cellTransform);
                            if (sourceChild is Insert nestedSrc && exploded is Insert nestedExp &&
                                context.TryGetXClipFilter(nestedSrc, out var nestedClip))
                            {
                                context.XClipFiltersByInsert[nestedExp] = nestedClip;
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

                                context.CurrentDrawOrderPath = parentDrawOrderPath?.Append(cellOrder).Append(drawOrderSlot);
                                var constantEntity = TextEntityConverter.CreateConstantAttributeEntity(definition);
                                var placedConstant = ApplyInsertInheritance(constantEntity, insert, isTopLevel);
                                loaded |= DXFLoader.ConvertNestedEntity(scene, placedConstant, sourceEntity, context);
                                continue;
                            }

                            if (hatchTemplate != null && exploded is Hatch { IsSolid: false, GradientColor.Enabled: false })
                                continue;

                            context.CurrentDrawOrderPath = parentDrawOrderPath?.Append(cellOrder).Append(drawOrderSlot);
                            var entity = ApplyInsertInheritance(exploded, insert, isTopLevel);
                            loaded |= DXFLoader.ConvertNestedEntity(scene, entity, sourceEntity, context);
                        }

                        var baseAttributeSlot = orderedBlockEntities.Length;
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
                            context.CurrentDrawOrderPath = parentDrawOrderPath?.Append(cellOrder).Append(baseAttributeSlot + attributeIndex);
                            var placedAttribute = ApplyInsertInheritance(attribute, insert, isTopLevel);
                            loaded |= DXFLoader.ConvertNestedEntity(scene, placedAttribute, sourceEntity, context);
                        }

                        if (clipBoundary is not null)
                        {
                            ClipExplodedCellGeometry(
                                scene,
                                insert,
                                sourceEntity,
                                cellTransform,
                                layerDrawableCounts!,
                                pendingInfiniteStart,
                                clipBoundary,
                                excludedBoundary,
                                context);

                            if (hatchTemplate == null && context.DisplayXClipFrames)
                            {
                                AddXClipFrame(
                                    scene,
                                    insert,
                                    baseTransform,
                                    arrayOffset,
                                    clipBoundary,
                                    excludedBoundary,
                                    cellOrder,
                                    context);
                                loaded = true;
                            }
                        }
                    }
                }
            }
            finally
            {
                context.CurrentDrawOrderPath = parentDrawOrderPath;
                context.ExplodingBlocksInProgress.Remove(insert.Block.Name);
            }
            return loaded || omittedHiddenAttribute || hasClipBoundary;
        }

        private static Entity ExplodeBlockEntity(Entity source, CSMath.Transform transform)
        {
            if (source is Arc or Circle)
            {
                var center = source is Arc a ? a.Center : ((Circle)source).Center;
                var radius = source is Arc a2 ? a2.Radius : ((Circle)source).Radius;
                var normal = source is Arc a3 ? a3.Normal : ((Circle)source).Normal;
                var safeNormal = normal.GetLengthSquared() > 1e-12 ? normal.Normalize() : XYZ.AxisZ;
                var ellipse = new Ellipse
                {
                    Center = DxfGeometryTransform.OcsToWorld(center, safeNormal),
                    MajorAxisEndPoint = DxfGeometryTransform.OcsToWorld(XYZ.AxisX, safeNormal) * radius,
                    RadiusRatio = 1.0,
                    Normal = safeNormal,
                    StartParameter = source is Arc arcSrc ? arcSrc.StartAngle : 0.0,
                    EndParameter = source is Arc arcEnd ? arcEnd.EndAngle : MathHelper.TwoPI
                };
                ellipse.MatchProperties(source);
                ellipse.ApplyTransform(transform);
                return ellipse;
            }

            Entity exploded = (Entity)source.Clone();

            exploded.ApplyTransform(transform);
            if (exploded is CadWipeoutBase explodedWipeout && source is CadWipeoutBase sourceWipeout)
            {
                // ACadSharp's CadWipeoutBase.ApplyTransform translates UVector/VVector as points
                // instead of direction vectors. Re-apply only the linear part of CSMath.Matrix4
                // (which stores basis rows in M00..M22 and translation in M30..M32).
                explodedWipeout.UVector = TransformLinearVector(transform.Matrix, sourceWipeout.UVector).RoundZero();
                explodedWipeout.VVector = TransformLinearVector(transform.Matrix, sourceWipeout.VVector).RoundZero();
            }

            return exploded;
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
            if (TextPathGeometry.HasAlignmentPoint(attribute))
            {
                attribute.AlignmentPoint += ocsOffset;
            }
            if (attribute.MText != null)
            {
                attribute.MText.InsertPoint += worldOffset;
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
            var worldDirection = transform.ApplyTransform(definitionEnd) - transform.ApplyTransform(definitionStart);
            attribute.AlignmentPoint = attribute.InsertPoint + DxfGeometryTransform.WorldToOcs(worldDirection, attribute.Normal);
        }

        private static Entity ApplyInsertInheritance(Entity entity, Insert insert, bool isTopLevel)
        {
            var needsLayerAdoption = StyleResolver.IsLayerZero(entity.Layer?.Name) &&
                                     insert.Layer != null && !StyleResolver.IsLayerZero(insert.Layer.Name);
            var needsColor = entity.Color.IsByBlock;
            var needsWeight = entity.LineWeight == LineWeightType.ByBlock;
            var needsTransparency = entity.Transparency.IsByBlock;
            var needsLineType = StyleResolver.IsByBlockLineType(entity.LineType);
            if (!needsLayerAdoption && !needsColor && !needsWeight && !needsTransparency && !needsLineType)
                return entity;

            // Explode is expected to return clones. Copy first if this entity is still owned by the block.
            var placed = entity.Owner == null ? entity : (Entity)entity.Clone();
            if (needsLayerAdoption)
                placed.Layer = insert.Layer;

            if (needsColor)
            {
                if (insert.Color.IsByBlock)
                    placed.Color = isTopLevel ? ACadSharp.Color.Default : ACadSharp.Color.ByBlock;
                else if (insert.Color.IsByLayer)
                    placed.Color = insert.Layer?.Color ?? ACadSharp.Color.Default;
                else
                    placed.Color = insert.Color;
            }

            if (needsWeight)
            {
                if (insert.LineWeight == LineWeightType.ByBlock)
                    placed.LineWeight = isTopLevel ? LineWeightType.W25 : LineWeightType.ByBlock;
                else if (insert.LineWeight == LineWeightType.ByLayer)
                    placed.LineWeight = insert.Layer != null && StyleResolver.IsExplicitLineweight(insert.Layer.LineWeight)
                        ? insert.Layer.LineWeight
                        : LineWeightType.W25;
                else
                    placed.LineWeight = insert.LineWeight;
            }

            if (needsTransparency)
            {
                if (insert.Transparency.IsByBlock)
                    placed.Transparency = isTopLevel ? Transparency.Opaque : Transparency.ByBlock;
                else if (insert.Transparency.IsByLayer)
                    placed.Transparency = StyleResolver.GetLayerTransparency(insert.Layer);
                else
                    placed.Transparency = insert.Transparency;
            }

            if (needsLineType)
            {
                if (StyleResolver.IsByBlockLineType(insert.LineType))
                    placed.LineType = insert.LineType;
                else if (insert.LineType == null ||
                         insert.LineType.Name.Equals(ACadSharp.Tables.LineType.ByLayerName, StringComparison.OrdinalIgnoreCase))
                {
                    if (insert.Layer?.LineType != null)
                        placed.LineType = insert.Layer.LineType;
                }
                else
                {
                    placed.LineType = insert.LineType;
                }
            }

            return placed;
        }

        private static void ClipExplodedCellGeometry(
            SceneGraph scene,
            Insert insert,
            Entity sourceEntity,
            CSMath.Transform cellTransform,
            Dictionary<ViewerLayer, int> layerDrawableCounts,
            int pendingInfiniteStart,
            IReadOnlyList<Vec2> clipBoundary,
            IReadOnlyList<Vec2>? excludedBoundary,
            LoadContext context)
        {
            if (!TryInvertMatrix4(cellTransform.Matrix, out var inverseCellMatrix))
                return;

            var isTopLevel = !context.CaptureBlockStyleInheritance;
            foreach (var layer in scene.Layers)
            {
                var startDrawable = layerDrawableCounts.TryGetValue(layer, out var previousCount) ? previousCount : 0;
                for (var drawableIndex = layer.Drawables.Count - 1; drawableIndex >= startDrawable; drawableIndex--)
                {
                    var mesh = layer.Drawables[drawableIndex];
                    var localVertices = new List<ViewerVertex>((int)mesh.vertexCount);
                    for (var i = 0; i < (int)mesh.vertexCount; i++)
                    {
                        var v = scene.Vertices[mesh.vertexOffset + i];
                        var origin = DxfCoordinateMap.OriginOffset;
                        var worldPos = new XYZ(v.Position.X + origin.X, v.Position.Y + origin.Y, v.Position.Z + origin.Z);
                        var localXyz = TransformPointMatrix(inverseCellMatrix, worldPos);
                        var localPos = new Vec3((float)localXyz.X, (float)localXyz.Y, (float)localXyz.Z);
                        var localNormal = TransformNormalMatrix(inverseCellMatrix, v.Normal);
                        localVertices.Add(new ViewerVertex(localPos, localNormal, v.TexCoord));
                    }
                    var localIndices = new List<ushort>((int)mesh.indexCount);
                    for (var i = 0; i < (int)mesh.indexCount; i++)
                        localIndices.Add(scene.Indices[(int)mesh.firstIndex + i]);

                    var clipped = ClipBlockMesh(mesh.primitiveType, localVertices, localIndices, clipBoundary, excludedBoundary);
                    if (clipped.Vertices.Count == 0)
                    {
                        layer.Drawables.RemoveAt(drawableIndex);
                        continue;
                    }

                    mesh.primitiveType = clipped.PrimitiveType;
                    mesh.vertexOffset = scene.Vertices.Count;
                    mesh.firstIndex = (uint)scene.Indices.Count;
                    mesh.indexCount = 0;
                    mesh.ExplicitEdgeIndices = null;
                    mesh.HasExplicitEdgeTopology = false;
                    mesh.SurfaceFaces = null;
                    foreach (var v in clipped.Vertices)
                    {
                        scene.Vertices.Add(new ViewerVertex(
                            TransformPoint(cellTransform, XYZ.Zero, v.Position),
                            TransformNormal(cellTransform, v.Normal),
                            v.TexCoord));
                    }
                    mesh.vertexCount = (uint)clipped.Vertices.Count;
                    if (mesh.EntityRanges.Count == 1)
                    {
                        var existing = mesh.EntityRanges[0];
                        mesh.EntityRanges[0] = new EntityGeometryRange(
                            existing.Entity,
                            0,
                            mesh.vertexCount,
                            0,
                            0,
                            default,
                            existing.DrawOrderKey,
                            existing.IsPlanar2D);
                    }
                }
            }

            if (context.PendingInfiniteLines.Count > pendingInfiniteStart)
            {
                var pendingToProcess = context.PendingInfiniteLines.GetRange(
                    pendingInfiniteStart,
                    context.PendingInfiniteLines.Count - pendingInfiniteStart);
                context.PendingInfiniteLines.RemoveRange(
                    pendingInfiniteStart,
                    context.PendingInfiniteLines.Count - pendingInfiniteStart);

                foreach (var pending in pendingToProcess)
                {
                    var localOrigin = TransformPointMatrix(inverseCellMatrix, pending.Origin);
                    var localDirection = TransformLinearVector(inverseCellMatrix, pending.Direction);
                    var styleInheritance = pending.StyleInheritance ?? BlockStyleInheritance.FromEntity(
                        pending.Source,
                        hasColorOverride: pending.ColorOverride.HasValue,
                        hasLineWidthOverride: pending.LineWidthOverride.HasValue);
                    var resolvedColor = pending.ColorOverride ?? StyleResolver.GetEntityColor(pending.Source);
                    var resolvedLineWidth = pending.LineWidthOverride ?? StyleResolver.GetLineWidth(pending.Source.LineWeight, pending.Source.Layer);
                    if (!TryAddClippedInfiniteLine(
                            scene,
                            pending.Layer,
                            localOrigin,
                            localDirection,
                            pending.BothDirections,
                            pending.Source,
                            resolvedColor,
                            resolvedLineWidth,
                            pending.LineTypeOverride,
                            pending.LineTypeScale,
                            pending.PatternScale,
                            styleInheritance,
                            cellTransform,
                            XYZ.Zero,
                            clipBoundary,
                            excludedBoundary,
                            context.CurrentDrawOrderPath,
                            context,
                            out var keepPending))
                    {
                        continue;
                    }

                    if (keepPending)
                    {
                        context.PendingInfiniteLines.Add(pending);
                    }
                    else if (!isTopLevel)
                    {
                        // Nested block template already registered any finite clipped meshes.
                    }
                }
            }
        }

        private static BlockTemplate GetOrBuildBlockTemplate(BlockRecord block, LoadContext context)
        {
            if (context.BlockTemplates.TryGetValue(block.Name, out var cached))
                return cached;

            if (!context.BlockTemplatesInProgress.Add(block.Name))
                throw new CyclicBlockReferenceException(block.Name);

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
            using var _ = DxfCoordinateMap.PushOriginOffset(XYZ.Zero);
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
                context.MaxHatchPatternSegments,
                context.PdfUnderlayRenderer,
                context.AllowDefaultPdfUnderlayRenderer);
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

            // Pre-index SORTENTSTABLE once in O(M) instead of calling GetSorterHandle O(M) per entity.
            var sorterByEntity = new Dictionary<Entity, ulong>(ReferenceEqualityComparer.Instance);
            var sorterByHandle = new Dictionary<ulong, ulong>();
            foreach (var sorter in sortEntitiesTable)
            {
                if (sorter.Entity == null)
                    continue;
                sorterByEntity.TryAdd(sorter.Entity, sorter.SortHandle);
                if (sorter.Entity.Handle != 0)
                    sorterByHandle.TryAdd(sorter.Entity.Handle, sorter.SortHandle);
            }

            return entities
                .Select(item =>
                {
                    ulong sortHandle;
                    if (sorterByEntity.TryGetValue(item.entity, out var byRef))
                        sortHandle = byRef;
                    else if (item.entity.Handle != 0 && sorterByHandle.TryGetValue(item.entity.Handle, out var byHandle))
                        sortHandle = byHandle;
                    else
                        sortHandle = item.entity.Handle;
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
            if (rowIndex == 0 && columnIndex == 0)
            {
                foreach (var issue in template.Issues)
                {
                    context.Issues.Add(new DxfLoadIssue(
                        issue.EntityType,
                        GeometryWriter.HandleOf(sourceEntity) ?? issue.EntityHandle,
                        issue.Kind,
                        issue.Message));
                }
            }

            var transform = insert.GetTransform();
            // MINSERT spacing is in block coordinates and follows the same transform as the block geometry.
            var arrayOffset = GetInsertArrayOffset(insert, transform, rowIndex, columnIndex);
            var clipFilter = context.TryGetXClipFilter(insert, out var xclip) && xclip.Enabled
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
                    Position = DxfCoordinateMap.Map(position),
                    Target = DxfCoordinateMap.Map(target)
                });
                loaded = true;
            }

            var isTopLevel = !context.CaptureBlockStyleInheritance;
            foreach (var piece in template.GeometryPieces)
            {
                var resolveByBlockAtThisInsert = piece.StyleInheritance.LineTypeIsByBlock &&
                                                !StyleResolver.IsByBlockLineType(insert.LineType);
                var shouldRetessellate = (!context.CaptureBlockStyleInheritance || resolveByBlockAtThisInsert) &&
                                          LinetypeApplier.NeedsInheritedBlockLinetypeRetessellation(piece);
                var primitiveType = piece.PrimitiveType;
                var vertices = piece.Vertices;
                var indices = piece.Indices;
                var alreadyClipped = false;
                // Always retessellate on the full unclipped path before XCLIP so clipped-out
                // intervals do not create phantom dashes or shift pattern station phase.
                if (clipBoundary is not null && !shouldRetessellate)
                {
                    var clipped = ClipBlockMesh(piece, clipBoundary, excludedBoundary);
                    primitiveType = clipped.PrimitiveType;
                    vertices = clipped.Vertices;
                    indices = clipped.Indices;
                    alreadyClipped = true;
                    if (vertices.Count == 0)
                        continue;
                }

                var layerName = StyleResolver.EffectiveBlockLayerName(piece.LayerName, insert);
                var adoptsLayer = StyleResolver.AdoptsInsertLayer(piece.LayerName, layerName);
                var layer = GeometryWriter.GetLayer(scene, layerName);
                var (color, lineWidth, styleInheritance) = piece.StyleInheritance.ResolveStyleForInsert(
                    piece.Color,
                    piece.LineWidth,
                    insert,
                    adoptsLayer,
                    isTopLevel);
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

                if (clipBoundary is not null && !alreadyClipped)
                {
                    var clipped = ClipBlockMesh(piece, clipBoundary, excludedBoundary);
                    primitiveType = clipped.PrimitiveType;
                    vertices = clipped.Vertices;
                    indices = clipped.Indices;
                    if (vertices.Count == 0)
                        continue;
                }

                var renderState = piece.RenderState.Clone();
                renderState.AssignedLineType = piece.StyleInheritance.LineTypeIsByBlock
                    ? StyleResolver.MapLineType(
                        StyleResolver.IsByBlockLineType(insert.LineType)
                            ? insert.LineType
                            : StyleResolver.ResolveLinetype(insert))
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
                    ExplicitEdgeIndices = clipBoundary is null && piece.ExplicitEdgeIndices is not null ? new List<ushort>(piece.ExplicitEdgeIndices) : null,
                    HasExplicitEdgeTopology = clipBoundary is null && piece.HasExplicitEdgeTopology,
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

                var isMirrored = ComputeLinearDeterminant(transform.Matrix) < -1e-12;
                if (isMirrored && primitiveType is GeometryPrimitive.Triangles or GeometryPrimitive.TriangleStrip or GeometryPrimitive.TriangleFan)
                {
                    if (primitiveType == GeometryPrimitive.Triangles && indices.Count > 0)
                    {
                        foreach (var vertex in vertices)
                        {
                            scene.Vertices.Add(new ViewerVertex(
                                TransformPoint(transform, arrayOffset, vertex.Position),
                                TransformNormal(transform, vertex.Normal),
                                vertex.TexCoord));
                        }
                        geometry.vertexCount = (uint)vertices.Count;
                        for (var i = 0; i + 2 < indices.Count; i += 3)
                        {
                            scene.Indices.Add(indices[i]);
                            scene.Indices.Add(indices[i + 2]);
                            scene.Indices.Add(indices[i + 1]);
                        }
                        geometry.indexCount = (uint)(indices.Count - indices.Count % 3);
                    }
                    else
                    {
                        geometry.primitiveType = GeometryPrimitive.Triangles;
                        // Mirroring swaps the second and third vertices of each unindexed
                        // triangle. Keep masked 3DFACE perimeter references on the same corners.
                        if (renderState.IsFace3DFill && geometry.ExplicitEdgeIndices is { } sides)
                        {
                            for (var i = 0; i < sides.Count; i++)
                            {
                                var index = sides[i];
                                sides[i] = (ushort)(index % 3 == 1 ? index + 1 : index % 3 == 2 ? index - 1 : index);
                            }
                        }
                        var emitted = 0u;
                        foreach (var (first, second, third) in EnumerateTriangles(primitiveType, vertices, indices))
                        {
                            scene.Vertices.Add(new ViewerVertex(
                                TransformPoint(transform, arrayOffset, first.Position),
                                TransformNormal(transform, first.Normal),
                                first.TexCoord));
                            scene.Vertices.Add(new ViewerVertex(
                                TransformPoint(transform, arrayOffset, third.Position),
                                TransformNormal(transform, third.Normal),
                                third.TexCoord));
                            scene.Vertices.Add(new ViewerVertex(
                                TransformPoint(transform, arrayOffset, second.Position),
                                TransformNormal(transform, second.Normal),
                                second.TexCoord));
                            emitted += 3;
                        }
                        geometry.vertexCount = emitted;
                    }
                }
                else
                {
                    foreach (var vertex in vertices)
                    {
                        scene.Vertices.Add(new ViewerVertex(
                            TransformPoint(transform, arrayOffset, vertex.Position),
                            TransformNormal(transform, vertex.Normal),
                            vertex.TexCoord));
                    }

                    geometry.vertexCount = (uint)vertices.Count;
                    if (indices.Count > 0)
                    {
                        scene.Indices.AddRange(indices);
                        geometry.indexCount = (uint)indices.Count;
                    }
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
                // Keep StyleSource on the original entity so ByBlock on one property cannot
                // overwrite an explicit value on another property.
                var styleSource = infinite.StyleSource;
                var baseColor = infinite.ResolvedColor ?? StyleResolver.GetEntityColor(styleSource);
                var baseLineWidth = infinite.ResolvedLineWidth ?? StyleResolver.GetLineWidth(styleSource.LineWeight, styleSource.Layer);
                var (resolvedColor, resolvedLineWidth, styleInheritance) = infinite.StyleInheritance.ResolveStyleForInsert(
                    baseColor,
                    baseLineWidth,
                    insert,
                    adoptsLayer,
                    isTopLevel);
                uint? colorOverride = resolvedColor;
                float? lineWidthOverride = resolvedLineWidth;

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

                if (clipBoundary is not null)
                {
                    var drawOrderKey = context.CurrentDrawOrderPath?.Append(cellOrder).Append(0);
                    if (TryAddClippedInfiniteLine(
                            scene,
                            layer,
                            infinite.Origin,
                            infinite.Direction,
                            infinite.BothDirections,
                            styleSource,
                            resolvedColor,
                            resolvedLineWidth,
                            lineTypeOverride,
                            infinite.LineTypeScale,
                            infinite.PatternScale,
                            styleInheritance,
                            transform,
                            arrayOffset,
                            clipBoundary,
                            excludedBoundary,
                            drawOrderKey,
                            context,
                            out var keepPending))
                    {
                        loaded = true;
                        if (!keepPending)
                            continue;
                    }
                    else
                    {
                        continue;
                    }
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
                insert,
                transform,
                arrayOffset,
                visibleBoundary,
                cellOrder,
                context);
        }

        private static void AddXClipFrameLoop(
            SceneGraph scene,
            ViewerLayer layer,
            Insert insert,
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
            if (context.CaptureBlockStyleInheritance)
                context.BlockStyleByGeometry[frame] = BlockStyleInheritance.FromEntity(insert);

            foreach (var point in boundary)
            {
                var world = TransformPoint(transform, arrayOffset, new Vec3((float)point.X, (float)point.Y, 0));
                scene.Vertices.Add(new ViewerVertex(world, Vec3.UnitZ));
            }

            frame.vertexCount = (uint)boundary.Count;
            scene.InstanceAttributes.Add(new ViewerInstanceAttribute
            {
                Color = StyleResolver.GetEntityColor(insert),
                LineWidth = StyleResolver.GetLineWidth(insert.LineWeight, insert.Layer),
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

            var activeOriginOffset = DxfCoordinateMap.OriginOffset;
            Vec3 TransformInherited(Vec3 point)
            {
                using (DxfCoordinateMap.PushOriginOffset(activeOriginOffset))
                    return TransformPoint(transform, arrayOffset, point);
            }

            // Nested bake may resolve ByBlock at this INSERT; clear LTYPE inheritance so an outer
            // INSERT cannot retessellate with a different style. Color/weight ByBlock still propagate.
            var bakedStyle = styleInheritance.WithResolvedLineType();
            void RegisterInheritedMesh(ViewerMesh mesh)
            {
                if (context.CaptureBlockStyleInheritance)
                    context.BlockStyleByGeometry[mesh] = bakedStyle;
            }

            var drawableStart = layer.Drawables.Count;
            using var blockLocalOriginScope = DxfCoordinateMap.PushOriginOffset(XYZ.Zero);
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

                    var isMirroredWide = ComputeLinearDeterminant(transform.Matrix) < -1e-12;
                    if (isMirroredWide && clipped.PrimitiveType == GeometryPrimitive.Triangles)
                    {
                        for (var vi = 0; vi + 2 < clipped.Vertices.Count; vi += 3)
                        {
                            var a = clipped.Vertices[vi];
                            var b = clipped.Vertices[vi + 1];
                            var c = clipped.Vertices[vi + 2];
                            scene.Vertices.Add(new ViewerVertex(TransformInherited(a.Position), TransformNormal(transform, a.Normal), a.TexCoord));
                            scene.Vertices.Add(new ViewerVertex(TransformInherited(c.Position), TransformNormal(transform, c.Normal), c.TexCoord));
                            scene.Vertices.Add(new ViewerVertex(TransformInherited(b.Position), TransformNormal(transform, b.Normal), b.TexCoord));
                        }
                    }
                    else
                    {
                        foreach (var vertex in clipped.Vertices)
                        {
                            scene.Vertices.Add(new ViewerVertex(
                                TransformInherited(vertex.Position),
                                TransformNormal(transform, vertex.Normal),
                                vertex.TexCoord));
                        }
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
                    transformPoint: clipBoundary is null ? TransformInherited : null,
                    drawOrderKey: drawOrderKey,
                    isPlanar2D: piece.IsPlanar2D,
                    renderStateTemplate: piece.RenderState))
            {
                if (clipBoundary is not null)
                {
                    for (var i = layer.Drawables.Count - 1; i >= drawableStart; i--)
                    {
                        var generated = layer.Drawables[i];
                        var localVertices = new List<ViewerVertex>((int)generated.vertexCount);
                        for (var vi = 0; vi < (int)generated.vertexCount; vi++)
                            localVertices.Add(scene.Vertices[generated.vertexOffset + vi]);
                        var clipped = ClipBlockMesh(generated.primitiveType, localVertices, clipBoundary, excludedBoundary);
                        if (clipped.Vertices.Count == 0)
                        {
                            layer.Drawables.RemoveAt(i);
                            continue;
                        }
                        generated.primitiveType = clipped.PrimitiveType;
                        generated.vertexOffset = scene.Vertices.Count;
                        generated.indexCount = 0;
                        generated.ExplicitEdgeIndices = null;
                        generated.HasExplicitEdgeTopology = false;
                        generated.SurfaceFaces = null;
                        foreach (var v in clipped.Vertices)
                            scene.Vertices.Add(new ViewerVertex(TransformInherited(v.Position), TransformNormal(transform, v.Normal), v.TexCoord));
                        generated.vertexCount = (uint)clipped.Vertices.Count;
                    }
                }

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
                    "Inherited linetype pattern exceeds supported buffer capacity; keeping continuous block path.");
                return false;
            }
            if (dashes.Count == 0 && dots.Count == 0)
            {
                // Gap-only inherited pattern: keep the insert loaded without a continuous stroke.
                return pattern.All(length => length < -Epsilon);
            }

            if (clipBoundary is not null)
            {
                var clippedDashVerts = new List<ViewerVertex>();
                foreach (var (start, end) in dashes)
                    AppendClippedSegment(clippedDashVerts, new ViewerVertex(start), new ViewerVertex(end), clipBoundary, excludedBoundary);
                dashes.Clear();
                for (var i = 0; i + 1 < clippedDashVerts.Count; i += 2)
                    dashes.Add((clippedDashVerts[i].Position, clippedDashVerts[i + 1].Position));

                dots = dots.Where(point => IsInsideXClip(point, clipBoundary, excludedBoundary)).ToList();
                if (dashes.Count == 0 && dots.Count == 0)
                {
                    // Everything was clipped out; report handled so it does not fall back to unclipped continuous.
                    return true;
                }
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
            IReadOnlyList<Vec2>? excludedBoundary) =>
            ClipBlockMesh(piece.PrimitiveType, piece.Vertices, piece.Indices, boundary, excludedBoundary);

        private static ClippedBlockMesh ClipBlockMesh(
            GeometryPrimitive primitiveType,
            IReadOnlyList<ViewerVertex> sourceVertices,
            IReadOnlyList<ushort> sourceIndices,
            IReadOnlyList<Vec2> boundary,
            IReadOnlyList<Vec2>? excludedBoundary)
        {
            if (sourceIndices.Count > 0 &&
                primitiveType is GeometryPrimitive.Triangles or GeometryPrimitive.TriangleStrip or GeometryPrimitive.TriangleFan)
            {
                var indexedVertices = new List<ViewerVertex>();
                foreach (var (first, second, third) in EnumerateTriangles(primitiveType, sourceVertices, sourceIndices))
                    AppendClippedTriangle(indexedVertices, first, second, third, boundary, excludedBoundary);
                return new ClippedBlockMesh
                {
                    PrimitiveType = GeometryPrimitive.Triangles,
                    Vertices = indexedVertices,
                    Indices = []
                };
            }

            return ClipBlockMesh(primitiveType, sourceVertices, boundary, excludedBoundary);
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
            GeometryPrimitive primitiveType,
            IReadOnlyList<ViewerVertex> vertices,
            IReadOnlyList<ushort> indices)
        {
            ViewerVertex GetVertex(int index) =>
                index >= 0 && index < vertices.Count
                    ? vertices[index]
                    : default;

            if (indices.Count > 0)
            {
                switch (primitiveType)
                {
                    case GeometryPrimitive.Triangles:
                        for (var i = 0; i + 2 < indices.Count; i += 3)
                            yield return (GetVertex(indices[i]), GetVertex(indices[i + 1]), GetVertex(indices[i + 2]));
                        yield break;
                    case GeometryPrimitive.TriangleStrip:
                        for (var i = 2; i < indices.Count; i++)
                        {
                            var a = GetVertex(indices[i - 2]);
                            var b = GetVertex(indices[i - 1]);
                            var c = GetVertex(indices[i]);
                            yield return (i % 2 == 0 ? a : b, i % 2 == 0 ? b : a, c);
                        }
                        yield break;
                    case GeometryPrimitive.TriangleFan:
                        for (var i = 2; i < indices.Count; i++)
                            yield return (GetVertex(indices[0]), GetVertex(indices[i - 1]), GetVertex(indices[i]));
                        yield break;
                }
            }

            foreach (var triangle in EnumerateTriangles(primitiveType, vertices))
                yield return triangle;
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
            {
                if (Vec3.Cross(second.Position - first.Position, third.Position - first.Position).LengthSquared > 1e-12f)
                    AppendClippedVerticalTriangle(output, first, second, third, boundary, excludedBoundary);
                return;
            }
            var reversed = triangleArea < 0;
            if (reversed)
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
                    var v0 = InterpolateTriangle(first, second, third, one);
                    var v1 = InterpolateTriangle(first, second, third, two);
                    var v2 = InterpolateTriangle(first, second, third, three);
                    output.Add(v0);
                    if (reversed)
                    {
                        output.Add(v2);
                        output.Add(v1);
                    }
                    else
                    {
                        output.Add(v1);
                        output.Add(v2);
                    }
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
            // Autodesk DXF INSERT (MINSERT) groups 44/45 are unscaled OCS column/row spacings
            // rotated by group 50 (Rotation) in the insert's OCS plane (group 210 Normal).
            var cos = Math.Cos(insert.Rotation);
            var sin = Math.Sin(insert.Rotation);
            var colOffset = column * insert.ColumnSpacing;
            var rowOffset = row * insert.RowSpacing;
            var ocsOffset = new XYZ(
                colOffset * cos - rowOffset * sin,
                colOffset * sin + rowOffset * cos,
                0.0);
            return DxfGeometryTransform.OcsToWorld(ocsOffset, insert.Normal);
        }

        private static double ComputeLinearDeterminant(CSMath.Matrix4 m)
        {
            var c0x = m.M11 * m.M22 - m.M12 * m.M21;
            var c0y = m.M12 * m.M20 - m.M10 * m.M22;
            var c0z = m.M10 * m.M21 - m.M11 * m.M20;
            return m.M00 * c0x + m.M01 * c0y + m.M02 * c0z;
        }

        private static Vec3 TransformNormal(CSMath.Transform transform, Vec3 normal) =>
            TransformNormalMatrix(transform.Matrix, normal);

        private static Vec3 TransformNormalMatrix(CSMath.Matrix4 m, Vec3 normal)
        {
            // Transform vertex normals by the inverse-transpose of the linear 3x3 part
            // using its cofactor matrix (row-vector convention matching CSMath.Matrix4).
            var c0x = m.M11 * m.M22 - m.M12 * m.M21;
            var c0y = m.M12 * m.M20 - m.M10 * m.M22;
            var c0z = m.M10 * m.M21 - m.M11 * m.M20;
            var c1x = m.M21 * m.M02 - m.M22 * m.M01;
            var c1y = m.M22 * m.M00 - m.M20 * m.M02;
            var c1z = m.M20 * m.M01 - m.M21 * m.M00;
            var c2x = m.M01 * m.M12 - m.M02 * m.M11;
            var c2y = m.M02 * m.M10 - m.M00 * m.M12;
            var c2z = m.M00 * m.M11 - m.M01 * m.M10;

            var det = m.M00 * c0x + m.M01 * c0y + m.M02 * c0z;
            var sign = det < -1e-12 ? -1.0 : 1.0;
            var rx = (normal.X * c0x + normal.Y * c1x + normal.Z * c2x) * sign;
            var ry = (normal.X * c0y + normal.Y * c1y + normal.Z * c2y) * sign;
            var rz = (normal.X * c0z + normal.Y * c1z + normal.Z * c2z) * sign;
            var lenSq = rx * rx + ry * ry + rz * rz;
            if (double.IsFinite(lenSq) && lenSq > 1e-12)
            {
                var invLen = 1.0 / Math.Sqrt(lenSq);
                return new Vec3((float)(rx * invLen), (float)(ry * invLen), (float)(rz * invLen));
            }
            return TransformDirectionMatrix(m, normal);
        }

        private static Vec3 TransformPoint(CSMath.Transform transform, XYZ offset, Vec3 point)
        {
            var local = new XYZ(point.X, point.Y, point.Z);
            var world = transform.ApplyTransform(local) + offset;
            return DxfCoordinateMap.Map(world);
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

        private static void AppendClippedVerticalTriangle(
            List<ViewerVertex> output,
            ViewerVertex first,
            ViewerVertex second,
            ViewerVertex third,
            IReadOnlyList<Vec2> boundary,
            IReadOnlyList<Vec2>? excludedBoundary)
        {
            var p0 = new Vec2(first.Position.X, first.Position.Y);
            var p1 = new Vec2(second.Position.X, second.Position.Y);
            var p2 = new Vec2(third.Position.X, third.Position.Y);
            var d01 = p1 - p0;
            var d12 = p2 - p1;
            var d20 = p0 - p2;
            var best = d01;
            if (d12.LengthSquared > best.LengthSquared)
                best = d12;
            if (d20.LengthSquared > best.LengthSquared)
                best = d20;
            var bestLenSq = best.LengthSquared;
            if (bestLenSq <= (float)(Epsilon * Epsilon))
            {
                // Fully vertical edge-on column (constant XY): keep if its XY point is inside the clip.
                if (IsInsideXClip(first.Position, boundary, excludedBoundary))
                {
                    output.Add(first);
                    output.Add(second);
                    output.Add(third);
                }
                return;
            }

            var invLen = 1f / MathF.Sqrt(bestLenSq);
            var axis = new Vec2(best.X * invLen, best.Y * invLen);
            var origin2 = p0;
            var s0 = 0f;
            var s1 = (p1.X - origin2.X) * axis.X + (p1.Y - origin2.Y) * axis.Y;
            var s2 = (p2.X - origin2.X) * axis.X + (p2.Y - origin2.Y) * axis.Y;
            var sMin = Math.Min(s0, Math.Min(s1, s2));
            var sMax = Math.Max(s0, Math.Max(s1, s2));
            var span = sMax - sMin;
            if (span <= (float)Epsilon)
            {
                if (IsInsideXClip(first.Position, boundary, excludedBoundary))
                {
                    output.Add(first);
                    output.Add(second);
                    output.Add(third);
                }
                return;
            }

            var segStart = origin2 + axis * sMin;
            var segDir = axis * span;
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
                    var denominator = segDir.X * edge.Y - segDir.Y * edge.X;
                    if (Math.Abs(denominator) <= Epsilon)
                        continue;
                    var offset = a - segStart;
                    var t = (offset.X * edge.Y - offset.Y * edge.X) / denominator;
                    var u = (offset.X * segDir.Y - offset.Y * segDir.X) / denominator;
                    if (t > Epsilon && t < 1 - Epsilon && u >= -Epsilon && u <= 1 + Epsilon)
                        parameters.Add(t);
                }
            }

            parameters.Sort();
            for (var i = 1; i < parameters.Count; i++)
            {
                var tLow = parameters[i - 1];
                var tHigh = parameters[i];
                if (tHigh - tLow <= Epsilon)
                    continue;
                var tMid = (tLow + tHigh) * 0.5;
                var mid2 = segStart + segDir * (float)tMid;
                if (!IsInsideXClip(new Vec3(mid2.X, mid2.Y, 0), boundary, excludedBoundary))
                    continue;

                var sLow = (float)(sMin + tLow * span);
                var sHigh = (float)(sMin + tHigh * span);
                var poly = new List<ViewerVertex>(6) { first, second, third };
                poly = ClipPolygonAgainstAxisBound(poly, origin2, axis, sLow, keepGreaterOrEqual: true);
                if (poly.Count >= 3)
                    poly = ClipPolygonAgainstAxisBound(poly, origin2, axis, sHigh, keepGreaterOrEqual: false);
                for (var k = 1; k + 1 < poly.Count; k++)
                {
                    output.Add(poly[0]);
                    output.Add(poly[k]);
                    output.Add(poly[k + 1]);
                }
            }
        }

        private static List<ViewerVertex> ClipPolygonAgainstAxisBound(
            List<ViewerVertex> input,
            Vec2 origin2,
            Vec2 axis,
            float bound,
            bool keepGreaterOrEqual)
        {
            var output = new List<ViewerVertex>(input.Count + 2);
            if (input.Count == 0)
                return output;

            float Dist(ViewerVertex v)
            {
                var proj = (v.Position.X - origin2.X) * axis.X + (v.Position.Y - origin2.Y) * axis.Y;
                return keepGreaterOrEqual ? proj - bound : bound - proj;
            }

            var prev = input[^1];
            var prevDist = Dist(prev);
            var prevInside = prevDist >= -(float)Epsilon;
            for (var i = 0; i < input.Count; i++)
            {
                var curr = input[i];
                var currDist = Dist(curr);
                var currInside = currDist >= -(float)Epsilon;
                if (currInside != prevInside)
                {
                    var denom = prevDist - currDist;
                    var t = Math.Abs(denom) > 1e-12f ? Math.Clamp(prevDist / denom, 0f, 1f) : 0f;
                    output.Add(InterpolateVertex(prev, curr, t));
                }
                if (currInside)
                    output.Add(curr);
                prev = curr;
                prevDist = currDist;
                prevInside = currInside;
            }
            return output;
        }

        private static bool TryAddClippedInfiniteLine(
            SceneGraph scene,
            ViewerLayer layer,
            XYZ localOrigin,
            XYZ localDirection,
            bool bothDirections,
            Entity styleSource,
            uint color,
            float lineWidth,
            ACadSharp.Tables.LineType? lineTypeOverride,
            double lineTypeScale,
            double patternScale,
            BlockStyleInheritance styleInheritance,
            CSMath.Transform transform,
            XYZ arrayOffset,
            IReadOnlyList<Vec2> boundary,
            IReadOnlyList<Vec2>? excludedBoundary,
            EntityDrawOrderKey? drawOrderKey,
            LoadContext context,
            out bool keepPending)
        {
            keepPending = false;
            var dirLen = localDirection.GetLength();
            if (!double.IsFinite(dirLen) || dirLen <= Epsilon)
                return false;

            var unitDir = new XYZ(localDirection.X / dirLen, localDirection.Y / dirLen, localDirection.Z / dirLen);
            var xyLenSq = unitDir.X * unitDir.X + unitDir.Y * unitDir.Y;
            if (xyLenSq <= Epsilon * Epsilon)
            {
                // Line parallel to block Z axis: keep infinite if its XY pierce point is inside the clip.
                keepPending = IsInsideXClip(new Vec3((float)localOrigin.X, (float)localOrigin.Y, 0), boundary, excludedBoundary);
                return true;
            }

            var parameters = new List<double>();
            if (!bothDirections)
                parameters.Add(0.0);

            var boundaryCount = excludedBoundary is null ? 1 : 2;
            for (var boundaryIndex = 0; boundaryIndex < boundaryCount; boundaryIndex++)
            {
                var clipPath = boundaryIndex == 0 ? boundary : excludedBoundary!;
                for (var i = 0; i < clipPath.Count; i++)
                {
                    var a = clipPath[i];
                    var b = clipPath[(i + 1) % clipPath.Count];
                    var edgeX = (double)b.X - a.X;
                    var edgeY = (double)b.Y - a.Y;
                    var denom = unitDir.X * edgeY - unitDir.Y * edgeX;
                    if (Math.Abs(denom) <= Epsilon)
                        continue;
                    var offsetX = a.X - localOrigin.X;
                    var offsetY = a.Y - localOrigin.Y;
                    var t = (offsetX * edgeY - offsetY * edgeX) / denom;
                    var u = (offsetX * unitDir.Y - offsetY * unitDir.X) / denom;
                    if (u >= -Epsilon && u <= 1 + Epsilon && (bothDirections || t >= -Epsilon))
                        parameters.Add(bothDirections ? t : Math.Max(0.0, t));
                }
            }

            if (parameters.Count < 2)
                return true;

            parameters.Sort();
            var unique = new List<double>(parameters.Count);
            foreach (var value in parameters)
            {
                if (unique.Count == 0 || Math.Abs(value - unique[^1]) > Epsilon)
                    unique.Add(value);
            }

            var transformedOrigin = TransformPoint(transform, arrayOffset, new Vec3((float)localOrigin.X, (float)localOrigin.Y, (float)localOrigin.Z));
            var worldDirection = TransformLinearVector(transform.Matrix, unitDir);
            var worldDirLen = worldDirection.GetLength();
            var directionalScale = worldDirLen > Epsilon ? worldDirLen : 1.0;
            var worldUnitDir = worldDirLen > Epsilon
                ? new Vec3((float)(worldDirection.X / worldDirLen), (float)(worldDirection.Y / worldDirLen), (float)(worldDirection.Z / worldDirLen))
                : Vec3.UnitX;

            var effectiveScale = StyleResolver.EffectiveLineTypeScale(scene, lineTypeScale) *
                                 directionalScale *
                                 (double.IsFinite(patternScale) && patternScale > Epsilon ? patternScale : 1.0);
            var resolvedLineType = lineTypeOverride ?? StyleResolver.ResolveLinetype(styleSource);
            var pattern = LinetypeApplier.BuildSimpleLinetypePattern(resolvedLineType, effectiveScale);

            var dashPoints = new List<ViewerVertex>();
            var dotPoints = new List<ViewerVertex>();
            for (var i = 1; i < unique.Count; i++)
            {
                var tLow = unique[i - 1];
                var tHigh = unique[i];
                if (tHigh - tLow <= Epsilon)
                    continue;
                var tMid = (tLow + tHigh) * 0.5;
                var midPt = new Vec3(
                    (float)(localOrigin.X + unitDir.X * tMid),
                    (float)(localOrigin.Y + unitDir.Y * tMid),
                    0);
                if (!IsInsideXClip(midPt, boundary, excludedBoundary))
                    continue;

                if (pattern == null)
                {
                    var p0 = TransformPoint(transform, arrayOffset, new Vec3(
                        (float)(localOrigin.X + unitDir.X * tLow),
                        (float)(localOrigin.Y + unitDir.Y * tLow),
                        (float)(localOrigin.Z + unitDir.Z * tLow)));
                    var p1 = TransformPoint(transform, arrayOffset, new Vec3(
                        (float)(localOrigin.X + unitDir.X * tHigh),
                        (float)(localOrigin.Y + unitDir.Y * tHigh),
                        (float)(localOrigin.Z + unitDir.Z * tHigh)));
                    dashPoints.Add(new ViewerVertex(p0));
                    dashPoints.Add(new ViewerVertex(p1));
                }
                else
                {
                    var dashes = new List<(Vec3 Start, Vec3 End)>();
                    var dots = new List<Vec3>();
                    if (LinetypeApplier.ApplyLinetypePatternToRay(
                            transformedOrigin,
                            worldUnitDir,
                            tLow * directionalScale,
                            tHigh * directionalScale,
                            pattern,
                            dashes,
                            dots,
                            maxPrimitives: 200_000))
                    {
                        foreach (var (s, e) in dashes)
                        {
                            dashPoints.Add(new ViewerVertex(s));
                            dashPoints.Add(new ViewerVertex(e));
                        }
                        foreach (var d in dots)
                            dotPoints.Add(new ViewerVertex(d));
                    }
                    else
                    {
                        var p0 = TransformPoint(transform, arrayOffset, new Vec3(
                            (float)(localOrigin.X + unitDir.X * tLow),
                            (float)(localOrigin.Y + unitDir.Y * tLow),
                            (float)(localOrigin.Z + unitDir.Z * tLow)));
                        var p1 = TransformPoint(transform, arrayOffset, new Vec3(
                            (float)(localOrigin.X + unitDir.X * tHigh),
                            (float)(localOrigin.Y + unitDir.Y * tHigh),
                            (float)(localOrigin.Z + unitDir.Z * tHigh)));
                        dashPoints.Add(new ViewerVertex(p0));
                        dashPoints.Add(new ViewerVertex(p1));
                    }
                }
            }

            void Emit(GeometryPrimitive primitive, List<ViewerVertex> verts)
            {
                if (verts.Count == 0)
                    return;
                var mesh = new ViewerMesh
                {
                    vertexOffset = scene.Vertices.Count,
                    primitiveType = primitive,
                    firstInstance = (uint)scene.InstanceAttributes.Count,
                    RenderState = new GeometryRenderState
                    {
                        AssignedLineType = CadViewer3D.Mathematics.LineType.Continuous,
                        PointMarkerStyle = primitive == GeometryPrimitive.Points
                            ? CadViewer3D.Scene.PointMarkerStyle.Native
                            : CadViewer3D.Scene.PointMarkerStyle.AutoCad
                    },
                    DrawOrderKey = drawOrderKey,
                    IsPlanar2D = false
                };
                layer.Drawables.Add(mesh);
                if (context.CaptureBlockStyleInheritance)
                    context.BlockStyleByGeometry[mesh] = styleInheritance;
                scene.Vertices.AddRange(verts);
                mesh.vertexCount = (uint)verts.Count;
                scene.InstanceAttributes.Add(new ViewerInstanceAttribute
                {
                    Color = color,
                    LineWidth = lineWidth,
                    primitiveType = (int)primitive
                });
            }

            Emit(GeometryPrimitive.Lines, dashPoints);
            Emit(GeometryPrimitive.Points, dotPoints);
            return true;
        }

        private static bool TryInvertMatrix4(CSMath.Matrix4 m, out CSMath.Matrix4 inverse)
        {
            inverse = CSMath.Matrix4.Identity;
            // CSMath.Matrix4 stores column j in M{j}{row} and translation in column 3 (M30..M32),
            // matching TransformPointMatrix's M * [x, y, z, 1]^T convention.
            var a = new double[4, 8]
            {
                { m.M00, m.M10, m.M20, m.M30, 1, 0, 0, 0 },
                { m.M01, m.M11, m.M21, m.M31, 0, 1, 0, 0 },
                { m.M02, m.M12, m.M22, m.M32, 0, 0, 1, 0 },
                { m.M03, m.M13, m.M23, m.M33, 0, 0, 0, 1 }
            };

            for (var col = 0; col < 4; col++)
            {
                var pivotRow = col;
                var maxAbs = Math.Abs(a[col, col]);
                for (var row = col + 1; row < 4; row++)
                {
                    var abs = Math.Abs(a[row, col]);
                    if (abs > maxAbs)
                    {
                        maxAbs = abs;
                        pivotRow = row;
                    }
                }
                if (!double.IsFinite(maxAbs) || maxAbs <= 1e-12)
                {
                    // Fallback for degenerate 2D ZScale = 0 inserts: invert the XY affine block.
                    var det2 = m.M00 * m.M11 - m.M10 * m.M01;
                    if (!double.IsFinite(det2) || Math.Abs(det2) <= 1e-12)
                        return false;
                    var invDet2 = 1.0 / det2;
                    var i00 = m.M11 * invDet2;
                    var i10 = -m.M10 * invDet2;
                    var i01 = -m.M01 * invDet2;
                    var i11 = m.M00 * invDet2;
                    inverse = new CSMath.Matrix4(
                        i00, i10, 0, -(i00 * m.M30 + i10 * m.M31),
                        i01, i11, 0, -(i01 * m.M30 + i11 * m.M31),
                        0, 0, 1, -m.M32,
                        0, 0, 0, 1);
                    return true;
                }
                if (pivotRow != col)
                {
                    for (var j = 0; j < 8; j++)
                        (a[col, j], a[pivotRow, j]) = (a[pivotRow, j], a[col, j]);
                }

                var pivot = a[col, col];
                for (var j = 0; j < 8; j++)
                    a[col, j] /= pivot;

                for (var row = 0; row < 4; row++)
                {
                    if (row == col)
                        continue;
                    var factor = a[row, col];
                    for (var j = 0; j < 8; j++)
                        a[row, j] -= factor * a[col, j];
                }
            }

            inverse = new CSMath.Matrix4(
                a[0, 4], a[0, 5], a[0, 6], a[0, 7],
                a[1, 4], a[1, 5], a[1, 6], a[1, 7],
                a[2, 4], a[2, 5], a[2, 6], a[2, 7],
                a[3, 4], a[3, 5], a[3, 6], a[3, 7]);
            return true;
        }

        private static Vec3 TransformPointMatrix(CSMath.Matrix4 matrix, Vec3 point) =>
            new(
                (float)(matrix.M00 * point.X + matrix.M10 * point.Y + matrix.M20 * point.Z + matrix.M30),
                (float)(matrix.M01 * point.X + matrix.M11 * point.Y + matrix.M21 * point.Z + matrix.M31),
                (float)(matrix.M02 * point.X + matrix.M12 * point.Y + matrix.M22 * point.Z + matrix.M32));

        private static XYZ TransformPointMatrix(CSMath.Matrix4 matrix, XYZ point) =>
            new(
                matrix.M00 * point.X + matrix.M10 * point.Y + matrix.M20 * point.Z + matrix.M30,
                matrix.M01 * point.X + matrix.M11 * point.Y + matrix.M21 * point.Z + matrix.M31,
                matrix.M02 * point.X + matrix.M12 * point.Y + matrix.M22 * point.Z + matrix.M32);

        private static Vec3 TransformDirectionMatrix(CSMath.Matrix4 matrix, Vec3 direction)
        {
            var result = new Vec3(
                (float)(matrix.M00 * direction.X + matrix.M10 * direction.Y + matrix.M20 * direction.Z),
                (float)(matrix.M01 * direction.X + matrix.M11 * direction.Y + matrix.M21 * direction.Z),
                (float)(matrix.M02 * direction.X + matrix.M12 * direction.Y + matrix.M22 * direction.Z));
            return result.LengthSquared > 1e-12f ? result.Normalized() : Vec3.UnitZ;
        }

        private static XYZ TransformLinearVector(CSMath.Matrix4 matrix, XYZ vector) =>
            new(
                matrix.M00 * vector.X + matrix.M10 * vector.Y + matrix.M20 * vector.Z,
                matrix.M01 * vector.X + matrix.M11 * vector.Y + matrix.M21 * vector.Z,
                matrix.M02 * vector.X + matrix.M12 * vector.Y + matrix.M22 * vector.Z);
    }
}
