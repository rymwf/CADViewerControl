<!-- gitnexus:start -->
# GitNexus — Code Intelligence

This project is indexed by GitNexus as **CADViewerControl** (1075 symbols, 3025 relationships, 92 execution flows).

> Index stale? Run `node .gitnexus/run.cjs analyze --index-only` from the project root — it auto-selects an available runner. No `.gitnexus/run.cjs` yet? Bootstrap with `npx`, `bunx`, or `pnpm dlx` — e.g. `bunx gitnexus@latest analyze` (npm 11 npx crash; #1939).

## Always Do

- **MUST run impact before editing.** Use `impact({target: "symbolName", direction: "upstream"})` or `node .gitnexus/run.cjs impact "symbolName" --direction upstream --repo .`; report callers, processes, and risk. Never substitute grep for graph analysis.
- **MUST analyze graph changes before committing.** Use `detect_changes({scope: "all"})` (MCP) or `node .gitnexus/run.cjs detect-changes --scope all --repo .` (CLI fallback). `partial: true` or `truncated: true` is not a clean check — a zero means unseen, not unaffected; re-run it. For regression review: `detect_changes({scope: "compare", base_ref: "master"})` or `node .gitnexus/run.cjs detect-changes --scope compare --base-ref "master" --repo .`.
- MUST warn on HIGH/CRITICAL `risk` pre-edit; never use `riskSharedAxes` to waive a HIGH/CRITICAL `risk` warning. Compare File/symbol: MCP File omits axes; Graph-RAG expands File.
- **MUST treat `risk: UNKNOWN` as unresolved, not as low.** An empty caller set is not evidence the symbol is unused — it can also mean the callers are not resolvable by the index (plain-object property access, dynamic dispatch, cross-language calls). `impact` pairs `UNKNOWN` with a `riskNote` saying so. Confirm with a text search before treating the symbol as safe to change or delete; do not proceed on the strength of a zero.
- **MUST use `query({search_query: "concept"})` for concepts/flows, `context({name: "symbolName"})` for a named symbol, or `impact` for blast radius, on read-only callers, dependencies, imports, or execution flow.** Graph first; text search only for empty/`UNKNOWN`/literals.
- For security review, `explain({target: "fileOrSymbol"})` lists taint findings (source→sink flows; needs `analyze --pdg`).

## Never Do

- NEVER edit a function, class, or method before MCP/CLI impact analysis.
- NEVER ignore HIGH or CRITICAL risk warnings from impact analysis, and never read `UNKNOWN` as an all-clear — it means the walk could not answer, which is the one verdict that requires confirming by other means.
- NEVER rename symbols with find-and-replace — use `rename` which understands the call graph.
- NEVER commit before MCP/CLI graph change analysis.

## Resources

| Resource | Use for |
| --- | --- |
| `gitnexus://repo/CADViewerControl/context` | Codebase overview, check index freshness |
| `gitnexus://repo/CADViewerControl/clusters` | All functional areas |
| `gitnexus://repo/CADViewerControl/processes` | All execution flows |
| `gitnexus://repo/CADViewerControl/process/{name}` | Step-by-step execution trace |

## GitNexus task routing

| Task | Start with |
| --- | --- |
| Understand architecture or execution flow | `query({search_query: "concept", repo: "CADViewerControl"})`, then inspect `context` or the matching process resource. |
| Check change impact | `impact({target: "symbolName", direction: "upstream", repo: "CADViewerControl"})`. |
| Trace a bug | `query`, `context`, or `trace` for the relevant concept and symbols. |
| Rename a symbol | Run impact first, then use GitNexus `rename` and review its proposed edits. |
| Check graph changes before commit | Run `detect_changes({scope: "all", repo: "CADViewerControl"})`. |
| Manage the local index | Use `node .gitnexus/run.cjs status`, `analyze`, `clean`, or `wiki` from the project root. |

<!-- gitnexus:end -->

## 修复任务技能入口

- 处理用户要求修复的具体缺陷、失败测试或行为回归时，必须在源码探索前读取 `.agents/skills/fix-issue/SKILL.md`。不要求用户点名技能。
- 缺陷涉及 DXF 解析或显示行为时，还必须读取 `.agents/skills/dxf-visual-behavior/SKILL.md`，并遵循其中的 AutoCAD 对照、覆盖和验证要求。
- 用户只要求解释或调查且未授权代码修改时，不把请求扩展为实现任务。

## Viewer architecture

- CADViewerControl is a general-purpose viewer. Implement font support against file formats and data, not individual font families. Keep font-family-specific behavior out of rendering and layout logic; choose bundled fallback resources through data/configuration while preserving the source DXF style semantics.

## DXF 行为变更的覆盖与运行时审查

- 修改 DXF 解析或渲染行为时，先根据实际代码分支整理小型覆盖矩阵。按相关实体类型、线型/样式来源（显式、ByLayer、ByBlock）、块及嵌套块继承、边界输入和视口状态检查分支交互；选择有依据的组合，不要求机械穷举所有组合。
- 测试应检查最终几何、线型站位及降级/缺失资源诊断。已有测试通过只说明被覆盖的场景通过，不能代替对未覆盖实体分支的核查。
- 对逐帧或高频渲染路径，单独检查调用频率，以及视口不变时的 CPU 工作、临时分配和 GPU 缓冲更新；一次性加载测试不能证明稳态开销可接受。
- 需要确认 CAD 显示行为时，以 AutoCAD 为唯一软件对照，并记录核对的 DXF 场景与结果。没有 AutoCAD 对照时，明确标出尚未证实的行为，不以测试通过声称完全一致。

## 位置、形状、尺寸修改的依据

- 任何涉及位置、形状、尺寸的修改，都必须在修改前给出可核查的理论依据，例如 Autodesk 官方 DXF 规范、实体参数语义或数学推导，并结合源文件数据说明修改为什么成立。
- 需要软件行为对照时，只能以 AutoCAD 为准。不得以浩辰 CAD 或其他非 AutoCAD 软件的显示结果作为修改依据或正确性标准。
- 依据不足时，先说明尚未证实的部分并继续查证，不得仅凭视觉效果或经验比例调整几何。测试的预期值同样必须有依据；测试通过不能代替理论依据。
