// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CadViewer3D.Camera;
using CadViewer3D.Mathematics;
using CadViewer3D.Render;

namespace CadViewer3D
{
    public partial class CADViewerControl
    {
        /// <summary>
        /// Projects a control-relative screen point (in WPF DIPs) onto the world horizontal plane
        /// <c>Z = planeZ</c>, accounting for DPI scaling and RTC <c>OriginOffset</c>.
        /// </summary>
        /// <param name="screenPoint">Point relative to the control in DIPs.</param>
        /// <param name="worldPoint">Resulting double-precision world-space point.</param>
        /// <param name="planeZ">Target horizontal plane elevation in world units.</param>
        /// <returns><see langword="true"/> if the view ray intersects the plane.</returns>
        public bool TryScreenToWorld(Point screenPoint, out ViewerPoint3D worldPoint, double planeZ = 0.0)
        {
            VerifyDispatcherAccess();
            var origin = activeLayout == null || enteredViewport != null ? testScene.OriginOffset : Vec3d.Zero;
            return ViewerCameraMath.TryScreenToWorld(InteractionCamera, dpiScale, origin, screenPoint, out worldPoint, planeZ);
        }

        /// <summary>
        /// Projects a double-precision world-space point to control-relative screen coordinates (in WPF DIPs),
        /// accounting for DPI scaling and RTC <c>OriginOffset</c>.
        /// </summary>
        /// <param name="worldPoint">World-space coordinate.</param>
        /// <param name="screenPoint">Resulting point relative to the control in DIPs.</param>
        /// <returns><see langword="true"/> if the point projects in front of the camera.</returns>
        public bool TryWorldToScreen(ViewerPoint3D worldPoint, out Point screenPoint)
        {
            VerifyDispatcherAccess();
            var origin = activeLayout == null || enteredViewport != null ? testScene.OriginOffset : Vec3d.Zero;
            return ViewerCameraMath.TryWorldToScreen(InteractionCamera, dpiScale, origin, worldPoint, out screenPoint);
        }

        /// <summary>
        /// Rotates the active model or entered-viewport camera to a standard CAD viewing orientation
        /// (no-op in paper space outside an entered viewport).
        /// </summary>
        /// <param name="view">Target standard orientation.</param>
        /// <param name="fitContent">When true, fits visible model extents into the viewport while preserving the orientation.</param>
        public void SetStandardView(StandardView view, bool fitContent = true)
        {
            VerifyDispatcherAccess();
            if (activeLayout != null && enteredViewport == null)
                return;

            pendingInitialCameraFit = false;
            var camera = InteractionCamera;
            camera.ParentTransform.Rotation = ViewerCameraMath.GetStandardViewRotation(view);
            if (fitContent)
            {
                if (enteredViewport != null)
                {
                    ApplyViewportFrozenLayers(enteredViewport);
                    try
                    {
                        CenterAndFitBounds(testScene.ComputeVisibleAABB());
                    }
                    finally
                    {
                        RestoreViewportFrozenLayers(enteredViewport);
                    }
                    return;
                }
                CenterAndFitBounds(testScene.ComputeVisibleAABB());
                return;
            }

            SyncCameraNotifications();
            RequestRender();
        }

        /// <summary>Captures the current camera state in double-precision world coordinates.</summary>
        public ViewerCameraState GetCameraState()
        {
            VerifyDispatcherAccess();
            var origin = activeLayout == null || enteredViewport != null ? testScene.OriginOffset : Vec3d.Zero;
            return ViewerCameraMath.CaptureCameraState(InteractionCamera, origin);
        }

        /// <summary>Restores a camera state previously returned by <see cref="GetCameraState"/>.</summary>
        /// <param name="state">Camera state snapshot to apply.</param>
        public void SetCameraState(ViewerCameraState state)
        {
            VerifyDispatcherAccess();
            var inPaperSpace = activeLayout != null && enteredViewport == null;
            var origin = inPaperSpace ? Vec3d.Zero : testScene.OriginOffset;
            var bounds = inPaperSpace ? activeLayout!.Data.PaperBounds : testScene.AABB;
            pendingInitialCameraFit = false;
            ViewerCameraMath.ApplyCameraState(
                InteractionCamera,
                InteractionController,
                state,
                origin,
                bounds,
                allowProjectionChange: !inPaperSpace);
            SyncCameraNotifications();
            RequestRender();
        }

