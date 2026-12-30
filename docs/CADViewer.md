# CADViewer

宿主 API 最后核验：2026-12-10。

## 目录

- [Host API Reference](#host-api-reference)
  - [方法](#方法) · [属性](#属性) · [事件](#事件) · [线程与资源生命周期](#线程与资源生命周期)
- [加载诊断](#加载诊断)
- [内部实现](#内部实现)
  - [加载流程](#加载流程) · [渲染流程](#渲染流程)

## Host API Reference

下表覆盖 [`CadViewer3D.CADViewerControl`](../CADViewerControl/Host/CADViewerControl.cs) 自身声明的公开方法、属性和事件，不包含 WPF `Control` 基类成员。控件继承自 `System.Windows.Controls.Control` 并实现 `IDisposable`，通过组合封装渲染宿主，公开继承链与导出类型不再暴露 OpenTK 或内部数学/图元类型。首次接入见 [README 的嵌入示例](../README.md#嵌入宿主应用)，完整宿主示例见 [`Demo`](../Demo/)。

控件、加载结果、事件参数、实体快照、`VisualStyle` 和 `GridSpacingInfo` 位于 `CadViewer3D`；`FontOptions` 和 `HatchGradientShiftOptions` 位于 `CadViewer3D.Load`。公开 API 不返回解析器文档、完整有序的 DXF group code 列表或原始文件字节。

### 方法

| 签名 | 说明 |
| --- | --- |
| `void Init()` | 显式初始化控件和渲染资源；默认 `AutoInitialize = true` 时会在 `Loaded` 自动调用 `TryInit()`，也可手动提前调用（幂等，失败时抛出异常）。 |
| `bool TryInit()` | 尝试初始化控件和渲染资源；失败时不抛异常，改为更新 `InitializationState`/`InitializationError`、显示降级占位并触发 `InitializationFailed`。 |
| `void Dispose()` | 在控件的 Dispatcher 线程上永久释放资源。宿主窗口关闭时调用；重复调用安全。 |
| `DxfLoadResult LoadDxf(string path)` | 同步加载 DXF，阻塞控件 Dispatcher 直至完成；返回[加载诊断](#加载诊断)。 |
| `Task<DxfLoadResult> LoadDxfAsync(string path, CancellationToken cancellationToken = default)` | 推荐的加载入口。后台解析，在控件 Dispatcher 上上传并换景；支持取消。拖放 DXF 也走异步加载。 |
| `bool SetActiveLayout(string name)` | 按名称切换到 `Model` 或已加载的纸空间布局，不区分大小写；未找到返回 `false`，空白或 `null` 名称会抛出参数异常。 |
| `void ShowAllLayers()` | 显示所有图层。 |
| `void HideAllLayers()` | 隐藏所有图层。 |
| `int GetLayerCount()` | 获取图层数。 |
| `string GetLayerName(int index)` | 按从零开始的索引获取图层名；越界时实际返回 `null`。 |
| `void SetLayerVisibility(string name, bool isVisible)` | 设置指定图层的可见性。 |
| `bool GetLayerVisibility(string name)` | 查询图层是否可见；未找到返回 `false`。 |
| `void RemoveLayer(string name)` | 从当前场景移除指定图层，不修改源 DXF。 |
| `IReadOnlyList<ViewerEntitySummary> GetEntitySummaries()` | 获取模型空间顶层实体的摘要快照。 |
| `ViewerEntityDetails? GetEntityDetails(int entityId)` | 查询实体属性与世界空间边界框快照；未知 ID 返回 `null`。 |
| `bool SelectEntity(int entityId)` | 按 ID 选择实体，不移动相机；未知 ID 返回 `false`。 |
| `void ClearEntitySelection()` | 清除选择，不移动相机。 |
| `bool SetEntityVisibility(int entityId, bool isVisible)` | 设置实体可见性；未知 ID 或实体无可更新的几何时返回 `false`。 |
| `bool GetEntityVisibility(int entityId)` | 读取实体自身的可见性标记；未知 ID 返回 `false`。 |
| `bool CenterAndFitEntity(int entityId)` | 将视图定位到实体范围；未知 ID 或无有效边界框时返回 `false`。 |
| `void CenterAndFitLayer(string name)` | 将视图定位到图层范围；未找到时不更新视图。 |
| `void ResetView()` | 将当前交互相机恢复到初始视图。 |
| `void CenterAndFitContent()` | 当前与 `ResetView()` 相同，恢复加载或布局设定的初始视图。 |
| `void ZoomIn()` | 放大当前视图。 |
| `void ZoomOut()` | 缩小当前视图。 |
| `void ToggleProjection()` | 在正交和透视投影间切换；未进入模型视口时不改变纸空间投影。 |
| `void MoveToPoint(float x, float y, float z)` | 设置当前交互相机的平移坐标。 |
| `void RequestRender()` | 标记视口脏并调度一次重绘（默认按需渲染开启时用于外部触发刷新）。 |

### 属性

| 属性 | 类型 | 访问 | 说明 |
| --- | --- | --- | --- |
| `LastLoadedPath` | `string?` | 只读 | 最近一次加载**尝试**的路径，含拖放，不一定是当前显示的图纸。 |
| `LastDxfLoadResult` | `DxfLoadResult?` | 只读 | 最近记录的加载结果；没有结果时为 `null`。加载进行中时可能仍是上一次的结果。 |
| `HatchPatternFiles` | `IReadOnlyList<string>` | 读写 | 后续加载使用的有序 PAT 文件或目录列表（目录按文件名不区分大小写扫描顶层 `*.pat`）；相对路径以图纸目录为基准。应用程序基目录下 `Patterns\` 中的顶层 `*.pat` 也会在该列表之后自动加载。 |
| `MaxHatchPatternSegments` | `int` | 读写 | 单个图案 `HATCH` 允许生成的最大线段与点数量，默认 `100000`、范围 `100`–`10000000`（对齐 AutoCAD `MAXHATCH`）；对后续加载生效。 |
| `GradientShiftOptions` | `HatchGradientShiftOptions` | 读写 | 后续加载使用的带偏移径向 HATCH 渐变配置。 |
| `FontOptions` | `FontOptions` | 读写 | 后续加载使用的[字体搜索、替代和回退配置](../README.md#字体搜索与回退)。 |
| `LayoutNames` | `IReadOnlyList<string>` | 只读 | 可用布局名，始终包含 `Model`。 |
| `ActiveLayoutName` | `string` | 只读 | 当前显示的布局名；模型空间为 `Model`。 |
| `SelectedEntity` | `ViewerEntityDetails?` | 只读 | 当前选中实体的详情快照；未选择时为 `null`。 |
| `ShowGrid` | `bool` | 读写 | 控制网格显示。 |
| `CurrentGridSpacing` | `GridSpacingInfo` | 只读 | 当前自适应网格间距 `MinorStep` / `MajorStep`，单位为图纸单位。 |
| `VisualStyle` | `VisualStyle` | 读写 | 视口视觉样式，如线框、着色、真实和 X 射线。 |
| `ViewportBackgroundColor` | `System.Windows.Media.Color` | 读写 | 视口背景色，也用于 `WIPEOUT` 遮罩。 |
| `IsOrtho` | `bool` | 读写 | 当前交互相机是否使用正交投影；未进入模型视口时不改变纸空间投影。 |
| `AutoInitialize` | `bool` | 读写 | 是否在 `Loaded` 时自动调用 `TryInit()`（设计时自动跳过），默认 `true`。 |
| `IsInitialized` | `bool` | 只读 | OpenGL 视口与核心渲染资源是否已就绪。 |
| `InitializationState` | `ViewerInitializationState` | 只读 | 初始化生命周期状态：`Uninitialized`、`DesignMode`、`Initialized`、`Failed`、`Disposed`。 |
| `InitializationError` | `ViewerInitializationError?` | 只读 | 最近一次初始化失败的结构化错误（消息、诊断说明与原始异常）。 |
| `FallbackContent` | `object?` | 读写 | 依赖属性；初始化失败时显示在占位层上的自定义降级内容，为 `null` 时显示默认提示。 |
| `RenderOnDemand` | `bool` | 读写 | 是否启用按需渲染，默认 `true`（仅在状态/输入变更或调用 `RequestRender()` 时重绘）；设为 `false` 可切换为连续渲染，支持初始化前后动态切换。 |

### 事件

| 事件 | 类型 | 何时触发 |
| --- | --- | --- |
| `FrameRendered` | `EventHandler<TimeSpan>?` | 每次完成一帧 OpenGL 绘制后（替代原基类 `GLWpfControl.Render` 事件）。 |
| `InitializationFailed` | `EventHandler<ViewerInitializationFailedEventArgs>?` | OpenGL 视口初始化失败时（`Loaded` 自动初始化、`TryInit()` 或 `Init()`）。 |
| `LoadProgressChanged` | `EventHandler<DxfLoadProgressEventArgs>?` | 当前异步加载报告进度时。 |
| `LoadCompleted` | `EventHandler<DxfLoadCompletedEventArgs>?` | 当前异步加载结束时，包括成功、部分成功、失败或取消。参数的 `FilePath` 和 `Result` 对应同一次加载。 |
| `ActiveLayoutChanged` | `EventHandler?` | 切换到另一布局或新图纸已提交时。用 `LoadCompleted` 或加载返回值读取本次加载结果。 |
| `SelectionChanged` | `EventHandler<ViewerEntitySelectionChangedEventArgs>?` | 选中项改变时；`PreviousEntity` / `CurrentEntity` 是变更前后的快照，可以为 `null`。 |

上述事件均在控件 Dispatcher 上触发。同步 `LoadDxf` 不触发 `LoadProgressChanged` 或 `LoadCompleted`。进度参数通过 `FilePath` 标识图纸，`Stage` 区分 `ReadingFile`、`ConvertingEntities`、`FinalizingScene` 与 `UploadingToGpu`。当 `IsIndeterminate` 为 `false` 时，`CurrentEntity`、`TotalEntities` 和 `Percentage` 表示 `Context` 对应的模型空间或纸空间布局内的实体转换进度，不是整份文件的进度。

### 纸空间布局与 VIEWPORT

加载成功后，控件恢复 DXF 保存时的活动选项卡。`$TILEMODE=0` 时打开与无数字后缀的 `*Paper_Space` 块记录关联的布局，即使该布局为空；`$TILEMODE=1`、缺少该变量或找不到对应布局时显示 `Model`。`LayoutNames` 提供 `Model` 与按 `TabOrder` 排列的已加载纸空间布局，宿主可通过 `SetActiveLayout` 切换。切换布局不会写回 DXF。

纸空间实体按纸空间坐标绘制，活动矩形模型视口使用其目标点、DCS 视图中心、视向、扭转角、视高、渲染模式和冻结图层绘制模型空间。纸张尺寸有效时，布局在白色画布上绘制白色纸张矩形及其深灰色边界（与 AutoCAD 2026 实测的纸空间背景和纸张边界一致），视口内的模型内容也使用白色纸张背景；纸张宽高缺失或无效时回退为白色布局背景。Demo 提供布局选择框；双击矩形视口进入临时模型导航，按 `Esc` 返回纸空间布局。

纸空间与各矩形视口的网格按 DXF `VIEWPORT` 状态位 `GridMode` / `AdaptiveGridDisplay`、组码 `15/25` 网格间距和组码 `61` 主网格频率读取：未启用网格的布局或视口不绘制网格；非自适应设置使用固定间距，自适应设置沿用查看器的自适应网格。当前尚未实现 `GRIDSTYLE` 点/线样式、`LIMITS` 外裁剪和运行时 `F7` 切换。

当前为基础支持，尚未与 AutoCAD 运行时对照验证。非矩形视口边界按矩形范围显示；透视视口以视高近似推导视场角，未映射镜头长度；前/后裁剪面未应用。模型空间的 `RAY` / `XLINE` 在纸空间视口中受视口矩形裁剪限制在视口区域内，不按单个视口重新计算共享无限线几何。

### 实体拾取与选择

视口中的左键按下并释放位移不超过 4 DIP 时按拾取处理；中键拖动平移视图。透视模式下，左键拖动旋转，右键拖动也可平移。拾取按相机射线选择最近的可见实体，选中实体会显示边界框描边并触发 `SelectionChanged`；点击空白清除选择。`SelectedEntity` 与 `GetEntityDetails` 返回当前加载场景的不可变快照；`entityId` 只用于当前场景。属性快照包含句柄、实体类型、图层、有效几何边界框和常见类型专属属性；未转换的实体仍可显示来源属性，但不可被视口拾取。控件 API 更新选择只改变选择状态，宿主可自行决定是否移动相机。

实体树选择仍会适应到该实体；视口拾取会同步树项高亮和左侧属性区，不会适应视图。Demo 属性区显示实体类型、句柄、图层、边界框以及加载时采集的属性。

### 线程与资源生命周期

- 在控件所属的 WPF Dispatcher 线程上调用 `Init()` 并操作控件状态。校验线程访问的成员在跨线程调用时会抛出 `InvalidOperationException`；不要依赖个别属性 getter 未校验线程这一实现细节。
- `LoadDxf` 从非 Dispatcher 线程调用时返回 `Failed`，不修改 `LastLoadedPath` 或 `LastDxfLoadResult`。`LoadDxfAsync` 可在控件 Dispatcher 仍可用时从任意线程发起；不要在 Dispatcher 上同步等待异步加载。
- 新加载会取消尚未完成的旧请求。上传前检测到当前请求的 `CancellationToken` 已取消时，返回 `Failed` 并报告 `Load cancelled.`，保留原场景。实体转换、包围盒更新、几何合并、网格边和空间索引构建会检查取消请求。同步 `DxfReader.Read`、单次排序和已经开始的 GPU 上传无法保证立即中断。
- 上传前已被取代的请求返回 `Failed`（`Load superseded.`），不提交场景，也不发布自己的 `LoadCompleted`。换图时先提交场景、设置 `LastDxfLoadResult`、释放旧资源，再通知选择清空、视口退出和布局变化。若回调同步打开另一张图，后一次加载的结果保留，先前已提交的请求仍返回它自己的结果。换图及永久释放期间，这些事件处理器抛出的异常会写入 Trace。
- 临时 `Unloaded` 会暂停渲染、取消进行中的加载并保留图纸。重新挂载到可视树后控件自动恢复。永久关闭窗口时，宿主应解除事件订阅并调用控件的 `Dispose()`；此后 `Init()` 抛出 `ObjectDisposedException`。

本机 WPF 生命周期测试需要 Windows 桌面会话和支持 `WGL_NV_DX_interop` 的驱动。使用单独的构建输出目录，避免加载 CI 离屏测试目录中的 Mesa DLL。该测试只使用仓库随附的样图，普通测试与 CI 默认跳过：

```powershell
dotnet test Tests/CADViewerControl.Tests.csproj -c Release -f net10.0-windows -p:BaseOutputPath=bin/Native/ --filter Category=LocalWpf -e CADVIEWER_WPF_TESTS=1
```

## 加载诊断

[`DxfLoadResult`](../CADViewerControl/Load/DxfLoadResult.cs) 是同步和异步加载返回的不可变结果；异步宿主也可通过 `LoadCompleted` 的 `FilePath` 与 `Result` 一起获取诊断。

| `DxfLoadStatus` | 含义 |
| --- | --- |
| `Success` | 新图纸已提交，渲染资源上传成功，`Issues` 为空。 |
| `PartialSuccess` | 新图纸已提交且可用，但有跳过、降级或缺失资源等问题；查看 `Issues`。 |
| `Failed` | 本次未提交新图纸。初始化、文件解析、取消或 GPU 上传等失败原因见 `ErrorMessage`；解析或上传失败时保留之前已显示的图纸。 |

| 属性 | 说明 |
| --- | --- |
| `Status` | 本次加载状态，见上表。 |
| `LoadedEntityCount` / `SkippedEntityCount` | 模型空间顶层实体中生成 / 未生成几何的数量，不是网格数，也不包含纸空间实体。 |
| `Issues` | 实体级问题列表，可包含块内部或纸空间布局的问题。 |
| `ErrorMessage` | 加载失败的说明，可为 `null`。 |

每条 `DxfLoadIssue` 提供实体类型 `EntityType`、可空的 DXF 句柄 `EntityHandle`、类别 `Kind` 和说明 `Message`。`Kind` 为 `UnsupportedEntity`、`ConversionFailed`、`MissingExternalResource` 或 `StyleDegraded`。上传失败时结果仍可能带有解析阶段的计数和问题；宿主应先检查 `Status`，不要用计数是否为零判断换景是否成功。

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
  D --> E[校验扩展名与 DXF 版本 ≥ AC2000]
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
| 校验 | 仅 `.dxf`；`DXFLoader.Load` 要求 `$ACADVER` 为 `AC1009`（R11/R12）或 `AC1015`–`AC1032`（2000–2018），R13/R14 暂不支持 |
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
| `Host/CADViewerControl.cs` | `LoadDxf` / `LoadDxfAsync` / `ApplyLoadOutcome` |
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

控件基于 OpenTK / OpenGL 4.5，通过 `GLWpfControl` 嵌入 WPF。控件自身的 `Render` 事件驱动每帧绘制，经 `FrameRenderer` 按视觉样式执行多个 Pass。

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
