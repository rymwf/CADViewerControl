// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Header;
using CSMath;
using Vec3 = CadViewer3D.Mathematics.Vec3;
using CadViewer3D.Render;
using CadViewer3D.Scene;
using ViewerLayer = CadViewer3D.Scene.Layer;
using ViewerMesh = CadViewer3D.Scene.SceneGeometry;
using ViewerVertex = CadViewer3D.Scene.Vertex;

namespace CadViewer3D.Load
{
    internal sealed class LoadContext
    {
        internal LoadContext(
            string baseDirectory,
            List<DxfLoadIssue> issues,
            HatchPatternCatalog hatchPatterns,
            FontCatalog fonts,
            CancellationToken cancellationToken = default,
            Dictionary<string, BlockTemplate>? blockTemplates = null,
            HashSet<string>? blockTemplatesInProgress = null,
            Dictionary<string, XClipFilter>? xclipFilters = null,
            HatchGradientShiftOptions? gradientShiftOptions = null,
            ShxShapeCatalog? shapeFiles = null,
            int maxHatchPatternSegments = HatchConversion.DefaultMaxHatchPatternSegments,
            IPdfUnderlayRenderer? pdfUnderlayRenderer = null,
            bool allowDefaultPdfUnderlayRenderer = true)
        {
            ArgumentNullException.ThrowIfNull(fonts);
            BaseDirectory = baseDirectory;
            Issues = issues;
            HatchPatterns = hatchPatterns;
            Fonts = fonts;
            Cancellation = cancellationToken;
            BlockTemplates = blockTemplates ?? new Dictionary<string, BlockTemplate>(StringComparer.OrdinalIgnoreCase);
            BlockTemplatesInProgress = blockTemplatesInProgress ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            XClipFilters = xclipFilters ?? new Dictionary<string, XClipFilter>(StringComparer.OrdinalIgnoreCase);
            GradientShiftOptions = gradientShiftOptions ?? HatchGradientShiftOptions.Default;
            ShapeFiles = shapeFiles ?? ShxShapeCatalog.Empty;
            MaxHatchPatternSegments = HatchConversion.ValidateMaxHatchPatternSegments(maxHatchPatternSegments);
            PdfUnderlayRenderer = pdfUnderlayRenderer;
            AllowDefaultPdfUnderlayRenderer = allowDefaultPdfUnderlayRenderer;
        }

        internal string BaseDirectory { get; }
        internal List<DxfLoadIssue> Issues { get; }
        internal HatchPatternCatalog HatchPatterns { get; }
        internal FontCatalog Fonts { get; }
        internal CancellationToken Cancellation { get; }
        internal List<PendingInfiniteLine> PendingInfiniteLines { get; } = [];
        // Consumed synchronously by GeometryWriter. A block bake has its own load context.
        internal List<Vec3> FaceTriangles { get; } = new(6);
        internal List<Vec3> FaceEdges { get; } = new(8);
        // AddEntity can recurse through INSERT. Check out the snapshot for the whole
        // conversion (including rollback), so children cannot overwrite parent counts.
        private (ViewerLayer[] Layers, int[] Counts)? spareLayerSnapshot;

        internal (ViewerLayer[] Layers, int[] Counts) CaptureLayers(List<ViewerLayer> layers)
        {
            var snapshot = spareLayerSnapshot is { } cached && cached.Layers.Length == layers.Count
                ? cached : (Layers: new ViewerLayer[layers.Count], Counts: new int[layers.Count]);
            spareLayerSnapshot = null;
            for (var i = 0; i < layers.Count; i++)
            {
                snapshot.Layers[i] = layers[i];
                snapshot.Counts[i] = layers[i].Drawables.Count;
            }
            return snapshot;
        }

        internal void ReleaseLayers(ViewerLayer[] layers, int[] counts) => spareLayerSnapshot = (layers, counts);

