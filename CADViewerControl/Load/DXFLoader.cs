// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Threading;
using System.Text;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Header;
using ACadSharp.IO;
using ACadSharp.Objects;
using CSMath;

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
    internal static class DXFLoader
    {
        private const int Precision = DxfLoadTessellation.Precision;
        private const double Epsilon = 1e-8;
        private const string BinaryDxfSignature = "AutoCAD Binary DXF\r\n\x1A\0";
        private const long ProgressIntervalMilliseconds = 100;
        internal const double RtcActivationThreshold = 10_000.0;
        private const double MaxValidExtentsMagnitude = 1e15;

        internal static bool ConvertNestedEntity(
            SceneGraph scene,
            Entity entity,
            Entity sourceEntity,
            LoadContext context) =>
            AddEntity(scene, entity, sourceEntity, context);

        internal static double MeasureMTextLinePitch(double textHeight, double lineSpacingFactor) =>
            MTextEntityConverter.MeasureMTextLinePitch(textHeight, lineSpacingFactor);

        /// <summary>
        /// Parses and converts a DXF file on the calling thread. Cooperative cancellation is checked
        /// between entities and inside block bake/explode loops; the synchronous ACadSharp reader itself is not interruptible.
        /// </summary>
        internal static DxfLoadOutcome Load(
            string file,
            CancellationToken cancellationToken = default,
            IReadOnlyList<string>? hatchPatternFiles = null,
            HatchGradientShiftOptions? gradientShiftOptions = null,
            Action<DxfLoadProgressEventArgs>? progress = null,
            FontOptions? fontOptions = null,
            int maxHatchPatternSegments = HatchConversion.DefaultMaxHatchPatternSegments,
            IPdfUnderlayRenderer? pdfUnderlayRenderer = null,
            bool allowDefaultPdfUnderlayRenderer = true)
        {
            maxHatchPatternSegments = HatchConversion.ValidateMaxHatchPatternSegments(maxHatchPatternSegments);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(file))
                    return Failed(new SceneGraph(), "DXF file path must not be null or empty.", DxfLoadErrorCode.InvalidInput);
                if (!string.Equals(Path.GetExtension(file), ".dxf", StringComparison.OrdinalIgnoreCase))
                    return Failed(new SceneGraph(), "Only DXF files can be loaded.", DxfLoadErrorCode.UnsupportedFormat);
                if (!File.Exists(file))
                    return Failed(new SceneGraph(), $"DXF file not found: '{file}'.", DxfLoadErrorCode.FileNotFound);

                var fullPath = Path.GetFullPath(file);
                var baseDirectory = Path.GetDirectoryName(fullPath);
                using var stream = File.OpenRead(fullPath);
                return Load(
                    stream,
                    baseDirectory,
                    file,
                    cancellationToken,
                    hatchPatternFiles,
                    gradientShiftOptions,
                    progress,
                    fontOptions,
                    maxHatchPatternSegments,
                    pdfUnderlayRenderer,
                    allowDefaultPdfUnderlayRenderer);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                System.Diagnostics.Trace.WriteLine($"DXF load failed: {exception.Message}");
                return Failed(new SceneGraph(), exception.Message, DxfLoadErrorCode.UnexpectedError);
            }
        }

        /// <summary>
        /// Parses and converts a DXF stream on the calling thread without disposing the caller's stream.
        /// Non-seekable streams or streams not positioned at byte 0 are buffered into memory before parsing.
        /// </summary>
        internal static DxfLoadOutcome Load(
            Stream stream,
            string? baseDirectory = null,
            string? displayName = null,
            CancellationToken cancellationToken = default,
            IReadOnlyList<string>? hatchPatternFiles = null,
            HatchGradientShiftOptions? gradientShiftOptions = null,
            Action<DxfLoadProgressEventArgs>? progress = null,
            FontOptions? fontOptions = null,
            int maxHatchPatternSegments = HatchConversion.DefaultMaxHatchPatternSegments,
            IPdfUnderlayRenderer? pdfUnderlayRenderer = null,
            bool allowDefaultPdfUnderlayRenderer = true)
        {
            maxHatchPatternSegments = HatchConversion.ValidateMaxHatchPatternSegments(maxHatchPatternSegments);
            var scene = new SceneGraph();
            var layoutScenes = new List<DxfLayoutSceneData>();
            var issues = new List<DxfLoadIssue>();
            var loadedEntityCount = 0;
            var skippedEntityCount = 0;
            var totalWatch = Stopwatch.StartNew();
            var stageWatch = new Stopwatch();
            FontCatalog? fonts = null;
            MemoryStream? bufferedStream = null;
            var file = string.IsNullOrWhiteSpace(displayName) ? "<stream>" : displayName;
            var resolvedBaseDirectory = string.IsNullOrWhiteSpace(baseDirectory)
                ? string.Empty
                : Path.GetFullPath(baseDirectory);

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (stream == null)
                    return Failed(scene, "DXF stream must not be null.", DxfLoadErrorCode.InvalidInput);
                if (!stream.CanRead)
                    return Failed(scene, "DXF stream is not readable.", DxfLoadErrorCode.InvalidInput);

                Stream parseStream;
                if (!stream.CanSeek || stream.Position != 0)
                {
                    bufferedStream = new MemoryStream();
                    stream.CopyTo(bufferedStream);
                    bufferedStream.Position = 0;
                    parseStream = bufferedStream;
                }
                else
                {
                    // ACadSharp's DxfReader.Read disposes the stream it receives; shield the caller's stream.
                    parseStream = new NonDisposingStream(stream);
                }

                cancellationToken.ThrowIfCancellationRequested();
                stageWatch.Restart();
                CadDocument? document;
                if (!HasTextDxfVersionMarker(parseStream))
                    return Failed(scene, "DXF header does not contain an $ACADVER version marker.", DxfLoadErrorCode.MissingVersionHeader);

                parseStream.Position = 0;
                // Keep ACadSharp's global DxfMap reflection cache intact across concurrent loads;
                // DxfReader.Dispose() clears the shared static cache when ClearCache is true.
                try
                {
                    document = DxfReader.Read(parseStream, new DxfReaderConfiguration { ClearCache = false });
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (ACadSharp.Exceptions.CadNotSupportedException notSupportedException)
                {
                    System.Diagnostics.Trace.WriteLine($"DXF version not supported: {notSupportedException.Message}");
                    return Failed(scene, notSupportedException.Message, DxfLoadErrorCode.UnsupportedVersion);
                }
                catch (Exception parseException)
                {
                    System.Diagnostics.Trace.WriteLine($"DXF parse failed: {parseException.Message}");
                    return Failed(scene, parseException.Message, DxfLoadErrorCode.ParseFailed);
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (document == null)
                    return Failed(scene, $"Failed to load DXF '{file}'.", DxfLoadErrorCode.ParseFailed);

                var dxfVersion = document.Header.Version;
                System.Diagnostics.Trace.WriteLine($"current dxf version {dxfVersion}");
                // Support the contiguous AC1009 (R11/R12) through AC1032 (2018) range.
                if (dxfVersion < ACadVersion.AC1009)
                    return Failed(scene, $"DXF version {dxfVersion} is older than the supported AC1009 (AutoCAD R11/R12) format.", DxfLoadErrorCode.UnsupportedVersion);
                if (dxfVersion > ACadVersion.AC1032)
                    return Failed(scene, $"DXF version {dxfVersion} is newer than the supported AC1032 format.", DxfLoadErrorCode.UnsupportedVersion);

                // POINT display is a drawing-wide AutoCAD setting. Keep the raw header
                // values on the scene so the renderer can resolve the marker in screen space.
                scene.PointDisplayMode = document.Header.PointDisplayMode;
                var pointDisplaySize = document.Header.PointDisplaySize;
                scene.PointDisplaySize = double.IsFinite(pointDisplaySize) ? (float)pointDisplaySize : 0f;
                scene.FillMode = document.Header.FillMode;
                scene.DisplayLineWeight = document.Header.DisplayLineWeight;
                ConfigureSceneLighting(scene, document, issues);
                // ACadSharp maps DXF $LTSCALE onto CadHeader.LineTypeScale.
                var globalLineTypeScale = document.Header.LineTypeScale;
                scene.GlobalLineTypeScale = double.IsFinite(globalLineTypeScale) && globalLineTypeScale > 0
                    ? globalLineTypeScale
                    : 1.0;

                var xclipFilters = XClipConversion.ReadXClipFilters(document, cancellationToken);
                AssociateSequentialInsertAttributes(document.ModelSpace);

                var modelSpaceEntities = BlockInstancing.GetBlockEntitiesInDrawOrder(
                    document.ModelSpace, excludeAttributeDefinitions: false);
                var parseMilliseconds = stageWatch.ElapsedMilliseconds;

                cancellationToken.ThrowIfCancellationRequested();

                ReportProgress(progress, file, DxfLoadProgressStage.ConvertingEntities, "Model", 0, modelSpaceEntities.Length);

                stageWatch.Restart();
                foreach (var dxfLayer in document.Layers)
                {
                    var layer = new ViewerLayer(dxfLayer.Name)
                    {
                        LineType = StyleResolver.MapLineType(dxfLayer.LineType),
                        Enable = dxfLayer.IsOn,
                        Frozen = dxfLayer.Flags.HasFlag(ACadSharp.Tables.LayerFlags.Frozen),
                        Color = StyleResolver.GetColor(ACadSharp.Color.ByLayer, dxfLayer)
                    };
                    scene.Layers.Add(layer);
                }
                var layerSetupMilliseconds = stageWatch.ElapsedMilliseconds;

                fonts = new FontCatalog(resolvedBaseDirectory, fontOptions, issues, document.Header.CodePage);
                var shapeFiles = new ShxShapeCatalog(resolvedBaseDirectory, document.TextStyles, fontOptions ?? FontOptions.Default);
                var hatchPatterns = new HatchPatternCatalog(resolvedBaseDirectory, hatchPatternFiles ?? [], cancellationToken);
                var context = new LoadContext(
                    resolvedBaseDirectory,
                    issues,
                    hatchPatterns,
                    fonts,
                    cancellationToken,
                    xclipFilters: xclipFilters,
                    gradientShiftOptions: gradientShiftOptions,
                    shapeFiles: shapeFiles,
                    maxHatchPatternSegments: maxHatchPatternSegments,
                    pdfUnderlayRenderer: pdfUnderlayRenderer,
                    allowDefaultPdfUnderlayRenderer: allowDefaultPdfUnderlayRenderer);
                context.FillMode = scene.FillMode;
                context.DisplayWipeoutFrames = ResolveDisplayWipeoutFrames(document);
                context.DisplayImageFrames = ResolveDisplayImageFrames(document);
                context.DisplayXClipFrames = document.Header.ExternalReferenceClippingBoundaryType != XClipFrameType.None;
                context.GlobalLineTypeScale = scene.GlobalLineTypeScale;
                context.AttributeVisibility = document.Header.AttributeVisibility;
                context.MTextLinkedColumns = MTextEntityConverter.BuildLinkedColumnIndex(modelSpaceEntities);
                var entityTypeCounts = new Dictionary<string, int>(StringComparer.Ordinal);

                var originOffset = ComputeModelOriginOffset(document, modelSpaceEntities);
                scene.OriginOffset = new Vec3d(originOffset.X, originOffset.Y, originOffset.Z);
                scene.ReserveEntityCapacity(modelSpaceEntities.Length);
                ReserveFaceBuffers(scene, modelSpaceEntities, cancellationToken);

                int unresolvedInfiniteCount;
                long entityConversionMilliseconds;
                // Sum high-resolution ticks across model entities before rounding to milliseconds.
                long registrationTicks = 0, propertyTicks = 0, geometryTicks = 0;
                using (DxfCoordinateMap.PushOriginOffset(originOffset))
                {
                stageWatch.Restart();
                var entityProgressWatch = progress == null ? null : Stopwatch.StartNew();
                for (var drawOrderIndex = 0; drawOrderIndex < modelSpaceEntities.Length; drawOrderIndex++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var entity = modelSpaceEntities[drawOrderIndex];

                    var typeName = GetEntityTypeName(entity);
                    entityTypeCounts[typeName] = entityTypeCounts.TryGetValue(typeName, out var count)
                        ? count + 1
                        : 1;

                    var entityHandle = GeometryWriter.HandleOf(entity);
                    var registrationStart = Stopwatch.GetTimestamp();
                    context.CurrentSceneEntityId = scene.RegisterSceneEntity(entityHandle, typeName, entity.Layer?.Name);
                    registrationTicks += Stopwatch.GetTimestamp() - registrationStart;
                    context.CurrentEntityHandle = entityHandle;
                    context.CurrentDrawOrderPath = new EntityDrawOrderKey(drawOrderIndex);
                    // Preserve source metadata even when conversion skips an entity or it has no drawable mesh.
                    var propertyStart = Stopwatch.GetTimestamp();
                    scene.SetSceneEntityProperties(context.CurrentSceneEntityId, EntityPropertyCapture.Capture(entity));
                    propertyTicks += Stopwatch.GetTimestamp() - propertyStart;
                    var firstVertex = scene.Vertices.Count;
                    var firstPendingLine = context.PendingInfiniteLines.Count;
                    var firstTexture = scene.ImageTextures.Count;
                    var geometryStart = Stopwatch.GetTimestamp();
                    if (AddEntity(scene, entity, entity, context))
                        loadedEntityCount++;
                    else
                        skippedEntityCount++;
                    geometryTicks += Stopwatch.GetTimestamp() - geometryStart;

                    // Infinite children count with their owning top-level entity, including block inserts.
                    var rootHasFiniteGeometry = scene.Vertices.Count > firstVertex || scene.ImageTextures.Count > firstTexture;
                    for (var i = firstPendingLine; i < context.PendingInfiniteLines.Count; i++)
                        context.PendingInfiniteLines[i].RootHasFiniteGeometry = rootHasFiniteGeometry;

                    var completedEntities = drawOrderIndex + 1;
                    if (progress != null &&
                        (completedEntities == modelSpaceEntities.Length ||
                         entityProgressWatch!.ElapsedMilliseconds >= ProgressIntervalMilliseconds))
                    {
                        ReportProgress(
                            progress,
                            file,
                            DxfLoadProgressStage.ConvertingEntities,
                            "Model",
                            completedEntities,
                            modelSpaceEntities.Length);
                        entityProgressWatch!.Restart();
                    }
                }

                // ACadSharp exposes model-space ATTDEF objects through both ModelSpace.Entities and
                // AttributeDefinitions. Entities.All is the authoritative ordered collection; importing
                // the convenience enumeration again duplicates every definition in the scene.
                entityConversionMilliseconds = stageWatch.ElapsedMilliseconds;
                context.CurrentSceneEntityId = -1;
                context.CurrentEntityHandle = null;
                context.CurrentDrawOrderPath = null;

                // Infinite entities are seeded after finite geometry establishes the initial drawing extent;
                // their final endpoints are recomputed from the camera frustum during rendering.
                ReportProgress(progress, file, DxfLoadProgressStage.FinalizingScene, "Model", 0, 0);
                stageWatch.Restart();
                scene.UpdateAABB(cancellationToken);
                unresolvedInfiniteCount = ResolvePendingInfiniteLines(scene, context);
                }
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
                CadViewer3D.Scene.MeshEdgeBuilder.BuildAll(scene, cancellationToken);
                scene.UpdateAABB(cancellationToken);
                scene.BuildSpatialIndex(cancellationToken);
                var spatialIndexMilliseconds = stageWatch.ElapsedMilliseconds;

                layoutScenes.AddRange(LoadPaperLayouts(
                    document,
                    scene,
                    issues,
                    resolvedBaseDirectory,
                    hatchPatterns,
                    cancellationToken,
                    xclipFilters,
                    gradientShiftOptions,
                    fonts,
                    shapeFiles,
                    file,
                    progress,
                    maxHatchPatternSegments,
                    pdfUnderlayRenderer,
                    allowDefaultPdfUnderlayRenderer));
                cancellationToken.ThrowIfCancellationRequested();

                totalWatch.Stop();
                var meshCount = 0;
                foreach (var layer in scene.Layers)
                    meshCount += layer.Drawables.Count;

                var profile = new DxfLoadProfile
                {
                    ParseMilliseconds = parseMilliseconds,
                    LayerSetupMilliseconds = layerSetupMilliseconds,
                    EntityConversionMilliseconds = entityConversionMilliseconds,
                    EntityRegistrationMilliseconds = (long)Stopwatch.GetElapsedTime(0, registrationTicks).TotalMilliseconds,
                    PropertyCaptureMilliseconds = (long)Stopwatch.GetElapsedTime(0, propertyTicks).TotalMilliseconds,
                    GeometryConversionMilliseconds = (long)Stopwatch.GetElapsedTime(0, geometryTicks).TotalMilliseconds,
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
                var activeViewport = TryReadActiveViewport(document, originOffset);
                return new DxfLoadOutcome(
                    scene,
                    new DxfLoadResult(status, loadedEntityCount, skippedEntityCount, issues),
                    profile,
                    layoutScenes.AsReadOnly(),
                    activeViewport);
            }
            catch (OperationCanceledException)
            {
                scene.Dispose();
                DisposeLayouts(layoutScenes);
                throw;
            }
            catch (Exception exception)
            {
                System.Diagnostics.Trace.WriteLine($"DXF load failed: {exception.Message}");
                DisposeLayouts(layoutScenes);
                return Failed(scene, exception.Message, DxfLoadErrorCode.UnexpectedError, loadedEntityCount, skippedEntityCount, issues);
            }
            finally
            {
                bufferedStream?.Dispose();
                fonts?.Dispose();
            }
        }

        private static void ReserveFaceBuffers(SceneGraph scene, Entity[] entities, CancellationToken cancellationToken)
        {
            // Avoid repeatedly doubling and copying the vertex buffer on dense 3DFACE imports.
            // Budget only directly visible faces. A quad emits 6 fill + 8 boundary vertices;
            // a repeated last corner reduces that to 3 + 6. This is capacity, never draw count.
            long vertices = 0;
            var faces = 0;
            foreach (var entity in entities)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entity is not Face3D face || face.IsInvisible)
                    continue;
                faces++;
                vertices += DxfCoordinateMap.SamePoint(face.ThirdCorner, face.FourthCorner) ||
                    DxfCoordinateMap.SamePoint(face.FirstCorner, face.FourthCorner) ? 9 : 14;
            }

            if (faces == 0 || vertices > Array.MaxLength)
                return;
            scene.Vertices.EnsureCapacity((int)vertices);
            scene.InstanceAttributes.EnsureCapacity(faces * 2);
        }

        private static IReadOnlyList<DxfLayoutSceneData> LoadPaperLayouts(
            CadDocument document,
            SceneGraph modelScene,
            List<DxfLoadIssue> issues,
            string baseDirectory,
            HatchPatternCatalog hatchPatterns,
            CancellationToken cancellationToken,
            Dictionary<string, XClipFilter> xclipFilters,
            HatchGradientShiftOptions? gradientShiftOptions,
            FontCatalog fonts,
            ShxShapeCatalog shapeFiles,
            string file,
            Action<DxfLoadProgressEventArgs>? progress,
            int maxHatchPatternSegments = HatchConversion.DefaultMaxHatchPatternSegments,
            IPdfUnderlayRenderer? pdfUnderlayRenderer = null,
            bool allowDefaultPdfUnderlayRenderer = true)
        {
            var result = new List<DxfLayoutSceneData>();
            SceneGraph? pendingPaperScene = null;
            SceneGraph? pendingPaperSheetScene = null;
            SceneGraph? pendingBorderScene = null;
            try
            {
            var layoutEntries = (document.Layouts ?? Enumerable.Empty<Layout>())
                .Where(layout => layout.IsPaperSpace && layout.AssociatedBlock != null)
                .OrderBy(layout => layout.TabOrder)
                .Select(layout => new PaperLayoutEntry(
                    layout.Name,
                    layout.TabOrder,
                    layout.AssociatedBlock!,
                    layout.Viewports ?? Enumerable.Empty<Viewport>(),
                    layout.PaperViewport,
                    layout))
                .ToList();

            // Pre-R2000 (AC1009-AC1014) DXF files lack ACAD_LAYOUT/LAYOUT objects; fall back to
            // a single paper-space layout when *Paper_Space holds entities (e.g. group 67=1).
            if (layoutEntries.Count == 0 &&
                document.BlockRecords.TryGetValue(ACadSharp.Tables.BlockRecord.PaperSpaceName, out var fallbackPaperBlock) &&
                fallbackPaperBlock.Entities.Count > 0)
            {
                var fallbackViewports = fallbackPaperBlock.Entities.OfType<Viewport>().ToArray();
                layoutEntries.Add(new PaperLayoutEntry(
                    "Layout1",
                    1,
                    fallbackPaperBlock,
                    fallbackViewports,
                    fallbackViewports.FirstOrDefault(v => v.RepresentsPaper),
                    SourceLayout: null));
            }

            foreach (var entry in layoutEntries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var layoutName = entry.Name;
                var associatedBlock = entry.AssociatedBlock;
                var layoutViewports = entry.Viewports;
                var sourceLayout = entry.SourceLayout;

                // With TILEMODE off the unsuffixed *Paper_Space identifies the saved tab, regardless of tab order.
                var isInitiallyActive = !document.Header.ShowModelSpace &&
                    string.Equals(associatedBlock.Name, ACadSharp.Tables.BlockRecord.PaperSpaceName, StringComparison.OrdinalIgnoreCase);

                var viewportData = new List<DxfViewportData>();
                foreach (var viewport in layoutViewports)
                {
                    if (viewport.RepresentsPaper || viewport.ActiveStatus <= 0 ||
                        viewport.Status.HasFlag(ViewportStatusFlags.ViewportOff))
                        continue;
                    if (!IsDrawableViewport(viewport))
                    {
                        var isLegacyMview = document.Header.Version <= ACadVersion.AC1014 ||
                                            viewport.ExtendedData.TryGet("ACAD", out _);
                        var vpMessage = isLegacyMview
                            ? $"Layout '{layoutName}' contains a legacy R12-R14 viewport whose MVIEW XDATA camera parameters are not parsed; viewport content was skipped."
                            : $"Layout '{layoutName}' contains a viewport with invalid paper bounds or view parameters; it was skipped.";
                        issues.Add(new DxfLoadIssue(
                            "VIEWPORT",
                            GeometryWriter.HandleOf(viewport),
                            DxfLoadIssueKind.StyleDegraded,
                            vpMessage));
                        continue;
                    }

                    var isClipped = viewport.Boundary != null ||
                                    viewport.Status.HasFlag(ViewportStatusFlags.NonRectangularClipping);
                    var isPerspective = viewport.Status.HasFlag(ViewportStatusFlags.PerspectiveMode);
                    viewportData.Add(new DxfViewportData(
                        (float)viewport.Center.X,
                        (float)viewport.Center.Y,
                        (float)viewport.Width,
                        (float)viewport.Height,
                        (float)viewport.ViewCenter.X,
                        (float)viewport.ViewCenter.Y,
                        (float)viewport.ViewHeight,
                        (float)(viewport.ViewTarget.X - modelScene.OriginOffset.X),
                        (float)(viewport.ViewTarget.Y - modelScene.OriginOffset.Y),
                        (float)(viewport.ViewTarget.Z - modelScene.OriginOffset.Z),
                        (float)viewport.ViewDirection.X,
                        (float)viewport.ViewDirection.Y,
                        (float)viewport.ViewDirection.Z,
                        (float)viewport.TwistAngle,
                        (float)viewport.LensLength,
                        isPerspective,
                        isClipped,
                        viewport.RenderMode,
                        new HashSet<string>(viewport.FrozenLayers.Select(layer => layer.Name), StringComparer.OrdinalIgnoreCase),
                        ReadGridSettings(viewport),
                        DxfVisualStyleResolver.Resolve(viewport.VisualStyle)));

                    if (isClipped)
                    {
                        issues.Add(new DxfLoadIssue(
                            "VIEWPORT",
                            GeometryWriter.HandleOf(viewport),
                            DxfLoadIssueKind.StyleDegraded,
                            $"Layout '{layoutName}' viewport clipping boundary is non-rectangular; its rectangular extents are displayed."));
                    }
                    if (viewport.Status.HasFlag(ViewportStatusFlags.FrontClipping) ||
                        viewport.Status.HasFlag(ViewportStatusFlags.BackClipping))
                    {
                        issues.Add(new DxfLoadIssue(
                            "VIEWPORT",
                            GeometryWriter.HandleOf(viewport),
                            DxfLoadIssueKind.StyleDegraded,
                            $"Layout '{layoutName}' viewport front/back clipping planes are not applied."));
                    }
                }

                var paperScene = CreateLayoutScene(document, modelScene);
                pendingPaperScene = paperScene;
                var borderScene = new SceneGraph
                {
                    DisplayLineWeight = paperScene.DisplayLineWeight
                };
                foreach (var dxfLayer in document.Layers)
                {
                    borderScene.Layers.Add(new ViewerLayer(dxfLayer.Name)
                    {
                        LineType = StyleResolver.MapLineType(dxfLayer.LineType),
                        Enable = dxfLayer.IsOn,
                        Frozen = dxfLayer.Flags.HasFlag(ACadSharp.Tables.LayerFlags.Frozen),
                        Color = StyleResolver.GetColor(ACadSharp.Color.ByLayer, dxfLayer)
                    });
                }
                pendingBorderScene = borderScene;
                var layoutIssues = new List<DxfLoadIssue>();
                var context = new LoadContext(
                    baseDirectory,
                    layoutIssues,
                    hatchPatterns,
                    fonts,
                    cancellationToken,
                    xclipFilters: xclipFilters,
                    gradientShiftOptions: gradientShiftOptions,
                    shapeFiles: shapeFiles,
                    maxHatchPatternSegments: maxHatchPatternSegments,
                    pdfUnderlayRenderer: pdfUnderlayRenderer,
                    allowDefaultPdfUnderlayRenderer: allowDefaultPdfUnderlayRenderer)
                {
                    FillMode = paperScene.FillMode,
                    DisplayWipeoutFrames = ResolveDisplayWipeoutFrames(document),
                    DisplayImageFrames = ResolveDisplayImageFrames(document),
                    DisplayXClipFrames = document.Header.ExternalReferenceClippingBoundaryType != XClipFrameType.None,
                    GlobalLineTypeScale = paperScene.GlobalLineTypeScale,
                    AttributeVisibility = document.Header.AttributeVisibility
                };

                AssociateSequentialInsertAttributes(associatedBlock);
                var entities = BlockInstancing.GetBlockEntitiesInDrawOrder(
                        associatedBlock,
                        excludeAttributeDefinitions: false)
                    .Where(entity => entity is not AttributeEntity and not Seqend and not Viewport)
                    .ToArray();
                context.MTextLinkedColumns = MTextEntityConverter.BuildLinkedColumnIndex(entities);
                ReportProgress(progress, file, DxfLoadProgressStage.ConvertingEntities, layoutName, 0, entities.Length);
                var entityProgressWatch = progress == null ? null : Stopwatch.StartNew();
                for (var drawOrderIndex = 0; drawOrderIndex < entities.Length; drawOrderIndex++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var entity = entities[drawOrderIndex];
                    var handle = GeometryWriter.HandleOf(entity);
                    context.CurrentSceneEntityId = paperScene.RegisterSceneEntity(handle, GetEntityTypeName(entity), entity.Layer?.Name);
                    context.CurrentEntityHandle = handle;
                    context.CurrentDrawOrderPath = new EntityDrawOrderKey(drawOrderIndex);
                    paperScene.SetSceneEntityProperties(context.CurrentSceneEntityId, EntityPropertyCapture.Capture(entity));
                    var firstVertex = paperScene.Vertices.Count;
                    var firstTexture = paperScene.ImageTextures.Count;
                    var firstPendingLine = context.PendingInfiniteLines.Count;
                    AddEntity(paperScene, entity, entity, context);
                    var rootHasFiniteGeometry = paperScene.Vertices.Count > firstVertex || paperScene.ImageTextures.Count > firstTexture;
                    for (var pendingIndex = firstPendingLine; pendingIndex < context.PendingInfiniteLines.Count; pendingIndex++)
                        context.PendingInfiniteLines[pendingIndex].RootHasFiniteGeometry = rootHasFiniteGeometry;

                    var completedEntities = drawOrderIndex + 1;
                    if (progress != null &&
                        (completedEntities == entities.Length ||
                         entityProgressWatch!.ElapsedMilliseconds >= ProgressIntervalMilliseconds))
                    {
                        ReportProgress(
                            progress,
                            file,
                            DxfLoadProgressStage.ConvertingEntities,
                            layoutName,
                            completedEntities,
                            entities.Length);
                        entityProgressWatch!.Restart();
                    }
                }

                context.CurrentSceneEntityId = -1;
                context.CurrentEntityHandle = null;
                context.CurrentDrawOrderPath = null;
                ReportProgress(progress, file, DxfLoadProgressStage.FinalizingScene, layoutName, 0, 0);
                paperScene.UpdateAABB(cancellationToken);
                ResolvePendingInfiniteLines(paperScene, context);
                MeshCoalescer.Coalesce(paperScene, cancellationToken: cancellationToken);
                MeshEdgeBuilder.BuildAll(paperScene, cancellationToken);
                paperScene.UpdateAABB(cancellationToken);
                paperScene.BuildSpatialIndex(cancellationToken);

                var viewportBorderCount = 0;
                foreach (var viewport in layoutViewports)
                {
                    if (viewport.RepresentsPaper || viewport.ActiveStatus <= 0 ||
                        viewport.Status.HasFlag(ViewportStatusFlags.ViewportOff) || !HasValidViewportPaperBounds(viewport))
                        continue;
                    viewportBorderCount++;
                    var borderLayer = GeometryWriter.GetLayer(borderScene, viewport.Layer?.Name);
                    var halfWidth = (float)Math.Max(0, viewport.Width * 0.5);
                    var halfHeight = (float)Math.Max(0, viewport.Height * 0.5);
                    var center = new Vec3((float)viewport.Center.X, (float)viewport.Center.Y, (float)viewport.Center.Z);
                    GeometryWriter.AddLineStrip(
                        borderScene,
                        borderLayer,
                        new[]
                        {
                            center + new Vec3(-halfWidth, -halfHeight, 0),
                            center + new Vec3(halfWidth, -halfHeight, 0),
                            center + new Vec3(halfWidth, halfHeight, 0),
                            center + new Vec3(-halfWidth, halfHeight, 0)
                        },
                        viewport,
                        close: true,
                        color: 0xff808080);
                }

                MeshCoalescer.Coalesce(borderScene, cancellationToken: cancellationToken);
                MeshEdgeBuilder.BuildAll(borderScene, cancellationToken);
                borderScene.UpdateAABB(cancellationToken);
                borderScene.BuildSpatialIndex(cancellationToken);

                var paperSheet = sourceLayout != null ? CreatePaperSheet(sourceLayout) : default;
                var paperSheetScene = CreatePaperSheetScene(paperSheet);
                pendingPaperSheetScene = paperSheetScene;
                var paperBounds = CreatePaperBounds(sourceLayout, paperScene, viewportData, borderScene.AABB, paperSheet);
                if (!isInitiallyActive && entities.Length == 0 && viewportData.Count == 0 && viewportBorderCount == 0)
                {
                    paperScene.Dispose();
                    paperSheetScene?.Dispose();
                    borderScene.Dispose();
                    pendingPaperScene = null;
                    pendingPaperSheetScene = null;
                    pendingBorderScene = null;
                    continue;
                }

                issues.AddRange(layoutIssues);
                result.Add(new DxfLayoutSceneData(
                    layoutName,
                    entry.TabOrder,
                    paperScene,
                    paperSheetScene,
                    borderScene,
                    paperBounds,
                    paperSheet,
                    ReadGridSettings(entry.PaperViewport),
                    viewportData.AsReadOnly())
                {
                    IsInitiallyActive = isInitiallyActive
                });
                pendingPaperScene = null;
                pendingPaperSheetScene = null;
                pendingBorderScene = null;
            }
            }
            catch
            {
                pendingPaperScene?.Dispose();
                pendingPaperSheetScene?.Dispose();
                pendingBorderScene?.Dispose();
                DisposeLayouts(result);
                throw;
            }

            return result.AsReadOnly();
        }

        private static SceneGraph CreateLayoutScene(CadDocument document, SceneGraph modelScene)
        {
            var scene = new SceneGraph
            {
                PointDisplayMode = document.Header.PointDisplayMode,
                PointDisplaySize = modelScene.PointDisplaySize,
                FillMode = document.Header.FillMode,
                DisplayLineWeight = modelScene.DisplayLineWeight,
                GlobalLineTypeScale = modelScene.GlobalLineTypeScale
            };
            scene.Lighting.DefaultLightingEnabled = modelScene.Lighting.DefaultLightingEnabled;
            scene.Lighting.UseTwoDefaultLights = modelScene.Lighting.UseTwoDefaultLights;
            scene.Lighting.AmbientColor = modelScene.Lighting.AmbientColor;
            scene.Lighting.LightingUnits = modelScene.Lighting.LightingUnits;
            scene.Lighting.Lights.AddRange(modelScene.Lighting.Lights);
            foreach (var dxfLayer in document.Layers)
            {
                scene.Layers.Add(new ViewerLayer(dxfLayer.Name)
                {
                    LineType = StyleResolver.MapLineType(dxfLayer.LineType),
                    Enable = dxfLayer.IsOn,
                    Frozen = dxfLayer.Flags.HasFlag(ACadSharp.Tables.LayerFlags.Frozen),
                    Color = StyleResolver.GetColor(ACadSharp.Color.ByLayer, dxfLayer)
                });
            }
            return scene;
        }

        private static DxfGridSettings ReadGridSettings(Viewport? viewport)
        {
            if (viewport == null)
                return default;

            var status = viewport.Status;
            var spacing = viewport.GridSpacing;
            return new DxfGridSettings(
                status.HasFlag(ViewportStatusFlags.GridMode),
                double.IsFinite(spacing.X) ? (float)spacing.X : 0f,
                double.IsFinite(spacing.Y) ? (float)spacing.Y : 0f,
                viewport.MajorGridLineFrequency > 0 ? viewport.MajorGridLineFrequency : 5,
                status.HasFlag(ViewportStatusFlags.AdaptiveGridDisplay),
                status.HasFlag(ViewportStatusFlags.DisplayGridBeyondDrawingLimits),
                status.HasFlag(ViewportStatusFlags.SubdivisionGridBelowSpacing));
        }

        private static AABB CreatePaperSheet(Layout layout)
        {
            // DXF LAYOUT groups 44/45 give the paper dimensions in paper-space units;
            // 90/270 degree plot rotation swaps the displayed width and height.
            var width = layout.PaperWidth;
            var height = layout.PaperHeight;
            if (!double.IsFinite(width) || !double.IsFinite(height) ||
                width <= Epsilon || height <= Epsilon ||
                width > float.MaxValue || height > float.MaxValue)
                return default;

            if (layout.PaperRotation is PlotRotation.Degrees90 or PlotRotation.Degrees270)
                (width, height) = (height, width);

            var bounds = new AABB();
            bounds.Merge(Vec3.Zero);
            bounds.Merge(new Vec3((float)width, (float)height, 0f));
            return bounds;
        }

        private static SceneGraph? CreatePaperSheetScene(AABB paperSheet)
        {
            if (!paperSheet.IsValid)
                return null;

            var scene = new SceneGraph();
            var layer = GeometryWriter.GetLayer(scene, "PaperSheet");
            var min = paperSheet.Min;
            var max = paperSheet.Max;
            var bottomLeft = new Vec3(min.X, min.Y, 0f);
            var bottomRight = new Vec3(max.X, min.Y, 0f);
            var topRight = new Vec3(max.X, max.Y, 0f);
            var topLeft = new Vec3(min.X, max.Y, 0f);
            var style = new Line(new XYZ(min.X, min.Y, 0), new XYZ(max.X, min.Y, 0));
            GeometryWriter.AddTriangles(
                scene,
                layer,
                [bottomLeft, bottomRight, topRight, bottomLeft, topRight, topLeft],
                style,
                color: 0xffffffffu,
                generateMeshEdges: false);
            var borderLayer = GeometryWriter.GetLayer(scene, "PaperSheetBorder");
            GeometryWriter.AddLineStrip(
                scene,
                borderLayer,
                [bottomLeft, bottomRight, topRight, topLeft],
                style,
                close: true,
                color: 0xff252525u,
                lineWidth: 1f);
            return scene;
        }

        private sealed record PaperLayoutEntry(
            string Name,
            int TabOrder,
            ACadSharp.Tables.BlockRecord AssociatedBlock,
            IEnumerable<Viewport> Viewports,
            Viewport? PaperViewport,
            Layout? SourceLayout);

        private static bool HasValidViewportPaperBounds(Viewport viewport) =>
            IsFiniteFloatValue(viewport.Center.X) &&
            IsFiniteFloatValue(viewport.Center.Y) &&
            IsFiniteFloatValue(viewport.Width) &&
            IsFiniteFloatValue(viewport.Height) &&
            viewport.Width > 0 &&
            viewport.Height > 0;

        private static AABB CreatePaperBounds(
            Layout? layout,
            SceneGraph paperScene,
            IReadOnlyList<DxfViewportData> viewports,
            AABB borderBounds,
            AABB paperSheet)
        {
            var bounds = new AABB();
            bounds.Reset();
            bounds.Merge(paperScene.AABB);
            if (borderBounds.IsValid)
                bounds.Merge(borderBounds);
            if (paperSheet.IsValid)
                bounds.Merge(paperSheet);
            foreach (var viewport in viewports)
            {
                var halfWidth = viewport.Width * 0.5f;
                var halfHeight = viewport.Height * 0.5f;
                bounds.Merge(new Vec3(viewport.CenterX - halfWidth, viewport.CenterY - halfHeight, 0));
                bounds.Merge(new Vec3(viewport.CenterX + halfWidth, viewport.CenterY + halfHeight, 0));
            }

            if (layout != null)
            {
                var minX = Math.Min(layout.MinExtents.X, layout.MaxExtents.X);
                var minY = Math.Min(layout.MinExtents.Y, layout.MaxExtents.Y);
                var maxX = Math.Max(layout.MinExtents.X, layout.MaxExtents.X);
                var maxY = Math.Max(layout.MinExtents.Y, layout.MaxExtents.Y);
                if (double.IsFinite(minX) && double.IsFinite(minY) && double.IsFinite(maxX) && double.IsFinite(maxY) &&
                    maxX - minX > Epsilon && maxY - minY > Epsilon)
                {
                    bounds.Merge(new Vec3((float)minX, (float)minY, 0));
                    bounds.Merge(new Vec3((float)maxX, (float)maxY, 0));
                }
            }

            return bounds;
        }

        private static void DisposeLayouts(IEnumerable<DxfLayoutSceneData> layouts)
        {
            foreach (var layout in layouts)
            {
                layout.PaperScene.Dispose();
                layout.PaperSheetScene?.Dispose();
                layout.ViewportBorderScene.Dispose();
            }
        }

        internal static XYZ ComputeModelOriginOffset(CadDocument document, IReadOnlyList<Entity> modelSpaceEntities)
        {
            var extMin = document.Header.ModelSpaceExtMin;
            var extMax = document.Header.ModelSpaceExtMax;
            XYZ anchor;
            if (IsUsableExtentPoint(extMin) && IsUsableExtentPoint(extMax) &&
                extMin.X <= extMax.X && extMin.Y <= extMax.Y && extMin.Z <= extMax.Z &&
                (extMin.X < extMax.X || extMin.Y < extMax.Y || extMin.Z < extMax.Z))
            {
                anchor = new XYZ(
                    (extMin.X + extMax.X) * 0.5,
                    (extMin.Y + extMax.Y) * 0.5,
                    (extMin.Z + extMax.Z) * 0.5);
            }
            else if (!TryFindFirstWorldAnchor(modelSpaceEntities, out anchor))
            {
                return XYZ.Zero;
            }

            if (Math.Max(Math.Abs(anchor.X), Math.Max(Math.Abs(anchor.Y), Math.Abs(anchor.Z))) < RtcActivationThreshold)
                return XYZ.Zero;

            return new XYZ(Math.Round(anchor.X), Math.Round(anchor.Y), Math.Round(anchor.Z));
        }

        private static bool IsUsableExtentPoint(XYZ point) =>
            double.IsFinite(point.X) && double.IsFinite(point.Y) && double.IsFinite(point.Z) &&
            Math.Abs(point.X) < MaxValidExtentsMagnitude &&
            Math.Abs(point.Y) < MaxValidExtentsMagnitude &&
            Math.Abs(point.Z) < MaxValidExtentsMagnitude;

        private static bool TryFindFirstWorldAnchor(IReadOnlyList<Entity> entities, out XYZ anchor)
        {
            foreach (var entity in entities)
            {
                if (entity == null || entity.IsInvisible)
                    continue;

                XYZ? candidate = entity switch
                {
                    Line line => line.StartPoint,
                    Arc arc => arc.Center,
                    Circle circle => circle.Center,
                    Ellipse ellipse => ellipse.Center,
                    ACadSharp.Entities.Point pt => pt.Location,
                    TextEntity text => text.InsertPoint,
                    MText mtext => mtext.InsertPoint,
                    Insert insert => insert.InsertPoint,
                    LwPolyline lw when lw.Vertices.Count > 0 =>
                        DxfGeometryTransform.OcsToWorld(lw.Vertices[0].Location, lw.Normal, lw.Elevation),
                    Polyline2D p2d when p2d.Vertices.Count > 0 => p2d.Vertices[0].Location,
                    Polyline3D p3d when p3d.Vertices.Count > 0 => p3d.Vertices[0].Location,
                    Solid solid => DxfGeometryTransform.OcsToWorld(
                        new XY(solid.FirstCorner.X, solid.FirstCorner.Y), solid.Normal, solid.FirstCorner.Z),
                    Face3D face => face.FirstCorner,
                    Spline spline when spline.ControlPoints.Count > 0 => spline.ControlPoints[0],
                    Spline spline when spline.FitPoints.Count > 0 => spline.FitPoints[0],
                    Hatch hatch when TryGetFirstHatchPoint(hatch, out var hp) => hp,
                    Mesh mesh when mesh.Vertices.Count > 0 => mesh.Vertices[0],
                    PolyfaceMesh pfm when pfm.Vertices.Count > 0 => pfm.Vertices[0].Location,
                    PolygonMesh pgm when pgm.Vertices.Count > 0 => pgm.Vertices[0].Location,
                    RasterImage img => img.InsertPoint,
                    PdfUnderlay pdf => pdf.InsertPoint,
                    Ray ray => ray.StartPoint,
                    XLine xline => xline.FirstPoint,
                    Leader leader when leader.Vertices.Count > 0 => leader.Vertices[0],
                    MLine mline => mline.StartPoint,
                    Tolerance tolerance => tolerance.InsertionPoint,
                    Shape shape => shape.InsertionPoint,
                    Dimension dim => dim.DefinitionPoint,
                    _ => null
                };

                if (candidate is XYZ p && IsUsableExtentPoint(p))
                {
                    anchor = p;
                    return true;
                }
            }

            anchor = XYZ.Zero;
            return false;
        }

        private static bool TryGetFirstHatchPoint(Hatch hatch, out XYZ point)
        {
            foreach (var path in hatch.Paths)
            {
                foreach (var edge in path.Edges)
                {
                    switch (edge)
                    {
                        case Hatch.BoundaryPath.Polyline poly when poly.Vertices.Count > 0:
                            point = DxfGeometryTransform.OcsToWorld(new XY(poly.Vertices[0].X, poly.Vertices[0].Y), hatch.Normal, hatch.Elevation);
                            return true;
                        case Hatch.BoundaryPath.Line line:
                            point = DxfGeometryTransform.OcsToWorld(line.Start, hatch.Normal, hatch.Elevation);
                            return true;
                        case Hatch.BoundaryPath.Arc arc:
                            point = DxfGeometryTransform.OcsToWorld(arc.Center, hatch.Normal, hatch.Elevation);
                            return true;
                        case Hatch.BoundaryPath.Ellipse ellipse:
                            point = DxfGeometryTransform.OcsToWorld(ellipse.Center, hatch.Normal, hatch.Elevation);
                            return true;
                        case Hatch.BoundaryPath.Spline spline when spline.ControlPoints.Count > 0:
                            point = DxfGeometryTransform.OcsToWorld(new XY(spline.ControlPoints[0].X, spline.ControlPoints[0].Y), hatch.Normal, hatch.Elevation);
                            return true;
                    }
                }
            }

            point = XYZ.Zero;
            return false;
        }

        private static DxfActiveViewportData? TryReadActiveViewport(CadDocument document, XYZ originOffset)
        {
            var vport = document.VPorts.FirstOrDefault(candidate =>
                candidate.Name.Equals(ACadSharp.Tables.VPort.DefaultName, StringComparison.OrdinalIgnoreCase));
            if (vport == null || !IsUsableActiveViewport(vport))
                return null;

            var aspectRatio = IsFiniteFloatValue(vport.AspectRatio) && vport.AspectRatio > 0
                ? (float)vport.AspectRatio
                : 0f;
            var lensLength = IsFiniteFloatValue(vport.LensLength) && vport.LensLength > 0
                ? (float)vport.LensLength
                : 50f;
            var isPerspective = vport.ViewMode.HasFlag(ACadSharp.Tables.ViewModeType.PerspectiveView);
            return new DxfActiveViewportData(
                (float)vport.Center.X,
                (float)vport.Center.Y,
                (float)vport.ViewHeight,
                aspectRatio,
                (float)(vport.Target.X - originOffset.X),
                (float)(vport.Target.Y - originOffset.Y),
                (float)(vport.Target.Z - originOffset.Z),
                (float)vport.Direction.X,
                (float)vport.Direction.Y,
                (float)vport.Direction.Z,
                (float)vport.TwistAngle,
                lensLength,
                isPerspective,
                vport.RenderMode,
                DxfVisualStyleResolver.Resolve(document));
        }

        private static bool IsUsableActiveViewport(ACadSharp.Tables.VPort vport)
        {
            if (!IsFiniteFloatValue(vport.Center.X) || !IsFiniteFloatValue(vport.Center.Y) ||
                !IsFiniteFloatValue(vport.ViewHeight) || vport.ViewHeight <= 0 ||
                !IsFiniteFloatValue(vport.Target.X) || !IsFiniteFloatValue(vport.Target.Y) || !IsFiniteFloatValue(vport.Target.Z) ||
                !IsFiniteFloatValue(vport.Direction.X) || !IsFiniteFloatValue(vport.Direction.Y) || !IsFiniteFloatValue(vport.Direction.Z) ||
                !IsFiniteFloatValue(vport.TwistAngle))
            {
                return false;
            }

            var directionLengthSquared =
                vport.Direction.X * vport.Direction.X +
                vport.Direction.Y * vport.Direction.Y +
                vport.Direction.Z * vport.Direction.Z;
            return double.IsFinite(directionLengthSquared) && directionLengthSquared > 1e-12;
        }

        private static void AssociateSequentialInsertAttributes(ACadSharp.Tables.BlockRecord block)
        {
            // ACadSharp stores ATTRIB and SEQEND as owned entities in the block collection;
            // some files retain them as consecutive top-level records, so associate the sequence by order.
            var records = block.Entities.ToArray();
            Insert? attributeOwner = null;
            foreach (var entity in records)
            {
                if (entity is Insert insert)
                {
                    attributeOwner = insert;
                }
                else if (entity is AttributeEntity attribute && attributeOwner != null)
                {
                    block.Entities.Remove(attribute);
                    attributeOwner.Attributes.Add(attribute);
                }
                else
                {
                    attributeOwner = null;
                }
            }
        }

        private static bool IsDrawableViewport(Viewport viewport)
        {
            if (!IsFiniteFloatValue(viewport.Center.X) || !IsFiniteFloatValue(viewport.Center.Y) ||
                !IsFiniteFloatValue(viewport.Width) || !IsFiniteFloatValue(viewport.Height) ||
                !IsFiniteFloatValue(viewport.ViewCenter.X) || !IsFiniteFloatValue(viewport.ViewCenter.Y) ||
                !IsFiniteFloatValue(viewport.ViewHeight) ||
                !IsFiniteFloatValue(viewport.ViewTarget.X) || !IsFiniteFloatValue(viewport.ViewTarget.Y) ||
                !IsFiniteFloatValue(viewport.ViewTarget.Z) ||
                !IsFiniteFloatValue(viewport.ViewDirection.X) || !IsFiniteFloatValue(viewport.ViewDirection.Y) ||
                !IsFiniteFloatValue(viewport.ViewDirection.Z) || !IsFiniteFloatValue(viewport.TwistAngle) ||
                viewport.Width <= 0 || viewport.Height <= 0 || viewport.ViewHeight <= 0)
            {
                return false;
            }

            var directionLengthSquared =
                viewport.ViewDirection.X * viewport.ViewDirection.X +
                viewport.ViewDirection.Y * viewport.ViewDirection.Y +
                viewport.ViewDirection.Z * viewport.ViewDirection.Z;
            return double.IsFinite(directionLengthSquared) && directionLengthSquared > 1e-12;
        }

        private static bool IsFiniteFloatValue(double value) =>
            double.IsFinite(value) && Math.Abs(value) <= float.MaxValue;

        private static bool HasTextDxfVersionMarker(Stream stream)
        {
            if (stream.CanSeek && stream.Length - stream.Position >= BinaryDxfSignature.Length &&
                DxfReader.IsBinary(stream, resetPos: true))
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
            DxfLoadErrorCode errorCode = DxfLoadErrorCode.UnexpectedError,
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
                    message,
                    errorCode));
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

            // DXF group 60 = 1 marks an entity as intentionally invisible; AutoCAD does not display it,
            // so omitting it is expected behavior rather than a style degradation.
            if (entity.IsInvisible)
                return false;

            var vertexCount = scene.Vertices.Count;
            var indexCount = scene.Indices.Count;
            var instanceCount = scene.InstanceAttributes.Count;
            var (layers, meshCounts) = context.CaptureLayers(scene.Layers);
            var pendingCount = context.PendingInfiniteLines.Count;
            var textureCount = scene.ImageTextures.Count;
            var issueCount = context.Issues.Count;

            try
            {
                var status = AddEntityCore(scene, entity, sourceEntity, context);
                var loaded = status == EntityConversionStatus.Converted;
                if (loaded)
                {
                    GeometryWriter.AssignSceneEntity(scene, context, layers, meshCounts, entity);
                    AddLinetypeDiagnostic(sourceEntity, context, issueCount);
                }
                else
                {
                    RollbackEntity(scene, vertexCount, indexCount, instanceCount, textureCount, layers, meshCounts, context);
                    if (context.PendingInfiniteLines.Count > pendingCount)
                        context.PendingInfiniteLines.RemoveRange(pendingCount, context.PendingInfiniteLines.Count - pendingCount);
                    if (status == EntityConversionStatus.NotHandled && context.Issues.Count == issueCount)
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
            finally
            {
                context.ReleaseLayers(layers, meshCounts);
            }
        }

        private static void RollbackEntity(
            SceneGraph scene,
            int vertexCount,
            int indexCount,
            int instanceCount,
            int textureCount,
            ViewerLayer[] layers,
            int[] meshCounts,
            LoadContext context) =>
            GeometryWriter.RollbackEntity(scene, vertexCount, indexCount, instanceCount, textureCount, layers, meshCounts, context);

        private static void AddIssue(
            LoadContext context,
            Entity sourceEntity,
            Entity entity,
            DxfLoadIssueKind kind,
            string message) =>
            GeometryWriter.AddIssue(context, sourceEntity, entity, kind, message);

        private static void AddLinetypeDiagnostic(Entity entity, LoadContext context, int issueCount)
        {
            if (context.Issues.Count != issueCount)
                return;
            var lineType = ResolveLinetype(entity);
            var hasShapeOrTextSegments = lineType?.Segments.Any(segment => segment.IsShape || segment.IsText) == true;
            if (hasShapeOrTextSegments)
            {
                var supportsComplexLinetype = entity is Line or Arc or Circle or Ellipse or Spline or LwPolyline or Polyline2D or Polyline3D or Insert;
                var hasText = lineType!.Segments.Any(segment => segment.IsText);
                var shapeSegments = lineType.Segments.Where(segment => segment.IsShape).ToArray();
                var hasShapes = shapeSegments.Length > 0;
                var shapesRendered = supportsComplexLinetype && hasShapes &&
                                     shapeSegments.All(segment => ComplexLinetypeGeometry.TryGetShapeStrokes(
                                         segment, context, lineType.Name, out _, out _));
                if (supportsComplexLinetype && (!hasShapes || shapesRendered))
                    return;

                var message = hasShapes && !shapesRendered
                    ? $"Complex linetype '{lineType.Name}' contains SHX shape segments that could not be rendered; those segments were omitted."
                    : $"Complex linetype '{lineType.Name}' contains text or SHX shape segments that could not be rendered; those segments were omitted.";
                AddIssue(context, entity, entity, DxfLoadIssueKind.StyleDegraded,
                    message);
            }
            else if (lineType?.Segments.Any() == true && lineType.Segments.All(segment => Math.Abs(segment.Length) <= Epsilon))
                AddIssue(context, entity, entity, DxfLoadIssueKind.StyleDegraded,
                    $"Linetype '{lineType.Name}' has no non-zero segment lengths; it was rendered continuously.");
        }

        private static ACadSharp.Tables.LineType? ResolveLinetype(Entity entity) =>
            StyleResolver.ResolveLinetype(entity);

        private static EntityConversionStatus AddEntityCore(
            SceneGraph scene,
            Entity entity,
            Entity sourceEntity,
            LoadContext context)
        {
            var status = EntityConverterRegistry.Default.TryConvert(scene, entity, sourceEntity, context);
            if (status != EntityConversionStatus.NotHandled)
                return status;

            return entity switch
            {
                Light light => AddLight(scene, light, context)
                    ? EntityConversionStatus.Converted
                    : EntityConversionStatus.NoGeometry,
                Viewport => EntityConversionStatus.NotHandled,
                _ => EntityConversionStatus.NotHandled
            };
        }

        /// <summary>
        /// Reads AutoCAD IMAGEFRAME display from <c>ACAD_IMAGE_VARS</c>.
        /// Missing object defaults to true (AutoCAD initial IMAGEFRAME=1).
        /// Viewer has no plot path, so DXF group 70 = 1 covers both display-and-plot and display-no-plot.
        /// </summary>
        private static bool ResolveDisplayImageFrames(CadDocument document)
        {
            if (document.RootDictionary != null &&
                document.RootDictionary.TryGetEntry("ACAD_IMAGE_VARS", out RasterVariables? variables) &&
                variables != null)
            {
                return variables.IsDisplayFrameShown;
            }

            return true;
        }

        /// <summary>
        /// Reads AutoCAD WIPEOUTFRAME display from <c>ACAD_WIPEOUT_VARS</c>.
        /// Missing object defaults to true (AutoCAD initial WIPEOUTFRAME=1).
        /// Viewer has no plot path, so DXF bool 1 covers both display-and-plot and display-no-plot.
        /// </summary>
        private static bool ResolveDisplayWipeoutFrames(CadDocument document)
        {
            if (document.RootDictionary != null &&
                document.RootDictionary.TryGetEntry("ACAD_WIPEOUT_VARS", out WipeoutVariables? variables) &&
                variables != null)
            {
                return variables.DisplayImageFrame;
            }

            return true;
        }

        private static void ConfigureSceneLighting(
            SceneGraph scene,
            CadDocument document,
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
                scene.Lighting.AmbientColor = activeViewport.HasAmbientColor
                    ? new Vec3(ambient.R / 255f, ambient.G / 255f, ambient.B / 255f)
                    : null;
            }

            if (document.Header.HasLightingUnits)
            {
                var lightingUnits = document.Header.LightingUnits;
                if (lightingUnits is 0 or 1 or 2)
                    scene.Lighting.LightingUnits = lightingUnits;
                else
                    issues.Add(new DxfLoadIssue(
                        "HEADER",
                        null,
                        DxfLoadIssueKind.StyleDegraded,
                        $"Unsupported $LIGHTINGUNITS value {lightingUnits}; AutoCAD's default units were used."));
            }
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

            var packedColor = StyleResolver.GetEntityColor(light);
            var lightColor = new Vec3(
                (packedColor & 0xFF) / 255f,
                ((packedColor >> 8) & 0xFF) / 255f,
                ((packedColor >> 16) & 0xFF) / 255f);
            var position = DxfCoordinateMap.Map(light.Position);
            var target = DxfCoordinateMap.Map(light.Target);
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

        private static string GetEntityTypeName(Entity entity) => entity switch
        {
            AttributeDefinition => "AttributeDefinition",
            TextEntity => "Text",
            RasterImage => "Image",
            _ => entity.GetType().Name
        };

        private static int ResolvePendingInfiniteLines(SceneGraph scene, LoadContext context)
        {
            if (context.PendingInfiniteLines.Count == 0)
                return 0;

            var hasDrawingBounds = scene.AABB.IsValid;
            var min = default(Vec3);
            var max = default(Vec3);
            if (hasDrawingBounds)
            {
                var size = scene.AABB.Size();
                var margin = Math.Max(1f, Math.Max(size.X, Math.Max(size.Y, size.Z)) * 0.05f);
                min = scene.AABB.Min - new Vec3(margin);
                max = scene.AABB.Max + new Vec3(margin);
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

                var direction = DxfCoordinateMap.MapVector(pending.Direction);
                if (direction.LengthSquared < 1e-12f)
                {
                    AddIssue(context, pending.Source, pending.Source, DxfLoadIssueKind.ConversionFailed, "Infinite line has a zero direction vector.");
                    unresolvedRoots.Add(pending.RootEntity);
                    continue;
                }
                direction = direction.Normalized();
                var origin = DxfCoordinateMap.Map(pending.Origin);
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
            Vec3 start,
            Vec3 end,
            Vec3 origin,
            Vec3 direction,
            PendingInfiniteLine pending)
        {
            // Pattern scale uses the captured source-entity group 48, not INSERT group 48, even
            // when ByBlock color/weight temporarily retarget StyleSource onto the INSERT.
            var patternScaleFactor = StyleResolver.EffectiveLineTypeScale(scene, pending.LineTypeScale);
            var pattern = pending.LineTypeOverride != null
                ? LinetypeApplier.BuildSimpleLinetypePattern(pending.LineTypeOverride, patternScaleFactor)
                : LinetypeApplier.BuildSimpleLinetypePattern(ResolveLinetype(pending.Source), patternScaleFactor);
            if (pattern != null && Math.Abs(pending.PatternScale - 1.0) > Epsilon)
            {
                var scaled = new double[pattern.Length];
                for (var i = 0; i < pattern.Length; i++)
                    scaled[i] = pattern[i] * pending.PatternScale;
                pattern = scaled;
            }

            if (pattern == null)
            {
                var mesh = GeometryWriter.BeginMesh(
                    scene,
                    layer,
                    pending.Source,
                    GeometryPrimitive.Lines,
                    pending.ColorOverride,
                    pending.LineWidthOverride);
                scene.Vertices.Add(new ViewerVertex(start));
                scene.Vertices.Add(new ViewerVertex(end));
                mesh.vertexCount = 2;
                mesh.InfiniteLine = new InfiniteLineDefinition(origin, direction, pending.BothDirections);
                return true;
            }

            var startParameter = Vec3.Dot(start - origin, direction);
            var endParameter = Vec3.Dot(end - origin, direction);
            if (endParameter < startParameter)
                (startParameter, endParameter) = (endParameter, startParameter);

            var dashes = new List<(Vec3 Start, Vec3 End)>();
            var dots = new List<Vec3>();
            if (!LinetypeApplier.ApplyLinetypePatternToRay(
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
                var mesh = GeometryWriter.BeginMesh(
                    scene,
                    layer,
                    pending.Source,
                    GeometryPrimitive.Lines,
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
                var mesh = GeometryWriter.BeginMesh(
                    scene,
                    layer,
                    pending.Source,
                    GeometryPrimitive.Points,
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
            Vec3 origin,
            Vec3 direction,
            Vec3 min,
            Vec3 max,
            bool bothDirections,
            out Vec3 start,
            out Vec3 end)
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

        private static void ReportProgress(
            Action<DxfLoadProgressEventArgs>? progress,
            string file,
            DxfLoadProgressStage stage,
            string detail,
            int currentEntity,
            int totalEntities)
        {
            progress?.Invoke(new DxfLoadProgressEventArgs(
                file,
                stage,
                detail,
                currentEntity,
                totalEntities));
        }

        private sealed class NonDisposingStream(Stream inner) : Stream
        {
            public override bool CanRead => inner.CanRead;
            public override bool CanSeek => inner.CanSeek;
            public override bool CanWrite => false;
            public override long Length => inner.Length;
            public override long Position
            {
                get => inner.Position;
                set => inner.Position = value;
            }
            public override void Flush() => inner.Flush();
            public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
            public override int Read(Span<byte> buffer) => inner.Read(buffer);
            public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            protected override void Dispose(bool disposing)
            {
                // Intentionally leave the caller-owned stream open.
            }
        }

        internal static bool IsUnsafeExternalPath(string path)
        {
            if (path.StartsWith(@"\\", StringComparison.Ordinal) ||
                path.StartsWith("//", StringComparison.Ordinal))
                return true;
            return false;
        }

        internal static bool IsPathWithinDirectory(string candidateFullPath, string baseDirectoryFullPath)
        {
            var baseTrimmed = baseDirectoryFullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(candidateFullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), baseTrimmed, StringComparison.OrdinalIgnoreCase))
                return true;
            return candidateFullPath.StartsWith(baseTrimmed + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        internal static string? ResolvePath(string baseDirectory, string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(baseDirectory))
                return null;

            var trimmed = path.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(trimmed) || IsUnsafeExternalPath(trimmed))
                return null;

            try
            {
                var normalizedBase = Path.GetFullPath(baseDirectory);
                if (Path.IsPathRooted(trimmed))
                {
                    var rootedFull = Path.GetFullPath(trimmed);
                    if (IsPathWithinDirectory(rootedFull, normalizedBase))
                        return rootedFull;

                    var fileName = Path.GetFileName(trimmed);
                    if (!string.IsNullOrWhiteSpace(fileName) &&
                        fileName.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) < 0)
                    {
                        var sibling = Path.GetFullPath(fileName, normalizedBase);
                        if (IsPathWithinDirectory(sibling, normalizedBase) && File.Exists(sibling))
                            return sibling;
                    }
                    return null;
                }

                var candidate = Path.GetFullPath(trimmed, normalizedBase);
                return IsPathWithinDirectory(candidate, normalizedBase) ? candidate : null;
            }
            catch (Exception exception) when (
                exception is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
            {
                return null;
            }
        }

    }
}

