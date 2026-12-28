DXF Example Files
=================

This directory contains the DXF corpus used by `ExampleDxfCorpusTests` to check
the loader's expected status and entity counts for every model. The `image/`
subdirectory is kept because `images.dxf` references those raster files.

The original example collection and its `create_*.py` scripts live outside this
test fixture set; generated scripts are not required to run the regression tests.
`Minimal_DXF_AC1006.dxf` predates the supported versions. `Minimal_DXF_AC1009.dxf`
is rejected because it lacks `$ACADVER`; valid AC1009 headers are accepted.

Some models currently produce `PartialSuccess` as a recorded baseline: the
MTEXT column samples include unsupported entities, while `image/images.dxf`
references an `image4.jpg` that is not part of the source collection. The
`3dface.dxf` fixture also covers degenerate line-only faces and per-edge
visibility flags.

The example files in this folder show various DXF features as ready-to-use DXF 
files to validate DXF viewers, such as the `drawing` add-on supplied.

The scripts `"create_*.py"` are used to create additional DXF sample files by 
*ezdxf* in order not to unnecessarily enlarge the repository.

Provenance: largely from mozman/ezdxf examples_dxf (MIT). The full license for
upstream samples is in `ezdxf-MIT.txt`. See repository NOTICE.

