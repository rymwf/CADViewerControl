# CADViewer

- 版本：1.0
- 日期：2025-11-05

可嵌入的 WPF DXF CAD 浏览控件公开 API 备忘。宿主应用引用 `CADViewerControl` 程序集并嵌入 `CadViewer3D.CADViewerControl`；仓库内 `Demo` 仅为用法示例。

## 命名空间

公开控件与加载结果类型位于根命名空间：

- `CadViewer3D`（`CADViewerControl`、`DxfLoadResult`、`DxfLoadStatus`、`DxfLoadIssue`）
- 实体选择快照：`ViewerEntitySummary`、`ViewerEntityDetails`、`ViewerEntityProperty`、`ViewerEntityBounds`、`ViewerEntitySelectionChangedEventArgs`

内部模块按职责划分：

| 目录 | 命名空间 |
| --- | --- |
| `Host/` | `CadViewer3D` |
| `Camera/` | `CadViewer3D.Camera` |
| `Scene/` | `CadViewer3D.Scene`（CPU 场景模型：`Vec2`/`Vec3`/`Mat4`、`GeometryPrimitive`；不依赖 OpenTK） |
| `Render/` | `CadViewer3D.Render`（OpenGL/OpenTK 边界，`OpenTkAdapter` 与 Scene 类型互转） |
| `Load/` | `CadViewer3D.Load`（DXF 几何化；与 Scene 相同 CPU 类型，无 OpenTK 源码引用） |
| `Math/` | `CadViewer3D.Mathematics`（避免与 `System.Math` 冲突） |

WPF 宿主引用示例：`clr-namespace:CadViewer3D;assembly=CADViewerControl`


## 接口方法

| 方法名 | 参数 | 描述 |
| --- | --- | --- |
| LoadDxf / LoadDxfAsync | `string path[, CancellationToken]` | 加载 DXF 并返回加载诊断 |
| LayoutNames / ActiveLayoutName | 只读属性 | 查询可用布局与当前布局；始终包含 `Model` |
| SetActiveLayout | `string name` | 切换到模型空间或已加载的纸空间布局；未知名称返回 `false` |
| ActiveLayoutChanged | 事件 | 加载图纸或切换布局后触发 |
| ShowAllLayers / HideAllLayers | `无` | 显示或隐藏所有图层 |
| GetLayerCount / GetLayerName | `int index`（仅 GetLayerName） | 查询图层列表 |
| SetLayerVisibility / GetLayerVisibility | `string layerName[, bool isVisible]` | 设置或查询图层可见性 |
| GetEntitySummaries | `无` | 获取模型空间实体摘要快照 |
| GetEntityDetails | `int entityId` | 获取实体属性与世界空间边界框快照 |
| SelectedEntity / SelectionChanged | 属性 / 事件 | 查询或监听当前选中实体 |
| SelectEntity / ClearEntitySelection | `int entityId` / `无` | 更新控件选择状态；不会改变相机 |
| SetEntityVisibility / GetEntityVisibility | `int entityId[, bool isVisible]` | 设置或查询实体可见性 |
| CenterAndFitEntity / CenterAndFitLayer | `int entityId` / `string layerName` | 将视图定位到实体或图层范围 |
| ResetView / CenterAndFitContent | `无` | 重置相机或适配当前内容 |
| ZoomIn / ZoomOut / ToggleProjection / MoveToPoint | 见方法签名 | 控制相机 |
| RemoveLayer | `string layerName` | 从当前场景移除图层 |

不存在的旧备忘方法 `GetLayerContent` 与 `SetLayerContent` 不属于当前公开 API。

### 纸空间布局与 VIEWPORT

加载时保留模型空间为默认显示；`LayoutNames` 提供 `Model` 与已加载的纸空间布局，宿主可通过 `SetActiveLayout` 切换。纸空间实体按纸空间坐标绘制，活动矩形模型视口使用其目标点、DCS 视图中心、视向、扭转角、视高、渲染模式和冻结图层绘制模型空间。Demo 提供布局选择框；双击矩形视口进入临时模型导航，按 `Esc` 返回纸空间布局。

当前为基础支持，尚未与 AutoCAD 运行时对照验证。非矩形视口边界按矩形范围显示；透视视口以视高近似推导视场角，未映射镜头长度；前/后裁剪面未应用。若模型包含 `RAY` / `XLINE`，布局视口会通过 `DxfLoadResult.Issues` 报告当前共享裁剪几何尚未按视口重算。此功能的显示一致性不代表与 AutoCAD 完全一致。

