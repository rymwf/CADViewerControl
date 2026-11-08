using System.Drawing;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using netDxf;
using netDxf.Blocks;
using netDxf.Entities;
using CadViewer3D.Mathematics;
using GpuVector3 = OpenTK.Mathematics.Vector3;
using GpuVector2 = OpenTK.Mathematics.Vector2;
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

            if (insert.ColumnCount <= 0 || insert.RowCount <= 0)
            {
                AddIssue(
                    context,
                    sourceEntity,
                    insert,
                    DxfLoadIssueKind.ConversionFailed,
                    $"INSERT array row and column counts must be positive (rows={insert.RowCount}, columns={insert.ColumnCount}).");
                return false;
            }

            // Attribute text still goes through explode until attribute baking is implemented.
            if (insert.Attributes.Count > 0)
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
            EntityObject sourceEntity,
            LoadContext context)
        {
            var loaded = false;
            var block = insert.Block!;
            var nestedInsertSources = block.Entities
                .OfType<Insert>()
                .Where(entity => entity.Reactors.Count == 0)
                .ToArray();
            for (var row = 0; row < insert.RowCount; row++)
            {
                for (var column = 0; column < insert.ColumnCount; column++)
                {
                    context.Cancellation.ThrowIfCancellationRequested();
                    var explodedEntities = insert.Explode(row, column);
                    var attributeStartIndex = explodedEntities.Count - insert.Attributes.Count;
                    var nestedInsertSourceIndex = 0;
                    var (transformation, translation) = GetInsertCellTransform(insert, row, column);

                    for (var entityIndex = 0; entityIndex < explodedEntities.Count; entityIndex++)
                    {
                        var entity = PlaceOnInsertLayer(explodedEntities[entityIndex], insert);
                        if (entity is Text attributeText && entityIndex >= attributeStartIndex)
                        {
                            var attributeIndex = entityIndex - attributeStartIndex;
                            var attribute = insert.Attributes[attributeIndex];
                            attributeText.Width = attribute.Width;

                            var endpoints = attributeIndex < (context.CurrentInsertAttributeAlignmentEndpoints?.Count ?? 0)
                                ? context.CurrentInsertAttributeAlignmentEndpoints![attributeIndex]
                                : null;
                            if (endpoints == null && !string.IsNullOrWhiteSpace(attribute.Handle))
                                context.TextAlignmentPoints.TryGetValue(attribute.Handle, out endpoints);

                            var previousEndpoints = context.CurrentTextAlignmentEndpoints;
                            context.CurrentTextAlignmentEndpoints = endpoints == null
                                ? null
                                : TranslateTextAlignmentEndpoints(endpoints, attributeText.Position - attribute.Position);
                            try
                            {
                                loaded |= AddEntity(scene, entity, sourceEntity, context);
                            }
                            finally
                            {
                                context.CurrentTextAlignmentEndpoints = previousEndpoints;
                            }

                            continue;
                        }

                        if (entity is Insert nestedInsert)
                        {
                            var nestedInsertSource = nestedInsertSourceIndex < nestedInsertSources.Length
                                ? nestedInsertSources[nestedInsertSourceIndex++]
                                : null;
                            var previousEndpoints = context.CurrentInsertAttributeAlignmentEndpoints;
                            context.CurrentInsertAttributeAlignmentEndpoints = nestedInsertSource == null
                                ? null
                                : TransformInsertAttributeEndpoints(
                                    nestedInsertSource,
                                    nestedInsert,
                                    transformation,
                                    translation,
                                    context);
                            try
                            {
                                loaded |= AddEntity(scene, entity, sourceEntity, context);
                            }
                            finally
                            {
                                // Each exploded nested INSERT owns a temporary endpoint frame; array siblings must not share it.
                                context.CurrentInsertAttributeAlignmentEndpoints = previousEndpoints;
                            }

                            continue;
                        }

                        loaded |= AddEntity(scene, entity, sourceEntity, context);
                    }
                }
            }
            return loaded;
        }

        private static (netDxf.Matrix3 Transformation, netDxf.Vector3 Translation) GetInsertCellTransform(
            Insert insert,
            int row,
            int column)
        {
            var transformation = insert.GetTransformation();
            var arrayOffset = transformation * new netDxf.Vector3(
                column * insert.ColumnSpacing,
                row * insert.RowSpacing,
                0.0);
            var translation = insert.Position + arrayOffset - transformation * insert.Block!.Origin;
            return (transformation, translation);
        }

        private static IReadOnlyList<TextAlignmentEndpoints?> TransformInsertAttributeEndpoints(
            Insert sourceInsert,
            Insert transformedInsert,
            netDxf.Matrix3 transformation,
            netDxf.Vector3 translation,
            LoadContext context)
        {
            var endpoints = new TextAlignmentEndpoints?[transformedInsert.Attributes.Count];
            for (var index = 0; index < endpoints.Length && index < sourceInsert.Attributes.Count; index++)
            {
                var sourceAttribute = sourceInsert.Attributes[index];
                if (string.IsNullOrWhiteSpace(sourceAttribute.Handle) ||
                    !context.TextAlignmentPoints.TryGetValue(sourceAttribute.Handle, out var sourceEndpoints))
                    continue;

                endpoints[index] = new TextAlignmentEndpoints(
                    transformation * sourceEndpoints.Start + translation,
                    transformation * sourceEndpoints.End + translation);
            }

            return endpoints;
        }

        private static TextAlignmentEndpoints TranslateTextAlignmentEndpoints(
            TextAlignmentEndpoints endpoints,
            netDxf.Vector3 translation)
        {
            return new TextAlignmentEndpoints(endpoints.Start + translation, endpoints.End + translation);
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
                context.TextAlignmentPoints,
                context.XClipFilters);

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
                        // Preserve the final-pass mask classification through block baking and insertion.
                        IsWipeout = mesh.IsWipeout,
                        IsFace3DFill = mesh.IsFace3DFill,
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
            int rowIndex,
            int columnIndex,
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
            // MINSERT spacing is in block coordinates and follows the same transform as the block geometry.
            var arrayOffset = transform * new netDxf.Vector3(
                columnIndex * insert.ColumnSpacing,
                rowIndex * insert.RowSpacing,
                0.0);
            var translation = insert.Position + arrayOffset;
            var clipFilter = context.XClipFilters.TryGetValue(insert.Handle ?? string.Empty, out var xclip) && xclip.Enabled
                ? xclip
                : null;
            var clipBoundary = clipFilter is null
                ? null
                : clipFilter.Boundary.Select(point => new GpuVector2((float)point.X, (float)point.Y)).ToArray();
            var excludedBoundary = clipFilter?.ExcludedBoundary is { } excluded
                ? excluded.Select(point => new GpuVector2((float)point.X, (float)point.Y)).ToArray()
                : null;

            var loaded = false;
            foreach (var piece in template.Meshes)
            {
                var primitiveType = piece.PrimitiveType;
                var vertices = piece.Vertices;
                var indices = piece.Indices;
                if (clipBoundary is not null)
                {
                    var clipped = ClipBlockMesh(piece, clipBoundary, excludedBoundary);
                    primitiveType = clipped.PrimitiveType;
                    vertices = clipped.Vertices;
                    indices = clipped.Indices;
                    if (vertices.Count == 0)
                        continue;
                }

                var layerName = EffectiveBlockLayerName(piece.LayerName, insert);
                var adoptsLayer = AdoptsInsertLayer(piece.LayerName, layerName);
                var layer = GetLayer(scene, layerName);
                var mesh = new ViewerMesh(layer)
                {
                    vertexOffset = scene.Vertices.Count,
                    firstIndex = (uint)scene.Indices.Count,
                    primitiveType = primitiveType,
                    firstInstance = (uint)scene.InstanceAttributes.Count,
                    LineType = piece.LineTypeIsByBlock ? MapLineType(insert.Linetype) : piece.LineType,
                    TextureIndex = piece.TextureIndex,
                    ColorIsByBlock = piece.ColorIsByBlock,
                    ColorIsByLayer = piece.ColorIsByLayer && !adoptsLayer,
                    LineWidthIsByBlock = piece.LineWidthIsByBlock,
                    LineWidthIsByLayer = piece.LineWidthIsByLayer && !adoptsLayer,
                    LineTypeIsByBlock = piece.LineTypeIsByBlock,
                    TransparencyFollowsLayer = piece.TransparencyFollowsLayer && !adoptsLayer,
                    KeepFilledInWireframe = piece.KeepFilledInWireframe,
                    IsWipeout = piece.IsWipeout,
                    IsFace3DFill = piece.IsFace3DFill
                };
                layer.Meshes.Add(mesh);

                foreach (var vertex in vertices)
                {
                    scene.Vertices.Add(new ViewerVertex(
                        TransformPoint(transform, translation, vertex.Position),
                        TransformDirection(transform, vertex.Normal),
                        vertex.TexCoord));
                }

                mesh.vertexCount = (uint)vertices.Count;
                if (indices.Count > 0)
                {
                    scene.Indices.AddRange(indices);
                    mesh.indexCount = (uint)indices.Count;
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

            // A valid filter may remove every drawable child; the INSERT was still
            // handled successfully and should not be reported as an unsupported entity.
            return loaded || clipBoundary is not null;
        }

        private sealed class ClippedBlockMesh
        {
            internal required PrimitiveType PrimitiveType { get; init; }
            internal required List<ViewerVertex> Vertices { get; init; }
            internal required List<ushort> Indices { get; init; }
        }

        private static ClippedBlockMesh ClipBlockMesh(
            BlockMeshPiece piece,
            IReadOnlyList<GpuVector2> boundary,
            IReadOnlyList<GpuVector2>? excludedBoundary)
        {
            var vertices = new List<ViewerVertex>();
            switch (piece.PrimitiveType)
            {
                case PrimitiveType.Points:
                    foreach (var vertex in piece.Vertices)
                    {
                        if (IsInsideXClip(vertex.Position, boundary, excludedBoundary))
                            vertices.Add(vertex);
                    }
                    return new ClippedBlockMesh
                    {
                        PrimitiveType = PrimitiveType.Points,
                        Vertices = vertices,
                        Indices = []
                    };

                case PrimitiveType.Lines:
                    for (var i = 0; i + 1 < piece.Vertices.Count; i += 2)
                        AppendClippedSegment(vertices, piece.Vertices[i], piece.Vertices[i + 1], boundary, excludedBoundary);
                    return new ClippedBlockMesh
                    {
                        PrimitiveType = PrimitiveType.Lines,
                        Vertices = vertices,
                        Indices = []
                    };

                case PrimitiveType.LineStrip:
                case PrimitiveType.LineLoop:
                    if (piece.Vertices.Count >= 2)
                    {
                        for (var i = 1; i < piece.Vertices.Count; i++)
                            AppendClippedSegment(vertices, piece.Vertices[i - 1], piece.Vertices[i], boundary, excludedBoundary);
                        if (piece.PrimitiveType == PrimitiveType.LineLoop)
                            AppendClippedSegment(vertices, piece.Vertices[^1], piece.Vertices[0], boundary, excludedBoundary);
                    }
                    return new ClippedBlockMesh
                    {
                        PrimitiveType = PrimitiveType.Lines,
                        Vertices = vertices,
                        Indices = []
                    };

                case PrimitiveType.Triangles:
                case PrimitiveType.TriangleStrip:
                case PrimitiveType.TriangleFan:
                    foreach (var (first, second, third) in EnumerateTriangles(piece))
                        AppendClippedTriangle(vertices, first, second, third, boundary, excludedBoundary);
                    return new ClippedBlockMesh
                    {
                        PrimitiveType = PrimitiveType.Triangles,
                        Vertices = vertices,
                        Indices = []
                    };

                default:
                    foreach (var vertex in piece.Vertices)
                    {
                        if (IsInsideXClip(vertex.Position, boundary, excludedBoundary))
                            vertices.Add(vertex);
                    }
                    return new ClippedBlockMesh
                    {
                        PrimitiveType = piece.PrimitiveType,
                        Vertices = vertices,
                        Indices = []
                    };
            }
        }

        private static IEnumerable<(ViewerVertex First, ViewerVertex Second, ViewerVertex Third)> EnumerateTriangles(
            BlockMeshPiece piece)
        {
            ViewerVertex GetVertex(int index) =>
                index >= 0 && index < piece.Vertices.Count
                    ? piece.Vertices[index]
                    : default;

            if (piece.Indices.Count > 0)
            {
                switch (piece.PrimitiveType)
                {
                    case PrimitiveType.Triangles:
                        for (var i = 0; i + 2 < piece.Indices.Count; i += 3)
                            yield return (GetVertex(piece.Indices[i]), GetVertex(piece.Indices[i + 1]), GetVertex(piece.Indices[i + 2]));
                        yield break;
                    case PrimitiveType.TriangleStrip:
                        for (var i = 2; i < piece.Indices.Count; i++)
                        {
                            var a = GetVertex(piece.Indices[i - 2]);
                            var b = GetVertex(piece.Indices[i - 1]);
                            var c = GetVertex(piece.Indices[i]);
                            yield return (i % 2 == 0 ? a : b, i % 2 == 0 ? b : a, c);
                        }
                        yield break;
                    case PrimitiveType.TriangleFan:
                        for (var i = 2; i < piece.Indices.Count; i++)
                            yield return (GetVertex(piece.Indices[0]), GetVertex(piece.Indices[i - 1]), GetVertex(piece.Indices[i]));
                        yield break;
                }
            }

            switch (piece.PrimitiveType)
            {
                case PrimitiveType.Triangles:
                    for (var i = 0; i + 2 < piece.Vertices.Count; i += 3)
                        yield return (piece.Vertices[i], piece.Vertices[i + 1], piece.Vertices[i + 2]);
                    break;
                case PrimitiveType.TriangleStrip:
                    for (var i = 2; i < piece.Vertices.Count; i++)
                        yield return (i % 2 == 0
                            ? (piece.Vertices[i - 2], piece.Vertices[i - 1], piece.Vertices[i])
                            : (piece.Vertices[i - 1], piece.Vertices[i - 2], piece.Vertices[i]));
                    break;
                case PrimitiveType.TriangleFan:
                    for (var i = 2; i < piece.Vertices.Count; i++)
                        yield return (piece.Vertices[0], piece.Vertices[i - 1], piece.Vertices[i]);
                    break;
            }
        }

        private static void AppendClippedSegment(
            List<ViewerVertex> output,
            ViewerVertex first,
            ViewerVertex second,
            IReadOnlyList<GpuVector2> boundary,
            IReadOnlyList<GpuVector2>? excludedBoundary)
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
                    var offset = a - new GpuVector2(start.X, start.Y);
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
            IReadOnlyList<GpuVector2> boundary,
            IReadOnlyList<GpuVector2>? excludedBoundary)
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
                normal.Normalize();
            else
                normal = GpuVector3.UnitZ;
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
                normal.Normalize();
            else
                normal = GpuVector3.UnitZ;
            var texCoord = first.TexCoord * firstAmount + second.TexCoord * secondAmount + third.TexCoord * thirdAmount;
            return new ViewerVertex(position, normal, texCoord);
        }

        private static bool IsInsideXClip(
            GpuVector3 point,
            IReadOnlyList<GpuVector2> boundary,
            IReadOnlyList<GpuVector2>? excludedBoundary)
        {
            var p = new GpuVector2(point.X, point.Y);
            return IsInsideXClipPolygon(p, boundary) &&
                   (excludedBoundary is null || !IsInsideXClipPolygon(p, excludedBoundary));
        }

        private static bool IsInsideXClipPolygon(GpuVector2 p, IReadOnlyList<GpuVector2> boundary)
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

        private static bool PointOnSegment(GpuVector2 point, GpuVector2 first, GpuVector2 second)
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
