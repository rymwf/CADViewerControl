// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Objects;
using CadViewer3D;
using CadViewer3D.Load;
using CadViewer3D.PdfUnderlay;
using CadViewer3D.Scene;
using CSMath;
using Xunit;
using SceneGraph = CadViewer3D.Scene.Scene;
using ViewerControl = CadViewer3D.CADViewerControl;

namespace CADViewerControl.Tests;

public sealed class PdfUnderlayDecouplingTests
{
    private sealed class FakePdfUnderlayRenderer : IPdfUnderlayRenderer
    {
        public int CallCount { get; private set; }
        public int LastPageIndex { get; private set; }
        public int LastMaxPixelDimension { get; private set; }
        public bool LastMonochrome { get; private set; }

        public PdfUnderlayPageImage RenderPage(byte[] pdfBytes, int pageIndex, int maxPixelDimension, bool monochrome)
        {
            CallCount++;
            LastPageIndex = pageIndex;
            LastMaxPixelDimension = maxPixelDimension;
            LastMonochrome = monochrome;

            // 2x2 top-to-bottom RGBA8888:
            // Row 0 (top): red (255,0,0,255), green (0,255,0,255)
            // Row 1 (bottom): blue (0,0,255,200), white (255,255,255,255)
            byte[] pixels =
            [
                255, 0, 0, 255, 0, 255, 0, 255,
                0, 0, 255, 200, 255, 255, 255, 255
            ];
            return new PdfUnderlayPageImage(2, 2, pixels, PageWidthPoints: 144.0, PageHeightPoints: 72.0);
        }
    }

