# CADViewerControl

可嵌入的 WPF DXF 浏览控件：读取文件头 `$ACADVER` 为连续区间 `AC1009`–`AC1032`（AutoCAD R11/R12–2018，ASCII 与二进制）的 DXF 文件，经 OpenGL 实时渲染，并提供图层、实体选择与相机控制等宿主 API。

`AC1009` 对应 AutoCAD R11/R12，`AC1012` / `AC1014` 对应 R13 / R14，`AC1015` 对应 AutoCAD 2000，`AC1032` 对应 AutoCAD 2018（AutoCAD 2026 可另存为 AutoCAD 2018 DXF）。低于 `AC1009`（如 `AC1006`）、高于 `AC1032` 以及缺少 `$ACADVER` 版本标记的文件仍会被拒绝；R12–R14 旧式 `MVIEW` XDATA 纸空间视口报告 `StyleDegraded` 诊断（保留可绘制外框）。控件不依赖 AutoCAD；具体实体和特性的支持情况以本文的实体清单及加载诊断为准。

目标平台为 **Windows / WPF**（控件库支持 `net8.0-windows`、`net10.0-windows`；仓库内 `Demo` 与测试面向 `.NET 10 LTS`）。公开接口见 [Host API Reference](docs/CADViewer.md#host-api-reference)。

![CADViewerControl Demo 的图层树、二维线框视图和导航指南针](docs/images/demo.png)

图纸：仓库随附的 netDxf 示例 [`sample.dxf`](Tests/Fixtures/sample.dxf)（[MIT](Tests/Fixtures/netDxf-MIT.txt)）。

## 特性

- 加载 DXF（同步 `LoadDxf` / 异步 `LoadDxfAsync`，支持拖放）
- OpenGL 实时渲染（OpenTK + GLWpfControl）
- AutoCAD 风格视觉样式（二维线框、真实、概念、着色、X 射线等）
- 图层显隐、实体拾取与属性快照
- 纸空间布局、白色纸张边界、纸空间/视口网格与矩形模型视口预览（可切换布局并双击进入视口导航）
- 自适应绘图网格、导航指南针、正交/透视切换
- 块参照、标注、HATCH（图案与部分渐变）、SHX 文本等常见实体
- 加载诊断：`DxfLoadResult` / `Issues` 报告降级与缺失资源

## 要求

- Windows；运行 Demo 需要桌面会话。
- 从源码构建或用 `dotnet run` 启动：安装 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。
- 仅运行已构建的 `Demo.exe`：安装 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)。普通的 .NET Runtime 不包含 WPF；已安装 .NET 10 SDK 则不必另装。
- Demo 使用的显卡驱动须支持 OpenGL 4.5 和 `WGL_NV_DX_interop` 扩展。后者用于将 OpenGL 渲染结果通过 Direct3D 共享给 WPF 显示。

## 快速开始

### 克隆与构建

