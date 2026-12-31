---
name: fix-issue
description: "Use when asked to fix a reported defect, issue, or failing test in CADViewerControl, from reproduction through a focused fix and verification."
---

# Fix an Issue

Use this skill when the user asks to implement a fix for a concrete failure or unexpected behavior in this repository. Follow the repository's `AGENTS.md` and any applicable domain skill. A request for explanation or investigation without a requested code change does not authorize implementation.

## Workflow

1. **Understand the report.** Extract the observed behavior, expected behavior, reproduction details, and acceptance conditions. Inspect the current worktree before editing. Preserve unrelated user changes. Resolve missing details from source, tests, and project documentation when possible. Ask only when an unresolved detail changes the fix materially.
2. **Reproduce and trace.** Inspect relevant tests, code paths, and inputs. Use GitNexus graph queries for relevant flows and dependencies. Before editing code, run the required impact analysis from `AGENTS.md`. Report callers, processes, and risk. Treat `UNKNOWN` as unresolved and confirm references with text search. Warn the user about HIGH or CRITICAL risk before editing.
3. **Apply domain checks.** For DXF parsing or rendering behavior, follow the coverage and runtime review requirements in `AGENTS.md`. Read `.agents/skills/dxf-visual-behavior/SKILL.md` whenever the defect involves DXF parsing or display behavior (including visual styles, entity edges, occlusion, and draw order). Before changing position, shape, or size, establish the required specification, entity-semantics, or mathematical basis and check it against source data. Use AutoCAD as the software reference when display behavior needs confirmation, and state clearly when that comparison was not performed.
4. **Fix the root cause.** Make the smallest coherent change that satisfies the report. When the root cause is in DXF/DWG parsing, entity modeling, or serialization inside the `ACadSharp` submodule, fix it directly in `ACadSharp` instead of adding raw-file side-channel scans or workarounds in `CADViewerControl`. Add or update a regression test when the issue can be represented reliably in tests. Verify the relevant output, diagnostics, or runtime behavior, and explain when a test cannot cover the reported case.
5. **Validate the change.** Run focused tests first, then broader checks appropriate to the change and available environment. Inspect the final diff for scope, unintended behavior, and whitespace errors. Do not describe untested behavior as verified or claim full AutoCAD parity from tests alone.
6. **Report the result.** Use the five sections below. Keep the report concise while answering each item. Separate changes made for the current task from unrelated changes already present in the worktree. Do not commit, push, close an issue, or perform other external actions unless the user requests them.

   1. **改动内容**. Explain what was added, modified, or removed. Give exact `path:line` references for modified existing files and paths for new files. For deleted or moved files, give the original path. Explain when a line reference is unavailable. Clearly separate current-task edits from pre-existing uncommitted worktree changes. List `ACadSharp` submodule edits separately from main-repository edits (and when asked to commit, commit inside `ACadSharp` before updating the submodule pointer in the main repository).
   2. **行为变化**. Describe observable behavior before and after the change. If the task only changes workflow instructions, internal tools, or documentation, state explicitly that product runtime behavior is unchanged.
   3. **影响面**. Address configuration and environment variables, API and CLI, UI / Web / Desktop, reports and notifications, and irreversible or remote operations. For each area, identify the affected component or scenario, or state that it is unaffected. Do not describe local code changes as deployed or released.
   4. **验证情况**. List commands and tests actually run, their coverage, and results. State checks that were not run or did not pass, with the reason. Do not present planned checks as completed.
   5. **未验证项与当前状态**. List remaining uncertainty and untested environments. State the actual code, commit, deployment, and remote-ticket status. For remote operations, distinguish read-only access from writes and confirm read-back after any write.

## Completion Standard

The issue is complete when the reported case has a regression test or other reproducible verification, the focused fix passes its relevant validation, and the final report distinguishes verified results from open questions. If the failure cannot be reproduced or a required environment is unavailable, report the evidence and complete any independent investigation or tests without presenting the issue as fixed.
