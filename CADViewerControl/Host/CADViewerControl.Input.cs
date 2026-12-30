// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System;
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
        /// <inheritdoc />
        protected override void OnDrop(DragEventArgs e)
        {
            if (!interactionOptions.EnableFileDrop)
                return;
            if (e.Data?.GetDataPresent(DataFormats.FileDrop) != true)
                return;

            if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            {
                var nonEmptyFiles = files.Where(file => !string.IsNullOrWhiteSpace(file)).ToArray();
                if (nonEmptyFiles.Length == 0)
                    return;

                var fileName = nonEmptyFiles[0];
                var droppingHandler = FileDropping;
                if (droppingHandler != null)
                {
                    var droppingArgs = new ViewerFileDroppingEventArgs(fileName, Array.AsReadOnly(nonEmptyFiles));
                    droppingHandler(this, droppingArgs);
                    if (droppingArgs.Cancel || droppingArgs.Handled)
                    {
                        e.Handled = true;
                        return;
                    }
                }

                if (fileName.EndsWith(".dxf", StringComparison.OrdinalIgnoreCase))
                    _ = LoadDxfAsync(fileName);
                else
                    LogDiagnostic(ViewerLogLevel.Info, "Input", $"Ignoring dropped non-DXF file: {fileName}");
            }
        }
        /// <inheritdoc />
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.Escape && interactionOptions.EnableEscapeExitViewport && enteredViewport != null)
            {
                ExitViewport();
                e.Handled = true;
            }
        }
        /// <inheritdoc />
        protected override void OnKeyUp(KeyEventArgs e)
        {
            if (e.Key == Key.Space &&
                interactionOptions.EnableSpaceProjectionToggle &&
                (activeLayout == null || enteredViewport != null))
            {
                pendingInitialCameraFit = false;
                InteractionController?.OnKeyUp(e);
                SyncCameraNotifications();
                RequestRender();
            }

            if (!interactionOptions.EnableLayerHotkeys)
                return;

            if (e.Key == Key.D0)
            {
                ShowAllLayers();
                return;
            }

            var hotkeyLayerCount = Math.Min(testScene.Layers.Count, 9);
            for (var i = 0; i < hotkeyLayerCount; i++)
            {
                if (e.Key == Key.D1 + i)
                {
                    for (var j = 0; j < testScene.Layers.Count; j++)
                        testScene.Layers[j].Enable = false;
                    testScene.Layers[i].Enable = true;
                    testScene.Layers[i].Frozen = false;
                    ClearSelectionIfHidden();
                    SyncLayoutLayerVisibility();
                    LayerVisibilityChanged?.Invoke(this, EventArgs.Empty);
                    RequestRender();
                    break;
                }
            }
            RequestRender();
        }

        /// <inheritdoc />
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (mainCameraController == null || resourcesReleased) return;
            if (Focusable && !IsKeyboardFocused)
                Focus();
            var pos = Map2Pixel(e.GetPosition(this));
            if (interactionOptions.EnableViewportDoubleClickEnter &&
                activeLayout != null && enteredViewport == null && e.ClickCount >= 2 &&
                TryGetViewportAt(pos, out var targetViewport, out _))
            {
                EnterViewport(targetViewport);
                e.Handled = true;
                return;
            }

            if (interactionOptions.EnableNavigationCompassDrag &&
                activeLayout == null && enteredViewport == null && compassScene != null && TryGetCompassBounds(out var compassBounds) &&
                compassBounds.Contains((float)pos.X, (float)pos.Y))
            {
                pendingInitialCameraFit = false;
                compassDragActive = true;
                lastCompassDragPosition = pos;
                leftClickStart = null;
                leftClickMoved = false;
                ApplyInteractionCursor(Cursors.SizeAll);
                CaptureMouse();
                e.Handled = true;
                return;
            }

            leftClickStart = e.GetPosition(this);
            leftClickMoved = false;
            if (!InteractionCamera.IsOrtho && interactionOptions.EnableOrbitDrag)
            {
                pendingInitialCameraFit = false;
                InteractionController.OnMouseLeftButtonDown(pos);
                ApplyInteractionCursor(Cursors.Hand);
                CaptureMouse();
            }
        }
        /// <inheritdoc />
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (mainCameraController == null || resourcesReleased) return;

            if (compassDragActive)
            {
                compassDragActive = false;
                if (IsMouseCaptured)
                    ReleaseMouseCapture();
                UpdateIdleCursor(Map2Pixel(e.GetPosition(this)));
                e.Handled = true;
                return;
            }

            var position = e.GetPosition(this);
            var pos = Map2Pixel(position);
            InteractionController.OnMouseLeftButtonUp(pos);
            ReleaseCaptureIfIdle();
            UpdateIdleCursor(pos);
            if (interactionOptions.EnableEntityPicking &&
                leftClickStart is Point start && !leftClickMoved && (position - start).Length <= 4.0)
                PickEntityAtPixel(pos);
            leftClickStart = null;
            leftClickMoved = false;
        }
        /// <inheritdoc />
        protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
        {
            if (mainCameraController == null || resourcesReleased || !interactionOptions.EnablePanDrag) return;
            if (Focusable && !IsKeyboardFocused)
                Focus();
            pendingInitialCameraFit = false;
            var pos = Map2Pixel(e.GetPosition(this));
            InteractionController.OnMouseRightButtonDown(pos);
            ApplyInteractionCursor(Cursors.SizeAll);
            CaptureMouse();
            e.Handled = true;
        }
        /// <inheritdoc />
        protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
        {
            if (mainCameraController == null || resourcesReleased) return;
            var pos = Map2Pixel(e.GetPosition(this));
            InteractionController.OnMouseRightButtonUp(pos);
            ReleaseCaptureIfIdle();
            UpdateIdleCursor(pos);
            e.Handled = true;
        }

        /// <inheritdoc />
        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Middle && mainCameraController != null && !resourcesReleased && interactionOptions.EnablePanDrag)
            {
                if (Focusable && !IsKeyboardFocused)
                    Focus();
                pendingInitialCameraFit = false;
                var pos = Map2Pixel(e.GetPosition(this));
                InteractionController.OnMouseMiddleButtonDown(pos);
                ApplyInteractionCursor(Cursors.SizeAll);
                CaptureMouse();
                e.Handled = true;
            }
            base.OnMouseDown(e);
        }
        /// <inheritdoc />
        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Middle && mainCameraController != null && !resourcesReleased)
            {
                var pos = Map2Pixel(e.GetPosition(this));
                InteractionController.OnMouseMiddleButtonUp(pos);
                ReleaseCaptureIfIdle();
                UpdateIdleCursor(pos);
                e.Handled = true;
            }
            base.OnMouseUp(e);
        }
        /// <inheritdoc />
        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            if (resourcesReleased || !interactionOptions.EnableMouseWheelZoom) return;
            if (Focusable && !IsKeyboardFocused)
                Focus();
            pendingInitialCameraFit = false;
            InteractionController?.OnMouseWheel(e.Delta);
            e.Handled = true;
            SyncCameraNotifications();
            RequestRender();
        }
        /// <inheritdoc />
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (mainCameraController == null || resourcesReleased) return;
            var pos = Map2Pixel(e.GetPosition(this));
            if (compassDragActive)
            {
                var delta = pos - lastCompassDragPosition;
                InteractionController.RotateFromNavigationCompass((float)delta.X, (float)delta.Y);
                lastCompassDragPosition = pos;
                e.Handled = true;
                SyncCameraNotifications();
                RequestRender();
                return;
            }

            if (leftClickStart is Point start && (e.GetPosition(this) - start).Length > 4.0)
                leftClickMoved = true;
            var wasDragging = InteractionController.IsDragging;
            InteractionController.OnMouseMove(pos);
            if (wasDragging)
            {
                SyncCameraNotifications();
                RequestRender();
                return;
            }

            UpdateIdleCursor(pos);
        }

        /// <inheritdoc />
        protected override void OnMouseLeave(MouseEventArgs e)
        {
            if (!compassDragActive && (InteractionController == null || !InteractionController.IsDragging))
                ClearInteractionCursor();
            base.OnMouseLeave(e);
        }

        private void UpdateIdleCursor(Point pixelPos)
        {
            if (compassDragActive || (InteractionController != null && InteractionController.IsDragging))
                return;

            if (interactionOptions.EnableViewportDoubleClickEnter &&
                activeLayout != null && enteredViewport == null &&
                TryGetViewportAt(pixelPos, out _, out _))
            {
                ApplyInteractionCursor(Cursors.Hand);
                return;
            }

            if (interactionOptions.EnableNavigationCompassDrag &&
                activeLayout == null && enteredViewport == null && compassScene != null &&
                TryGetCompassBounds(out var compassBounds) &&
                compassBounds.Contains((float)pixelPos.X, (float)pixelPos.Y))
            {
                ApplyInteractionCursor(Cursors.Hand);
                return;
            }

            ClearInteractionCursor();
        }

        private void ApplyInteractionCursor(Cursor cursor)
        {
            if (!interactionCursorActive)
            {
                savedCursorLocalValue = ReadLocalValue(CursorProperty);
                interactionCursorActive = true;
            }
            if (!ReferenceEquals(Cursor, cursor))
                Cursor = cursor;
        }

        private void ClearInteractionCursor()
        {
            if (!interactionCursorActive)
                return;
            interactionCursorActive = false;
            var previous = savedCursorLocalValue;
            savedCursorLocalValue = DependencyProperty.UnsetValue;
            if (ReferenceEquals(previous, DependencyProperty.UnsetValue))
                ClearValue(CursorProperty);
            else
                Cursor = previous as Cursor;
        }

        private void CancelInteractionDrag()
        {
            compassDragActive = false;
            leftClickStart = null;
            leftClickMoved = false;
            InteractionController?.CancelDrag();
            ClearInteractionCursor();
        }

        private void ReleaseCaptureIfIdle()
        {
            if (!compassDragActive && (InteractionController == null || !InteractionController.IsDragging) && IsMouseCaptured)
                ReleaseMouseCapture();
        }

        /// <inheritdoc />
        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            CancelInteractionDrag();
            base.OnLostMouseCapture(e);
        }
    }
}
