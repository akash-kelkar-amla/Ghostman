# ADR 0018: QA engineer agent and test bed

Status: accepted

## Context
Unit tests and a few off-screen window tests cover logic, not what a person sees and does: focus and keyboard use, persistence across restarts, themes, odd inputs, several tabs at once, and how Ghostman compares with Postman. We want a repeatable, thorough pass that reports defects in a form a developer can act on.

## Decision
- **A project agent** `.claude/agents/qa-engineer.md` (a senior API-client QA persona) that reads the README, handover, ADRs and the charter, tests the real window against Postman's behaviour, and writes a report. It tests and reports only; it never edits source and never touches the user's data.
- **`qa/CHARTER.md`** lists, per area, what Ghostman does today and what to verify against Postman, how findings are classified (Defect / Deviation / Gap) and the severity scale, and the known gaps. It is updated when a feature ships.
- **`qa/REPORT_TEMPLATE.md`**: summary and verdict, coverage matrix, issues (`QA-001` ...: steps, expected, actual, Postman baseline, frequency, evidence), full test log including passes, known gaps, retest of earlier reports, artifact index; plus `issues.csv`. Reports go to `qa/reports/<run>/` (git-ignored; artifacts are screenshots, server logs, data files).
- **Test bed in `qa/tools/`:** `echo-server.ps1` (local HTTP server with status/delay/redirect/auth/large/binary/cookie endpoints that logs exactly what it received) and `ui.ps1` (UI Automation helpers: start the app, find controls, type real keys, screenshot, dump the control tree).
- **Two small seams in the app so this is safe and reliable:** `GHOSTMAN_DATA` (file path) overrides where `JsonAppDataStore.DefaultPath` points, so a run never uses `%APPDATA%\Ghostman`; and the controls a tester needs have `x:Name` (= AutomationId), guarded by a test (`AutomationIdTests`).
- **Issues are filed directly on GitHub** at the end of a run (`qa/tools/issues.ps1`, `gh` CLI), unless the caller says "draft only": title `QA-007: ...`, labels `qa`, `severity: S1..S4`, `bug` / `deviation` / `gap`, `area: ...`; the body carries steps, expected, actual, Postman baseline and evidence. It looks for an existing `qa` issue first and comments on / reopens it instead of duplicating; all confirmed known gaps go in one checklist issue. Screenshots and logs are pushed to a separate branch `qa-artifacts/<run>` (from a throw-away repo, never the checkout or `main`) so the issue can embed them. Screenshots capture only the app window (`PrintWindow`), never the desktop, because they are published.
- **Tests run one at a time** (`DisableTestParallelization`): WPF's XAML parsing caches are not safe when several test threads load windows at once, which made the suite fail intermittently with `The given key 'Orientation' was not present in the dictionary`. Costs about 6 s on a 20 s suite.

## Options considered
- Only scripted UI tests in the xUnit project: rejected as the main tool - slow to write for exploratory and visual checks; the agent can still read them for coverage.
- Redirecting the data file by changing `APPDATA`: does not work (`Environment.SpecialFolder.ApplicationData` ignores the variable), hence the explicit override.
- Backing up and restoring the user's `data.json` around a run: rejected, a crash would leave the user's data replaced.

## Trade-offs
- Filing issues is outward-facing: it creates issues, labels and an artifacts branch in the repository. The agent never closes or edits issues it did not create, and "draft only" avoids all of it.
- Artifact branches accumulate (one per run); delete old `qa-artifacts/*` branches when the issues are closed.
- UI Automation and `SendKeys` need an interactive desktop and the app window in front; a run cannot share the screen with other work.
- The charter's Postman baseline is maintained by hand and by the agent checking Postman's docs; it can drift from newer Postman releases.
- Only one Ghostman may be running when the agent builds (the build locks the output); it stops and asks instead of killing a window it did not start.
