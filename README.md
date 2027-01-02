<div align="center">
  <h1>CADViewerControl</h1>
  <p><strong>Embeddable, read-only WPF DXF viewer control powered by OpenGL 4.5</strong></p>
  <p>No AutoCAD installation required · Supports DXF AC1009–AC1032 (R11/R12–2018, ASCII &amp; Binary)</p>
  <p>
    <a href="https://github.com/rymwf/CADViewerControl/actions/workflows/windows-ci.yml"><img src="https://github.com/rymwf/CADViewerControl/actions/workflows/windows-ci.yml/badge.svg" alt="Windows CI" /></a>
    <a href="https://www.nuget.org/packages/CADViewerControl"><img src="https://img.shields.io/nuget/v/CADViewerControl.svg?label=CADViewerControl" alt="NuGet CADViewerControl" /></a>
    <a href="https://www.nuget.org/packages/CADViewerControl.PdfUnderlay"><img src="https://img.shields.io/nuget/v/CADViewerControl.PdfUnderlay.svg?label=PdfUnderlay" alt="NuGet CADViewerControl.PdfUnderlay" /></a>
    <a href="https://dotnet.microsoft.com/"><img src="https://img.shields.io/badge/.NET-8.0%20%7C%2010.0%20WPF-512BD4" alt=".NET 8 and 10 WPF" /></a>
    <a href="LICENSE"><img src="https://img.shields.io/badge/License-AGPL--3.0--only%20%2B%20Commercial-blue.svg" alt="Dual License" /></a>
  </p>
  <p><strong>English</strong> | <a href="README.zh-CN.md">简体中文</a></p>
  <p><strong><a href="https://github.com/rymwf/CADViewerControl/releases">Try the Demo (Windows x64, no .NET runtime or AutoCAD required)</a></strong> · <a href="https://github.com/rymwf/CADViewerControl/issues">Report an Issue</a></p>
  <br />
  <img src="https://github.com/user-attachments/assets/f5c40da8-d1ae-49b0-8707-a16c67b58fb8" alt="CADViewerControl Demo showcasing 3D orbit, AutoCAD visual styles, 2D architectural plan search/picking, and paper-space layout" width="800" />
  <p><sub>Live Demo: 3D orbit &amp; AutoCAD visual styles · 2D architectural plan (37k+ entities) zoom, search &amp; picking · paper-space layout (<a href="Tests/Fixtures/sample.dxf"><code>sample.dxf</code></a>, <a href="Tests/Fixtures/netDxf-MIT.txt">MIT</a>)</sub></p>
</div>

---

## Highlights

- **Standalone OpenGL 4.5 rendering** — Read and display DXF drawings (`AC1009`–`AC1032`, ASCII and binary) with zero AutoCAD or COM dependency.
- **10 AutoCAD-style visual styles** — Switch smoothly between `TwoDWireframe`, `Wireframe`, `Hidden`, `Shaded`, `ShadedWithEdges`, `Realistic`, `Conceptual`, `Grayscale`, `XRay`, and `Sketchy`.
- **Idiomatic WPF integration** — Inherits `System.Windows.Controls.Control` (composes `GLWpfControl` internally with no OpenTK API leakage), auto-initializes on `Loaded` with a safe XAML designer placeholder, exposes full `DependencyProperty` bindings, defaults to `RenderOnDemand = true` (0 FPS when idle), and reports OpenGL initialization failures cleanly via `InitializationFailed` without crashing the host.
- **Built for real engineering drawings** — Model space, paper-space layouts with interactive rectangular viewports, double-precision RTC origin rebasing for large coordinates, BVH spatial indexing with MultiDraw batching, layer/entity inspection, 10 standard camera views, coordinate conversion, and offscreen `RenderToBitmap` export.
- **Async, cancellable, and diagnosable** — Load from file paths or `Stream` via `LoadDxfAsync` with cancellation/superseding, structured `DxfLoadErrorCode` values, and entity-level `DxfLoadResult.Issues`.
- **Modular NuGet packaging** — Lightweight core package without `PDFium`/`SkiaSharp`; install optional `CADViewerControl.PdfUnderlay` for zero-config `PDFUNDERLAY` rendering. Includes `.snupkg` symbol packages, SourceLink, XML docs, and `buildTransitive` license delivery.

## Quick Start

**Prerequisites:** Windows desktop WPF host targeting `net8.0-windows` or later (`net8.0-windows`, `net9.0-windows`, `net10.0-windows`), with a GPU driver supporting **OpenGL 4.5** and **`WGL_NV_DX_interop`**.

### 1. Install NuGet packages

```bash
dotnet add package CADViewerControl

# Optional: add PDF underlay rasterization (PDFtoImage / SkiaSharp / PDFium)
dotnet add package CADViewerControl.PdfUnderlay
```

### 2. Add the control in XAML

