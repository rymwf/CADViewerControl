using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using OpenTK.Graphics.OpenGL;
using DrawingPixelFormat = System.Drawing.Imaging.PixelFormat;
using OpenTK.Mathematics;
using ACadSharp;
using ACadSharp.Entities;
using CSMath;
using GpuVector3 = OpenTK.Mathematics.Vector3;
using CadViewer3D.Mathematics;
using GeometryEdgePolicy = CadViewer3D.Scene.GeometryEdgePolicy;
using SceneGraph = CadViewer3D.Scene.Scene;
using ViewerLayer = CadViewer3D.Scene.Layer;
using ViewerMesh = CadViewer3D.Scene.SceneGeometry;
using ViewerVertex = CadViewer3D.Scene.Vertex;
using ViewerImageTexture = CadViewer3D.Scene.SceneImageTexture;
using CadViewer3D;

namespace CadViewer3D.Load
{
    internal sealed class BlockEntityConverter : IEntityConverter
    {
        public bool TryConvert(SceneGraph scene, Entity entity, Entity sourceEntity, LoadContext context) =>
            entity switch
            {
                Hatch hatch => HatchConversion.Convert(scene, hatch, context),
                Insert insert => BlockInstancing.ConvertInsert(scene, insert, sourceEntity, context),
                RasterImage image => ConvertRasterImage(scene, image, context),
                PdfUnderlay underlay => ConvertPdfUnderlay(scene, underlay, context),
                _ => false
            };

        private static bool ConvertRasterImage(SceneGraph scene, RasterImage image, LoadContext context)
        {
            var resourcePath = image.Definition == null ? null : DXFLoader.ResolvePath(context.BaseDirectory, image.Definition.FileName);
            ViewerImageTexture? texture = null;
            if (!string.IsNullOrWhiteSpace(resourcePath) && File.Exists(resourcePath))
            {
                try
                {
                    texture = LoadImageTexture(resourcePath, image);
                }
                catch (Exception exception)
                {
                    GeometryWriter.AddIssue(context, image, image, DxfLoadIssueKind.MissingExternalResource, $"Image '{resourcePath}' could not be decoded: {exception.Message}");
                }
            }
            else
            {
                GeometryWriter.AddIssue(context, image, image, DxfLoadIssueKind.MissingExternalResource, $"Image resource '{image.Definition?.FileName}' was not found.");
            }

            var layer = GeometryWriter.GetLayer(scene, image.Layer?.Name);
            var width = image.Size.X > 0 ? image.Size.X : image.Definition?.Size.X ?? 1;
            var height = image.Size.Y > 0 ? image.Size.Y : image.Definition?.Size.Y ?? 1;
            var definitionWidth = Math.Max(1, image.Definition?.Size.X ?? (int)width);
            var definitionHeight = Math.Max(1, image.Definition?.Size.Y ?? (int)height);
            var textureIndex = -1;
            if (texture != null)
            {
                textureIndex = scene.ImageTextures.Count;
                scene.ImageTextures.Add(texture);
            }

            var uvTriangles = new List<(GpuVector3 Position, Vector2 Uv)>();
            var clipBoundary = image.ClippingState ? image.ClipBoundaryVertices : null;
            if (clipBoundary != null && clipBoundary.Count >= 3)
            {
                var contour = clipBoundary.Select(point => new PointF((float)(point.X / definitionWidth), (float)(point.Y / definitionHeight))).ToList();
                Common.Triangulate([contour], LibTessDotNet.WindingRule.Positive, out var tessellated);
                foreach (var pair in tessellated.Chunk(2))
                {
                    var uv = new Vector2(pair[0], pair[1]);
                    uvTriangles.Add((ImagePosition(image, width, height, uv.X, uv.Y), uv));
                }
            }
            else
            {
                var uv00 = new Vector2(0, 0);
                var uv10 = new Vector2(1, 0);
                var uv11 = new Vector2(1, 1);
                var uv01 = new Vector2(0, 1);
                uvTriangles.AddRange([
                    (ImagePosition(image, width, height, uv00.X, uv00.Y), uv00),
                    (ImagePosition(image, width, height, uv10.X, uv10.Y), uv10),
                    (ImagePosition(image, width, height, uv11.X, uv11.Y), uv11),
                    (ImagePosition(image, width, height, uv00.X, uv00.Y), uv00),
                    (ImagePosition(image, width, height, uv11.X, uv11.Y), uv11),
                    (ImagePosition(image, width, height, uv01.X, uv01.Y), uv01)
                ]);
            }

            if (uvTriangles.Count < 3)
                return false;

            var mesh = GeometryWriter.BeginMesh(
                scene,
                layer,
                image,
                PrimitiveType.Triangles,
                textureIndex >= 0
                    ? Common.PackUnorm4x8(255, 255, 255, StyleResolver.GetAlpha(image.Layer, image.Transparency))
                    : Common.PackUnorm4x8(180, 180, 180, StyleResolver.GetAlpha(image.Layer, image.Transparency)));
            mesh.RenderState.TextureIndex = textureIndex;
            mesh.RenderState.EdgePolicy = GeometryEdgePolicy.Suppress;
            foreach (var (position, uv) in uvTriangles)
                scene.Vertices.Add(new ViewerVertex(position, Vector3.UnitZ, uv));
            mesh.vertexCount = (uint)uvTriangles.Count;
            if (textureIndex < 0)
                GeometryWriter.AddIssue(context, image, image, DxfLoadIssueKind.StyleDegraded, "Image placement was rendered as a footprint because its raster resource could not be loaded.");
            return true;
        }

