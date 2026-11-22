using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Threading;
using System.Text;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Objects;
using CSMath;
using GpuVector3 = OpenTK.Mathematics.Vector3;

using CadViewer3D.Mathematics;
using CadViewer3D.Render;
using CadViewer3D.Scene;
using SceneGraph = CadViewer3D.Scene.Scene;
using ViewerLayer = CadViewer3D.Scene.Layer;
using ViewerMesh = CadViewer3D.Scene.SceneGeometry;
using ViewerVertex = CadViewer3D.Scene.Vertex;
using ViewerInstanceAttribute = CadViewer3D.Scene.InstanceAttribute;
using ViewerImageTexture = CadViewer3D.Scene.SceneImageTexture;
using CadViewer3D;

namespace CadViewer3D.Load
{
    /// <summary>Converts model-space ACadSharp entities into the viewer scene.</summary>
    internal static partial class DXFLoader
    {
        private const int Precision = 32;
        private const double Epsilon = 1e-8;
        private const string BinaryDxfSignature = "AutoCAD Binary DXF\r\n\x1A\0";

        private sealed class LoadContext
        {
            internal LoadContext(
                string baseDirectory,
                List<DxfLoadIssue> issues,
                HatchPatternCatalog hatchPatterns,
                CancellationToken cancellationToken = default,
                Dictionary<string, BlockTemplate>? blockTemplates = null,
                HashSet<string>? blockTemplatesInProgress = null,
                Dictionary<string, XClipFilter>? xclipFilters = null,
                HatchGradientShiftOptions? gradientShiftOptions = null)
            {
                BaseDirectory = baseDirectory;
                Issues = issues;
                HatchPatterns = hatchPatterns;
                Cancellation = cancellationToken;
                BlockTemplates = blockTemplates ?? new Dictionary<string, BlockTemplate>(StringComparer.OrdinalIgnoreCase);
                BlockTemplatesInProgress = blockTemplatesInProgress ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                XClipFilters = xclipFilters ?? new Dictionary<string, XClipFilter>(StringComparer.OrdinalIgnoreCase);
                GradientShiftOptions = gradientShiftOptions ?? HatchGradientShiftOptions.Default;
            }

            internal string BaseDirectory { get; }
            internal List<DxfLoadIssue> Issues { get; }
            internal HatchPatternCatalog HatchPatterns { get; }
            internal CancellationToken Cancellation { get; }
            internal List<PendingInfiniteLine> PendingInfiniteLines { get; } = [];
            internal Dictionary<string, BlockTemplate> BlockTemplates { get; }
            internal HashSet<string> BlockTemplatesInProgress { get; }
            internal Dictionary<string, XClipFilter> XClipFilters { get; }
            internal HatchGradientShiftOptions GradientShiftOptions { get; }
            internal bool FillMode { get; set; } = true;
            /// <summary>DXF $LTSCALE propagated into block bake scenes.</summary>
            internal double GlobalLineTypeScale { get; set; } = 1.0;
            internal EntityDrawOrderKey? CurrentDrawOrderPath { get; set; }
            internal Entity? CurrentSourceEntity { get; set; }
            internal bool CaptureBlockStyleInheritance { get; set; }
            internal BlockStyleInheritance CurrentBlockStyleInheritance { get; set; }
            internal Dictionary<ViewerMesh, BlockStyleInheritance> BlockStyleByGeometry { get; } = new(ReferenceEqualityComparer.Instance);
            internal Dictionary<HatchGradientTextureKey, int> HatchGradientTextureIndexes { get; } = [];
            /// <summary>
            /// Continuous stroke paths deferred by <see cref="AddLineStrip"/> during block bake so
            /// INSERT-time inheritance can retessellate only those paths (not fills/topology edges).
            /// </summary>
            internal Dictionary<ViewerMesh, DeferredBlockLinetypePath> DeferredBlockLinetypeByGeometry { get; } = new(ReferenceEqualityComparer.Instance);
            internal int CurrentSceneEntityId { get; set; } = -1;
            internal string? CurrentEntityHandle { get; set; }
            internal int InsertTemplateInstantiations { get; set; }
            internal int InsertExplodeFallbacks { get; set; }
        }

        private sealed class BlockTemplate
        {
            internal List<BlockGeometryPiece> GeometryPieces { get; } = [];
            internal List<BlockInfiniteLine> InfiniteLines { get; } = [];
            internal List<SceneLight> Lights { get; } = [];
            internal List<DxfLoadIssue> Issues { get; } = [];
            /// <summary>When true, inserts of this block must use Explode (e.g. embedded images).</summary>
            internal bool RequiresExplode { get; set; }
        }

        private sealed class BlockGeometryPiece
        {
            internal required string LayerName { get; init; }
            internal required PrimitiveType PrimitiveType { get; init; }
            internal required GeometryRenderState RenderState { get; init; }
            internal required BlockStyleInheritance StyleInheritance { get; init; }
            internal required List<ViewerVertex> Vertices { get; init; }
            internal required List<ushort> Indices { get; init; }
            internal required uint Color { get; init; }
            internal required float LineWidth { get; init; }
            internal EntityDrawOrderKey? DrawOrderKey { get; init; }
            internal bool IsPlanar2D { get; init; }
            internal List<ushort>? ExplicitEdgeIndices { get; init; }
            internal bool HasExplicitEdgeTopology { get; init; }
            /// <summary>
            /// True only for continuous stroke paths deferred by <see cref="AddLineStrip"/> for
            /// ByBlock / layer-0 ByLayer inheritance — never fills or topology edges.
            /// </summary>
            internal bool IsDeferredLinetypePath { get; init; }
            /// <summary>Child entity DXF group 48 captured at bake; combined with $LTSCALE at INSERT.</summary>
            internal double LineTypeScale { get; init; } = 1.0;
            /// <summary>Entity extrusion normal used for complex LTYPE text/SHX path frames.</summary>
            internal XYZ EntityNormal { get; init; } = XYZ.AxisZ;
            /// <summary>
            /// Width-bearing polyline ribbon data deferred with the center path. Outline/fill geometry
            /// must never be stored here — INSERT retessellates dash ribbons from this spec.
            /// </summary>
            internal DeferredWidePolylineSpec? WidePolyline { get; init; }
        }

        /// <summary>
        /// Source ribbon vertices for a deferred width-bearing Polyline2D/LwPolyline.
        /// Kept separate from baked outline/fill so ByBlock retessellation uses the center path.
        /// </summary>
        private sealed class DeferredWidePolylineSpec
        {
            internal required RibbonVertex[] Vertices { get; init; }
            internal bool IsClosed { get; init; }
            internal double Elevation { get; init; }
        }

        /// <summary>Bake-time metadata for a deferred ByBlock/layer-0 ByLayer stroke or wide path.</summary>
        private readonly record struct DeferredBlockLinetypePath(
            double LineTypeScale,
            XYZ EntityNormal,
            DeferredWidePolylineSpec? WidePolyline = null);

        private readonly record struct BlockStyleInheritance(
            bool ColorIsByBlock,
            bool ColorIsByLayer,
            bool LineWidthIsByBlock,
            bool LineWidthIsByLayer,
            bool LineTypeIsByBlock,
            bool LineTypeIsByLayer,
            bool TransparencyFollowsLayer)
        {
            internal static BlockStyleInheritance FromEntity(
                Entity entity,
                bool hasColorOverride = false,
                bool hasLineWidthOverride = false) => new(
                    !hasColorOverride && entity.Color.IsByBlock,
                    !hasColorOverride && entity.Color.IsByLayer,
                    !hasLineWidthOverride && entity.LineWeight == LineWeightType.ByBlock,
                    !hasLineWidthOverride && entity.LineWeight == LineWeightType.ByLayer,
                    entity.LineType?.Name.Equals(ACadSharp.Tables.LineType.ByBlockName, StringComparison.OrdinalIgnoreCase) == true,
                    entity.LineType == null ||
                    entity.LineType.Name.Equals(ACadSharp.Tables.LineType.ByLayerName, StringComparison.OrdinalIgnoreCase),
                    FollowsLayerTransparency(entity.Transparency));

            internal BlockStyleInheritance ResolveLayerAdoption(bool adoptsLayer) => adoptsLayer
                ? this with
                {
                    ColorIsByLayer = false,
                    LineWidthIsByLayer = false,
                    TransparencyFollowsLayer = false
                }
                : this;

            /// <summary>
            /// Clears LTYPE inheritance flags after a concrete INSERT (or ByLayer→layer) resolves a
            /// ByBlock child so an outer INSERT cannot override the nearest style.
            /// </summary>
            internal BlockStyleInheritance WithResolvedLineType() => this with
            {
                LineTypeIsByBlock = false,
                LineTypeIsByLayer = false
            };
        }

        private sealed class BlockInfiniteLine
        {
            internal required string LayerName { get; init; }
            internal required XYZ Origin { get; init; }
            internal required XYZ Direction { get; init; }
            internal required bool BothDirections { get; init; }
            internal required BlockStyleInheritance StyleInheritance { get; init; }
            internal uint? ResolvedColor { get; init; }
            internal float? ResolvedLineWidth { get; init; }
            /// <summary>
            /// Nested bake may resolve ByBlock / layer-0 ByLayer onto a concrete LTYPE here so an
            /// outer INSERT cannot override the nearest style stop.
            /// </summary>
            internal ACadSharp.Tables.LineType? ResolvedLineType { get; init; }
            internal required Entity StyleSource { get; init; }
            /// <summary>
            /// Source RAY/XLINE DXF group 48 captured at first bake; combined with $LTSCALE when
            /// patterning (not the INSERT group 48).
            /// </summary>
            internal double LineTypeScale { get; init; } = 1.0;
            /// <summary>
            /// Cumulative INSERT directional scale already applied to <see cref="Direction"/>'s
            /// source pattern distances (nested inserts multiply). 1 = definition units.
            /// </summary>
            internal double PatternScale { get; init; } = 1.0;
        }

        private sealed class XClipFilter
        {
            internal required List<XY> Boundary { get; init; }
            internal List<XY>? ExcludedBoundary { get; init; }
            internal bool Enabled { get; init; }
        }

