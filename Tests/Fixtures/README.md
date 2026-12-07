# Test fixtures

## In this repository

| Path | Notes |
| --- | --- |
| `examples_dxf/` | DXF example corpus, largely from [mozman/ezdxf](https://github.com/mozman/ezdxf) `examples_dxf` (**MIT**). Keep upstream attribution; see root `NOTICE` and [the full license text](examples_dxf/ezdxf-MIT.txt). |
| `sample.dxf`, `image.jpg` | Drawing and companion raster image from [netDxf's `TestDxfDocument`](https://github.com/haplokuon/netDxf/tree/6b4f0aeda2f69787b34b18b12b8fcc95efb0358d/TestDxfDocument) (**MIT**); retain [the upstream license](netDxf-MIT.txt). |

Copied into the test output directory on build (`CADViewerControl.Tests.csproj`).

## External (not in git)

Uncleared or large drawings stay outside the repo:

```text
E:\workspace\CADViewerControl\                 ← this repo
E:\workspace\CADViewerControl-test-assets\     ← optional external assets
  optional large performance drawings
```

Or set:

```text
CADVIEWER_TEST_ASSETS=<absolute path to that folder>
```

Tests use the bundled `sample.dxf` and its adjacent `image.jpg` by default. If the bundled drawing is missing, `TestAssets` looks for `sample.dxf` in the external assets folder and **skips** dependent tests if it is not found there either.

Do not commit Autodesk SHX fonts or customer drawings into this repository.
