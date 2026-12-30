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
        /// <summary>Enables and thaws all model-space layers and synchronizes loaded layouts.</summary>
        public void ShowAllLayers()
        {
            VerifyDispatcherAccess();
            foreach (var layer in testScene.Layers)
            {
                layer.Enable = true;
                layer.Frozen = false;
            }
            SyncLayoutLayerVisibility();
            ClearSelectionIfHidden();
            LayerVisibilityChanged?.Invoke(this, EventArgs.Empty);
            RequestRender();
        }
        /// <summary>Turns off all model-space layers and synchronizes loaded layouts.</summary>
        public void HideAllLayers()
        {
            VerifyDispatcherAccess();
            foreach (var layer in testScene.Layers)
                layer.Enable = false;
            SyncLayoutLayerVisibility();
            ClearSelectionIfHidden();
            LayerVisibilityChanged?.Invoke(this, EventArgs.Empty);
            RequestRender();
        }
        /// <summary>Returns an immutable snapshot of layers in the active layout or model space (including viewport-freeze state when inside a paper-space viewport).</summary>
        public IReadOnlyList<ViewerLayerInfo> GetLayers()
        {
            VerifyDispatcherAccess();
            var scene = GetActiveEntityScene();
            var result = new ViewerLayerInfo[scene.Layers.Count];
            for (var i = 0; i < scene.Layers.Count; i++)
                result[i] = ToViewerLayerInfo(scene.Layers[i]);
            return Array.AsReadOnly(result);
        }

        /// <summary>Looks up a layer snapshot by name (case-insensitive) in the active layout or model space.</summary>
        public bool TryGetLayer(string name, out ViewerLayerInfo? layer)
        {
            VerifyDispatcherAccess();
            if (string.IsNullOrEmpty(name))
            {
                layer = null;
                return false;
            }
            var found = GetActiveEntityScene().GetLayer(name);
            if (found == null)
            {
                layer = null;
                return false;
            }
            layer = ToViewerLayerInfo(found);
            return true;
        }

        private ViewerLayerInfo ToViewerLayerInfo(Layer layer)
        {
            var frozenInViewport = enteredViewport != null &&
                enteredViewport.Data.FrozenLayers.Any(vpLayer =>
                    string.Equals(vpLayer, layer.Name, StringComparison.OrdinalIgnoreCase));
            var c = layer.Color;
            var color = System.Windows.Media.Color.FromArgb(
                (byte)((c >> 24) & 0xFFu),
                (byte)(c & 0xFFu),
                (byte)((c >> 8) & 0xFFu),
                (byte)((c >> 16) & 0xFFu));
            var isVisible = layer.Enable && !layer.Frozen && !frozenInViewport;
            return new ViewerLayerInfo(layer.Name, layer.Enable, layer.Frozen, isVisible, color, frozenInViewport);
        }

        /// <summary>Sets a layer's visibility in the document/active space and returns false if no matching layer exists.</summary>
        public bool TrySetLayerVisibility(string name, bool isVisible)
        {
            VerifyDispatcherAccess();
            if (string.IsNullOrEmpty(name))
                return false;
            var scene = GetActiveEntityScene();
            if (scene.GetLayer(name) == null && testScene.GetLayer(name) == null)
                return false;
            return SetActiveLayoutLayerVisibility(name, isVisible);
        }

        /// <summary>Sets a layer's document-wide frozen state and returns false if no matching layer exists.</summary>
        public bool TrySetLayerFrozen(string name, bool isFrozen)
        {
            VerifyDispatcherAccess();
            if (string.IsNullOrEmpty(name))
                return false;
            var layer = testScene.GetLayer(name);
            if (layer == null)
                return false;
            SetLayerFrozen(name, isFrozen);
            return true;
        }

        /// <summary>Returns the number of layers in the active layout or model space.</summary>
        public int GetLayerCount()
        {
            VerifyDispatcherAccess();
            return GetActiveEntityScene().Layers.Count;
        }

        /// <summary>Returns the layer name at the specified zero-based index in the active space, or null when out of range.</summary>
        [Obsolete("Use GetLayers() or TryGetLayer(string, out ViewerLayerInfo?) instead.")]
        public string GetLayerName(int index)
        {
            VerifyDispatcherAccess();
            var layers = GetActiveEntityScene().Layers;
            if (index >= layers.Count || index < 0)
                return null!;
            return layers[index].Name;
        }

        /// <summary>Sets the visibility of the named model-space layer (case-insensitive), thawing it when shown.</summary>
        public void SetLayerVisibility(string name, bool isVisible)
        {
            VerifyDispatcherAccess();
            var changed = SetLayerStateInScene(testScene, name, isVisible, thawWhenVisible: true);
            SyncLayoutLayerVisibility();
            ClearSelectionIfHidden();
            if (changed && glReady && rendererContext != null)
                RebuildLayoutDrawCaches();
            LayerVisibilityChanged?.Invoke(this, EventArgs.Empty);
            RequestRender();
        }

        private bool SetLayerStateInScene(SceneType scene, string name, bool isVisible, bool thawWhenVisible)
        {
            var layer = scene.GetLayer(name);
            if (layer == null)
                return false;
            var changed = layer.Enable != isVisible || isVisible && thawWhenVisible && layer.Frozen;
            layer.Enable = isVisible;
            if (isVisible && thawWhenVisible)
                layer.Frozen = false;
            if (changed && !ReferenceEquals(scene, testScene))
                scene.RebuildSpatialIndex();
            return changed;
        }

        private bool RebuildRenderScenesForData(SceneType data)
        {
            var found = false;
            if (testRenderScene != null && ReferenceEquals(testRenderScene.Data, data))
            {
                testRenderScene.RebuildDrawBatches();
                found = true;
            }
            foreach (var layout in loadedLayouts)
            {
                if (ReferenceEquals(layout.PaperRenderScene.Data, data))
                {
                    layout.PaperRenderScene.RebuildDrawBatches();
                    found = true;
                }
                if (layout.PaperSheetRenderScene != null && ReferenceEquals(layout.PaperSheetRenderScene.Data, data))
                {
                    layout.PaperSheetRenderScene.RebuildDrawBatches();
                    found = true;
                }
                if (ReferenceEquals(layout.BorderRenderScene.Data, data))
                {
                    layout.BorderRenderScene.RebuildDrawBatches();
                    found = true;
                }
            }
            return found;
        }

        private void RebuildLayoutDrawCaches()
        {
            if (rendererContext == null)
                return;
            MakeControlContextCurrent();
            foreach (var layout in loadedLayouts)
            {
                layout.PaperRenderScene.RebuildDrawBatches();
                layout.BorderRenderScene.RebuildDrawBatches();
                layout.PaperSheetRenderScene?.RebuildDrawBatches();
            }
        }

        /// <summary>Returns whether the named layer is visible (enabled, not frozen, and not frozen in the entered viewport), or false if not found.</summary>
        public bool GetLayerVisibility(string name)
        {
            VerifyDispatcherAccess();
            var layer = GetActiveEntityScene().GetLayer(name);
            if (layer == null || !layer.Enable || layer.Frozen)
                return false;
            return enteredViewport == null || !IsLayerFrozenInEnteredViewport(name);
        }

        /// <summary>Returns whether the named layer is frozen document-wide or in the entered viewport, or false if not found.</summary>
        public bool GetLayerFrozen(string name)
        {
            VerifyDispatcherAccess();
            var layer = GetActiveEntityScene().GetLayer(name);
            if (layer == null)
                return false;
            return layer.Frozen || IsLayerFrozenInEnteredViewport(name);
        }

        private bool IsLayerFrozenInEnteredViewport(string name) =>
            enteredViewport != null &&
            enteredViewport.Data.FrozenLayers.Any(vpLayer =>
                string.Equals(vpLayer, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>Sets the frozen state of the named layer (case-insensitive).</summary>
        public void SetLayerFrozen(string name, bool isFrozen)
        {
            VerifyDispatcherAccess();
            var layer = testScene.GetLayer(name);
            if (layer == null)
                return;
            var changed = layer.Frozen != isFrozen;
            layer.Frozen = isFrozen;
            SyncLayoutLayerVisibility();
            if (changed && glReady && rendererContext != null)
                RebuildLayoutDrawCaches();
            ClearSelectionIfHidden();
            LayerVisibilityChanged?.Invoke(this, EventArgs.Empty);
            RequestRender();
        }

        /// <summary>Toggles orthographic and perspective projection (same as Space key).</summary>
        public void ToggleProjection()
        {
            VerifyDispatcherAccess();
            if (activeLayout != null && enteredViewport == null)
                return;
            pendingInitialCameraFit = false;
            InteractionController?.ToggleProjection();
            SyncCameraNotifications();
            RequestRender();
        }
        /// <summary>Resets the active camera to its initial view state.</summary>
        public void ResetView()
        {
            VerifyDispatcherAccess();
            pendingInitialCameraFit = false;
            InteractionController?.Reset();
            SyncCameraNotifications();
            RequestRender();
        }
        /// <summary>Centers and fits visible drawing extents into the active camera (or resets paper space).</summary>
        public void CenterAndFitContent()
        {
            VerifyDispatcherAccess();
            pendingInitialCameraFit = false;
            if (enteredViewport != null && enteredViewportCamera != null)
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

            if (activeLayout == null)
            {
                CenterAndFitBounds(testScene.ComputeVisibleAABB());
                return;
            }

            InteractionController?.Reset();
            SyncCameraNotifications();
            RequestRender();
        }
        /// <summary>Centers and fits the visible bounds of the named layer into the active camera.</summary>
        public void CenterAndFitLayer(string name)
        {
            VerifyDispatcherAccess();
            var layer = testScene.GetLayer(name);
            if (layer == null) return;

            pendingInitialCameraFit = false;
            if (enteredViewport != null)
            {
                ApplyViewportFrozenLayers(enteredViewport);
                try
                {
                    CenterAndFitBounds(testScene.ComputeVisibleLayerAABB(layer));
                }
                finally
                {
                    RestoreViewportFrozenLayers(enteredViewport);
                }
                return;
            }

            CenterAndFitBounds(testScene.ComputeVisibleLayerAABB(layer));
        }

        /// <summary>Returns a snapshot of top-level model-space entities for UI listing.</summary>
        internal IReadOnlyList<ViewerEntitySummary> GetEntitySummaries(SceneType? requestedScene = null)
        {
            VerifyDispatcherAccess();
            var scene = requestedScene ?? (activeLayout != null && enteredViewport == null ? activeLayout.PaperRenderScene.Data : testScene);
            var summaries = new List<ViewerEntitySummary>(scene.EntityMappings.Count);
            foreach (var mapping in scene.EntityMappings.Values.OrderBy(m => m.Id))
            {
                summaries.Add(new ViewerEntitySummary
                {
                    Id = mapping.Id,
                    Handle = mapping.Handle,
                    EntityType = mapping.EntityType,
                    LayerName = mapping.LayerName,
                    HasGeometry = mapping.GeometryRanges.Count > 0 && mapping.AABB.IsValid
                });
            }

            return summaries;
        }

        /// <summary>Returns an immutable property snapshot for an entity, or null for an unknown id.</summary>
        public ViewerEntityDetails? GetEntityDetails(int entityId)
        {
            VerifyDispatcherAccess();
            var scene = ResolveEntitySceneForId(entityId);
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

        /// <summary>Selects a loaded entity and raises <see cref="SelectionChanged"/> when it changes.</summary>
        public bool SelectEntity(int entityId)
        {
            VerifyDispatcherAccess();
            var targetScene = ResolveEntitySceneForId(entityId);
            var details = ReferenceEquals(targetScene, testScene)
                ? GetEntityDetails(entityId)
                : GetEntityDetailsFromScene(targetScene, entityId);
            if (details == null)
                return false;

            bool visible;
            if (enteredViewport != null)
            {
                ApplyViewportFrozenLayers(enteredViewport);
                try
                {
                    visible = IsEntityVisible(targetScene, entityId);
                }
                finally
                {
                    RestoreViewportFrozenLayers(enteredViewport);
                }
            }
            else
            {
                visible = IsEntityVisible(targetScene, entityId);
            }

            if (!visible)
                return false;

            SetSelectedEntity(entityId, targetScene);
            return true;
        }

        /// <summary>Clears the current entity selection.</summary>
        public void ClearEntitySelection()
        {
            VerifyDispatcherAccess();
            SetSelectedEntity(null);
        }

        /// <summary>
        /// Centers the camera on the entity AABB (same ortho fit as layers).
        /// Returns false when the id is unknown or the entity has no valid bounds.
        /// </summary>
        public bool CenterAndFitEntity(int entityId)
        {
            VerifyDispatcherAccess();
            var targetScene = ResolveEntitySceneForId(entityId);
            if (!targetScene.TryGetSceneEntity(entityId, out var entity) || entity == null)
                return false;
            if (!entity.AABB.IsValid)
                return false;

            pendingInitialCameraFit = false;
            var camera = ReferenceEquals(targetScene, testScene) ? InteractionCamera : activeLayout!.PaperCamera;
            var controller = ReferenceEquals(targetScene, testScene) ? InteractionController : activeLayout!.PaperController;
            var moveSpeed = CameraFitter.FitBounds(camera, entity.AABB, preserveOrientation: true);
            controller.MoveSpeed3D = moveSpeed;
            SyncCameraNotifications();
            RequestRender();
            return true;
        }

        /// <summary>Returns the entity visibility flag, or false when the id is unknown.</summary>
        public bool GetEntityVisibility(int entityId)
        {
            VerifyDispatcherAccess();
            var targetScene = ResolveEntitySceneForId(entityId);
            if (!targetScene.TryGetSceneEntity(entityId, out var entity) || entity == null)
                return false;
            return entity.Visible;
        }

        /// <summary>
        /// Shows or hides a top-level entity's meshes and rebuilds draw batches.
        /// Returns false when the id is unknown or the entity has no meshes.
        /// </summary>
        public bool SetEntityVisibility(int entityId, bool isVisible)
        {
            VerifyDispatcherAccess();
            var targetScene = ResolveEntitySceneForId(entityId);
            if (!targetScene.TryGetSceneEntity(entityId, out var entity) || entity == null)
                return false;
            var hasGeometry = targetScene.SetEntityVisibility(entityId, isVisible);
            if (!isVisible && ReferenceEquals(selectedEntityScene, targetScene) && selectedEntity?.Id == entityId)
                SetSelectedEntity(null, targetScene);
            if (hasGeometry && glReady && rendererContext != null)
            {
                MakeControlContextCurrent();
                RebuildRenderScenesForData(targetScene);
            }
            RequestRender();
            return hasGeometry;
        }

        private SceneType ResolveEntitySceneForId(int entityId)
        {
            if (activeLayout != null && enteredViewport == null &&
                activeLayout.PaperRenderScene.Data.TryGetSceneEntity(entityId, out _) &&
                (!testScene.TryGetSceneEntity(entityId, out _) || selectedEntityScene == activeLayout.PaperRenderScene.Data))
                return activeLayout.PaperRenderScene.Data;
            return testScene;
        }

        /// <summary>Sets a layer's visibility using the document/active-layout layer scope.</summary>
        public bool SetActiveLayoutLayerVisibility(string name, bool isVisible)
        {
            VerifyDispatcherAccess();
            var scene = GetActiveEntityScene();
            if (ReferenceEquals(scene, testScene))
            {
                SetLayerVisibility(name, isVisible);
                return scene.GetLayer(name) != null;
            }
            if (testScene.GetLayer(name) != null)
            {
                // Layer enable/freeze is document-wide; route through the model scene so all
                // loaded layouts and viewport frozen-layer baselines stay synchronized.
                SetLayerVisibility(name, isVisible);
                return true;
            }
            var changed = SetLayerStateInScene(scene, name, isVisible, thawWhenVisible: true);
            if (changed && glReady && rendererContext != null)
                RebuildLayoutDrawCaches();
            if (changed)
            {
                ClearSelectionIfHidden();
                LayerVisibilityChanged?.Invoke(this, EventArgs.Empty);
                RequestRender();
            }
            return changed;
        }

        /// <summary>Returns immutable summaries for top-level entities in the active layout or model space.</summary>
        public IReadOnlyList<ViewerEntitySummary> GetActiveLayoutEntitySummaries()
        {
            VerifyDispatcherAccess();
            var scene = GetActiveEntityScene();
            return scene.EntityMappings.Values.OrderBy(entity => entity.Id)
                .Select(entity => new ViewerEntitySummary
                {
                    Id = entity.Id,
                    Handle = entity.Handle,
                    EntityType = entity.EntityType,
                    LayerName = entity.LayerName,
                    HasGeometry = entity.GeometryRanges.Count > 0 && entity.AABB.IsValid
                })
                .ToArray();
        }

        /// <summary>Returns immutable summaries for top-level entities in the active layout or model space.</summary>
        public IReadOnlyList<ViewerEntitySummary> GetEntitySummaries() => GetActiveLayoutEntitySummaries();

        /// <summary>Returns immutable property details for an entity in the active layout or model space, or null if not found.</summary>
        public ViewerEntityDetails? GetActiveLayoutEntityDetails(int entityId)
        {
            VerifyDispatcherAccess();
            return GetEntityDetailsFromScene(GetActiveEntityScene(), entityId);
        }

        /// <summary>Selects a visible entity in the active layout or model space.</summary>
        public bool SelectActiveLayoutEntity(int entityId)
        {
            VerifyDispatcherAccess();
            var scene = GetActiveEntityScene();
            if (!scene.TryGetSceneEntity(entityId, out _) || !IsEntityVisible(scene, entityId))
                return false;
            SetSelectedEntity(entityId, scene);
            return true;
        }

        /// <summary>Centers and fits an entity in the active layout or model space into the active camera.</summary>
        public bool CenterAndFitActiveLayoutEntity(int entityId)
        {
            VerifyDispatcherAccess();
            var scene = GetActiveEntityScene();
            if (!scene.TryGetSceneEntity(entityId, out var entity) || entity == null || !entity.AABB.IsValid)
                return false;
            var camera = ReferenceEquals(scene, testScene) ? InteractionCamera : activeLayout?.PaperCamera;
            var controller = ReferenceEquals(scene, testScene) ? InteractionController : activeLayout?.PaperController;
            if (camera == null || controller == null)
                return false;
            pendingInitialCameraFit = false;
            controller.MoveSpeed3D = CameraFitter.FitBounds(camera, entity.AABB, preserveOrientation: true);
            SyncCameraNotifications();
            RequestRender();
            return true;
        }

        /// <summary>Returns the visibility flag of an entity in the active layout or model space.</summary>
        public bool GetActiveLayoutEntityVisibility(int entityId)
        {
            VerifyDispatcherAccess();
            var scene = GetActiveEntityScene();
            return scene.TryGetSceneEntity(entityId, out var entity) && entity?.Visible == true;
        }

        /// <summary>Returns whether the named layer is visible in the active layout or model space.</summary>
        public bool GetActiveLayoutLayerVisibility(string name)
        {
            VerifyDispatcherAccess();
            var layer = GetActiveEntityScene().GetLayer(name);
            return layer != null && layer.Enable && !layer.Frozen;
        }

        /// <summary>Shows or hides an entity in the active layout or model space and rebuilds draw batches.</summary>
        public bool SetActiveLayoutEntityVisibility(int entityId, bool isVisible)
        {
            VerifyDispatcherAccess();
            var scene = GetActiveEntityScene();
            if (!scene.TryGetSceneEntity(entityId, out var entity) || entity == null)
                return false;
            var hasGeometry = scene.SetEntityVisibility(entityId, isVisible);
            if (!isVisible && ReferenceEquals(selectedEntityScene, scene) && selectedEntity?.Id == entityId)
                SetSelectedEntity(null, scene);
            if (hasGeometry && glReady && rendererContext != null)
            {
                MakeControlContextCurrent();
                RebuildRenderScenesForData(scene);
            }
            RequestRender();
            return hasGeometry;
        }

        private SceneType GetActiveEntityScene() => activeLayout != null && enteredViewport == null
            ? activeLayout.PaperRenderScene.Data
            : testScene;

        internal bool GetLayerVisibility(SceneType scene, string name)
        {
            VerifyDispatcherAccess();
            var layer = scene.GetLayer(name);
            return layer != null && layer.Enable && !layer.Frozen;
        }

        private void CenterAndFitBounds(AABB bounds)
        {
            VerifyDispatcherAccess();
            var camera = enteredViewportCamera ?? mainCamera;
            var controller = enteredViewportController ?? mainCameraController;
            if (!bounds.IsValid || camera == null)
                return;

            var moveSpeed = CameraFitter.FitBounds(camera, bounds, preserveOrientation: true);
            if (controller != null)
                controller.MoveSpeed3D = moveSpeed;
            SyncCameraNotifications();
            RequestRender();
        }
        /// <summary>Zooms the active camera in by one standard wheel increment.</summary>
        public void ZoomIn()
        {
            VerifyDispatcherAccess();
            InteractionController?.OnMouseWheel(120);
            SyncCameraNotifications();
            RequestRender();
        }
        /// <summary>Zooms the active camera out by one standard wheel increment.</summary>
        public void ZoomOut()
        {
            VerifyDispatcherAccess();
            InteractionController?.OnMouseWheel(-120);
            SyncCameraNotifications();
            RequestRender();
        }
        //public void GetLayerContent(string name)
        //{
        //    var layer = testScene.Layers.Find(x => x.Name == name);
        //    if (layer == null) return;
        //}
        //public void SetLayerContent(string name)
        //{
        //    var layer = testScene.Layers.Find(x => x.Name == name);
        //    if (layer == null) return;
        //}
        /// <summary>Removes the named layer and its geometry from the loaded scene without modifying the source DXF.</summary>
        public void RemoveLayer(string name)
        {
            VerifyDispatcherAccess();
            var layer = testScene.GetLayer(name);
            if (layer == null)
                return;

            if (selectedEntity != null && selectedEntityScene != null && selectedEntityScene != testScene &&
                selectedEntityScene.GetLayer(layer.Name) is { } selectedLayer &&
                selectedEntityScene.TryGetSceneEntity(selectedEntity.Id, out var selectedLayoutEntity) &&
                string.Equals(selectedLayoutEntity?.LayerName, selectedLayer.Name, StringComparison.OrdinalIgnoreCase))
                SetSelectedEntity(null, selectedEntityScene);

            testScene.RemoveLayer(layer);
            if (glReady && testRenderScene != null)
            {
                MakeControlContextCurrent();
                testRenderScene.RebuildDrawBatches();
                foreach (var layout in loadedLayouts)
                {
                    if (layout.PaperRenderScene.Data.GetLayer(name) is { } paperLayer)
                        layout.PaperRenderScene.Data.RemoveLayer(paperLayer);
                    if (layout.BorderRenderScene.Data.GetLayer(name) is { } borderLayer)
                        layout.BorderRenderScene.Data.RemoveLayer(borderLayer);
                    if (layout.PaperSheetRenderScene?.Data.GetLayer(name) is { } sheetLayer)
                        layout.PaperSheetRenderScene.Data.RemoveLayer(sheetLayer);
                    layout.PaperRenderScene.RebuildDrawBatches();
                    layout.BorderRenderScene.RebuildDrawBatches();
                    layout.PaperSheetRenderScene?.RebuildDrawBatches();
                }
            }
            if (selectedEntity != null)
            {
                var selectionScene = selectedEntityScene ?? testScene;
                if (!selectionScene.TryGetSceneEntity(selectedEntity.Id, out _) || !IsEntityVisible(selectionScene, selectedEntity.Id))
                {
                    SetSelectedEntity(null, selectionScene);
                }
                else
                {
                    selectedEntity = ReferenceEquals(selectionScene, testScene)
                        ? GetEntityDetails(selectedEntity.Id)
                        : GetEntityDetailsFromScene(selectionScene, selectedEntity.Id);
                    RebuildSelectionOverlay();
                }
            }
            SyncLayoutLayerVisibility();
            LayerVisibilityChanged?.Invoke(this, EventArgs.Empty);
            RequestRender();
        }

        /// <summary>Moves the active camera focus target to the specified world-space coordinates.</summary>
        public void MoveToPoint(float x, float y, float z) => MoveToPoint((double)x, (double)y, (double)z);

        /// <summary>Moves the active camera focus target to the specified double-precision world-space coordinates.</summary>
        public void MoveToPoint(double x, double y, double z)
        {
            VerifyDispatcherAccess();
            if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z))
                return;
            pendingInitialCameraFit = false;
            if (activeLayout == null || enteredViewport != null)
            {
                var origin = testScene.OriginOffset;
                x -= origin.X;
                y -= origin.Y;
                z -= origin.Z;
            }
            InteractionCamera.ParentTransform.Translation = ((float)x, (float)y, (float)z);
            InteractionCamera.LocalTransform.Translation = new Vector3(0f, 0f, InteractionCamera.LocalTransform.Translation.Z);
            SyncCameraNotifications();
            RequestRender();
        }
    }
}
