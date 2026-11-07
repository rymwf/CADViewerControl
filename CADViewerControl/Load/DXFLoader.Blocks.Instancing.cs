using OpenTK.Graphics.OpenGL;
using netDxf;
using netDxf.Blocks;
using netDxf.Entities;
using GpuVector3 = OpenTK.Mathematics.Vector3;
using SceneGraph = CadViewer3D.Scene.Scene;
using ViewerMesh = CadViewer3D.Scene.Mesh;
using ViewerVertex = CadViewer3D.Scene.Vertex;
using ViewerInstanceAttribute = CadViewer3D.Scene.InstanceAttribute;
using CadViewer3D;

namespace CadViewer3D.Load
{
    internal static partial class DXFLoader
    {
        private static bool AddEntity(
            SceneGraph scene,
            Insert insert,
            EntityObject sourceEntity,
            LoadContext context)
        {
            if (insert.Block == null)
                return false;

            // Attribute text still goes through explode until attribute baking is implemented.
            if (insert.Attributes.Count > 0)
            {
                context.InsertExplodeFallbacks++;
                return AddInsertByExplode(scene, insert, sourceEntity, context);
            }

            try
            {
                var template = GetOrBuildBlockTemplate(insert.Block, context);
                if (template.RequiresExplode)
                {
                    context.InsertExplodeFallbacks++;
                    return AddInsertByExplode(scene, insert, sourceEntity, context);
                }

                context.InsertTemplateInstantiations++;
                return InstantiateBlockTemplate(scene, template, insert, sourceEntity, context);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                System.Diagnostics.Trace.WriteLine($"Block template path failed for '{insert.Block.Name}', falling back to Explode: {exception.Message}");
                context.InsertExplodeFallbacks++;
                return AddInsertByExplode(scene, insert, sourceEntity, context);
            }
        }

        private static bool AddInsertByExplode(
            SceneGraph scene,
            Insert insert,
            EntityObject sourceEntity,
            LoadContext context)
        {
            var loaded = false;
            foreach (var entity in insert.Explode())
            {
                context.Cancellation.ThrowIfCancellationRequested();
                loaded |= AddEntity(scene, PlaceOnInsertLayer(entity, insert), sourceEntity, context);
            }
            return loaded;
        }

        private static EntityObject PlaceOnInsertLayer(EntityObject entity, Insert insert)
        {
            if (!IsLayerZero(entity.Layer?.Name))
                return entity;

            var target = insert.Layer;
            if (target == null || IsLayerZero(target.Name))
                return entity;

            // Explode is expected to return clones. Copy first if this entity is still owned by the block.
            var placed = entity.Owner == null ? entity : (EntityObject)entity.Clone();
            placed.Layer = target;
            return placed;
        }

        private static BlockTemplate GetOrBuildBlockTemplate(Block block, LoadContext context)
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

