# CADViewerControl

Embeddable read-only **WPF DXF viewer control** supporting AutoCAD DXF versions `AC1009`–`AC1032` (R11/R12–2018, ASCII and binary) with real-time OpenGL 4.5 rendering.

- **Target frameworks**: `net8.0-windows`, `net10.0-windows`
- **Runtime prerequisites**: Windows desktop session with OpenGL 4.5 and `WGL_NV_DX_interop` (initialization failures are reported via `InitializationFailed` / `InitializationError` without crashing the host).
- **Optional PDF underlay support**: Core `CADViewerControl` does **not** ship `PDFtoImage`, `SkiaSharp`, or `PDFium`. To render DXF `PDFUNDERLAY` entities, also install the optional `CADViewerControl.PdfUnderlay` package (or assign a custom `IPdfUnderlayRenderer`). Without it, `PDFUNDERLAY` degrades gracefully with a `StyleDegraded` diagnostic and preserves available clip boundaries.

## Quick Start

```xml
<Window xmlns:cad="clr-namespace:CadViewer3D;assembly=CADViewerControl">
    <cad:CADViewerControl x:Name="Viewer"
                          VisualStyle="TwoDWireframe"
                          ShowGrid="True"
                          RenderOnDemand="True" />
</Window>
```

```csharp
var result = await Viewer.LoadDxfAsync(@"C:\drawings\sample.dxf");
if (!result.IsSuccess)
    MessageBox.Show($"{result.ErrorCode}: {result.ErrorMessage}");
```

`CADViewerControl` automatically initializes on `Loaded` (`AutoInitialize="True"`), shows a safe placeholder in XAML designers, defaults to on-demand rendering (`RenderOnDemand="True"`), and isolates `OpenTK` / `GLWpfControl` behind WPF `Control` composition.

## Licensing

Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>

CADViewerControl source code and documentation are offered under **AGPL-3.0-only** (`LICENSE`). For closed-source embedding or redistribution outside AGPL terms, contact the copyright holder for a separate commercial license agreement.

Third-party components and bundled font/shape assets remain under their own licenses — retain `NOTICE` and the `LICENSES/` directory when redistributing. `LICENSE`, `NOTICE`, and `LICENSES/` are copied automatically to consumer build and publish outputs via `buildTransitive` MSBuild targets (set `<CADViewerControlCopyLicenseFiles>false</CADViewerControlCopyLicenseFiles>` to opt out). `ACadSharp` is privately bundled under its MIT license (`LICENSES/ACadSharp/LICENSE`).
