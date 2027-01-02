// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Drawing;
using OpenTK.Mathematics;
using CadViewer3D.Load;
using CadViewer3D.Mathematics;
using CadViewer3D.Render;
using CadViewer3D.Scene;

namespace CadViewer3D.Camera
{
    internal static class DxfViewportCamera
    {
        internal static float ConfigureActiveViewport(
            Camera camera,
            DxfActiveViewportData viewport,
            AABB sceneBounds,
            int width,
            int height)
        {
            var safeWidth = Math.Max(width, 1);
            var safeHeight = Math.Max(height, 1);
            var adapted = new DxfViewportData(
                CenterX: 0f,
                CenterY: 0f,
                Width: safeWidth,
                Height: safeHeight,
                ViewCenterX: viewport.ViewCenterX,
                ViewCenterY: viewport.ViewCenterY,
                ViewHeight: viewport.ViewHeight,
                TargetX: viewport.TargetX,
                TargetY: viewport.TargetY,
                TargetZ: viewport.TargetZ,
                DirectionX: viewport.DirectionX,
                DirectionY: viewport.DirectionY,
                DirectionZ: viewport.DirectionZ,
                TwistAngle: viewport.TwistAngle,
                LensLength: viewport.LensLength,
                IsPerspective: viewport.IsPerspective,
                IsClipped: false,
                RenderMode: viewport.RenderMode,
                FrozenLayers: EmptyFrozenLayers,
                Grid: default,
                VisualStyle: viewport.VisualStyle);
            Configure(camera, adapted, safeWidth, safeHeight);
            return CameraFitter.ConfigureClipPlanesForBounds(camera, sceneBounds);
        }

        private static readonly IReadOnlySet<string> EmptyFrozenLayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        internal static void Configure(
            Camera camera,
            DxfViewportData viewport,
            int width,
            int height)
        {
            var view = CreateView(viewport);
            var direction = Vector3.Normalize(view.Eye - view.Target);
            var right = Vector3.Normalize(Vector3.Cross(view.Up, direction));
            var up = Vector3.Normalize(Vector3.Cross(direction, right));
            var rotation = Quaternion.FromMatrix(new Matrix3(
                right.X, up.X, direction.X,
                right.Y, up.Y, direction.Y,
                right.Z, up.Z, direction.Z));

            camera.ParentTransform = new Transform
            {
                Scale = Vector3.One,
                Rotation = rotation,
                Translation = view.Target
            };
            camera.LocalTransform = Transform.Identity;
            camera.LocalTransform.Translation = (0f, 0f, (view.Eye - view.Target).Length);
            camera.Width = Math.Max(width, 1);
            camera.Height = Math.Max(height, 1);
            camera.IsOrtho = !viewport.IsPerspective;
            camera.OrthoScale = Math.Max(viewport.ViewHeight / camera.Height, 1e-6f);
            camera.Fovy = view.FieldOfViewDegrees;
            camera.ZNear = 0.01f;
            camera.ZFar = 1_000_000f;
        }

