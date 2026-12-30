// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;

using OpenTK.Wpf;
using CadViewer3D.Camera;
using CadViewer3D.Mathematics;
using CadViewer3D.Load;
using CadViewer3D.Render;
using CadViewer3D.Render.VisualStyles;
using CadViewer3D.Scene;
using CameraType = CadViewer3D.Camera.Camera;
using SceneType = CadViewer3D.Scene.Scene;

namespace CadViewer3D
{
    public partial class CADViewerControl
    {
        /// <summary>
        /// Loads a DXF file on the control's Dispatcher thread and replaces the current drawing
        /// only after parsing and GPU upload complete successfully.
        /// Prefer <see cref="LoadDxfAsync(string, CancellationToken)"/> so parsing does not block the UI thread.
        /// </summary>
        public DxfLoadResult LoadDxf(string path)
        {
            if (!Dispatcher.CheckAccess())
                return new DxfLoadResult(DxfLoadStatus.Failed, errorMessage: "LoadDxf must be called on the control's Dispatcher thread.", errorCode: DxfLoadErrorCode.WrongThread);
            LastLoadedPath = path;
            if (!glReady)
                return SetLoadResult(new DxfLoadResult(DxfLoadStatus.Failed, errorMessage: "Initialize the control with Init() before loading a DXF file.", errorCode: DxfLoadErrorCode.NotInitialized));

            loadCoordinator.CancelPending();
            var outcome = DXFLoader.Load(path, CancellationToken.None, hatchPatternFiles, gradientShiftOptions, fontOptions: fontOptions, maxHatchPatternSegments: maxHatchPatternSegments, pdfUnderlayRenderer: pdfUnderlayRenderer);
            return ApplyLoadOutcome(outcome);
        }

        /// <summary>
        /// Loads a DXF stream on the control's Dispatcher thread without disposing the caller's stream.
        /// Prefer <see cref="LoadDxfAsync(Stream, string?, string?, CancellationToken)"/> so parsing does not block the UI thread.
        /// </summary>
        /// <param name="stream">Readable DXF stream (non-seekable streams or streams not at position 0 are buffered).</param>
        /// <param name="baseDirectory">Optional base directory used to resolve relative external resources (fonts, PAT files, images).</param>
        /// <param name="displayName">Optional display name recorded in <see cref="LastLoadedPath"/> and progress events.</param>
        public DxfLoadResult LoadDxf(Stream stream, string? baseDirectory = null, string? displayName = null)
        {
            if (!Dispatcher.CheckAccess())
                return new DxfLoadResult(DxfLoadStatus.Failed, errorMessage: "LoadDxf must be called on the control's Dispatcher thread.", errorCode: DxfLoadErrorCode.WrongThread);
            if (stream == null)
                return SetLoadResult(new DxfLoadResult(DxfLoadStatus.Failed, errorMessage: "DXF stream must not be null.", errorCode: DxfLoadErrorCode.InvalidInput));

            var label = string.IsNullOrWhiteSpace(displayName) ? "<stream>" : displayName;
            LastLoadedPath = label;
            if (!glReady)
                return SetLoadResult(new DxfLoadResult(DxfLoadStatus.Failed, errorMessage: "Initialize the control with Init() before loading a DXF stream.", errorCode: DxfLoadErrorCode.NotInitialized));

            loadCoordinator.CancelPending();
            var outcome = DXFLoader.Load(stream, baseDirectory, label, CancellationToken.None, hatchPatternFiles, gradientShiftOptions, fontOptions: fontOptions, maxHatchPatternSegments: maxHatchPatternSegments, pdfUnderlayRenderer: pdfUnderlayRenderer);
            return ApplyLoadOutcome(outcome);
        }