        /// <summary>
        /// Zooms and centers the active camera on a screen rectangle specified in control-relative DIPs.
        /// Returns <see langword="false"/> if the rectangle is smaller than 2 pixels or the view ray is degenerate.
        /// </summary>
        public bool ZoomToWindow(Point firstCorner, Point secondCorner)
        {
            VerifyDispatcherAccess();
            pendingInitialCameraFit = false;
            if (!ViewerCameraMath.TryZoomToWindow(InteractionCamera, InteractionController, dpiScale, firstCorner, secondCorner))
                return false;
            SyncCameraNotifications();
            RequestRender();
            return true;
        }

        /// <summary>
        /// Renders the current viewport offscreen into a frozen WPF <see cref="BitmapSource"/> without mutating
        /// the live framebuffer or active camera state. Returns <see langword="null"/> when the control is not initialized.
        /// </summary>
        /// <param name="pixelWidth">Optional output width in pixels; defaults to the current viewport width.</param>
        /// <param name="pixelHeight">Optional output height in pixels; defaults to the current viewport height.</param>
        public BitmapSource? RenderToBitmap(int? pixelWidth = null, int? pixelHeight = null)
        {
            VerifyDispatcherAccess();
            if (pixelWidth is <= 0)
                throw new ArgumentOutOfRangeException(nameof(pixelWidth), "Snapshot pixel width must be positive.");
            if (pixelHeight is <= 0)
                throw new ArgumentOutOfRangeException(nameof(pixelHeight), "Snapshot pixel height must be positive.");
            if (!glReady || resourcesReleased || rendererContext == null || testRenderScene == null)
                return null;

            var targetWidth = pixelWidth ?? Math.Max(mainCamera.Width, 0);
            var targetHeight = pixelHeight ?? Math.Max(mainCamera.Height, 0);
            if (targetWidth <= 0 || targetHeight <= 0)
                return null;

            MakeControlContextCurrent();

            var prevMainW = mainCamera.Width;
            var prevMainH = mainCamera.Height;
            var prevMainScale = mainCamera.OrthoScale;
            var prevPaperW = activeLayout?.PaperCamera.Width ?? 0;
            var prevPaperH = activeLayout?.PaperCamera.Height ?? 0;
            var prevPaperScale = activeLayout?.PaperCamera.OrthoScale ?? 0f;
            var prevEnteredW = enteredViewportCamera?.Width ?? 0;
            var prevEnteredH = enteredViewportCamera?.Height ?? 0;
            var prevEnteredScale = enteredViewportCamera?.OrthoScale ?? 0f;
            byte[] pixels;
            try
            {
                if (targetWidth != mainCamera.Width || targetHeight != mainCamera.Height)
                {
                    ResizeViewportCamera(mainCamera, targetWidth, targetHeight);
                    if (activeLayout != null)
                        ResizeViewportCamera(activeLayout.PaperCamera, targetWidth, targetHeight);
                    if (enteredViewportCamera != null)
                        ResizeViewportCamera(enteredViewportCamera, targetWidth, targetHeight);
                }
                pixels = FrameRenderer.RenderToBgraPixels(targetWidth, targetHeight, () => Draw(TimeSpan.Zero));
            }
            finally
            {
                mainCamera.Width = prevMainW;
                mainCamera.Height = prevMainH;
                mainCamera.OrthoScale = prevMainScale;
                if (activeLayout != null)
                {
                    activeLayout.PaperCamera.Width = prevPaperW;
                    activeLayout.PaperCamera.Height = prevPaperH;
                    activeLayout.PaperCamera.OrthoScale = prevPaperScale;
                }
                if (enteredViewportCamera != null)
                {
                    enteredViewportCamera.Width = prevEnteredW;
                    enteredViewportCamera.Height = prevEnteredH;
                    enteredViewportCamera.OrthoScale = prevEnteredScale;
                }
            }

            var dpiX = 96.0 * Math.Max(dpiScale.DpiScaleX, 1e-6);
            var dpiY = 96.0 * Math.Max(dpiScale.DpiScaleY, 1e-6);
            var bitmap = BitmapSource.Create(
                targetWidth,
                targetHeight,
                dpiX,
                dpiY,
                PixelFormats.Bgra32,
                palette: null,
                pixels,
                targetWidth * 4);
            bitmap.Freeze();
            return bitmap;
        }
    }
}
