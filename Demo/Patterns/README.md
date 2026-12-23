# Patterns

将外部 `.pat` 填充图案文件放在此目录中即可挂载：

- 构建 `Demo` 时，本目录内容会按 `PreserveNewest` 复制到 `Demo.exe` 同级的 `Patterns\` 目录。
- 运行时也可直接将 `.pat` 文件放入 `Demo.exe` 同级的 `Patterns\` 目录，无需重新编译，重新打开 DXF 图纸即可生效。

## 查找优先级

1. DXF `HATCH` 实体内嵌的线定义
2. 宿主显式配置的 `HatchPatternFiles`（支持 `.pat` 文件或目录，目录仅扫描顶层 `*.pat` 并按文件名不区分大小写排序；相对路径以图纸目录为基准）
3. 应用程序基目录下的 `Patterns\*.pat`（仅扫描顶层目录，不递归；按文件名不区分大小写排序，同名图案先加载者胜出）

## 注意

- `Demo/Patterns/*.pat` 已加入 `.gitignore`，不会提交到 Git。
- 请勿将 AutoCAD 自带的 `acad.pat`、`acadiso.pat` 或其他专有/未确认授权的 `.pat` 文件提交到仓库。
