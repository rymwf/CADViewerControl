# Test fixtures

## In this repository

| Path | Notes |
| --- | --- |
| `examples_dxf/` | DXF example corpus, largely from [mozman/ezdxf](https://github.com/mozman/ezdxf) `examples_dxf` (**MIT**). Keep upstream attribution; see root `NOTICE`. |

Copied into the test output directory on build (`CADViewerControl.Tests.csproj`).

## External (not in git)

Uncleared or large drawings stay outside the repo:

```text
E:\workspace\CADViewerControl\                 ← this repo
E:\workspace\CADViewerControl-test-assets\     ← optional external assets
  sample.dxf
  image.jpg
  optional large performance drawings
```

Or set:

```text
CADVIEWER_TEST_ASSETS=<absolute path to that folder>
```

Tests that need `sample.dxf` (or similar) resolve via `TestAssets` and **skip** if missing. Corpus tests that only need `examples_dxf` use the in-repo copy.

Do not commit Autodesk SHX fonts or customer drawings into this repository.
