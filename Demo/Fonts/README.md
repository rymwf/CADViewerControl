# Fonts

将外部字体或形状文件（`.shx`、`.ttf`、`.otf`、`.ttc`）放在此目录中即可挂载：

- 构建 `Demo` 时，本目录内容会按 `PreserveNewest` 复制到 `Demo.exe` 同级的 `Fonts\` 目录。
- 运行时也可直接将字体或形状文件放入 `Demo.exe` 同级的 `Fonts\` 目录，无需重新编译，重新打开 DXF 图纸即可生效。

## 查找优先级

1. 图纸同目录
2. 宿主配置的 `FontOptions.SearchPaths`（相对路径以图纸目录为基准）
3. 应用程序基目录下的 `Fonts\`（仅扫描顶层目录，不递归）
4. 系统字体 / 内置单线回退字体（复杂线型的 `ltypeshp.shx` 缺失时回退内置 `ltypeshp.cxf`）

## 注意

- `Demo/Fonts/` 下的本地文件已加入 `.gitignore`（保留本 `README.md`），不会提交到 Git。
- 请勿将 Autodesk `.shx` 或其他专有/未确认授权的商业字体提交到仓库。