视口中的左键按下并释放位移不超过 4 DIP 时按拾取处理；中键拖动平移视图。透视模式下，左键拖动旋转，右键拖动也可平移。拾取按相机射线选择最近的可见实体，选中实体会显示边界框描边并触发 `SelectionChanged`；点击空白清除选择。`SelectedEntity` 与 `GetEntityDetails` 返回当前加载场景的不可变快照。属性快照包含句柄、实体类型、图层、有效几何边界框和常见类型专属属性；未转换的实体仍可显示来源属性，但不可被视口拾取。控件 API 更新选择只改变选择状态，宿主可自行决定是否移动相机。

实体树选择仍会适应到该实体；视口拾取会同步树项高亮和左侧属性区，不会适应视图。Demo 属性区显示实体类型、句柄、图层、边界框以及加载时采集的属性。

### 线程与资源生命周期

- 除 `LoadDxfAsync` 外，公开的图层、实体、相机和渲染属性 API 必须在控件所属的 WPF Dispatcher 线程调用；跨线程调用会抛出 `InvalidOperationException`。
- `LoadDxf` 在非 Dispatcher 线程调用时返回 `Failed`，不会修改控件的最近加载路径或结果。`LoadDxfAsync` 可从任意线程调用，控件会将场景提交切回 Dispatcher。
- 相机输入和公开相机操作只更新 CPU 相机状态；`FrameRenderer` 在控件自己的 GL 帧回调中上传相机数据并刷新视锥。
- DXF 解析阶段只创建 CPU 场景数据。上传后的 `RenderScene` 由控件的渲染上下文持有 OpenGL 资源；显示状态重建绘制批次时只更新该上下文的命令缓冲。
- 控件卸载会取消进行中的解析、解绑帧回调，并在 GL 上下文仍可用时释放场景、相机和 Pipeline 资源。卸载后的控件不支持重新初始化。

## 加载流程

控件加载 AutoCAD 2000–2018 DXF 并把模型空间对象转换为场景几何；解析器文档不会通过公开 API 返回。当前 API 不提供完整有序 group-code 列表或原始文件字节访问。

DXF 加载分两段：**CPU 解析/几何化**（可后台）与 **GPU 上传/换景**（必须在控件 Dispatcher + GL 上下文）。公开入口是 `LoadDxf`（同步）与 `LoadDxfAsync`（推荐）；拖放 `.dxf` 也会走异步路径。

### 总览

```mermaid
flowchart TD
  A[LoadDxf / LoadDxfAsync] --> B{已 Init?}
  B -->|否| Z[Failed]
  B -->|是| C[取消上一次未完成加载]
  C --> D[DXFLoader.Load]
  D --> E[校验扩展名与 DXF 版本 ≥ AC2000]
  E --> F[ACadSharp 解析 CadDocument]
  F --> G[建图层表]
  G --> H[遍历模型空间实体 AddEntity]
  H --> I[保留 Ray / XLine 原点与方向]
  I --> J[MeshCoalescer 合并细碎线]
  J --> K[BuildSpatialIndex]
  K --> L[返回 DxfLoadOutcome]
  L --> M[ApplyLoadOutcome]
  M --> N[RendererContext 上传 GPU + 适配相机]
  N --> O[替换当前 Scene 并 Dispose 旧景]
```

### 宿主侧（`CADViewerControl`）

| API | 线程 | 行为 |
| --- | --- | --- |
| `LoadDxf(path)` | 必须在 Dispatcher | 同线程完成 `DXFLoader.Load` + 渲染资源上传 |
| `LoadDxfAsync(path, ct)` | 可从任意线程发起 | 解析在 `Task.Run`；过期/取消结果不提交；上传切回 Dispatcher |
| 拖放 `.dxf` | 同上 | 内部调用 `LoadDxfAsync` |

并发与取消：

- `DxfLoadCoordinator` 为每次解析维护取消令牌和 generation；新加载会取消前一个请求。
- 异步解析完成后若已被更新的 generation 取代，会释放 CPU 候选 Scene，保留上一份有效渲染场景。
- 取消抛出 `OperationCanceledException` 时返回 `Failed`（“Load cancelled.”）。

`ApplyLoadOutcome`（仅当 `outcome.Scene != null`）：

1. `MakeControlContextCurrent` 确保控件所属 OpenGL 上下文当前。
2. `RendererContext.UploadScene` 准备 CPU 空间索引，并创建该上下文自己的 `SceneGpuResources` 与 `RenderScene`。
3. 按 AABB 居中并设置 `OrthoScale`，更新 `CameraController.InitCamera`。
4. 上传失败则回滚相机、释放候选资源并保留旧场景，结果标为 `Failed`。
5. 成功则提交新的 `RenderScene`，再释放旧渲染场景；结果写入 `LastDxfLoadResult` / `LastLoadedPath`。

### CPU 侧（`DXFLoader.Load`）

分阶段计时见内部 `DxfLoadProfile`（Trace 输出）：

