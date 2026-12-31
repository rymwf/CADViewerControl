<!-- gitnexus:start -->
<!-- gitnexus:keep -->
# GitNexus — Code Intelligence

Indexed as **CADViewerControl** (1075 symbols, 3025 relationships, 92 execution flows)

> 索引新鲜度：`node .gitnexus/run.cjs status` 显示 stale 时，先运行 `node .gitnexus/run.cjs analyze --index-only` 刷新（未安装 `.gitnexus/run.cjs` 时用 `npx`/`bunx`/`pnpm dlx gitnexus@latest analyze`）。无法刷新时，图查询结论必须标注为基于过期索引、尚未证实。

## 使用规则

- **代码改动前先做影响分析**：涉及函数、类、方法、API 或运行时行为的改动，先用 `impact({target: "symbolName", direction: "upstream"})`（CLI：`node .gitnexus/run.cjs impact "<Symbol>" --direction upstream --repo .`）并报告 callers、processes、risk。文档、注释、格式或纯测试数据改动不需要。HIGH/CRITICAL risk 必须在编辑前告知用户；`risk: UNKNOWN` 视为未解析，先用文本检索确认引用，不得当作“无人调用”。
- **提交前做图谱变更分析**：`detect_changes({scope: "all"})`（CLI：`node .gitnexus/run.cjs detect-changes --scope all --repo .`）；`partial: true` 或 `truncated: true` 不算干净。回归评审用 `scope: "compare", base_ref: "master"`。
- **先图后文本**：理解概念/执行流用 `query({search_query})`，查看命名符号用 `context({name})`，查影响面用 `impact`。CLI 回退：`query "<concept>"`、`context "<Symbol>"`、`trace`。仅在图结果为空、`UNKNOWN` 或查字面量时改用文本检索。
- **重命名**：优先 GitNexus `rename` 并复核其建议编辑；工具不可用时，用能解析引用的 IDE 改名或逐处人工修改并做全局验证，禁止无脑全局替换。
- **安全审查**：`explain({target})` 列出 taint 发现（需 `analyze --pdg`）。
- 工具/资源/技能说明见 `.claude/skills/gitnexus-*/SKILL.md`（`gitnexus-guide`、`gitnexus-impact-analysis`、`gitnexus-exploring`、`gitnexus-debugging`、`gitnexus-refactoring`、`gitnexus-cli`）。
<!-- gitnexus:end -->

## 先读

- 开始规划或实现功能、WPF 宿主控件、公开 API、打包类变更前，读取 `docs/TASK_CONTRACT.md`（单任务契约、硬不变量、停止规则与验证命令）、`docs/PRODUCT_SPEC.md`（v1.0 范围与 WPF 集成标准）和 `docs/BACKLOG.md`。跨越已记录范围或触发停止规则前，先更新 `docs/PRODUCT_SPEC.md` 或在 `docs/adr/` 记录 ADR。
- 常用验证命令（完整门禁见 `docs/TASK_CONTRACT.md` 第五节；适用于 Windows PowerShell 5.1，不使用 `&&`）：
  - 构建：`dotnet build CADViewerControl.slnf -c Debug` 与 `-c Release`（推荐用 `.slnf` 避开 `ACadSharp` 的 `net48` 目标）。
  - 单元测试：`dotnet test Tests/CADViewerControl.Tests.csproj -c Release --filter "<Filter>"`（先定向，再按影响面跑双框架全量）。
  - 桌面 WPF/WGL 实机验证（涉及宿主控件、生命周期、上下文或 DPI）：`dotnet test Tests/CADViewerControl.Tests.csproj -c Release -f net10.0-windows -p:BaseOutputPath=bin/Native/ --filter Category=LocalWpf -e CADVIEWER_WPF_TESTS=1`。
  - 打包（触及 `.csproj`、随包资源、许可或公开 API）：`dotnet pack CADViewerControl/CADViewerControl.csproj -c Release`。
- Issue 跟踪、triage 标签与领域文档约定见 `docs/agents/issue-tracker.md`、`docs/agents/triage-labels.md`、`docs/agents/domain.md`。

## 修复任务技能入口

- 处理用户要求修复的具体缺陷、失败测试或行为回归时，必须在源码探索前读取 `.agents/skills/fix-issue/SKILL.md`。不要求用户点名技能。
- 缺陷涉及 DXF 解析或显示行为时，还必须读取 `.agents/skills/dxf-visual-behavior/SKILL.md`，并遵循其中的 AutoCAD 对照、覆盖和验证要求。
- 用户只要求解释或调查且未授权代码修改时，不把请求扩展为实现任务。

## 根因位置与子模块

- CADViewerControl 是通用查看器；`ACadSharp` 是 DXF 解析的 submodule。若根因在 `ACadSharp` 的 DXF/DWG 解析、实体建模或序列化，直接在 `ACadSharp` 中修复，不在主仓库增加 raw-file 旁路扫描或绕过逻辑。
- `ACadSharp` 的修改与主仓库修改分开汇报；需要提交时，先在 `ACadSharp` 提交，再在主仓库更新 submodule 指针。

## Viewer architecture

- CADViewerControl is a general-purpose viewer. Implement font support against file formats and data, not individual font families. Keep font-family-specific behavior out of rendering and layout logic; choose bundled fallback resources through data/configuration while preserving the source DXF style semantics.

## DXF 行为变更的覆盖与运行时审查

- 修改 DXF 解析或渲染行为时，先根据实际代码分支整理小型覆盖矩阵。按相关实体类型、线型/样式来源（显式、ByLayer、ByBlock）、块及嵌套块继承、边界输入和视口状态检查分支交互；选择有依据的组合，不要求机械穷举所有组合。
- 测试应检查最终几何、线型站位及降级/缺失资源诊断。已有测试通过只说明被覆盖的场景通过，不能代替对未覆盖实体分支的核查。
- 对逐帧或高频渲染路径，单独检查调用频率，以及视口不变时的 CPU 工作、临时分配和 GPU 缓冲更新；一次性加载测试不能证明稳态开销可接受。
- 需要确认 CAD 显示行为时，以 AutoCAD 为唯一软件对照，并记录核对的 DXF 场景与结果。没有 AutoCAD 对照时，明确标出尚未证实的部分，不以测试通过声称完全一致。

## 位置、形状、尺寸修改的依据

- 任何涉及位置、形状、尺寸的修改，都必须在修改前给出可核查的理论依据，例如 Autodesk 官方 DXF 规范、实体参数语义或数学推导，并结合源文件数据说明修改为什么成立。
- 需要软件行为对照时，只能以 AutoCAD 为准。不得以浩辰 CAD 或其他非 AutoCAD 软件的显示结果作为修改依据或正确性标准。
- 依据不足时，先说明尚未证实的部分并继续查证，不得仅凭视觉效果或经验比例调整几何。测试的预期值同样必须有依据；测试通过不能代替理论依据。
