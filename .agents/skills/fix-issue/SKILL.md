---
name: fix-issue
description: "Use when asked to fix a reported defect, issue, or failing test in CADViewerControl, from reproduction through a focused fix and verification."
---

# Fix an Issue

Use this skill when the user asks to implement a fix for a concrete failure or unexpected behavior in this repository. Follow the repository's `AGENTS.md` and any applicable domain skill. A request for explanation or investigation without a requested code change does not authorize implementation.

## Workflow

1. **Understand the report.** Extract the observed behavior, expected behavior, reproduction details, and acceptance conditions. Inspect the current worktree before editing. Preserve unrelated user changes. Resolve missing details from source, tests, and project documentation when possible. Ask only when an unresolved detail changes the fix materially.
2. **Reproduce and trace.** Inspect relevant tests, code paths, and inputs. Use GitNexus graph queries for relevant flows and dependencies. Before editing code, run the required impact analysis from `AGENTS.md`. Report callers, processes, and risk. Treat `UNKNOWN` as unresolved and confirm references with text search. Warn the user about HIGH or CRITICAL risk before editing.
3. **Apply domain checks.** For DXF parsing or rendering behavior, follow the coverage and runtime review requirements in `AGENTS.md`. Read `.claude/skills/dxf-visual-behavior/SKILL.md` when the issue concerns visual styles, entity edges, occlusion, or draw order. Before changing position, shape, or size, establish the required specification, entity-semantics, or mathematical basis and check it against source data. Use AutoCAD as the software reference when display behavior needs confirmation, and state clearly when that comparison was not performed.
4. **Fix the root cause.** Make the smallest coherent change that satisfies the report. Add or update a regression test when the issue can be represented reliably in tests. Verify the relevant output, diagnostics, or runtime behavior, and explain when a test cannot cover the reported case.
5. **Validate the change.** Run focused tests first, then broader checks appropriate to the change and available environment. Inspect the final diff for scope, unintended behavior, and whitespace errors. Do not describe untested behavior as verified or claim full AutoCAD parity from tests alone.
6. **Report the result.** Summarize the root cause, changed files, impact findings, validation commands and outcomes, and remaining uncertainty or untested conditions. Do not commit, push, close an issue, or perform other external actions unless the user requests them.

## Completion Standard

The issue is complete when the reported case has a regression test or other reproducible verification, the focused fix passes its relevant validation, and the final report distinguishes verified results from open questions. If the failure cannot be reproduced or a required environment is unavailable, report the evidence and complete any independent investigation or tests without presenting the issue as fixed.
