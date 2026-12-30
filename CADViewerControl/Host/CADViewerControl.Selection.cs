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
        private void PickEntityAtPixel(Point pixel)
        {
            if (!glReady)
            {
                SetSelectedEntity(null, activeLayout?.PaperRenderScene.Data ?? testScene);
                return;
            }

            var pixelTolerance = 6f * (float)Math.Max(dpiScale.DpiScaleX, 1.0);
            if (activeLayout != null && enteredViewport == null && activeLayout.PaperRenderScene.Data.SpatialIndex != null)
            {
                var paperCam = activeLayout.PaperCamera;
                paperCam.CreatePickRay((float)pixel.X, (float)pixel.Y, out var pOrigin, out var pDir);
                if (activeLayout.PaperRenderScene.Data.TryPickEntity(
                        OpenTkAdapter.FromOpenTk(pOrigin),
                        OpenTkAdapter.FromOpenTk(pDir),
                        distance => paperCam.OrthoScale * pixelTolerance,
                        out var paperEntityId,
                        allowSurfaceTrianglePick: false,
                        face3DEdges: StyleRenderPlan.From(VisualStyleCatalog.Get(VisualStyle.TwoDWireframe)).MeshEdgesFilter))
                {
                    SetSelectedEntity(paperEntityId, activeLayout.PaperRenderScene.Data);
                    return;
                }
            }

            if (testScene.SpatialIndex == null)
            {
                SetSelectedEntity(null, activeLayout?.PaperRenderScene.Data ?? testScene);
                return;
            }

            var camera = mainCamera;
            var cameraPixel = pixel;
            LoadedViewport? viewportForPick = null;
            var effectiveStyle = VisualStyle;
            if (enteredViewportCamera != null && enteredViewport != null)
            {
                camera = enteredViewportCamera;
                viewportForPick = enteredViewport;
                effectiveStyle = DxfViewportCamera.ToVisualStyle(enteredViewport.Data);
            }
            else if (activeLayout != null)
            {
                if (!TryGetViewportAt(pixel, out var layoutViewport, out cameraPixel))
                {
                    SetSelectedEntity(null, activeLayout.PaperRenderScene.Data);
                    return;
                }
                viewportForPick = layoutViewport;
                camera = layoutViewport.PreviewCamera;
                effectiveStyle = DxfViewportCamera.ToVisualStyle(layoutViewport.Data);
            }

            if (viewportForPick != null)
                ApplyViewportFrozenLayers(viewportForPick);
            try
            {
                if (testScene.HasInfiniteLines && testRenderScene != null)
                {
                    MakeControlContextCurrent();
                    camera.UploadToGPU();
                    testRenderScene.UpdateInfiniteLineGeometry(camera.Frustum);
                }

                camera.CreatePickRay((float)cameraPixel.X, (float)cameraPixel.Y, out var origin, out var direction);
                var minDist = camera.IsOrtho ? 0f : MathF.Max(camera.ZNear, 0f);
                var maxDist = camera.IsOrtho ? float.PositiveInfinity : camera.ZFar;
                var styleDesc = VisualStyleCatalog.Get(effectiveStyle);
                var allowSurfaceTriangles = styleDesc.FaceMode == FaceMode.Solid &&
                                            (styleDesc.ShowSurfaceMeshFill || styleDesc.ShowFace3DFill);
                var picked = testScene.TryPickEntity(
                    OpenTkAdapter.FromOpenTk(origin),
                    OpenTkAdapter.FromOpenTk(direction),
                    distance => camera.IsOrtho
                        ? camera.OrthoScale * pixelTolerance
                        : Math.Max(1e-6f, 2f * Math.Max(distance, 0f) * MathF.Tan(camera.Fovy * MathF.PI / 360f)
                            * pixelTolerance / Math.Max(camera.Height, 1)),
                    out var entityId,
                    minDistance: minDist,
                    maxDistance: maxDist,
                    allowSurfaceTrianglePick: allowSurfaceTriangles,
                    face3DEdges: StyleRenderPlan.From(styleDesc).MeshEdgesFilter);

                SetSelectedEntity(picked ? entityId : null, testScene);
            }
            finally
            {
                if (viewportForPick != null)
                    RestoreViewportFrozenLayers(viewportForPick);
            }
        }

        private void SetSelectedEntity(int? entityId, SceneType? scene = null)
        {
            var targetScene = scene ?? testScene;
            if (entityId == null && scene == null && selectedEntityScene != null)
                targetScene = selectedEntityScene;
            ViewerEntityDetails? current = null;
            if (entityId is int id)
            {
                current = ReferenceEquals(targetScene, testScene)
                    ? GetEntityDetails(id)
                    : GetEntityDetailsFromScene(targetScene, id);
            }
            if (current?.Id == selectedEntity?.Id &&
                (current == null || ReferenceEquals(selectedEntityScene, targetScene)))
                return;

            var previous = selectedEntity;
            selectedEntity = current;
            selectedEntityScene = current == null ? null : targetScene;
            SetValue(SelectedEntityPropertyKey, current);
            RebuildSelectionOverlay();
            SelectionChanged?.Invoke(this, new ViewerEntitySelectionChangedEventArgs(previous, current));
            RequestRender();
        }

        private static ViewerEntityDetails? GetEntityDetailsFromScene(SceneType scene, int entityId)
        {
            if (!scene.TryGetSceneEntity(entityId, out var entity) || entity == null)
                return null;
            var origin = scene.OriginOffset;
            var bounds = entity.AABB.IsValid
                ? new ViewerEntityBounds(
                    (float)(entity.AABB.Min.X + origin.X), (float)(entity.AABB.Min.Y + origin.Y), (float)(entity.AABB.Min.Z + origin.Z),
                    (float)(entity.AABB.Max.X + origin.X), (float)(entity.AABB.Max.Y + origin.Y), (float)(entity.AABB.Max.Z + origin.Z))
                : null;
            return new ViewerEntityDetails(
                entity.Id,
                entity.Handle,
                entity.EntityType,
                entity.LayerName,
                bounds,
                entity.Properties);
        }

        private void ClearSelectionIfHidden()
        {
            var targetScene = selectedEntityScene ?? testScene;
            if (selectedEntity == null || !IsEntityVisible(targetScene, selectedEntity.Id))
                SetSelectedEntity(null, targetScene);
        }

        private void RebuildSelectionOverlay()
        {
            if (!glReady || rendererContext == null)
                return;

            RenderScene? next = null;
            SceneType? data = null;
            var contextMadeCurrent = false;
            try
            {
                var targetScene = selectedEntityScene ?? testScene;
                if (selectedEntity != null &&
                    targetScene.TryGetSceneEntity(selectedEntity.Id, out var sceneEntity) &&
                    sceneEntity != null &&
                    sceneEntity.AABB.IsValid &&
                    IsEntityVisible(targetScene, selectedEntity.Id))
                {
                    var localBounds = new ViewerEntityBounds(
                        sceneEntity.AABB.Min.X, sceneEntity.AABB.Min.Y, sceneEntity.AABB.Min.Z,
                        sceneEntity.AABB.Max.X, sceneEntity.AABB.Max.Y, sceneEntity.AABB.Max.Z);
                    if (HasFiniteBounds(localBounds))
                    {
                        MakeControlContextCurrent();
                        contextMadeCurrent = true;
                        var minHalfExtent = ComputeSelectionPointHalfExtent();
                        data = CreateSelectionOutline(localBounds, minHalfExtent);
                        next = rendererContext.UploadScene(data);
                        data = null;
                    }
                }
            }
            catch (Exception exception)
            {
                next?.Dispose();
                data?.Dispose();
                LogDiagnostic(ViewerLogLevel.Error, "Selection", $"Failed to update the selection outline: {exception.Message}", exception);
            }

            var previous = selectionRenderScene;
            selectionRenderScene = next;
            if (previous == null)
                return;

            try
            {
                if (!contextMadeCurrent)
                    MakeControlContextCurrent();
                previous.Dispose();
            }
            catch (Exception exception)
            {
                LogDiagnostic(ViewerLogLevel.Error, "Selection", $"Failed to release the previous selection outline: {exception.Message}", exception);
            }
        }

        private bool IsEntityVisible(int entityId) => IsEntityVisible(testScene, entityId);

        private static bool IsEntityVisible(SceneType scene, int entityId)
        {
            if (!scene.TryGetSceneEntity(entityId, out var entity) || entity == null)
                return false;
            return scene.HasVisibleGeometry(entity);
        }

        private float ComputeSelectionPointHalfExtent()
        {
            var cam = InteractionCamera;
            var pixelSize = 8f * (float)Math.Max(dpiScale.DpiScaleX, 1.0);
            if (cam.IsOrtho)
                return MathF.Max(cam.OrthoScale * pixelSize, 1e-3f);
            var dist = MathF.Max(cam.LocalTransform.Translation.Z, MathF.Max(cam.ZNear, 1e-3f));
            var tanHalfY = MathF.Tan(Common.Deg2Rad(Math.Clamp(cam.Fovy, 1f, 179f)) * 0.5f);
            return MathF.Max(2f * dist * tanHalfY * pixelSize / Math.Max(cam.Height, 1), 1e-3f);
        }

        private static bool HasFiniteBounds(ViewerEntityBounds bounds) =>
            float.IsFinite(bounds.MinX) && float.IsFinite(bounds.MinY) && float.IsFinite(bounds.MinZ) &&
            float.IsFinite(bounds.MaxX) && float.IsFinite(bounds.MaxY) && float.IsFinite(bounds.MaxZ);

        internal static SceneType CreateSelectionOutline(ViewerEntityBounds bounds, float minHalfExtent = 0.5f)
        {
            var minimum = new Vec3(bounds.MinX, bounds.MinY, bounds.MinZ);
            var maximum = new Vec3(bounds.MaxX, bounds.MaxY, bounds.MaxZ);
            if (MathF.Abs(maximum.X - minimum.X) <= 1e-6f &&
                MathF.Abs(maximum.Y - minimum.Y) <= 1e-6f &&
                MathF.Abs(maximum.Z - minimum.Z) <= 1e-6f)
            {
                var pad = MathF.Max(minHalfExtent, 1e-4f);
                minimum = new Vec3(minimum.X - pad, minimum.Y - pad, minimum.Z - pad);
                maximum = new Vec3(maximum.X + pad, maximum.Y + pad, maximum.Z + pad);
            }
            var corners = new[]
            {
                new Vec3(minimum.X, minimum.Y, minimum.Z),
                new Vec3(maximum.X, minimum.Y, minimum.Z),
                new Vec3(maximum.X, maximum.Y, minimum.Z),
                new Vec3(minimum.X, maximum.Y, minimum.Z),
                new Vec3(minimum.X, minimum.Y, maximum.Z),
                new Vec3(maximum.X, minimum.Y, maximum.Z),
                new Vec3(maximum.X, maximum.Y, maximum.Z),
                new Vec3(minimum.X, maximum.Y, maximum.Z)
            };
            var edges = new (int Start, int End)[]
            {
                (0, 1), (1, 2), (2, 3), (3, 0),
                (4, 5), (5, 6), (6, 7), (7, 4),
                (0, 4), (1, 5), (2, 6), (3, 7)
            };
            var outline = new SceneType();
            foreach (var (start, end) in edges)
            {
                SceneType.BuildLine(outline, corners[start], corners[end], new Vec3(1f, 0.82f, 0.12f));
                var instance = outline.InstanceAttributes[^1];
                instance.LineWidth = 2.5f;
                outline.InstanceAttributes[^1] = instance;
            }
            outline.UpdateAABB();
            return outline;
        }
    }
}
