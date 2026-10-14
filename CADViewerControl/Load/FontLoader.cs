using System;
using System.Drawing.Text;
using System.Drawing;
using System.Drawing.Drawing2D;

using MAS.DxfViewer3D.Mathematics;

namespace MAS.DxfViewer3D.Load
{
    internal class FontLoader
    {
        public static bool HasFont(string font)
        {
            using InstalledFontCollection fonts = new InstalledFontCollection();
            foreach (var f in fonts.Families)
            {
                if (string.Equals(f.Name, font, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        public static Font GetFont(string font, float size)
        {
            if (HasFont(font))
                return new Font(font, size);
            return new Font(FontFamily.GenericSansSerif, size);  // fallback
        }


        //return 2d vertex positions
        public static float[] GetFontPath(string text, string fontName, float size)
        {
            using var font = GetFont(fontName, size);

            using GraphicsPath path = new GraphicsPath();
            path.AddString(
                text,                  // 文本
                font.FontFamily,              // 字体
                (int)font.Style,              // 字体样式
                font.Size,                    // 大小
                new Point(0, 0),              // 位置
                StringFormat.GenericDefault   // 格式
            );

            var bounds = path.GetBounds();

            PointF[] points = path.PathPoints;


            List<List<PointF>> subPaths = [];
            List<PointF> temp = [];
            for (int i = 0; i < path.PathPoints.Length; i++)
            {
                var p = path.PathPoints[i];
                temp.Add(new PointF(p.X, bounds.Height - p.Y + bounds.Y));
                if ((path.PathTypes[i] & (byte)PathPointType.CloseSubpath) != 0)
                {
                    subPaths.Add(temp);
                    temp = new List<PointF>();
                }
            }

            // Font outlines use both contour directions for glyphs and counters.
            Common.Triangulate(subPaths, LibTessDotNet.WindingRule.NonZero, out List<float> vertices);
            return vertices.ToArray();
        }

        public static float MeasureWidth(string text, string fontName, float size)
        {
            return MeasureBounds(text, fontName, size).Width;
        }

        public static RectangleF MeasureBounds(string text, string fontName, float size)
        {
            if (string.IsNullOrEmpty(text) || size <= 0)
                return RectangleF.Empty;

            using var font = GetFont(fontName, size);
            using var path = new GraphicsPath();
            path.AddString(
                text,
                font.FontFamily,
                (int)font.Style,
                font.Size,
                new Point(0, 0),
                StringFormat.GenericDefault);
            return path.GetBounds();
        }
    }
}