        /// <summary>
        /// Parses and converts the DXF on a background thread, then uploads GPU resources on the
        /// Dispatcher thread. Concurrent loads cancel the previous parse.
        /// </summary>
        public async Task<DxfLoadResult> LoadDxfAsync(string path, CancellationToken cancellationToken = default)
        {
            if (!Dispatcher.CheckAccess())
            {
                return await await Dispatcher.InvokeAsync(
                    () => LoadDxfAsync(path, cancellationToken)).Task.ConfigureAwait(false);
            }

            LastLoadedPath = path;
            if (!glReady)
            {
                var notInitialized = SetLoadResult(new DxfLoadResult(
                    DxfLoadStatus.Failed,
                    errorMessage: "Initialize the control with Init() before loading a DXF file.",
                    errorCode: DxfLoadErrorCode.NotInitialized));
                try
                {
                    LoadCompleted?.Invoke(this, new DxfLoadCompletedEventArgs(path, notInitialized));
                }
                catch (Exception exception)
                {
                    LogDiagnostic(ViewerLogLevel.Error, "HostCallback", $"Load completed callback failed: {exception.Message}", exception);
                }
                return notInitialized;
            }

            return await LoadDxfAsyncCore(path, cancellationToken, ApplyLoadOutcome).ConfigureAwait(true);
        }

        /// <summary>
        /// Parses and converts a DXF stream on a background thread without disposing the caller's stream,
        /// then uploads GPU resources on the Dispatcher thread. Concurrent loads cancel the previous parse.
        /// </summary>
        /// <param name="stream">Readable DXF stream (buffered before background parsing if needed).</param>
        /// <param name="baseDirectory">Optional base directory used to resolve relative external resources.</param>
        /// <param name="displayName">Optional display name recorded in <see cref="LastLoadedPath"/> and events.</param>
        /// <param name="cancellationToken">Cancellation token for the load request.</param>
        public async Task<DxfLoadResult> LoadDxfAsync(
            Stream stream,
            string? baseDirectory = null,
            string? displayName = null,
            CancellationToken cancellationToken = default)
        {
            if (!Dispatcher.CheckAccess())
            {
                return await await Dispatcher.InvokeAsync(
                    () => LoadDxfAsync(stream, baseDirectory, displayName, cancellationToken)).Task.ConfigureAwait(false);
            }

            var label = string.IsNullOrWhiteSpace(displayName) ? "<stream>" : displayName;
            LastLoadedPath = label;
            if (stream == null)
            {
                var invalid = SetLoadResult(new DxfLoadResult(
                    DxfLoadStatus.Failed,
                    errorMessage: "DXF stream must not be null.",
                    errorCode: DxfLoadErrorCode.InvalidInput));
                try
                {
                    LoadCompleted?.Invoke(this, new DxfLoadCompletedEventArgs(label, invalid));
                }
                catch (Exception exception)
                {
                    LogDiagnostic(ViewerLogLevel.Error, "HostCallback", $"Load completed callback failed: {exception.Message}", exception);
                }
                return invalid;
            }
            if (!glReady)
            {
                var notInitialized = SetLoadResult(new DxfLoadResult(
                    DxfLoadStatus.Failed,
                    errorMessage: "Initialize the control with Init() before loading a DXF stream.",
                    errorCode: DxfLoadErrorCode.NotInitialized));
                try
                {
                    LoadCompleted?.Invoke(this, new DxfLoadCompletedEventArgs(label, notInitialized));
                }
                catch (Exception exception)
                {
                    LogDiagnostic(ViewerLogLevel.Error, "HostCallback", $"Load completed callback failed: {exception.Message}", exception);
                }
                return notInitialized;
            }

            return await LoadDxfAsyncCore(
                label,
                cancellationToken,
                (token, onProgress, patternFiles, shiftOptions, fonts, maxHatchSegments, pdfRenderer) =>
                    DXFLoader.Load(stream, baseDirectory, label, token, patternFiles, shiftOptions, onProgress, fonts, maxHatchSegments, pdfRenderer),
                ApplyLoadOutcome).ConfigureAwait(true);
        }

