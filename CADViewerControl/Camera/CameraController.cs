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
            Camera.OrthoScale = InitCamera.OrthoScale * initHeight / currentHeight;
            Camera.ZNear = InitCamera.ZNear;
            Camera.ZFar = InitCamera.ZFar;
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
                    var right = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitX, cameraWorld));
                    var up = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, cameraWorld));
                    Camera.ParentTransform.Translation +=
                        right * (-(float)dPos.X * Camera.OrthoScale) + up * ((float)dPos.Y * Camera.OrthoScale);

                    preMousePos = pos;
                }
            } else
            {
                if (leftBuffonDown || rightBuffonDown || middleButtonDown)
                {
                    var dPos = pos - preMousePos;
                    if (leftBuffonDown)
                    {
                        //3D
                        RotateBy(dPos.X, dPos.Y);
                    }
                    if (rightBuffonDown || middleButtonDown)
                    {
                        Camera.LocalTransform.Translation +=
                            (-(float)dPos.X * MoveSpeed3D, (float)dPos.Y * MoveSpeed3D, 0f);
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
            Camera.ParentTransform.Rotation =
                Quaternion.FromAxisAngle((0f, -1f, 0f), (float)deltaX * 0.01f) * Camera.ParentTransform.Rotation;
            Camera.ParentTransform.Rotation *=
                Quaternion.FromAxisAngle((-1f, 0f, 0f), (float)deltaY * 0.01f);
        }

        public void OnMouseLeftButtonDown(Point pos)
        {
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
            if (Camera != null)
            {
                if (Camera.IsOrtho)
                {
                    Camera.OrthoScale = MathF.Max(Camera.OrthoScale * factor, 1e-7f);
                    if (adjustOrthographicDistance)
                    {
                        Camera.LocalTransform.Translation.Z = CameraFitter.ComputeEquivalentDistance(
                            Camera.Height,
                            Camera.OrthoScale,
                            Camera.Fovy);
                    }
                }
                else
                {
                    var minDistance = MathF.Max(Camera.ZNear * 1.1f, 1e-4f);
                    Camera.LocalTransform.Translation.Z = MathF.Max(
                        Camera.LocalTransform.Translation.Z * factor,
                        minDistance);
                }
            }
        }
        public void ToggleProjection()
        {
            Camera.IsOrtho = !Camera.IsOrtho;
            if (Camera.IsOrtho)
                Reset();
        }

        public void OnKeyUp(KeyEventArgs e)
        {
            if (e.Key == Key.Space)
                ToggleProjection();
        }
    }
}