        private sealed class PendingInfiniteLine
        {
            internal PendingInfiniteLine(
                Entity source,
                Entity rootEntity,
                int sceneEntityId,
                string? entityHandle,
                ViewerLayer layer,
                XYZ origin,
                XYZ direction,
                bool bothDirections,
                uint? colorOverride = null,
                float? lineWidthOverride = null,
                BlockStyleInheritance? styleInheritance = null,
                double patternScale = 1.0,
                ACadSharp.Tables.LineType? lineTypeOverride = null,
                double? lineTypeScale = null)
            {
                Source = source;
                RootEntity = rootEntity;
                SceneEntityId = sceneEntityId;
                EntityHandle = entityHandle;
                Layer = layer;
                Origin = origin;
                Direction = direction;
                BothDirections = bothDirections;
                ColorOverride = colorOverride;
                LineWidthOverride = lineWidthOverride;
                StyleInheritance = styleInheritance;
                PatternScale = double.IsFinite(patternScale) && patternScale > Epsilon ? patternScale : 1.0;
                LineTypeOverride = lineTypeOverride;
                var capturedScale = lineTypeScale ?? source.LineTypeScale;
                LineTypeScale = double.IsFinite(capturedScale) && Math.Abs(capturedScale) > Epsilon
                    ? Math.Abs(capturedScale)
                    : 1.0;
            }

            internal Entity Source { get; }
            internal Entity RootEntity { get; }
            internal int SceneEntityId { get; }
            internal string? EntityHandle { get; }
            internal bool RootHasFiniteGeometry { get; set; }
            internal ViewerLayer Layer { get; }
            internal uint? ColorOverride { get; }
            internal float? LineWidthOverride { get; }
            internal BlockStyleInheritance? StyleInheritance { get; }
            internal XYZ Origin { get; }
            internal XYZ Direction { get; }
            internal bool BothDirections { get; }
            /// <summary>
            /// Multiplier for LTYPE group-49 distances so INSERT scale matches finite block-space
            /// patterning (direction is normalized before stations are generated).
            /// </summary>
            internal double PatternScale { get; }
            /// <summary>
            /// Source RAY/XLINE DXF group 48; combined with $LTSCALE when patterning.
            /// </summary>
            internal double LineTypeScale { get; }
            /// <summary>
            /// When set (ByBlock concrete INSERT or layer-0 ByLayer adoption), pattern comes from
            /// this LTYPE instead of <see cref="ResolveLinetype"/> on <see cref="Source"/>.
            /// </summary>
            internal ACadSharp.Tables.LineType? LineTypeOverride { get; }
        }

        private static GpuVector3 Map(XYZ value)
        {
            return new GpuVector3((float)value.X, (float)value.Y, (float)value.Z);
        }

        private static GpuVector3 Map(XY value, XYZ normal, double elevation)
        {
            return Map(DxfGeometryTransform.OcsToWorld(value, normal, elevation));
        }

        private static XYZ TransformOcsOffsetToWorld(double x, double y, XYZ normal)
        {
            if (Math.Abs(normal.X) <= Epsilon && Math.Abs(normal.Y) <= Epsilon)
                return new XYZ(normal.Z < 0 ? -x : x, y, 0);

            return DxfGeometryTransform.OcsToWorld(new XY(x, y), normal);
        }

        private static XYZ TransformPlanarOffsetToWorld(
            double x,
            double y,
            double rotation,
            XYZ normal)
        {
            // Loader text/layout helpers use degrees; ACadSharp entity angles are converted at their call sites.
            var angle = Common.Deg2Rad(rotation);
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);
            var rotated = new XY(x * cos - y * sin, x * sin + y * cos);
            return TransformOcsOffsetToWorld(rotated.X, rotated.Y, normal);
        }

        private static XYZ AddPlanarOffsetToWorld(
            XYZ origin,
            double x,
            double y,
            double rotation,
            XYZ normal)
        {
            // Entity insertion points are already in WCS; only their rotated local offsets need the OCS basis.
            var offset = TransformPlanarOffsetToWorld(x, y, rotation, normal);
            return new XYZ(origin.X + offset.X, origin.Y + offset.Y, origin.Z + offset.Z);
        }

        private static GpuVector3 Map(XY value)
        {
            return new GpuVector3((float)value.X, (float)value.Y, 0f);
        }

        private static uint GetColor(
            ACadSharp.Color color,
            ACadSharp.Tables.Layer? layer,
            Transparency? transparency = null)
        {
            var value = System.Drawing.Color.FromArgb(color.R, color.G, color.B);
            if (color.IsByLayer && layer != null)
                value = System.Drawing.Color.FromArgb(layer.Color.R, layer.Color.G, layer.Color.B);

            var alpha = GetEffectiveAlpha(layer, transparency);
            return Common.PackUnorm4x8(value.R, value.G, value.B, alpha);
        }

        private static uint GetEntityColor(Entity entity)
        {
            var color = entity.Color;
            if (color.IsByBlock && entity.Owner is ACadSharp.Tables.BlockRecord owner &&
                owner.Name.Equals(ACadSharp.Tables.BlockRecord.ModelSpaceName, StringComparison.OrdinalIgnoreCase))
            {
                // Model-space entities have no INSERT color to inherit; resolve BYBLOCK through the model-space record.
                color = entity.GetActiveColor();
            }

            return GetColor(color, entity.Layer, entity.Transparency);
        }

        private static int GetAlpha(ACadSharp.Tables.Layer? layer, Transparency? transparency)
        {
            return GetEffectiveAlpha(layer, transparency);
        }

        private static int GetEffectiveAlpha(
            ACadSharp.Tables.Layer? layer,
            Transparency? transparency)
        {
            if (transparency.HasValue && !transparency.Value.IsByLayer && !transparency.Value.IsByBlock)
                return (int)Math.Round((100 - Math.Clamp((int)transparency.Value.Value, 0, 90)) * 255.0 / 100.0);

            if (transparency is null || transparency.Value.IsByLayer)
            {
                var layerTransparency = GetLayerTransparency(layer);
                if (!layerTransparency.IsByLayer && !layerTransparency.IsByBlock)
                    return (int)Math.Round((100 - Math.Clamp((int)layerTransparency.Value, 0, 90)) * 255.0 / 100.0);
            }

            return 255;
        }

        private static Transparency GetLayerTransparency(ACadSharp.Tables.Layer? layer)
        {
            if (layer == null)
                return Transparency.Opaque;

            // DXF stores layer transparency as AcCmTransparency XData (1071), not group code 440.
            if (layer.ExtendedData.TryGet("AcCmTransparency", out var extendedData))
            {
                var record = extendedData.Records
                    .OfType<ACadSharp.XData.ExtendedDataInteger32>()
                    .LastOrDefault();
                if (record != null)
                    return Transparency.FromAlphaValue(record.Value);
            }

            return Transparency.Opaque;
        }

        private static bool FollowsLayerTransparency(Transparency? transparency) =>
            !transparency.HasValue || transparency.Value.IsByLayer || transparency.Value.IsByBlock;

