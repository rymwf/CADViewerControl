// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using OpenTK.Mathematics;
using CadViewer3D.Mathematics;
using CadViewer3D.Render;
using CadViewer3D.Scene;

namespace CadViewer3D.Camera
{
    /// <summary>
    /// Pure-math camera framing for orthographic and perspective views at arbitrary orientations.
    /// </summary>
    internal static class CameraFitter
    {
        internal const float DefaultPaddingFactor = 1.2f;
        private const float MinDegenerateHalfExtent = 0.5f;
        private const float MaxPerspectiveDepthRatio = 100_000f;
        private const float MinPositiveValue = 1e-6f;

        /// <summary>
        /// Computes the perspective camera distance that matches the vertical world span of an orthographic view.
        /// </summary>
        internal static float ComputeEquivalentDistance(
            int viewportHeight,
            float orthoScale,
            float fovyDegrees,
            float minimumDistance = 0f)
        {
            var safeHeight = Math.Max(viewportHeight, 1);
            var safeScale = float.IsFinite(orthoScale) && orthoScale > 0f ? orthoScale : 1f;
            var tanHalfY = MathF.Tan(Common.Deg2Rad(Math.Clamp(float.IsFinite(fovyDegrees) ? fovyDegrees : 60f, 1f, 179f)) * 0.5f);
            var distance = safeHeight * safeScale / (2f * tanHalfY);
            if (!float.IsFinite(distance) || distance <= 0f)
                distance = 300f;
            return MathF.Max(distance, float.IsFinite(minimumDistance) ? minimumDistance : 0f);
        }

        /// <summary>
        /// Fits <paramref name="camera"/> so that all 8 corners of <paramref name="bounds"/> fall inside
        /// the view frustum with <paramref name="paddingFactor"/> margin, updating both clip planes and
        /// returning a scale-matched 3D pan speed.
        /// </summary>
        internal static float FitBounds(
            Camera camera,
            AABB bounds,
            bool preserveOrientation,
            float paddingFactor = DefaultPaddingFactor)
        {
            if (!bounds.IsValid)
                return 1f;

            var centerVec = bounds.Center();
            var sizeVec = bounds.Size();
            if (!IsFinite(centerVec) || !IsFinite(sizeVec))
                return 1f;

            var width = Math.Max(camera.Width, 1);
            var height = Math.Max(camera.Height, 1);
            var padding = float.IsFinite(paddingFactor) && paddingFactor >= 1f ? paddingFactor : DefaultPaddingFactor;

            var center = OpenTkAdapter.ToOpenTk(centerVec);
            var halfExtents = new Vector3(
                MathF.Max(sizeVec.X * 0.5f, 0f),
                MathF.Max(sizeVec.Y * 0.5f, 0f),
                MathF.Max(sizeVec.Z * 0.5f, 0f));

            if (!preserveOrientation)
            {
                camera.ParentTransform = Transform.Identity;
                camera.LocalTransform = Transform.Identity;
            }
            else
            {
                camera.ParentTransform.Scale = Vector3.One;
                camera.LocalTransform.Scale = Vector3.One;
                camera.LocalTransform.Translation = Vector3.Zero;
            }

            var orientation =
                Matrix4.CreateFromQuaternion(camera.LocalTransform.Rotation) *
                Matrix4.CreateFromQuaternion(camera.ParentTransform.Rotation);
            var right = SafeNormalize(Vector3.TransformNormal(Vector3.UnitX, orientation), Vector3.UnitX);
            var up = SafeNormalize(Vector3.TransformNormal(Vector3.UnitY, orientation), Vector3.UnitY);
            var back = SafeNormalize(Vector3.TransformNormal(Vector3.UnitZ, orientation), Vector3.UnitZ);

            var projectedHalfWidth =
                MathF.Abs(right.X) * halfExtents.X +
                MathF.Abs(right.Y) * halfExtents.Y +
                MathF.Abs(right.Z) * halfExtents.Z;
            var projectedHalfHeight =
                MathF.Abs(up.X) * halfExtents.X +
                MathF.Abs(up.Y) * halfExtents.Y +
                MathF.Abs(up.Z) * halfExtents.Z;
            var projectedHalfDepth =
                MathF.Abs(back.X) * halfExtents.X +
                MathF.Abs(back.Y) * halfExtents.Y +
                MathF.Abs(back.Z) * halfExtents.Z;

            if (MathF.Max(projectedHalfWidth, projectedHalfHeight) < MinPositiveValue)
            {
                var fallbackHalf = MathF.Max(projectedHalfDepth, MinDegenerateHalfExtent);
                projectedHalfWidth = fallbackHalf;
                projectedHalfHeight = fallbackHalf;
            }

            var boundingRadius = MathF.Max(halfExtents.Length, MinDegenerateHalfExtent);
            var safeFovy = Math.Clamp(float.IsFinite(camera.Fovy) ? camera.Fovy : 60f, 1f, 179f);
            camera.Fovy = safeFovy;
            var tanHalfY = MathF.Tan(Common.Deg2Rad(safeFovy) * 0.5f);
            var aspect = width / (float)height;
            var tanHalfX = tanHalfY * aspect;

            var orthoScale = MathF.Max(
                padding * MathF.Max((2f * projectedHalfWidth) / width, (2f * projectedHalfHeight) / height),
                1e-7f);
            var perspectiveFrontDistance = padding * MathF.Max(
                projectedHalfHeight / tanHalfY,
                projectedHalfWidth / tanHalfX);
            var perspectiveDistance = projectedHalfDepth + perspectiveFrontDistance;
            var orthoDistance = MathF.Max(
                (height * orthoScale) / (2f * tanHalfY),
                projectedHalfDepth * padding + 1e-3f);

            float distance;
            if (camera.IsOrtho)
            {
                camera.OrthoScale = orthoScale;
                distance = orthoDistance;
            }
            else
            {
                distance = perspectiveDistance;
                camera.OrthoScale = MathF.Max((2f * distance * tanHalfY) / height, 1e-7f);
            }

            camera.ParentTransform.Translation = center;
            camera.LocalTransform.Translation = new Vector3(0f, 0f, distance);

            ConfigureClipPlanes(camera, distance, boundingRadius, projectedHalfDepth);
            return ComputeMoveSpeed3D(height, distance, tanHalfY);
        }