        internal Dictionary<string, BlockTemplate> BlockTemplates { get; }
        internal HashSet<string> BlockTemplatesInProgress { get; }
        internal HashSet<string> ExplodingBlocksInProgress { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, XClipFilter> XClipFilters { get; }
        internal Dictionary<Insert, XClipFilter> XClipFiltersByInsert { get; } = new(ReferenceEqualityComparer.Instance);
        internal Dictionary<string, byte[]> PdfFileBytesCache { get; } = new(StringComparer.OrdinalIgnoreCase);

        internal bool TryGetXClipFilter(Insert insert, out XClipFilter filter)
        {
            if (XClipFiltersByInsert.TryGetValue(insert, out filter!))
                return true;
            var handle = GeometryWriter.HandleOf(insert);
            if (!string.IsNullOrEmpty(handle) && XClipFilters.TryGetValue(handle, out filter!))
                return true;
            filter = null!;
            return false;
        }
        internal HatchGradientShiftOptions GradientShiftOptions { get; }
        internal ShxShapeCatalog ShapeFiles { get; }
        internal int MaxHatchPatternSegments { get; }
        internal IPdfUnderlayRenderer? PdfUnderlayRenderer { get; }
        internal bool AllowDefaultPdfUnderlayRenderer { get; }
        internal MTextLinkedColumnIndex MTextLinkedColumns { get; set; } = MTextLinkedColumnIndex.Empty;
        internal bool FillMode { get; set; } = true;
        /// <summary>
        /// Whether WIPEOUT frames are drawn. Mirrors <c>WIPEOUTVARIABLES</c> group 70 /
        /// AutoCAD <c>WIPEOUTFRAME</c> display (1 or 2); default true matches AutoCAD initial value 1.
        /// </summary>
        internal bool DisplayWipeoutFrames { get; set; } = true;
        /// <summary>
        /// Whether IMAGE frames are drawn. Mirrors <c>RASTERVARIABLES</c> group 70 /
        /// AutoCAD <c>IMAGEFRAME</c> display (1 or 2); default true matches AutoCAD initial value 1.
        /// </summary>
        internal bool DisplayImageFrames { get; set; } = true;
        /// <summary>
        /// Whether XCLIP boundaries are drawn. Mirrors the AutoCAD <c>$XCLIPFRAME</c>
        /// header value. The viewer has no plot path, so both display modes (1 and 2)
        /// are rendered while 0 remains hidden.
        /// </summary>
        internal bool DisplayXClipFrames { get; set; } = true;
        /// <summary>DXF $LTSCALE propagated into block bake scenes.</summary>
        internal double GlobalLineTypeScale { get; set; } = 1.0;
        /// <summary>DXF $ATTMODE visibility mode for block attributes (0=Off, 1=Normal, 2=On).</summary>
        internal AttributeVisibilityMode AttributeVisibility { get; set; } = AttributeVisibilityMode.Normal;
        internal EntityDrawOrderKey? CurrentDrawOrderPath { get; set; }
        internal Entity? CurrentSourceEntity { get; set; }
        internal bool CaptureBlockStyleInheritance { get; set; }
        internal BlockStyleInheritance CurrentBlockStyleInheritance { get; set; }
        internal Dictionary<ViewerMesh, BlockStyleInheritance> BlockStyleByGeometry { get; } = new(ReferenceEqualityComparer.Instance);
        internal Dictionary<HatchGradientTextureKey, int> HatchGradientTextureIndexes { get; } = [];
        internal Dictionary<MaterialTextureCacheKey, int> MaterialTextureCache { get; } = [];
        internal Dictionary<string, ShxShapeFile?> LinetypeShapeFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>
        /// Continuous stroke paths deferred during block bake so INSERT-time inheritance can
        /// retessellate only those paths (not fills/topology edges).
        /// </summary>
        internal Dictionary<ViewerMesh, DeferredBlockLinetypePath> DeferredBlockLinetypeByGeometry { get; } = new(ReferenceEqualityComparer.Instance);
        internal int CurrentSceneEntityId { get; set; } = -1;
        internal string? CurrentEntityHandle { get; set; }
        internal int InsertTemplateInstantiations { get; set; }
        internal int InsertExplodeFallbacks { get; set; }
    }

    internal sealed class MTextLinkedColumnIndex
    {
        internal static MTextLinkedColumnIndex Empty { get; } = new(null, null);

