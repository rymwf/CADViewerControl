// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Windows;
using System.Windows.Input;
using OpenTK.Mathematics;
using CadViewer3D.Mathematics;

namespace CadViewer3D.Camera
{
    class CameraController
    {
        private const float MaxOrthoScale = 1e9f;
        private const float MaxPerspectiveDistance = 1e9f;

        public Camera InitCamera { get; set; }

        public Camera Camera
        {
            get;
            private set;
        }

        private bool leftBuffonDown = false;
        private bool rightBuffonDown = false;
        private bool middleButtonDown = false;
        private Point preMousePos;
        private readonly bool adjustOrthographicDistance;

        public bool IsDragging => leftBuffonDown || rightBuffonDown || middleButtonDown;

        public float DpiScale { get; set; } = 1f;

        public void CancelDrag()
        {
            leftBuffonDown = false;
            rightBuffonDown = false;
            middleButtonDown = false;
        }

        public float MoveSpeed3D { get; set; } = 1.0f;
        public float InitMoveSpeed3D { get; set; } = 1.0f;

        public Transform InitParentTransform = Transform.Identity;
        public Transform InitLocalTransform = Transform.Identity;

        public CameraController(Camera camera, bool adjustOrthographicDistance = true)
        {
            Camera = camera;
            this.adjustOrthographicDistance = adjustOrthographicDistance;

            camera.IsOrtho = true;
            camera.LocalTransform.Translation = (0f, 0, 300);

            InitCamera = (Camera)camera.Clone();
            InitMoveSpeed3D = MoveSpeed3D;
        }

        public void Reset()
        {
            Camera.ParentTransform = InitCamera.ParentTransform;
            Camera.LocalTransform = InitCamera.LocalTransform;
            Camera.Fovy = InitCamera.Fovy;
            var initHeight = Math.Max(InitCamera.Height, 1);
            var currentHeight = Math.Max(Camera.Height, 1);
            Camera.OrthoScale = Math.Clamp(InitCamera.OrthoScale * initHeight / currentHeight, 1e-7f, MaxOrthoScale);
            Camera.ZNear = InitCamera.ZNear;
            Camera.ZFar = InitCamera.ZFar;
            Camera.IsOrtho = InitCamera.IsOrtho;
            Camera.OrthoDepthHalfRange = InitCamera.OrthoDepthHalfRange;
            MoveSpeed3D = InitMoveSpeed3D;
            if (adjustOrthographicDistance && Camera.IsOrtho)
            {
                Camera.LocalTransform.Translation.Z = CameraFitter.ComputeEquivalentDistance(
                    Camera.Height,
                    Camera.OrthoScale,
                    Camera.Fovy,
                    InitCamera.LocalTransform.Translation.Z);
            }
        }

        public void SetInitCamera(Camera cam, float? moveSpeed3D = null)
        {
            InitCamera = (Camera)cam.Clone();
            if (moveSpeed3D is float speed && float.IsFinite(speed) && speed > 0f)
            {
                MoveSpeed3D = speed;
                InitMoveSpeed3D = speed;
            }
            else
            {
                InitMoveSpeed3D = MoveSpeed3D;
            }
        }

