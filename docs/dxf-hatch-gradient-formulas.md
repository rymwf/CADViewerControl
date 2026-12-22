# DXF HATCH 渐变填充实现公式

本文记录 CADViewerControl 当前对 DXF `HATCH` 渐变填充的计算方式。公式描述的是本项目的渲染实现；它不代表 Autodesk 已公开的完整内部算法。

## 数据来源

渐变参数由 DXF 和 ACadSharp 保存：

| DXF 组码 | 含义 | 当前用途 |
| --- | --- | --- |
| `450` | 是否为渐变填充 | `1` 时进入渐变路径 |
| `452` | 单色/双色标记 | 读取并保留；当前纹理要求两个有效颜色停靠点 |
| `453` | 颜色数量 | 必须解析出两个停靠点 |
| `460` | 渐变角度 | 在 OCS 平面内按 $-\theta$ 旋转顶点后归一化到旋转包围盒 $[0,1]^2$ |
| `461` | 偏移定义混合值 | 用于计算渐变中心（极点）的左上偏移量 |
| `463` | 颜色停靠点位置 | 当前要求为 `0` 和 `1` |
| `470` | 渐变类型名称 | 支持 `HEMISPHERICAL` 和 `INVSPHERICAL` |

边界路径先转换为平面轮廓，再由 `LibTessDotNet` 三角化。渐变纹理绑定到这些三角形，边界本身仍决定可见区域。

## UV 映射

在 HATCH 的 OCS 二维平面内，设三角化顶点的包围盒中点为 $C_{ocs}=(C_x,C_y)$，DXF 组码 `460` 的渐变角为 $\theta$（弧度，逆时针为正）。将每个顶点绕 $C_{ocs}$ 逆向旋转 $-\theta$ 进入渐变局部坐标：

$$
r_x=(x-C_x)\cos(-\theta)-(y-C_y)\sin(-\theta),\qquad
r_y=(x-C_x)\sin(-\theta)+(y-C_y)\cos(-\theta)
$$

在旋转后的局部坐标上求轴对齐包围盒 $[r_{x,min},r_{x,max}]\times[r_{y,min},r_{y,max}]$，并归一化到 $[0,1]^2$：

$$
u=\frac{r_x-r_{x,min}}{r_{x,max}-r_{x,min}},\qquad
v=\frac{r_y-r_{y,min}}{r_{y,max}-r_{y,min}}
$$

因此，旋转角 `460` 仅作用在顶点 UV 上，相同渐变类型、颜色与偏移值的不同角度 HATCH 可复用同一张渐变纹理。例如 `sample.dxf` `#BDA`（正方形边界、`HEMISPHERICAL`、$\theta=45^\circ$）经 $-\frac{\pi}{4}$ 旋转后，右下角映射到 $(u,v)=(0.5,0)$、左上角映射到 $(0.5,1)$。

实现位置：[HatchConversion.cs](../CADViewerControl/Load/Conversion/HatchConversion.cs) 的 `ProjectHatchGradientUvs`。

## 偏移中心

令 DXF 组码 `461` 的值为 $s$，范围为 $[0,1]$。配置项为：

- `CenteredPosition`：未偏移时的水平中心（及球面垂直中心），默认 `0.5`；
- `MaximumOffsetFraction`：完全偏移时的最大归一化偏移，默认 `0.25`。

偏移距离为：

$$
d=MaximumOffsetFraction\times s
$$

在归一化旋转包围盒 $[0,1]^2$ 中：

- `INVSPHERICAL`（球面）：半径 $R=0.5$，中心 $(c_x,c_y)=(CenteredPosition-d,\; CenteredPosition+d)$。默认参数下，`s=0` 时中心为 `(0.5, 0.5)`；`s=1` 时中心为 `(0.25, 0.75)`（与 `sample.dxf` `#BD9` 内嵌的 AutoCAD 缩略图吻合）。
- `HEMISPHERICAL`（半球面）：半径 $R=1.0$，未偏移时极点位于底边中点 $(CenteredPosition,0)$；`s>0` 时按 $(CenteredPosition-d,\; d)$ 向左上偏移。

可通过 [HatchGradientShiftOptions.cs](../CADViewerControl/Load/HatchGradientShiftOptions.cs) 配置：

    viewer.GradientShiftOptions = new HatchGradientShiftOptions(
        centeredPosition: 0.5,
        maximumOffsetFraction: 0.25,
        radialStartTangent: 2.25,
        radialEndTangent: 0);

Autodesk 公开文档说明 `461` 在未偏移定义与向左上偏移的定义之间插值，但未公开数值公式。默认值 `0.25` 与 `HEMISPHERICAL` 极点 `(0.5, 0)`、半径 `1.0` 已对照 `sample.dxf` 内嵌的 AutoCAD `Thumbnail_Data`（`#BD9`、`#BDA`）；中间偏移值 $0<s<1$ 及带偏移 `HEMISPHERICAL` 尚未在 AutoCAD 实机视口中逐项核对。