        private static BlockTemplate BuildBlockTemplate(Block block, LoadContext context)
        {
            var bakeScene = new SceneGraph();
            var bakeIssues = new List<DxfLoadIssue>();
            // Nested inserts reuse the parent cache so each block definition is baked once.
            var bakeContext = new LoadContext(
                context.BaseDirectory,
                bakeIssues,
                context.Cancellation,
                context.BlockTemplates,
                context.BlockTemplatesInProgress,
                context.InvalidCircleHandles,
                context.MTextColumnLayouts,
                context.TextAlignmentPoints);

            // Share document layers by name; bake scene creates layers on demand via GetLayer.
            foreach (var entity in block.Entities)
            {
                context.Cancellation.ThrowIfCancellationRequested();
                bakeContext.CurrentSceneEntityId = -1;
                bakeContext.CurrentEntityHandle = null;
                AddEntity(bakeScene, entity, entity, bakeContext);
            }

            // Embedded images keep complex texture ownership across nested bakes; use Explode for those blocks.
            if (bakeScene.ImageTextures.Count > 0)
            {
                bakeScene.ImageTextures.Clear();
                bakeScene.Dispose();
                return new BlockTemplate { RequiresExplode = true };
            }

            var template = new BlockTemplate();
            template.Issues.AddRange(bakeIssues);

            foreach (var layer in bakeScene.Layers)
            {
                foreach (var mesh in layer.Meshes)
                {
                    var instance = bakeScene.InstanceAttributes[(int)mesh.firstInstance];
                    var vertices = new List<ViewerVertex>((int)mesh.vertexCount);
                    for (var i = 0; i < mesh.vertexCount; i++)
                        vertices.Add(bakeScene.Vertices[mesh.vertexOffset + i]);

                    var indices = new List<ushort>((int)mesh.indexCount);
                    for (var i = 0; i < mesh.indexCount; i++)
                        indices.Add(bakeScene.Indices[(int)mesh.firstIndex + i]);

                    template.Meshes.Add(new BlockMeshPiece
                    {
                        LayerName = layer.Name,
                        PrimitiveType = mesh.primitiveType,
                        LineType = mesh.AssignedLineType,
                        Vertices = vertices,
                        Indices = indices,
                        Color = instance.Color,
                        LineWidth = instance.LineWidth,
                        ColorIsByBlock = mesh.ColorIsByBlock,
                        ColorIsByLayer = mesh.ColorIsByLayer,
                        LineWidthIsByBlock = mesh.LineWidthIsByBlock,
                        LineWidthIsByLayer = mesh.LineWidthIsByLayer,
                        LineTypeIsByBlock = mesh.LineTypeIsByBlock,
                        TransparencyFollowsLayer = mesh.TransparencyFollowsLayer,
                        KeepFilledInWireframe = mesh.KeepFilledInWireframe,
                        TextureIndex = mesh.TextureIndex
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
                    ColorIsByBlock = pending.ColorOverride == null && pending.Source.Color.IsByBlock,
                    ColorIsByLayer = pending.ColorOverride == null && pending.Source.Color.IsByLayer,
                    LineWidthIsByBlock = pending.LineWidthOverride == null && pending.Source.Lineweight == Lineweight.ByBlock,
                    LineWidthIsByLayer = pending.LineWidthOverride == null && pending.Source.Lineweight == Lineweight.ByLayer,
                    TransparencyFollowsLayer = FollowsLayerTransparency(pending.Source.Transparency),
                    ResolvedColor = pending.ColorOverride,
                    ResolvedLineWidth = pending.LineWidthOverride,
                    StyleSource = pending.Source
                });
            }

            bakeScene.Dispose();
            return template;
        }

        private static bool InstantiateBlockTemplate(
            SceneGraph scene,
            BlockTemplate template,
            Insert insert,
            EntityObject sourceEntity,
            LoadContext context)
        {
            foreach (var issue in template.Issues)
            {
                context.Issues.Add(new DxfLoadIssue(
                    issue.EntityType,
                    string.IsNullOrWhiteSpace(sourceEntity.Handle) ? issue.EntityHandle : sourceEntity.Handle,
                    issue.Kind,
                    issue.Message));
            }

            var transform = insert.GetTransformation();
            var translation = insert.Position;

            var loaded = false;
            foreach (var piece in template.Meshes)
            {
                var layerName = EffectiveBlockLayerName(piece.LayerName, insert);
                var adoptsLayer = AdoptsInsertLayer(piece.LayerName, layerName);
                var layer = GetLayer(scene, layerName);
                var mesh = new ViewerMesh(layer)
                {
                    vertexOffset = scene.Vertices.Count,
                    firstIndex = (uint)scene.Indices.Count,
                    primitiveType = piece.PrimitiveType,
                    firstInstance = (uint)scene.InstanceAttributes.Count,
                    LineType = piece.LineTypeIsByBlock ? MapLineType(insert.Linetype) : piece.LineType,
                    TextureIndex = piece.TextureIndex,
                    ColorIsByBlock = piece.ColorIsByBlock,
                    ColorIsByLayer = piece.ColorIsByLayer && !adoptsLayer,
                    LineWidthIsByBlock = piece.LineWidthIsByBlock,
                    LineWidthIsByLayer = piece.LineWidthIsByLayer && !adoptsLayer,
                    LineTypeIsByBlock = piece.LineTypeIsByBlock,
                    TransparencyFollowsLayer = piece.TransparencyFollowsLayer && !adoptsLayer,
                    KeepFilledInWireframe = piece.KeepFilledInWireframe
                };
                layer.Meshes.Add(mesh);

                foreach (var vertex in piece.Vertices)
                {
                    scene.Vertices.Add(new ViewerVertex(
                        TransformPoint(transform, translation, vertex.Position),
                        TransformDirection(transform, vertex.Normal),
                        vertex.TexCoord));
                }

                mesh.vertexCount = (uint)piece.Vertices.Count;
                if (piece.Indices.Count > 0)
                {
                    scene.Indices.AddRange(piece.Indices);
                    mesh.indexCount = (uint)piece.Indices.Count;
                }

                var color = piece.ColorIsByBlock
                    ? GetColor(insert.Color, insert.Layer, insert.Transparency)
                    : adoptsLayer && piece.ColorIsByLayer
                        ? InheritByLayerColor(piece.Color, piece.TransparencyFollowsLayer, insert.Layer)
                        : piece.Color;
                var lineWidth = piece.LineWidthIsByBlock
                    ? GetLineWidth(insert.Lineweight, insert.Layer)
                    : adoptsLayer && piece.LineWidthIsByLayer
                        ? GetLineWidth(Lineweight.ByLayer, insert.Layer)
                        : piece.LineWidth;
                scene.InstanceAttributes.Add(new ViewerInstanceAttribute
                {
                    Color = color,
                    LineWidth = lineWidth,
                    primitiveType = (int)piece.PrimitiveType
                });
                loaded = true;
            }

            foreach (var infinite in template.InfiniteLines)
            {
                var layerName = EffectiveBlockLayerName(infinite.LayerName, insert);
                var adoptsLayer = AdoptsInsertLayer(infinite.LayerName, layerName);
                var layer = GetLayer(scene, layerName);
                var styleSource = infinite.ColorIsByBlock || infinite.LineWidthIsByBlock
                    ? (EntityObject)insert
                    : infinite.StyleSource;
                var colorOverride = infinite.ResolvedColor;
                var lineWidthOverride = infinite.ResolvedLineWidth;
                if (adoptsLayer && infinite.ColorIsByLayer && !infinite.ColorIsByBlock)
                {
                    colorOverride = GetColor(
                        AciColor.ByLayer,
                        insert.Layer,
                        infinite.TransparencyFollowsLayer ? Transparency.ByLayer : infinite.StyleSource.Transparency);
                }

                if (adoptsLayer && infinite.LineWidthIsByLayer && !infinite.LineWidthIsByBlock)
                    lineWidthOverride = GetLineWidth(Lineweight.ByLayer, insert.Layer);

                context.PendingInfiniteLines.Add(new PendingInfiniteLine(
                    styleSource,
                    sourceEntity,
                    context.CurrentSceneEntityId,
                    context.CurrentEntityHandle,
                    layer,
                    TransformPoint(transform, translation, infinite.Origin),
                    TransformDirection(transform, infinite.Direction),
                    infinite.BothDirections,
                    colorOverride,
                    lineWidthOverride));
                loaded = true;
            }

            return loaded;
        }

        private static GpuVector3 TransformPoint(netDxf.Matrix3 matrix, netDxf.Vector3 translation, GpuVector3 point)
        {
            var local = new netDxf.Vector3(point.X, point.Y, point.Z);
            var world = matrix * local + translation;
            return new GpuVector3((float)world.X, (float)world.Y, (float)world.Z);
        }

        private static netDxf.Vector3 TransformPoint(netDxf.Matrix3 matrix, netDxf.Vector3 translation, netDxf.Vector3 point)
        {
            return matrix * point + translation;
        }

        private static GpuVector3 TransformDirection(netDxf.Matrix3 matrix, GpuVector3 direction)
        {
            var local = new netDxf.Vector3(direction.X, direction.Y, direction.Z);
            var world = matrix * local;
            var result = new GpuVector3((float)world.X, (float)world.Y, (float)world.Z);
            if (result.LengthSquared > 1e-12f)
                result.Normalize();
            else
                result = GpuVector3.UnitZ;
            return result;
        }

        private static netDxf.Vector3 TransformDirection(netDxf.Matrix3 matrix, netDxf.Vector3 direction)
        {
            return matrix * direction;
        }
    }
}
