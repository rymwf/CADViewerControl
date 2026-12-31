// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using DrawingPixelFormat = System.Drawing.Imaging.PixelFormat;
using ACadSharp;
using ACadSharp.Entities;
using CSMath;
using CadViewer3D.Mathematics;
using CadViewer3D.Scene;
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
        private const int PdfUnderlayMaximumRasterDimension = 2048;
        // PDF page boxes use default user-space units (1/72 inch). Underlay scale factors
        // apply to the unscaled page footprint in drawing units, with 72 points per unit.
        private const double PdfPagePointsPerUnit = 72.0;

        public EntityConversionStatus TryConvert(SceneGraph scene, Entity entity, Entity sourceEntity, LoadContext context) =>
            entity switch
            {
                Hatch hatch => HatchConversion.Convert(scene, hatch, context) ? EntityConversionStatus.Converted : EntityConversionStatus.NoGeometry,
                Insert insert => BlockInstancing.ConvertInsert(scene, insert, sourceEntity, context) ? EntityConversionStatus.Converted : EntityConversionStatus.NoGeometry,
                RasterImage image => ConvertRasterImage(scene, image, context) ? EntityConversionStatus.Converted : EntityConversionStatus.NoGeometry,
                PdfUnderlay underlay => ConvertPdfUnderlay(scene, underlay, context) ? EntityConversionStatus.Converted : EntityConversionStatus.NoGeometry,
                _ => EntityConversionStatus.NotHandled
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
            var unitSquare = CreateUnitSquareContour();
            var clipContour = TryBuildImageClipContour(image, width, height);
            var frameBoundary = clipContour ?? unitSquare;
            var uvTriangles = BuildRasterImageTriangles(image, width, height, unitSquare, clipContour);

            var loaded = false;
            var showImage = image.Flags.HasFlag(ImageDisplayFlags.ShowImage);
            if (showImage && uvTriangles.Count >= 3)
            {
                var textureIndex = -1;
                if (texture != null)
                {
                    textureIndex = scene.ImageTextures.Count;
                    scene.ImageTextures.Add(texture);
                }

                var mesh = GeometryWriter.BeginMesh(
                    scene,
                    layer,
                    image,
                    GeometryPrimitive.Triangles,
                    textureIndex >= 0
                        ? Common.PackUnorm4x8(255, 255, 255, StyleResolver.GetAlpha(image.Layer, image.Transparency))
                        : Common.PackUnorm4x8(180, 180, 180, StyleResolver.GetAlpha(image.Layer, image.Transparency)));
                mesh.RenderState.TextureIndex = textureIndex;
                mesh.RenderState.Role = GeometryRenderRole.RasterImage;
                mesh.RenderState.EdgePolicy = GeometryEdgePolicy.Suppress;
                var uVec = DxfCoordinateMap.MapVector(image.UVector);
                var vVec = DxfCoordinateMap.MapVector(image.VVector);
                var planeNormal = Vec3.Cross(uVec, vVec);
                planeNormal = planeNormal.LengthSquared > 1e-12f ? planeNormal.Normalized() : Vec3.UnitZ;
                foreach (var (position, uv) in uvTriangles)
                    scene.Vertices.Add(new ViewerVertex(position, planeNormal, uv));
                mesh.vertexCount = (uint)uvTriangles.Count;
                if (textureIndex < 0)
                    GeometryWriter.AddIssue(context, image, image, DxfLoadIssueKind.StyleDegraded, "Image placement was rendered as a footprint because its raster resource could not be loaded.");
                loaded = true;
            }

            // AutoCAD IMAGEFRAME 1/2 (RASTERVARIABLES group 70): draw the full image or clip boundary frame.
            if (context.DisplayImageFrames && frameBoundary.Count >= 3)
            {
                var frameSegments = new List<Vec3>(frameBoundary.Count * 2);
                for (var index = 0; index < frameBoundary.Count; index++)
                {
                    var start = frameBoundary[index];
                    var end = frameBoundary[(index + 1) % frameBoundary.Count];
                    frameSegments.Add(ImagePosition(image, width, height, start.X, start.Y));
                    frameSegments.Add(ImagePosition(image, width, height, end.X, end.Y));
                }

                loaded |= GeometryWriter.AddLineSegments(
                    scene,
                    layer,
                    frameSegments,
                    image,
                    GeometryRenderRole.Standard);
            }

            return loaded;
        }

        private static List<PointF> CreateUnitSquareContour() =>
        [
            new PointF(0f, 0f),
            new PointF(1f, 0f),
            new PointF(1f, 1f),
            new PointF(0f, 1f)
        ];

        /// <summary>
        /// Maps DXF canonical image clip coordinates (group 14/24, where (0, 0) is the center of the
        /// top-left pixel and (-0.5, -0.5)..(width-0.5, height-0.5) spans the full image) into
        /// bottom-left-origin texture UV coordinates matching <see cref="ImagePosition"/>.
        /// </summary>
        private static PointF MapImageClipVertexToUv(XY point, double width, double height) =>
            new((float)((point.X + 0.5) / width), (float)((height - 0.5 - point.Y) / height));

        private static List<PointF>? TryBuildImageClipContour(RasterImage image, double width, double height)
        {
            if (!image.ClippingState || image.ClipBoundaryVertices == null || image.ClipBoundaryVertices.Count < 2)
                return null;

            if (image.ClipBoundaryVertices.Count == 2)
            {
                var first = MapImageClipVertexToUv(image.ClipBoundaryVertices[0], width, height);
                var second = MapImageClipVertexToUv(image.ClipBoundaryVertices[1], width, height);
                var minU = MathF.Min(first.X, second.X);
                var maxU = MathF.Max(first.X, second.X);
                var minV = MathF.Min(first.Y, second.Y);
                var maxV = MathF.Max(first.Y, second.Y);
                return
                [
                    new PointF(minU, minV),
                    new PointF(maxU, minV),
                    new PointF(maxU, maxV),
                    new PointF(minU, maxV)
                ];
            }

            var contour = new List<PointF>(image.ClipBoundaryVertices.Count);
            foreach (var vertex in image.ClipBoundaryVertices)
            {
                var mapped = MapImageClipVertexToUv(vertex, width, height);
                if (contour.Count > 0 && AreNearlyEqual(contour[^1], mapped))
                    continue;
                contour.Add(mapped);
            }

            if (contour.Count > 1 && AreNearlyEqual(contour[0], contour[^1]))
                contour.RemoveAt(contour.Count - 1);

            return contour.Count >= 3 ? contour : null;
        }

        private static List<(Vec3 Position, Vec2 Uv)> BuildRasterImageTriangles(
            RasterImage image,
            double width,
            double height,
            List<PointF> unitSquare,
            List<PointF>? clipContour)
        {
            var uvTriangles = new List<(Vec3 Position, Vec2 Uv)>();
            if (clipContour == null)
            {
                AddFullUnitSquareTriangles(uvTriangles, image, width, height);
                return uvTriangles;
            }

            var area = SignedArea(clipContour);
            if (MathF.Abs(area) <= 1e-9f)
            {
                if (image.ClipMode == ClipMode.Inside)
                    AddFullUnitSquareTriangles(uvTriangles, image, width, height);
                return uvTriangles;
            }

            var orientedClip = new List<PointF>(clipContour);
            var windingRule = LibTessDotNet.WindingRule.AbsGeqTwo;
            if (image.ClipMode == ClipMode.Inside)
            {
                // Inverted clip: unit square (+1) minus CW clip boundary (-1) with Positive rule.
                if (area > 0f)
                    orientedClip.Reverse();
                windingRule = LibTessDotNet.WindingRule.Positive;
            }
            else if (area < 0f)
            {
                // Normal clip: unit square (+1) intersected with CCW clip boundary (+1) via AbsGeqTwo.
                orientedClip.Reverse();
            }

            try
            {
                Common.Triangulate([unitSquare, orientedClip], windingRule, out var tessellated);
                foreach (var pair in tessellated.Chunk(2))
                {
                    if (pair.Length < 2)
                        break;
                    var uv = new Vec2(pair[0], pair[1]);
                    uvTriangles.Add((ImagePosition(image, width, height, uv.X, uv.Y), uv));
                }
            }
            catch (InvalidOperationException)
            {
                // Keep loading if a malformed clip boundary cannot be tessellated.
            }

            return uvTriangles;
        }

        private static void AddFullUnitSquareTriangles(
            List<(Vec3 Position, Vec2 Uv)> uvTriangles,
            RasterImage image,
            double width,
            double height)
        {
            var uv00 = new Vec2(0, 0);
            var uv10 = new Vec2(1, 0);
            var uv11 = new Vec2(1, 1);
            var uv01 = new Vec2(0, 1);
            uvTriangles.AddRange([
                (ImagePosition(image, width, height, uv00.X, uv00.Y), uv00),
                (ImagePosition(image, width, height, uv10.X, uv10.Y), uv10),
                (ImagePosition(image, width, height, uv11.X, uv11.Y), uv11),
                (ImagePosition(image, width, height, uv00.X, uv00.Y), uv00),
                (ImagePosition(image, width, height, uv11.X, uv11.Y), uv11),
                (ImagePosition(image, width, height, uv01.X, uv01.Y), uv01)
            ]);
        }

        private static float SignedArea(IReadOnlyList<PointF> contour)
        {
            double area = 0;
            for (var index = 0; index < contour.Count; index++)
            {
                var current = contour[index];
                var next = contour[(index + 1) % contour.Count];
                area += (double)current.X * next.Y - (double)next.X * current.Y;
            }

            return (float)(area * 0.5);
        }

        private static bool AreNearlyEqual(PointF first, PointF second) =>
            MathF.Abs(first.X - second.X) <= 1e-6f &&
            MathF.Abs(first.Y - second.Y) <= 1e-6f;

        private static Vec3 ImagePosition(RasterImage image, double width, double height, float u, float v) =>
            DxfCoordinateMap.Map(new XYZ(
                image.InsertPoint.X + image.UVector.X * width * u + image.VVector.X * height * v,
                image.InsertPoint.Y + image.UVector.Y * width * u + image.VVector.Y * height * v,
                image.InsertPoint.Z + image.UVector.Z * width * u + image.VVector.Z * height * v));

        private static ViewerImageTexture LoadImageTexture(string path, RasterImage image)
        {
            using var source = new Bitmap(path);
            return CreateImageTexture(
                source,
                (image.Contrast + 50.0) / 100.0,
                (image.Brightness - 50.0) * 2.55,
                Math.Clamp(image.Fade / 100.0, 0.0, 1.0));
        }

        private static ViewerImageTexture CreateImageTexture(Bitmap source, double contrast, double brightness, double fade)
        {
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
                contrast = Math.Clamp(contrast, 0.0, 2.0);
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
            if ((underlay.Flags & UnderlayDisplayFlags.ShowUnderlay) == 0)
                return true;

            var layer = GeometryWriter.GetLayer(scene, underlay.Layer?.Name);
            var clipContour = TryBuildPdfUnderlayClipContour(underlay);
            var pagePath = underlay.Definition?.File;
            var resourcePath = string.IsNullOrWhiteSpace(pagePath)
                ? null
                : DXFLoader.ResolvePath(context.BaseDirectory, pagePath);
            if (string.IsNullOrWhiteSpace(resourcePath) || !File.Exists(resourcePath))
            {
                GeometryWriter.AddIssue(
                    context,
                    underlay,
                    underlay,
                    DxfLoadIssueKind.MissingExternalResource,
                    $"PDF underlay resource '{pagePath}' was not found.");
                return DrawPdfUnderlayClipBoundary(scene, layer, underlay, context, clipContour);
            }

            var renderer = PdfUnderlayRendering.Resolve(context.PdfUnderlayRenderer, context.AllowDefaultPdfUnderlayRenderer);
            if (renderer == null)
            {
                GeometryWriter.AddIssue(
                    context,
                    underlay,
                    underlay,
                    DxfLoadIssueKind.StyleDegraded,
                    $"PDF underlay '{pagePath}' could not be rendered because no IPdfUnderlayRenderer is registered. Install CADViewerControl.PdfUnderlay or set CADViewerControl.PdfUnderlayRenderer.");
                return DrawPdfUnderlayClipBoundary(scene, layer, underlay, context, clipContour);
            }

            try
            {
                var pageNumber = ParsePdfPageNumber(underlay.Definition?.Page);
                var pageIndex = pageNumber - 1;
                const long maxPdfBytes = 64L * 1024 * 1024;
                if (!context.PdfFileBytesCache.TryGetValue(resourcePath, out var pdfBytes))
                {
                    var fileLength = new FileInfo(resourcePath).Length;
                    if (fileLength > maxPdfBytes)
                        throw new InvalidDataException($"PDF file size {fileLength} bytes exceeds the {maxPdfBytes}-byte limit.");
                    pdfBytes = File.ReadAllBytes(resourcePath);
                    context.PdfFileBytesCache[resourcePath] = pdfBytes;
                }
                var rendered = renderer.RenderPage(
                    pdfBytes,
                    pageIndex,
                    PdfUnderlayMaximumRasterDimension,
                    (underlay.Flags & UnderlayDisplayFlags.Monochrome) != 0);
                if (rendered == null ||
                    rendered.PixelWidth <= 0 ||
                    rendered.PixelHeight <= 0 ||
                    !double.IsFinite(rendered.PageWidthPoints) ||
                    rendered.PageWidthPoints <= 0 ||
                    !double.IsFinite(rendered.PageHeightPoints) ||
                    rendered.PageHeightPoints <= 0)
                    throw new InvalidDataException($"PDF page {pageNumber} has an invalid rendered image or page size.");
                var expectedPixelBytes = checked(rendered.PixelWidth * rendered.PixelHeight * 4);
                if (rendered.RgbaPixels == null || rendered.RgbaPixels.Length != expectedPixelBytes)
                    throw new InvalidDataException($"PDF page {pageNumber} returned an invalid RGBA pixel buffer length.");

                var pageWidth = rendered.PageWidthPoints / PdfPagePointsPerUnit;
                var pageHeight = rendered.PageHeightPoints / PdfPagePointsPerUnit;
                var texture = CreateImageTextureFromRgba(
                    rendered.PixelWidth,
                    rendered.PixelHeight,
                    rendered.RgbaPixels,
                    underlay.Contrast / 100.0,
                    0,
                    Math.Clamp(underlay.Fade / 100.0, 0.0, 1.0));
                var uvTriangles = BuildPdfUnderlayTriangles(underlay, pageWidth, pageHeight, clipContour);
                var loaded = uvTriangles.Count >= 3;
                if (loaded)
                {
                    var underlayNormal = DxfCoordinateMap.MapVector(underlay.Normal);
                    underlayNormal = underlayNormal.LengthSquared > 1e-12f ? underlayNormal.Normalized() : Vec3.UnitZ;
                    var flipWinding = underlay.XScale * underlay.YScale < 0;
                    if (flipWinding)
                    {
                        for (var i = 0; i + 2 < uvTriangles.Count; i += 3)
                            (uvTriangles[i + 1], uvTriangles[i + 2]) = (uvTriangles[i + 2], uvTriangles[i + 1]);
                    }
                    // Placeholder and frame are created before the page so the opaque page
                    // content covers them in 2D Wireframe while the frame stays visible when
                    // the content is hidden by other visual styles.
                    AddPdfUnderlayPlaceholder(scene, layer, underlay, uvTriangles, underlayNormal);
                    AddPdfUnderlayFrame(scene, layer, underlay, pageWidth, pageHeight, clipContour);
                    var textureIndex = scene.ImageTextures.Count;
                    scene.ImageTextures.Add(texture);
                    var mesh = GeometryWriter.BeginMesh(
                        scene,
                        layer,
                        underlay,
                        GeometryPrimitive.Triangles,
                        Common.PackUnorm4x8(255, 255, 255, StyleResolver.GetAlpha(underlay.Layer, underlay.Transparency)));
                    mesh.RenderState.TextureIndex = textureIndex;
                    mesh.RenderState.Role = GeometryRenderRole.PdfUnderlay;
                    mesh.RenderState.EdgePolicy = GeometryEdgePolicy.Suppress;
                    foreach (var (position, uv) in uvTriangles)
                        scene.Vertices.Add(new ViewerVertex(position, underlayNormal, uv));
                    mesh.vertexCount = (uint)uvTriangles.Count;
                }

                return loaded;
            }
            catch (Exception exception)
            {
                GeometryWriter.AddIssue(
                    context,
                    underlay,
                    underlay,
                    DxfLoadIssueKind.ConversionFailed,
                    $"PDF underlay resource '{resourcePath}' could not be rendered: {exception.Message}");
                return DrawPdfUnderlayClipBoundary(scene, layer, underlay, context, clipContour);
            }
        }

        private static int ParsePdfPageNumber(string? page)
        {
            if (!int.TryParse(page, NumberStyles.None, CultureInfo.InvariantCulture, out var pageNumber) || pageNumber < 1)
                throw new InvalidDataException($"PDF page value '{page}' is not a positive page number.");
            return pageNumber;
        }

        private static ViewerImageTexture CreateImageTextureFromRgba(
            int width,
            int height,
            byte[] sourceRgba,
            double contrast,
            double brightness,
            double fade)
        {
            var rgba = new byte[width * height * 4];
            var stride = width * 4;
            contrast = Math.Clamp(contrast, 0.0, 2.0);
            for (var y = 0; y < height; y++)
            {
                var destinationY = height - 1 - y;
                var sourceRowOffset = y * stride;
                var targetRowOffset = destinationY * stride;
                for (var x = 0; x < width; x++)
                {
                    var sourceOffset = sourceRowOffset + x * 4;
                    var targetOffset = targetRowOffset + x * 4;
                    rgba[targetOffset] = AdjustPixel(sourceRgba[sourceOffset], contrast, brightness, fade);
                    rgba[targetOffset + 1] = AdjustPixel(sourceRgba[sourceOffset + 1], contrast, brightness, fade);
                    rgba[targetOffset + 2] = AdjustPixel(sourceRgba[sourceOffset + 2], contrast, brightness, fade);
                    rgba[targetOffset + 3] = sourceRgba[sourceOffset + 3];
                }
            }

            return new ViewerImageTexture(width, height, rgba);
        }

        private static List<PointF>? TryBuildPdfUnderlayClipContour(PdfUnderlay underlay)
        {
            if ((underlay.Flags & UnderlayDisplayFlags.ClippingOn) == 0 ||
                underlay.ClipBoundaryVertices == null ||
                underlay.ClipBoundaryVertices.Count < 2)
                return null;

            if (underlay.ClipBoundaryVertices.Count == 2)
            {
                var lowerLeft = underlay.ClipBoundaryVertices[0];
                var upperRight = underlay.ClipBoundaryVertices[1];
                return
                [
                    new PointF((float)lowerLeft.X, (float)lowerLeft.Y),
                    new PointF((float)upperRight.X, (float)lowerLeft.Y),
                    new PointF((float)upperRight.X, (float)upperRight.Y),
                    new PointF((float)lowerLeft.X, (float)upperRight.Y)
                ];
            }

            var contour = new List<PointF>(underlay.ClipBoundaryVertices.Count);
            foreach (var vertex in underlay.ClipBoundaryVertices)
            {
                var mapped = new PointF((float)vertex.X, (float)vertex.Y);
                if (contour.Count == 0 || !AreNearlyEqual(contour[^1], mapped))
                    contour.Add(mapped);
            }

            if (contour.Count > 1 && AreNearlyEqual(contour[0], contour[^1]))
                contour.RemoveAt(contour.Count - 1);
            return contour.Count >= 3 ? contour : null;
        }

        private static List<(Vec3 Position, Vec2 Uv)> BuildPdfUnderlayTriangles(
            PdfUnderlay underlay,
            double pageWidth,
            double pageHeight,
            List<PointF>? clipContour)
        {
            var uvTriangles = new List<(Vec3 Position, Vec2 Uv)>();
            var unitSquare = CreateUnitSquareContour();
            if (clipContour == null)
            {
                AddFullPdfUnderlayTriangles(uvTriangles, underlay, pageWidth, pageHeight);
                return uvTriangles;
            }

            var normalizedClip = clipContour
                .Select(point => new PointF((float)(point.X / pageWidth), (float)(point.Y / pageHeight)))
                .ToList();
            var area = SignedArea(normalizedClip);
            if (MathF.Abs(area) <= 1e-9f)
            {
                if ((underlay.Flags & UnderlayDisplayFlags.ClipInsideMode) != 0)
                    AddFullPdfUnderlayTriangles(uvTriangles, underlay, pageWidth, pageHeight);
                return uvTriangles;
            }

            var orientedClip = new List<PointF>(normalizedClip);
            var windingRule = LibTessDotNet.WindingRule.AbsGeqTwo;
            if ((underlay.Flags & UnderlayDisplayFlags.ClipInsideMode) != 0)
            {
                if (area > 0f)
                    orientedClip.Reverse();
                windingRule = LibTessDotNet.WindingRule.Positive;
            }
            else if (area < 0f)
            {
                orientedClip.Reverse();
            }

            try
            {
                Common.Triangulate([unitSquare, orientedClip], windingRule, out var tessellated);
                foreach (var pair in tessellated.Chunk(2))
                {
                    if (pair.Length < 2)
                        break;
                    var uv = new Vec2(pair[0], pair[1]);
                    uvTriangles.Add((PdfUnderlayPosition(underlay, pageWidth, pageHeight, uv.X, uv.Y), uv));
                }
            }
            catch (InvalidOperationException)
            {
                // A malformed clipping polygon does not prevent loading other drawing entities.
            }

            return uvTriangles;
        }

        private static void AddFullPdfUnderlayTriangles(
            List<(Vec3 Position, Vec2 Uv)> uvTriangles,
            PdfUnderlay underlay,
            double pageWidth,
            double pageHeight)
        {
            var uv00 = new Vec2(0, 0);
            var uv10 = new Vec2(1, 0);
            var uv11 = new Vec2(1, 1);
            var uv01 = new Vec2(0, 1);
            uvTriangles.AddRange([
                (PdfUnderlayPosition(underlay, pageWidth, pageHeight, uv00.X, uv00.Y), uv00),
                (PdfUnderlayPosition(underlay, pageWidth, pageHeight, uv10.X, uv10.Y), uv10),
                (PdfUnderlayPosition(underlay, pageWidth, pageHeight, uv11.X, uv11.Y), uv11),
                (PdfUnderlayPosition(underlay, pageWidth, pageHeight, uv00.X, uv00.Y), uv00),
                (PdfUnderlayPosition(underlay, pageWidth, pageHeight, uv11.X, uv11.Y), uv11),
                (PdfUnderlayPosition(underlay, pageWidth, pageHeight, uv01.X, uv01.Y), uv01)
            ]);
        }

        private static void AddPdfUnderlayPlaceholder(
            SceneGraph scene,
            ViewerLayer layer,
            PdfUnderlay underlay,
            IReadOnlyList<(Vec3 Position, Vec2 Uv)> uvTriangles,
            Vec3 normal)
        {
            if (uvTriangles.Count < 3)
                return;

            var mesh = GeometryWriter.BeginMesh(scene, layer, underlay, GeometryPrimitive.Triangles);
            mesh.RenderState.Role = GeometryRenderRole.PdfUnderlayPlaceholder;
            mesh.RenderState.EdgePolicy = GeometryEdgePolicy.Suppress;
            foreach (var (position, _) in uvTriangles)
                scene.Vertices.Add(new ViewerVertex(position, normal));
            mesh.vertexCount = (uint)uvTriangles.Count;
        }

        private static void AddPdfUnderlayFrame(
            SceneGraph scene,
            ViewerLayer layer,
            PdfUnderlay underlay,
            double pageWidth,
            double pageHeight,
            List<PointF>? clipContour)
        {
            var contour = clipContour == null
                ? CreateUnitSquareContour()
                : clipContour
                    .Select(point => new PointF((float)(point.X / pageWidth), (float)(point.Y / pageHeight)))
                    .ToList();
            if (contour.Count < 2)
                return;

            var segments = new List<Vec3>(contour.Count * 2);
            for (var index = 0; index < contour.Count; index++)
            {
                var start = contour[index];
                var end = contour[(index + 1) % contour.Count];
                if (AreNearlyEqual(start, end))
                    continue;
                segments.Add(PdfUnderlayPosition(underlay, pageWidth, pageHeight, start.X, start.Y));
                segments.Add(PdfUnderlayPosition(underlay, pageWidth, pageHeight, end.X, end.Y));
            }

            if (segments.Count >= 2)
                GeometryWriter.AddLineSegments(scene, layer, segments, underlay, GeometryRenderRole.PdfUnderlayFrame);
        }

        private static Vec3 PdfUnderlayPosition(PdfUnderlay underlay, double pageWidth, double pageHeight, float u, float v) =>
            DxfCoordinateMap.Map(DxfCoordinateMap.AddPlanarOffsetToWorld(
                underlay.InsertPoint,
                pageWidth * underlay.XScale * u,
                pageHeight * underlay.YScale * v,
                Common.Rad2Deg(underlay.Rotation),
                underlay.Normal));

        private static bool DrawPdfUnderlayClipBoundary(
            SceneGraph scene,
            ViewerLayer layer,
            PdfUnderlay underlay,
            LoadContext context,
            List<PointF>? clipContour)
        {
            if (clipContour == null)
                return false;

            var points = clipContour
                .Select(point => DxfCoordinateMap.Map(DxfCoordinateMap.AddPlanarOffsetToWorld(
                    underlay.InsertPoint,
                    point.X * underlay.XScale,
                    point.Y * underlay.YScale,
                    Common.Rad2Deg(underlay.Rotation),
                    underlay.Normal)))
                .ToList();
            var loaded = GeometryWriter.AddLineStrip(scene, layer, points, underlay, true);
            if (loaded)
            {
                GeometryWriter.AddIssue(
                    context,
                    underlay,
                    underlay,
                    DxfLoadIssueKind.StyleDegraded,
                    "PDF underlay content could not be rendered; its clip boundary is shown.");
            }
            return loaded;
        }
    }
}
