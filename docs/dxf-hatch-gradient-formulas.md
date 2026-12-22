# DXF HATCH 渐变填充实现公式

本文记录 CADViewerControl 当前对 DXF `HATCH` 渐变填充的计算方式，以及 2026-12-22 与 AutoCAD 2026（`W.60.0.0`）76 单元受控对照图的实测结果。

## 数据来源

渐变参数由 DXF 和 ACadSharp 保存：

| DXF 组码 | 含义 | 当前用途 |
| --- | --- | --- |
| `450` | 是否为渐变填充 | `1` 时进入渐变路径 |
| `452` | 单色/双色标记 | 读取并保留；渲染直接使用两个 `421` 颜色 |
| `453` | 颜色数量 | 必须解析出两个颜色停靠点 |
| `460` | 渐变角度（弧度，逆时针为正） | 在 OCS 平面内按 $-\theta$ 旋转顶点后投影到梯度局部坐标 |
| `461` | 偏移开关 / 定义选择 | AutoCAD 2026 在 `shift = 0` 与 `shift > 0`（已测 `0.01..1.0`）之间切换为未偏移/已偏移两档定义 |
| `463` | 颜色停靠点位置 | 要求有限且在 `[0, 1]`；AutoCAD 2026 对双色渐变忽略中间停靠点，铺满整个边界 |
| `470` | 渐变类型名称 | 支持全部 9 种标准类型 |

边界路径先转换为平面轮廓，再由 `LibTessDotNet` 三角化。256×256 渐变纹理绑定到这些三角形，边界本身仍决定可见区域。

## UV 映射

在 HATCH 的 OCS 二维平面内，设三角化顶点的包围盒中点为 $C_{ocs}=(C_x,C_y)$，DXF 组码 `460` 的渐变角为 $\theta$。将每个顶点绕 $C_{ocs}$ 逆向旋转 $-\theta$ 进入渐变局部坐标：

$$
r_x=(x-C_x)\cos(-\theta)-(y-C_y)\sin(-\theta),\qquad
r_y=(x-C_x)\sin(-\theta)+(y-C_y)\cos(-\theta)
$$

在旋转坐标上求包围盒 $[r_{x,min},r_{x,max}]\times[r_{y,min},r_{y,max}]$，跨度 $S_x=r_{x,max}-r_{x,min}$、$S_y=r_{y,max}-r_{y,min}$：

- **各向同性族**（`SPHERICAL`、`INVSPHERICAL`、`HEMISPHERICAL`、`INVHEMISPHERICAL`）：
  令 $S=\max(S_x,S_y)$、中心 $(M_x,M_y)=(\frac{r_{x,min}+r_{x,max}}{2},\frac{r_{y,min}+r_{y,max}}{2})$，映射为正方形坐标：
  $$u=0.5+\frac{r_x-M_x}{S},\qquad v=0.5+\frac{r_y-M_y}{S}$$
  非正方形边界上保持圆形等值线（如 `200×100` 矩形的 $v\in[0.25,0.75]$），与 AutoCAD 2026 实测一致。
- **拉伸族**（`LINEAR`、`CYLINDER`、`INVCYLINDER`、`CURVED`、`INVCURVED`）：
  $$u=\frac{r_x-r_{x,min}}{S_x},\qquad v=\frac{r_y-r_{y,min}}{S_y}$$

旋转角 `460` 仅作用在顶点 UV 上，相同类型、颜色和偏移状态的渐变可复用同一张纹理。实现位置：[HatchConversion.cs](../CADViewerControl/Load/Conversion/HatchConversion.cs) 的 `ProjectHatchGradientUvs`。

## 9 种渐变公式

颜色采用 sRGB 字节通道线性插值并四舍五入（AutoCAD 2026 `LINEAR` 红→蓝每一点严格满足 $R+B=255$）：

$$
channel=\operatorname{round}\left(channel_0+(channel_1-channel_0)\times t\right)
$$

定义辅助函数：

$$
\operatorname{cosQ}(r)=\cos\left(\frac{\pi}{2}\cdot\operatorname{clamp}(r,0,1)\right)
$$

$$
w_{\text{shift}}(u)=\begin{cases}
u / 0.6, & u\le 0.3 \\
0.5 + (u-0.3)/1.4, & u>0.3
\end{cases}
$$

