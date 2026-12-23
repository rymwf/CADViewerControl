# DXF HATCH 渐变填充实现公式

本文记录 CADViewerControl 当前对 DXF `HATCH` 渐变填充的计算公式、UV 投影、`HatchGradientShiftOptions` 配置与纹理缓存机制，以及 2026-12-22 与 AutoCAD 2026（`W.60.0.0`）受控对照图（76 单元渐变矩阵 + 9 档 `461` 偏移阈值探针）的实测结果。

## 数据来源

渐变参数由 DXF 和 ACadSharp 保存：

| DXF 组码 | 含义 | 当前用途 |
| --- | --- | --- |
| `450` | 是否为渐变填充 | `1` 时进入渐变路径 |
| `452` | 单色/双色标记 | 读取并保留；渲染使用解析出的两个停靠点颜色（`421` TrueColor，或省略 `421` 时回退的 `63` ACI） |
| `453` | 颜色数量 | 必须解析出恰好 `2` 个颜色停靠点 |
| `460` | 渐变角度（弧度，逆时针为正） | 必须为有限值；在 OCS 平面内按 $-\theta$ 旋转顶点后投影到梯度局部坐标 |
| `461` | 偏移开关 / 定义选择 | 必须为有限值且在 `[0, 1]`；`shift > 1e-8` 视为已偏移态（AutoCAD 2026 在已测 `0.01..1.0` 范围内采用同一套偏移定义） |
| `462` | 单色色调系数（`ColorTint`） | 读取并保留；当 DXF 提供两个停靠点颜色时，渲染直接在这两种颜色间插值 |
| `463` | 颜色停靠点位置 | 两个停靠点均须为有限值且在 `[0, 1]`；AutoCAD 2026 对双色渐变忽略中间停靠区间（如 `0.25/0.75`），铺满整个边界 |
| `470` | 渐变类型名称 | 去首尾空白并转大写后匹配全部 9 种标准类型 |

边界路径先转换为平面轮廓，再由 `LibTessDotNet` 三角化：

- `HatchStyleType.Normal` 与 `HatchStyleType.Outer` 使用 `EvenOdd` 规则（`Outer` 额外通过 `SelectOutermostAreaContours` 过滤更深层嵌套环）；`HatchStyleType.Ignore` 使用 `AbsGeqTwo` 规则。
- 关联的 `Textbox` 边界保留为奇偶反转环参与裁剪。
- 渐变网格设置 `keepFilledInWireframe: true`；纹理自身 Alpha 固定为 `255`，实体或图层透明度通过顶点颜色 `(255, 255, 255, alpha)` 生效。
- 边界本身决定可见区域，不作为独立轮廓边输出。

## UV 映射

在 HATCH 的 OCS 二维平面内，设三角化顶点的包围盒中点为 $C_{\text{ocs}}=(C_x,C_y)$，DXF 组码 `460` 的渐变角为 $\theta$。将每个顶点绕 $C_{\text{ocs}}$ 逆向旋转 $-\theta$ 进入渐变局部坐标：

$$
r_x=(x-C_x)\cos(-\theta)-(y-C_y)\sin(-\theta),\qquad
r_y=(x-C_x)\sin(-\theta)+(y-C_y)\cos(-\theta)
$$

在旋转坐标上求包围盒 $[r_{x,\min},r_{x,\max}]\times[r_{y,\min},r_{y,\max}]$，跨度 $S_x=r_{x,\max}-r_{x,\min}$、$S_y=r_{y,\max}-r_{y,\min}$。若 $S_x$ 或 $S_y$ 非有限或 $\le 10^{-8}$，返回零 UV `(0, 0)`；否则按渐变族选择投影方式：

**各向同性族**（`SPHERICAL`、`INVSPHERICAL`、`HEMISPHERICAL`、`INVHEMISPHERICAL`）：令 $S=\max(S_x,S_y)$、中心 $(M_x,M_y)=\left(\frac{r_{x,\min}+r_{x,\max}}{2},\frac{r_{y,\min}+r_{y,\max}}{2}\right)$，映射为正方形坐标：

$$
u=0.5+\frac{r_x-M_x}{S},\qquad v=0.5+\frac{r_y-M_y}{S}
$$

非正方形边界上保持圆形等值线（如 `200×100` 矩形的 $v\in[0.25,0.75]$），与 AutoCAD 2026 实测一致。

**拉伸族**（`LINEAR`、`CYLINDER`、`INVCYLINDER`、`CURVED`、`INVCURVED`）：拉伸到旋转后的包围盒：

$$
u=\frac{r_x-r_{x,\min}}{S_x},\qquad v=\frac{r_y-r_{y,\min}}{S_y}
$$

实现位置：[HatchConversion.cs](../CADViewerControl/Load/Conversion/HatchConversion.cs) 的 `ProjectHatchGradientUvs`。

## 9 种渐变公式

纹理分辨率为 `256×256`，按纹素中心采样：

$$
u=\frac{x+0.5}{256},\qquad v=\frac{y+0.5}{256},\qquad x,y\in\{0,1,\dots,255\}
$$