    [Fact]
    public void CoreAssemblyDoesNotReferencePdfToImageOrSkiaSharp()
    {
        var referencedNames = typeof(ViewerControl).Assembly
            .GetReferencedAssemblies()
            .Select(name => name.Name)
            .ToArray();

        Assert.DoesNotContain(referencedNames, n => string.Equals(n, "PDFtoImage", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedNames, n => string.Equals(n, "SkiaSharp", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void PdfUnderlayDegradesGracefullyWithDiagnosticWhenNoRendererIsAvailable()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"cadviewer-pdf-decouple-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var pdfPath = Path.Combine(tempDir, "sample.pdf");
        var dxfPath = Path.Combine(tempDir, "underlay.dxf");
        try
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "sample.pdf"), pdfPath);
            var doc = new CadDocument(ACadVersion.AC1027);
            var definition = new PdfUnderlayDefinition { Name = "UnderlayPage", File = "sample.pdf", Page = "1" };
            doc.PdfDefinitions.Add(definition);
            var underlay = new PdfUnderlay(definition)
            {
                Flags = UnderlayDisplayFlags.ShowUnderlay | UnderlayDisplayFlags.ClippingOn,
                InsertPoint = new XYZ(0, 0, 0),
                XScale = 1,
                YScale = 1
            };
            underlay.ClipBoundaryVertices.Add(new XY(0, 0));
            underlay.ClipBoundaryVertices.Add(new XY(10, 5));
            doc.Entities.Add(underlay);
            DxfWriter.Write(dxfPath, doc);

            var outcome = DXFLoader.Load(dxfPath, pdfUnderlayRenderer: null, allowDefaultPdfUnderlayRenderer: false);
            using var scene = Assert.IsType<SceneGraph>(outcome.Scene);

            Assert.Equal(DxfLoadStatus.PartialSuccess, outcome.Result.Status);
            Assert.Contains(outcome.Result.Issues, issue =>
                issue.EntityType == "PDFUNDERLAY" &&
                issue.Kind == DxfLoadIssueKind.StyleDegraded &&
                issue.Message.Contains("IPdfUnderlayRenderer", StringComparison.Ordinal) &&
                issue.Message.Contains("CADViewerControl.PdfUnderlay", StringComparison.Ordinal));
            Assert.Empty(scene.ImageTextures);
            var boundary = Assert.Single(scene.Layers.SelectMany(l => l.Drawables), d => d.primitiveType == GeometryPrimitive.LineStrip);
            Assert.Equal(0f, boundary.AABB.Min.X, 3);
            Assert.Equal(10f, boundary.AABB.Max.X, 3);
            Assert.Equal(0f, boundary.AABB.Min.Y, 3);
            Assert.Equal(5f, boundary.AABB.Max.Y, 3);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void CustomPdfUnderlayRendererProducesExpectedTextureAndHonorsContrastAndFade()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"cadviewer-pdf-custom-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var pdfPath = Path.Combine(tempDir, "custom.pdf");
        var dxfPath = Path.Combine(tempDir, "custom.dxf");
        try
        {
            File.WriteAllBytes(pdfPath, [0x25, 0x50, 0x44, 0x46]); // %PDF stub; fake renderer ignores bytes
            var doc = new CadDocument(ACadVersion.AC1027);
            var definition = new PdfUnderlayDefinition { Name = "CustomPage", File = "custom.pdf", Page = "1" };
            doc.PdfDefinitions.Add(definition);
            doc.Entities.Add(new PdfUnderlay(definition)
            {
                Flags = UnderlayDisplayFlags.ShowUnderlay | UnderlayDisplayFlags.Monochrome,
                Contrast = 100,
                Fade = 50,
                InsertPoint = new XYZ(0, 0, 0),
                XScale = 1,
                YScale = 1
            });
            DxfWriter.Write(dxfPath, doc);

            var fake = new FakePdfUnderlayRenderer();
            var outcome = DXFLoader.Load(dxfPath, pdfUnderlayRenderer: fake, allowDefaultPdfUnderlayRenderer: false);
            using var scene = Assert.IsType<SceneGraph>(outcome.Scene);

            Assert.Equal(DxfLoadStatus.Success, outcome.Result.Status);
            Assert.Equal(1, fake.CallCount);
            Assert.Equal(0, fake.LastPageIndex);
            Assert.True(fake.LastMonochrome);
            Assert.Equal(2048, fake.LastMaxPixelDimension);

            // Page size 144x72 pts => 2x1 drawing units.
            var underlayMesh = Assert.Single(scene.Layers.SelectMany(l => l.Drawables), d => d.RenderState.Role == GeometryRenderRole.PdfUnderlay);
            Assert.Equal(2.0f, underlayMesh.AABB.Size().X, 3);
            Assert.Equal(1.0f, underlayMesh.AABB.Size().Y, 3);

            // Vertical flip: source row 1 (bottom, blue alpha=200) moves to GL row 0; fade=50 blends RGB halfway to 255 while keeping alpha=200.
            var texture = Assert.Single(scene.ImageTextures);
            Assert.Equal(2, texture.Width);
            Assert.Equal(2, texture.Height);
            Assert.Equal(128, texture.Pixels[0]);   // R: (0*0.5 + 255*0.5) = 127.5 -> 128
            Assert.Equal(128, texture.Pixels[1]);   // G
            Assert.Equal(255, texture.Pixels[2]);   // B: (255*0.5 + 255*0.5) = 255
            Assert.Equal(200, texture.Pixels[3]);   // A preserved

            // Source row 0 (top, red) moves to GL row 1 (offset 8).
            Assert.Equal(255, texture.Pixels[8]);
            Assert.Equal(128, texture.Pixels[9]);
            Assert.Equal(128, texture.Pixels[10]);
            Assert.Equal(255, texture.Pixels[11]);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ViewerControlPdfUnderlayRendererDependencyPropertyStoresValue()
    {
        RunOnSta(() =>
        {
            var viewer = new ViewerControl();
            Assert.Null(viewer.PdfUnderlayRenderer);
            var fake = new FakePdfUnderlayRenderer();
            viewer.SetValue(ViewerControl.PdfUnderlayRendererProperty, fake);
            Assert.Same(fake, viewer.PdfUnderlayRenderer);
            viewer.PdfUnderlayRenderer = null;
            Assert.Null(viewer.PdfUnderlayRenderer);
            viewer.Dispose();
        });
    }

    [Fact]
    public void PdfUnderlayExtensionAutoRegistersAndRendersSamplePdf()
    {
        PdfUnderlaySupport.Register();
        Assert.Same(PdfToImageUnderlayRenderer.Instance, PdfUnderlayRendering.Default);

        var pdfPath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "sample.pdf");
        var bytes = File.ReadAllBytes(pdfPath);
        var rendered = PdfUnderlayRendering.Default!.RenderPage(bytes, pageIndex: 0, maxPixelDimension: 256, monochrome: false);

        Assert.True(rendered.PixelWidth > 0);
        Assert.True(rendered.PixelHeight > 0);
        Assert.True(rendered.PageWidthPoints > 0);
        Assert.True(rendered.PageHeightPoints > 0);
        Assert.Equal(rendered.PixelWidth * rendered.PixelHeight * 4, rendered.RgbaPixels.Length);
    }

    private static void RunOnSta(Action action)
    {
        Exception? exception = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception error) { exception = error; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (exception != null)
            ExceptionDispatchInfo.Capture(exception).Throw();
    }
}
