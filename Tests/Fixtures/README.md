# Test fixtures

## In this repository

| Path | Notes |
| --- | --- |
| `examples_dxf/` | DXF example corpus, largely from [mozman/ezdxf](https://github.com/mozman/ezdxf) `examples_dxf` (**MIT**). Keep upstream attribution; see root `NOTICE` and [the full license text](examples_dxf/ezdxf-MIT.txt). |
| `sample.dxf`, `image.jpg`, `sample.pdf`, `shape.shx`, `sample binary.dxf` | Drawing, companion raster image/PDF underlay/SHX shape resource, and binary DXF sample from [netDxf's `TestDxfDocument`](https://github.com/haplokuon/netDxf/tree/6b4f0aeda2f69787b34b18b12b8fcc95efb0358d/TestDxfDocument) (**MIT**); retain [the upstream license](netDxf-MIT.txt). |

Copied into the test output directory on build (`CADViewerControl.Tests.csproj`), except `sample binary.dxf` which is kept for reference. Tests that verify missing-resource behavior copy `sample.dxf` and `image.jpg` into an isolated temporary directory without the other companions.

## Local engineering drawings

Use [`External/`](External/README.md) for private DXFs, companion resources and local regression baselines. Its contents except the instructions are ignored by Git and excluded from the test build. Only an explicitly enabled local run scans that directory. Keep originals outside this checkout and never publish the folder or reports.

## Existing external asset lookup

Tests that resolve optional assets through `TestAssets.ExternalRoot` also support a separate folder outside the checkout:

```text
<workspace>/CADViewerControl/                 ← this repo
<workspace>/CADViewerControl-test-assets/     ← optional external assets
  optional large performance drawings
```

Or set:

```text
CADVIEWER_TEST_ASSETS=<absolute path to that folder>
```

Tests use the bundled `sample.dxf` and its adjacent `image.jpg`, `sample.pdf`, and `shape.shx` by default. The PDF underlay regression test requires the copied `sample.dxf` and `sample.pdf` in the test output and fails if either is missing. Other tests using `TestAssets.SampleDxfPath` can fall back to `sample.dxf` in the external assets folder and **skip** if it is not found there either.

This lookup does not automatically include those files in the local regression run. Do not commit Autodesk SHX fonts or customer drawings into this repository.