        private readonly Dictionary<ulong, string>? mergedValuesByPrimary;
        private readonly HashSet<ulong>? linkedChildHandles;

        internal MTextLinkedColumnIndex(
            Dictionary<ulong, string>? mergedValuesByPrimary,
            HashSet<ulong>? linkedChildHandles)
        {
            this.mergedValuesByPrimary = mergedValuesByPrimary;
            this.linkedChildHandles = linkedChildHandles;
        }

        internal bool IsLinkedChild(ulong handle) =>
            linkedChildHandles != null && linkedChildHandles.Contains(handle);

        internal bool TryGetMergedValue(ulong handle, out string mergedValue)
        {
            if (mergedValuesByPrimary != null && mergedValuesByPrimary.TryGetValue(handle, out var value))
            {
                mergedValue = value;
                return true;
            }

            mergedValue = string.Empty;
            return false;
        }
    }

    internal sealed class BlockTemplate
    {
        internal List<BlockGeometryPiece> GeometryPieces { get; } = [];
        internal List<BlockInfiniteLine> InfiniteLines { get; } = [];
        internal List<SceneLight> Lights { get; } = [];
        internal List<DxfLoadIssue> Issues { get; } = [];
        /// <summary>When true, inserts of this block must use Explode (e.g. embedded images).</summary>
        internal bool RequiresExplode { get; set; }
    }

    internal sealed class BlockGeometryPiece
    {
        internal required string LayerName { get; init; }
        internal required GeometryPrimitive PrimitiveType { get; init; }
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
        internal SurfaceFaceTopology? SurfaceFaces { get; init; }
        /// <summary>
        /// True only for continuous stroke paths deferred for ByBlock / layer-0 ByLayer
        /// inheritance — never fills or topology edges.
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
    internal sealed class DeferredWidePolylineSpec
    {
        internal required RibbonVertex[] Vertices { get; init; }
        internal bool IsClosed { get; init; }
        internal double Elevation { get; init; }
    }

    /// <summary>Bake-time metadata for a deferred ByBlock/layer-0 ByLayer stroke or wide path.</summary>
    internal readonly record struct DeferredBlockLinetypePath(
        double LineTypeScale,
        XYZ EntityNormal,
        DeferredWidePolylineSpec? WidePolyline = null);

    internal readonly record struct BlockStyleInheritance(
        bool ColorIsByBlock,
        bool ColorIsByLayer,
        bool LineWidthIsByBlock,
        bool LineWidthIsByLayer,
        bool LineTypeIsByBlock,
        bool LineTypeIsByLayer,
        bool TransparencyFollowsLayer,
        bool TransparencyIsByBlock = false)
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
                FollowsLayerTransparency(entity.Transparency),
                !hasColorOverride && entity.Transparency.IsByBlock);

