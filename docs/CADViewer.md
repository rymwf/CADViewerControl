# CADViewer

宿主 API 最后核验：2026-12-30。

## 目录

- [Host API Reference](#host-api-reference)
  - [方法](#方法) · [属性与依赖属性](#属性与依赖属性) · [事件](#事件) · [辅助公开类型](#辅助公开类型)
  - [交互、光标与焦点契约](#交互光标与焦点契约) · [线程与资源生命周期](#线程与资源生命周期)
- [加载诊断](#加载诊断)
- [v1.0 预发布迁移说明（M1/M2）](#v10-预发布迁移说明m1m2)
- [内部实现](#内部实现)
  - [加载流程](#加载流程) · [渲染流程](#渲染流程)

## Host API Reference

下表覆盖 [`CadViewer3D.CADViewerControl`](../CADViewerControl/Host/CADViewerControl.cs) 自身声明的公开方法、属性（含 WPF 依赖属性）和事件，不包含 WPF `Control` 基类成员。控件继承自 `System.Windows.Controls.Control` 并实现 `IDisposable`，通过组合封装内部 `GLWpfControl`，公开继承链与导出类型不再暴露 OpenTK 或内部数学/图元类型（`Vec2`、`Vec3`、`Mat4`、`GeometryPrimitive`）。首次接入见 [中文 README 快速开始](../README.zh-CN.md#快速开始)（或英文 [Quick Start](../README.md#quick-start)），完整宿主示例见 [`Demo`](../Demo/)。

控件、加载结果、诊断、交互配置、图层快照、相机类型、事件参数、`VisualStyle` 和 `GridSpacingInfo` 位于 `CadViewer3D`；`FontOptions` 和 `HatchGradientShiftOptions` 位于 `CadViewer3D.Load`。

### 方法

| 签名 | 说明 |
| --- | --- |
| `void Init()` | 显式初始化控件和渲染资源（幂等，失败时抛出异常）。默认 `AutoInitialize = true` 时会在 `Loaded` 自动调用 `TryInit()`。 |
| `bool TryInit()` | 尝试初始化 OpenGL 视口；失败时不抛异常，改为记录 `InitializationError`、置 `InitializationState = Failed`、显示降级占位并触发 `InitializationFailed`。 |
| `void Dispose()` | 在控件 Dispatcher 线程上永久释放资源；重复调用安全。 |
| `DxfLoadResult LoadDxf(string path)` | 同步加载磁盘 DXF，阻塞 Dispatcher 直至完成；返回[加载诊断](#加载诊断)。 |
| `DxfLoadResult LoadDxf(Stream stream, string? baseDirectory = null, string? displayName = null)` | 同步加载 DXF 流（不释放调用方流；非可寻址或非零位置流自动内存缓冲）。`baseDirectory` 用于解析相对外部资源。 |
| `Task<DxfLoadResult> LoadDxfAsync(string path, CancellationToken cancellationToken = default)` | 推荐的磁盘加载入口。后台解析并在 Dispatcher 上传与换景；支持取消与并发抢占。 |
| `Task<DxfLoadResult> LoadDxfAsync(Stream stream, string? baseDirectory = null, string? displayName = null, CancellationToken cancellationToken = default)` | 推荐的流加载入口，不释放调用方流，支持取消与并发抢占。 |
| `void Clear()` | 清空当前图纸、释放场景/布局/选区/视口 GPU 资源并复位相机、`LastLoadedPath`、`LastDxfLoadResult` 与依赖属性，保留 OpenGL 上下文以供后续加载。 |
| `bool SetActiveLayout(string name)` | 按名称切换到 `Model` 或已加载的纸空间布局（不区分大小写）；未找到返回 `false`。 |
| `void ExitActiveViewport()` | 从当前双击进入的纸空间模型视口返回纸空间布局。 |
| `IReadOnlyList<ViewerLayerInfo> GetLayers()` | 返回活动空间（模型空间、纸空间或已进入视口）的结构化只读图层集合，含名称、开关、冻结、有效可见性、颜色及视口冻结状态。 |
| `bool TryGetLayer(string name, out ViewerLayerInfo? layer)` | 按名称（不区分大小写）查询活动空间图层快照。 |
| `bool TrySetLayerVisibility(string name, bool isVisible)` | 设置图层可见性（显示时自动解冻）；不存在返回 `false`。 |
| `bool TrySetLayerFrozen(string name, bool isFrozen)` | 设置图层文档级冻结状态；不存在返回 `false`。 |
| `void ShowAllLayers()` | 启用并解冻所有模型空间图层，并同步已加载布局。 |
| `void HideAllLayers()` | 关闭所有模型空间图层，并同步已加载布局。 |
| `int GetLayerCount()` | 获取活动空间（模型空间或当前布局）图层数量。 |
| `string GetLayerName(int index)` | *[已过时]* 请改用 `GetLayers()` / `TryGetLayer(...)`。按索引返回活动空间图层名；越界返回 `null`。 |
| `void SetLayerVisibility(string name, bool isVisible)` | 设置指定模型空间图层可见性并同步布局。 |
| `bool GetLayerVisibility(string name)` | 查询活动空间图层有效可见性（启用、未冻结且未在进入视口中冻结）。 |
| `bool GetLayerFrozen(string name)` | 查询活动空间图层是否文档级冻结或在当前进入视口中冻结。 |
| `void SetLayerFrozen(string name, bool isFrozen)` | 设置指定模型空间图层冻结状态并同步布局。 |
| `bool SetActiveLayoutLayerVisibility(string name, bool isVisible)` | 按文档/活动布局作用域设置图层可见性。 |
| `bool GetActiveLayoutLayerVisibility(string name)` | 查询活动布局/模型空间中指定图层的可见性。 |
| `void RemoveLayer(string name)` | 从当前场景移除指定图层，不修改源 DXF。 |
| `IReadOnlyList<ViewerEntitySummary> GetEntitySummaries()` | 获取活动空间顶层实体的摘要快照（与 `GetActiveLayoutEntitySummaries()` 语义一致）。 |
| `IReadOnlyList<ViewerEntitySummary> GetActiveLayoutEntitySummaries()` | 获取活动布局/模型空间顶层实体的摘要快照。 |
| `ViewerEntityDetails? GetEntityDetails(int entityId)` | 查询实体属性与世界空间边界框快照；未知 ID 返回 `null`。 |
| `ViewerEntityDetails? GetActiveLayoutEntityDetails(int entityId)` | 查询活动布局/模型空间实体的属性与边界框快照。 |
| `bool SelectEntity(int entityId)` | 按 ID 选择可见实体并触发 `SelectionChanged`。 |
| `bool SelectActiveLayoutEntity(int entityId)` | 在活动布局/模型空间按 ID 选择可见实体。 |
| `void ClearEntitySelection()` | 清除当前选择。 |
| `bool SetEntityVisibility(int entityId, bool isVisible)` | 设置实体可见性并重建绘制批次。 |
| `bool SetActiveLayoutEntityVisibility(int entityId, bool isVisible)` | 在活动布局/模型空间设置实体可见性。 |
| `bool GetEntityVisibility(int entityId)` | 读取实体自身可见性标记。 |
| `bool GetActiveLayoutEntityVisibility(int entityId)` | 读取活动布局/模型空间实体可见性标记。 |
| `bool CenterAndFitEntity(int entityId)` | 将活动相机定位到实体范围。 |
| `bool CenterAndFitActiveLayoutEntity(int entityId)` | 将活动相机定位到活动布局/模型空间实体范围。 |
| `void CenterAndFitLayer(string name)` | 将活动相机定位到指定图层范围。 |
| `void CenterAndFitContent()` | 居中并适配可见图纸范围（纸空间下复位布局视角）。 |
| `void ResetView()` | 将当前交互相机恢复到初始视图。 |
| `void ZoomIn()` / `void ZoomOut()` | 按标准滚轮步进放大/缩小。 |
| `bool ZoomToWindow(Point firstCorner, Point secondCorner)` | 按控件 DIP 矩形框选缩放并居中；小于 2 px 或射线退化时返回 `false`。 |
| `void ToggleProjection()` | 在正交和透视投影间切换；纸空间未进入视口时不改变投影。 |
| `void SetStandardView(StandardView view, bool fitContent = true)` | 切换为 10 种标准 AutoCAD 视角之一（`Top`/`Bottom`/`Front`/`Back`/`Left`/`Right`/`IsometricSW`/`SE`/`NE`/`NW`），可选适配可见范围。 |
| `ViewerCameraState GetCameraState()` | 捕获双精度世界坐标相机状态快照（已含 RTC `OriginOffset`）。 |
| `void SetCameraState(ViewerCameraState state)` | 恢复由 `GetCameraState()` 获取的相机状态（校验有限值与合法比例）。 |
| `void MoveToPoint(float x, float y, float z)` / `MoveToPoint(double x, double y, double z)` | 将当前交互相机目标平移到指定世界坐标（支持大坐标 RTC 偏移）。 |
| `bool TryScreenToWorld(Point screenPoint, out ViewerPoint3D worldPoint, double planeZ = 0.0)` | 将控件 DIP 坐标投射到水平面 `Z = planeZ`（考虑 HiDPI 与 RTC `OriginOffset`）。 |
| `bool TryWorldToScreen(ViewerPoint3D worldPoint, out Point screenPoint)` | 将双精度世界坐标投射为控件 DIP 坐标（点在相机后方时返回 `false`）。 |
| `BitmapSource? RenderToBitmap(int? pixelWidth = null, int? pixelHeight = null)` | 在临时离屏 FBO 中渲染当前视图为冻结 `BitmapSource`（BGRA32），不破坏实时缓冲与相机状态；未初始化时返回 `null`。 |
| `void RequestRender()` | 标记视口脏并调度一次重绘（默认按需渲染开启时用于外部触发刷新）。 |

### 属性与依赖属性

| 属性 | 类型 | 访问 | DP | 说明 |
| --- | --- | --- | --- | --- |
| `AutoInitialize` | `bool` | 读写 | 是 | 是否在 `Loaded` 时自动调用 `TryInit()`（设计时跳过），默认 `true`。 |
| `IsInitialized` | `bool` | 只读 | 只读 DP | OpenGL 视口与渲染资源是否就绪。 |
| `InitializationState` | `ViewerInitializationState` | 只读 | 只读 DP | `Uninitialized` / `DesignMode` / `Initialized` / `Failed` / `Disposed`。 |
| `InitializationError` | `ViewerInitializationError?` | 只读 | 只读 DP | 最近一次初始化失败的结构化错误（消息、诊断说明与原始异常）。 |
| `FallbackContent` | `object?` | 读写 | 是 | 初始化失败时显示的自定义降级 UI，为 `null` 时展示默认提示。 |
| `RenderOnDemand` | `bool` | 读写 | 是 | 默认 `true`（按需渲染）；设为 `false` 切为连续渲染，支持 `Init()` 前后切换。 |
| `ShowGrid` | `bool` | 读写（TwoWay 默认） | 是 | 控制背景网格显示；变更触发 `ShowGridChanged` 与 `GridSpacingChanged`。 |
| `CurrentGridSpacing` | `GridSpacingInfo` | 只读 | 只读 DP | 当前自适应次/主网格间距（图纸单位）。 |
| `VisualStyle` | `VisualStyle` | 读写（TwoWay 默认） | 是 | 视口视觉样式；变更触发 `VisualStyleChanged`。 |
| `ViewportBackgroundColor` | `Color` | 读写 | 是 | 视口背景色，也用于 `WIPEOUT` 遮罩。 |
| `IsOrtho` | `bool` | 读写（TwoWay 默认） | 是 | 是否正交投影（默认 `true`）；变更触发 `ProjectionChanged`。 |
| `InitialCameraMode` | `InitialCameraMode` | 读写 | 是 | 加载后初始模型相机模式（`FitVisibleExtents` / `DxfActiveViewportOrFit`）。 |
| `InteractionOptions` | `ViewerInteractionOptions` | 读写 | 是 | 键鼠、拾取、双进视口与文件拖放配置（默认关闭 `0`–`9` 图层热键）。 |
| `PdfUnderlayRenderer` | `IPdfUnderlayRenderer?` | 读写 | 是 | 可选单控件 PDF 底图光栅化后端；为空时使用 `PdfUnderlayRendering.Default`（安装 `CADViewerControl.PdfUnderlay` 可零配置自动启用）。 |
| `DiagnosticLogger` | `Action<ViewerLogEntry>?` | 读写 | 否 | 轻量同步结构化诊断日志回调（零外部依赖，吞掉回调异常）。 |
| `HatchPatternFiles` | `IReadOnlyList<string>` | 读写 | 是 | 后续加载使用的有序 `.pat` 文件或目录列表。 |
| `MaxHatchPatternSegments` | `int` | 读写 | 是 | 单个图案 `HATCH` 最大线段/点数（默认 `100,000`，范围 `100`–`10,000,000`）。 |
| `GradientShiftOptions` | `HatchGradientShiftOptions` | 读写 | 是 | 径向 `HATCH` 渐变偏移与切线参数。 |
| `FontOptions` | `FontOptions` | 读写 | 是 | 字体搜索路径、替代映射与回退字体配置。 |
| `LayoutNames` | `IReadOnlyList<string>` | 只读 | 只读 DP | 可用布局名列表，始终包含 `Model`。 |
| `ActiveLayoutName` | `string` | 只读 | 只读 DP | 当前显示的布局名；模型空间为 `Model`。 |
| `IsInViewport` | `bool` | 只读 | 只读 DP | 是否已进入纸空间模型视口进行交互。 |
| `SelectedEntity` | `ViewerEntityDetails?` | 只读 | 只读 DP | 当前选中实体快照；未选择时为 `null`。 |
| `LastLoadedPath` | `string?` | 只读 | 只读 DP | 最近一次加载尝试的路径或流显示名（`Clear()` 后重置为 `null`）。 |
| `LastDxfLoadResult` | `DxfLoadResult?` | 只读 | 只读 DP | 最近记录的加载结果（`Clear()` 后重置为 `null`）。 |

### 事件

| 事件 | 类型 | 何时触发 |
| --- | --- | --- |
| `FrameRendered` | `EventHandler<TimeSpan>?` | 每次完成一帧 OpenGL 绘制后（替代原基类 `GLWpfControl.Render`）。 |
| `InitializationFailed` | `EventHandler<ViewerInitializationFailedEventArgs>?` | OpenGL 视口初始化失败时。 |
| `LoadProgressChanged` | `EventHandler<DxfLoadProgressEventArgs>?` | 当前异步加载报告进度时。 |
| `LoadCompleted` | `EventHandler<DxfLoadCompletedEventArgs>?` | 当前异步加载结束时（含成功、部分成功、失败或取消）。 |
| `ActiveLayoutChanged` | `EventHandler?` | 切换布局、提交新图纸或 `Clear()` 后。 |
| `ActiveViewportChanged` | `EventHandler?` | 进入或退出纸空间模型视口时。 |
| `LayerVisibilityChanged` | `EventHandler?` | 图层可见性/冻结状态变更、移除图层或 `Clear()` 后。 |
| `SelectionChanged` | `EventHandler<ViewerEntitySelectionChangedEventArgs>?` | 选中实体变化时。 |
| `VisualStyleChanged` | `EventHandler?` | `VisualStyle` 属性变更时。 |
| `ShowGridChanged` | `EventHandler?` | `ShowGrid` 属性变更时。 |
| `ProjectionChanged` | `EventHandler?` | 投影模式（`IsOrtho`）变更时。 |
| `GridSpacingChanged` | `EventHandler?` | `CurrentGridSpacing` 变更时。 |
| `CameraChanged` | `EventHandler?` | 相机平移、旋转、缩放、标准视角或状态恢复后。 |
| `FileDropping` | `EventHandler<ViewerFileDroppingEventArgs>?` | 文件拖放执行内置加载前；设置 `Cancel = true` 或 `Handled = true` 可阻断加载。 |
| `DiagnosticLogReceived` | `EventHandler<ViewerLogEntry>?` | 控件输出结构化诊断日志条目时（在 Dispatcher 上触发）。 |

### 辅助公开类型

- 初始化：`ViewerInitializationState`、`ViewerInitializationError`、`ViewerInitializationFailedEventArgs`
- 交互：`ViewerInteractionOptions`、`ViewerFileDroppingEventArgs`
- PDF 底图扩展：`IPdfUnderlayRenderer`、`PdfUnderlayPageImage`、`PdfUnderlayRendering`（可选包 `CADViewerControl.PdfUnderlay` 提供 `PdfToImageUnderlayRenderer` 与 `PdfUnderlaySupport`）
- 图层：`ViewerLayerInfo`
- 相机与坐标：`ViewerPoint3D`、`StandardView`、`ViewerCameraState`、`InitialCameraMode`
- 诊断日志：`ViewerLogLevel`、`ViewerLogEntry`
- 加载结果：`DxfLoadStatus`、`DxfLoadErrorCode`、`DxfLoadIssueKind`、`DxfLoadIssue`、`DxfLoadResult`、`DxfLoadProgressStage`、`DxfLoadProgressEventArgs`、`DxfLoadCompletedEventArgs`
- 实体：`ViewerEntitySummary`、`ViewerEntityDetails`、`ViewerEntityBounds`、`ViewerEntityProperty`、`ViewerEntitySelectionChangedEventArgs`
- 显示：`VisualStyle`、`GridSpacingInfo`

### 交互、光标与焦点契约

- 默认 `InteractionOptions.EnableLayerHotkeys = false`（避免数字键 `0`–`9` 与宿主快捷键冲突）；如需旧行为，可显式设为 `true`。
- 拖放 `.dxf` 文件前先触发 `FileDropping`；宿主可校验路径或接管加载。
- 光标反馈：平移或罗盘拖拽时使用 `Cursors.SizeAll`，透视 3D 旋转及悬停可进入视口/罗盘时使用 `Cursors.Hand`；松开、移出控件、丢失捕获、`Unloaded` 或 `Dispose()` 后自动恢复宿主原有 `Cursor`（未本地设置时恢复为 `DependencyProperty.UnsetValue`）。
- 焦点契约：`Generic.xaml` 中默认设置 `Focusable="True"`、`KeyboardNavigation.TabNavigation="None"`、`KeyboardNavigation.IsTabStop="True"`，内部 `GLWpfControl.Focusable = false`，确保 `Tab` 焦点在宿主控件间正常流转而不会卡在渲染子控件内。

### 纸空间布局与 VIEWPORT

加载成功后恢复 DXF 保存时的活动选项卡。`$TILEMODE=0` 时打开与无数字后缀 `*Paper_Space` 关联的布局；`$TILEMODE=1` 或缺失时显示 `Model`。纸空间实体按纸空间坐标绘制，活动矩形模型视口使用目标点、DCS 视图中心、视向、扭转角、视高、渲染模式和冻结图层绘制模型空间；纸张有效时绘制白色纸张矩形及深灰色边界。双击矩形视口进入临时模型导航，按 `Esc` 返回纸空间。

非矩形视口边界当前按矩形范围显示；前/后裁剪面未应用。

### 线程与资源生命周期

- 在控件所属 WPF Dispatcher 线程上操作控件状态。跨线程调用同步 `LoadDxf` 返回 `DxfLoadStatus.Failed`（`ErrorCode = DxfLoadErrorCode.WrongThread`）；`LoadDxfAsync` 可从任意线程发起并自动封送至 Dispatcher。
- 新加载会取消尚未完成的旧请求。上传前取消返回 `DxfLoadStatus.Cancelled`（`ErrorCode = Cancelled`）；被新请求取代返回 `DxfLoadStatus.Superseded`（`ErrorCode = Superseded`），均保留原场景。
- 临时 `Unloaded` 会暂停渲染、取消进行中的加载并保留图纸；重新挂载后自动恢复并同步当前 DPI。
- 永久关闭窗口时应解除事件订阅并调用 `Dispose()`；此后 `Init()` 抛出 `ObjectDisposedException`。

本机 WPF 生命周期测试需要桌面会话与支持 `WGL_NV_DX_interop` 的驱动：

```powershell
dotnet test Tests/CADViewerControl.Tests.csproj -c Release -f net10.0-windows -p:BaseOutputPath=bin/Native/ --filter Category=LocalWpf -e CADVIEWER_WPF_TESTS=1
```

## 加载诊断

[`DxfLoadResult`](../CADViewerControl/Load/DxfLoadResult.cs) 提供机器可读的状态、错误码与实体级诊断：

| `DxfLoadStatus` | 含义 |
| --- | --- |
| `Success` | 新图纸已提交，`Issues` 为空（`IsSuccess == true`）。 |
| `PartialSuccess` | 新图纸已提交且可用，但存在跳过、降级或缺失资源（`IsSuccess == true`）。 |
| `Failed` | 加载或上传失败，保留之前已显示的图纸（`IsSuccess == false`）。 |
| `Cancelled` | 提交前已取消，保留之前已显示的图纸（`IsSuccess == false`）。 |
| `Superseded` | 提交前已被新请求取代，不污染 `LastDxfLoadResult` 且不发布 `LoadCompleted`（`IsSuccess == false`）。 |

| `DxfLoadErrorCode` | 含义 |
| --- | --- |
| `None` | 成功或部分成功。 |
| `NotInitialized` | 控件尚未初始化。 |
| `WrongThread` | 同步加载在非 Dispatcher 线程调用。 |
| `InvalidInput` | 路径为空或流为 `null` / 不可读。 |
| `FileNotFound` | 指定文件不存在。 |
| `UnsupportedFormat` | 扩展名不是 `.dxf`。 |
| `MissingVersionHeader` | ASCII DXF 缺少 `$ACADVER` 或内容过短/非法。 |
| `UnsupportedVersion` | DXF 版本超出支持范围。 |
| `ParseFailed` | `ACadSharp` 解析抛出异常或返回空文档。 |
| `GpuUploadFailed` | 上传 GPU 缓冲或布局场景失败。 |
| `Cancelled` | 加载被取消。 |
| `Superseded` | 加载被新请求取代。 |
| `UnexpectedError` | 其他未预期异常。 |

## v1.0 预发布迁移说明（M1/M2）

1. **控件基类变更（M1-01）**：`CADViewerControl` 改为继承 `System.Windows.Controls.Control`（不再继承 `GLWpfControl`）。原基类 `Render` 事件请迁移为 `FrameRendered`。
2. **内部类型收敛（M1-01）**：`Vec2`、`Vec3`、`Mat4`、`GeometryPrimitive` 收敛为 `internal`；公开 API 改用纯 BCL/WPF 类型（如 `ViewerPoint3D`、`ViewerCameraState`、`ViewerLayerInfo`、`System.Windows.Media.Color`）。
3. **默认按需渲染与自动初始化（M1-02 / M1-04）**：`RenderOnDemand` 默认变为 `true`；`AutoInitialize` 默认变为 `true`（`Loaded` 自动调用非抛出的 `TryInit()`）。若宿主在 XAML 外手动控时机，请设置 `AutoInitialize = false`。
4. **数字键图层热键默认关闭（M2-02）**：如需 `0`–`9` 快捷切换图层，请设置 `InteractionOptions = new ViewerInteractionOptions { EnableLayerHotkeys = true }`。
5. **取消与覆盖状态细分（M2-09）**：取消与被取代的加载不再返回 `DxfLoadStatus.Failed`，而是分别返回 `DxfLoadStatus.Cancelled` 与 `DxfLoadStatus.Superseded`（并配合 `ErrorCode`）。判断加载是否提交请使用 `result.IsSuccess`。
6. **图层索引接口标记过时（M2-03）**：`GetLayerName(int)` 已标记 `[Obsolete]`，请改用 `GetLayers()` 或 `TryGetLayer(...)`。
7. **`PDFtoImage` 拆分为可选扩展包（M3-02）**：核心 `CADViewerControl` 不再强依赖 `PDFtoImage` / `SkiaSharp` / `PDFium`。如需渲染 `PDFUNDERLAY` 实体，请额外安装 `CADViewerControl.PdfUnderlay`（零配置自动注册）或设置 `PdfUnderlayRenderer`；否则将保留裁剪边界并报告 `StyleDegraded` 诊断。

## 内部实现

本节供维护者查阅。内部类型、代码入口和渲染步骤不是宿主接口契约。

### 模块与命名空间

| 目录 | 命名空间 |
| --- | --- |
| `Host/` | `CadViewer3D` |
| `Camera/` | `CadViewer3D.Camera` |
| `Scene/` | `CadViewer3D.Scene`（CPU 场景模型：`Vec2`/`Vec3`/`Mat4`、`GeometryPrimitive`；不依赖 OpenTK） |
| `Render/` | `CadViewer3D.Render`（OpenGL/OpenTK 边界，`OpenTkAdapter` 与 Scene 类型互转） |
| `Load/` | `CadViewer3D.Load`（DXF 几何化；与 Scene 相同 CPU 类型，无 OpenTK 源码引用） |
| `Math/` | `CadViewer3D.Mathematics`（避免与 `System.Math` 冲突） |

### 加载流程

DXF 加载分两段：**CPU 解析/几何化**（可后台）与 **GPU 上传/换景**（必须在控件 Dispatcher + GL 上下文）。公开入口是 `LoadDxf`（同步）与 `LoadDxfAsync`（推荐）；拖放 `.dxf` 也会走异步路径。

#### 加载总览

```mermaid
flowchart TD
  A[LoadDxf / LoadDxfAsync] --> B{已 Init?}
  B -->|否| Z[Failed]
  B -->|是| C[取消上一次未完成加载]
  C --> D[DXFLoader.Load]
  D --> E[校验扩展名与 DXF 版本 AC1009–AC1032]
  E --> F[ACadSharp 解析 CadDocument]
  F --> G[建图层表]
  G --> H[按所属 BlockRecord 取得有序实体]
  H --> I[保留 Ray / XLine 原点与方向]
  I --> J[MeshCoalescer 合并细碎线]
  J --> K[BuildSpatialIndex]
  K --> L[返回 DxfLoadOutcome]
  L --> M[ApplyLoadOutcome]
  M --> N[RendererContext 上传 GPU + 适配相机]
  N --> O[替换当前 Scene 并 Dispose 旧景]
```

#### 请求协调与场景提交

`LoadDxfAsync` 用 `Task.Run` 执行 CPU 阶段。`DxfLoadCoordinator` 维护取消令牌和 generation；控件回到 Dispatcher 后检查请求是否仍可提交，释放已过期请求的候选场景。

`ApplyLoadOutcome`（仅当 `outcome.Scene != null`）：

1. `MakeControlContextCurrent` 确保控件所属 OpenGL 上下文当前。
2. `RendererContext.UploadScene` 准备 CPU 空间索引，并创建该上下文自己的 `SceneGpuResources` 与 `RenderScene`。
3. 按 AABB 居中并设置 `OrthoScale`，更新 `CameraController.InitCamera`。
4. 上传失败则回滚相机、释放候选资源并保留旧场景，结果标为 `Failed`。
5. 成功则提交新的 `RenderScene`，触发布局事件，记录 `LastDxfLoadResult`，再释放旧渲染场景。`LastLoadedPath` 在开始尝试加载时记录。

#### CPU 侧（`DXFLoader.Load`）

分阶段计时见内部 `DxfLoadProfile`（Trace 输出）：

| 阶段 | 内容 |
| --- | --- |
| 校验 | 仅 `.dxf`；`DXFLoader.Load` 要求 `$ACADVER` 为连续区间 `AC1009`–`AC1032`（AutoCAD R11/R12–2018，ASCII 与二进制）；低于 `AC1009`、高于 `AC1032` 或缺少 `$ACADVER` 将返回对应结构化错误码 |
| Parse | `DxfReader.Read`；读取 `CadDocument.ModelSpace` |
| Layers | 为每个 DXF 图层建 `Scene.Layer`（线型、可见、冻结） |
| Entities | 按有效绘制顺序逐个转换模型空间实体。`register`、`properties`、`geometry` 分别计量注册、属性快照、`AddEntity`（含块内转换），均包含在 Entities 内；循环中的其他开销单独计入 Entities 总时间。纸空间布局在 Spatial 后加载，计入总耗时 |
| Infinite | 保存挂起的 Ray/XLine；每帧按相机视锥裁剪可见线段 |
| Coalesce | `MeshCoalescer` 打包密集短线；无需合并的几何复用原对象，更新缓冲偏移，保留网格内相对索引与实体归属 |
| Spatial | 提取网格边，更新包围盒并建立 BVH。内部节点按最长轴进行中位划分，同中心按几何 ID 排序，叶子保留原有的提交顺序 |

三维绘制批次在构建或重建时按图层、渲染状态和分块 ID 排序。视口变化时，大范围视图按可见分块和图层筛选已排序批次；可见分块不超过总数的 1/8 时，仅收集可见分块并用相同规则排序。平面实体仍按 DXF 绘制顺序单独回放。

单实体转换（`AddEntity` → `AddEntityCore`）：

- `3DFACE` 在加载时保存四个双精度世界坐标角点。查询实体详情时才格式化属性字符串，不保留解析文档的引用。
- 实体自身不可见（DXF 组码 60=1）时按 DXF 语义直接跳过，不记录诊断；不可见 / 冻结图层保留可见性状态交由渲染层处理。
- 失败时 **回滚** 本实体写入的顶点、索引、实例、纹理与 mesh，避免脏数据。
- 支持类型经 `EntityConverterRegistry` 分发到 `Load/Conversion/Converters/*`（曲线、网格、文字、块、无限线等）。
- 不支持类型 → `UnsupportedEntity`；转换异常 → `ConversionFailed`。

块参照（`Insert`）：

1. 有属性或块内含需爆炸内容（如影像）→ `Explode` 递归转换。
2. 否则缓存 `BlockTemplate`，按插入变换实例化（同定义只烘焙一次；检测循环引用）。
3. 模板路径异常时回退 Explode。

无限线（Ray / XLine）：加载阶段保存原点、方向和单向/双向语义。有限几何用于初始相机适配；渲染前按当前相机视锥计算可见端点并更新顶点，因此平移、缩放或旋转后不会露出固定端点。没有任何有限几何时仍记 issue 并计入 skipped，以避免无法确定初始视图。

#### 加载代码入口

| 文件 | 职责 |
| --- | --- |
| `Host/CADViewerControl*.cs` | 拆分后的宿主控件（生命周期、加载、输入、图层与实体、选区、布局、相机与快照） |
| `Load/DXFLoader.cs` | 加载编排、AddEntity 包装、Registry 调度、灯光/无限线收尾 |
| `Load/Conversion/EntityConverterRegistry.cs` | 实体族 Converter 注册 |
| `Load/Conversion/Converters/*` | Mesh/Curve/Text 族（TEXT/MTEXT/Dimension/Shape·Tolerance）/Block/Infinite 转换 |
| `Load/Conversion/StyleResolver.cs` / `GeometryWriter.cs` / `LinetypeApplier.cs` | 共享样式/几何/线型 |
| `Load/Conversion/BlockInstancing.cs` / `HatchConversion.cs` / `XClipConversion.cs` | 块实例化、Hatch、XClip |
| `Load/DxfLoadResult.cs` | 状态、Issue、Profile、Outcome |
| `Load/FontLoader.cs` | 文字轮廓字体路径 |
| `Scene/MeshCoalescer.cs` | 线网合并 |
| `Scene/Scene.cs` | CPU 场景 |
| `Render/RendererContext.cs` / `SceneGpuResources.cs` | GPU |

### 渲染流程

控件继承 `System.Windows.Controls.Control` 并通过组合封装内部 `GLWpfControl`（OpenGL 4.5），在每次绘制完成后触发公开的 `FrameRendered` 事件，经 `FrameRenderer` 按视觉样式执行多个 Pass。

#### 渲染总览

```mermaid
flowchart TD
  A[CADViewerControl.Init] --> B[创建 GLWpfControl 与 OpenGL 4.5 上下文]
  B --> C[启用 Depth / Multisample / Blend，不启用 FramebufferSrgb]
  C --> D[订阅控件 Render += Draw]
  D --> E[每帧 Draw]
  E --> F[绑定 Camera UBO / 应用 VisualStyle]
  F --> G{HiddenLines?}
  G -->|是| H[FacePass depth-only]
  G -->|否| I[跳过深度预填]
  H --> J[常规 FacePass]
  I --> J
  J --> K[EdgePass]
  K --> L{ShowGrid?}
  L -->|是| M[Grid3D depth-tested，不写深度]
  L -->|否| N[WipeoutPass]
  M --> N
  N --> O[OverlayPass / WPF Present]
```

#### 帧内步骤（`FrameRenderer.Render`）

1. **清屏与视口**：清空颜色/深度缓冲，按相机宽高设置 `Viewport`，绑定相机 UBO（binding 0）。
2. **应用视觉样式**：控件所属 `RendererContext.Pipelines.ApplyDescriptor`，后续 shader uniform 与几何着色器参数（光照、透明度、Sketchy 描边强度等）据此写入。
3. **Hidden 深度预填**：`EdgeMode == HiddenLines` 时先用 `FacePass(depthOnly: true)` 只写深度，遮挡背面边。
4. **FacePass**：按 `FaceMode` / 透明度绘制实体面与原生线实体（LINE、ARC 等）。
5. **EdgePass**：按 `EdgeMode` 绘制由三角网格提取的边界边（`MeshEdges`）；与实体面共存时用 `PolygonOffset` 避免 z-fighting。
6. **可选网格**：场景几何之后，`ShowGrid` 时绘制全屏三角形；网格参与深度测试但不写入深度，避免遮挡共面二维实体。
7. **WipeoutPass**：按有序二维批次处理 `WIPEOUT` 遮罩与共面实体。
8. **OverlayPass**：处理选择框、UCS 图标和罗盘。预设 `TwoDWireframe` 隐藏 UCS 图标，但罗盘仍会显示。

#### 数据准备（加载 → GPU）

DXF 加载与每帧绘制分离：

| 阶段 | 位置 | 作用 |
| --- | --- | --- |
| 解析 / 几何化 | `Load/DXFLoader` | DXF → `Scene`（顶点、索引、图层、纹理） |
| 合并细碎线网 | `MeshCoalescer` | 把大量小线段打成更少 mesh，便于空间索引与 MultiDraw |
| 提取网格边 | `MeshEdgeBuilder`（CPU 加载阶段） | 优先使用实体原始拓扑边；只有没有拓扑数据的普通三角面才从三角形推导，避免四边形三角化对角线出现在网格线框中；对 `SurfaceMeshFill` 计算 isoline、crease facet 与 silhouette 候选边 |
| 空间索引 | `Scene.BuildSpatialIndex` | CPU 侧按 AABB 分块，并按 `LineType` / 图元 / 纹理 / 边种类生成批次和间接命令数据；曲面边按三种语义角色拆分批次 |
| 上传 | `RendererContext` / `SceneGpuResources` | 为当前 GL 上下文创建 VBO / IBO / 纹理 / 间接命令缓冲 |

`MESH` 实体的细分级别（DXF 组码 `91`）在加载时由 `MeshSubdivision` 按 Catmull-Clark 细分：显示面取细分曲面，等参线沿 level-0 拓扑边的极限曲线，轮廓候选来自细分后的显示面边（不含三角化对角线）；超过 16 位顶点上限（`65536`）或显示三角形预算（`250000`）、存在非零 crease（含 `-1` 永久折痕）、存在非面源边或逐顶点纹理坐标时回退控制网格并记录 `StyleDegraded` 诊断。样例 `MESH 504` 的细分级别为 2，因此 `Isolines` 样式显示 12×5 条曲线网格，`Facet edges`/`None` 样式显示平滑轮廓。

加载路径：`LoadDxf` / `LoadDxfAsync` → CPU `Scene` → `RendererContext.UploadScene` → `RenderScene` → 按 AABB 适配正交相机。

相机输入和公开相机操作只更新 CPU 相机状态；`FrameRenderer` 在控件自己的 GL 帧回调中上传相机数据并刷新视锥。显示状态变更需要重建绘制批次时，只更新该上下文持有的命令缓冲。

#### 场景提交（`RenderScene.Draw`）

每个 Pass 将 `RenderScene`、视锥和 `SceneDrawFilter` 交给 `RendererContext`：

1. 空间索引按视锥收集可见 `ChunkDrawBatch`。
2. `SceneDrawFilter` 过滤批次种类：
   - `SolidFacesOnly` / `FacesAndNativeLines` / `NativeLinesOnly` / `MeshEdgesOnly`
3. 由当前 RendererContext 的 Pipeline 缓存按批次选择 `Continuous`、`Texture`、`WideLine` 或 `SketchyLine` Pipeline，切换时绑定 VAO/VBO。
4. `MultiDrawArraysIndirect` / `MultiDrawElementsIndirect` 一次提交同 key 的多条间接绘制命令。

#### 视觉样式如何映射到 Pass

公开属性 `CADViewerControl.VisualStyle` → `VisualStyleCatalog` → `VisualStyleDescriptor`：

| 样式 | Face | Edge | 备注 |
| --- | --- | --- | --- |
| TwoDWireframe | Solid（无光照，保留实体色；3DFACE 与 Mesh/PolyfaceMesh/PolygonMesh 面不填充） | MeshEdges（Isolines） | 网格面仅显示源边；普通二维填充保留；关闭 UCS/罗盘 |
| Wireframe | None（只画原生线） | MeshEdges（Isolines） | 3D 线框，可显示 UCS/罗盘 |
| Hidden | None + 深度预填 | HiddenLines（FacetEdges 40° + silhouette） | 深度测试隐藏背面边 |
| Shaded | Solid + Phong 近似（双默认光 + 高光） | Off（None） | 平滑面光照，无模型边 |
| ShadedWithEdges | Solid + Phong 近似（双默认光 + 高光） | MeshEdges（Isolines） | 平滑面光照 + 完整网格边 |
| Realistic | Solid + Material（校准默认双光/默认高光回退） | Off（None） | 材质光照，无模型边 |
| Conceptual | Solid + Gooch（样例截图校准 tone） | MeshEdges（FacetEdges 40° + silhouette） | 概念光照，仅折边/轮廓 |
| Grayscale | Solid + Phong 漫反射近似 + 灰度（无高光） | MeshEdges（FacetEdges 40° + silhouette） | 白色轮廓 |
| XRay | Solid + Phong 漫反射近似 + `FaceOpacity=0.5` | MeshEdges（Isolines） | FacePass 关闭 depth write，双面照明，白色网格边 |
| Sketchy | None（不填充模型面） | MeshEdges（FacetEdges 40° + silhouette） | 屏幕空间几何着色器描边：普通直线单笔抖动+端点外伸，模型边与宽多段线轮廓 3 笔白色描边，`CurveStroke` 解析曲线与文字/表格保持单线稳定 |

默认照明按样例 VPORT（默认照明开启、`TwoDistantLights`）与 AutoCAD 2026 截图校准为两条跟随相机的远距光；非材质样式在相机 UBO 中提供相机基与相机空间光照权重/高光参数，`Realistic` 通过 `SceneLighting` 使用同一对默认光与强度，缺少显式材质时使用样式默认高光回退。

Realistic 使用 DXF 实体/图层材质的漫反射颜色、diffuse map、材质透明度与 opacity map；缺少贴图时保留材质颜色并写入加载诊断。非 Realistic 样式继续使用实体/图层颜色，DXF RasterImage 贴图仍按其自身图像通道绘制。

`3DSOLID`、`REGION` 和 `BODY` 的原始 SAT/SAB 数据当前没有 ACIS 求值内核。加载器使用 ACadSharp 解码出的 proxy shell/mesh 与 wire 数据；代理面可参与着色和隐藏线遮挡，只有线代理时保持线框并报告 `StyleDegraded`，没有可用代理时跳过并报告诊断。`IModelerGeometryProvider` 是后续接入 SAT/SAB 内核的内部边界。

#### 渲染代码入口

| 文件 | 职责 |
| --- | --- |
| `Host/CADViewerControl.cs` | Init、每帧 `Draw`、加载与相机 |
| `Render/FrameRenderer.cs` | 单帧编排 |
| `Render/Passes/*` | Face / Edge / Overlay |
| `Render/Pipeline.cs` | Shader 程序与 Pipeline 选择 |
| `Render/VisualStyles/*` | 样式描述与预设表 |
| `Scene/Scene.cs` | 上传、视锥裁剪、过滤绘制 |
| `Scene/SpatialIndex.cs` | 分块批处理与 MultiDrawIndirect |

### 优化线路

已实现的帧率优化包括线网合并、空间索引、MultiDraw、有序 2D 预计算与缓存，以及 WideLine LOD。

产品向后续想法（未实现）：

- 坐标轴无限延伸而不是固定长度
- 首次加载完成或更新后触发`CenterAndFitContent`方法
- 切换维度时不要重置视图，或者永远都是三维
