// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Windows;
using CadViewer3D.Mathematics;
using CadViewer3D.Scene;
using OpenTK.Mathematics;

namespace CadViewer3D.Camera
{
    /// <summary>Pure-math camera conversions, standard views, state serialization, and zoom-window framing.</summary>
    internal static class ViewerCameraMath
    {
        private const float ParallelEpsilon = 1e-7f;

        internal static Quaternion GetStandardViewRotation(StandardView view)
        {
            Vector3 right;
            Vector3 up;
            Vector3 back;
            switch (view)
            {
                case StandardView.Top:
                    right = Vector3.UnitX;
                    up = Vector3.UnitY;
                    back = Vector3.UnitZ;
                    break;
                case StandardView.Bottom:
                    right = Vector3.UnitX;
                    up = -Vector3.UnitY;
                    back = -Vector3.UnitZ;
                    break;
                case StandardView.Front:
                    right = Vector3.UnitX;
                    up = Vector3.UnitZ;
                    back = -Vector3.UnitY;
                    break;
                case StandardView.Back:
                    right = -Vector3.UnitX;
                    up = Vector3.UnitZ;
                    back = Vector3.UnitY;
                    break;
                case StandardView.Right:
                    right = Vector3.UnitY;
                    up = Vector3.UnitZ;
                    back = Vector3.UnitX;
                    break;
                case StandardView.Left:
                    right = -Vector3.UnitY;
                    up = Vector3.UnitZ;
                    back = -Vector3.UnitX;
                    break;
                case StandardView.IsometricSW:
                    (right, up, back) = BuildIsometricBasis(new Vector3(-1f, -1f, 1f));
                    break;
                case StandardView.IsometricSE:
                    (right, up, back) = BuildIsometricBasis(new Vector3(1f, -1f, 1f));
                    break;
                case StandardView.IsometricNE:
                    (right, up, back) = BuildIsometricBasis(new Vector3(1f, 1f, 1f));
                    break;
                case StandardView.IsometricNW:
                    (right, up, back) = BuildIsometricBasis(new Vector3(-1f, 1f, 1f));
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(view), view, "Unknown standard view.");
            }

            // OpenTK's Matrix4.CreateFromQuaternion produces the transpose of the basis passed to
            // Quaternion.FromMatrix; conjugate so Row0=right, Row1=up, Row2=back in Transform.GetMatrix().
            var basis = new Matrix3(right, up, back);
            return Quaternion.Normalize(Quaternion.Conjugate(Quaternion.FromMatrix(basis)));
        }

        private static (Vector3 Right, Vector3 Up, Vector3 Back) BuildIsometricBasis(Vector3 eyeDirection)
        {
            var back = Vector3.Normalize(eyeDirection);
            var right = Vector3.Normalize(Vector3.Cross(Vector3.UnitZ, back));
            var up = Vector3.Normalize(Vector3.Cross(back, right));
            return (right, up, back);
        }

        internal static bool TryScreenToWorld(
            Camera camera,
            DpiScale dpiScale,
            Vec3d originOffset,
            Point screenDip,
            out ViewerPoint3D worldPoint,
            double planeZ = 0.0)
        {
            worldPoint = default;
            if (camera.Width <= 0 || camera.Height <= 0 ||
                !double.IsFinite(screenDip.X) || !double.IsFinite(screenDip.Y) || !double.IsFinite(planeZ))
            {
                return false;
            }

            var pixelX = (float)(screenDip.X * Math.Max(dpiScale.DpiScaleX, 1e-6));
            var pixelY = (float)(screenDip.Y * Math.Max(dpiScale.DpiScaleY, 1e-6));
            camera.CreatePickRay(pixelX, pixelY, out var origin, out var direction);
            if (MathF.Abs(direction.Z) < ParallelEpsilon)
                return false;

            var localPlaneZ = planeZ - originOffset.Z;
            var t = (localPlaneZ - origin.Z) / direction.Z;
            if (!double.IsFinite(t))
                return false;
            if (!camera.IsOrtho && t <= 0.0)
                return false;

            worldPoint = new ViewerPoint3D(
                origin.X + direction.X * t + originOffset.X,
                origin.Y + direction.Y * t + originOffset.Y,
                planeZ);
            return double.IsFinite(worldPoint.X) && double.IsFinite(worldPoint.Y) && double.IsFinite(worldPoint.Z);
        }