        /// <summary>
        /// Clears the currently displayed drawing, releases its scene and layout GPU resources,
        /// and resets selection, active layout, camera, <see cref="LastLoadedPath"/>, and <see cref="LastDxfLoadResult"/>.
        /// The OpenGL context remains initialized for subsequent loads.
        /// </summary>
        public void Clear()
        {
            VerifyDispatcherAccess();
            loadCoordinator.CancelPending();
            CancelInteractionDrag();

            var previousSelection = selectedEntity;
            selectedEntity = null;
            selectedEntityScene = null;
            SetValue(SelectedEntityPropertyKey, null);

            var previousScene = testScene;
            var previousRenderScene = testRenderScene;
            var previousLayouts = loadedLayouts;
            var previousSelectionScene = selectionRenderScene;
            selectionRenderScene = null;
            var wasInViewport = DetachViewport();

            var emptyScene = new SceneType();
            RenderScene? emptyRenderScene = null;

            if (glReady && !resourcesReleased && rendererContext != null)
            {
                try
                {
                    MakeControlContextCurrent();
                    if (previousSelectionScene != null)
                        previousSelectionScene.Dispose();
                    DisposeLayoutSet(previousLayouts);
                    if (previousRenderScene != null)
                        previousRenderScene.Dispose();
                    else
                        previousScene.Dispose();
                    emptyRenderScene = rendererContext.UploadScene(emptyScene);
                }
                catch (Exception exception)
                {
                    LogDiagnostic(ViewerLogLevel.Error, "Lifecycle", $"Failed to release resources during Clear(): {exception.Message}", exception);
                }
            }
            else
            {
                previousSelectionScene?.Data.Dispose();
                foreach (var layout in previousLayouts)
                {
                    layout.PaperRenderScene.Data.Dispose();
                    layout.PaperSheetRenderScene?.Data.Dispose();
                    layout.BorderRenderScene.Data.Dispose();
                    layout.PaperCamera.GPUBuffer = null;
                    foreach (var viewport in layout.Viewports)
                        viewport.PreviewCamera.GPUBuffer = null;
                }
                if (previousRenderScene != null)
                    previousRenderScene.Data.Dispose();
                else
                    previousScene.Dispose();
            }

            testScene = emptyScene;
            testRenderScene = emptyRenderScene;
            loadedLayouts = [];
            loadedActiveViewport = null;
            activeLayout = null;
            pendingInitialCameraFit = false;
            LastLoadedPath = null;
            LastDxfLoadResult = null;
            mainCameraController?.Reset();
            SyncLayoutDependencyProperties();
            SyncCameraNotifications();
            RequestRender();
            NotifySceneTransition(previousSelection, wasInViewport, emptyRenderScene);
            SafeInvokeEvent(LayerVisibilityChanged, nameof(LayerVisibilityChanged));
            if (emptyRenderScene == null)
                SafeInvokeEvent(ActiveLayoutChanged, nameof(ActiveLayoutChanged));
        }

        internal Task<DxfLoadResult> LoadDxfAsyncCore(
            string path, CancellationToken cancellationToken, Func<DxfLoadOutcome, DxfLoadResult> applyOutcome) =>
            LoadDxfAsyncCore(
                path,
                cancellationToken,
                (token, onProgress, patternFiles, shiftOptions, fonts, maxHatchSegments, pdfRenderer) =>
                    DXFLoader.Load(path, token, patternFiles, shiftOptions, onProgress, fonts, maxHatchSegments, pdfRenderer),
                applyOutcome);