## 从中心到边缘的径向公式

将纹理坐标 $(u,v)\in[0,1]^2$ 转换为以渐变中心（极点）为原点、按半径 $R$ 归一化的坐标：

$$
q_x=\frac{u-c_x}{R},\qquad
q_y=\frac{v-c_y}{R}
$$

归一化半径平方为：

$$
r^2=\operatorname{clamp}(q_x^2+q_y^2,0,1)
$$

单位半球面的高度为：

$$
z=\sqrt{1-r^2}
$$

因此中心 \(r=0\) 时 \(z=1\)，边缘 \(r=1\) 时 \(z=0\)。

令从中心向边缘的径向进度为 \(p=1-z\)。当前实现先用三次 Hermite 曲线将径向进度映射为颜色进度：

$$
H(p)=h_{10}(p)m_0+h_{01}(p)+h_{11}(p)m_1
$$

其中：

$$
h_{10}(p)=p^3-2p^2+p,\quad
h_{01}(p)=-2p^3+3p^2,\quad
h_{11}(p)=p^3-p^2
$$

默认切线为 \(m_0=2.25\)、\(m_1=0\)，因此：

$$
H(p)=2.25p-1.5p^2+0.25p^3
$$

两种已实现的径向类型对应关系如下：

| 类型 | 插值参数 \(t\) | 中心颜色 | 边缘颜色 |
| --- | --- | --- | --- |
| `HEMISPHERICAL` | \(t=1-H(p)\) | `C1` | `C0` |
| `INVSPHERICAL` | \(t=H(p)\) | `C0` | `C1` |

颜色仍按 RGB 字节通道线性插值并四舍五入：

$$
channel=round(channel_0+(channel_1-channel_0)\times t)
$$

`RadialStartTangent` 和 `RadialEndTangent` 可通过 `HatchGradientShiftOptions` 配置。切线必须非负，且和不超过 `3`，以保持曲线单调。较大的起始切线会让中心附近颜色更早变化；结束切线为零会让边缘平缓到达末端颜色。

对于由中心颜色向边缘颜色过渡的径向类型：

$$
t(r)=H(p),\qquad p=1-\sqrt{1-r^2}
$$

其中 `C0` 表示中心颜色，`C1` 表示边缘颜色。默认 Hermite 曲线会增强中心附近的颜色变化，并平缓边缘过渡。曲线参数可调，但当前默认值尚未通过 AutoCAD 对照确认。

实现位置：[HatchConversion.cs](../CADViewerControl/Load/Conversion/HatchConversion.cs) 的 `GenerateHatchGradientPixels`。

## 当前降级和限制

1. `LINEAR`、`CYLINDER`、`CURVED`、`SPHERICAL`、`INVHEMISPHERICAL` 等未实现类型使用第一个颜色停靠点绘制纯色，并产生 `StyleDegraded` 诊断。
2. 缺少两个有效颜色停靠点、停靠点位置不是 `0`/`1`，或参数非法时，使用纯色降级。
3. 纹理颜色按 sRGB 字节值直接插值，没有转换到线性光颜色空间。
4. `#BD9`（`INVSPHERICAL`，`461=1.0`）的默认偏移量 `0.25` 与 `#BDA`（`HEMISPHERICAL`，`460=45°`，`461=0.0`）的半球面极点与旋转包围盒映射已对照 `sample.dxf` 内嵌的 AutoCAD `Thumbnail_Data`；中间偏移值 `0 < 461 < 1`、带偏移的 `HEMISPHERICAL`、非正方形边界比例及高分辨率 AutoCAD 实机视口像素尚未逐项对照。

## 官方依据

- [Autodesk HATCH DXF 组码](https://help.autodesk.com/cloudhelp/2024/ENU/AutoCAD-DXF/files/GUID-C6C71CED-CE0F-4184-82A5-07AD6241F15B.htm)：定义 `450` 到 `470` 组码及 `461` 的插值含义。
- [AcDbHatch::setGradientShift](https://help.autodesk.com/cloudhelp/2024/ENU/OARX-RefGuide/files/OARX-RefGuide-AcDbHatch__setGradientShift_float.html)：说明 `0` 为未偏移、`1` 为完全偏移。
- [Gradient Tab](https://help.autodesk.com/cloudhelp/2024/ENU/AutoCAD-Core/files/GUID-264748AE-55FB-453A-8366-DB4C3A3D4723.htm)：说明未居中时渐变向左上偏移。
- [AcGiGradientFill::GradientType](https://help.autodesk.com/cloudhelp/2024/ENU/OARX-RefGuide/files/OARX-RefGuide-AcGiGradientFill__GradientType.html)：说明球面和半球面类型基于球面/半球面函数。