        internal static bool TryWorldToScreen(
            Camera camera,
            DpiScale dpiScale,
            Vec3d originOffset,
            ViewerPoint3D worldPoint,
            out Point screenDip)
        {
            screenDip = default;
            if (camera.Width <= 0 || camera.Height <= 0 ||
                !double.IsFinite(worldPoint.X) || !double.IsFinite(worldPoint.Y) || !double.IsFinite(worldPoint.Z))
            {
                return false;
            }

            var local = new Vector3(
                (float)(worldPoint.X - originOffset.X),
                (float)(worldPoint.Y - originOffset.Y),
                (float)(worldPoint.Z - originOffset.Z));
            var viewProj = camera.ComputeViewProjection();
            var clip = new Vector4(local, 1f) * viewProj;
            if (!float.IsFinite(clip.W) || clip.W <= ParallelEpsilon)
                return false;

            var ndcX = clip.X / clip.W;
            var ndcY = clip.Y / clip.W;
            if (!float.IsFinite(ndcX) || !float.IsFinite(ndcY))
                return false;

            var pixelX = (ndcX + 1f) * 0.5f * camera.Width;
            var pixelY = (1f - ndcY) * 0.5f * camera.Height;
            var dpiX = Math.Max(dpiScale.DpiScaleX, 1e-6);
            var dpiY = Math.Max(dpiScale.DpiScaleY, 1e-6);
            screenDip = new Point(pixelX / dpiX, pixelY / dpiY);
            return double.IsFinite(screenDip.X) && double.IsFinite(screenDip.Y);
        }

        internal static ViewerCameraState CaptureCameraState(Camera camera, Vec3d originOffset)
        {
            var t = camera.ParentTransform.Translation;
            var q = Quaternion.Normalize(camera.ParentTransform.Rotation);
            return new ViewerCameraState(
                new ViewerPoint3D(t.X + originOffset.X, t.Y + originOffset.Y, t.Z + originOffset.Z),
                camera.LocalTransform.Translation.Z,
                q.X, q.Y, q.Z, q.W,
                camera.IsOrtho,
                camera.OrthoScale,
                camera.Fovy);
        }

        internal static void ApplyCameraState(
            Camera camera,
            CameraController? controller,
            ViewerCameraState state,
            Vec3d originOffset,
            AABB sceneBounds,
            bool allowProjectionChange)
        {
            ArgumentNullException.ThrowIfNull(state);
            if (!double.IsFinite(state.Target.X) || !double.IsFinite(state.Target.Y) || !double.IsFinite(state.Target.Z) ||
                !double.IsFinite(state.Distance) || !double.IsFinite(state.OrthoScale) || state.OrthoScale <= 0.0 ||
                !double.IsFinite(state.FieldOfViewDegrees) ||
                !double.IsFinite(state.RotationX) || !double.IsFinite(state.RotationY) ||
                !double.IsFinite(state.RotationZ) || !double.IsFinite(state.RotationW))
            {
                throw new ArgumentException("Camera state contains non-finite or invalid values.", nameof(state));
            }

            var rotation = new Quaternion(
                (float)state.RotationX,
                (float)state.RotationY,
                (float)state.RotationZ,
                (float)state.RotationW);
            if (rotation.LengthSquared < 1e-12f)
                rotation = Quaternion.Identity;
            else
                rotation = Quaternion.Normalize(rotation);

            camera.ParentTransform.Translation = new Vector3(
                (float)(state.Target.X - originOffset.X),
                (float)(state.Target.Y - originOffset.Y),
                (float)(state.Target.Z - originOffset.Z));
            camera.ParentTransform.Rotation = rotation;
            camera.ParentTransform.Scale = Vector3.One;
            camera.LocalTransform.Translation = new Vector3(0f, 0f, (float)Math.Max(state.Distance, 1e-4));
            camera.LocalTransform.Rotation = Quaternion.Identity;
            camera.LocalTransform.Scale = Vector3.One;
            camera.Fovy = Math.Clamp((float)state.FieldOfViewDegrees, 1f, 179f);
            camera.OrthoScale = Math.Clamp((float)state.OrthoScale, 1e-7f, 1e9f);
            if (allowProjectionChange)
                camera.IsOrtho = state.IsOrtho;

            var moveSpeed = CameraFitter.ConfigureClipPlanesForBounds(camera, sceneBounds);
            if (controller != null)
                controller.MoveSpeed3D = moveSpeed;
        }

