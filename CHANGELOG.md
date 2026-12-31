# Changelog

All notable changes to **CADViewerControl** are documented in this file.
Starting with **`1.0.0`**, this project adheres to [Semantic Versioning](https://semver.org/).

## [1.0.0] - 2026-12-31

First stable NuGet release of **CADViewerControl** (plus the optional **`CADViewerControl.PdfUnderlay`** extension package). Dual-licensed under **`AGPL-3.0-only`** and separate commercial licensing (see [LICENSE](LICENSE) and [NOTICE](NOTICE)).

### Breaking Changes (Pre-1.0 Consolidation)

| Area | Before (pre-1.0) | `1.0.0` | Migration |
| --- | --- | --- | --- |
| Base class & OpenTK isolation | `CADViewerControl` inherited `OpenTK.Wpf.GLWpfControl` | Composes `GLWpfControl` internally and inherits `System.Windows.Controls.Control` | Remove direct references to `GLWpfControl` members on `CADViewerControl`; use `FrameRendered` instead of `Render`. |
| Internal math / primitive types | `Vec2`, `Vec3`, `Mat4`, `GeometryPrimitive` were public | Narrowed to `internal` | Use `ViewerPoint3D` and pure BCL types on the host surface. |
| Auto-initialization & failure handling | Manual `Init()` required; OpenGL init failures could throw | `AutoInitialize = true` on `Loaded`, design-time placeholder, non-crashing `TryInit()`, `InitializationState` / `InitializationError` / `InitializationFailed` / `FallbackContent` | Set `AutoInitialize="False"` if you still manage initialization timing explicitly. |
| Rendering default | `RenderOnDemand = false` (continuous loop) | `RenderOnDemand = true` (static idle = 0 FPS) | Set `RenderOnDemand="False"` only if continuous frame rendering is required. |
| Layer hotkeys | Number keys `0`–`9` isolated layers unconditionally | `InteractionOptions` (`ViewerInteractionOptions.Default.EnableLayerHotkeys = false`) | Enable `EnableLayerHotkeys = true` if you want the legacy `0`–`9` shortcut behavior. |
| `DxfLoadResult` error reporting | `Status` (`Success`, `PartialSuccess`, `Failed`) + string `ErrorMessage` only | Added `Cancelled` / `Superseded` statuses, `DxfLoadErrorCode` enum, and `IsSuccess` helper | Switch on `result.ErrorCode` instead of parsing `result.ErrorMessage`. |
| Layer index API | `GetLayerName(int)` returned `null!` out of range and queried model space only | Added `GetLayers()`, `TryGetLayer(...)`, `TrySetLayerVisibility(...)`, `TrySetLayerFrozen(...)` unified across active layout/viewport; `GetLayerName(int)` marked `[Obsolete]` | Migrate to `GetLayers()` / `TryGetLayer(...)`. |
| `PDFUNDERLAY` rendering backend | `PDFtoImage` (`SkiaSharp` + `PDFium`) bundled as a hard dependency in `CADViewerControl` | Extracted to optional **`CADViewerControl.PdfUnderlay`** package; core exposes `IPdfUnderlayRenderer`, `PdfUnderlayPageImage`, `PdfUnderlayRendering`, and `CADViewerControl.PdfUnderlayRenderer` | Add `CADViewerControl.PdfUnderlay` (`1.0.0`) if your application renders DXF `PDFUNDERLAY` entities; otherwise they degrade gracefully with `StyleDegraded` and preserve clip boundaries. |

### Added

- **WPF bindings & events**: `DependencyProperty` / read-only `DependencyPropertyKey` coverage across core viewer state (`AutoInitialize`, `RenderOnDemand`, `ShowGrid`, `VisualStyle`, `ViewportBackgroundColor`, `IsOrtho`, `InitialCameraMode`, `FontOptions`, `HatchPatternFiles`, `MaxHatchPatternSegments`, `GradientShiftOptions`, `InteractionOptions`, `PdfUnderlayRenderer`, `FallbackContent`, `IsInitialized`, `InitializationState`, `InitializationError`, `ActiveLayoutName`, `LayoutNames`, `SelectedEntity`, `IsInViewport`, `CurrentGridSpacing`, `LastLoadedPath`, `LastDxfLoadResult`) plus `VisualStyleChanged`, `ShowGridChanged`, `ProjectionChanged`, `GridSpacingChanged`, `CameraChanged`, `FileDropping` (cancellable), and `DiagnosticLogReceived` / `DiagnosticLogger`.
- **Stream loading & cleanup**: `LoadDxf(Stream, ...)`, `LoadDxfAsync(Stream, ...)`, and `Clear()` to release scene/layout GPU resources without tearing down the OpenGL context.
- **Camera, coordinate conversion & snapshots**: `StandardView` (10 presets), `ViewerPoint3D`, `ViewerCameraState`, `TryScreenToWorld`, `TryWorldToScreen` (RTC large-coordinate aware), `SetStandardView`, `GetCameraState`, `SetCameraState`, `ZoomToWindow`, and `RenderToBitmap`.
- **Cursor feedback & focus contract**: Automatic cursor switching and restoration for pan/compass drag (`SizeAll`) and orbit/viewport/compass hover (`Hand`), with `KeyboardNavigation.TabNavigation="None"` and `glControl.Focusable = false`.
- **DXF `AC1009–AC1032` support**: Expanded version gate to the contiguous R11/R12–2018 range (ASCII and binary), routed `67=1` ownerless entities to `*Paper_Space` with single `"Layout1"` fallback when `ACAD_LAYOUT` is absent, tolerated subclass-less `AC1012`/`AC1014` `POLYLINE` and `DIMENSION` entities, and emitted `StyleDegraded` diagnostics (preserving paper borders) for legacy `MVIEW` XDATA viewports.
- **NuGet packaging & verification**: Full NuGet metadata, `GenerateDocumentationFile=true` XML docs for `net8.0-windows` and `net10.0-windows`, `.snupkg` symbol packages (moving bundled `ACadSharp.pdb` out of the main `.nupkg` into `.snupkg`), SDK built-in SourceLink repository metadata, deterministic CI builds (`ContinuousIntegrationBuild`), `buildTransitive` license/notice auto-copy targets (`CADViewerControlCopyLicenseFiles` opt-out), `CADViewerControl.PdfUnderlay` optional package, Public API snapshot test (`Tests/PublicApiSnapshotTests.cs`), PDF decoupling tests (`Tests/PdfUnderlayDecouplingTests.cs`), `CADViewerControl.slnf` solution filter, and standalone `.nupkg` minimal WPF host smoke script (`scripts/verify-nupkg-smoke.ps1`).
- **Demo entity search**: Added an entity search bar to the Demo left sidebar to filter and locate entities quickly.

### Fixed

- Hardened multi-instance OpenGL context isolation (`volatile` cached reflection snapshot), cross-window reparenting, and HiDPI sync across `ResumeAfterUnload` and `UploadLayouts`.
- Fixed short DXF streams misclassifying missing `$ACADVER` headers as `UnexpectedError` instead of `MissingVersionHeader`.
- Fixed `Viewport.AssignDocument`/`UnassignDocument` null safety when `CadDocument.Scales` is absent in pre-R2000 DXFs and prevented synthetic `Layout`/`Viewport` creation during `*Paper_Space` fallback construction in `ACadSharp`.
- Classified `CadNotSupportedException` from `ACadSharp` as `DxfLoadErrorCode.UnsupportedVersion`.
- Decoupled unsupported-entity diagnostics from handled no-geometry entities, allowed escaped braces in `MTEXT`, and routed inline `\F` font overrides as SHX.
- Updated the `ACadSharp` submodule to the rebased `cadviewer` branch (`v3.8.101`).