以及径向进度（默认等同于 `1 - cosQ(r)`；若宿主显式配置非默认的 `RadialStartTangent`/`RadialEndTangent`，则再用三次 Hermite 曲线映射）：

$$
p(r)=1-\operatorname{cosQ}(r)
$$

全部 9 种类型的插值参数 $t(u,v)$ 如下（`shifted = shift > 1e-8`，`c0 = CenteredPosition` 默认 `0.5`，`d = MaximumOffsetFraction` 默认 `0.25`）：

| 类型 | 公式 $t(u,v)$ | UV 投影 | AutoCAD 2026 对照 RMSE |
| --- | --- | --- | ---: |
| `LINEAR` | `!shifted ? u : w_shift(u)` | 拉伸 | `0.001–0.017` |
| `CYLINDER` | $\sin(\pi\cdot(\text{!shifted} ? u : w_{\text{shift}}(u)))$ | 拉伸 | `0.012–0.032` |
| `INVCYLINDER` | $1 - \text{CYLINDER}$ | 拉伸 | `0.012–0.033` |
| `SPHERICAL` | $1 - p\left(\frac{\sqrt{(u-c_x)^2+(v-c_y)^2}}{0.5}\right)$，$(c_x,c_y)=(c_0,c_0)$ 或 $(c_0-d,c_0+d)$ | 各向同性 | `0.011–0.016` |
| `INVSPHERICAL` | $1 - \text{SPHERICAL}$ | 各向同性 | `0.010–0.015` |
| `HEMISPHERICAL` | $1 - p\left(\sqrt{(u-c_x)^2+v^2}\right)$，$c_x=c_0$ 或 $0.0$ | 各向同性 | `0.009–0.015` |
| `INVHEMISPHERICAL` | $1 - \text{HEMISPHERICAL}$ | 各向同性 | `0.009–0.015` |
| `CURVED` | $\operatorname{cosQ}\left(\sqrt{(a_x(u-c_x))^2+v^2}\right)$，未偏移 $(a_x,c_x)=(0.70,0.5)$，偏移 $(0.80,0.25)$ | 拉伸 | `0.012–0.051` |
| `INVCURVED` | $1 - \text{CURVED}$ | 拉伸 | `0.012–0.052` |

实现位置：[HatchConversion.cs](../CADViewerControl/Load/Conversion/HatchConversion.cs) 的 `GenerateHatchGradientPixels`；可选配置见 [HatchGradientShiftOptions.cs](../CADViewerControl/Load/HatchGradientShiftOptions.cs)。

## AutoCAD 2026 对照边界与剩余限制

1. 未知渐变名称、非法 `Angle`/`Shift`、颜色数量不为 2 或停靠点值不在 `[0, 1]` 时，仍回退为第一颜色纯色填充并报告 `StyleDegraded`。
2. `LINEAR` 偏移分段点、`CURVED` 偏移水平缩放系数为拟合 AutoCAD 2026 像素的闭式近似（`LINEAR` 偏移 RMSE 约 `0.010`，`CURVED` 偏移 RMSE 约 `0.013–0.051`），并非 Autodesk 公开内部公式。
3. 渐变纹理分辨率固定为 `256×256`；对超大局部放大或锐利停靠点仍可能存在双线性采样柔化。
4. `461` 在 `0.00 < shift < 0.01` 的极小正值区间尚未逐点测试，目前按 `shift > 1e-8` 视为偏移态。

## 官方依据

- [Autodesk HATCH DXF 组码](https://help.autodesk.com/cloudhelp/2024/ENU/AutoCAD-DXF/files/GUID-C6C71CED-CE0F-4184-82A5-07AD6241F15B.htm)：定义 `450` 到 `470` 组码。
- [AcDbHatch::setGradientShift](https://help.autodesk.com/cloudhelp/2024/ENU/OARX-RefGuide/files/OARX-RefGuide-AcDbHatch__setGradientShift_float.html)：定义未偏移与偏移切换语义。
- [Gradient Tab](https://help.autodesk.com/cloudhelp/2024/ENU/AutoCAD-Core/files/GUID-264748AE-55FB-453A-8366-DB4C3A3D4723.htm)：说明渐变中心偏移方向。
- [AcGiGradientFill::GradientType](https://help.autodesk.com/cloudhelp/2024/ENU/OARX-RefGuide/files/OARX-RefGuide-AcGiGradientFill__GradientType.html)：定义 9 种渐变类型。