        private static GpuVector3 ImagePosition(RasterImage image, double width, double height, float u, float v) =>
            DxfCoordinateMap.Map(new XYZ(
                image.InsertPoint.X + image.UVector.X * width * u + image.VVector.X * height * v,
                image.InsertPoint.Y + image.UVector.Y * width * u + image.VVector.Y * height * v,
                image.InsertPoint.Z + image.UVector.Z * width * u + image.VVector.Z * height * v));

        private static ViewerImageTexture LoadImageTexture(string path, RasterImage image)
        {
            using var source = new Bitmap(path);
            using var bitmap = new Bitmap(source.Width, source.Height, DrawingPixelFormat.Format32bppArgb);
            using (var graphics = Graphics.FromImage(bitmap))
                graphics.DrawImage(source, 0, 0, source.Width, source.Height);

            var bounds = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
            var data = bitmap.LockBits(bounds, ImageLockMode.ReadOnly, DrawingPixelFormat.Format32bppArgb);
            try
            {
                var sourcePixels = new byte[Math.Abs(data.Stride) * data.Height];
                Marshal.Copy(data.Scan0, sourcePixels, 0, sourcePixels.Length);
                var rgba = new byte[bitmap.Width * bitmap.Height * 4];
                var contrast = Math.Clamp((image.Contrast + 50.0) / 100.0, 0.0, 2.0);
                var brightness = (image.Brightness - 50.0) * 2.55;
                var fade = Math.Clamp(image.Fade / 100.0, 0.0, 1.0);
                for (var y = 0; y < bitmap.Height; y++)
                {
                    var sourceY = data.Stride >= 0 ? y : bitmap.Height - 1 - y;
                    var destinationY = bitmap.Height - 1 - y;
                    for (var x = 0; x < bitmap.Width; x++)
                    {
                        var sourceOffset = sourceY * Math.Abs(data.Stride) + x * 4;
                        var targetOffset = (destinationY * bitmap.Width + x) * 4;
                        var blue = AdjustPixel(sourcePixels[sourceOffset], contrast, brightness, fade);
                        var green = AdjustPixel(sourcePixels[sourceOffset + 1], contrast, brightness, fade);
                        var red = AdjustPixel(sourcePixels[sourceOffset + 2], contrast, brightness, fade);
                        rgba[targetOffset] = red;
                        rgba[targetOffset + 1] = green;
                        rgba[targetOffset + 2] = blue;
                        rgba[targetOffset + 3] = sourcePixels[sourceOffset + 3];
                    }
                }

                return new ViewerImageTexture(bitmap.Width, bitmap.Height, rgba);
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
        }

        private static byte AdjustPixel(byte value, double contrast, double brightness, double fade)
        {
            var adjusted = Math.Clamp(((value - 127.5) * contrast) + 127.5 + brightness, 0.0, 255.0);
            adjusted = adjusted * (1.0 - fade) + 255.0 * fade;
            return (byte)Math.Clamp((int)Math.Round(adjusted), 0, 255);
        }

        private static bool ConvertPdfUnderlay(SceneGraph scene, PdfUnderlay underlay, LoadContext context)
        {
            var resourcePath = underlay.Definition == null ? null : DXFLoader.ResolvePath(context.BaseDirectory, underlay.Definition.File);
            if (string.IsNullOrWhiteSpace(resourcePath) || !File.Exists(resourcePath))
                GeometryWriter.AddIssue(context, underlay, underlay, DxfLoadIssueKind.MissingExternalResource, $"Underlay resource '{underlay.Definition?.File}' was not found.");

            var local = underlay.ClipBoundaryVertices;
            if (local == null || local.Count < 2)
            {
                GeometryWriter.AddIssue(context, underlay, underlay, DxfLoadIssueKind.StyleDegraded,
                    "PDF underlay has no explicit clip boundary; placeholder geometry was omitted.");
                return false;
            }

            GeometryWriter.AddIssue(context, underlay, underlay, DxfLoadIssueKind.StyleDegraded,
                "PDF underlay content is not rendered; its explicit clip boundary is shown.");
            if (local.Count == 2)
            {
                var lowerLeft = local[0];
                var upperRight = local[1];
                local =
                [
                    lowerLeft,
                    new XY(upperRight.X, lowerLeft.Y),
                    upperRight,
                    new XY(lowerLeft.X, upperRight.Y)
                ];
            }

            var points = local.Select(point => DxfCoordinateMap.Map(DxfCoordinateMap.AddPlanarOffsetToWorld(
                underlay.InsertPoint,
                point.X * underlay.XScale,
                point.Y * underlay.YScale,
                underlay.Rotation,
                underlay.Normal))).ToList();
            return GeometryWriter.AddLineStrip(scene, GeometryWriter.GetLayer(scene, underlay.Layer?.Name), points, underlay, true);
        }
    }
}