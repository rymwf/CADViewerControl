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
    struct UBOCameraData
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

        public UBOCameraData() { }
    };

    internal class Camera : ICloneable
    {
        public GpuBuffer? GPUBuffer = null;

        private UBOCameraData uboCameraData = new UBOCameraData();

        internal ViewFrustum Frustum { get; private set; }
        internal Matrix4 ViewProjection => uboCameraData.viewProj;

        public Transform ParentTransform = Transform.Identity;
        public Transform LocalTransform = Transform.Identity;

        public int Width = 800;
        public int Height = 600;

        public float Fovy = 60;

        public float ZNear = 1f;
        public float ZFar = 100000f;

        //public float OrthoNear = -1000f;
        //public float OrthoFar = 1000f;

        public bool IsOrtho
        {
            get;
            set;
        } = false;

        public float OrthoScale = 1f;

        public object Clone()
        {
            return this.MemberwiseClone();
        }

        public void UploadToGPU()
        {
            if (GPUBuffer == null)
            {
                GPUBuffer = new GpuBuffer();
            }

            float aspect = Width / (float)Height;
            Matrix4 proj = Matrix4.Identity;

            var view = Matrix4.Invert(LocalTransform.GetMatrix() * ParentTransform.GetMatrix());

            if (IsOrtho)
            {
                var w = Width / 2 * OrthoScale;
                var h = Height / 2 * OrthoScale;
                proj = Matrix4.CreateOrthographicOffCenter(-w, w, -h, h, -1000, -view.Row3.Z + 1000);
            }
            else
            {
                proj = Matrix4.CreatePerspectiveFieldOfView(Common.Deg2Rad(Fovy), aspect, ZNear, ZFar);
            }


            uboCameraData.viewProj = view * proj;
            uboCameraData.viewProjInv = Matrix4.Invert(uboCameraData.viewProj);

            uboCameraData.eyePos = -view.Row3.Xyz;
            uboCameraData.viewportWidth = Width;
            uboCameraData.viewportHeight = Height;
            uboCameraData.zNear = ZNear;
            uboCameraData.zFar = ZFar;
            uboCameraData.isOrtho = IsOrtho ? 1 : 0;
            uboCameraData.orthoScale = OrthoScale;
            Frustum = new ViewFrustum(OpenTkAdapter.FromOpenTk(uboCameraData.viewProj));

            GPUBuffer.Update(uboCameraData);
        }

        internal void CreatePickRay(float pixelX, float pixelY, out Vector3 origin, out Vector3 direction)
        {
            if (Width <= 0 || Height <= 0)
                throw new InvalidOperationException("The camera viewport must have a non-zero size before picking.");

            var ndcX = 2f * pixelX / Width - 1f;
            var ndcY = 1f - 2f * pixelY / Height;
            var cameraWorld = LocalTransform.GetMatrix() * ParentTransform.GetMatrix();

            if (IsOrtho)
            {
                origin = Vector3.TransformPosition(
                    new Vector3(ndcX * Width * OrthoScale * 0.5f, ndcY * Height * OrthoScale * 0.5f, 0f),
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