        internal async Task<DxfLoadResult> LoadDxfAsyncCore(
            string displayName,
            CancellationToken cancellationToken,
            Func<CancellationToken, Action<DxfLoadProgressEventArgs>, IReadOnlyList<string>, HatchGradientShiftOptions, FontOptions, int, IPdfUnderlayRenderer?, DxfLoadOutcome> loadFunc,
            Func<DxfLoadOutcome, DxfLoadResult> applyOutcome)
        {
            VerifyDispatcherAccess();
            var patternFiles = hatchPatternFiles;
            var shiftOptions = gradientShiftOptions;
            var fonts = fontOptions;
            var maxHatchSegments = maxHatchPatternSegments;
            var pdfRenderer = pdfUnderlayRenderer;

            var request = loadCoordinator.Begin(cancellationToken);
            try
            {
                PublishLoadProgress(request, new DxfLoadProgressEventArgs(
                    displayName,
                    DxfLoadProgressStage.ReadingFile,
                    string.Empty,
                    0,
                    0));
            }
            catch
            {
                loadCoordinator.Complete(request);
                var failed = SetLoadResult(new DxfLoadResult(DxfLoadStatus.Failed, errorMessage: "Load progress callback failed.", errorCode: DxfLoadErrorCode.UnexpectedError));
                return CompleteLoadRequest(request, displayName, failed);
            }

            DxfLoadOutcome outcome;
            try
            {
                outcome = await Task.Run(
                    () => loadFunc(
                        request.Token,
                        progress => PublishLoadProgress(request, progress),
                        patternFiles,
                        shiftOptions,
                        fonts,
                        maxHatchSegments,
                        pdfRenderer),
                    request.Token).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                if (!loadCoordinator.IsCurrent(request))
                    return new DxfLoadResult(DxfLoadStatus.Superseded, errorMessage: "Load superseded.", errorCode: DxfLoadErrorCode.Superseded);
                var cancelled = SetLoadResult(new DxfLoadResult(DxfLoadStatus.Cancelled, errorMessage: "Load cancelled.", errorCode: DxfLoadErrorCode.Cancelled));
                return CompleteLoadRequest(request, displayName, cancelled);
            }

            if (!loadCoordinator.CanCommit(request))
            {
                DisposeOutcomeScenes(outcome);
                if (!loadCoordinator.IsCurrent(request))
                    return new DxfLoadResult(DxfLoadStatus.Superseded, errorMessage: "Load superseded.", errorCode: DxfLoadErrorCode.Superseded);

                var cancelled = SetLoadResult(new DxfLoadResult(DxfLoadStatus.Cancelled, errorMessage: "Load cancelled.", errorCode: DxfLoadErrorCode.Cancelled));
                return CompleteLoadRequest(request, displayName, cancelled);
            }

            if (outcome.Scene != null)
            {
                PublishLoadProgress(request, new DxfLoadProgressEventArgs(
                    displayName,
                    DxfLoadProgressStage.UploadingToGpu,
                    string.Empty,
                    0,
                    0));
                if (!loadCoordinator.CanCommit(request))
                {
                    DisposeOutcomeScenes(outcome);
                    if (!loadCoordinator.IsCurrent(request))
                        return new DxfLoadResult(DxfLoadStatus.Superseded, errorMessage: "Load superseded.", errorCode: DxfLoadErrorCode.Superseded);

                    var cancelled = SetLoadResult(new DxfLoadResult(DxfLoadStatus.Cancelled, errorMessage: "Load cancelled.", errorCode: DxfLoadErrorCode.Cancelled));
                    return CompleteLoadRequest(request, displayName, cancelled);
                }
            }

            try
            {
                var result = applyOutcome(outcome);
                return CompleteLoadRequest(request, displayName, result);
            }
            catch (Exception exception)
            {
                DisposeOutcomeScenes(outcome);
                var failed = SetLoadResult(new DxfLoadResult(DxfLoadStatus.Failed, errorMessage: exception.Message, errorCode: DxfLoadErrorCode.GpuUploadFailed));
                return CompleteLoadRequest(request, displayName, failed);
            }
        }

        private void PublishLoadProgress(DxfLoadRequest request, DxfLoadProgressEventArgs progress)
        {
            if (!Dispatcher.CheckAccess())
            {
                if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
                    return;

                try
                {
                    _ = Dispatcher.BeginInvoke(
                        DispatcherPriority.Background,
                        new Action(() => PublishLoadProgress(request, progress)));
                }
                catch (Exception ex) when (ex is InvalidOperationException or TaskCanceledException)
                {
                }
                return;
            }

            if (loadCoordinator.CanCommit(request))
            {
                try
                {
                    LoadProgressChanged?.Invoke(this, progress);
                }
                catch (Exception exception)
                {
                    LogDiagnostic(ViewerLogLevel.Error, "HostCallback", $"Load progress callback failed: {exception.Message}", exception);
                }
            }
        }