        internal static DxfView CreateView(DxfViewportData viewport)
        {
            var direction = new Vector3(viewport.DirectionX, viewport.DirectionY, viewport.DirectionZ);
            if (!IsFinite(direction) || direction.LengthSquared < 1e-12f)
                direction = Vector3.UnitZ;
            direction = Vector3.Normalize(direction);

            var referenceUp = Math.Abs(Vector3.Dot(direction, Vector3.UnitZ)) > 0.999f
                ? Vector3.UnitY
                : Vector3.UnitZ;
            var right = Vector3.Normalize(Vector3.Cross(referenceUp, direction));
            var up = Vector3.Normalize(Vector3.Cross(direction, right));
            var twist = Quaternion.FromAxisAngle(direction, viewport.TwistAngle);
            right = Vector3.Transform(right, twist);
            up = Vector3.Transform(up, twist);

            var target = new Vector3(viewport.TargetX, viewport.TargetY, viewport.TargetZ) +
                         right * viewport.ViewCenterX + up * viewport.ViewCenterY;
            var safeViewHeight = float.IsFinite(viewport.ViewHeight) && viewport.ViewHeight > 0f
                ? viewport.ViewHeight
                : 1f;
            float fieldOfView;
            float eyeDistance;
            if (viewport.IsPerspective)
            {
                // AutoCAD DXF group 42 (LensLength) uses a 35mm full-frame 24mm vertical film gate:
                // FOV_y = 2 * atan(12 / lensLength).
                var lensLength = float.IsFinite(viewport.LensLength) && viewport.LensLength > 0f
                    ? viewport.LensLength
                    : 50f;
                fieldOfView = Math.Clamp(2f * MathF.Atan(12f / lensLength) * 180f / MathF.PI, 1f, 179f);
                var tanHalfY = MathF.Tan(Common.Deg2Rad(fieldOfView) * 0.5f);
                eyeDistance = Math.Max(safeViewHeight / (2f * tanHalfY), 1e-3f);
            }
            else
            {
                fieldOfView = 60f;
                eyeDistance = Math.Max(safeViewHeight * 10f, 1000f);
            }
            var eye = target + direction * eyeDistance;

            return new DxfView(eye, target, up, fieldOfView);
        }

        internal static void ConfigurePaper(Camera camera, AABB bounds, int width, int height)
        {
            var safeWidth = Math.Max(width, 1);
            var safeHeight = Math.Max(height, 1);
            var sceneCenter = bounds.IsValid ? bounds.Center() : Vec3.Zero;
            var sceneSize = bounds.IsValid ? bounds.Size() : new Vec3(297f, 210f, 0f);
            var center = new Vector3(sceneCenter.X, sceneCenter.Y, sceneCenter.Z);
            var size = new Vector3(sceneSize.X, sceneSize.Y, sceneSize.Z);
            var worldHeight = Math.Max(size.Y, size.X * safeHeight / safeWidth);
            camera.ParentTransform = Transform.Identity;
            camera.ParentTransform.Translation = (center.X, center.Y, 0f);
            camera.LocalTransform = Transform.Identity;
            camera.LocalTransform.Translation = (0f, 0f, 1000f);
            camera.Width = safeWidth;
            camera.Height = safeHeight;
            camera.IsOrtho = true;
            camera.OrthoScale = Math.Max(worldHeight * 1.05f / safeHeight, 1e-6f);
            camera.ZNear = 0.01f;
            camera.ZFar = 1_000_000f;
        }

        internal static VisualStyle ToVisualStyle(DxfViewportData viewport) =>
            viewport.VisualStyle ?? ToVisualStyle(viewport.RenderMode);

        internal static VisualStyle ToVisualStyle(ACadSharp.RenderMode mode) => mode switch
        {
            ACadSharp.RenderMode.HiddenLine => VisualStyle.Hidden,
            ACadSharp.RenderMode.FlatShaded or ACadSharp.RenderMode.GouraudShaded => VisualStyle.Shaded,
            ACadSharp.RenderMode.FlatShadedWithWireframe or ACadSharp.RenderMode.GouraudShadedWithWireframe => VisualStyle.ShadedWithEdges,
            _ => VisualStyle.TwoDWireframe
        };

        internal static bool TryMapScreenPixelToViewport(
            Rectangle viewport,
            int framebufferHeight,
            float screenX,
            float screenY,
            out Vector2 viewportPixel)
        {
            var screenTop = framebufferHeight - viewport.Bottom;
            var screenBottom = framebufferHeight - viewport.Top;
            if (screenX < viewport.Left || screenX >= viewport.Right ||
                screenY < screenTop || screenY >= screenBottom)
            {
                viewportPixel = default;
                return false;
            }

            viewportPixel = new Vector2(screenX - viewport.Left, screenY - screenTop);
            return true;
        }

        private static bool IsFinite(Vector3 value) =>
            float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

        internal readonly record struct DxfView(Vector3 Eye, Vector3 Target, Vector3 Up, float FieldOfViewDegrees);
    }
}
