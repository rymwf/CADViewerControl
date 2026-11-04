using System;
using System.Drawing.Text;
using System.Drawing;
using System.Drawing.Drawing2D;

using CadViewer3D.Mathematics;

namespace CadViewer3D.Load
{
    internal class FontLoader
    {
        // DXF styles use English family names while Windows may expose only the localized family name.
        private static readonly string[][] LocalizedFontAliases =
        [
            ["SimSun", "宋体"],
            ["NSimSun", "新宋体"],
            ["FangSong", "仿宋"],
            ["KaiTi", "楷体"],
            ["SimHei", "黑体"],
            ["Microsoft YaHei", "Microsoft YaHei UI", "微软雅黑", "微软雅黑 UI"],
            ["MingLiU", "細明體"],
            ["PMingLiU", "新細明體"]
        ];

        public static bool HasFont(string font)
        {
            using var fonts = new InstalledFontCollection();
            return FindFontFamily(fonts, font) != null;
        }

        public static Font GetFont(string font, float size)
        {
            using var fonts = new InstalledFontCollection();
            var family = FindFontFamily(fonts, font);
            return family == null
                ? new Font(FontFamily.GenericSansSerif, size)
                : new Font(family, size);
        }

        private static FontFamily? FindFontFamily(InstalledFontCollection fonts, string font)
        {
            foreach (var family in fonts.Families)
            {
                if (string.Equals(family.Name, font, StringComparison.OrdinalIgnoreCase))
                    return family;
            }

            foreach (var aliasGroup in LocalizedFontAliases)
            {
                if (!aliasGroup.Any(alias => string.Equals(alias, font, StringComparison.OrdinalIgnoreCase)))
                    continue;

                foreach (var family in fonts.Families)
                {
                    if (aliasGroup.Any(alias => string.Equals(family.Name, alias, StringComparison.OrdinalIgnoreCase)))
                        return family;
                }
            }

            return null;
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


