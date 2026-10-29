# CADViewer

- 版本：1.0
- 日期：2025-11-05

可嵌入的 WPF DXF CAD 浏览控件公开 API 备忘。宿主应用引用 `CADViewerControl` 程序集并嵌入 `CadViewer3D.CADViewerControl`；仓库内 `Demo` 仅为用法示例。

## 命名空间

公开控件与加载结果类型位于根命名空间：

- `CadViewer3D`（`CADViewerControl`、`DxfLoadResult`、`DxfLoadStatus`、`DxfLoadIssue`）

内部模块按职责划分：

| 目录 | 命名空间 |
| --- | --- |
| `Host/` | `CadViewer3D` |
| `Camera/` | `CadViewer3D.Camera` |
| `Scene/` | `CadViewer3D.Scene` |
| `Render/` | `CadViewer3D.Render` |
| `Load/` | `CadViewer3D.Load` |
| `Math/` | `CadViewer3D.Mathematics`（避免与 `System.Math` 冲突） |

WPF 宿主引用示例：`clr-namespace:CadViewer3D;assembly=CADViewerControl`


## 接口方法

| 方法名 | 参数 | 描述 |
| --- | --- | --- |
| ShowAllLayers | `无` | 显示所有图层 |
| HideAllLayers | `无` | 隐藏所有图层 |
| SetLayerVisibility | `string layerName, bool isVisible` | 设置指定图层的可见性状态 |
| ResetView | `无` | 还原视图到 100% 缩放比例并居中（平滑过渡动画） |
| CenterAndFitContent | `无` | 将视图居中并适应内容（平滑过渡动画） |
| CenterAndFitLayer | `string layerName` | 定位并适应指定图层到视图中心（平滑过渡动画） |
| ZoomIn | `无` | 放大视图 |
| ZoomOut | `无` | 缩小视图 |
| GetLayerContent | `string layerName` | 获取指定图层的几何数据内容 |
| SetLayerContent | `string layerName, 类型待定 content` | 设置指定图层的内容 |
| RemoveLayer | `string layerName` | 移除指定图层 |
| MoveToPoint | `Point3D point, Action? onCompleted = null` | 定位到指定坐标位置（平滑过渡动画） |

## 优化线路

- 坐标轴无限延伸而不是固定长度
- 首次加载完成或更新后触发`CenterAndFitContent`方法
- 切换维度时不要重置视图，或者永远都是三维
