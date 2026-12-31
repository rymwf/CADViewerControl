# DXF 实体支持、外部资源与回退规则

本文从项目 README 拆分而来，详细记录 **CADViewerControl** 的 DXF 版本范围、实体支持边界、`HATCH` 图案与渐变、字体搜索与 SHX/OFL 回退、复杂线型（`ltypeshp.cxf`）回退以及随附测试夹具约定。

宿主 API 签名见 [docs/CADViewer.md](CADViewer.md#host-api-reference)；49 份仓库样例的加载诊断基线见 [docs/dxf-compatibility-matrix.md](dxf-compatibility-matrix.md)。显示行为以 **AutoCAD** 为唯一对照标准；未经 AutoCAD 对照验证的部分均在文中明确标出。

---

## 一、DXF 版本范围与兼容边界

- 支持文件头 `$ACADVER` 为连续区间 **`AC1009`–`AC1032`**（AutoCAD R11/R12–2018，ASCII 与二进制）的 DXF 文件。
- `AC1009` 对应 AutoCAD R11/R12，`AC1012` / `AC1014` 对应 R13 / R14，`AC1015` 对应 AutoCAD 2000，`AC1032` 对应 AutoCAD 2018（AutoCAD 2026 可另存为 AutoCAD 2018 DXF）。
- 低于 `AC1009`（如 `AC1006`）、高于 `AC1032` 以及缺少 `$ACADVER` 版本标记的文件会被拒绝，并通过 `DxfLoadResult.ErrorCode` 返回结构化错误码。
- R12–R14 旧式 `MVIEW` XDATA 纸空间视口报告 `StyleDegraded` 诊断（保留可绘制外框）；真实 AutoCAD R13/R14 样图视觉对照尚未执行。
- 控件不依赖 AutoCAD；具体实体和特性的支持情况以本文实体清单及加载诊断为准。

---

## 二、支持的实体与支持边界

以下是当前有几何转换实现的主要实体类型；这表示加载器覆盖了相应实体分支，不代表该实体的所有 DXF 特性都完整呈现，也不代表已逐项与 AutoCAD 完成一致性验证。

| 类别 | 实体 |
| --- | --- |
| 基础几何 | `3DFACE`、`ARC`、`CIRCLE`、`ELLIPSE`、`LINE`、`LWPOLYLINE`、`MLINE`、`MESH`、`POINT`、`POLYLINE`（2D/3D、多面网格、多边形网格）、`RAY`、`SOLID`、`SPLINE`、`XLINE` |
| ACIS/曲面模型 | `3DSOLID`、`REGION`、`BODY` 等（仅显示可用代理面/边；不计算精确 ACIS 曲面和材质） |
| 文字与标注 | `TEXT`、`MTEXT`、`DIMENSION`（对齐、线性、径向、直径、三点角、两边角、弧长、坐标）、`LEADER`、`MULTILEADER`、`TOLERANCE` |
| 块与填充 | `INSERT`、`HATCH`、`WIPEOUT` |
| 外部资源 | `IMAGE`；`PDF UNDERLAY`（渲染单页 PDF 内容，支持显示开关、裁剪、单色、对比度和淡化；资源缺失或未安装扩展包时显示裁剪边界并写入诊断） |

支持边界：

- `INSERT` 支持普通块参照，不支持动态块；`IMAGE` 需要可读取的外部图像文件，资源缺失时只显示位置轮廓。
- `PDF UNDERLAY` 的栅格化后端（`PDFtoImage`/`PDFium`）由可选包 `CADViewerControl.PdfUnderlay`（或自定义 `IPdfUnderlayRenderer`）提供；核心包未安装扩展包时保留裁剪边界并报告 `StyleDegraded`。启用后端后，页面尺寸按 PDF 默认用户空间点值（72 点 = 1 图形单位）换算后再应用 underlay 缩放。显示标志、裁剪与几何变换依据 DXF UNDERLAY 组码和 PDF 页面单位实现，但尚未在 AutoCAD 中逐项对照单色/对比度/淡化曲线、非默认法向下的显示和裁剪边界细节；`AdjustForBackground` 以及深色绘图背景下的单色反相尚未实现，PDF 页面当前按白色背景栅格化。详见[验证边界](autocad-entity-visual-styles.md#pdf-underlay-验证边界)。
- `MTEXT` 的部分内嵌格式和分栏排版会近似处理；`MULTILEADER` 的自定义箭头块不渲染。
- `HATCH` 图案与渐变的具体覆盖范围见下节；`DIMENSION` 缺少尺寸块时会降级为仅显示文字。
- 未覆盖或未能转换的实体会写入 `DxfLoadResult.Issues`；请区分 `UnsupportedEntity`、`StyleDegraded` 和 `MissingExternalResource`，不要仅凭实体类型判断单张图纸的最终显示结果。

---

## 三、Hatch 图案与渐变

`HATCH` 优先使用实体内嵌线定义。若预定义/自定义图案无内嵌定义，可在加载前设置 `HatchPatternFiles`：

```csharp
viewer.HatchPatternFiles = [@"C:\CadSupport\acadiso.pat", @"C:\CadSupport\Patterns", "project-patterns.pat"];
await viewer.LoadDxfAsync(drawingPath);
```

- **查找顺序**：DXF 实体内嵌线定义 → `HatchPatternFiles`（支持 `.pat` 文件或目录；目录仅扫描顶层 `*.pat` 并按文件名不区分大小写排序；相对路径相对 DXF 所在目录）→ 应用程序基目录下的 `Patterns\` 顶层 `*.pat`（不递归、按文件名不区分大小写排序）；同名图案先匹配者胜出（不区分大小写）。
- **默认与 Demo 约定**：默认列表为空；使用 Demo 时，可将 `.pat` 放入仓库的 `Demo/Patterns/`（构建时复制且已被 `.gitignore` 忽略）或直接放入 `Demo.exe` 同级的 `Patterns\` 后重新打开图纸；无法解析的图案会写入 `DxfLoadResult.Issues`（含 hatch handle）。
- **单位匹配**：请使用与图纸单位匹配的 `.pat` 库。
- **生成上限**：单个图案 `HATCH` 的线段与点生成上限可通过 `MaxHatchPatternSegments` 配置（默认 `100,000`，范围 `100`–`10,000,000`，对齐 AutoCAD `MAXHATCH`）；超限时会截断并报告 `StyleDegraded`。
- **标准渐变**：全部 9 种 AutoCAD 标准渐变类型（`LINEAR`、`CYLINDER`、`INVCYLINDER`、`SPHERICAL`、`INVSPHERICAL`、`HEMISPHERICAL`、`INVHEMISPHERICAL`、`CURVED`、`INVCURVED`）已对照 AutoCAD 2026 实测像素实现并生成 256×256 纹理；未知类型或非法参数回退为实体填充并报告 `StyleDegraded`。公式与推导见 [docs/dxf-hatch-gradient-formulas.md](dxf-hatch-gradient-formulas.md)。

---

## 四、字体搜索与回退

DXF `STYLE` 会声明字体文件名；控件按图纸语义解析，并可用 `FontOptions` 补充搜索路径、备选映射与回退族（仅影响后续加载）：

```csharp
viewer.FontOptions = new FontOptions(
    searchPaths: [@"C:\CadFonts", "fonts"],
    substitutions: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["txt.shx"] = "replacement.shx",
        ["gbcbig.shx"] = "SimSun",
    });
await viewer.LoadDxfAsync(drawingPath);
```

- **搜索与无扩展名解析**：先应用 `Substitutions`，再按图纸目录、`SearchPaths`、应用程序基目录下的 `Fonts` 顺序查找文件，不递归。没有扩展名的字体名会先尝试同名 `.shx` 文件，找到后按 SHX 加载；未找到时再按系统字体族解析。`SearchPaths` 中的相对路径以图纸目录为准。使用 Demo 时，可将字体放入仓库的 `Demo/Fonts/`（构建时复制且已被 `.gitignore` 忽略）或直接放入 `Demo.exe` 同级的 `Fonts\` 后重新打开图纸。
- **轮廓字体**：轮廓字体还可从系统字体查找；`.ttf`、`.otf`、`.ttc` 按完整文件名匹配，字族名按字族查找。回退仅影响显示，不改写 DXF `STYLE`。
- **替换键匹配**：替换键按完整名称、文件名、去扩展名名称依次匹配，命中后不继续串联替换。异步加载在首次进度通知前捕获 `FontOptions`；在回调中替换配置只影响后续加载。
- **诊断语义**：明确指定的轮廓字体文件或替换目标未找到时报告 `MissingExternalResource`；文件无法加载或系统中存在多个同名文件时报告 `StyleDegraded`。诊断会注明采用的字体。没有匹配 SHX 文件的无扩展名旧式名称仍保留原回退行为，不视为缺失的轮廓文件。
- **SHX 支持**：文本 SHX 支持 AutoCAD-86 **unifont**。找到可读取的原 SHX 时优先使用其字形。显式声明的 SHX（含 `simplex.shx`）缺失时报告 `MissingExternalResource`；文件存在但不可读取或格式不支持时报告 `StyleDegraded`。未声明字体时可静默回退。
- **内置单线回退字体**：原 SHX 缺失或无法读取时，以 **Relief SingleLine**（拉丁）作为主字体；主字体未覆盖的中文默认回退到 **Hei Stroke**；没有可用的单线字形时使用轮廓字体。可显式指定 `fallbackCjkFontFamily`，让中文走轮廓回退。Bigfont SHX 组合仍不支持，可通过 `Substitutions` 映射到轮廓字体族。
- **验证边界**：替代字体的字宽、字形和换行可能与原 SHX 不同，竖排依据替代字体度量近似，未做 AutoCAD 显示对照。

Relief SingleLine 的 SVG 和 Hei Stroke 的 PSF 字形数据均按 **SIL OFL 1.1** 随控件分发，版权声明及许可证见 [`LICENSES/`](../LICENSES/)；固定上游版本见 [`NOTICE`](../NOTICE)。Hei Stroke 来自 penplot 的独立 OFL 字体资源，不引入 penplot 代码。

---

## 五、复杂线型形状回退（`ltypeshp.cxf`）

- 复杂线型优先使用 DXF 引用的外部 SHX 形状文件；对于原 `ltypeshp.shx` 支持的五种形状，原资源不可用时使用随控件分发的 QCAD 公有领域 [`ltypeshp.cxf`](../CADViewerControl/Resources/Fonts/ltypeshp.cxf) 近似回退，并报告 `StyleDegraded`。
- DXF `LTYPE` 组码 75 的形状编号 `130–134` 对应 `TRACK1`、`ZIG`、`BOX`、`CIRC1`、`BAT`；回退保留 CXF 原始坐标及其起点 bulge、闭合规则，不调整 DXF 定义的站位、比例、旋转或偏移。
- 回退外观未与 AutoCAD 做显示对照。
- 原 `ltypeshp.shx` 不入库、不随 DLL 发布；如需原形状，可将有权使用的文件放在图纸目录、`FontOptions.SearchPaths` 或应用程序基目录下的 `Fonts` 目录中。

---

## 六、测试夹具与本地回归目录

- [`Tests/Fixtures/`](../Tests/Fixtures/) 内随附 ezdxf 的 `examples_dxf` 和 netDxf 的 `sample.dxf`、`sample binary.dxf` 及伴随资源 `image.jpg`、`sample.pdf`、`shape.shx`（均为 MIT 样例）。
- 仅限本机测试的工程图纸可放入 [`Tests/Fixtures/External/`](../Tests/Fixtures/External/README.md)，按需运行本地回归。该目录下的图纸、配套资源和报告由 Git 忽略，并排除在测试项目构建之外。
- 已有的仓库外样例查找规则见 [`Tests/Fixtures/README.md`](../Tests/Fixtures/README.md)。