        private DxfLoadResult CompleteLoadRequest(DxfLoadRequest request, string path, DxfLoadResult result)
        {
            loadCoordinator.Complete(request);
            if (loadCoordinator.IsCurrent(request))
            {
                try
                {
                    LoadCompleted?.Invoke(this, new DxfLoadCompletedEventArgs(path, result));
                }
                catch (Exception exception)
                {
                    LogDiagnostic(ViewerLogLevel.Error, "HostCallback", $"Load completed callback failed: {exception.Message}", exception);
                }
            }
            return result;
        }

        internal static bool ApplyInitialModelCamera(
            CameraType camera,
            CameraController controller,
            SceneType scene,
            DxfActiveViewportData? activeViewport,
            InitialCameraMode mode)
        {
            if (mode == InitialCameraMode.DxfActiveViewportOrFit && activeViewport != null)
            {
                var moveSpeed = DxfViewportCamera.ConfigureActiveViewport(
                    camera,
                    activeViewport,
                    scene.AABB,
                    camera.Width,
                    camera.Height);
                controller.SetInitCamera(camera, moveSpeed);
                return true;
            }

            var fitBounds = scene.ComputeVisibleAABB();
            if (!fitBounds.IsValid)
                return false;

            var fitMoveSpeed = CameraFitter.FitBounds(camera, fitBounds, preserveOrientation: false);
            controller.SetInitCamera(camera, fitMoveSpeed);
            return true;
        }

        private static void RestoreCameraState(CameraType target, CameraType snapshot)
        {
            target.ParentTransform = snapshot.ParentTransform;
            target.LocalTransform = snapshot.LocalTransform;
            target.OrthoScale = snapshot.OrthoScale;
            target.IsOrtho = snapshot.IsOrtho;
            target.Fovy = snapshot.Fovy;
            target.ZNear = snapshot.ZNear;
            target.ZFar = snapshot.ZFar;
            target.OrthoDepthHalfRange = snapshot.OrthoDepthHalfRange;
        }

