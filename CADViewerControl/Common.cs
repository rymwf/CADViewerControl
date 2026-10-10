using OpenTK.Graphics.OpenGL;
using System.Collections;
using System.Diagnostics;
using OpenTK.Mathematics;
using System.Drawing;
using LibTessDotNet;

namespace OpenTK.Wpf
{
    enum RenderMode
    {
        Line
    }
    enum LineType
    {
        ByLayer,
        ByBlock,
        Continuous,
        Center,
        DashDot,
        Dashed,
        Dot,
        GasLine,
        Fence,
        Batting,
    }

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

    internal class Common
    {

        public static float Deg2Rad(float deg)
        {
            return deg * 0.01745329252f;
        }
        public static double Deg2Rad(double deg)
        {
            return deg * 0.01745329252;
        }
        public static float Rad2Deg(float rad)
        {
            return rad * 57.29578f;
        }
        public static double Rad2Deg(double rad)
        {
            return rad * 57.29578f;
        }
        public static uint PackUnorm4x8(int r, int g, int b, int a)
        {
            return (uint)((a << 24) | (b << 16) | (g << 8) | r);
        }
        public static uint PackUnorm4x8(float r, float g, float b, float a)
        {
            var R = Math.Clamp((uint)r * 255, 0, 255);
            var G = Math.Clamp((uint)g * 255, 0, 255);
            var B = Math.Clamp((uint)b * 255, 0, 255);
            var A = Math.Clamp((uint)a * 255, 0, 255);

            return (A << 24) | (B << 16) | (G << 8) | R;
        }
        public static void Triangulate(List<List<PointF>> contours, out List<float> vertices)
        {
            Triangulate(contours, WindingRule.Positive, out vertices);
        }

        public static void Triangulate(
            List<List<PointF>> contours,
            WindingRule windingRule,
            out List<float> vertices)
        {
            vertices = new List<float>();
            var tess = new Tess();

            foreach (var contour in contours)
            {
                var contourVerts = new ContourVertex[contour.Count];
                for (int i = 0; i < contour.Count; i++)
                {
                    //contourVerts[i].Position = new Vec3 { X = contour[i].X, Y = -contour[i].Y, Z = 0 }; // Y 翻转
                    contourVerts[i].Position = new Vec3 { X = contour[i].X, Y = contour[i].Y, Z = 0 }; 
                }
                tess.AddContour(contourVerts, ContourOrientation.Original);
            }

            tess.Tessellate(windingRule, ElementType.Polygons, 3);

            foreach (var idx in tess.Elements)
            {
                vertices.Add(tess.Vertices[idx].Position.X);
                vertices.Add(tess.Vertices[idx].Position.Y);
            }
        }
    }

}