本仓库通过 Git submodule 引用 [ACadSharp](https://github.com/rymwf/ACadSharp)（基于上游 [DomCR/ACadSharp](https://github.com/DomCR/ACadSharp)）作为 DXF 解析库：

```bash
git clone --recurse-submodules https://github.com/rymwf/CADViewerControl.git
cd CADViewerControl
dotnet build CADViewerControl.slnf -c Release
```

仅安装 .NET 10 SDK 时，推荐使用解决方案过滤文件 `CADViewerControl.slnf`（加载 `CADViewerControl`、`CADViewerControl.PdfUnderlay`、`Demo` 与 `Tests` 四个主工程，避开 `CADViewerControl.sln` 中 `ACadSharp` 的 `net48` 目标）。也可按项目分别构建。

若已克隆但未拉取 submodule：

```bash
git submodule update --init --recursive
```

### 运行 Demo

```bash
dotnet run --project Demo
```

CI 里的 Mesa `llvmpipe` 仅用于离屏渲染测试，不能替代 Demo 所需的显卡驱动。不要将 CI 的 Mesa `opengl32.dll` 拷入 Demo 输出目录。若启动时报缺少 `NV_DX_interop`，请检查是否加载了 Mesa DLL，或当前显卡驱动是否支持该扩展。

在 Demo 中打开 `.dxf`，可切换模型空间/纸空间布局、视觉样式、图层树、实体属性与网格显示；在纸空间中双击矩形模型视口可进入导航，按 `Esc` 返回布局。

### 嵌入宿主应用

1. 将 WPF 宿主的目标框架设为 `net8.0-windows` 及以上（如 `net8.0-windows`、`net9.0-windows`、`net10.0-windows`），安装 NuGet 包（或在仓库内直接引用 `CADViewerControl` 项目）：

```bash
dotnet add package CADViewerControl
# 可选：如需渲染 DXF PDFUNDERLAY 实体，再安装扩展包
dotnet add package CADViewerControl.PdfUnderlay
```

2. 在 XAML 中声明控件（默认 `AutoInitialize="True"`，会在 `Loaded` 自动完成初始化并支持设计时安全占位）：

```xml
xmlns:cad="clr-namespace:CadViewer3D;assembly=CADViewerControl"

<cad:CADViewerControl x:Name="Viewer" />
```

```csharp
var result = await Viewer.LoadDxfAsync(@"C:\drawings\sample.dxf");
if (!result.IsSuccess)
{
    // 失败、取消或被新请求取代：先查看 result.ErrorCode / result.ErrorMessage。
}
else if (result.Issues.Count > 0)
{
    // 部分成功：查看 result.Issues 中的降级、跳过或缺失资源诊断。
}
```

如需自行控制初始化时机，可设置 `AutoInitialize="False"` 并显式调用 `TryInit()` / `Init()`。完整的方法、属性、事件和线程约束见 [Host API Reference](docs/CADViewer.md#host-api-reference)；`DxfLoadResult` 的状态、错误码和问题类型见[加载诊断](docs/CADViewer.md#加载诊断)。

## 支持的实体

以下是当前有几何转换实现的主要实体类型；这表示加载器覆盖了相应实体分支，不代表该实体的所有 DXF 特性都完整呈现，也不代表已逐项与 AutoCAD 完成一致性验证。

| 类别 | 实体 |
| --- | --- |
| 基础几何 | `3DFACE`、`ARC`、`CIRCLE`、`ELLIPSE`、`LINE`、`LWPOLYLINE`、`MLINE`、`MESH`、`POINT`、`POLYLINE`（2D/3D、多面网格、多边形网格）、`RAY`、`SOLID`、`SPLINE`、`XLINE` |
| ACIS/曲面模型 | `3DSOLID`、`REGION`、`BODY` 等（仅显示可用代理面/边；不计算精确 ACIS 曲面和材质） |
| 文字与标注 | `TEXT`、`MTEXT`、`DIMENSION`（对齐、线性、径向、直径、三点角、两边角、弧长、坐标）、`LEADER`、`MULTILEADER`、`TOLERANCE` |
| 块与填充 | `INSERT`、`HATCH`、`WIPEOUT` |
| 外部资源 | `IMAGE`；`PDF UNDERLAY`（渲染单页 PDF 内容，支持显示开关、裁剪、单色、对比度和淡化；资源缺失或渲染失败时显示裁剪边界并写入诊断） |

支持边界：

- `INSERT` 支持普通块参照，不支持动态块；`IMAGE` 需要可读取的外部图像文件，资源缺失时只显示位置轮廓。
- `PDF UNDERLAY` 的栅格化后端（`PDFtoImage`/`PDFium`）由可选包 `CADViewerControl.PdfUnderlay`（或自定义 `IPdfUnderlayRenderer`）提供；核心包未安装扩展包时保留裁剪边界并报告 `StyleDegraded`。启用后端后，页面尺寸按 PDF 默认用户空间点值（72 点 = 1 图形单位）换算后再应用 underlay 缩放。显示标志、裁剪与几何变换依据 DXF UNDERLAY 组码和 PDF 页面单位实现，但尚未在 AutoCAD 中逐项对照单色/对比度/淡化曲线、非默认法向下的显示和裁剪边界细节；`AdjustForBackground` 以及深色绘图背景下的单色反相尚未实现，PDF 页面当前按白色背景栅格化。详见[验证边界](docs/autocad-entity-visual-styles.md#pdf-underlay-验证边界)。
- `MTEXT` 的部分内嵌格式和分栏排版会近似处理；`MULTILEADER` 的自定义箭头块不渲染。
- `HATCH` 图案与渐变的具体覆盖范围见下节；`DIMENSION` 缺少尺寸块时会降级为仅显示文字。
- 未覆盖或未能转换的实体会写入 `DxfLoadResult.Issues`；请区分 `UnsupportedEntity`、`StyleDegraded` 和 `MissingExternalResource`，不要仅凭实体类型判断单张图纸的最终显示结果。

## Hatch 图案与渐变

HATCH 优先使用实体内嵌线定义。若预定义/自定义图案无内嵌定义，可在加载前设置 `HatchPatternFiles`：

```csharp
viewer.HatchPatternFiles = [@"C:\CadSupport\acadiso.pat", @"C:\CadSupport\Patterns", "project-patterns.pat"];
await viewer.LoadDxfAsync(drawingPath);
```

- 查找顺序为：DXF 实体内嵌线定义 → `HatchPatternFiles`（支持 `.pat` 文件或目录；目录仅扫描顶层 `*.pat` 并按文件名不区分大小写排序；相对路径相对 DXF 所在目录）→ 应用程序基目录下的 `Patterns\` 顶层 `*.pat`（不递归、按文件名不区分大小写排序）；同名图案先匹配者胜出（不区分大小写）
- 默认列表为空；使用 Demo 时，可将 `.pat` 放入仓库的 `Demo/Patterns/`（构建时复制且已被 `.gitignore` 忽略）或直接放入 `Demo.exe` 同级的 `Patterns\` 后重新打开图纸；无法解析的图案会写入 `DxfLoadResult.Issues`（含 hatch handle）
- 请使用与图纸单位匹配的 PAT 库
- 单个图案 `HATCH` 的线段与点生成上限可通过 `MaxHatchPatternSegments` 配置（默认 `100,000`，范围 `100`–`10,000,000`，对齐 AutoCAD `MAXHATCH`）；超限时会截断并报告 `StyleDegraded`

全部 9 种 AutoCAD 标准渐变类型（`LINEAR`、`CYLINDER`、`INVCYLINDER`、`SPHERICAL`、`INVSPHERICAL`、`HEMISPHERICAL`、`INVHEMISPHERICAL`、`CURVED`、`INVCURVED`）已对照 AutoCAD 2026 实测像素实现并生成 256×256 纹理；未知类型或非法参数回退为实体填充并报告 `StyleDegraded`。

公式与推导见 [docs/dxf-hatch-gradient-formulas.md](docs/dxf-hatch-gradient-formulas.md)。

## 字体搜索与回退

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

- 先应用 `Substitutions`，再按图纸目录、`SearchPaths`、应用程序基目录下的 `Fonts` 顺序查找文件，不递归。没有扩展名的字体名会先尝试同名 `.shx` 文件，找到后按 SHX 加载；未找到时再按系统字体族解析。`SearchPaths` 中的相对路径以图纸目录为准。使用 Demo 时，可将字体放入仓库的 `Demo/Fonts/`（构建时复制且已被 `.gitignore` 忽略）或直接放入 `Demo.exe` 同级的 `Fonts\` 后重新打开图纸。
- 轮廓字体还可从系统字体查找；`.ttf`、`.otf`、`.ttc` 按完整文件名匹配，字族名按字族查找。回退仅影响显示，不改写 DXF `STYLE`。
- 替换键按完整名称、文件名、去扩展名名称依次匹配，命中后不继续串联替换。异步加载在首次进度通知前捕获 `FontOptions`；在回调中替换配置只影响后续加载。
- 明确指定的轮廓字体文件或替换目标未找到时报告 `MissingExternalResource`；文件无法加载或系统中存在多个同名文件时报告 `StyleDegraded`。诊断会注明采用的字体。没有匹配 SHX 文件的无扩展名旧式名称仍保留原回退行为，不视为缺失的轮廓文件。
- 文本 SHX 支持 AutoCAD-86 **unifont**。找到可读取的原 SHX 时优先使用其字形。显式声明的 SHX（含 `simplex.shx`）缺失时报告 `MissingExternalResource`；文件存在但不可读取或格式不支持时报告 `StyleDegraded`。未声明字体时可静默回退。
- 原 SHX 缺失或无法读取时，以 **Relief SingleLine**（拉丁）作为主字体。主字体未覆盖的中文默认回退到 **Hei Stroke**；没有可用的单线字形时使用轮廓字体。可显式指定 `fallbackCjkFontFamily`，让中文走轮廓回退。Bigfont SHX 组合仍不支持，可通过 `Substitutions` 映射到轮廓字体族。
- 替代字体的字宽、字形和换行可能与原 SHX 不同，竖排依据替代字体度量近似，未做 AutoCAD 显示对照。

Relief SingleLine 的 SVG 和 Hei Stroke 的 PSF 字形数据均按 **SIL OFL 1.1** 随控件分发，版权声明及许可证见 [`LICENSES/`](LICENSES/)；固定上游版本见 [`NOTICE`](NOTICE)。Hei Stroke 来自 penplot 的独立 OFL 字体资源，不引入 penplot 代码。

复杂线型优先使用 DXF 引用的外部 SHX 形状文件；对于原 `ltypeshp.shx` 支持的五种形状，原资源不可用时使用随控件分发的 QCAD 公有领域 [`ltypeshp.cxf`](CADViewerControl/Resources/Fonts/ltypeshp.cxf) 近似回退，并报告 `StyleDegraded`。DXF `LTYPE` 组码 75 的形状编号 `130–134` 对应 `TRACK1`、`ZIG`、`BOX`、`CIRC1`、`BAT`；回退保留 CXF 原始坐标及其起点 bulge、闭合规则，不调整 DXF 定义的站位、比例、旋转或偏移。回退外观未与 AutoCAD 做显示对照。原 `ltypeshp.shx` 不入库、不随 DLL 发布；如需原形状，可将有权使用的文件放在图纸目录、`FontOptions.SearchPaths` 或应用程序基目录下的 `Fonts` 目录中。

## 仓库结构

```
CADViewerControl/                # 核心 WPF 控件库（解析、场景、渲染、宿主 API；不含 PDFium）
CADViewerControl.PdfUnderlay/     # 可选 PDF 底图渲染扩展包（PDFtoImage / SkiaSharp / PDFium）
Demo/                             # 示例宿主应用
Tests/                            # 单元 / 集成 / Public API 快照测试（夹具见 Tests/Fixtures/README.md）
scripts/                          # 打包与独立 WPF 宿主烟雾验证脚本
ACadSharp/                        # submodule：DXF/DWG 解析
docs/                 # 行为规范与 API/渲染说明（含 CADViewer.md）
```

`Tests/Fixtures/` 内随附 ezdxf 的 `examples_dxf` 和 netDxf 的 `sample.dxf`、`sample binary.dxf` 及伴随资源 `image.jpg`、`sample.pdf`、`shape.shx`（均为 MIT 样例）。仅限本机测试的工程图纸可放入 [Tests/Fixtures/External/](Tests/Fixtures/External/README.md)，按需运行本地回归。该目录下的图纸、配套资源和报告由 Git 忽略，并排除在测试项目构建之外。已有的仓库外样例查找规则见 [Tests/Fixtures/README.md](Tests/Fixtures/README.md)。

## 文档

| 文档 | 内容 |
| --- | --- |
| [docs/CADViewer.md](docs/CADViewer.md) | Host API Reference、加载诊断、内部加载与渲染流程 |
| [CHANGELOG.md](CHANGELOG.md) | v1.0.0 变更记录与 pre-1.0 破坏性整理迁移说明 |
| [docs/dxf-compatibility-matrix.md](docs/dxf-compatibility-matrix.md) | 仓库内 49 份 DXF 样例的逐图加载结果与诊断基线 |
| [docs/dxf-draw-order.md](docs/dxf-draw-order.md) | 绘制顺序 |
| [docs/autocad-entity-visual-styles.md](docs/autocad-entity-visual-styles.md) | 实体视觉样式 |
| [docs/dxf-hatch-gradient-formulas.md](docs/dxf-hatch-gradient-formulas.md) | HATCH 渐变公式 |
| [LICENSE](LICENSE) | GNU AGPL v3 许可证全文（英文） |
| [NOTICE](NOTICE) | 第三方版权与许可（英文） |

显示行为以 **AutoCAD** 为对照标准；未经验证的行为会在文档或加载诊断中标明。

## 依赖

| 组件 | 用途 |
| --- | --- |
| [ACadSharp](https://github.com/rymwf/ACadSharp)（上游 [DomCR/ACadSharp](https://github.com/DomCR/ACadSharp)） | DXF 文档解析（私有随包捆绑） |
| [OpenTK](https://opentk.net/) / [OpenTK.GLWpfControl](https://www.nuget.org/packages/OpenTK.GLWpfControl) | OpenGL 与 WPF 集成 |
| [LibTessDotNet](https://github.com/speps/LibTessDotNet) | 多边形三角化 |
| `CADViewerControl.PdfUnderlay`（可选） | `PDFtoImage` / `SkiaSharp` / `PDFium` PDF 底图光栅化（核心包不包含） |

## 许可

Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>

除第三方组件外，本仓库中 CADViewerControl 的源代码与配套文档按 [AGPL-3.0-only](LICENSE) 提供（仅限第 3 版）。AGPL 允许商业使用和收费销售，使用时仍须遵守其条款。

如需在 AGPL 条款之外取得闭源集成或随产品再分发的授权，请联系版权方 [rymwf](mailto:yangzs8888@hotmail.com)。商业授权以双方另行签署的书面协议为准，本说明不授予额外权利。

第三方组件与随附资源沿用各自许可，详见 [NOTICE](NOTICE)。分发时须保留 `NOTICE` 及适用的版权声明；NuGet 包通过 `buildTransitive` 自动将 `LICENSE`、`NOTICE` 与 `LICENSES/` 复制到宿主的构建及发布输出目录（可在宿主 `.csproj` 中设置 `<CADViewerControlCopyLicenseFiles>false</CADViewerControlCopyLicenseFiles>` 关闭自动复制）。`ACadSharp` 子模块仍遵循其上游 [MIT License](ACadSharp/LICENSE)。

在适用法律允许的范围内，软件按“现状”提供。担保与责任限制以适用的许可证或已签署的商业协议为准。

## 反馈与贡献

欢迎通过 Issue 报告问题或提出建议。

本仓库同时提供 `AGPL-3.0-only` 与独立商业授权。提交代码、测试、文档或资源修改前，请先阅读 [贡献指南](CONTRIBUTING.md) 与 [贡献者许可协议](CLA.md)，通过 Issue 沟通，并在合入前由有权主体按协议流程明确书面确认，允许项目方在 AGPL 与独立商业条款下修改、分发及再许可其贡献。贡献者保留其版权。