        /// <summary>
        /// Updates clip planes for an already-configured camera (such as a DXF <c>VPORT *Active</c> view)
        /// so <paramref name="sceneBounds"/> stays inside the depth range across arbitrary coordinates and rotations.
        /// </summary>
        internal static float ConfigureClipPlanesForBounds(Camera camera, AABB sceneBounds)
        {
            var height = Math.Max(camera.Height, 1);
            var safeFovy = Math.Clamp(float.IsFinite(camera.Fovy) ? camera.Fovy : 60f, 1f, 179f);
            var tanHalfY = MathF.Tan(Common.Deg2Rad(safeFovy) * 0.5f);
            var distance = float.IsFinite(camera.LocalTransform.Translation.Z) && camera.LocalTransform.Translation.Z > 0f
                ? camera.LocalTransform.Translation.Z
                : ComputeEquivalentDistance(height, camera.OrthoScale, safeFovy);

            if (!sceneBounds.IsValid)
            {
                ConfigureClipPlanes(camera, distance, MathF.Max(distance * 0.5f, 1f), 0f);
                return ComputeMoveSpeed3D(height, distance, tanHalfY);
            }

            var center = OpenTkAdapter.ToOpenTk(sceneBounds.Center());
            var halfExtents = OpenTkAdapter.ToOpenTk(sceneBounds.Size()) * 0.5f;
            var radius = MathF.Max(halfExtents.Length, MinDegenerateHalfExtent);
            var targetOffset = (center - camera.ParentTransform.Translation).Length;
            var maxExtentFromTarget = float.IsFinite(targetOffset) ? targetOffset + radius : radius;

            ConfigureClipPlanes(camera, distance, maxExtentFromTarget, MathF.Min(maxExtentFromTarget, distance * 0.9f));
            return ComputeMoveSpeed3D(height, distance, tanHalfY);
        }

        private static void ConfigureClipPlanes(Camera camera, float distance, float boundingRadius, float frontHalfDepth)
        {
            var width = Math.Max(camera.Width, 1);
            var height = Math.Max(camera.Height, 1);
            var safeScale = float.IsFinite(camera.OrthoScale) && camera.OrthoScale > 0f ? camera.OrthoScale : 1f;

            var orthoHalfDepth = MathF.Max(
                boundingRadius * 2.5f,
                MathF.Max(width, height) * safeScale * 2f);
            camera.OrthoDepthHalfRange = MathF.Max(orthoHalfDepth, 1e-3f);

            var nearestSurface = distance > frontHalfDepth + 1e-5f
                ? distance - frontHalfDepth
                : distance * 0.1f;
            var zFar = MathF.Max(distance + boundingRadius * 4f, distance * 10f);
            zFar = MathF.Max(zFar, 1f);

            var desiredNear = MathF.Min(nearestSurface * 0.25f, distance * 0.01f);
            var minSafeNear = zFar / MaxPerspectiveDepthRatio;
            var zNear = minSafeNear < nearestSurface * 0.5f
                ? MathF.Max(desiredNear, minSafeNear)
                : nearestSurface * 0.5f;
            zNear = MathF.Max(zNear, 1e-5f);

            camera.ZNear = zNear;
            camera.ZFar = MathF.Max(zFar, zNear * 100f);
        }

        private static float ComputeMoveSpeed3D(int viewportHeight, float distance, float tanHalfY)
        {
            var speed = (2f * distance * tanHalfY) / Math.Max(viewportHeight, 1);
            return float.IsFinite(speed) && speed > 0f ? MathF.Max(speed, 1e-5f) : 1f;
        }

        private static Vector3 SafeNormalize(Vector3 value, Vector3 fallback) =>
            value.LengthSquared > 1e-12f ? Vector3.Normalize(value) : fallback;

        private static bool IsFinite(Vec3 value) =>
            float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    }
}
