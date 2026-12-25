// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Diagnostics;
using OpenTK.Mathematics;
using CadViewer3D.Mathematics;
using CadViewer3D.Render;
using CadViewer3D.Scene;
using GpuBuffer = CadViewer3D.Render.Buffer;

namespace CadViewer3D.Camera
{
    struct UBOCameraData : IEquatable<UBOCameraData>
    {
        public Matrix4 viewProj = Matrix4.Identity;
        public Matrix4 viewProjInv = Matrix4.Identity;
        public Vector3 eyePos;
        public float viewportWidth;
        public float zNear;
        public float zFar;
        public int isOrtho = 0;
        public float orthoScale = 1;

        /// <summary>
        /// Appended after the grid shader's uniform prefix so existing members keep their
        /// std140 offsets. The wide-line pass reads it to expand strokes in pixels.
        /// </summary>
        public float viewportHeight;

        // std140 pads the next vec4 to a 16-byte boundary after viewportHeight.
        public float cameraPad0;
        public float cameraPad1;
        public float cameraPad2;
        public Vector4 cameraRight;
        public Vector4 cameraUp;
        public Vector4 cameraBack;

        public UBOCameraData() { }

        public bool Equals(UBOCameraData other) =>
            viewProj.Equals(other.viewProj) &&
            viewProjInv.Equals(other.viewProjInv) &&
            eyePos.Equals(other.eyePos) &&
            viewportWidth.Equals(other.viewportWidth) &&
            zNear.Equals(other.zNear) &&
            zFar.Equals(other.zFar) &&
            isOrtho == other.isOrtho &&
            orthoScale.Equals(other.orthoScale) &&
            viewportHeight.Equals(other.viewportHeight) &&
            cameraRight.Equals(other.cameraRight) &&
            cameraUp.Equals(other.cameraUp) &&
            cameraBack.Equals(other.cameraBack);

        public override bool Equals(object? obj) => obj is UBOCameraData other && Equals(other);

        public override int GetHashCode() =>
            HashCode.Combine(viewProj, eyePos, viewportWidth, viewportHeight, zNear, zFar, isOrtho, orthoScale);
    };

    internal class Camera : ICloneable
    {
        public GpuBuffer? GPUBuffer = null;

        private UBOCameraData uboCameraData = new UBOCameraData();
        private UBOCameraData lastUploadedUboData;
        private bool hasUploadedUbo;

        internal ViewFrustum Frustum { get; private set; }
        internal int UboUploadCount { get; private set; }
        internal Matrix4 ViewProjection => uboCameraData.viewProj;
        internal Vec3 EyePosition { get; private set; }
        internal Vec3 ForwardDirection { get; private set; } = new(0, 0, -1);

        public Transform ParentTransform = Transform.Identity;
        public Transform LocalTransform = Transform.Identity;

        public int Width = 800;
        public int Height = 600;

        public float Fovy = 60;

        public float ZNear = 1f;
        public float ZFar = 100000f;

        /// <summary>
        /// Minimum half-depth around the camera focus distance used for orthographic near/far clip planes.
        /// </summary>
        public float OrthoDepthHalfRange = 1000f;

        public bool IsOrtho
        {
            get;
            set;
        } = false;

        public float OrthoScale = 1f;

        public object Clone()
        {
            var clone = (Camera)this.MemberwiseClone();
            clone.hasUploadedUbo = false;
            clone.UboUploadCount = 0;
            return clone;
        }

        internal void ComputeMatrices(out Matrix4 view, out Matrix4 proj, out float clipNear, out float clipFar)
        {
            var safeWidth = Math.Max(Width, 1);
            var safeHeight = Math.Max(Height, 1);
            var cameraWorld = LocalTransform.GetMatrix() * ParentTransform.GetMatrix();
            view = Matrix4.Invert(cameraWorld);

            if (IsOrtho)
            {
                var safeScale = float.IsFinite(OrthoScale) && OrthoScale > 0f ? OrthoScale : 1f;
                var w = safeWidth * 0.5f * safeScale;
                var h = safeHeight * 0.5f * safeScale;
                ComputeOrthoClipPlanes(safeWidth, safeHeight, safeScale, out clipNear, out clipFar);
                proj = Matrix4.CreateOrthographicOffCenter(-w, w, -h, h, clipNear, clipFar);
            }
            else
            {
                var aspect = safeWidth / (float)safeHeight;
                var safeFovy = Math.Clamp(float.IsFinite(Fovy) ? Fovy : 60f, 0.1f, 179f);
                clipNear = float.IsFinite(ZNear) && ZNear > 0f ? ZNear : 0.01f;
                clipFar = float.IsFinite(ZFar) && ZFar > clipNear ? ZFar : MathF.Max(clipNear * 1000f, 100000f);
                proj = Matrix4.CreatePerspectiveFieldOfView(Common.Deg2Rad(safeFovy), aspect, clipNear, clipFar);
            }
        }