        internal (uint Color, float LineWidth, BlockStyleInheritance NextInheritance) ResolveStyleForInsert(
            uint bakedColor,
            float bakedLineWidth,
            Insert insert,
            bool adoptsLayer,
            bool isTopLevel)
        {
            var rgb = bakedColor & 0x00FFFFFFu;
            var alpha = (byte)(bakedColor >> 24);
            var lineWidth = bakedLineWidth;

            var nextColorByBlock = ColorIsByBlock;
            var nextColorByLayer = ColorIsByLayer;
            if (ColorIsByBlock)
            {
                if (insert.Color.IsByBlock)
                {
                    if (isTopLevel)
                    {
                        // Top-level unresolved ByBlock resolves to AutoCAD ACI 7 (white).
                        rgb = 0x00FFFFFFu;
                        nextColorByBlock = false;
                        nextColorByLayer = false;
                    }
                    else
                    {
                        nextColorByBlock = true;
                        nextColorByLayer = false;
                    }
                }
                else if (insert.Color.IsByLayer)
                {
                    rgb = StyleResolver.GetColor(ACadSharp.Color.ByLayer, insert.Layer) & 0x00FFFFFFu;
                    nextColorByBlock = false;
                    nextColorByLayer = StyleResolver.IsLayerZero(insert.Layer?.Name);
                }
                else
                {
                    rgb = StyleResolver.GetColor(insert.Color, insert.Layer) & 0x00FFFFFFu;
                    nextColorByBlock = false;
                    nextColorByLayer = false;
                }
            }
            else if (adoptsLayer && ColorIsByLayer)
            {
                rgb = StyleResolver.GetColor(ACadSharp.Color.ByLayer, insert.Layer) & 0x00FFFFFFu;
                nextColorByLayer = false;
            }

            var nextTransByBlock = TransparencyIsByBlock;
            var nextTransByLayer = TransparencyFollowsLayer;
            if (TransparencyIsByBlock)
            {
                if (insert.Transparency.IsByBlock)
                {
                    if (isTopLevel)
                    {
                        alpha = 255;
                        nextTransByBlock = false;
                        nextTransByLayer = false;
                    }
                    else
                    {
                        nextTransByBlock = true;
                        nextTransByLayer = false;
                    }
                }
                else if (insert.Transparency.IsByLayer)
                {
                    alpha = (byte)StyleResolver.GetEffectiveAlpha(insert.Layer, Transparency.ByLayer);
                    nextTransByBlock = false;
                    nextTransByLayer = StyleResolver.IsLayerZero(insert.Layer?.Name);
                }
                else
                {
                    alpha = (byte)StyleResolver.GetEffectiveAlpha(insert.Layer, insert.Transparency);
                    nextTransByBlock = false;
                    nextTransByLayer = false;
                }
            }
            else if (adoptsLayer && TransparencyFollowsLayer)
            {
                alpha = (byte)StyleResolver.GetEffectiveAlpha(insert.Layer, Transparency.ByLayer);
                nextTransByLayer = false;
            }

            var nextLwByBlock = LineWidthIsByBlock;
            var nextLwByLayer = LineWidthIsByLayer;
            if (LineWidthIsByBlock)
            {
                if (insert.LineWeight == LineWeightType.ByBlock)
                {
                    if (isTopLevel)
                    {
                        lineWidth = StyleResolver.GetLineWidth(LineWeightType.ByBlock, insert.Layer);
                        nextLwByBlock = false;
                        nextLwByLayer = false;
                    }
                    else
                    {
                        nextLwByBlock = true;
                        nextLwByLayer = false;
                    }
                }
                else if (insert.LineWeight == LineWeightType.ByLayer)
                {
                    lineWidth = StyleResolver.GetLineWidth(LineWeightType.ByLayer, insert.Layer);
                    nextLwByBlock = false;
                    nextLwByLayer = StyleResolver.IsLayerZero(insert.Layer?.Name);
                }
                else
                {
                    lineWidth = StyleResolver.GetLineWidth(insert.LineWeight, insert.Layer);
                    nextLwByBlock = false;
                    nextLwByLayer = false;
                }
            }
            else if (adoptsLayer && LineWidthIsByLayer)
            {
                lineWidth = StyleResolver.GetLineWidth(LineWeightType.ByLayer, insert.Layer);
                nextLwByLayer = false;
            }

            var next = new BlockStyleInheritance(
                nextColorByBlock,
                nextColorByLayer,
                nextLwByBlock,
                nextLwByLayer,
                LineTypeIsByBlock,
                LineTypeIsByLayer,
                nextTransByLayer,
                nextTransByBlock);
            return (((uint)alpha << 24) | rgb, lineWidth, next);
        }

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

        // ByBlock transparency is an independent property resolved against the INSERT
        // (TransparencyIsByBlock); only ByLayer follows the layer.
        private static bool FollowsLayerTransparency(Transparency? transparency) =>
            !transparency.HasValue || transparency.Value.IsByLayer;
    }

    internal sealed class BlockInfiniteLine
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

    internal sealed class XClipFilter
    {
        internal required List<XY> Boundary { get; init; }
        internal List<XY>? ExcludedBoundary { get; init; }
        internal bool Enabled { get; init; }
    }

    internal sealed class PendingInfiniteLine
    {
        private const double Epsilon = 1e-8;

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
        /// this LTYPE instead of resolving on <see cref="Source"/>.
        /// </summary>
        internal ACadSharp.Tables.LineType? LineTypeOverride { get; }
    }
}