颜色采用 sRGB 字节通道线性插值，先将 $t$ 裁剪至 $[0,1]$，再按 `MidpointRounding.AwayFromZero` 四舍五入（AutoCAD 2026 `LINEAR` 红→蓝实测每点严格满足 $R+B=255$）：

$$
\text{channel}=\operatorname{round}\left(\text{channel}_0+(\text{channel}_1-\text{channel}_0)\cdot\operatorname{clamp}(t,0,1)\right)
$$

定义辅助函数（其中 $\text{shifted}\iff \text{shift}>10^{-8}$）：

$$
\operatorname{cosQ}(r)=\cos\left(\frac{\pi}{2}\cdot\operatorname{clamp}(r,0,1)\right)
$$

$$
w_{\text{shift}}(u)=\begin{cases}
\operatorname{clamp}(u/0.6,\,0,\,1), & u\le 0.3 \\
\operatorname{clamp}(0.5+(u-0.3)/1.4,\,0,\,1), & u>0.3
\end{cases}
$$

$$
w(u)=\begin{cases}
u, & \text{未偏移} \\
w_{\text{shift}}(u), & \text{已偏移}
\end{cases}
$$

默认径向进度函数为：

$$
p(r)=1-\operatorname{cosQ}(r)
$$

（若配置了非默认的 Hermite 切线，则进一步通过三次 Hermite 曲线映射，见下文。）

全部 9 种类型的插值参数 $t(u,v)$ 如下（$c_0$ = `CenteredPosition` 默认 `0.5`，$d$ = `MaximumOffsetFraction` 默认 `0.25`）：

| 类型 | 公式 $t(u,v)$ | UV 投影 | AutoCAD 2026 对照 RMSE |
| --- | --- | --- | ---: |
| `LINEAR` | $w(u)$ | 拉伸 | `0.001–0.010` |
| `CYLINDER` | $\sin(\pi\cdot w(u))$ | 拉伸 | `0.009–0.016` |
| `INVCYLINDER` | $1-\sin(\pi\cdot w(u))$ | 拉伸 | `0.010–0.016` |
| `SPHERICAL` | $1-p\!\left(\frac{\sqrt{(u-c_x)^2+(v-c_y)^2}}{0.5}\right)$，未偏移 $(c_x,c_y)=(c_0,c_0)$，已偏移 $(c_0-d,c_0+d)$ | 各向同性 | `0.011–0.016` |
| `INVSPHERICAL` | $p\!\left(\frac{\sqrt{(u-c_x)^2+(v-c_y)^2}}{0.5}\right)$，中心同 `SPHERICAL` | 各向同性 | `0.010–0.016` |
| `HEMISPHERICAL` | $1-p\!\left(\sqrt{(u-c_x)^2+v^2}\right)$，未偏移 $c_x=c_0$，已偏移 $c_x=0$ | 各向同性 | `0.009–0.015` |
| `INVHEMISPHERICAL` | $p\!\left(\sqrt{(u-c_x)^2+v^2}\right)$，中心同 `HEMISPHERICAL` | 各向同性 | `0.009–0.015` |
| `CURVED` | $\operatorname{cosQ}\!\left(\sqrt{(a_x(u-c_x))^2+v^2}\right)$，未偏移 $(a_x,c_x)=(0.70,0.5)$，已偏移 $(0.80,0.25)$ | 拉伸 | `0.009–0.017` |
| `INVCURVED` | $1-\operatorname{cosQ}\!\left(\sqrt{(a_x(u-c_x))^2+v^2}\right)$，参数同 `CURVED` | 拉伸 | `0.009–0.016` |

> 上表 RMSE 为当前提交实现在 73 个双色/灰度对照单元上的实测区间（全部 9 种类型最大单格为 `0.0166`，`R7C4 CURVED 90° s=0`）。

实现位置：[HatchConversion.cs](../CADViewerControl/Load/Conversion/HatchConversion.cs) 的 `GenerateHatchGradientPixels` 与 `EvaluateRadialHermite`。

## `HatchGradientShiftOptions` 配置与纹理缓存

宿主可在加载 DXF 前通过 [CADViewerControl.cs](../CADViewerControl/Host/CADViewerControl.cs) 的 `GradientShiftOptions` 属性覆盖径向渐变的偏移中心、偏移幅度及可选的三次 Hermite 过渡曲线（变更仅对后续加载生效）：

```csharp
viewer.GradientShiftOptions = new HatchGradientShiftOptions(
    centeredPosition: 0.5,
    maximumOffsetFraction: 0.25,
    radialStartTangent: 2.25,
    radialEndTangent: 0.0);
```

参数默认值与校验约束（见 [HatchGradientShiftOptions.cs](../CADViewerControl/Load/HatchGradientShiftOptions.cs)）：