        public void OnMouseMove(Point pos)
        {
            if (Camera.IsOrtho)
            {
                if (rightBuffonDown || middleButtonDown)
                {
                    var dPos = pos - preMousePos;
                    var cameraWorld = Camera.LocalTransform.GetMatrix() * Camera.ParentTransform.GetMatrix();
                    var right = SafeNormalize(Vector3.TransformNormal(Vector3.UnitX, cameraWorld), Vector3.UnitX);
                    var up = SafeNormalize(Vector3.TransformNormal(Vector3.UnitY, cameraWorld), Vector3.UnitY);
                    Camera.ParentTransform.Translation +=
                        right * (-(float)dPos.X * Camera.OrthoScale) + up * ((float)dPos.Y * Camera.OrthoScale);

                    preMousePos = pos;
                }
            }
            else
            {
                if (leftBuffonDown || rightBuffonDown || middleButtonDown)
                {
                    var dPos = pos - preMousePos;
                    if (leftBuffonDown)
                        RotateBy(dPos.X, dPos.Y);

                    if (rightBuffonDown || middleButtonDown)
                    {
                        var cameraWorld = Camera.LocalTransform.GetMatrix() * Camera.ParentTransform.GetMatrix();
                        var right = SafeNormalize(Vector3.TransformNormal(Vector3.UnitX, cameraWorld), Vector3.UnitX);
                        var up = SafeNormalize(Vector3.TransformNormal(Vector3.UnitY, cameraWorld), Vector3.UnitY);
                        var panSpeed = ComputeAdaptivePerspectivePanSpeed();
                        MoveSpeed3D = panSpeed;
                        Camera.ParentTransform.Translation +=
                            right * (-(float)dPos.X * panSpeed) + up * ((float)dPos.Y * panSpeed);
                        Camera.LocalTransform.Translation = new Vector3(0f, 0f, Camera.LocalTransform.Translation.Z);
                    }
                    preMousePos = pos;
                }
            }
        }

        public void RotateFromNavigationCompass(float deltaX, float deltaY)
        {
            RotateBy(deltaX, deltaY);
        }

        private void RotateBy(double deltaX, double deltaY)
        {
            var scale = float.IsFinite(DpiScale) && DpiScale > 1f ? DpiScale : 1f;
            var yawRad = -(float)(deltaX / scale) * 0.01f;
            var pitchRad = Math.Clamp(-(float)(deltaY / scale) * 0.01f, -MathF.PI * 0.45f, MathF.PI * 0.45f);

            var rot = Quaternion.Normalize(Quaternion.FromAxisAngle(Vector3.UnitZ, yawRad) * Camera.ParentTransform.Rotation);
            var proposed = Quaternion.Normalize(rot * Quaternion.FromAxisAngle(Vector3.UnitX, pitchRad));
            var proposedBack = Vector3.Transform(Vector3.UnitZ, proposed);
            var currentUp = Vector3.Transform(Vector3.UnitY, rot);
            var proposedUp = Vector3.Transform(Vector3.UnitY, proposed);
            var currentBack = Vector3.Transform(Vector3.UnitZ, rot);
            var currentHemisphereUp = MathF.Abs(currentBack.Z) < 0.9999f
                ? currentUp
                : (currentBack.Z >= 0f ? Vector3.UnitY : -Vector3.UnitY);
            if (MathF.Abs(proposedBack.Z) < 0.9999f || Vector3.Dot(proposedUp, currentHemisphereUp) >= 0f)
                rot = proposed;

            Camera.ParentTransform.Rotation = Quaternion.Normalize(rot);
        }

        public void OnMouseLeftButtonDown(Point pos)
        {
            if (Camera.IsOrtho)
                return;
            leftBuffonDown = true;
            preMousePos = pos;
        }
        public void OnMouseLeftButtonUp(Point pos)
        {
            leftBuffonDown = false;
        }
        public void OnMouseRightButtonDown(Point pos)
        {
            rightBuffonDown = true;
            preMousePos = pos;
        }
        public void OnMouseRightButtonUp(Point pos)
        {
            rightBuffonDown = false;
        }
        public void OnMouseMiddleButtonDown(Point pos)
        {
            middleButtonDown = true;
            preMousePos = pos;
        }
        public void OnMouseMiddleButtonUp(Point pos)
        {
            middleButtonDown = false;
        }

