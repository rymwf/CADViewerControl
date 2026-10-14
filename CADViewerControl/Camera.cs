using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.RightsManagement;
using System.Windows;
using System.Windows.Input;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;

namespace OpenTK.Wpf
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
        public UBOCameraData() { }
    };

    internal class Camera : ICloneable
    {
        public Buffer? GPUBuffer = null;

        private UBOCameraData uboCameraData = new UBOCameraData();

        internal ViewFrustum Frustum { get; private set; }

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
                GPUBuffer = new Buffer();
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
            uboCameraData.zNear = ZNear;
            uboCameraData.zFar = ZFar;
            uboCameraData.isOrtho = IsOrtho ? 1 : 0;
            uboCameraData.orthoScale = OrthoScale;
            Frustum = new ViewFrustum(uboCameraData.viewProj);

            GPUBuffer.Update(uboCameraData);
        }
    }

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
        private Point preMousePos;

        public float MoveSpeed3D { get; set; } = 1.0f;

        public Transform InitParentTransform = Transform.Identity;
        public Transform InitLocalTransform = Transform.Identity;

        public CameraController(Camera camera)
        {
            Camera = camera;

            camera.IsOrtho = true;
            camera.LocalTransform.Translation = (0f, 0, 300);

            InitCamera = (Camera)camera.Clone();
            camera.UploadToGPU();
        }
        public void Reset()
        {
            Camera.ParentTransform = InitCamera.ParentTransform;
            Camera.LocalTransform = InitCamera.LocalTransform;
            Camera.Fovy = InitCamera.Fovy;
            Camera.ParentTransform.Translation.Z = Camera.Height * Camera.OrthoScale * 1.732f / 2;
            Camera.UploadToGPU();
        }

        public void SetInitCamera(Camera cam)
        {
            InitCamera = (Camera)cam.Clone();
        }

        public void OnMouseMove(Point pos)
        {
            if (Camera.IsOrtho)
            {
                if (leftBuffonDown)
                {
                    var dPos = pos - preMousePos;
                    //2D
                    //Camera.ParentTransform.Translation +=
                    //    (-(float)dPos.X * Camera.OrthoScale * dpiScale, (float)dPos.Y * Camera.OrthoScale * dpiScale, 0f);
                    Camera.ParentTransform.Translation +=
                        (-(float)dPos.X * Camera.OrthoScale, (float)dPos.Y * Camera.OrthoScale, 0f);

                    Camera.UploadToGPU();
                    preMousePos = pos;
                }
            } else
            {
                if (leftBuffonDown || rightBuffonDown)
                {
                    var dPos = pos - preMousePos;
                    if (leftBuffonDown)
                    {
                        //3D
                        Camera.ParentTransform.Rotation = Quaternion.FromAxisAngle((0f, -1f, 0f), (float)dPos.X * 0.01f) * Camera.ParentTransform.Rotation;
                        Camera.ParentTransform.Rotation *= Quaternion.FromAxisAngle((-1f, 0f, 0f), (float)dPos.Y * 0.01f);
                    }
                    if (rightBuffonDown)
                    {
                        Camera.LocalTransform.Translation +=
                            (-(float)dPos.X * MoveSpeed3D, (float)dPos.Y * MoveSpeed3D, 0f);
                    }
                    Camera.UploadToGPU();
                    preMousePos = pos;
                }
            }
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
        public void OnMouseWheel(int delta)
        {
            var k = delta / 180f;
            if (Camera != null)
            {
                if (Camera.IsOrtho)
                {
                    Camera.OrthoScale *= (10f - k) / 10f;
                    Camera.ParentTransform.Translation.Z = Camera.Height * Camera.OrthoScale * 1.732f / 2;
                }
                else
                {
                    Camera.LocalTransform.Translation.Z *= (10f - k) / 10f;
                    //Camera.Fovy *= (10f - k) / 10f;
                    //Camera.Fovy = Math.Clamp(Camera.Fovy, 1, 120);
                }
                Camera.UploadToGPU();
            }
        }
        public void OnKeyUp(KeyEventArgs e)
        {
            if (e.Key == Key.Space)
            {
                Camera.IsOrtho = !Camera.IsOrtho;
                if (Camera.IsOrtho)
                    Reset();
                else
                    Camera.UploadToGPU();
            }
        }
    }
}
