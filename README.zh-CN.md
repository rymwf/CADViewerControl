<div align="center">
  <h1>CADViewerControl</h1>
  <p><strong>可嵌入的 WPF 只读 DXF 浏览控件（OpenGL 4.5 实时渲染）</strong></p>
  <p>无需安装 AutoCAD · 支持 DXF AC1009–AC1032（R11/R12–2018，ASCII 与二进制）</p>
  <p>
    <a href="https://github.com/rymwf/CADViewerControl/actions/workflows/windows-ci.yml"><img src="https://github.com/rymwf/CADViewerControl/actions/workflows/windows-ci.yml/badge.svg" alt="Windows CI" /></a>
    <a href="https://www.nuget.org/packages/CADViewerControl"><img src="https://img.shields.io/nuget/v/CADViewerControl.svg?label=CADViewerControl" alt="NuGet CADViewerControl" /></a>
    <a href="https://www.nuget.org/packages/CADViewerControl.PdfUnderlay"><img src="https://img.shields.io/nuget/v/CADViewerControl.PdfUnderlay.svg?label=PdfUnderlay" alt="NuGet CADViewerControl.PdfUnderlay" /></a>
    <a href="https://dotnet.microsoft.com/"><img src="https://img.shields.io/badge/.NET-8.0%20%7C%2010.0%20WPF-512BD4" alt=".NET 8 and 10 WPF" /></a>
    <a href="LICENSE"><img src="https://img.shields.io/badge/License-AGPL--3.0--only%20%2B%20Commercial-blue.svg" alt="Dual License" /></a>
  </p>
  <p><a href="README.md">English</a> | <strong>简体中文</strong></p>
  <p><strong><a href="https://github.com/rymwf/CADViewerControl/releases">下载免安装体验版 Demo（Windows x64，无需 .NET 运行时或 AutoCAD）</a></strong> · <a href="https://github.com/rymwf/CADViewerControl/issues">问题反馈</a></p>
  <br />
  <img src="https://github.com/user-attachments/assets/f5c40da8-d1ae-49b0-8707-a16c67b58fb8" alt="CADViewerControl Demo 实机演示：3D 旋转与 AutoCAD 视觉样式、2D 建筑工程图缩放搜索拾取、纸空间布局" width="800" />
  <p><sub>实机演示：3D 环绕与 AutoCAD 视觉样式切换 · 3.7 万+ 实体 2D 建筑图缩放/搜索/拾取 · 纸空间布局（<a href="Tests/Fixtures/sample.dxf"><code>sample.dxf</code></a>，<a href="Tests/Fixtures/netDxf-MIT.txt">MIT</a>）</sub></p>
</div>

---

## 核心亮点

- **独立 OpenGL 4.5 实时渲染** — 直接解析并渲染 DXF（`AC1009`–`AC1032`，ASCII 与二进制），无需安装 AutoCAD 或 COM 组件。
- **10 种 AutoCAD 风格视觉样式** — 支持二维线框、线框、消隐、着色、带边着色、真实、概念、灰度、X 射线和素描（`TwoDWireframe`、`Wireframe`、`Hidden`、`Shaded`、`ShadedWithEdges`、`Realistic`、`Conceptual`、`Grayscale`、`XRay`、`Sketchy`）。
- **符合 WPF 惯用法的集成体验** — 继承 `System.Windows.Controls.Control`（内部组合封装 `GLWpfControl`，不泄漏 OpenTK 类型），`Loaded` 时自动初始化并提供设计器安全占位，完整 `DependencyProperty` 绑定，默认 `RenderOnDemand = true`（静止 0 FPS），OpenGL 初始化失败时通过 `InitializationFailed` 优雅降级不击穿宿主。
- **面向真实工程图纸设计** — 支持模型空间、纸空间布局与交互式矩形视口、RTC 双精度大坐标防抖、BVH 空间索引与 MultiDraw 批处理、图层/实体属性检查、10 种标准视角、坐标互转及离屏 `RenderToBitmap` 截图导出。
- **异步加载与结构化诊断** — `LoadDxfAsync` 支持文件路径与 `Stream`，支持取消/抢占、机器可读的 `DxfLoadErrorCode` 与实体级 `DxfLoadResult.Issues`。
- **模块化 NuGet 分发** — 核心包轻量无 `PDFium`/`SkiaSharp`；按需安装可选包 `CADViewerControl.PdfUnderlay` 即可零配置启用 `PDFUNDERLAY` 渲染。随包提供 `.snupkg` 符号包、SourceLink、XML 文档注释及 `buildTransitive` 许可自动复制。