        internal static bool TryZoomToWindow(
            Camera camera,
            CameraController? controller,
            DpiScale dpiScale,
            Point firstCornerDip,
            Point secondCornerDip)
        {
            if (camera.Width <= 0 || camera.Height <= 0 ||
                !double.IsFinite(firstCornerDip.X) || !double.IsFinite(firstCornerDip.Y) ||
                !double.IsFinite(secondCornerDip.X) || !double.IsFinite(secondCornerDip.Y))
            {
                return false;
            }

            var dpiX = Math.Max(dpiScale.DpiScaleX, 1e-6);
            var dpiY = Math.Max(dpiScale.DpiScaleY, 1e-6);
            var pixelWidth = Math.Abs(secondCornerDip.X - firstCornerDip.X) * dpiX;
            var pixelHeight = Math.Abs(secondCornerDip.Y - firstCornerDip.Y) * dpiY;
            if (pixelWidth < 2.0 || pixelHeight < 2.0)
                return false;

            var centerPixelX = (float)((firstCornerDip.X + secondCornerDip.X) * 0.5 * dpiX);
            var centerPixelY = (float)((firstCornerDip.Y + secondCornerDip.Y) * 0.5 * dpiY);
            var target = camera.ParentTransform.Translation;
            var cameraWorld = camera.LocalTransform.GetMatrix() * camera.ParentTransform.GetMatrix();
            var planeNormal = Vector3.TransformNormal(Vector3.UnitZ, cameraWorld);
            if (planeNormal.LengthSquared < 1e-12f)
                planeNormal = Vector3.UnitZ;
            else
                planeNormal = Vector3.Normalize(planeNormal);

            camera.CreatePickRay(centerPixelX, centerPixelY, out var rayOrigin, out var rayDir);
            var denom = Vector3.Dot(rayDir, planeNormal);
            if (MathF.Abs(denom) < ParallelEpsilon)
                return false;

            var t = Vector3.Dot(target - rayOrigin, planeNormal) / denom;
            if (!float.IsFinite(t) || (!camera.IsOrtho && t <= 0f))
                return false;

            var newTarget = rayOrigin + rayDir * t;
            var zoomFactor = (float)Math.Max(pixelWidth / camera.Width, pixelHeight / camera.Height);
            if (!float.IsFinite(zoomFactor) || zoomFactor <= 0f)
                return false;

            camera.ParentTransform.Translation = newTarget;
            if (camera.IsOrtho)
            {
                camera.OrthoScale = Math.Clamp(camera.OrthoScale * zoomFactor, 1e-7f, 1e9f);
                var safeFovy = Math.Clamp(float.IsFinite(camera.Fovy) ? camera.Fovy : 60f, 1f, 179f);
                camera.LocalTransform.Translation = new Vector3(
                    0f,
                    0f,
                    CameraFitter.ComputeEquivalentDistance(camera.Height, camera.OrthoScale, safeFovy));
            }
            else
            {
                var nextDistance = Math.Clamp(camera.LocalTransform.Translation.Z * zoomFactor, MathF.Max(camera.ZNear * 1.1f, 1e-4f), 1e9f);
                camera.LocalTransform.Translation = new Vector3(0f, 0f, nextDistance);
                controller?.UpdatePerspectiveClipPlanes(nextDistance);
            }

            return true;
        }
    }
}
