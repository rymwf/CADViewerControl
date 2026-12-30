# CADViewerControl.PdfUnderlay

Optional PDF underlay rendering extension package for **CADViewerControl**, backed by `PDFtoImage` (`SkiaSharp` + `PDFium`).

## Usage

Install alongside `CADViewerControl`:

```powershell
dotnet add package CADViewerControl.PdfUnderlay
```

When this package is referenced by the host application, `CADViewerControl` discovers and registers `PdfToImageUnderlayRenderer` automatically via `PdfUnderlayRendering.Default` the first time a `PDFUNDERLAY` entity is rendered. No initialization code is required.

You can also register or assign the renderer explicitly:

```csharp
using CadViewer3D.PdfUnderlay;

PdfUnderlaySupport.Register();
// Or per control:
viewer.PdfUnderlayRenderer = PdfToImageUnderlayRenderer.Instance;
```

## Licensing

`CADViewerControl.PdfUnderlay` is dual-licensed under **AGPL-3.0-only** and a separate commercial license for closed-source redistribution (see `LICENSE` and `NOTICE`). Third-party dependencies (`PDFtoImage`, `SkiaSharp`, `PDFium`) retain their own licenses under `LICENSES/`.
