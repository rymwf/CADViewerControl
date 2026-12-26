// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Drawing;
using LibTessDotNet;

namespace CadViewer3D.Mathematics
{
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
            static uint PackChannel(float value) =>
                float.IsFinite(value)
                    ? (uint)Math.Clamp((int)MathF.Round(Math.Clamp(value, 0f, 1f) * 255f), 0, 255)
                    : 0u;

            var R = PackChannel(r);
            var G = PackChannel(g);
            var B = PackChannel(b);
            var A = PackChannel(a);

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
                    contourVerts[i].Position = new LibTessDotNet.Vec3 { X = contour[i].X, Y = contour[i].Y, Z = 0f }; 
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

