# 渲染帧率优化说明

本文记录 CADViewerControl 为提高交互帧率（FPS）已落地的优化，以及它们与 DXF 绘制顺序正确性之间的边界。加载耗时（`DxfReader` / 实体转换）不在本文范围。

相关规范：

- [DXF 绘制顺序](dxf-draw-order.md)：共面后绘覆盖、WIPEOUT 插位；裁剪与批次合并不得打乱相对顺序
- [CADViewer.md](CADViewer.md)：帧内 Pass、空间索引与 MultiDraw 流程

## 目标与约束

- **目标**：大图 fit-view 与缩放时保持可用帧率；避免每帧对海量实体做 O(n log n) 排序或多余 GPU 上传。
- **约束**：不得为提速跳过平面有序回放语义；不得用颜色、实体类型或几何重叠启发式代替 `DrawOrderKey`。
- **对照**：显示行为以 AutoCAD 为准；未经验证的行为须单独标明。

## 优化分层

```mermaid
flowchart LR
  load[Load DXF]
  coalesce[MeshCoalescer]
  index[BuildSpatialIndex]
  orderedPre[Precompute ordered planar]
  upload[UploadScene]
  frame[FrameRenderer]
  cull[BVH frustum cull]
  mdi[MultiDrawIndirect]
  ordered[WipeoutPass ordered path]
  lod[WideLine LOD]

  load --> coalesce --> index --> orderedPre --> upload
  upload --> frame
  frame --> cull --> mdi
  frame --> ordered
  ordered --> lod
```

### 1. 加载期：少 drawable、好批处理

| 手段 | 位置 | 作用 |
| --- | --- | --- |
| 细碎线网合并 | `Scene/MeshCoalescer.cs` | 按样式把小线段打成更少 mesh（默认约 16k 顶点一包），降低空间索引与 MultiDraw 成本 |
| 空间索引与分块批次 | `Scene/SpatialIndex.cs` | 按 AABB 建 BVH；按线型/图元/纹理等生成间接绘制命令 |
| 网格边预提取 | `MeshEdgeBuilder` | 在加载期生成拓扑边，帧内不再推边 |
| INSERT 实例化 | `Load/DXFLoader.Blocks.Instancing.cs` | 块尽量模板实例化，减少重复几何展开 |
| 平面有序表预计算 | `SceneSpatialIndex.BuildOrderedPlanarEntries` | 索引构建时对 `IsPlanar2D + DrawOrderKey` 的 range **只排序一次**，并生成全图有序 command buffer |

chunk 批处理对**纯平面有序** range 不进入 depth/chunk MultiDraw（由有序 2D 路径提交），避免与 `WipeoutPass` 双重绘制同一批平面几何。

### 2. 每帧：裁剪与少次 GL 提交

| 手段 | 位置 | 作用 |
| --- | --- | --- |
| BVH 视锥裁剪 | `CollectVisibleBatches` | 只收集可见 chunk；放大后可见量明显下降 |
| MultiDrawIndirect | `SceneRenderer.Draw` / `DrawOrdered2D` | 同 key 多条命令一次提交 |
| Pipeline 复用 | `SceneRenderer` | 连续同管线 batch 不重复 Bind |
| Pass 过滤 | `Scene.SceneDrawFilter` | Face / Edge / 注释分流，减少无关提交 |
| 无限线视锥缓存 | `Scene.UpdateInfiniteLineGeometry` | 视锥未变则跳过 RAY/XLINE 重生与上传 |

异步加载（`LoadDxfAsync`）把解析放到后台，主要改善加载体感，不直接提高稳态 FPS。

### 3. 大图有序 2D 热路径（高密度平面图纸）

典型问题：数十万平面有序 range 时，若每帧展开、排序、上传，有序收集可占满帧预算（实测约数百毫秒量级），fit-view FPS 跌至个位数。

| 手段 | 行为 |
| --- | --- |
| 预排序表过滤 | `CollectVisibleOrderedBatches` 对预计算表做稳定过滤，**禁止每帧 Sort** |
| 全图快路径 | 全部 chunk 可见且图层均启用时，直接复用加载期全图 command buffer |
| 视锥 / 图层缓存 | frustum 与图层可见性未变时跳过过滤与 `UploadOrderedDrawCommands` |
| WipeoutPass 提交合并 | 用 `HasOrderedPlanarEntities` 快判；按 wipeout / 边 / 普通几何 run 合并提交，避免每 batch 分配 |
| WideLine LOD | `SceneRenderer.WideLineCommandBudget`（50 000）：可见有序 command 超阈值时本帧改用 `Continuous` 细线，放大后再恢复屏幕空间线宽 |

回归测试：`Tests/OrderedCollectPerformanceTests.cs`（可选大图夹具；缺失则跳过）。门限示例：全图有序收集 ≤ 30 ms，同 frustum 二次接近 no-op。

## 帧内与有序路径的关系

`FrameRenderer.Render` 顺序概要：

1. FacePass / EdgePass：chunk MultiDraw（三维与非平面、以及未进入有序表的几何）
2. WipeoutPass：平面有序实体（含 WIPEOUT 插位）按 `DrawOrderKey` 回放

平面共面覆盖与遮罩顺序由有序路径保证，见 [dxf-draw-order.md](dxf-draw-order.md)。空间索引、合并、LOD **不得改变**可见实体之间的相对顺序；WideLine LOD 只改变线宽光栅化成本，不改 DXF 线宽数据与绘制顺序。

## 关键代码入口

| 文件 | 职责 |
| --- | --- |
| `Scene/MeshCoalescer.cs` | 线网合并 |
| `Scene/SpatialIndex.cs` | BVH、chunk 批次、有序表预计算与收集 |
| `Render/RendererContext.cs` | `RenderScene` 收集/上传、MultiDraw、WideLine LOD |
| `Render/Passes/WipeoutPass.cs` | 有序 2D / WIPEOUT 提交 |
| `Render/Passes/FacePass.cs` / `EdgePass.cs` | chunk 路径面与边 |
| `Render/FrameRenderer.cs` | 单帧编排 |
| `Tests/OrderedCollectPerformanceTests.cs` | 有序收集 CPU 回归 |

## 未覆盖 / 后续

- DXF **加载**阶段（解析、实体转换、属性捕获）的吞吐优化另文跟踪。
- 有序路径 GPU 侧仍可能对海量线段做大量光栅化；LOD 与视锥裁剪减轻全景压力，极密图纸仍可能受 fill-rate 限制。
- Demo 手测 FPS、与 AutoCAD 覆盖关系对照应以具体图纸记录结果；测试通过不能代替对照。