| 参数 | 默认值 | 合法范围 | 作用 |
| --- | ---: | --- | --- |
| `CenteredPosition` ($c_0$) | `0.5` | $[0, 1]$ | 未偏移时的水平中心（`SPHERICAL`/`INVSPHERICAL` 同时作为垂直中心） |
| `MaximumOffsetFraction` ($d$) | `0.25` | $[0, \min(c_0, 1-c_0)]$ | `SPHERICAL`/`INVSPHERICAL` 处于偏移态时的各轴偏移量 |
| `RadialStartTangent` ($m_0$) | `2.25` | 有限且 $\ge 0$ | 径向 Hermite 起点切线 |
| `RadialEndTangent` ($m_1$) | `0.0` | 有限且 $\ge 0$，且 $m_0+m_1\le 3$ | 径向 Hermite 终点切线 |

当 $|m_0 - 2.25| > 10^{-8}$ 或 $|m_1| > 10^{-8}$ 时，径向族（`SPHERICAL`、`INVSPHERICAL`、`HEMISPHERICAL`、`INVHEMISPHERICAL`）会对默认径向进度 $p=1-\operatorname{cosQ}(r)$ 施加单调三次 Hermite 整形：

$$
H(p)=\operatorname{clamp}\!\left(h_{10}(p)\cdot m_0 + h_{01}(p) + h_{11}(p)\cdot m_1,\,0,\,1\right)
$$

其中 $h_{10}(p)=p^3-2p^2+p$、$h_{01}(p)=-2p^3+3p^2$、$h_{11}(p)=p^3-p^2$（约束 $m_0,m_1\ge 0$ 且 $m_0+m_1\le 3$ 保证区间内单调）。

渐变纹理按 [HatchGradientTextureKey.cs](../CADViewerControl/Load/Conversion/HatchGradientTextureKey.cs) 缓存：

```csharp
HatchGradientTextureKey(
    Name, FirstColor, SecondColor, Shifted,
    CenteredPosition, MaximumOffsetFraction,
    RadialStartTangent, RadialEndTangent)
```

因为旋转角 `460` 仅作用在顶点 UV 上，相同类型、双色与选项的渐变会复用同一张纹理；并且所有 `shift > 1e-8` 的实体共享同一张已偏移纹理，不因 `461` 具体数值不同而重复生成。

## AutoCAD 2026 对照范围与剩余限制

2026-12-22 使用 AutoCAD 2026（`W.60.0.0`）生成的对照验证包括：

- **76 单元渐变矩阵**：9 种类型 × 7 种基础组合（`0° s=0`、`0° s=0.5`、`0° s=1`、`45° s=0`、`90° s=0`、`45° s=1`、`200×100` 非正方形 `0° s=0`，共 63 格）+ 6 格非正方形旋转/偏移 + 3 格黑→白灰度曲线 + 3 格单色色调 + 1 格 `0.25/0.75` 非 `0/1` 停靠点。其中 73 个双色/灰度单元的像素 RMSE 为 `0.001–0.017`（最大单格 `0.0166`）。
- **9 档 `461` 偏移阈值探针**：`0, 0.01, 0.1, 0.25, 0.49, 0.5, 0.51, 0.75, 1.0`，确认 AutoCAD 2026 在 `shift = 0` 与 `0.01..1.0` 之间仅切换未偏移/已偏移两档定义。

当前仍存在的边界与限制：

1. 未知渐变名称、非法 `Angle`/`Shift`、颜色数量不为 `2` 或停靠点值不在 `[0, 1]` 时，仍回退为第一颜色纯色填充（无颜色停靠点时回退为实体/图层颜色）并记录 `DxfLoadIssueKind.StyleDegraded`。
2. `w_shift` 分段点（`u = 0.3`）、`CURVED` 水平缩放系数（未偏移 `0.70` / 已偏移 `0.80`）以及四分之一余弦径向曲线是基于 AutoCAD 2026 像素拟合的闭式近似（当前全部 9 种类型 RMSE `0.001–0.017`），并非 Autodesk 公开内部公式。
3. 渐变纹理分辨率固定为 `256×256`；对超大局部放大可能出现轻微双线性采样柔化。
4. `461` 在 `0 < shift < 0.01` 的极小正值区间尚未在 AutoCAD 2026 中逐点测试，目前按 `shift > 1e-8` 视为已偏移态。

## 官方依据

- [Autodesk HATCH DXF 组码](https://help.autodesk.com/cloudhelp/2024/ENU/AutoCAD-DXF/files/GUID-C6C71CED-CE0F-4184-82A5-07AD6241F15B.htm)：定义 `450` 到 `470` 组码。
- [AcDbHatch::setGradientShift](https://help.autodesk.com/cloudhelp/2024/ENU/OARX-RefGuide/files/OARX-RefGuide-AcDbHatch__setGradientShift_float.html)：定义未偏移与偏移切换语义。
- [Gradient Tab](https://help.autodesk.com/cloudhelp/2024/ENU/AutoCAD-Core/files/GUID-264748AE-55FB-453A-8366-DB4C3A3D4723.htm)：说明渐变中心偏移方向。
- [AcGiGradientFill::GradientType](https://help.autodesk.com/cloudhelp/2024/ENU/OARX-RefGuide/files/OARX-RefGuide-AcGiGradientFill__GradientType.html)：定义 9 种渐变类型。