## 快速开始

**运行前提：** Windows 桌面 WPF 宿主，目标框架 `net8.0-windows` 及以上（`net8.0-windows`、`net9.0-windows`、`net10.0-windows`），显卡驱动需支持 **OpenGL 4.5** 与 **`WGL_NV_DX_interop`**。

### 1. 安装 NuGet 包

```bash
dotnet add package CADViewerControl

# 可选：如需渲染 DXF PDFUNDERLAY 实体，再安装扩展包
dotnet add package CADViewerControl.PdfUnderlay
```

### 2. 在 XAML 中声明控件

```xml
<Window xmlns:cad="clr-namespace:CadViewer3D;assembly=CADViewerControl">
    <cad:CADViewerControl x:Name="Viewer"
                          VisualStyle="TwoDWireframe"
                          ShowGrid="True"
                          RenderOnDemand="True" />
</Window>
```

控件默认 `AutoInitialize="True"`，会在 `Loaded` 自动完成初始化，并在 XAML 设计器中显示安全占位。如需手动控制初始化时机，可设置 `AutoInitialize="False"` 并调用 `TryInit()` / `Init()`。

### 3. 异步加载 DXF 图纸

```csharp
var result = await Viewer.LoadDxfAsync(@"C:\drawings\sample.dxf");
if (!result.IsSuccess)
{
    // 失败、取消或被新请求取代：查看 result.ErrorCode 与 result.ErrorMessage。
}
else if (result.Issues.Count > 0)
{
    // 部分成功：图纸已显示，查看 result.Issues 中的降级、跳过或缺失资源诊断。
}

// 常用宿主操作
Viewer.VisualStyle = VisualStyle.ShadedWithEdges;
Viewer.SetStandardView(StandardView.IsometricSW);
Viewer.TrySetLayerVisibility("0", true);
Viewer.SetActiveLayout("Layout1");
var snapshot = Viewer.RenderToBitmap();
```

