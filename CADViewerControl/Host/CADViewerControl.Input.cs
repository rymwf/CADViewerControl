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
        protected override void OnDrop(DragEventArgs e)
        {
            if (e.Data?.GetDataPresent(DataFormats.FileDrop) != true)
                return;

            if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files &&
                !string.IsNullOrWhiteSpace(files[0]))
            {
                var fileName = files[0];
                if (fileName.EndsWith(".dxf", StringComparison.OrdinalIgnoreCase))
                    _ = LoadDxfAsync(fileName);
                else
                    Trace.WriteLine($"Ignoring dropped non-DXF file: {fileName}");
            }
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.Escape && enteredViewport != null)
            {
                ExitViewport();
                e.Handled = true;
            }
        }
        protected override void OnKeyUp(KeyEventArgs e)
        {
            if (activeLayout == null || enteredViewport != null)
            {
                if (e.Key == Key.Space)
                    pendingInitialCameraFit = false;
                InteractionController?.OnKeyUp(e);
            }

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

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (mainCameraController == null || resourcesReleased) return;
            if (Focusable && !IsKeyboardFocused)
                Focus();
            var pos = Map2Pixel(e.GetPosition(this));
            if (activeLayout != null && enteredViewport == null && e.ClickCount >= 2 &&
                TryGetViewportAt(pos, out var targetViewport, out _))
            {
                EnterViewport(targetViewport);
                e.Handled = true;
                return;
            }

            if (activeLayout == null && enteredViewport == null && compassScene != null && TryGetCompassBounds(out var compassBounds) &&
                compassBounds.Contains((float)pos.X, (float)pos.Y))
            {
                pendingInitialCameraFit = false;
                compassDragActive = true;
                lastCompassDragPosition = pos;
                leftClickStart = null;
                leftClickMoved = false;
                CaptureMouse();
                e.Handled = true;
                return;
            }

            leftClickStart = e.GetPosition(this);
            leftClickMoved = false;
            if (!InteractionCamera.IsOrtho)
            {
                pendingInitialCameraFit = false;
                InteractionController.OnMouseLeftButtonDown(pos);
                CaptureMouse();
            }
        }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (mainCameraController == null || resourcesReleased) return;

            if (compassDragActive)
            {
                compassDragActive = false;
                if (IsMouseCaptured)
                    ReleaseMouseCapture();
                e.Handled = true;
                return;
            }

            var position = e.GetPosition(this);
            var pos = Map2Pixel(e.GetPosition(this));
            InteractionController.OnMouseLeftButtonUp(pos);
            ReleaseCaptureIfIdle();
            if (leftClickStart is Point start && !leftClickMoved && (position - start).Length <= 4.0)
                PickEntityAtPixel(pos);
            leftClickStart = null;
            leftClickMoved = false;
        }
        protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
        {
            if (mainCameraController == null || resourcesReleased) return;
            if (Focusable && !IsKeyboardFocused)
                Focus();
            pendingInitialCameraFit = false;
            var pos = Map2Pixel(e.GetPosition(this));
            InteractionController.OnMouseRightButtonDown(pos);
            CaptureMouse();
            e.Handled = true;
        }
        protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
        {
            if (mainCameraController == null || resourcesReleased) return;
            var pos = Map2Pixel(e.GetPosition(this));
            InteractionController.OnMouseRightButtonUp(pos);
            ReleaseCaptureIfIdle();
            e.Handled = true;
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Middle && mainCameraController != null && !resourcesReleased)
            {
                if (Focusable && !IsKeyboardFocused)
                    Focus();
                pendingInitialCameraFit = false;
                var pos = Map2Pixel(e.GetPosition(this));
                InteractionController.OnMouseMiddleButtonDown(pos);
                CaptureMouse();
                e.Handled = true;
            }
            base.OnMouseDown(e);
        }
        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Middle && mainCameraController != null && !resourcesReleased)
            {
                var pos = Map2Pixel(e.GetPosition(this));
                InteractionController.OnMouseMiddleButtonUp(pos);
                ReleaseCaptureIfIdle();
                e.Handled = true;
            }
            base.OnMouseUp(e);
        }
        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            if (resourcesReleased) return;
            if (Focusable && !IsKeyboardFocused)
                Focus();
            pendingInitialCameraFit = false;
            InteractionController?.OnMouseWheel(e.Delta);
            e.Handled = true;
            RequestRender();
        }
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
                RequestRender();
                return;
            }

            if (leftClickStart is Point start && (e.GetPosition(this) - start).Length > 4.0)
                leftClickMoved = true;
            var wasDragging = InteractionController.IsDragging;
            InteractionController.OnMouseMove(pos);
            if (wasDragging)
                RequestRender();
        }

        private void CancelInteractionDrag()
        {
            compassDragActive = false;
            leftClickStart = null;
            leftClickMoved = false;
            InteractionController?.CancelDrag();
        }

        private void ReleaseCaptureIfIdle()
        {
            if (!compassDragActive && (InteractionController == null || !InteractionController.IsDragging) && IsMouseCaptured)
                ReleaseMouseCapture();
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            CancelInteractionDrag();
            base.OnLostMouseCapture(e);
        }
    }
}