        internal Matrix4 ComputeViewProjection()
        {
            ComputeMatrices(out var view, out var proj, out _, out _);
            return view * proj;
        }

        private void ComputeOrthoClipPlanes(int safeWidth, int safeHeight, float safeScale, out float orthoNear, out float orthoFar)
        {
            var focusDistance = float.IsFinite(LocalTransform.Translation.Z)
                ? MathF.Max(LocalTransform.Translation.Z, 0f)
                : 0f;
            var viewportDepthPadding = MathF.Max(safeWidth, safeHeight) * safeScale * 2f;
            var minHalfRange = float.IsFinite(OrthoDepthHalfRange) && OrthoDepthHalfRange > 0f
                ? OrthoDepthHalfRange
                : 1000f;
            var halfRange = MathF.Max(minHalfRange, viewportDepthPadding);
            if (!float.IsFinite(halfRange) || halfRange < 1e-3f)
                halfRange = 1000f;

            orthoNear = focusDistance - halfRange;
            orthoFar = focusDistance + halfRange;
        }

        public void UploadToGPU()
        {
            if (GPUBuffer == null)
            {
                GPUBuffer = new GpuBuffer();
            }

            var cameraWorld = LocalTransform.GetMatrix() * ParentTransform.GetMatrix();
            ComputeMatrices(out var view, out var proj, out _, out _);

            uboCameraData.viewProj = view * proj;
            uboCameraData.viewProjInv = Matrix4.Invert(uboCameraData.viewProj);

            uboCameraData.eyePos = cameraWorld.Row3.Xyz;
            EyePosition = new Vec3(uboCameraData.eyePos.X, uboCameraData.eyePos.Y, uboCameraData.eyePos.Z);
            var right = NormalizeOrUnit(cameraWorld.Row0.Xyz, Vector3.UnitX);
            var up = NormalizeOrUnit(cameraWorld.Row1.Xyz, Vector3.UnitY);
            var back = NormalizeOrUnit(cameraWorld.Row2.Xyz, Vector3.UnitZ);
            uboCameraData.cameraRight = new Vector4(right, 0f);
            uboCameraData.cameraUp = new Vector4(up, 0f);
            uboCameraData.cameraBack = new Vector4(back, 0f);
            var forward = Vector3.TransformNormal(new Vector3(0f, 0f, -1f), cameraWorld);
            if (forward.LengthSquared > 1e-12f)
                forward = Vector3.Normalize(forward);
            ForwardDirection = new Vec3(forward.X, forward.Y, forward.Z);
            uboCameraData.viewportWidth = Width;
            uboCameraData.viewportHeight = Height;
            uboCameraData.zNear = ZNear;
            uboCameraData.zFar = ZFar;
            uboCameraData.isOrtho = IsOrtho ? 1 : 0;
            uboCameraData.orthoScale = OrthoScale;
            Frustum = new ViewFrustum(OpenTkAdapter.FromOpenTk(uboCameraData.viewProj));

            if (!hasUploadedUbo ||
                GPUBuffer.Handle == 0 ||
                GPUBuffer.Size == 0 ||
                !uboCameraData.Equals(lastUploadedUboData))
            {
                GPUBuffer.Update(uboCameraData);
                lastUploadedUboData = uboCameraData;
                hasUploadedUbo = true;
                UboUploadCount++;
            }
        }

        private static Vector3 NormalizeOrUnit(Vector3 value, Vector3 fallback) =>
            value.LengthSquared > 1e-12f ? Vector3.Normalize(value) : fallback;

        internal void CreatePickRay(float pixelX, float pixelY, out Vector3 origin, out Vector3 direction)
        {
            if (Width <= 0 || Height <= 0)
                throw new InvalidOperationException("The camera viewport must have a non-zero size before picking.");

            var ndcX = 2f * pixelX / Width - 1f;
            var ndcY = 1f - 2f * pixelY / Height;
            var cameraWorld = LocalTransform.GetMatrix() * ParentTransform.GetMatrix();

            if (IsOrtho)
            {
                ComputeOrthoClipPlanes(Width, Height, OrthoScale, out var orthoNear, out _);
                origin = Vector3.TransformPosition(
                    new Vector3(ndcX * Width * OrthoScale * 0.5f, ndcY * Height * OrthoScale * 0.5f, -orthoNear),
                    cameraWorld);
                direction = Vector3.Normalize(Vector3.TransformNormal(new Vector3(0f, 0f, -1f), cameraWorld));
                return;
            }

            var tangent = MathF.Tan(Common.Deg2Rad(Fovy) * 0.5f);
            var aspect = Width / (float)Height;
            origin = Vector3.TransformPosition(Vector3.Zero, cameraWorld);
            direction = Vector3.Normalize(Vector3.TransformNormal(
                new Vector3(ndcX * aspect * tangent, ndcY * tangent, -1f),
                cameraWorld));
        }
    }
}