完整的方法、属性、事件、线程约束和错误码见 [Host API Reference](docs/CADViewer.md#host-api-reference)；`FontOptions`、`HatchPatternFiles` 等资源配置见 [docs/dxf-resources-and-compatibility.md](docs/dxf-resources-and-compatibility.md)。

## DXF 能力支持

支持文件头 `$ACADVER` 为 **`AC1009`–`AC1032`**（AutoCAD R11/R12–2018，ASCII 与二进制；AutoCAD 2026 可另存为 AutoCAD 2018 DXF）。低于 `AC1009`（如 `AC1006`）、高于 `AC1032` 或缺少 `$ACADVER` 的文件将被拒绝并返回结构化错误码。

| 类别 | 主要实体 |
| --- | --- |
| 基础几何 | `LINE`、`LWPOLYLINE`、`POLYLINE`（2D/3D、多面/多边形网格）、`ARC`、`CIRCLE`、`ELLIPSE`、`SPLINE`、`MLINE`、`MESH`、`3DFACE`、`SOLID`、`POINT`、`RAY`、`XLINE` |
| ACIS / 曲面代理 | `3DSOLID`、`REGION`、`BODY`（显示可用代理面/边；不计算精确 ACIS 曲面） |
| 文字与标注 | `TEXT`、`MTEXT`、`DIMENSION`（对齐、线性、径向、直径、角度、弧长、坐标）、`LEADER`、`MULTILEADER`、`TOLERANCE` |
| 块与填充 | `INSERT`、`HATCH`（内嵌/外部 `.pat` 图案 + 全部 9 种标准渐变）、`WIPEOUT` |
| 外部资源 | `IMAGE`；`PDF UNDERLAY`（通过可选包 `CADViewerControl.PdfUnderlay` 或自定义 `IPdfUnderlayRenderer`） |

**验证说明：** 显示行为以 **AutoCAD** 为唯一对照标准。上表表示加载器覆盖相应实体分支，不代表所有 DXF 特性均已与 AutoCAD 完全一致。详尽的支持边界、`.pat` 查找顺序、字体/SHX/OFL 回退、复杂线型 `ltypeshp.cxf` 回退与未验证说明见 [docs/dxf-resources-and-compatibility.md](docs/dxf-resources-and-compatibility.md)；仓库 49 份样例的诊断基线见 [docs/dxf-compatibility-matrix.md](docs/dxf-compatibility-matrix.md)。

## 从源码构建与运行 Demo

- **从源码构建或用 `dotnet run` 启动：** 安装 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)。
- **直接体验预编译 Demo（无需安装 .NET 运行时）：** 从 [GitHub Releases](https://github.com/rymwf/CADViewerControl/releases) 下载独立部署包 `CADViewerControl-Demo-<version>-win-x64.zip`，完整解压后双击 `Demo.exe` 即可运行。可打开自带 `Samples/sample.dxf` 或拖入你自己的 DXF 图纸（显卡驱动仍需支持 OpenGL 4.5 与 `WGL_NV_DX_interop`）。

```bash
git clone --recurse-submodules https://github.com/rymwf/CADViewerControl.git
cd CADViewerControl
dotnet build CADViewerControl.slnf -c Release
dotnet run --project Demo
```

> 仅安装 .NET 10 SDK 时推荐使用 `CADViewerControl.slnf`（加载 `CADViewerControl`、`CADViewerControl.PdfUnderlay`、`Demo` 与 `Tests` 四个主工程，避开 `ACadSharp` 的 `net48` 解决方案目标）。若克隆时未拉取子模块，请运行 `git submodule update --init --recursive`。
>
> CI 中的 Mesa `llvmpipe` 仅用于离屏自动化测试，请**不要**将 Mesa `opengl32.dll` 拷入 `Demo` 输出目录。

### 仓库结构

```text
CADViewerControl/                # 核心 WPF 控件库（不含 PDFium）
CADViewerControl.PdfUnderlay/    # 可选 PDF 底图渲染扩展包（PDFtoImage / SkiaSharp / PDFium）
Demo/                            # 示例 WPF 宿主应用
Tests/                           # 单元 / 集成 / DXF 语料 / Public API 快照测试
scripts/                         # Demo 独立打包与 NuGet 独立 WPF 宿主烟雾验证脚本
ACadSharp/                       # Git submodule：DXF/DWG 解析（rymwf/ACadSharp）
docs/                            # API 参考、渲染规范与兼容性文档
```

## 文档导航

| 文档 | 内容 |
| --- | --- |
| [docs/CADViewer.md](docs/CADViewer.md) | Host API Reference、加载诊断、线程生命周期与内部实现 |
| [docs/dxf-resources-and-compatibility.md](docs/dxf-resources-and-compatibility.md) | DXF 版本规则、实体边界、Hatch、字体/SHX 与 `ltypeshp.cxf` 回退细则 |
| [docs/dxf-compatibility-matrix.md](docs/dxf-compatibility-matrix.md) | 仓库内 49 份 DXF 样例的逐图加载结果与诊断基线 |
| [docs/autocad-entity-visual-styles.md](docs/autocad-entity-visual-styles.md) | 实体视觉样式语义说明 |
| [docs/dxf-draw-order.md](docs/dxf-draw-order.md) | 绘制顺序与 `SORTENTSTABLE` 行为 |
| [docs/dxf-hatch-gradient-formulas.md](docs/dxf-hatch-gradient-formulas.md) | 对照 AutoCAD 2026 校准的 `HATCH` 渐变公式 |
| [CHANGELOG.md](CHANGELOG.md) | v1.0.0 变更记录与 pre-1.0 迁移说明 |
| [LICENSE](LICENSE) · [NOTICE](NOTICE) | GNU AGPL v3 许可证全文与第三方声明 |

## 核心依赖

| 组件 | 用途 |
| --- | --- |
| [ACadSharp](https://github.com/rymwf/ACadSharp)（上游 [DomCR/ACadSharp](https://github.com/DomCR/ACadSharp)） | DXF 文档解析（私有随包捆绑，MIT） |
| [OpenTK](https://opentk.net/) / [OpenTK.GLWpfControl](https://www.nuget.org/packages/OpenTK.GLWpfControl) | OpenGL 4.5 与 WPF 集成 |
| [LibTessDotNet](https://github.com/speps/LibTessDotNet) | 多边形三角化 |
| `CADViewerControl.PdfUnderlay`（可选） | `PDFtoImage` / `SkiaSharp` / `PDFium` PDF 底图光栅化（核心包不包含） |

## 许可与商业授权

Copyright (c) 2025-2026 rymwf &lt;yangzs8888@hotmail.com&gt;

**CADViewerControl** 采用 **`AGPL-3.0-only`** 与 **独立商业授权** 双重许可：

| | 开源许可（`AGPL-3.0-only`） | 独立商业授权 |
| --- | --- | --- |
| **适用场景** | 开源项目及遵守 AGPL 条款的商业应用 | 闭源产品与专有软件嵌入集成 |
| **闭源集成** | 不允许（须遵守 AGPL 义务） | 允许（以签署的商业协议为准） |
| **再分发要求** | 须遵守 [AGPL-3.0-only](LICENSE)（含源码公开等条款） | 按双方签署的书面商业协议执行 |
| **获取方式** | 随本仓库提供（[LICENSE](LICENSE)） | 联系版权方 [rymwf](mailto:yangzs8888@hotmail.com) 或微信 `dongzhen_123`（备注 `CADViewerControl`） |

**评估与商业咨询：** 欢迎免费下载 Demo 或 NuGet 包用于评估与内部原型验证；如需闭源集成，可联系 [yangzs8888@hotmail.com](mailto:yangzs8888@hotmail.com) 或微信 `dongzhen_123`（请备注 `CADViewerControl`）沟通商业授权方案（对个人开发者、小团队与企业均友好）。

第三方组件与随附资源沿用各自许可，详见 [NOTICE](NOTICE)。NuGet 包通过 `buildTransitive` 自动将 `LICENSE`、`NOTICE` 与 `LICENSES/` 复制到宿主的构建及发布输出目录（可在宿主 `.csproj` 中设置 `<CADViewerControlCopyLicenseFiles>false</CADViewerControlCopyLicenseFiles>` 关闭自动复制）。`ACadSharp` 子模块仍遵循其上游 [MIT License](ACadSharp/LICENSE)。

在适用法律允许的范围内，软件按“现状”提供。担保与责任限制以适用的许可证或已签署的商业协议为准。

## 反馈与贡献

欢迎通过 Issue 报告问题、提交复现或提出建议！

如果工程图纸涉密不便在 GitHub Issue 中公开，可私下发送至 [yangzs8888@hotmail.com](mailto:yangzs8888@hotmail.com) 或微信 `dongzhen_123`（请备注 `CADViewerControl`）（仅用于本地调试，排查完成后删除）。

本仓库同时提供 `AGPL-3.0-only` 与独立商业授权。提交代码、测试、文档或资源修改前，请先阅读 [贡献指南](CONTRIBUTING.md) 与 [贡献者许可协议](CLA.md)，通过 Issue 沟通，并在合入前由有权主体按协议流程明确书面确认，允许项目方在 AGPL 与独立商业条款下修改、分发及再许可其贡献。贡献者保留其版权。