        private DxfLoadResult ApplyLoadOutcome(DxfLoadOutcome outcome)
        {
            if (outcome.Scene == null)
                return SetLoadResult(outcome.Result);

            var candidateData = outcome.Scene;
            RenderScene? candidate = null;
            List<LoadedLayout> candidateLayouts = [];
            var previousCamera = (CameraType)mainCamera.Clone();
            var previousInitCamera = (CameraType)mainCameraController.InitCamera.Clone();
            var previousMoveSpeed = mainCameraController.MoveSpeed3D;
            var previousInitMoveSpeed = mainCameraController.InitMoveSpeed3D;
            var cameraInitialized = false;
            try
            {
                if (!glReady || rendererContext == null)
                    throw new InvalidOperationException("The viewer control is no longer initialized.");
                MakeControlContextCurrent();

                candidate = rendererContext.UploadScene(candidateData);
                candidateLayouts = UploadLayouts(
                    rendererContext,
                    outcome.Layouts ?? [],
                    candidateData,
                    mainCamera.Width,
                    mainCamera.Height,
                    (float)Math.Max(dpiScale.DpiScaleX, 1.0));

                cameraInitialized = ApplyInitialModelCamera(
                    mainCamera,
                    mainCameraController,
                    candidateData,
                    outcome.ActiveViewport,
                    initialCameraMode);
                if (cameraInitialized)
                    mainCamera.UploadToGPU();
            }
            catch (Exception e)
            {
                // Before model upload succeeds, the loader still owns *all* CPU scenes.
                // The camera is untouched and there may be no current OpenGL context.
                if (candidate == null)
                {
                    DisposeOutcomeScenes(outcome);
                    return SetLoadResult(outcome.Result.WithFailure(e.Message));
                }
                RestoreCameraState(mainCamera, previousCamera);
                mainCameraController.InitCamera = previousInitCamera;
                mainCameraController.MoveSpeed3D = previousMoveSpeed;
                mainCameraController.InitMoveSpeed3D = previousInitMoveSpeed;
                try
                {
                    mainCamera.UploadToGPU();
                }
                catch (Exception restoreError)
                {
                    LogDiagnostic(ViewerLogLevel.Error, "Load", $"Failed to restore camera after DXF upload failure: {restoreError.Message}", restoreError);
                }
                try
                {
                    try { DisposeLayoutSet(candidateLayouts); }
                    finally { candidate.Dispose(); }
                }
                catch (Exception disposeError)
                {
                    LogDiagnostic(ViewerLogLevel.Error, "Load", $"Failed to release temporary DXF scene: {disposeError.Message}", disposeError);
                }
                return SetLoadResult(outcome.Result.WithFailure(e.Message));
            }

            // A host callback can synchronously open another drawing or dispose the viewer.
            // Publish only after the swap and all GL work for this request are complete.
            var previousSelection = selectedEntity;
            selectedEntity = null;
            selectedEntityScene = null;
            SetValue(SelectedEntityPropertyKey, null);
            RebuildSelectionOverlay();
            var previousScene = testScene;
            var previousRenderScene = testRenderScene;
            var previousLayouts = loadedLayouts;
            var wasInViewport = DetachViewport();
            testScene = candidateData;
            testRenderScene = candidate;
            loadedLayouts = candidateLayouts;
            loadedActiveViewport = outcome.ActiveViewport;
            if (outcome.ActiveViewport?.VisualStyle is { } loadedVisualStyle)
                VisualStyle = loadedVisualStyle;
            pendingInitialCameraFit = cameraInitialized && !hasRenderSize;
            activeLayout = loadedLayouts.FirstOrDefault(layout => layout.Data.IsInitiallyActive);
            SyncLayoutLayerVisibility();
            SyncLayoutDependencyProperties();
            SyncCameraNotifications();
            if (outcome.Profile != null)
                LogDiagnostic(ViewerLogLevel.Info, "Load", outcome.Profile.FormatSummary());
            RequestRender();
            var result = SetLoadResult(outcome.Result);
            try
            {
                try { DisposeLayoutSet(previousLayouts); }
                finally
                {
                    if (previousRenderScene != null)
                        previousRenderScene.Dispose();
                    else
                        previousScene.Dispose();
                }
            }
            catch (Exception e)
            {
                LogDiagnostic(ViewerLogLevel.Error, "Load", $"Failed to release previous DXF scene: {e.Message}", e);
            }
            NotifySceneTransition(previousSelection, wasInViewport, candidate);
            return result;
        }

        private void NotifySceneTransition(ViewerEntityDetails? previousSelection, bool wasInViewport, RenderScene? committed)
        {
            if (previousSelection != null)
            {
                try
                {
                    SelectionChanged?.Invoke(this, new ViewerEntitySelectionChangedEventArgs(previousSelection, null));
                }
                catch (Exception exception)
                {
                    LogDiagnostic(ViewerLogLevel.Error, "HostCallback", $"Selection callback failed: {exception.Message}", exception);
                }
            }
            if (wasInViewport && ReferenceEquals(testRenderScene, committed))
            {
                try
                {
                    ActiveViewportChanged?.Invoke(this, EventArgs.Empty);
                }
                catch (Exception exception)
                {
                    LogDiagnostic(ViewerLogLevel.Error, "HostCallback", $"Active viewport callback failed: {exception.Message}", exception);
                }
            }
            if (committed != null && ReferenceEquals(testRenderScene, committed))
            {
                try
                {
                    ActiveLayoutChanged?.Invoke(this, EventArgs.Empty);
                }
                catch (Exception exception)
                {
                    LogDiagnostic(ViewerLogLevel.Error, "HostCallback", $"Active layout callback failed: {exception.Message}", exception);
                }
            }
        }

        private static void DisposeOutcomeScenes(DxfLoadOutcome outcome)
        {
            outcome.Scene?.Dispose();
            foreach (var layout in outcome.Layouts ?? [])
            {
                layout.PaperScene.Dispose();
                layout.PaperSheetScene?.Dispose();
                layout.ViewportBorderScene.Dispose();
            }
        }

        private DxfLoadResult SetLoadResult(DxfLoadResult result)
        {
            LastDxfLoadResult = result;
            return result;
        }
    }
}