        private static bool IsLayerZero(string? name) =>
            string.IsNullOrWhiteSpace(name) || name.Equals("0", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Entities drawn on layer 0 inside a block take the insert's layer.
        /// A nested insert that is also on layer 0 keeps the piece on layer 0 so the outer insert can adopt it.
        /// Named layers stay on those layers.
        /// </summary>
        private static string EffectiveBlockLayerName(string? definitionLayerName, Insert insert)
        {
            if (!IsLayerZero(definitionLayerName))
                return definitionLayerName!;

            var insertLayer = insert.Layer?.Name;
            return string.IsNullOrWhiteSpace(insertLayer) ? "0" : insertLayer;
        }

        private static bool AdoptsInsertLayer(string? definitionLayerName, string effectiveLayerName) =>
            IsLayerZero(definitionLayerName) && !IsLayerZero(effectiveLayerName);

        private static uint InheritByLayerColor(uint bakedColor, bool transparencyFollowsLayer, ACadSharp.Tables.Layer? layer)
        {
            var inherited = GetColor(ACadSharp.Color.ByLayer, layer, Transparency.ByLayer);
            if (transparencyFollowsLayer)
                return inherited;

            return (bakedColor & 0xFF000000u) | (inherited & 0x00FFFFFFu);
        }

        private static float GetLineWidth(LineWeightType lineweight, ACadSharp.Tables.Layer? layer)
        {
            return LineweightMapping.ToScreenPixels((int)ResolveLineweight(lineweight, layer));
        }

        /// <summary>
        /// ByLayer uses the layer weight. Default, and a layer that itself has no explicit
        /// weight, follow AutoCAD's 0.25 mm default. ByBlock is resolved by the insert;
        /// an unresolved one falls back to that same default.
        /// </summary>
        private static LineWeightType ResolveLineweight(LineWeightType lineweight, ACadSharp.Tables.Layer? layer)
        {
            if (lineweight == LineWeightType.ByLayer)
            {
                var layerWeight = layer?.LineWeight ?? LineWeightType.Default;
                if (IsExplicitLineweight(layerWeight))
                    return layerWeight;

                return LineWeightType.W25;
            }

            if (lineweight == LineWeightType.ByBlock || lineweight == LineWeightType.Default)
                return LineWeightType.W25;

            return lineweight;
        }

        private static bool IsExplicitLineweight(LineWeightType lineweight) =>
            lineweight != LineWeightType.ByLayer &&
            lineweight != LineWeightType.ByBlock &&
            lineweight != LineWeightType.Default;

        private static CadViewer3D.Mathematics.LineType MapLineType(ACadSharp.Tables.LineType? lineType)
        {
            if (lineType == null || lineType.Name.Equals(ACadSharp.Tables.LineType.ByLayerName, StringComparison.OrdinalIgnoreCase))
                return CadViewer3D.Mathematics.LineType.ByLayer;
            if (lineType.Name.Equals(ACadSharp.Tables.LineType.ByBlockName, StringComparison.OrdinalIgnoreCase))
                return CadViewer3D.Mathematics.LineType.ByBlock;

            return lineType.Name.ToUpperInvariant() switch
            {
                "CENTER" or "CENTERX2" or "CENTER2" => CadViewer3D.Mathematics.LineType.Center,
                "DASHDOT" or "DASHDOT2" or "DASHDOTX2" => CadViewer3D.Mathematics.LineType.DashDot,
                "DASHED" or "DASHED2" or "DASHEDX2" => CadViewer3D.Mathematics.LineType.Dashed,
                "DOT" or "DOT2" or "DOTX2" => CadViewer3D.Mathematics.LineType.Dot,
                "GAS_LINE" or "GASLINE" => CadViewer3D.Mathematics.LineType.GasLine,
                "FENCELINE1" or "FENCELINE2" or "FENCE" => CadViewer3D.Mathematics.LineType.Fence,
                "BATTMAN" or "BATTING" or "BATTING_LINE" => CadViewer3D.Mathematics.LineType.Batting,
                _ => CadViewer3D.Mathematics.LineType.Continuous
            };
        }

        /// <summary>
        /// Parses and converts a DXF on the calling thread. Cooperative cancellation is checked
        /// between entities and inside block bake/explode loops; the synchronous ACadSharp reader itself is not interruptible.
        /// </summary>
        internal static DxfLoadOutcome Load(
            string file,
            CancellationToken cancellationToken = default,
            IReadOnlyList<string>? hatchPatternFiles = null,
            HatchGradientShiftOptions? gradientShiftOptions = null)
        {
            var scene = new SceneGraph();
            var issues = new List<DxfLoadIssue>();
            var loadedEntityCount = 0;
            var skippedEntityCount = 0;
            var totalWatch = Stopwatch.StartNew();
            var stageWatch = new Stopwatch();

            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!string.Equals(Path.GetExtension(file), ".dxf", StringComparison.OrdinalIgnoreCase))
                    return Failed(scene, "Only DXF files can be loaded.");

                stageWatch.Restart();
                using var versionStream = File.OpenRead(file);
                if (!HasTextDxfVersionMarker(versionStream))
                    return Failed(scene, "DXF header does not contain an $ACADVER version marker.");

                versionStream.Position = 0;
#pragma warning disable CS0618 // ACadSharp currently exposes no replacement for enabling decoded proxy graphics.
                var document = DxfReader.Read(versionStream, new DxfReaderConfiguration
                {
                    IgnoreProxyGraphics = false
                });
#pragma warning restore CS0618
                if (document == null)
                    return Failed(scene, $"Failed to load DXF file '{file}'.");

                var dxfVersion = document.Header.Version;
                System.Diagnostics.Trace.WriteLine($"current dxf version {dxfVersion}");
                if (dxfVersion < ACadVersion.AC1015)
                    return Failed(scene, $"DXF version {dxfVersion} is older than AutoCAD 2000.");
                if (dxfVersion > ACadVersion.AC1032)
                    return Failed(scene, $"DXF version {dxfVersion} is newer than AutoCAD 2018.");

                // POINT display is a drawing-wide AutoCAD setting. Keep the raw header
                // values on the scene so the renderer can resolve the marker in screen space.
                scene.PointDisplayMode = document.Header.PointDisplayMode;
                var pointDisplaySize = document.Header.PointDisplaySize;
                scene.PointDisplaySize = double.IsFinite(pointDisplaySize) ? (float)pointDisplaySize : 0f;
                scene.FillMode = document.Header.FillMode;
                ConfigureSceneLighting(scene, document, file, issues);
                // ACadSharp maps DXF $LTSCALE onto CadHeader.LineTypeScale.
                var globalLineTypeScale = document.Header.LineTypeScale;
                scene.GlobalLineTypeScale = double.IsFinite(globalLineTypeScale) && globalLineTypeScale > 0
                    ? globalLineTypeScale
                    : 1.0;

                var xclipFilters = ReadXClipFilters(file, cancellationToken);
                // ACadSharp stores ATTRIB and SEQEND as owned entities in the model-space collection;
                // some files retain them as consecutive top-level records, so associate the sequence by order.
                var modelSpaceRecords = document.ModelSpace.Entities.ToArray();
                Insert? attributeOwner = null;
                foreach (var entity in modelSpaceRecords)
                {
                    if (entity is Insert insert)
                    {
                        attributeOwner = insert;
                    }
                    else if (entity is AttributeEntity attribute && attributeOwner != null)
                    {
                        document.ModelSpace.Entities.Remove(attribute);
                        attributeOwner.Attributes.Add(attribute);
                    }
                    else if (entity is Seqend)
                    {
                        attributeOwner = null;
                    }
                    else
                    {
                        attributeOwner = null;
                    }
                }

                var modelSpaceEntities = GetBlockEntitiesInDrawOrder(
                        document.ModelSpace,
                        excludeAttributeDefinitions: false)
                    .Where(entity => entity is not AttributeEntity and not Seqend)
                    .ToArray();
                var parseMilliseconds = stageWatch.ElapsedMilliseconds;

                cancellationToken.ThrowIfCancellationRequested();

                stageWatch.Restart();
                foreach (var dxfLayer in document.Layers)
                {
                    var layer = new ViewerLayer(dxfLayer.Name)
                    {
                        LineType = MapLineType(dxfLayer.LineType),
                        Enable = dxfLayer.IsOn,
                        Frozen = dxfLayer.Flags.HasFlag(ACadSharp.Tables.LayerFlags.Frozen)
                    };
                    scene.Layers.Add(layer);
                }
                var layerSetupMilliseconds = stageWatch.ElapsedMilliseconds;

                var baseDirectory = Path.GetDirectoryName(Path.GetFullPath(file))!;
                var context = new LoadContext(
                    baseDirectory,
                    issues,
                    new HatchPatternCatalog(baseDirectory, hatchPatternFiles ?? [], cancellationToken),
                    cancellationToken,
                    xclipFilters: xclipFilters,
                    gradientShiftOptions: gradientShiftOptions);
                context.FillMode = scene.FillMode;
                context.GlobalLineTypeScale = scene.GlobalLineTypeScale;
                var entityTypeCounts = new Dictionary<string, int>(StringComparer.Ordinal);

                stageWatch.Restart();
                for (var drawOrderIndex = 0; drawOrderIndex < modelSpaceEntities.Length; drawOrderIndex++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var entity = modelSpaceEntities[drawOrderIndex];

                    var typeName = GetEntityTypeName(entity);
                    entityTypeCounts[typeName] = entityTypeCounts.TryGetValue(typeName, out var count)
                        ? count + 1
                        : 1;

                    var entityHandle = HandleOf(entity);
                    context.CurrentSceneEntityId = scene.RegisterSceneEntity(entityHandle, typeName, entity.Layer?.Name);
                    context.CurrentEntityHandle = entityHandle;
                    context.CurrentDrawOrderPath = new EntityDrawOrderKey(drawOrderIndex);
                    // Preserve source metadata even when conversion skips an entity or it has no drawable mesh.
                    scene.SetSceneEntityProperties(context.CurrentSceneEntityId, CaptureEntityProperties(entity));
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

                // ACadSharp exposes model-space ATTDEF objects through both ModelSpace.Entities and
                // AttributeDefinitions. Entities.All is the authoritative ordered collection; importing
                // the convenience enumeration again duplicates every definition in the scene.
                var entityConversionMilliseconds = stageWatch.ElapsedMilliseconds;
                context.CurrentSceneEntityId = -1;
                context.CurrentEntityHandle = null;
                context.CurrentDrawOrderPath = null;

                // Infinite entities are seeded after finite geometry establishes the initial drawing extent;
                // their final endpoints are recomputed from the camera frustum during rendering.
                stageWatch.Restart();
                scene.UpdateAABB();
                var unresolvedInfiniteCount = ResolvePendingInfiniteLines(scene, context);
                loadedEntityCount -= unresolvedInfiniteCount;
                skippedEntityCount += unresolvedInfiniteCount;
                var infiniteLineResolveMilliseconds = stageWatch.ElapsedMilliseconds;

                stageWatch.Restart();
                // Pack dense line geometry before BVH build; 1:1 entity meshes make spatial index dominate load time.
                CadViewer3D.Scene.MeshCoalescer.Coalesce(scene, cancellationToken: cancellationToken);
                var meshCoalesceMilliseconds = stageWatch.ElapsedMilliseconds;

                stageWatch.Restart();
                // Wireframe / Hidden styles draw triangle meshes via MeshEdges batches.
                // Edges must exist before BuildSpatialIndex or those batches are never created.
                CadViewer3D.Scene.MeshEdgeBuilder.BuildAll(scene);
                scene.UpdateAABB();
                scene.BuildSpatialIndex();
                var spatialIndexMilliseconds = stageWatch.ElapsedMilliseconds;

                totalWatch.Stop();
                var meshCount = 0;
                foreach (var layer in scene.Layers)
                    meshCount += layer.Drawables.Count;

                var profile = new DxfLoadProfile
                {
                    ParseMilliseconds = parseMilliseconds,
                    LayerSetupMilliseconds = layerSetupMilliseconds,
                    EntityConversionMilliseconds = entityConversionMilliseconds,
                    InfiniteLineResolveMilliseconds = infiniteLineResolveMilliseconds,
                    MeshCoalesceMilliseconds = meshCoalesceMilliseconds,
                    SpatialIndexMilliseconds = spatialIndexMilliseconds,
                    TotalMilliseconds = totalWatch.ElapsedMilliseconds,
                    VerticesWritten = scene.Vertices.Count,
                    MeshCount = meshCount,
                    InsertTemplateInstantiations = context.InsertTemplateInstantiations,
                    InsertExplodeFallbacks = context.InsertExplodeFallbacks,
                    EntityTypeCounts = entityTypeCounts
                };
                System.Diagnostics.Trace.WriteLine(profile.FormatSummary());

                var status = issues.Count == 0 ? DxfLoadStatus.Success : DxfLoadStatus.PartialSuccess;
                return new DxfLoadOutcome(
                    scene,
                    new DxfLoadResult(status, loadedEntityCount, skippedEntityCount, issues),
                    profile);
            }
            catch (OperationCanceledException)
            {
                scene.Dispose();
                throw;
            }
            catch (Exception exception)
            {
                System.Diagnostics.Trace.WriteLine($"DXF load failed: {exception.Message}");
                return Failed(scene, exception.Message, loadedEntityCount, skippedEntityCount, issues);
            }
        }