```xml
<Window xmlns:cad="clr-namespace:CadViewer3D;assembly=CADViewerControl">
    <cad:CADViewerControl x:Name="Viewer"
                          VisualStyle="TwoDWireframe"
                          ShowGrid="True"
                          RenderOnDemand="True" />
</Window>
```

`AutoInitialize` defaults to `True`, so the viewer initializes automatically on `Loaded` and shows a safe placeholder inside XAML designers. Set `AutoInitialize="False"` if you prefer calling `TryInit()` / `Init()` manually.

### 3. Load a DXF drawing

```csharp
var result = await Viewer.LoadDxfAsync(@"C:\drawings\sample.dxf");
if (!result.IsSuccess)
{
    // Failed, cancelled, or superseded — inspect result.ErrorCode and result.ErrorMessage.
}
else if (result.Issues.Count > 0)
{
    // PartialSuccess — scene is rendered; inspect result.Issues for degraded/missing items.
}

// Common host operations
Viewer.VisualStyle = VisualStyle.ShadedWithEdges;
Viewer.SetStandardView(StandardView.IsometricSW);
Viewer.TrySetLayerVisibility("0", true);
Viewer.SetActiveLayout("Layout1");
var snapshot = Viewer.RenderToBitmap();
```

For full API signatures, events, dependency properties, threading rules, and `DxfLoadResult` error codes, see [Host API Reference](docs/CADViewer.md#host-api-reference). For configuring `FontOptions` and `HatchPatternFiles`, see [docs/dxf-resources-and-compatibility.md](docs/dxf-resources-and-compatibility.md).

## Supported DXF Capabilities

Supported file header range: **`AC1009`–`AC1032`** (AutoCAD R11/R12–2018, ASCII and binary; drawings created in AutoCAD 2026 can be saved as AutoCAD 2018 DXF). Older versions (e.g. `AC1006`), newer versions, and files missing `$ACADVER` are rejected with structured error codes.

| Category | Key Entities |
| --- | --- |
| Basic Geometry | `LINE`, `LWPOLYLINE`, `POLYLINE` (2D/3D/polyface/polygon mesh), `ARC`, `CIRCLE`, `ELLIPSE`, `SPLINE`, `MLINE`, `MESH`, `3DFACE`, `SOLID`, `POINT`, `RAY`, `XLINE` |
| ACIS / Surface Proxy | `3DSOLID`, `REGION`, `BODY` (proxy faces/edges where available; no exact ACIS evaluation) |
| Text & Annotations | `TEXT`, `MTEXT`, `DIMENSION` (aligned, linear, radial, diameter, angular, arc, ordinate), `LEADER`, `MULTILEADER`, `TOLERANCE` |
| Blocks & Hatches | `INSERT`, `HATCH` (embedded/external `.pat` patterns + all 9 AutoCAD standard gradients), `WIPEOUT` |
| External Resources | `IMAGE`, `PDF UNDERLAY` (via optional `CADViewerControl.PdfUnderlay` or custom `IPdfUnderlayRenderer`) |

**Verification note:** **AutoCAD** is the sole visual reference for CAD behavior. Entity support indicates converter coverage rather than 100% parity with every DXF feature. Detailed support boundaries, `.pat` hatch lookup order, font/SHX/OFL fallbacks, complex linetype `ltypeshp.cxf` fallback rules, and unverified areas are documented in [docs/dxf-resources-and-compatibility.md](docs/dxf-resources-and-compatibility.md) and the 49-drawing baseline in [docs/dxf-compatibility-matrix.md](docs/dxf-compatibility-matrix.md).

## Building from Source & Running the Demo

- **To build or run via `dotnet run`:** install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).
- **To try the pre-built Demo (no .NET runtime required):** download `CADViewerControl-Demo-<version>-win-x64.zip` from [GitHub Releases](https://github.com/rymwf/CADViewerControl/releases), extract the folder, and run `Demo.exe`. Open the bundled `Samples/sample.dxf` or drag and drop your own DXF (requires a Windows GPU driver supporting OpenGL 4.5 and `WGL_NV_DX_interop`).

```bash
git clone --recurse-submodules https://github.com/rymwf/CADViewerControl.git
cd CADViewerControl
dotnet build CADViewerControl.slnf -c Release
dotnet run --project Demo
```

> Use `CADViewerControl.slnf` when only the .NET 10 SDK is installed; it includes the four main projects (`CADViewerControl`, `CADViewerControl.PdfUnderlay`, `Demo`, `Tests`) and avoids `ACadSharp`'s `net48` solution target. If you cloned without submodules, run `git submodule update --init --recursive`.
>
> Mesa `llvmpipe` used in CI is strictly for headless automated tests — do **not** copy Mesa `opengl32.dll` into the `Demo` output directory.

### Repository Layout

```text
CADViewerControl/                # Core WPF viewer control (no PDFium dependency)
CADViewerControl.PdfUnderlay/    # Optional PDFUNDERLAY extension (PDFtoImage / SkiaSharp / PDFium)
Demo/                            # Sample WPF host application
Tests/                           # Unit, integration, DXF corpus, and Public API snapshot tests
scripts/                         # Demo packaging & NuGet standalone WPF host smoke verification
ACadSharp/                       # Git submodule: DXF/DWG parser (rymwf/ACadSharp)
docs/                            # API reference, rendering specs, and compatibility docs
```

## Documentation

| Document | Description |
| --- | --- |
| [docs/CADViewer.md](docs/CADViewer.md) | Host API Reference, diagnostics, threading/lifecycle, and internals |
| [docs/dxf-resources-and-compatibility.md](docs/dxf-resources-and-compatibility.md) | DXF version rules, entity boundaries, Hatch, Font/SHX, and `ltypeshp.cxf` fallbacks *(zh-CN)* |
| [docs/dxf-compatibility-matrix.md](docs/dxf-compatibility-matrix.md) | Per-drawing load baseline across 49 bundled DXF samples *(zh-CN)* |
| [docs/autocad-entity-visual-styles.md](docs/autocad-entity-visual-styles.md) | AutoCAD entity visual style semantics *(zh-CN)* |
| [docs/dxf-draw-order.md](docs/dxf-draw-order.md) | Draw order and `SORTENTSTABLE` behavior *(zh-CN)* |
| [docs/dxf-hatch-gradient-formulas.md](docs/dxf-hatch-gradient-formulas.md) | `HATCH` gradient formulas calibrated against AutoCAD 2026 *(zh-CN)* |
| [CHANGELOG.md](CHANGELOG.md) | v1.0.0 release notes and pre-1.0 migration guide |
| [LICENSE](LICENSE) · [NOTICE](NOTICE) | GNU AGPL v3 license text and third-party notices |

## Dependencies

| Component | Role |
| --- | --- |
| [ACadSharp](https://github.com/rymwf/ACadSharp) (upstream [DomCR/ACadSharp](https://github.com/DomCR/ACadSharp)) | DXF document parsing (privately bundled, MIT) |
| [OpenTK](https://opentk.net/) / [OpenTK.GLWpfControl](https://www.nuget.org/packages/OpenTK.GLWpfControl) | OpenGL 4.5 bindings and WPF interop host |
| [LibTessDotNet](https://github.com/speps/LibTessDotNet) | Polygon tessellation |
| `CADViewerControl.PdfUnderlay` *(optional)* | `PDFtoImage` / `SkiaSharp` / `PDFium` rasterization (excluded from core) |

## Licensing

Copyright (c) 2025-2026 rymwf &lt;yangzs8888@hotmail.com&gt;

**CADViewerControl** is dual-licensed under **`AGPL-3.0-only`** and a separate **Commercial License**:

| | Open Source (`AGPL-3.0-only`) | Commercial License |
| --- | --- | --- |
| **Best for** | Open-source projects &amp; AGPL-compliant commercial apps | Closed-source products &amp; proprietary embedding |
| **Closed-source integration** | Not permitted under AGPL terms | Permitted per signed commercial agreement |
| **Redistribution terms** | Must comply with [AGPL-3.0-only](LICENSE) (including source disclosure) | Governed by separate written agreement |
| **How to obtain** | Included in this repository ([LICENSE](LICENSE)) | Contact [rymwf](mailto:yangzs8888@hotmail.com) |

**Evaluation & commercial inquiries:** You are welcome to download the Demo or NuGet packages free of charge for evaluation and internal prototyping. Commercial licensing options are available for indie developers, startups, and enterprises — contact [yangzs8888@hotmail.com](mailto:yangzs8888@hotmail.com) or WeChat: `dongzhen_123` (please note `"CADViewerControl"`) to discuss your use case.

Third-party components and bundled font/shape assets retain their own licenses — see [NOTICE](NOTICE). NuGet packages automatically copy `LICENSE`, `NOTICE`, and `LICENSES/` into consumer build and publish outputs via `buildTransitive` MSBuild targets (set `<CADViewerControlCopyLicenseFiles>false</CADViewerControlCopyLicenseFiles>` to opt out). The `ACadSharp` submodule remains under its upstream [MIT License](ACadSharp/LICENSE).

To the extent permitted by applicable law, this software is provided "as is". Warranties and liability limitations are governed by the applicable license or signed commercial agreement.

## Contributing

Issues, bug reports, and feature suggestions are welcome!

For confidential DXF drawings that cannot be shared publicly on GitHub Issues, you may email them privately to [yangzs8888@hotmail.com](mailto:yangzs8888@hotmail.com) or contact via WeChat: `dongzhen_123` (note `"CADViewerControl"`) (used for local debugging only and deleted after investigation).

Because this project is offered under both `AGPL-3.0-only` and separate commercial terms, please read [CONTRIBUTING.md](CONTRIBUTING.md) and [CLA.md](CLA.md) before submitting code, tests, documentation, or assets. Open an issue to discuss changes first, and confirm the contributor license agreement in writing before merge. Contributors retain their copyright.