        public void OnMouseWheel(int delta)
        {
            var k = delta / 180f;
            var factor = Math.Clamp((10f - k) / 10f, 0.1f, 10f);
            if (Camera == null)
                return;

            if (Camera.IsOrtho)
            {
                var nextScale = Camera.OrthoScale * factor;
                Camera.OrthoScale = float.IsFinite(nextScale)
                    ? Math.Clamp(nextScale, 1e-7f, MaxOrthoScale)
                    : MaxOrthoScale;
                if (adjustOrthographicDistance)
                {
                    Camera.LocalTransform.Translation.Z = Math.Clamp(
                        CameraFitter.ComputeEquivalentDistance(Camera.Height, Camera.OrthoScale, Camera.Fovy),
                        MathF.Max(Camera.ZNear * 1.1f, 1e-4f),
                        MaxPerspectiveDistance);
                }
            }
            else
            {
                var minDistance = MathF.Max(Camera.ZNear * 1.1f, 1e-4f);
                var nextDistance = Camera.LocalTransform.Translation.Z * factor;
                Camera.LocalTransform.Translation.Z = float.IsFinite(nextDistance)
                    ? Math.Clamp(nextDistance, minDistance, MaxPerspectiveDistance)
                    : MaxPerspectiveDistance;
                UpdatePerspectiveClipPlanes(Camera.LocalTransform.Translation.Z);
                MoveSpeed3D = ComputeAdaptivePerspectivePanSpeed();
            }
        }

        public void SetProjection(bool isOrtho)
        {
            if (Camera.IsOrtho == isOrtho)
                return;

            var safeFovy = Math.Clamp(float.IsFinite(Camera.Fovy) ? Camera.Fovy : 60f, 1f, 179f);
            var tanHalfY = MathF.Tan(Common.Deg2Rad(safeFovy) * 0.5f);
            var height = Math.Max(Camera.Height, 1);
            if (isOrtho)
            {
                var dist = MathF.Max(Camera.LocalTransform.Translation.Z, MathF.Max(Camera.ZNear, 1e-4f));
                Camera.OrthoScale = Math.Clamp((2f * dist * tanHalfY) / height, 1e-7f, MaxOrthoScale);
                Camera.IsOrtho = true;
            }
            else
            {
                var minDistance = MathF.Max(Camera.ZNear * 1.1f, 1e-4f);
                var dist = Math.Clamp(
                    CameraFitter.ComputeEquivalentDistance(height, Camera.OrthoScale, safeFovy),
                    minDistance,
                    MaxPerspectiveDistance);
                Camera.LocalTransform.Translation = new Vector3(0f, 0f, dist);
                Camera.IsOrtho = false;
                UpdatePerspectiveClipPlanes(dist);
                MoveSpeed3D = ComputeAdaptivePerspectivePanSpeed();
            }
        }

        internal void UpdatePerspectiveClipPlanes(float distance)
        {
            if (!float.IsFinite(distance) || distance <= 0f)
                return;
            Camera.ZNear = MathF.Max(distance * 0.01f, 1e-4f);
            Camera.ZFar = MathF.Max(distance * 100f, Camera.ZNear * 100f);
        }

        public void ToggleProjection() => SetProjection(!Camera.IsOrtho);

        public void OnKeyUp(KeyEventArgs e)
        {
            if (e.Key == Key.Space)
                ToggleProjection();
        }

        private float ComputeAdaptivePerspectivePanSpeed()
        {
            var dist = MathF.Max(Camera.LocalTransform.Translation.Z, MathF.Max(Camera.ZNear, 1e-4f));
            var safeFovy = Math.Clamp(float.IsFinite(Camera.Fovy) ? Camera.Fovy : 60f, 1f, 179f);
            var tanHalfY = MathF.Tan(Common.Deg2Rad(safeFovy) * 0.5f);
            var speed = (2f * dist * tanHalfY) / Math.Max(Camera.Height, 1);
            return float.IsFinite(speed) && speed > 0f ? speed : 1f;
        }

        private static Vector3 SafeNormalize(Vector3 value, Vector3 fallback) =>
            value.LengthSquared > 1e-12f ? Vector3.Normalize(value) : fallback;
    }
}
