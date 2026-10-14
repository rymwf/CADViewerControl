using OpenTK.Mathematics;

namespace MAS.DxfViewer3D.Mathematics
{
    struct Transform
    {
        public Quaternion Rotation = Quaternion.Identity;
        public Vector3 Translation = Vector3.Zero;
        public Vector3 Scale = Vector3.One;

        public Transform() { }

        public Matrix4 GetMatrix()
        {
            return Matrix4.CreateScale(Scale) * Matrix4.CreateFromQuaternion(Rotation) * Matrix4.CreateTranslation(Translation);
        }

        public static readonly Transform Identity = new Transform();
    }
}

