# DXF 真实图纸兼容性基线

核验日期为 2026-12-31，基于 `f0314e6c`（解耦未支持实体诊断、允许 MTEXT 转义花括号、内联 `\F` 按 SHX 路由）。表格由当前 `DXFLoader` 逐份加载仓库内的 47 份 `examples_dxf`、`Tests/Fixtures/sample.dxf` 和 `Tests/Fixtures/sample binary.dxf` 生成。

## 汇总

| 项目 | 结果 |
| --- | --- |
| 图纸数 | 49 份，合计 6.07 MiB |
| 加载状态 | `Success` 38，`PartialSuccess` 9，`Failed` 2 |
| 顶层模型空间实体 | 已加载 5546，跳过 4 |
| 诊断记录 | 23 条，其中 `UnsupportedEntity` 0，`ConversionFailed` 2，`MissingExternalResource` 13，`StyleDegraded` 8 |
| DXF 版本 | `AC1006` 1 份，`AC1015` 2 份，`AC1018` 1 份，`AC1021` 3 份，`AC1027` 26 份，`AC1032` 15 份，版本缺失 1 份 |

`Loaded` 和 `Skipped` 是顶层模型空间实体的数量。`Success` 表示场景已提交且没有诊断记录，`PartialSuccess` 表示场景已提交但存在降级、跳过或缺失资源，`Failed` 表示没有提交新场景。

较 2026-12-23 基线（`f7c43e3a`）：诊断总数由 25 降至 **23**（其中 `UnsupportedEntity` 1 → **0**，`StyleDegraded` 9 → **8**）；较 2026-12-22 基线（`3ee6c369`）：`Success` 由 31 增至 **38**，`PartialSuccess` 由 16 降至 **9**，跳过实体由 13 降至 **4**，诊断总数由 67 降至 **23**。

## 详细结果

| 图纸 | `$ACADVER` | 大小（KiB） | 状态 | 已加载 | 跳过 | 诊断 |
| --- | --- | ---: | --- | ---: | --- | --- |
| `sample.dxf` | `AC1032` | 467.6 | `PartialSuccess` | 59 | 0 | MissingExternalResource × 1<br>StyleDegraded × 1 |
| `sample binary.dxf` | `AC1032` | 256.9 | `PartialSuccess` | 59 | 0 | MissingExternalResource × 1<br>StyleDegraded × 1 |
| `3dface.dxf` | `AC1032` | 145.8 | `Success` | 71 | 0 | — |
| `acad_table_simple.dxf` | `AC1027` | 104.2 | `Success` | 1 | 0 | — |
| `acad_table_with_blk_ref.dxf` | `AC1032` | 175.3 | `Success` | 1 | 0 | — |
| `caret_encoding.dxf` | `AC1027` | 25.6 | `Success` | 61 | 0 | — |
| `circle_radius_le_0.dxf` | `AC1027` | 17.6 | `PartialSuccess` | 0 | 2 | ConversionFailed × 2 |
| `clockwise_arcs_hatch.dxf` | `AC1027` | 22.2 | `Success` | 1 | 0 | — |
| `colors.dxf` | `AC1032` | 163.4 | `Success` | 28 | 0 | — |
| `columns_R2007.dxf` | `AC1021` | 215.6 | `Success` | 69 | 0 | — |
| `columns_R2018.dxf` | `AC1032` | 106.2 | `Success` | 52 | 0 | — |
| `dimension_in_block.dxf` | `AC1027` | 98.8 | `Success` | 4 | 0 | — |
| `dimension_in_nested_blocks.dxf` | `AC1027` | 102.5 | `Success` | 4 | 0 | — |
| `hatches_1.dxf` | `AC1032` | 142.7 | `Success` | 32 | 0 | — |
| `hatches_2.dxf` | `AC1032` | 225.6 | `Success` | 11 | 0 | — |
| `hatch_issues.dxf` | `AC1032` | 83.8 | `Success` | 12 | 0 | — |
| `hatch_text_box_in_fill.dxf` | `AC1027` | 81.9 | `Success` | 4 | 0 | — |
| `hatch_text_box_in_hole.dxf` | `AC1027` | 81.9 | `Success` | 4 | 0 | — |
| `hatch_text_box_overlapping_fill_and_hole.dxf` | `AC1027` | 81.9 | `Success` | 4 | 0 | — |
| `image/images.dxf` | `AC1015` | 210.9 | `PartialSuccess` | 233 | 0 | MissingExternalResource × 1<br>StyleDegraded × 1 |
| `image/viewports.dxf` | `AC1027` | 103.1 | `Success` | 17 | 0 | — |
| `insert_bricscad_level_1.dxf` | `AC1027` | 103.1 | `Success` | 24 | 0 | — |
| `Minimal_DXF_AC1006.dxf` | `AC1006` | 1.0 | `Failed` | 0 | 0 | DXF version AC1006 is older than the supported AC1009 (AutoCAD R11/R12) format. |
| `Minimal_DXF_AC1009.dxf` | — | <0.1 | `Failed` | 0 | 0 | DXF header does not contain an $ACADVER version marker. |
| `Minimal_DXF_AC1021.dxf` | `AC1021` | 3.7 | `Success` | 0 | 0 | — |
| `mtext_columns_R2000.dxf` | `AC1015` | 23.5 | `Success` | 9 | 0 | — |
| `mtext_columns_R2007.dxf` | `AC1021` | 25.2 | `Success` | 9 | 0 | — |
| `mtext_columns_R2018.dxf` | `AC1032` | 23.4 | `Success` | 3 | 0 | — |
| `mtext_complex_inline_codes.dxf` | `AC1027` | 176.9 | `Success` | 12 | 0 | — |
| `multi_insert_with_attribs.dxf` | `AC1027` | 20.3 | `Success` | 1 | 0 | — |
| `text.dxf` | `AC1032` | 226.9 | `PartialSuccess` | 222 | 0 | MissingExternalResource × 1 |
| `text_alignments.dxf` | `AC1018` | 25.3 | `Success` | 58 | 0 | — |
| `text_fonts.dxf` | `AC1027` | 340.5 | `PartialSuccess` | 1344 | 0 | MissingExternalResource × 8 |
| `text_in_viewports.dxf` | `AC1027` | 89.9 | `PartialSuccess` | 8 | 0 | StyleDegraded × 4 |
| `text_mirror_shx_font.dxf` | `AC1027` | 211.5 | `Success` | 672 | 0 | — |
| `text_mirror_true_type_font.dxf` | `AC1027` | 211.5 | `Success` | 672 | 0 | — |
| `text_negative_extrusion.dxf` | `AC1032` | 223.3 | `PartialSuccess` | 222 | 0 | MissingExternalResource × 1 |
| `text_oblique_rotate.dxf` | `AC1027` | 143.9 | `Success` | 317 | 0 | — |
| `text_stacked_shx_font.dxf` | `AC1027` | 170.3 | `Success` | 439 | 0 | — |
| `text_stacked_true_type_font.dxf` | `AC1027` | 170.4 | `Success` | 439 | 0 | — |
| `transform_hatch_pattern.dxf` | `AC1027` | 90.3 | `Success` | 24 | 0 | — |
| `uncommon.dxf` | `AC1032` | 366.5 | `PartialSuccess` | 80 | 2 | StyleDegraded × 1 |
| `valid_lineweights.dxf` | `AC1027` | 25.2 | `Success` | 50 | 0 | — |
| `viewport_frozen_layers.dxf` | `AC1027` | 84.1 | `Success` | 4 | 0 | — |
| `visibility.dxf` | `AC1032` | 131.8 | `Success` | 6 | 0 | — |
| `VP4.dxf` | `AC1027` | 88.0 | `Success` | 6 | 0 | — |
| `wipeout_door.dxf` | `AC1032` | 197.5 | `Success` | 149 | 0 | — |
| `wipeout_random.dxf` | `AC1027` | 23.7 | `Success` | 31 | 0 | — |
| `xclip.dxf` | `AC1027` | 107.6 | `Success` | 18 | 0 | — |