| 阶段 | 内容 |
| --- | --- |
| 校验 | 仅 `.dxf`；`CheckDxfFileVersion` ≥ AutoCAD 2000 |
| Parse | `DxfReader.Read`；读取 `CadDocument.ModelSpace` |
| Layers | 为每个 DXF 图层建 `Scene.Layer`（线型、可见、冻结） |
| Entities | 遍历 `document.Entities.All`，逐个 `AddEntity` |
| Infinite | 保存挂起的 Ray/XLine；每帧按相机视锥裁剪可见线段 |
| Coalesce | `MeshCoalescer` 打包密集短线，降低后续 BVH 成本 |
| Spatial | 再 `UpdateAABB` + `BuildSpatialIndex` |

单实体转换（`AddEntity` → `AddEntityCore`）：

- 不可见 / 冻结图层实体记 `StyleDegraded` 并跳过。
- 失败时 **回滚** 本实体写入的顶点、索引、实例、纹理与 mesh，避免脏数据。
- 支持类型经 `EntityConverterRegistry` 分发到 `Load/Conversion/Converters/*`（曲线、网格、文字、块、无限线等）。
- 不支持类型 → `UnsupportedEntity`；转换异常 → `ConversionFailed`。

块参照（`Insert`）：

1. 有属性或块内含需爆炸内容（如影像）→ `Explode` 递归转换。
2. 否则缓存 `BlockTemplate`，按插入变换实例化（同定义只烘焙一次；检测循环引用）。
3. 模板路径异常时回退 Explode。

无限线（Ray / XLine）：加载阶段保存原点、方向和单向/双向语义。有限几何用于初始相机适配；渲染前按当前相机视锥计算可见端点并更新顶点，因此平移、缩放或旋转后不会露出固定端点。没有任何有限几何时仍记 issue 并计入 skipped，以避免无法确定初始视图。

### 结果与诊断

返回类型 `DxfLoadResult`（`LastDxfLoadResult`）：

| `DxfLoadStatus` | 含义 |
| --- | --- |
| `Success` | 无 issue，Scene 已就绪（异步路径下 GPU 上传也成功） |
| `PartialSuccess` | Scene 可用，但有跳过/降级实体（`Issues` 非空） |
| `Failed` | 文件级失败、取消、或 GPU 上传失败；`ErrorMessage` 有说明 |

`DxfLoadIssueKind`：`UnsupportedEntity` / `ConversionFailed` / `MissingExternalResource` / `StyleDegraded`。

### 关键代码入口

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

## 渲染流程

控件基于 OpenTK / OpenGL 4.5，通过 `GLWpfControl` 嵌入 WPF。每帧由宿主 `Render` 事件驱动，经 `FrameRenderer` 按视觉样式拆成多个 Pass 提交到 GPU。

### 总览

```mermaid
flowchart TD
  A[CADViewerControl.Init] --> B[启用 Depth / Blend / sRGB]
  B --> C[订阅 Render += Draw]
  C --> D[每帧 Draw]
  D --> E[VisualStyleCatalog.Get]
  E --> F[FrameRenderer.Render]
  F --> G[清屏 + 绑定 Camera UBO]
  G --> H{ShowGrid?}
  H -->|是| I[Grid3D Pass]
  H -->|否| J[按 EdgeMode 决定 Hidden 深度预填]
  I --> J
  J --> K[FacePass]
  K --> L[EdgePass]
  L --> M[OverlayPass UCS / Compass]
```

### 帧内步骤（`FrameRenderer.Render`）

1. **清屏与视口**：清空颜色/深度缓冲，按相机宽高设置 `Viewport`，绑定相机 UBO（binding 0）。
2. **应用视觉样式**：控件所属 `RendererContext.Pipelines.ApplyDescriptor`，后续 shader uniform（光照、透明度、草图抖动等）据此写入。
3. **可选网格**：`ShowGrid` 时用 `GraphicsPipelineGrid3D` 画全屏三角形，在片元里按射线与 XY 平面求交生成无限网格。
4. **Hidden 深度预填**：`EdgeMode == HiddenLines` 时，`FacePass(depthOnly: true)` 只写深度、不写颜色，用实体面遮挡背面边。
5. **FacePass**：按 `FaceMode` / 透明度绘制实体面与原生线实体（LINE、ARC 等）。
6. **EdgePass**：按 `EdgeMode` 绘制由三角网格提取的边界边（`MeshEdges`）；与实体面共存时用 `PolygonOffset` 避免 z-fighting。
7. **OverlayPass**：关闭深度测试后画 UCS 坐标轴与罗盘（由样式开关控制；2D 线框强制关闭罗盘）。

### 数据准备（加载 → GPU）

DXF 加载与每帧绘制分离：

