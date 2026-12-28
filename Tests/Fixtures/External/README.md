# 本地工程图纸

在这里按项目存放仅限本机测试的 DXF 和配套资源，保持图纸引用的相对目录结构。此目录下只有本说明纳入 Git。不要将图纸放入公开样例目录 `../examples_dxf/`。

不要强制添加这些文件，也不要打包或上传工作目录、测试报告或截图。`git clean -fdx` 会删除被忽略的图纸和基线，请在仓库之外另存原件。

## 在本机运行

在仓库根目录使用 PowerShell。普通测试默认跳过本地图纸，设置了 `CI` 或 `GITHUB_ACTIONS` 的环境也会跳过。大图按文件顺序逐一加载，建议每次只选一个目标框架。

1. **采集**：递归扫描本目录中的 `.dxf`，跳过符号链接和目录联接。没有图纸或有图纸加载失败时测试失败。`PartialSuccess` 的具体诊断计数保留在报告中。

   ```powershell
   dotnet test Tests/CADViewerControl.Tests.csproj -c Release -f net10.0-windows --filter Category=LocalDxf -e CADVIEWER_LOCAL_DXF=capture
   ```

2. **核对并接受**：在本机检查 `.regression/net10/latest.json`，重点关注跳过的实体和各类诊断。确认符合预期后，将本次结果设为基线。下面的命令会替换已有基线，采集和对比测试本身都不会替换它。

   ```powershell
   $dir = 'Tests/Fixtures/External/.regression/net10'
   Copy-Item "$dir/latest.json" "$dir/baseline.json"
   ```

3. **回归**：后续只运行以下命令，若失败，在本机对比两个 JSON。新增、移除、改名或修改图纸，以及加载结果、诊断分类计数、图层与布局数量、模型网格数、顶点及索引数据的变化都需要复核。确认是预期变化后再更新基线。

   ```powershell
   dotnet test Tests/CADViewerControl.Tests.csproj -c Release -f net10.0-windows --filter Category=LocalDxf -e CADVIEWER_LOCAL_DXF=verify
   ```

使用 .NET 8 时将 `net10.0-windows` 和 `net10` 分别换成 `net8.0-windows` 和 `net8`。报告包含本地相对路径、源文件与场景几何摘要，需按图纸同等保密。保持字体和其他外部资源环境一致；加载、解析和转换耗时只作观察，不参与通过判定。此测试检查 CPU 加载与场景数据，未验证 GPU 帧率、最终像素或与 AutoCAD 的显示一致性。