        private static bool HasTextDxfVersionMarker(Stream stream)
        {
            if (DxfReader.IsBinary(stream, resetPos: true))
                return true;

            stream.Position = 0;
            using var reader = new StreamReader(stream, Encoding.ASCII, detectEncodingFromByteOrderMarks: true,
                bufferSize: 1024, leaveOpen: true);
            var inHeader = false;
            while (true)
            {
                var codeLine = reader.ReadLine();
                var valueLine = reader.ReadLine();
                if (codeLine == null || valueLine == null)
                    return false;

                var code = codeLine.Trim();
                var value = valueLine.Trim();
                if (code == "2" && value.Equals("HEADER", StringComparison.OrdinalIgnoreCase))
                    inHeader = true;
                else if (inHeader && code == "9" && value.Equals("$ACADVER", StringComparison.OrdinalIgnoreCase))
                    return true;
                else if (inHeader && code == "0" && value.Equals("ENDSEC", StringComparison.OrdinalIgnoreCase))
                    return false;
                else if (code == "2" && value.Equals("ENTITIES", StringComparison.OrdinalIgnoreCase))
                    return false;
            }
        }

        private static DxfLoadOutcome Failed(
            SceneGraph scene,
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
            SceneGraph scene,
            Entity entity,
            Entity sourceEntity,
            LoadContext context)
        {
            if (entity == null)
                return false;

            context.CurrentSourceEntity = sourceEntity;

            if (entity.IsInvisible)
            {
                AddIssue(context, sourceEntity, entity, DxfLoadIssueKind.StyleDegraded,
                    "Entity is invisible and was omitted.");
                return false;
            }

            var vertexCount = scene.Vertices.Count;
            var indexCount = scene.Indices.Count;
            var instanceCount = scene.InstanceAttributes.Count;
            var layers = scene.Layers.ToArray();
            var meshCounts = layers.Select(layer => layer.Drawables.Count).ToArray();
            var pendingCount = context.PendingInfiniteLines.Count;
            var textureCount = scene.ImageTextures.Count;
            var issueCount = context.Issues.Count;

            try
            {
                var loaded = AddEntityCore(scene, entity, sourceEntity, context);
                if (loaded)
                {
                    AssignSceneEntity(scene, context, layers, meshCounts, entity);
                    AddLinetypeDiagnostic(sourceEntity, context, issueCount);
                }
                if (!loaded)
                {
                    RollbackEntity(scene, vertexCount, indexCount, instanceCount, textureCount, layers, meshCounts, context);
                    if (context.PendingInfiniteLines.Count > pendingCount)
                        context.PendingInfiniteLines.RemoveRange(pendingCount, context.PendingInfiniteLines.Count - pendingCount);
                    if (context.Issues.Count == issueCount)
                        AddIssue(context, sourceEntity, entity, DxfLoadIssueKind.UnsupportedEntity, "Entity type is not supported.");
                }
                return loaded;
            }
            catch (OperationCanceledException)
            {
                RollbackEntity(scene, vertexCount, indexCount, instanceCount, textureCount, layers, meshCounts, context);
                if (context.PendingInfiniteLines.Count > pendingCount)
                    context.PendingInfiniteLines.RemoveRange(pendingCount, context.PendingInfiniteLines.Count - pendingCount);
                throw;
            }
            catch (Exception exception)
            {
                RollbackEntity(scene, vertexCount, indexCount, instanceCount, textureCount, layers, meshCounts, context);
                if (context.PendingInfiniteLines.Count > pendingCount)
                    context.PendingInfiniteLines.RemoveRange(pendingCount, context.PendingInfiniteLines.Count - pendingCount);
                if (context.Issues.Count > issueCount)
                    context.Issues.RemoveRange(issueCount, context.Issues.Count - issueCount);
                AddIssue(context, sourceEntity, entity, DxfLoadIssueKind.ConversionFailed, exception.Message);
                return false;
            }
        }