## 代表性观察

- **MTEXT 内联控制码与分栏全部清零降级**：`mtext_complex_inline_codes.dxf`、`columns_R2007.dxf`、`columns_R2018.dxf`、`mtext_columns_R2000.dxf`、`mtext_columns_R2007.dxf`、`mtext_columns_R2018.dxf` 与 `wipeout_door.dxf` 均已转为 `Success`（0 诊断、0 跳过）。
- `sample.dxf` 和二进制样例 `sample binary.dxf` 均为 `AC1032`，在附带仓库伴随资源时均加载 59 个顶层实体、跳过 0 个实体并产生相同的 2 条诊断（较旧基线消除 2 条 MTEXT 降级，表格匿名块内的不可见 LINE 按 DXF 语义省略且不再计为诊断）：缺失 `simplex.shx`（1 条 `MissingExternalResource`）、`LINE#2AB` `BATTING` 复杂线型回退 `ltypeshp.cxf`（1 条 `StyleDegraded`）。`Layout1` 视口中的模型空间 `RAY`/`XLINE` 按视口矩形裁剪显示，不再产生诊断。
- `text_fonts.dxf` 加载 1,344 个顶层实体，8 条诊断都属于缺少外部字体资源。
- `text_in_viewports.dxf` 保留 4 条 `VIEWPORT` 相关的 `StyleDegraded` 诊断。
- `Minimal_DXF_AC1006.dxf` 的版本低于支持的 `AC1009` 范围，`Minimal_DXF_AC1009.dxf` 缺少 `$ACADVER` 标记，均被拒绝。带有效 `AC1009` / `AC1012` / `AC1014` 文件头的场景（含 ASCII 与二进制、`67=1` 无 `330` 纸空间实体路由、无 `100` 子类标记的 `POLYLINE`/`DIMENSION`、旧式 `MVIEW` XDATA 视口 `StyleDegraded` 降级诊断）另见 `Tests/LegacyDxfTests.cs`，不计入本表；真实 AutoCAD R13/R14 样图视觉对照尚未执行。
- `uncommon.dxf` 和 `circle_radius_le_0.dxf` 保留了当前转换失败或跳过实体的诊断，表格没有把它们归入完整成功。

## 验证边界

本表的基线来自仓库内可再分发的 MIT 样例。`examples_dxf` 主要来自 mozman/ezdxf，`sample.dxf`、`sample binary.dxf` 及其伴随资源来自 netDxf 的 TestDxfDocument，来源和许可见 [NOTICE](../NOTICE) 与 [Tests/Fixtures/README.md](../Tests/Fixtures/README.md)。客户图纸、未确认授权的图纸和大型性能图纸没有纳入本表。

本轮 MTEXT 复杂内联控制码与分栏行为已针对 `mtext_complex_inline_codes.dxf`（`acad_9A.png` + `exploded_9A.dxf`）和 `columns_R2018.dxf`（`cols_exploded.dxf`）与 AutoCAD 2026（`W.60.0.0`）进行对照验证；其余样图尚未完成 AutoCAD 运行时逐图对照，因此本表不能据此宣称全部样图在像素或几何显示上与 AutoCAD 完全一致。

下一次加入图纸时，应同时记录来源和许可、`$ACADVER`、文件大小、加载状态、诊断记录，并补充 AutoCAD 对照结果。
