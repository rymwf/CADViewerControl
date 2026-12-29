# AutoCAD 实体与视觉样式表现

本文整理 AutoCAD 中常见实体在不同视觉样式下的显示规律，作为 CADViewerControl 的产品行为参考。文中的“视觉样式”指 AutoCAD 的 Visual Style；它与图层颜色、线型、线宽、透明度、材质、显示顺序和实体自身的可见性设置共同决定最终像素。

## 适用范围和依据

- 目标软件：AutoCAD 桌面版。其他 CAD 软件的显示差异不能作为本表的正确性依据。
- 版本范围：AutoCAD 2026 帮助中的通用规则。不同版本、显卡驱动、硬件加速状态和系统变量可能造成局部差异。
- 几何语义：以 Autodesk DXF Reference 对实体的定义为准；实体是线、曲线、面、网格、实体、注释还是外部资源，决定了它能否参与隐藏线、光照和材质计算。
- 本表描述默认显示语义，不替代 AutoCAD 中的 `VISUALSTYLES`、`SHADEMODE`、`VSCURRENT`、图层状态、对象显示特性和实体特有设置。

官方资料入口：

- [AutoCAD 2026 Help](https://help.autodesk.com/view/ACD/2026/ENU/)：搜索 `About Visual Styles`、`About 3D Visual Styles`、`Visual Styles Manager`、`Visual Style Manager`。
- 同一帮助站点中的 [DXF Reference](https://help.autodesk.com/view/OARX/2026/ENU/)：搜索 `$FILLMODE`、`SOLID`、`TRACE`、`3DFACE`、`POLYLINE`、`MESH`、`3DSOLID`、`REGION`、`HATCH`、`WIPEOUT`、`IMAGE`、`INSERT`、`TEXT`、`MTEXT` 和 `DIMENSION`。
- AutoCAD 命令帮助：搜索 `FILLMODE`、`SHADEMODE`、`VSCURRENT`、`VSEDGES`、`VSFACESTYLE`、`VSMATERIALMODE` 和 `VSINTERSECTIONEDGES`。
- [FILLMODE (System Variable)](https://help.autodesk.com/cloudhelp/2026/ENU/AutoCAD-Core/files/GUID-FC385D70-45AA-4B9A-848A-CA3906C36124.htm)：说明该变量控制 Hatch/填充、二维 `SOLID` 和宽多段线；没有单独说明 `WIPEOUT` 遮罩填充。
- [About Using Wipeout Objects to Mask Areas of Your Drawing](https://help.autodesk.com/cloudhelp/2022/ENU/AutoCAD-Core/files/GUID-A0A5D592-B961-4FCC-8237-BACA83E72542.htm)：说明 `WIPEOUT` 是以当前背景色遮住底层对象的多边形区域，边框可为编辑显示或为打印隐藏。
- [Autodesk Support：Objects masked with wipeout do not display in model and paper space but get printed in AutoCAD files](https://www.autodesk.com/fr/support/technical/article/caas/sfdcarticles/sfdcarticles/FRA/Objects-masked-with-wipeout-do-not-display-in-model-and-paper-space-but-get-printed-in-AutoCAD-files.html)：这里的 “masked objects” 指被遮罩的底层图形。案例将 `FILLMODE=0` 列为这些图形屏幕隐藏但打印出现的原因之一，并建议设为 `1`；也列出 WIPEOUT 所在图层不可打印且 `WIPEOUTFRAME=1` 的情况。在 AutoCAD 的 `2D Wireframe` 中，将 `FILLMODE` 设为 `0` 并 `REGEN` 确实会关闭 `WIPEOUT` 遮罩填充（当 `WIPEOUTFRAME != 0` 时仅保留边框）；而在 3D 视觉样式下，`WIPEOUT`（继承自 `AcDbRasterImage`）会进入 3D 图形管线并参与 Z 深度关系，不再是纯二维绘制顺序遮罩。

## 视觉样式的共同规则

AutoCAD 的视觉样式改变的是绘制方式，不会改变 DXF 中的实体类型或实体几何。可以把结果拆成四层：

1. **线和曲线**：实体本身提供的线段、圆弧、圆、样条和多段线。
2. **模型边**：由网格、曲面、Region 或 3D 实体的拓扑边界产生的边。
3. **面**：可被填充、着色、光照、透明度和材质影响的面。
4. **注释和外部资源**：文字、标注、引线、图案填充、遮罩、图像、底图和点标记。

2D Wireframe 和 Wireframe 都以线为主；Hidden 仍以线框为基础，但会用深度关系删除被遮挡的线；Shaded、Realistic、Conceptual 和 Grayscale 以面为主；带 `Edges` 的样式是在面上叠加模型边；注释通常保持注释语义，不会被当成 3D 面去光照。

### 二维填充与 3D 面填充是两件事

`FILLMODE` 是图形级系统变量，不是 `SOLID` 实体上的单独开关。DXF 将它保存在 `HEADER` 的 `$FILLMODE` 变量中（值组码为 `70`）；ACadSharp 对应 `CadHeader.FillMode`。它控制 Hatch/填充、二维 `SOLID`（包括兼容读取的 `TRACE`）和宽多段线是否显示填充：值为 `1` 时显示二维填充，值为 `0` 时只显示边界。它与视觉样式的 3D 面显示设置分开工作。

因此，2D Wireframe 的“不对 3D 面做着色”不能解释成“所有闭合面都不填充”。`3DFACE` 的面显示由视觉样式决定；二维 `SOLID` 的平面填充则服从 `FILLMODE`。当 `FILLMODE=1` 时，二维填充仍可显示为实体/对象颜色的平面区域，但不会因此成为使用 3D 光照或材质的面。填充关闭时，实体边界仍可见。

| `$FILLMODE` | 二维 `SOLID` / `TRACE` 在 2D Wireframe 下 | `3DFACE` 在 2D Wireframe 下 |
| --- | --- | --- |
| `0` | 显示边界，不显示二维填充 | 显示边界，不显示 3D 面填充 |
| `1` | 显示边界和二维填充 | 显示边界；默认仍不显示 3D 面填充 |

对任意二维 `SOLID`/`TRACE`，应先读取所在图形的 `$FILLMODE` 决定是否绘制平面填充，再按实体边界绘制轮廓。四边形为填充而拆成三角形只是渲染实现细节，共享对角线不是 DXF 实体边界，不应显示。

### 宽多段线的填充与轮廓分开控制

带宽度的 `LWPOLYLINE` / 2D `POLYLINE` 在几何上是“中心路径 + 宽度”的带状面：填充是带状面本身，轮廓是带状面的边界线。两者不是同一个显示开关，不能把“显示填充”理解成“轮廓也随填充一起隐藏”，也不能把“隐藏填充”理解成“整条多段线消失”。

AutoCAD 2026 打开仓库样例 `Tests/Fixtures/sample.dxf`（`$FILLMODE=1`，句柄 `23C` 为 `Layer2` 上的绿色闭合四顶点宽多段线，四段起止宽度交替 `0/5`）逐样式截图核对结果：

| 视觉样式 | 宽多段线填充 | 宽多段线轮廓 | 说明 |
| --- | --- | --- | --- |
| 2D Wireframe | 显示 | 显示（与同色填充边界重合） | 绿色填充覆盖带状区域与边界，像素上无法单独分离同色轮廓。 |
| Wireframe | 隐藏 | 显示 | 只保留绿色轮廓，轮廓比着色样式的边更细。 |
| Hidden | 隐藏 | 显示 | 绿色轮廓；遮挡边按深度关系处理。 |
| Shaded | 显示 | 隐藏 | 只有带状面填充。 |
| Shaded with Edges | 显示 | 显示 | 带状面填充 + 绿色轮廓。 |
| Realistic | 显示 | 隐藏 | 只有带状面填充。 |
| Conceptual | 显示 | 显示 | 带状面填充 + 绿色轮廓；轮廓掩码与 Shaded with Edges 一致。 |
| Shades of Gray | 显示 | 显示 | 灰度填充 + 白色轮廓。 |
| X-Ray | 显示 | 显示 | 半透明暗绿色填充 + 白色轮廓。 |
| Sketchy | 隐藏 | 显示 | 无填充，白色草图化轮廓。 |

轮廓可见性与 `VISUALSTYLE` 的 `EdgeStyleModel`（`0=No edges`、`1=Isolines`、`2=Facet edges`；旧版 DXF v2/2007–2009 使用组码 `74`，AutoCAD 2010+ 的 v3 格式 `177=3`——含 `sample.dxf`——改为在 58 项定序属性流 `90`/`40`/`62`/`290` + `176` 中存储）一致：样例中 `2dWireframe`、`Wireframe`、`Shaded with edges`、`X-Ray` 为 `1`，`Hidden`、`Conceptual`、`Shades of Gray`、`Sketchy` 为 `2`，`Shaded`、`Realistic` 为 `0`。因此宽多段线轮廓应跟随视觉样式的边显示开关，而填充要同时满足二维填充显示和面显示；使用 `DrawModelEdges` 或简单全开/全关都会在 Conceptual、Shades of Gray、X-Ray 或 Shaded/Realistic 上得到错误结果。

`EdgeStyleModel` 同时决定曲面/网格实体的网格边显示方式：`Isolines` 显示网格线（`2dWireframe`、`Wireframe`、`Shaded with edges`、`X-Ray`）；`Facet edges` 只显示超过样式 crease angle 的折边，并叠加轮廓边（`Hidden`、`Conceptual`、`Shades of Gray`、`Sketchy`）；`None` 不显示模型边（`Shaded`、`Realistic`）。样例 `VISUALSTYLE` 记录中 `Facet edges` 样式的 crease angle 为 `40` 度。AutoCAD 2026 截图核对结果：`PolygonMesh 1A66` 的平滑拟合网格内部二面角最大约 `33.3°`，`MESH 504` 的控制网格内部二面角最大约 `30.5°`，均小于 `40°`，所以两者在 `Hidden`、`Conceptual`、`Shades of Gray`、`Sketchy` 下只显示轮廓（`1A66` 为矩形外边界，`504` 为赤道轮廓环）；在 `Isolines` 样式下则显示网格线。

`MESH` 实体的 DXF 组码 `91` 是细分级别（样例 `504` 为 `2`；组码 `71` 是 version，样例同样为 `2`）。AutoCAD 2026 截图核对：`504` 在 `Isolines` 样式下显示按细分级别平滑后的 level-0 拓扑边（12 条经线 × 5 圈纬线，均为曲线），在 `Facet edges`/`None` 样式下轮廓为平滑圆而非 12 边形折线。当前实现在加载时对 `SubdivisionLevel > 0` 的 `MESH` 执行 Catmull-Clark 细分（`MeshSubdivision`）：显示面使用细分后的四边形（三角化后写入顶点与平均法线，同时保留细分前多边形面边界 `SurfaceFaces`）；等参线取 level-0 拓扑边在细分面上的极限曲线链；折边/轮廓分类基于 `SurfaceFaces` 中的显示面边，不含三角化对角线，因此轮廓可在任意视点沿细分曲面连续采样。上限与降级：下一级顶点数超过 16 位索引上限（`65536`）或显示三角形超过 `250000` 时停止继续细分并记录 `StyleDegraded` 诊断；存在非零 crease（组码 `140`，含正值有限折痕与 `-1` “Always” 永久折痕）、逐顶点纹理坐标、非面源边或非法控制笼时保留 level-0 控制网格并记录 `StyleDegraded` 诊断（样例 `504` 的 crease 全为 `0.0`，无纹理坐标）。开放边界角点采用 `(v_prev + 6P + v_next) / 8` 平滑规则，该行为尚未与 AutoCAD 对照证实。

样例 `VISUALSTYLE` 记录中，`FaceLightingModel`（`0=Invisible`、`1=Visible`、`2=Phong`、`3=Gooch`）与着色精度属性 `FaceLightingQuality`（`0=No lighting`、`1=Per face`、`2=Per vertex`、`3=Per pixel`）是分开的：`Shaded`、`Shaded with edges`、`Shades of Gray`、`X-Ray` 为 `FaceLightingModel=2`（Phong）+ `FaceLightingQuality=2`（逐顶点）；`Conceptual` 为 `FaceLightingModel=3`（Gooch）+ `FaceLightingQuality=2`；`Realistic` 同样使用 `FaceLightingModel=2`（Phong），但精度为 `FaceLightingQuality=3`（逐像素）并启用材质。因此这些样式不应按无光照平面色绘制。

宽多段线填充和轮廓的可见性覆盖矩阵（以样例截图为准）：

| 样式 | 填充 | 轮廓 |
| --- | --- | --- |
| 2D Wireframe | 是 | 是 |
| Wireframe | 否 | 是 |
| Hidden | 否 | 是 |
| Shaded | 是 | 否 |
| Shaded with Edges | 是 | 是 |
| Realistic | 是 | 否 |
| Conceptual | 是 | 是 |
| Shades of Gray | 是 | 是 |
| X-Ray | 是 | 是 |
| Sketchy | 否 | 是 |

样例截图还显示：Conceptual/Hidden/Shaded with Edges 的轮廓使用对象绿色（约 `(111,127,63)`），Grayscale/X-Ray/Sketchy 的轮廓为白色（约 `(255,255,255)`），Sketchy 轮廓线宽明显大于其他样式；X-Ray 的填充带透明度混合。在 `sample.dxf` 的 `AcDbVisualStyle` v3 属性流中，`Shades of Gray`（`70=23`）和 `Sketchy`（`70=24`）存储 `EdgeColor=7`（白色），`Conceptual`（`70=9`）和 `X-Ray`（`70=25`）存储的则是 `EdgeColor=257`（`BYENTITY`）：Conceptual 截图呈现绿色正是遵循了 `BYENTITY`，而 `X-Ray` 在 AutoCAD 2026 截图中实际显示白色轮廓，因此当前实现按截图保留 `X-Ray` 白色轮廓。以上边颜色、crease angle 与光照参数均属视觉样式预设/图纸可配置项，并非所有图纸固定不变。X-Ray 的 `VSFACEOPACITY` 为 `50`（样例 `FaceOpacity=0.5`），且面填充还叠加默认光照，因此需同时校准透明度与光照才能复现 `1A66` 与 `504` 的暗棕色像素。

当前实现通过语义角色处理这些差异：模型边和宽多段线轮廓角色在 Grayscale/X-Ray/Sketchy 使用白色 `EdgeColorOverride`，在 Conceptual/Hidden/Shaded with Edges/Wireframe/2D Wireframe 保持实体色，并绕过面光照（边颜色不随概念光照变亮）；X-Ray 宽多段线填充使用当前样式的 `FaceOpacity`（样例 `FaceOpacityLevel=0.5`）与背景混合，而不是注释填充的不透明绘制。

### Sketchy 草图描边（AutoCAD 2026 对照）

AutoCAD 2026 打开 `sample.dxf` 的 Sketchy 截图与 2D Wireframe 同区域对照后，几何按以下语义划分：

| 几何类别 | Sketchy 表现 | 依据与实现 |
| --- | --- | --- |
| 直线与直线段（`LINE`、多段线直线段、`HATCH` 图案线、`LINETYPE` 生成的虚线段/线圈、标注直线/箭头、模型面边、宽多段线轮廓） | 手绘描边：普通直线为单条细笔迹，带屏幕空间低频抖动与端点外伸；模型边与宽多段线轮廓为 3 条相互偏移的笔迹并带更明显外伸 | 截图逐段核对；`GraphicsPipelineSketchyLine` 在屏幕空间把每个线段扩展为带抖动的条带三角形 |
| 二维解析曲线（`sample.dxf` 中的平面 `CIRCLE`、`ARC`、`ELLIPSE`、`SPLINE`） | 在 `sample.dxf` 实测中保持平滑单线，无抖动/外伸 | 截图对照二维平面圆、椭圆、弧、样条与线框一致；加载时标记 `GeometryRenderRole.CurveStroke`，不进入 Sketchy 管线（注：AutoCAD 中 `VSEDGEJITTER`/`VSEDGEOVERHANG` 仍可能作用于 3D 实体/拉伸体的曲面圆弧边） |
| 文字、`MTEXT`、`ACAD_TABLE`、标注文字 | 稳定，不抖动 | 截图对照；注释与表格线使用 `AnnotationLine` 等角色排除在 Sketchy 之外 |
| 填充、遮罩、PDF underlay、栅格图像 | 不参与草图描边 | 沿用各自语义角色（`Fill2D`、`Wipeout`、`PdfUnderlay*`、`RasterImage` 等） |

实现要点：

- 旧实现的顶点着色器逐顶点世界空间随机抖动会影响所有图元（曲线、表格等都会波动），已移除；Continuous/Texture/WideLine 顶点着色器不再读取 `uSketchyAmount`。
- `GraphicsPipelineSketchyLine`（vertex + geometry + fragment）只对 `Lines` 批次生效：在屏幕空间按 `uSketchyAmount` 生成笔迹宽度、垂直偏移、低频正弦抖动场与端点外伸；抖动相位是屏幕位置的连续函数，因此细分圆弧/多段线的相邻短段能连贯成一条手绘线。
- 普通直线（主样式 `SketchyAmount=1.25`）生成 1 条笔迹；边角色（模型边、宽多段线轮廓、轮廓边）在 `StyleRenderPlan.CreateSketchyEdgeDescriptor()` 下使用 `2.2×` 强度（`2.75`）生成 3 条笔迹；silhouette 轮廓边保持单条干净细线。
- 只有长度大于 8px 的线段才有端点外伸，避免细分短段与虚线在每段末尾产生毛刺。
- 所有样式下 `LineRasterState` 硬件线宽保持 1px（旧 Sketchy 的 2px 硬件线宽分支已移除），笔迹宽度与多笔由几何着色器以条带三角形实现。

限制：当前手绘抖动是确定性的屏幕空间正弦场，不是 AutoCAD Sketchy 边缘修饰器的逐笔复现，因此笔迹波形与端点外伸长度与 AutoCAD 不会逐像素相同；样式语义（哪些几何受草图化、单笔/多笔、边颜色与曲线稳定性）已与截图核对。

曲面网格边在加载时由 `MeshEdgeBuilder` 按源拓扑分类（不使用三角化对角线）：`SurfaceMeshIsoline` 为全部源拓扑边，`SurfaceMeshFacetEdge` 为相邻面片二面角达到 `40°` crease angle 的折边，`SurfaceMeshSilhouetteEdge` 保存轮廓候选拓扑的固定容量索引范围。`SurfaceMeshFacetEdge` 在加载时按示例样式 `40°` 阈值计算；`Scene.UpdateSurfaceSilhouetteGeometry` 在相机方向或透视视点变化时刷新轮廓边索引范围：开放边界边始终保留，内部边按相邻两面法线相对视线的正负翻转判定；视口不变时缓存命中，不重复执行 CPU 轮廓遍历或上传索引缓冲。`StyleRenderPlan` 根据样式的 `EdgeStyleModel` 过滤三类边角色；`FacePass` 对写入深度的面应用 polygon offset，使贴面模型边在 `Hidden` 深度预填和带边着色样式下不因深度精度丢失。

### 模型面颜色与默认光照（AutoCAD 2026 对照）

`sample.dxf` 的 `VPORT` 启用 `TwoDistantLights`。`Shaded`、`ShadedWithEdges`、`X-Ray` 和 `Realistic` 使用经斜率阵列校准的相机空间双灯方向 `normalize(-7,6,8)=(-0.573462, 0.491539, 0.655386)`、`normalize(5,-2,2)=(0.870388, -0.348155, 0.348155)`；灯强度对 Realistic 默认材质为 `0.58`、`0.35`。`Shaded` 的漫反射和高光权重分别为 `(200,200,200)/255`、`(112.2,112.2,112.2)/255`，Blinn 高光指数为 `25.05`。`Realistic` 保留显式材质的漫反射、贴图、高光和透明度；默认材质高光颜色为白色，光泽映射得到指数 `20.5`。`X-Ray` 面无高光，环境系数为 `0.2`、双灯 RGB 漫反射权重为 `(147,149,147)/255`、`(89,90,89)/255`，并按 0.5 透明度混合。默认照明下省略视口环境色与 RGB (51,51,51) 等效，显式黑色的环境光贡献为零。

高光阵列在每个灯的半程向量周围，以 `N0=normalize(L+V)` 和 `Nθ=N0·cos(θ)+normalize(cross(N0,+Z))·sin(θ)`（`θ=0°,3°,7°,12°,17°,23°,30°`）构造黑面法向，再重复彩色面和反向绕序；另对 `VIEWDIR=(0,-3,4)` 旋转几何并用 AutoCAD 2026（25.1）截图。控件相对截图的 MAE/P95/最大通道差为：俯视 Shaded `0.209/1/2`、Realistic `0.559/1/2`；斜视 Shaded `0.199/1/1`、Realistic `0.559/1/2`。两个灯各自在峰值、12° 肩部均有独立像素回归；Realistic 显式材质颜色、光泽、纹理和用户灯光也有离屏回归。

灰度与概念样式使用独立生成的 AC1032 `3DFACE` 阵列校准。每图 24 列、14 行，面中心为 `(-5.2+4.8i, 62.5-5j, 0)`，四角局部 `dx,dy=±1.8`，`z=sx·dx+sy·dy`。俯视时向观察者的单位法向为 `N=normalize(-sx,-sy,1)`，反向绕序时按观察侧翻转。正交视图中心 `(50,30)`、视高 78，AutoCAD 2026（25.1）视口 1864×883，控件 1200×780；分别取面中心 7×7 像素的通道中位数，避开边界。下式为默认照明下的经验拟合，使用显示空间 RGB：

- **Grayscale**：同方向红、白面在 168 个法向上逐点相同。以相机空间 `+X` 向右、`+Y` 向上、`+Z` 朝观察者，取 `L1=normalize(-7,6,8)`、`L2=normalize(5,-2,2)`。8 位输出为 `max(N·L1,0)·(147,149,147) + max(N·L2,0)·(89,90,89)`。正面实测 `(127,129,127)`，保留轻微的绿色偏移。
- **Conceptual**：以 24 个 TrueColor 和 14 个方向估计冷暖端点。令 `r,g,b` 为归一化源色，按 `[1,r,g,b,rg,rb,gb,rgb]` 分别拟合两个 RGB 端点，系数见 `Pipeline.cs` 的 `conceptualColor`。分别截断到 `[0,1]` 后按 `t=(1+N·L1)/2` 从冷到暖插值。正面红、绿、蓝实测为 `(215,95,83)`、`(99,220,73)`、`(78,106,169)`。

下表是控件实际 OpenGL 输出相对 AutoCAD 截图的通道平均绝对误差（MAE），括号内为修改后的最大通道误差。两组独立样本各 336 面，使用随机 TrueColor、斜率和绕序；第一组斜率范围 ±3.5，第二组 ±5，第二组首行固定为正面。仰视组复用拟合阵列，改用 `VIEWDIR=(0,0,-1)`。

| 样本 | Grayscale 修改前 → 后 | Conceptual 修改前 → 后 |
| --- | --- | --- |
| 独立验证一 | 29.418 → 0.116（1） | 29.183 → 0.028（1） |
| 独立验证二 | 29.434 → 0.099（1） | 28.726 → 0.036（1） |
| 仰视 | 39.227 → 0.024（1） | 34.532 → 0.016（1） |

同一批 336 面样本中，原默认灯方向下高光模型在独立验证一的 Shaded 最大通道差为 `51`、Realistic 为 `15`。更新方向和参数后，五组样本 Shaded/Realistic/X-Ray 的 MAE/P95/最大通道差分别为：

| 样本 | Shaded | Realistic | X-Ray |
| --- | --- | --- | --- |
| 拟合样本 | `0.291/1/1` | `0.358/1/2` | `0.139/1/1` |
| 方向阵列 | `0.313/1/1` | `0.533/1/2` | `0.158/1/1` |
| 独立验证一 | `0.293/1/1` | `0.308/1/2` | `0.116/1/1` |
| 独立验证二 | `0.284/1/1` | `0.303/1/2` | `0.105/1/1` |
| 仰视 | `0.284/1/1` | `0.340/1/2` | `0.128/1/1` |

`Standard` 三角面、`Face3DFill` 和 `SurfaceMeshFill` 在连续与纹理管线共用上述面着色。原生线和曲线保留源色与源透明度；模型边和宽多段线轮廓沿用边色覆盖。注释、宽多段线填充、二维填充、图像和 PDF 占位沿用各自样式。`Ordered2DRenderingTests` 覆盖 ByLayer、嵌套 ByBlock、反向绕序、纹理网格、宽线和同一程序中交替回放面与线。

误差上限仅适用于表中的面中心样本。新增的高光阵列包含默认灯光半程向量峰值和肩部，并在俯视与 `VIEWDIR=(0,-3,4)` 斜视下核对。透视、纹理网格、非默认灯光、太阳、其他硬件及曲面明暗分带尚未与 AutoCAD 逐像素验证。控件仍按细分曲面平滑着色 `MESH 504`。

## 视觉样式定义

| 视觉样式 | 面 | 模型边 | 遮挡关系 | 光照、材质和纹理 | 典型用途 |
| --- | --- | --- | --- | --- | --- |
| 2D Wireframe | 不对 3D 面做着色；二维图案和填充按其自身规则显示 | 显示线和曲线；网格通常表现为网格线 | 不做完整 3D 隐线消除 | 不以 3D 光照为主 | 平面图、施工图、二维 DXF |
| Wireframe | 不填充 3D 面 | 显示可见的线和模型边；前后线都可能出现 | 不隐藏后方线 | 不使用面光照 | 检查模型拓扑和线框 |
| Hidden | 不显示面颜色 | 显示未被遮挡的线和模型边 | 按深度隐藏被遮挡线 | 不以材质渲染为主 | 检查空间关系和轮廓 |
| Shaded | 平滑着色 | 默认不叠加全部模型边 | 面参与深度测试 | 使用基础光照；材质/纹理效果有限 | 快速查看体量和曲面 |
| Shaded with Edges | 平滑着色 | 在着色面上叠加模型边 | 被遮挡边仍受深度测试 | 使用基础光照 | 检查形体同时保留轮廓 |
| Realistic | 按面着色 | 默认不叠加全部模型边 | 按深度处理 | 使用材质、贴图、透明度和更完整的光照设置 | 接近材质效果的预览 |
| Conceptual | 使用概念着色 | 预设显示面/模型边（样例 `EdgeStyleModel=2` Facet edges） | 按深度处理 | 使用概念光照和颜色过渡，强调形体 | 方案展示和体块判断 |
| Shades of Gray | 灰度着色 | 预设显示面/模型边（样例 `EdgeStyleModel=2` Facet edges） | 按深度处理 | 以灰度表现面 | 弱化颜色、突出明暗 |
| X-Ray | 半透明面 | 预设显示边（样例 `EdgeStyleModel=1` Isolines） | 透明面仍参与特定深度关系，具体效果受透明度设置影响 | 使用简化着色 | 从外部观察内部结构 |
| Sketchy | 内置预设与 `Hidden` 相同：使用背景色面（`FaceLightingModel=1 Visible`、`FaceColorMode=2 Background`）做隐藏遮挡，不做面着色 | 预设显示边（样例 `EdgeStyleModel=2` Facet edges），叠加抖动与外伸边修饰器（`strokes_ogs.tif`） | 仍受基础深度规则影响 | 无面光照（自定义样式可另行在着色面上叠加抖动/外伸） | 概念草图表达 |

“默认”表示视觉样式的常规预设。用户可以在 Visual Style Manager 中调整面、边、遮挡边、交叉边、材质模式、透明度和线宽，因此同名样式的像素结果不一定完全相同。

## 实体分类与显示矩阵

表中符号：

- **L**：显示实体原生线或曲线。
- **E**：显示模型边或网格边。
- **F**：显示面、填充或着色结果。
- **H**：显示经过深度隐藏后的可见边。
- **A**：按注释、遮罩或外部资源规则显示。
- **—**：该视觉样式通常不增加此类显示结果。

| 实体类别和常见 DXF 类型 | 2D Wireframe | Wireframe | Hidden | Shaded / Conceptual / Realistic / Grayscale | 带 Edges 的样式 | 说明 |
| --- | --- | --- | --- | --- | --- | --- |
| 直线和曲线：`LINE`、`RAY`、`XLINE`、`ARC`、`CIRCLE`、`ELLIPSE`、`SPLINE` | L | L | H（若与 3D 面有遮挡） | L | L | 它们本身是线或曲线，不会因视觉样式变成着色面。`RAY` 和 `XLINE` 的无限方向仍由其几何语义决定。 |
| 2D/3D 多段线：`LWPOLYLINE`、`POLYLINE`、`3DPOLYLINE` | L；闭合宽度或填充按实体设置 | L | H | L；宽度可能表现为平面图形 | L | 是否为面取决于闭合、宽度、厚度和实体数据，不能只按名称判断。 |
| 点：`POINT`、点云点 | A | A | A（受深度影响） | A | A | 使用 PDMODE、PDSIZE 或点云显示设置；点不是可光照的三角面。 |
| 二维文字：`TEXT`、`MTEXT`、属性、字段 | A | A | A | A | A | 文字保持注释语义和朝向；视觉样式通常不把字形当作模型面进行材质着色。 |
| 标注和引线：`DIMENSION`、`LEADER`、`MLEADER`、公差 | A | A | A | A | A | 尺寸线、箭头、文字和引线按注释规则绘制；关联的几何对象仍按其自身类别绘制。 |
| 图案填充：`HATCH`、渐变填充 | A | A | A | A/F（取决于平面、材质和显示设置） | A/F | Hatch 是二维填充对象，不等同于 3D 实体表面；边界与填充可能分别受显示设置影响。 |
| 遮罩：`WIPEOUT` | A（遮盖其后的二维内容） | A（3D 样式中参与 Z 深度） | A（3D 样式中参与 Z 深度） | A（3D 样式中参与 Z 深度） | A（3D 样式中参与 Z 深度） | Wipeout 遮挡后方二维内容，不是可光照实体面。在 AutoCAD `2D Wireframe` 下，`FILLMODE=0`（`REGEN` 后）会关闭遮罩填充（仅在 `WIPEOUTFRAME != 0` 时留边框）；在 3D 视觉样式中，`WIPEOUT`（源自 `AcDbRasterImage`）会进入 3D 图形管线并参与 Z 深度而非纯二维绘制顺序遮罩。边框显隐读图纸 `ACAD_WIPEOUT_VARS`（`WIPEOUTVARIABLES` 组码 70 / AutoCAD `WIPEOUTFRAME`）；缺省按 `WIPEOUTFRAME=1` 显示边框。本 viewer 无打印路径，故不区分 `WIPEOUTFRAME` 1 与 2。尚未实现：`FRAME` 总开关覆盖；`WIPEOUTFRAME=0` 时选中临时闪框（现用选中 AABB 代替）。边框及当前填充实现有单元与语料覆盖；`FILLMODE=0` 与 3D 样式下的 AutoCAD 2026 屏幕对照截图尚未补充，不得仅凭测试通过宣称像素级一致。 |
| 平面面实体：`3DFACE` | L/E；默认不显示 3D 面填充 | E | H | F | F + E | `3DFACE` 是有序顶点定义的平面面；在纯线框样式中应保留边界语义，在着色样式中可作为面参与深度和光照。 |
| 二维填充实体：`SOLID`、`TRACE` | L/E；`FILLMODE=1` 时显示二维填充 | E（无面样式下退化为外框线） | H（无面样式下退化为外框线并参与遮挡） | F（俯视且 `FILLMODE=1`）；非平面 3D 旋转视图可能退化为轮廓 | F + E；非平面 3D 旋转视图可能退化为轮廓 | 这里的 `SOLID` 是由角点定义的二维填充实体，不等于 `3DSOLID`。`FILLMODE=0` 时不显示二维填充，但保留边界语义；在 `Wireframe`、`Hidden`、`Sketchy` 等无面着色 3D 样式以及非垂直于实体平面的 3D 旋转视图中，AutoCAD 即使在 `FILLMODE=1` 下也会去掉实心二维填充并显示轮廓（与宽多段线规律一致）。 |
| 网格：`MESH`、Polyface Mesh、Polygon Mesh | E | E | H | F | F + E | 网格的拓扑边和面分别存在；Wireframe/2D Wireframe 显示网格线，着色样式显示面。三角化产生的内部对角线不应被臆造为原始拓扑边。 |
| 曲面和 Region：`SURFACE`、`REGION` | E 或边界 L | E | H | F | F + E | 曲面和 Region 能参与面显示；Region 的内部边界、洞和布尔结果依其拓扑保留。 |
| 3D 实体：`3DSOLID`、`BODY` | E 或代理线框 | E | H | F | F + E | 需要 ACIS/对象启用器提供可评估的面、边和材质数据；不可评估的代理对象可能只显示代理图形或边界。 |
| 块和块参照：`INSERT`、动态块、带属性块 | 递归显示块内容 | 递归显示块内容 | 递归执行深度隐藏 | 递归执行面和材质 | 递归叠加边 | INSERT 本身主要提供变换和实例化；最终表现由块定义中的实体决定。 |
| 图像和底图：`IMAGE`、PDF/DGN/DWF 等 underlay | A | A | A（通常不作为 3D 实体隐藏） | A；可能显示纹理 | A | 它们是外部资源，不应自动当作模型面参与实体光照；路径、裁剪、淡化和显示开关会改变结果。 |
| 代理和自定义对象 | 取决于代理图形 | 取决于代理图形 | 取决于代理图形 | 取决于对象启用器 | 取决于代理图形 | 没有对象启用器时，AutoCAD 可能只显示代理图形、边界框或简化表示。 |

## 容易混淆的规则

### 2D Wireframe 与 Wireframe

两者都以线为主，因此 `MESH`、Polyface Mesh 和 Polygon Mesh 在这两种样式下都应能看到线框。名称相似不代表它们的实现路径相同：AutoCAD 的 `2D Wireframe` 走独立的二维图形管线，其余 9 种视觉样式（包括 `Wireframe`）走三维图形管线。这解释了为何二维填充（宽多段线、`SOLID`/`TRACE`）、PDF underlay 和 `WIPEOUT` 在 `2D Wireframe` 与 `Wireframe` 之间存在显著差异。

### 线框不等于“把所有三角形都画出来”

网格的线框应来自实体拓扑边。若一个四边形仅因 GPU 三角化被拆成两个三角形，拆分产生的对角线不应自动作为用户可见的网格边。对于 Polyface Mesh，还要遵守面顶点索引和可见性标记；不能用顶点出现顺序替代原始面拓扑。

同一原则也适用于 `SOLID`、`3DFACE` 等有序角点定义的面实体：绘制用的三角形拆分不改变 DXF 边界。线框通道应使用实体边界；内部三角化对角线只供填充和光栅化使用。

### 3DFACE：隐藏边、退化面与双面光照

AutoCAD 2026（25.1）对照：独立生成 AC1009 样图，在 WCS 俯视、正交投影下逐一切换十种预设。依据 Autodesk DXF Reference 的 `3DFACE` 定义，组码 10–13 给出四个 WCS 角点 A、B、C、D；组码 70 的 1、2、4、8 位分别隐藏 AB、BC、CD、DA。三角形 C=D 时，闭合边仍是 DA。对角线 AC 仅在它本身是另一张面的源边时才参与绘制。

| 预设 | 孤立面被标记隐藏的外边 | 两个不同角点、非零边全隐藏 | 四点重合，至少一条边可见 / 全隐藏 |
| --- | --- | --- | --- |
| TwoDWireframe | 隐藏 | 只显示未被屏蔽的零长度边对应的端点 | 显示 / 隐藏 |
| Wireframe、XRay | 隐藏 | 隐藏 | 隐藏 / 隐藏 |
| Hidden、ShadedWithEdges、Conceptual | 补画轮廓 | 连接两点 | 显示 / 显示 |
| Grayscale | 补画轮廓 | 连接两点 | 隐藏 / 隐藏 |
| Sketchy | 补画轮廓 | 连接两点 | 显示 / 隐藏 |
| Shaded、Realistic | 不画模型边 | 隐藏 | 隐藏 / 隐藏 |

对照包括：单面掩码 0、1、2、4、8、15；C=D 的三角形；相邻面共面或折起且共享边分别由一侧、两侧隐藏；ABBA、AABB、ABBB、AAAA 重复角点；Z=3 的面与 Z=0、5 的横线。两侧都隐藏的内部公共边在上述俯视图中未显示。仓库 `3dface.dxf` 的 361、3E7、3FD、41F 另以视图中心 (2800,2200)、视高 5120 核对端点与中点，Hidden 下中点有线，二维线框下只有端点。测试见 `Face3DRenderingTests` 和 `Ordered2DRenderingTests`。

Realistic 的红色同平面正反绕序对照：AutoCAD 俯视两面中心均为 RGB (201,23,23)，控件原为 (198,20,20) 与 (51,0,0)，修正后均为 (198,20,20)。反向绕序使叉积法向取反，着色时根据 `gl_FrontFacing` 将背面法向翻向观察侧；源顶点、原法向和材质数据保持不变。仰视及斜视也在 AutoCAD 中核对了相对明暗。带纹理路径有离屏测试，未单独做 AutoCAD 纹理对照。

实现范围：补画轮廓只按同一图层内变换后端点完全相同的隐藏边配对，在加载时建立索引，切换样式时筛选批次。跨图层邻接、裁剪后丢失源边对应关系的块、动态隐藏邻面后的新轮廓及旋转经过折边时的视角相关轮廓尚未覆盖。上述核验只针对指定的可见性、遮挡与绕序关系；面中心颜色另见“模型面颜色与默认光照”，抗锯齿及笔触仍有差异。

### Hidden 不等于删除几何

Hidden 只改变当前视图中被遮挡边的可见性。实体、面和边仍存在于模型中；旋转、缩放或改变视觉样式后，同一条边可能重新可见。隐藏线判断需要深度缓冲、面方向、相交关系和视觉样式的边设置共同参与。

### 注释不应当按模型面处理

文字、标注、引线和属性通常需要保持可读性。它们可以被三维对象遮挡，也可能受到注释可见性、朝向和布局设置影响，但不能因为进入 Shaded 或 Realistic 就被当成普通三角网格材质化。

### 颜色、材质和视觉样式是不同层次

实体颜色可能来自实体、块、图层或 ByBlock/ByLayer 解析；Realistic 还可能使用材质、贴图、透明度和法线。切换视觉样式通常不应抹掉来源颜色语义，除非该样式明确采用灰度、材质或透明度覆盖。

## 对 CADViewerControl 的实现边界

本节只记录如何将上述规则用于本程序的验收，不把程序现状宣称为 AutoCAD 规范：

- `TwoDWireframe` 和 `Wireframe`：线实体走原生线通道；`MESH`、Polyface Mesh、Polygon Mesh 等网格走拓扑边通道，不用渲染三角化对角线代替源边。
- `SOLID`、`TRACE`：二维填充可见性应读取图形头部 `$FILLMODE`；`FILLMODE=1` 显示平面填充，`FILLMODE=0` 保留边界而隐藏填充。`SOLID` 的角点三角化不得把内部共享边作为实体边绘制。
- `Hidden`：先写入面深度，再绘制受深度测试约束的模型边；这对应“隐藏被面遮挡的边”的原则，但不等于完整复刻 AutoCAD 的所有交叉边和轮廓边设置。
- `Shaded`、`Conceptual`、`Realistic` 和 `Grayscale`：面通道负责填充和着色；带 `Edges` 的样式再叠加模型边。
- `TEXT`、`MTEXT`、Dimension、Hatch 和 Wipeout：保持二维/注释语义；是否可见还受其自身几何、图层、透明度和绘制顺序影响。
- `3DSOLID`、`REGION` 和 `BODY`：如果没有 ACIS 求值能力，只能使用 ACadSharp 提供的代理 shell、mesh 或 wire 数据；这种情况下应记录降级，而不能把代理结果当作完整实体求值结果。

当前实现状态：加载时读取 `CadHeader.FillMode` 并应用于 HATCH/填充、二维 `SOLID`/`TRACE`、宽多段线和 `WIPEOUT` 遮罩填充；块模板沿用同一图形级设置。`WIPEOUT` 边框独立读取 `ACAD_WIPEOUT_VARS` 中 `WIPEOUTVARIABLES` 组码 `70`（缺失时默认显示）。本 viewer 没有打印路径，因此不能覆盖 `WIPEOUTFRAME=1` 与 `2` 的打印差异。在 AutoCAD 的 `2D Wireframe` 下，`FILLMODE=0`（`REGEN` 后）确实关闭 `WIPEOUT` 遮罩填充，与当前加载期行为方向一致；但 `FILLMODE=0` 与 3D 视觉样式（Z 深度）下的 AutoCAD 2026 屏幕对照截图尚未补充。二维 `SOLID`/`TRACE` 的填充三角形与轮廓线分开生成，轮廓按源角点拓扑绘制，不把内部三角化对角线当作实体边。`3DFACE` 的面填充仍由视觉样式控制；本程序未提供加载后的运行时 `FILLMODE` 开关。

宽多段线使用语义角色 `WidePolylineFill`（带状面填充）和 `WidePolylineOutline`（带状面边界）分别参与样式与绘制过滤：`ShowWidePolylineFill = ShowFill2D && DrawModelFaces`，`ShowWidePolylineOutline = DrawModelEdges`。填充与轮廓在加载时分开生成，轮廓由带宽度的每个采样段边界组成，不把三角化内部对角线当作轮廓；块内延期的 ByBlock/ByLayer 宽多段线在重新镶嵌后保留这两个角色。`Conceptual`、`Grayscale`、`X-Ray` 的 `EdgeMode` 按样例 `VISUALSTYLE` 的 `EdgeStyleModel` 校正为显示模型边/轮廓；`Shaded` 与 `Realistic` 保持 `EdgeMode.Off`，因此隐藏宽多段线轮廓而保留填充。视觉样式计划提供 `WidePolylineFillDescriptor`（继承样式 `FaceOpacity`）与独立的非平面填充过滤，`WipeoutPass`/`FacePass` 对宽多段线填充和轮廓分别应用样式状态；`EdgeColorOverride` 同时作用于模型边与宽多段线轮廓角色。缺失资源降级逻辑与宽多段线无关；X-Ray 宽填充现已切换为样例 `FaceOpacity=0.5` 并配合校准默认双光，剩余差异主要是精确颜色管理、非默认用户灯光下的非材质样式以及其他局部面着色细节，需继续以 AutoCAD 基准逐项比对。

程序实现与 AutoCAD 仍可能存在差异的区域包括：材质模型、透明物体排序、交叉边、轮廓边、对象启用器代理、自定义对象、外部图像/底图、注释比例和复杂 Hatch 规则。这些区域应通过 AutoCAD 基准文件逐项比对，不能只凭单个截图调整几何或阈值。

### PDF UNDERLAY 验证边界

PDF underlay 的几何和显示参数依据 Autodesk [UNDERLAY (DXF)](https://help.autodesk.com/cloudhelp/2027/ENU/AutoCAD-DXF/files/GUID-3EC8FBCC-A85A-4B0B-93CD-C6C785959077.htm) 的组码表实现：`10/20/30` 插入点（OCS/ECS）、`41/42/43` 缩放、`50` 旋转、`210/220/230` 法向、`280` 显示标志（`1` 裁剪、`2` 显示、`4` 单色、`8` 背景适配、`16` 反向裁剪）、`281` 对比度、`282` 淡化、`11/21` 裁剪矩形或多边形。PDF 页面尺寸按其默认用户空间单位 `1/72` 英寸换算为图形单位，再应用 X/Y 缩放；仓库内 netDxf `sample.dxf` 的 underlay 缩放与 `sample.pdf` 页面尺寸可复现约 `56.56 × 79.99` 的图形单位范围，与样例图纸相邻几何一致，但该数值核对只用于单位推导，不替代 AutoCAD 运行时对照。

样式可见性依据 Autodesk [About Attaching Files as Underlays](https://help.autodesk.com/cloudhelp/2026/ENU/AutoCAD-LT/files/GUID-7D42F81C-1007-4D3C-83CE-88D2AF49918E.htm) 的说明：“You can view DWF and PDF underlays only in the 2D Wireframe visual style.” AutoCAD 2026 打开 `sample.dxf` 的截图进一步确认：2D Wireframe 显示 PDF 页面内容；Wireframe、Hidden、Sketchy 不显示页面内容，但仍显示图层色边框和提示文字；Shaded、Shaded with Edges、Realistic、Conceptual、Grayscale、X-Ray 等在页面对应位置显示按视觉样式着色/混合的图层色矩形占位及提示文字。当前 viewer 将内容纹理、边框和占位拆成 `PdfUnderlay`、`PdfUnderlayFrame`、`PdfUnderlayPlaceholder` 语义角色：内容仅在 2D Wireframe 绘制；边框在所有样式保留；占位面只在非 2D Wireframe 且样式有面显示时绘制（按样式参与光照/颜色模式和 X-Ray 透明混合）。AutoCAD 的本地化提示文字和 `PDFFRAME`/`FRAME` 0/1/2 的完整运行时开关尚未复刻，当前边框默认常显（对应 AutoCAD 初始 `PDFFRAME=1` 的可见性行为）。

尚未在 AutoCAD 中逐项对照的显示语义：

- 单色（`280` bit 4）在深/浅绘图背景下的反相规则；当前固定按白色背景栅格化，未实现深色背景反相。
- 对比度（`281`）和淡化（`282`）的精确传递曲线、取值边界以及与背景色的混合方式；当前为基于图像参数的分段线性近似。
- `AdjustForBackground`（`280` bit 8）尚未实现。
- 非默认拉伸方向/法向、复杂或自交裁剪多边形，以及带旋转页面框的精确显示。
- 裁剪边界在资源缺失或渲染失败时降级为边界线并写入诊断，这是本 viewer 的降级行为，不代表 AutoCAD 的缺资源显示。

`Tests/DxfLoaderTests.cs` 覆盖了显示开关、矩形/多边形/反向裁剪、缩放与旋转、单色/对比度/淡化参数和样例几何范围；这些测试验证当前实现与上述组码及单位推导一致，不等同于 AutoCAD 像素级一致性证明。

## 验证建议

建立一份包含以下实体的 AutoCAD 基准 DWG/DXF：`LINE`、`ARC`、`LWPOLYLINE`、闭合多段线、`3DFACE`、四边形 Polyface Mesh、Polygon Mesh、`MESH`、`REGION`、`3DSOLID`、`HATCH`、`WIPEOUT`、`TEXT`、`MTEXT`、`DIMENSION`、带属性的 `INSERT`、Raster Image 和 underlay。分别在上述视觉样式下保存截图，并记录：

- 是否出现面填充、模型边、原生线和隐藏线；
- 网格内部对角线是否只是三角化产物；
- 文字、标注、Hatch 和 Wipeout 是否仍保持二维语义；
- 实体颜色、材质、透明度和图层状态是否按预期继承；
- 旋转视图后 Hidden 中被遮挡的边是否重新出现；
- 缺少对象启用器或外部资源时，AutoCAD 的代理/缺失资源表现是什么。

测试预期必须来自 AutoCAD 基准文件、DXF 实体语义或明确的数学推导；“看起来更像”不能单独作为几何修改依据。
