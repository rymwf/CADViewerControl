# DXF HATCH 渐变填充实现公式

本文记录 CADViewerControl 当前对 DXF `HATCH` 渐变填充的计算方式。公式描述的是本项目的渲染实现；它不代表 Autodesk 已公开的完整内部算法。

## 数据来源

渐变参数由 DXF 和 ACadSharp 保存：

| DXF 组码 | 含义 | 当前用途 |
| --- | --- | --- |
| `450` | 是否为渐变填充 | `1` 时进入渐变路径 |
| `452` | 单色/双色标记 | 读取并保留；当前纹理要求两个有效颜色停靠点 |
| `453` | 颜色数量 | 必须解析出两个停靠点 |
| `460` | 渐变角度 | 当前径向纹理未使用该角度旋转 |
| `461` | 偏移定义混合值 | 用于计算渐变中心位置 |
| `463` | 颜色停靠点位置 | 当前要求为 `0` 和 `1` |
| `470` | 渐变类型名称 | 支持 `HEMISPHERICAL` 和 `INVSPHERICAL` |

边界路径先转换为平面轮廓，再由 `LibTessDotNet` 三角化。渐变纹理绑定到这些三角形，边界本身仍决定可见区域。

## UV 映射

设 HATCH 三角化几何的包围盒为：

$$
B_{min}=(x_{min},y_{min}),\quad B_{max}=(x_{max},y_{max})
$$

代码使用较短边作为渐变直径，保证圆形渐变不会因矩形边界被拉伸：

$$
D=\min(x_{max}-x_{min},y_{max}-y_{min})
$$

包围盒中心为：

$$
C=\frac{B_{min}+B_{max}}{2}
$$

模型点 \(P=(x,y)\) 映射到纹理坐标：

$$
u=0.5+\frac{x-C_x}{D},\qquad
v=0.5+\frac{y-C_y}{D}
$$

因此正方形区域通常覆盖 \([0,1]^2\)，矩形区域会在较长方向被裁剪或超出纹理边界。

实现位置：[DXFLoader.cs](../CADViewerControl/Load/DXFLoader.cs) 的 `ProjectHatchGradientUv`。

## 偏移中心

令 DXF 组码 `461` 的值为 \(s\)，范围为 \([0,1]\)。配置项为：

- `CenteredPosition`：未偏移时的中心，默认 `0.5`；
- `MaximumOffsetFraction`：完全偏移时的最大归一化偏移，默认 `0.45`。

当前公式为：

$$
d=MaximumOffsetFraction\times s
$$

$$
c_x=CenteredPosition-d,\qquad
c_y=CenteredPosition+d
$$

在模型坐标的 Y 轴向上时，这表示中心向左上方移动。默认参数下：

- `s=0`：中心为 `(0.5, 0.5)`；
- `s=1`：中心为 `(0.05, 0.95)`。

可通过 [HatchGradientShiftOptions.cs](../CADViewerControl/Load/HatchGradientShiftOptions.cs) 配置：

    viewer.GradientShiftOptions = new HatchGradientShiftOptions(
        centeredPosition: 0.5,
        maximumOffsetFraction: 0.45);

该偏移比例是可配置近似值。Autodesk 公开文档只说明 `461` 在未偏移定义和偏移定义之间插值，并说明方向向左上，没有公开这里的数值位移公式。

## 从中心到边缘的径向公式

将纹理坐标转换为以渐变中心为原点的坐标：

$$
q_x=2u-1-(2c_x-1),\qquad
q_y=2v-1-(2c_y-1)
$$

归一化半径为：

$$
r^2=\operatorname{clamp}(q_x^2+q_y^2,0,1)
$$

单位半球面的高度为：

$$
z=\sqrt{1-r^2}
$$

因此中心 \(r=0\) 时 \(z=1\)，边缘 \(r=1\) 时 \(z=0\)。

颜色使用两个停靠点 \(C_0\)、\(C_1\) 插值：

$$
C(t)=(1-t)C_0+tC_1
$$

当前实现按 RGB 字节通道分别计算并四舍五入：

$$
channel=round(channel_0+(channel_1-channel_0)\times t)
$$

两种已实现的径向类型对应关系如下：

| 类型 | 插值参数 \(t\) | 中心颜色 | 边缘颜色 |
| --- | --- | --- | --- |
| `HEMISPHERICAL` | \(t=z\) | `C1` | `C0` |
| `INVSPHERICAL` | \(t=1-z\) | `C0` | `C1` |

对 `#BD9`（`INVSPHERICAL`，`C0=#4C5F99`，`C1=#F4D143`）：

$$
t(r)=1-\sqrt{1-r^2}
$$

所以中心为深蓝色，边缘逐渐变为黄色。该曲线在中心处斜率为 0，接近边缘时斜率增大，因此视觉上会出现“中心过渡慢、边缘过渡快”的效果。这是半球面公式的直接结果。

实现位置：[DXFLoader.HatchGradient.cs](../CADViewerControl/Load/DXFLoader.HatchGradient.cs) 的 `GenerateHatchGradientPixels`。

## 当前降级和限制

1. `LINEAR`、`CYLINDER`、`CURVED` 等未实现类型使用第一个颜色停靠点绘制纯色，并产生 `StyleDegraded` 诊断。
2. 缺少两个有效颜色停靠点、停靠点位置不是 `0`/`1`，或参数非法时，使用纯色降级。
3. 当前径向纹理生成没有应用 DXF `460` 角度；径向公式本身是旋转对称的，但偏移中心和后续角度语义仍需进一步核对。
4. 纹理颜色按 sRGB 字节值直接插值，没有转换到线性光颜色空间。
5. 当前偏移公式和半球面公式都没有通过 AutoCAD 像素级对照；测试验证的是数据读取、纹理生成、偏移配置、缓存隔离和渲染趋势。

## 官方依据

- [Autodesk HATCH DXF 组码](https://help.autodesk.com/cloudhelp/2024/ENU/AutoCAD-DXF/files/GUID-C6C71CED-CE0F-4184-82A5-07AD6241F15B.htm)：定义 `450` 到 `470` 组码及 `461` 的插值含义。
- [AcDbHatch::setGradientShift](https://help.autodesk.com/cloudhelp/2024/ENU/OARX-RefGuide/files/OARX-RefGuide-AcDbHatch__setGradientShift_float.html)：说明 `0` 为未偏移、`1` 为完全偏移。
- [Gradient Tab](https://help.autodesk.com/cloudhelp/2024/ENU/AutoCAD-Core/files/GUID-264748AE-55FB-453A-8366-DB4C3A3D4723.htm)：说明未居中时渐变向左上偏移。
- [AcGiGradientFill::GradientType](https://help.autodesk.com/cloudhelp/2024/ENU/OARX-RefGuide/files/OARX-RefGuide-AcGiGradientFill__GradientType.html)：说明球面和半球面类型基于球面/半球面函数。