| 阶段 | 位置 | 作用 |
| --- | --- | --- |
| 解析 / 几何化 | `Load/DXFLoader` | DXF → `Scene`（顶点、索引、图层、纹理） |
| 合并细碎线网 | `MeshCoalescer` | 把大量小线段打成更少 mesh，便于空间索引与 MultiDraw |
| 提取网格边 | `MeshEdgeBuilder`（CPU 加载阶段） | 优先使用实体原始拓扑边；只有没有拓扑数据的普通三角面才从三角形推导，避免四边形三角化对角线出现在网格线框中 |
| 空间索引 | `Scene.BuildSpatialIndex` | CPU 侧按 AABB 分块，并按 `LineType` / 图元 / 纹理 / 边种类生成批次和间接命令数据 |
| 上传 | `RendererContext` / `SceneGpuResources` | 为当前 GL 上下文创建 VBO / IBO / 纹理 / 间接命令缓冲 |

加载路径：`LoadDxf` / `LoadDxfAsync` → CPU `Scene` → `RendererContext.UploadScene` → `RenderScene` → 按 AABB 适配正交相机。

### 场景提交（`RenderScene.Draw`）

每个 Pass 将 `RenderScene`、视锥和 `SceneDrawFilter` 交给 `RendererContext`：

1. 空间索引按视锥收集可见 `ChunkDrawBatch`。
2. `SceneDrawFilter` 过滤批次种类：
   - `SolidFacesOnly` / `FacesAndNativeLines` / `NativeLinesOnly` / `MeshEdgesOnly`
3. 由当前 RendererContext 的 Pipeline 缓存按批次选择 `Continuous` 或 `Texture` Pipeline，切换时绑定 VAO/VBO。
4. `MultiDrawArraysIndirect` / `MultiDrawElementsIndirect` 一次提交同 key 的多条间接绘制命令。

### 视觉样式如何映射到 Pass

公开属性 `CADViewerControl.VisualStyle` → `VisualStyleCatalog` → `VisualStyleDescriptor`：

| 样式 | Face | Edge | 备注 |
| --- | --- | --- | --- |
| TwoDWireframe | Solid（无光照，保留实体色；3DFACE 与 Mesh/PolyfaceMesh/PolygonMesh 面不填充） | MeshEdges | 网格面仅显示源边；普通二维填充保留；关闭 UCS/罗盘 |
| Wireframe | None（只画原生线） | MeshEdges | 3D 线框，可显示 UCS/罗盘 |
| Hidden | None + 深度预填 | HiddenLines | 深度测试隐藏背面边 |
| Shaded / Realistic / Conceptual / Grayscale | Solid | Off | 光照模型不同 |
| ShadedWithEdges / Sketchy | Solid | MeshEdges | Sketchy 加大边抖动 |
| ConceptualWithEdges / GrayscaleWithEdges | Solid | MeshEdges | 分别组合概念光照或灰度与网格边 |
| XRay | Solid + 低透明度 | Off | FacePass 关闭 depth write |

Realistic 使用 DXF 实体/图层材质的漫反射颜色、diffuse map、材质透明度与 opacity map；缺少贴图时保留材质颜色并写入加载诊断。非 Realistic 样式继续使用实体/图层颜色，DXF RasterImage 贴图仍按其自身图像通道绘制。

`3DSOLID`、`REGION` 和 `BODY` 的原始 SAT/SAB 数据当前没有 ACIS 求值内核。加载器使用 ACadSharp 解码出的 proxy shell/mesh 与 wire 数据；代理面可参与着色和隐藏线遮挡，只有线代理时保持线框并报告 `StyleDegraded`，没有可用代理时跳过并报告诊断。`IModelerGeometryProvider` 是后续接入 SAT/SAB 内核的内部边界。

### 关键代码入口

| 文件 | 职责 |
| --- | --- |
| `Host/CADViewerControl.cs` | Init、每帧 `Draw`、加载与相机 |
| `Render/FrameRenderer.cs` | 单帧编排 |
| `Render/Passes/*` | Face / Edge / Overlay |
| `Render/Pipeline.cs` | Shader 程序与 Pipeline 选择 |
| `Render/VisualStyles/*` | 样式描述与预设表 |
| `Scene/Scene.cs` | 上传、视锥裁剪、过滤绘制 |
| `Scene/SpatialIndex.cs` | 分块批处理与 MultiDrawIndirect |

## 优化线路

帧率相关的已落地手段（线网合并、空间索引、MultiDraw、有序 2D 预计算与缓存、WideLine LOD 等）见 [render-fps-optimizations.md](render-fps-optimizations.md)。

产品向后续想法（未实现）：

- 坐标轴无限延伸而不是固定长度
- 首次加载完成或更新后触发`CenterAndFitContent`方法
- 切换维度时不要重置视图，或者永远都是三维