        private static void AssignSceneEntity(
            SceneGraph scene,
            LoadContext context,
            ViewerLayer[] originalLayers,
            int[] originalMeshCounts,
            Entity sourceEntity)
        {
            scene.TryGetSceneEntity(context.CurrentSceneEntityId, out var sceneEntity);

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

            var planar2D = sourceEntity is not Insert && IsPlanar2DEntity(scene, sourceEntity, newMeshes);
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

                    var alreadyAssigned = geometry.EntityRanges.Any(range =>
                        ReferenceEquals(range.Entity, sceneEntity) &&
                        SameDrawOrderPath(range.DrawOrderKey, geometry.DrawOrderKey));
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

        private static bool SameDrawOrderPath(EntityDrawOrderKey? left, EntityDrawOrderKey? right)
        {
            if (left == null || right == null)
                return left == right;
            return left.CompareTo(right) == 0;
        }

        private static bool IsPlanar2DEntity(SceneGraph scene, Entity entity, IReadOnlyList<ViewerMesh> meshes)
        {
            if (meshes.Count == 0 || !HasPlanarEntitySemantics(entity))
                return false;

            var positions = new List<GpuVector3>();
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

            if (TryGetEntityPlaneNormal(entity, out var entityNormal) &&
                LiesOnPlane(positions, positions[0], entityNormal.X, entityNormal.Y, entityNormal.Z, planeTolerance))
                return true;

            return TryFitPlane(positions, planeTolerance);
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
            _ => false,
        };

        private static bool TryGetEntityPlaneNormal(Entity entity, out XYZ normal)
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
                _ => XYZ.Zero,
            };
            return double.IsFinite(normal.X) && double.IsFinite(normal.Y) && double.IsFinite(normal.Z) &&
                   Math.Sqrt(normal.X * normal.X + normal.Y * normal.Y + normal.Z * normal.Z) > Epsilon;
        }

        private static bool LiesOnPlane(
            IReadOnlyList<GpuVector3> positions,
            GpuVector3 origin,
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

        private static bool TryFitPlane(IReadOnlyList<GpuVector3> positions, double tolerance)
        {
            var origin = positions[0];
            var secondIndex = -1;
            for (var index = 1; index < positions.Count; index++)
            {
                var dx = (double)positions[index].X - origin.X;
                var dy = (double)positions[index].Y - origin.Y;
                var dz = (double)positions[index].Z - origin.Z;
                if (dx * dx + dy * dy + dz * dz > tolerance * tolerance)
                {
                    secondIndex = index;
                    break;
                }
            }
            if (secondIndex < 0)
                return false;

            var firstX = (double)positions[secondIndex].X - origin.X;
            var firstY = (double)positions[secondIndex].Y - origin.Y;
            var firstZ = (double)positions[secondIndex].Z - origin.Z;
            for (var index = secondIndex + 1; index < positions.Count; index++)
            {
                var secondX = (double)positions[index].X - origin.X;
                var secondY = (double)positions[index].Y - origin.Y;
                var secondZ = (double)positions[index].Z - origin.Z;
                var normalX = firstY * secondZ - firstZ * secondY;
                var normalY = firstZ * secondX - firstX * secondZ;
                var normalZ = firstX * secondY - firstY * secondX;
                var normalLength = Math.Sqrt(normalX * normalX + normalY * normalY + normalZ * normalZ);
                if (!double.IsFinite(normalLength) || normalLength <= tolerance * Math.Sqrt(firstX * firstX + firstY * firstY + firstZ * firstZ))
                    continue;
                return LiesOnPlane(positions, origin, normalX, normalY, normalZ, tolerance);
            }

            // Two points alone do not define a unique entity plane. Keep it in the 3D path.
            return false;
        }

        private static void RollbackEntity(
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

        private static void AddIssue(
            LoadContext context,
            Entity sourceEntity,
            Entity entity,
            DxfLoadIssueKind kind,
            string message)
        {
            var handle = HandleOf(sourceEntity);
            context.Issues.Add(new DxfLoadIssue(entity.ObjectName, handle, kind, message));
        }

        private static void AddLinetypeDiagnostic(Entity entity, LoadContext context, int issueCount)
        {
            if (context.Issues.Count != issueCount)
                return;
            var lineType = ResolveLinetype(entity);
            var hasShapeOrTextSegments = lineType?.Segments.Any(segment => segment.IsShape || segment.IsText) == true;
            if (hasShapeOrTextSegments)
            {
                if (entity is Line && lineType!.Segments.Any(segment => segment.IsText))
                    return;

                var shapeSegments = lineType!.Segments.Where(segment => segment.IsShape).ToArray();
                var shapesRendered = entity is Line line && shapeSegments.Length > 0 &&
                                     shapeSegments.All(segment => TryGetShapeStrokes(segment, context, lineType.Name, out _));
                if (shapesRendered && !lineType.Segments.Any(segment => segment.IsText))
                    return;

                var message = shapesRendered
                    ? $"Complex linetype '{lineType.Name}' contains text segments; those segments were omitted."
                    : $"Complex linetype '{lineType.Name}' contains text or SHX shape segments that could not be rendered; those segments were omitted.";
                AddIssue(context, entity, entity, DxfLoadIssueKind.StyleDegraded,
                    message);
            }
            else if (lineType?.Segments.Any() == true && lineType.Segments.All(segment => Math.Abs(segment.Length) <= Epsilon))
                AddIssue(context, entity, entity, DxfLoadIssueKind.StyleDegraded,
                    $"Linetype '{lineType.Name}' has no non-zero segment lengths; it was rendered continuously.");
        }

        private static ACadSharp.Tables.LineType? ResolveLinetype(Entity entity)
        {
            if (entity.LineType == null || entity.LineType.Name.Equals(ACadSharp.Tables.LineType.ByLayerName, StringComparison.OrdinalIgnoreCase))
                return entity.Layer?.LineType;
            if (entity.LineType.Name.Equals(ACadSharp.Tables.LineType.ByBlockName, StringComparison.OrdinalIgnoreCase))
                return entity.Layer?.LineType;
            return entity.LineType;
        }

        /// <summary>
        /// True when an INSERT (or entity) still defers LTYPE to an outer block reference.
        /// Nested ByBlock children keep walking outward while this is true; a concrete or ByLayer
        /// INSERT stops the walk (ByLayer then resolves to that INSERT's layer LTYPE).
        /// </summary>
        private static bool IsByBlockLineType(ACadSharp.Tables.LineType? lineType) =>
            lineType?.Name.Equals(ACadSharp.Tables.LineType.ByBlockName, StringComparison.OrdinalIgnoreCase) == true;

        private static bool AddEntityCore(
            SceneGraph scene,
            Entity entity,
            Entity sourceEntity,
            LoadContext context)
        {
            return entity switch
            {
                Light light => AddLight(scene, light, context),
                Arc arc => AddEntity(scene, arc, context),
                Circle circle => AddEntity(scene, circle, context),
                Dimension dimension => AddEntity(scene, dimension, context),
                Ellipse ellipse => AddEntity(scene, ellipse, context),
                Face3D face => AddEntity(scene, face, context),
                Solid3D solid3D => AddEntity(scene, solid3D, context),
                ACadSharp.Entities.Region region => AddEntity(scene, region, context),
                CadBody body => AddEntity(scene, body, context),
                Hatch hatch => AddEntity(scene, hatch, context),
                RasterImage image => AddEntity(scene, image, context),
                Insert insert => AddEntity(scene, insert, sourceEntity, context),
                Leader leader => AddEntity(scene, leader, context),
                MultiLeader multiLeader => AddEntity(scene, multiLeader, context),
                Line line => AddEntity(scene, line, context),
                Mesh mesh => AddEntity(scene, mesh, context),
                MLine mline => AddEntity(scene, mline, sourceEntity, context),
                MText mtext => AddEntity(scene, mtext, context),
                ACadSharp.Entities.Point point => AddEntity(scene, point),
                PolyfaceMesh polyface => AddEntity(scene, polyface, context),
                PolygonMesh polygonMesh => AddEntity(scene, polygonMesh, context),
                Polyline2D polyline2D => AddEntity(scene, polyline2D, context),
                Polyline3D polyline3D => AddEntity(scene, polyline3D, context),
                LwPolyline lwPolyline => AddEntity(scene, lwPolyline, context),
                Ray ray => AddEntity(scene, ray, sourceEntity, context),
                Shape shape => AddEntity(scene, shape, context),
                Solid solid => AddEntity(scene, solid, context),
                Spline spline => AddEntity(scene, spline, context),
                TextEntity text => AddEntity(scene, text, context),
                Tolerance tolerance => AddEntity(scene, tolerance),
                PdfUnderlay underlay => AddEntity(scene, underlay, context),
                Viewport => false,
                Wipeout wipeout => AddEntity(scene, wipeout, context),
                XLine xline => AddEntity(scene, xline, sourceEntity, context),
                _ => false
            };
        }

        private static void ConfigureSceneLighting(
            SceneGraph scene,
            CadDocument document,
            string file,
            List<DxfLoadIssue> issues)
        {
            var activeViewport = document.VPorts.FirstOrDefault(viewport =>
                viewport.Name.Equals(ACadSharp.Tables.VPort.DefaultName, StringComparison.OrdinalIgnoreCase));
            if (activeViewport != null)
            {
                scene.Lighting.DefaultLightingEnabled = activeViewport.UseDefaultLighting;
                scene.Lighting.UseTwoDefaultLights =
                    activeViewport.DefaultLighting == ACadSharp.Tables.DefaultLightingType.TwoDistantLights;
                var ambient = activeViewport.AmbientColor;
                scene.Lighting.AmbientColor = ambient.Index == ACadSharp.Color.Black.Index
                    ? GpuVector3.One
                    : new GpuVector3(ambient.R / 255f, ambient.G / 255f, ambient.B / 255f);
            }

            var lightingUnits = ReadLightingUnits(file);
            if (lightingUnits.HasValue)
            {
                if (lightingUnits is 0 or 1 or 2)
                    scene.Lighting.LightingUnits = lightingUnits.Value;
                else
                    issues.Add(new DxfLoadIssue(
                        "HEADER",
                        null,
                        DxfLoadIssueKind.StyleDegraded,
                        $"Unsupported $LIGHTINGUNITS value {lightingUnits.Value}; AutoCAD's default units were used."));
            }
        }

        private static int? ReadLightingUnits(string file)
        {
            using var stream = File.OpenRead(file);
            using var reader = new StreamReader(stream);
            var inHeader = false;
            var expectingSectionName = false;
            var expectingLightingUnitsValue = false;

            while (reader.ReadLine() is { } codeLine)
            {
                var valueLine = reader.ReadLine();
                if (valueLine == null ||
                    !int.TryParse(codeLine.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var code))
                    return null;

                var value = valueLine.Trim();
                if (expectingLightingUnitsValue)
                {
                    return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var units)
                        ? units
                        : null;
                }

                if (expectingSectionName && code == 2)
                {
                    inHeader = value.Equals("HEADER", StringComparison.OrdinalIgnoreCase);
                    expectingSectionName = false;
                    continue;
                }

                if (code == 0 && value.Equals("SECTION", StringComparison.OrdinalIgnoreCase))
                {
                    expectingSectionName = true;
                    inHeader = false;
                    continue;
                }

                if (code == 0 && value.Equals("ENDSEC", StringComparison.OrdinalIgnoreCase))
                {
                    if (inHeader)
                        break;
                    inHeader = false;
                    continue;
                }

                if (inHeader && code == 9 && value.Equals("$LIGHTINGUNITS", StringComparison.OrdinalIgnoreCase))
                    expectingLightingUnitsValue = true;
            }

            return null;
        }

        private static bool AddLight(SceneGraph scene, ACadSharp.Entities.Light light, LoadContext context)
        {
            if (!light.IsOn)
                return true;

            if (!Enum.IsDefined(light.Type))
            {
                AddIssue(context, light, light, DxfLoadIssueKind.StyleDegraded,
                    $"LIGHT type {(int)light.Type} is not supported; only distant, point, and spot lights are rendered.");
                return true;
            }

            if (!double.IsFinite(light.Intensity) || light.Intensity < 0 ||
                !double.IsFinite(light.Position.X) || !double.IsFinite(light.Position.Y) || !double.IsFinite(light.Position.Z) ||
                !double.IsFinite(light.Target.X) || !double.IsFinite(light.Target.Y) || !double.IsFinite(light.Target.Z))
            {
                AddIssue(context, light, light, DxfLoadIssueKind.ConversionFailed,
                    "LIGHT contains a non-finite position, target, or intensity and was ignored.");
                return true;
            }

            var packedColor = GetEntityColor(light);
            var lightColor = new GpuVector3(
                (packedColor & 0xFF) / 255f,
                ((packedColor >> 8) & 0xFF) / 255f,
                ((packedColor >> 16) & 0xFF) / 255f);
            var position = new GpuVector3((float)light.Position.X, (float)light.Position.Y, (float)light.Position.Z);
            var target = new GpuVector3((float)light.Target.X, (float)light.Target.Y, (float)light.Target.Z);
            scene.Lighting.Lights.Add(new SceneLight(
                (SceneLightType)(int)light.Type,
                position,
                target,
                lightColor,
                (float)light.Intensity,
                Enum.IsDefined(light.Attenuation) ? (SceneLightAttenuation)(int)light.Attenuation : SceneLightAttenuation.None,
                light.UseAttenuationLimits,
                (float)light.AttenuationStartLimit,
                (float)light.AttenuationEndLimit,
                (float)light.HotspotAngle,
                (float)light.FalloffAngle));

            if (light.CastShadows)
                AddIssue(context, light, light, DxfLoadIssueKind.StyleDegraded,
                    "LIGHT shadow settings were read, but shadow rendering is not supported.");

            return true;
        }

        private static string? HandleOf(Entity? entity) =>
            entity == null || entity.Handle == 0
                ? null
                : entity.Handle.ToString("X", CultureInfo.InvariantCulture);

        private static string GetEntityTypeName(Entity entity) => entity switch
        {
            AttributeDefinition => "AttributeDefinition",
            TextEntity => "Text",
            RasterImage => "Image",
            _ => entity.GetType().Name
        };

        private static ViewerLayer GetLayer(SceneGraph scene, string? name)
        {
            var layerName = string.IsNullOrWhiteSpace(name) ? "0" : name;
            var layer = scene.GetLayer(layerName);
            if (layer != null)
                return layer;

            layer = new ViewerLayer(layerName);
            scene.Layers.Add(layer);
            return layer;
        }

        private static ViewerMesh BeginMesh(
            SceneGraph scene,
            ViewerLayer layer,
            Entity entity,
            PrimitiveType primitiveType,
            uint? color = null,
            float? lineWidth = null)
        {
            var mesh = new ViewerMesh()
            {
                vertexOffset = scene.Vertices.Count,
                primitiveType = primitiveType,
                firstInstance = (uint)scene.InstanceAttributes.Count,
                RenderState = new GeometryRenderState
                {
                    AssignedLineType = MapLineType(entity.LineType),
                    Role = entity is Wipeout ? GeometryRenderRole.Wipeout : GeometryRenderRole.Standard
                }
            };
            layer.Drawables.Add(mesh);

            scene.InstanceAttributes.Add(new ViewerInstanceAttribute
            {
                Color = color ?? GetEntityColor(entity),
                LineWidth = lineWidth ?? GetLineWidth(entity.LineWeight, entity.Layer),
                primitiveType = (int)primitiveType
            });
            return mesh;
        }

        private static double EffectiveLineTypeScale(SceneGraph scene, Entity entity) =>
            EffectiveLineTypeScale(scene, entity.LineTypeScale);

        /// <summary>
        /// True when block-baked linework must defer CPU dash tessellation until INSERT time:
        /// ByBlock inherits the insert's LTYPE; layer-0 ByLayer adopts the insert layer's LTYPE.
        /// </summary>
        private static bool ShouldDeferBlockLinetypePattern(Entity entity)
        {
            if (entity.LineType?.Name.Equals(ACadSharp.Tables.LineType.ByBlockName, StringComparison.OrdinalIgnoreCase) == true)
                return true;

            var isByLayer = entity.LineType == null ||
                            entity.LineType.Name.Equals(ACadSharp.Tables.LineType.ByLayerName, StringComparison.OrdinalIgnoreCase);
            return isByLayer && IsLayerZero(entity.Layer?.Name);
        }

        private static bool NeedsInheritedBlockLinetypeRetessellation(BlockGeometryPiece piece) =>
            piece.IsDeferredLinetypePath &&
            (piece.StyleInheritance.LineTypeIsByBlock ||
             (piece.StyleInheritance.LineTypeIsByLayer && IsLayerZero(piece.LayerName)));

        /// <summary>Effective LTYPE scale from $LTSCALE and a captured child entity group 48.</summary>
        private static double EffectiveLineTypeScale(SceneGraph scene, double entityLineTypeScale)
        {
            var entityScale = Math.Max(Math.Abs(entityLineTypeScale), 1e-6);
            var globalScale = Math.Max(Math.Abs(scene.GlobalLineTypeScale), 1e-6);
            return entityScale * globalScale;
        }

        private static double[]? BuildSimpleLinetypePattern(SceneGraph scene, Entity entity) =>
            BuildSimpleLinetypePattern(ResolveLinetype(entity), EffectiveLineTypeScale(scene, entity));

        /// <summary>
        /// Builds a dash/gap/dot pattern from LTYPE group-49 lengths.
        /// Unavailable text/SHX complex segments keep their absolute length as a blank (gap) slot so
        /// the period and later dash stations stay aligned with the DXF definition.
        /// </summary>
        private static double[]? BuildSimpleLinetypePattern(ACadSharp.Tables.LineType? lineType, double scale)
        {
            var segments = lineType?.Segments.ToArray();
            if (segments is not { Length: > 0 } || !segments.Any(segment => Math.Abs(segment.Length) > Epsilon))
                return null;

            var safeScale = Math.Max(Math.Abs(scale), 1e-6);
            var pattern = new double[segments.Length];
            for (var i = 0; i < segments.Length; i++)
            {
                var length = segments[i].Length * safeScale;
                // Complex text/SHX elements occupy their group-49 length even when the glyph is omitted.
                pattern[i] = segments[i].IsShape || segments[i].IsText ? -Math.Abs(length) : length;
            }

            var period = 0.0;
            foreach (var length in pattern)
                period += Math.Abs(length);
            if (period <= Epsilon)
                return null;

            // Continuous-only definitions (all positive dashes) are not tessellated here.
            if (!pattern.Any(length => length <= Epsilon))
                return null;
            return pattern;
        }

        private static bool AddLineStrip(
            SceneGraph scene,
            ViewerLayer layer,
            IReadOnlyList<GpuVector3> points,
            Entity entity,
            bool close = false,
            uint? color = null,
            float? lineWidth = null,
            LoadContext? context = null,
            XYZ? deferredEntityNormal = null)
        {
            if (points.Count < 2)
                return false;

            // Block bake: keep a continuous path so INSERT can retessellate with inherited LTYPE data.
            if (context?.CaptureBlockStyleInheritance == true && ShouldDeferBlockLinetypePattern(entity))
            {
                var deferred = BeginMesh(scene, layer, entity, PrimitiveType.LineStrip, color, lineWidth);
                foreach (var point in points)
                    scene.Vertices.Add(new ViewerVertex(point));
                if (close)
                    scene.Vertices.Add(new ViewerVertex(points[0]));
                deferred.vertexCount = (uint)(points.Count + (close ? 1 : 0));
                var normal = deferredEntityNormal ??
                             (TryGetEntityPlaneNormal(entity, out var entityNormal) ? entityNormal : XYZ.AxisZ);
                context.DeferredBlockLinetypeByGeometry[deferred] = new DeferredBlockLinetypePath(
                    entity.LineTypeScale,
                    normal);
                return true;
            }

            var pattern = BuildSimpleLinetypePattern(scene, entity);
            if (pattern != null)
            {
                if (AddDashedLineStrip(scene, layer, points, entity, pattern, close, color, lineWidth))
                    return true;

                // Gap-only / omitted-symbol patterns must not collapse to a continuous stroke.
                // Keep the entity loaded without inventing solid geometry for blank slots.
                if (pattern.All(length => length < -Epsilon))
                    return true;
            }

            var mesh = BeginMesh(scene, layer, entity, PrimitiveType.LineStrip, color, lineWidth);
            foreach (var point in points)
                scene.Vertices.Add(new ViewerVertex(point));
            if (close)
                scene.Vertices.Add(new ViewerVertex(points[0]));
            mesh.vertexCount = (uint)(points.Count + (close ? 1 : 0));
            return true;
        }

        private static bool AddLineSegments(
            SceneGraph scene,
            ViewerLayer layer,
            IReadOnlyList<GpuVector3> points,
            Entity entity,
            GeometryRenderRole role = GeometryRenderRole.Standard)
        {
            if (points.Count < 2)
                return false;
            var mesh = BeginMesh(scene, layer, entity, PrimitiveType.Lines);
            mesh.RenderState.Role = role;
            foreach (var point in points)
                scene.Vertices.Add(new ViewerVertex(point));
            mesh.vertexCount = (uint)points.Count;
            return true;
        }

        /// <summary>
        /// DXF LTYPE lengths: positive = dash, negative = gap, zero = point at the current pattern station.
        /// Zero-length elements do not invent a short dash from path length (Autodesk LTYPE group 49).
        /// </summary>
        private static bool ApplyLinetypePatternToPath(
            IReadOnlyList<GpuVector3> path,
            IReadOnlyList<double> pattern,
            List<(GpuVector3 Start, GpuVector3 End)> dashes,
            List<GpuVector3> dots,
            int maxPrimitives = int.MaxValue)
        {
            if (path.Count < 2 || pattern.Count == 0 || maxPrimitives <= 0)
                return true;

            var cumulative = new double[path.Count];
            for (var i = 1; i < path.Count; i++)
                cumulative[i] = cumulative[i - 1] + (path[i] - path[i - 1]).Length;
            var totalLength = cumulative[^1];
            if (!double.IsFinite(totalLength))
                return false;
            if (totalLength <= Epsilon)
                return true;

            var period = 0.0;
            foreach (var length in pattern)
                period += Math.Abs(length);
            if (!double.IsFinite(period))
                return false;
            if (period <= Epsilon)
                return true;

            var positiveCount = pattern.Count(length => length > Epsilon);
            var dotCount = pattern.Count(length => Math.Abs(length) <= Epsilon);
            if (positiveCount == 0 && dotCount == 0)
                return true;

            if (!TryEstimateLinetypeCycles(0, totalLength, period, pattern.Count, out var maximumCycles))
                return false;

            if (!TryMultiplyLinetypeCount(maximumCycles, positiveCount, out var dashElementsPerCycle) ||
                !TryMultiplyLinetypeCount(dashElementsPerCycle, path.Count - 1L, out var maximumDashes) ||
                !TryMultiplyLinetypeCount(maximumCycles, dotCount, out var maximumDots) ||
                maximumDashes > long.MaxValue - maximumDots ||
                maximumDashes + maximumDots > maxPrimitives ||
                maximumDashes > Array.MaxLength / 2L ||
                maximumDots > Array.MaxLength - (long)dots.Count ||
                maximumDashes > Array.MaxLength - (long)dashes.Count)
                return false;

            try
            {
                dashes.EnsureCapacity(dashes.Count + (int)maximumDashes);
                dots.EnsureCapacity(dots.Count + (int)maximumDots);
                var cycleStart = 0.0;
                var cycles = 0;
                while (cycleStart < totalLength + Epsilon)
                {
                    if (cycles++ >= maximumCycles)
                        return FailLinetypePatternCollection(dashes, dots);

                    var cursor = cycleStart;
                    foreach (var dash in pattern)
                    {
                        var length = Math.Abs(dash);
                        if (length <= Epsilon)
                        {
                            if (cursor >= -Epsilon && cursor <= totalLength + Epsilon &&
                                TrySamplePath(path, cumulative, cursor, out var point))
                                dots.Add(point);
                            continue;
                        }

                        var next = cursor + length;
                        if (dash > Epsilon)
                            AppendPathInterval(path, cumulative, Math.Max(cursor, 0), Math.Min(next, totalLength), dashes,
                                maxPrimitives - dots.Count);
                        cursor = next;
                    }

                    var nextCycle = cycleStart + period;
                    if (!double.IsFinite(nextCycle) || nextCycle <= cycleStart)
                        return FailLinetypePatternCollection(dashes, dots);
                    cycleStart = nextCycle;
                }

                return true;
            }
            catch (Exception exception) when (
                exception is OutOfMemoryException or OverflowException or ArgumentOutOfRangeException)
            {
                return FailLinetypePatternCollection(dashes, dots);
            }
        }

        private static bool TryEstimateLinetypeCycles(
            double firstCycle,
            double endParameter,
            double period,
            int patternElementCount,
            out int maximumCycles)
        {
            maximumCycles = 0;
            var remaining = endParameter + Epsilon - firstCycle;
            if (!double.IsFinite(remaining) || remaining < 0)
                return false;

            var cycleCount = Math.Ceiling(remaining / period) + 1;
            if (!double.IsFinite(cycleCount) || cycleCount > Array.MaxLength ||
                cycleCount * patternElementCount > Array.MaxLength)
                return false;

            maximumCycles = (int)cycleCount;
            return true;
        }

        private static bool TryMultiplyLinetypeCount(long left, long right, out long product)
        {
            product = 0;
            if (left < 0 || right < 0 || left > 0 && right > long.MaxValue / left)
                return false;

            product = left * right;
            return true;
        }

        private static bool FailLinetypePatternCollection<T>(
            List<(GpuVector3 Start, GpuVector3 End)> dashes,
            List<T> dots)
        {
            dashes.Clear();
            dots.Clear();
            return false;
        }

        private static bool ApplyLinetypePatternToRay(
            GpuVector3 origin,
            GpuVector3 direction,
            double startParameter,
            double endParameter,
            IReadOnlyList<double> pattern,
            List<(GpuVector3 Start, GpuVector3 End)> dashes,
            List<GpuVector3> dots,
            int maxPrimitives)
        {
            if (pattern.Count == 0)
                return true;
            if (!double.IsFinite(startParameter) || !double.IsFinite(endParameter) ||
                endParameter < startParameter - Epsilon || maxPrimitives <= 0)
                return false;

            var period = 0.0;
            foreach (var length in pattern)
                period += Math.Abs(length);
            if (!double.IsFinite(period))
                return false;
            if (period <= Epsilon)
                return true;

            var positiveCount = pattern.Count(length => length > Epsilon);
            var dotCount = pattern.Count(length => Math.Abs(length) <= Epsilon);
            if (positiveCount == 0 && dotCount == 0)
                return true;

            var cycleStart = Math.Floor(startParameter / period) * period;
            if (!double.IsFinite(cycleStart))
                return false;

            if (!TryEstimateLinetypeCycles(cycleStart, endParameter, period, pattern.Count, out var maximumCycles))
                return false;

            if (!TryMultiplyLinetypeCount(maximumCycles, positiveCount, out var maximumDashes) ||
                !TryMultiplyLinetypeCount(maximumCycles, dotCount, out var maximumDots) ||
                maximumDashes > long.MaxValue - maximumDots ||
                maximumDashes + maximumDots > maxPrimitives ||
                maximumDashes > Array.MaxLength / 2L - dashes.Count ||
                maximumDots > Array.MaxLength - (long)dots.Count)
                return false;

            try
            {
                dashes.EnsureCapacity(dashes.Count + (int)maximumDashes);
                dots.EnsureCapacity(dots.Count + (int)maximumDots);
                var cycles = 0;
                while (cycleStart <= endParameter + Epsilon)
                {
                    if (cycles++ >= maximumCycles)
                        return FailLinetypePatternCollection(dashes, dots);

                    var cursor = cycleStart;
                    foreach (var dash in pattern)
                    {
                        var length = Math.Abs(dash);
                        if (length <= Epsilon)
                        {
                            if (cursor >= startParameter - Epsilon && cursor <= endParameter + Epsilon)
                                dots.Add(origin + direction * (float)cursor);
                            continue;
                        }

                        var next = cursor + length;
                        if (dash > Epsilon)
                        {
                            var clippedStart = Math.Max(cursor, startParameter);
                            var clippedEnd = Math.Min(next, endParameter);
                            if (clippedEnd - clippedStart > Epsilon)
                            {
                                dashes.Add((
                                    origin + direction * (float)clippedStart,
                                    origin + direction * (float)clippedEnd));
                            }
                        }

                        cursor = next;
                    }

                    var nextCycle = cycleStart + period;
                    if (!double.IsFinite(nextCycle) || nextCycle <= cycleStart)
                        return FailLinetypePatternCollection(dashes, dots);
                    cycleStart = nextCycle;
                }

                return true;
            }
            catch (Exception exception) when (
                exception is OutOfMemoryException or OverflowException or ArgumentOutOfRangeException)
            {
                return FailLinetypePatternCollection(dashes, dots);
            }
        }

        private static bool TrySamplePath(
            IReadOnlyList<GpuVector3> path,
            IReadOnlyList<double> cumulative,
            double distance,
            out GpuVector3 point)
        {
            if (distance <= Epsilon)
            {
                point = path[0];
                return true;
            }

            var total = cumulative[^1];
            if (distance >= total - Epsilon)
            {
                point = path[^1];
                return true;
            }

            for (var i = 1; i < path.Count; i++)
            {
                if (cumulative[i] + Epsilon < distance)
                    continue;
                var segmentStart = cumulative[i - 1];
                var segmentLength = cumulative[i] - segmentStart;
                if (segmentLength <= Epsilon)
                {
                    point = path[i];
                    return true;
                }

                var t = (distance - segmentStart) / segmentLength;
                point = path[i - 1] + (path[i] - path[i - 1]) * (float)t;
                return true;
            }

            point = default;
            return false;
        }

        private static void AppendPathInterval(
            IReadOnlyList<GpuVector3> path,
            IReadOnlyList<double> cumulative,
            double startDistance,
            double endDistance,
            List<(GpuVector3 Start, GpuVector3 End)> dashes,
            int maxDashes)
        {
            if (endDistance - startDistance <= Epsilon || maxDashes <= 0)
                return;

            for (var i = 1; i < path.Count; i++)
            {
                var segmentStart = cumulative[i - 1];
                var segmentEnd = cumulative[i];
                if (segmentEnd < startDistance - Epsilon || segmentStart > endDistance + Epsilon)
                    continue;

                var clippedStart = Math.Max(startDistance, segmentStart);
                var clippedEnd = Math.Min(endDistance, segmentEnd);
                if (clippedEnd - clippedStart <= Epsilon)
                    continue;

                var length = segmentEnd - segmentStart;
                if (length <= Epsilon)
                    continue;

                var startT = (clippedStart - segmentStart) / length;
                var endT = (clippedEnd - segmentStart) / length;
                dashes.Add((
                    path[i - 1] + (path[i] - path[i - 1]) * (float)startT,
                    path[i - 1] + (path[i] - path[i - 1]) * (float)endT));
                if (dashes.Count >= maxDashes)
                    return;
            }
        }

        private static bool AddDashedLineStrip(
            SceneGraph scene,
            ViewerLayer layer,
            IReadOnlyList<GpuVector3> points,
            Entity entity,
            double[] pattern,
            bool close,
            uint? color,
            float? lineWidth = null)
        {
            var path = points.ToList();
            if (close && path.Count > 2)
                path.Add(path[0]);

            var dashes = new List<(GpuVector3 Start, GpuVector3 End)>();
            var dots = new List<GpuVector3>();
            if (!ApplyLinetypePatternToPath(path, pattern, dashes, dots))
            {
                System.Diagnostics.Trace.WriteLine(
                    "Linetype pattern exceeds supported buffer capacity; omitting the affected line strip.");
                return true;
            }

            var loaded = false;
            if (dashes.Count > 0)
            {
                var mesh = BeginMesh(scene, layer, entity, PrimitiveType.Lines, color, lineWidth);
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
                var mesh = BeginMesh(scene, layer, entity, PrimitiveType.Points, color, lineWidth);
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

        private static bool AddTriangles(
            SceneGraph scene,
            ViewerLayer layer,
            IReadOnlyList<GpuVector3> points,
            Entity entity,
            uint? color = null,
            bool keepFilledInWireframe = false,
            bool generateMeshEdges = true,
            Entity? styleEntity = null,
            bool inheritLayerStyle = true,
            bool isFace3DFill = false,
            LoadContext? context = null,
            bool surfaceMeshFill = false,
            int textureIndex = -1,
            AABB? textureBounds = null,
            bool useHatchGradientUv = false)
        {
            if (points.Count < 3)
                return false;

            var validPointCount = points.Count - points.Count % 3;
            if (validPointCount < 3)
                return false;

            var mesh = BeginMesh(scene, layer, styleEntity ?? entity, PrimitiveType.Triangles, color);
            mesh.RenderState.TextureIndex = textureIndex;
            if (!mesh.RenderState.IsWipeout)
            {
                if (isFace3DFill)
                    mesh.RenderState.Role = GeometryRenderRole.Face3DFill;
                else if (keepFilledInWireframe)
                    mesh.RenderState.Role = GeometryRenderRole.AnnotationFill;
                else if (surfaceMeshFill)
                    mesh.RenderState.Role = GeometryRenderRole.SurfaceMeshFill;
            }
            mesh.RenderState.EdgePolicy = generateMeshEdges ? GeometryEdgePolicy.Generate : GeometryEdgePolicy.Suppress;
            if (!mesh.RenderState.IsWipeout && mesh.RenderState.Role != GeometryRenderRole.AnnotationFill && context != null)
                ApplyMaterial(scene, mesh, styleEntity ?? entity, context);

            var hasMaterialTexture = mesh.RenderState.MaterialTextureIndex >= 0;
            var hasTextureCoordinates = hasMaterialTexture || textureIndex >= 0;
            var planarBounds = textureBounds ?? (hasMaterialTexture ? BoundsOf(points) : default);
            for (var i = 0; i < validPointCount; i += 3)
            {
                var a = points[i];
                var b = points[i + 1];
                var c = points[i + 2];
                var normal = GpuVector3.Cross(b - a, c - a);
                if (normal.LengthSquared < 1e-12f)
                    continue;
                normal.Normalize();
                OpenTK.Mathematics.Vector2 Uv(GpuVector3 point) =>
                    useHatchGradientUv
                        ? ProjectHatchGradientUv(point, planarBounds)
                        : ProjectUv(point, planarBounds);
                scene.Vertices.Add(new ViewerVertex(a, normal, hasTextureCoordinates ? Uv(a) : default));
                scene.Vertices.Add(new ViewerVertex(b, normal, hasTextureCoordinates ? Uv(b) : default));
                scene.Vertices.Add(new ViewerVertex(c, normal, hasTextureCoordinates ? Uv(c) : default));
            }

            mesh.vertexCount = (uint)(scene.Vertices.Count - mesh.vertexOffset);
            if (mesh.vertexCount == 0)
            {
                layer.Drawables.Remove(mesh);
                scene.InstanceAttributes.RemoveAt(scene.InstanceAttributes.Count - 1);
                return false;
            }
            if (context?.CaptureBlockStyleInheritance == true)
            {
                var inheritanceSource = styleEntity ?? entity;
                var inheritance = BlockStyleInheritance.FromEntity(inheritanceSource);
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

        private static AABB BoundsOf(IReadOnlyList<GpuVector3> points)
        {
            var bounds = new AABB();
            foreach (var point in points)
                bounds.Merge(point);
            return bounds;
        }

        private static OpenTK.Mathematics.Vector2 ProjectUv(GpuVector3 point, AABB bounds)
        {
            var size = bounds.Size();
            if (size.X >= size.Y && size.X >= size.Z)
                return new OpenTK.Mathematics.Vector2(
                    size.Y > 1e-6f ? (point.Y - bounds.Min.Y) / size.Y : 0,
                    size.Z > 1e-6f ? (point.Z - bounds.Min.Z) / size.Z : 0);
            if (size.Y >= size.Z)
                return new OpenTK.Mathematics.Vector2(
                    size.X > 1e-6f ? (point.X - bounds.Min.X) / size.X : 0,
                    size.Z > 1e-6f ? (point.Z - bounds.Min.Z) / size.Z : 0);
            return new OpenTK.Mathematics.Vector2(
                size.X > 1e-6f ? (point.X - bounds.Min.X) / size.X : 0,
                size.Y > 1e-6f ? (point.Y - bounds.Min.Y) / size.Y : 0);
        }

        private static OpenTK.Mathematics.Vector2 ProjectHatchGradientUv(GpuVector3 point, AABB bounds)
        {
            var size = bounds.Size();
            var diameter = Math.Min(size.X, size.Y);
            if (!float.IsFinite(diameter) || diameter <= 1e-6f)
                return OpenTK.Mathematics.Vector2.Zero;

            // Keep spherical profiles circular in drawing units. A non-square boundary
            // clips the unit disc to its narrower dimension rather than stretching it.
            var radius = diameter * 0.5f;
            var center = (bounds.Min + bounds.Max) * 0.5f;
            return new OpenTK.Mathematics.Vector2(
                0.5f + (point.X - center.X) / diameter,
                0.5f + (point.Y - center.Y) / diameter);
        }

        private static void ApplyMaterial(SceneGraph scene, ViewerMesh mesh, Entity entity, LoadContext context)
        {
            MaterialSceneBinder.Apply(scene, mesh, entity, context.CurrentSourceEntity, context.BaseDirectory, context.Issues);
        }

        private static int ResolvePendingInfiniteLines(SceneGraph scene, LoadContext context)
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
            var unresolvedRoots = new HashSet<Entity>(ReferenceEqualityComparer.Instance);
            var resolvedRoots = new HashSet<Entity>(ReferenceEqualityComparer.Instance);
            var rootsWithFiniteGeometry = new HashSet<Entity>(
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
                    // Keep a valid seed segment for lines outside the initial drawing extent.
                    // The renderer replaces it with the current view intersection on the first frame.
                    start = pending.BothDirections ? origin - direction : origin;
                    end = origin + direction;
                }

                var firstMesh = pending.Layer.Drawables.Count;
                if (AddInfiniteLine(scene, pending.Layer, start, end, origin, direction, pending))
                {
                    for (var meshIndex = firstMesh; meshIndex < pending.Layer.Drawables.Count; meshIndex++)
                    {
                        var geometry = pending.Layer.Drawables[meshIndex];
                        if (pending.SceneEntityId >= 0 &&
                            scene.TryGetSceneEntity(pending.SceneEntityId, out var entity) && entity != null)
                            geometry.EntityRanges.Add(new EntityGeometryRange(entity, 0, geometry.vertexCount, 0, 0));

                        if (context.CaptureBlockStyleInheritance)
                            context.BlockStyleByGeometry[geometry] = pending.StyleInheritance ??
                                BlockStyleInheritance.FromEntity(
                                    pending.Source,
                                    hasColorOverride: pending.ColorOverride.HasValue,
                                    hasLineWidthOverride: pending.LineWidthOverride.HasValue);
                    }
                    resolvedRoots.Add(pending.RootEntity);
                }
            }
            context.PendingInfiniteLines.Clear();
            return unresolvedRoots.Count(root => !rootsWithFiniteGeometry.Contains(root) && !resolvedRoots.Contains(root));
        }

        private static bool AddInfiniteLine(
            SceneGraph scene,
            ViewerLayer layer,
            GpuVector3 start,
            GpuVector3 end,
            GpuVector3 origin,
            GpuVector3 direction,
            PendingInfiniteLine pending)
        {
            // Pattern scale uses the captured source-entity group 48, not INSERT group 48, even
            // when ByBlock color/weight temporarily retarget StyleSource onto the INSERT.
            var patternScaleFactor = EffectiveLineTypeScale(scene, pending.LineTypeScale);
            var pattern = pending.LineTypeOverride != null
                ? BuildSimpleLinetypePattern(pending.LineTypeOverride, patternScaleFactor)
                : BuildSimpleLinetypePattern(ResolveLinetype(pending.Source), patternScaleFactor);
            if (pattern != null && Math.Abs(pending.PatternScale - 1.0) > Epsilon)
            {
                var scaled = new double[pattern.Length];
                for (var i = 0; i < pattern.Length; i++)
                    scaled[i] = pattern[i] * pending.PatternScale;
                pattern = scaled;
            }

            if (pattern == null)
            {
                var mesh = BeginMesh(
                    scene,
                    layer,
                    pending.Source,
                    PrimitiveType.Lines,
                    pending.ColorOverride,
                    pending.LineWidthOverride);
                scene.Vertices.Add(new ViewerVertex(start));
                scene.Vertices.Add(new ViewerVertex(end));
                mesh.vertexCount = 2;
                mesh.InfiniteLine = new InfiniteLineDefinition(origin, direction, pending.BothDirections);
                return true;
            }

            var startParameter = GpuVector3.Dot(start - origin, direction);
            var endParameter = GpuVector3.Dot(end - origin, direction);
            if (endParameter < startParameter)
                (startParameter, endParameter) = (endParameter, startParameter);

            var dashes = new List<(GpuVector3 Start, GpuVector3 End)>();
            var dots = new List<GpuVector3>();
            if (!ApplyLinetypePatternToRay(
                origin,
                direction,
                startParameter,
                endParameter,
                pattern,
                dashes,
                dots,
                int.MaxValue))
            {
                System.Diagnostics.Trace.WriteLine(
                    "Infinite linetype pattern exceeds supported buffer capacity; omitting the affected RAY/XLINE.");
                return false;
            }

            var needsDashes = pattern.Any(length => length > Epsilon);
            var needsDots = pattern.Any(length => Math.Abs(length) <= Epsilon);
            if (!needsDashes && !needsDots)
                return true;

            var meshCount = (needsDashes ? 1 : 0) + (needsDots ? 1 : 0);
            var initialDashCapacity = needsDashes ? Math.Max(2L, (long)dashes.Count * 2) : 0;
            var initialDotCapacity = needsDots ? Math.Max(1, dots.Count) : 0;
            var requestedVertexCount = (long)scene.Vertices.Count + initialDashCapacity + initialDotCapacity;
            var requestedInstanceCount = (long)scene.InstanceAttributes.Count + meshCount;
            var requestedDrawableCount = (long)layer.Drawables.Count + meshCount;
            if (requestedVertexCount > Array.MaxLength ||
                requestedInstanceCount > Array.MaxLength ||
                requestedDrawableCount > Array.MaxLength)
                return false;

            try
            {
                scene.Vertices.EnsureCapacity((int)requestedVertexCount);
                scene.InstanceAttributes.EnsureCapacity((int)requestedInstanceCount);
                layer.Drawables.EnsureCapacity((int)requestedDrawableCount);
            }
            catch (Exception exception) when (
                exception is OutOfMemoryException or OverflowException or ArgumentOutOfRangeException)
            {
                System.Diagnostics.Trace.WriteLine(
                    "Infinite linetype output could not reserve the required buffers; omitting the affected RAY/XLINE.");
                return false;
            }

            var loaded = false;

            if (needsDashes)
            {
                // Capacity starts at the active dash vertex count (minimum 2) and grows on demand.
                // vertexCount is the active draw count — unused capacity slots are never drawn.
                var active = Math.Max(2, dashes.Count * 2);
                var mesh = BeginMesh(
                    scene,
                    layer,
                    pending.Source,
                    PrimitiveType.Lines,
                    pending.ColorOverride,
                    pending.LineWidthOverride);
                mesh.RenderState.AssignedLineType = LineType.Continuous;
                foreach (var (dashStart, dashEnd) in dashes)
                {
                    scene.Vertices.Add(new ViewerVertex(dashStart));
                    scene.Vertices.Add(new ViewerVertex(dashEnd));
                }

                while (scene.Vertices.Count - mesh.vertexOffset < active)
                {
                    scene.Vertices.Add(new ViewerVertex(start));
                    scene.Vertices.Add(new ViewerVertex(start));
                }

                mesh.vertexCount = (uint)(dashes.Count * 2);
                mesh.InfiniteLine = new InfiniteLineDefinition(
                    origin,
                    direction,
                    pending.BothDirections,
                    pattern,
                    active);
                mesh.InfiniteClipStartParameter = startParameter;
                mesh.InfiniteClipEndParameter = endParameter;
                loaded = true;
            }

            if (needsDots)
            {
                var activeCapacity = Math.Max(1, dots.Count);
                var mesh = BeginMesh(
                    scene,
                    layer,
                    pending.Source,
                    PrimitiveType.Points,
                    pending.ColorOverride,
                    pending.LineWidthOverride);
                mesh.RenderState.AssignedLineType = LineType.Continuous;
                mesh.RenderState.PointMarkerStyle = PointMarkerStyle.Native;
                foreach (var point in dots)
                    scene.Vertices.Add(new ViewerVertex(point));

                while (scene.Vertices.Count - mesh.vertexOffset < activeCapacity)
                    scene.Vertices.Add(new ViewerVertex(start));

                mesh.vertexCount = (uint)dots.Count;
                mesh.InfiniteLine = new InfiniteLineDefinition(
                    origin,
                    direction,
                    pending.BothDirections,
                    pattern,
                    activeCapacity);
                mesh.InfiniteClipStartParameter = startParameter;
                mesh.InfiniteClipEndParameter = endParameter;
                loaded = true;
            }

            return loaded;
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

        private static string? ResolvePath(string baseDirectory, string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;
            return Path.GetFullPath(path.Trim().Trim('"'), baseDirectory);
        }

        private static bool SamePoint(XYZ a, XYZ b)
        {
            return Math.Abs(a.X - b.X) <= Epsilon && Math.Abs(a.Y - b.Y) <= Epsilon && Math.Abs(a.Z - b.Z) <= Epsilon;
        }
    }
}

