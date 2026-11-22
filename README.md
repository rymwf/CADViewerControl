# Support Entities

- [ ] 3dFace
- [x] ArArc
- [x] Circle
- [x] Dimensions (aligned, linear, radial, diametric, 3 point angular, 2 line angular, arc length, and ordinate)
- [x] Ellipse
- [x] Hatch (solid fill, line patterns, hemispherical and inverted-spherical gradient fills)
- [ ] Image
- [x] Insert (block references and attributes; dynamic blocks are not supported)
- [x] Leader (LEADER and MULTILEADER line paths, doglegs, default arrowheads, and embedded MTEXT annotations)
- [x] Line
- [ ] LwPolyline (light weight polyline)
- [ ] Mesh
- [ ] MLine
- [ ] ~~MText~~
- [x] Point (uses DXF $PDMODE/$PDSIZE marker styles)
- [ ] Polyline (Polyline2D, Polyline3D, PolyfaceMesh, and PolygonMesh)
- [ ] Ray
- [ ] Shape
- [ ] Solid
- [ ] ~~Spline~~
- [x] Text
- [ ] Tolerance
- [ ] Trace
- [ ] Underlay (DGN, DWF, and PDF underlays)
- [ ] Wipeout
- [ ] XLine (aka construction line)

## External hatch patterns

The viewer uses a HATCH entity's embedded line definitions when they are present. To resolve a predefined or custom pattern with no embedded definition, set `HatchPatternFiles` before loading the drawing:

```csharp
viewer.HatchPatternFiles = [@"C:\CadSupport\acadiso.pat", "project-patterns.pat"];
await viewer.LoadDxfAsync(drawingPath);
```

Use a pattern library that matches the drawing's units. File paths are searched in the configured order for a case-insensitive pattern name match. Relative paths start at the DXF directory. The same setting applies to `LoadDxf` and `LoadDxfAsync`; it is empty by default. Unresolved or invalid patterns are listed in `DxfLoadResult.Issues` with the hatch handle.

`HEMISPHERICAL` and `INVSPHERICAL` gradients use a generated texture from the HATCH color stops. Shifted gradients use the configurable normalized center formula `x = center - maxOffset * shift`, `y = center + maxOffset * shift`; defaults are `center = 0.5` and `maxOffset = 0.45`.

```csharp
viewer.GradientShiftOptions = new HatchGradientShiftOptions(
    centeredPosition: 0.5,
    maximumOffsetFraction: 0.45,
    radialStartTangent: 2.25,
    radialEndTangent: 0);
await viewer.LoadDxfAsync(drawingPath);
```

The shifted placement is an approximation and has not been verified against AutoCAD, so nonzero shifts are reported as `StyleDegraded`. Other gradient families fall back to a solid fill and report the unsupported family.

计算过程和公式见 [DXF HATCH 渐变填充实现公式](docs/dxf-hatch-gradient-formulas.md)。
