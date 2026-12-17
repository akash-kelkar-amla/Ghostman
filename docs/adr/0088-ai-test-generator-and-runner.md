# ADR 0088: AI Test Generator and Runner

Status: accepted (2026-12-17)

## Context

Ghostman already supports:
- Single-request AI test generation from a live response (`GeminiClient.GenerateTestsAsync`, ADR 0069).
- Sequential collection and folder test execution (`CollectionRunner`, `CollectionRunnerViewModel`).
- Hierarchical AI documentation generation and viewing (`DocumentationGenerator`, `DocumentationViewModel`, ADR 0087).

Users need a cohesive workflow to **generate** `gm.test(...)` / `gm.expect(...)` post-response test suites with AI across a request, folder, or collection (even before a live response exists, or using saved responses when available), **append** non-duplicate tests when tests already exist, and **run** those tests with immediate visibility of results.

## Decision

1. **Core AI Test Generation (`GeminiClient.GenerateRequestTestsAsync` & `TestSuiteGenerator`)**:
   - `GeminiClient.GenerateRequestTestsAsync` accepts a `RequestDef`, an optional `ResponseResult?` (saved or live), optional user `instructions`, and `includeExistingTestsToAvoid` (default `true`), redacting sensitive headers (`SensitiveHeaderNames`) and secrets (`TokenScanner.Redact`, ADR 0083). Existing `GenerateTestsAsync` delegates to it.
   - Prompts specify Ghostman's exact script runtime API (`gm.response.code`, `gm.response.status` text, `gm.response.responseTime`, `gm.response.headers.get(name)`, `gm.response.text()`, `gm.response.json()`, and `gm.response.to.have.*` / `gm.expect(...)`), and when `includeExistingTestsToAvoid` is enabled with non-empty `PostResponseScript`, instruct the model to generate only new, distinct assertions without duplicating existing tests.
   - `TestSuiteGenerator` in `Ghostman.Core.Ai` orchestrates batch generation for a collection, folder, or selected request list with:
     - `TestGenerationMode`: `MissingOnly`, `AppendToExisting`, and `RegenerateAll`.
     - `IProgress<TestGenerationProgress>` reporting and `CancellationToken` support.
     - Partial-success resilience (already-generated scripts are kept if a later request fails).

2. **Presentation & Desktop UI (`AiTestRunnerViewModel`, `AiTestRunnerView`, Request Post-response & Response Status)**:
   - `RequestEditorViewModel` adds `TestInstructions`, `IsGeneratingTests`, `TestsErrorMessage`, and `GenerateTestsCommand` / `CancelGenerateTestsCommand`, surfaced in the **Scripts → Post-response** tab of `RequestWorkspaceView.axaml` with an indeterminate progress bar (`RequestTestsProgressPanel`). Re-clicking **Generate** appends newly generated tests to existing `PostResponseScript` rather than overwriting.
   - `AiTestRunnerViewModel` (`TabKind.AiTestRunner`, title `Tests: <TargetName>`) combines `TestSuiteGenerator` (defaulting to `TestGenerationMode.AppendToExisting`) with `CollectionRunner` execution:
     - Request checklist with test-presence indicator, mode selector, instructions box, **Generate**, **Run**, **Generate & Run**, and **Cancel** buttons, plus indeterminate/determinate progress (`AiTestProgressPanel`).
     - Live pass/fail summary, step results (`RunnerStepViewModel`), assertion details, console/response inspection, and an inline Post-response script editor for the selected request.
   - UI labels omit `"AI"` text and indicate AI-powered generation actions with `AiIcon`, matching the Documentation UI (ADR 0087).
   - Exposed in the Collections sidebar context menu (`SidebarView.axaml.cs`) for Collections and Folders (**Test generator & runner...**) and Requests (**Generate tests**).
   - `ResponseViewModel` exposes `TestSummaryText` (`Tests: X/Y passed`), `AllTestsPassed`, and `HasFailedTests`, rendered as a clickable `TestSummaryBadgeButton` in the Response status bar that jumps to the **Test Results** tab.
   - `CodeEditor` wires `ScriptCompletion.Suggest` via `EnableScriptCompletion` (auto-triggering on input and `Ctrl+Space`) on `PreRequestScriptBox`, `PostResponseScriptBox`, `ParentPreRequestBox`, and `ParentPostResponseBox`.

## Invariants
1. **No new NuGet packages**: Uses `HttpClient` and `System.Text.Json` only (ADR 0069).
2. **Secret protection**: All prompts pass through `SensitiveHeaderNames` redaction and `TokenScanner.Redact` (ADR 0083).
3. **Reuse over duplication**: Execution, progress marshalling, and step result models reuse `CollectionRunner`, `CollectionRunnerViewModel.SyncOrDirectProgress<T>`, and `RunnerStepViewModel`.

## How it is verified
- `Ghostman.Core.Tests`: `AiTestGeneratorTests` (redaction, exact `gm.response.code`/`responseTime`/`headers.get` prompt, optional saved response, `MissingOnly` / `AppendToExisting` / `RegenerateAll`, partial-success resilience, cancellation).
- `Ghostman.Presentation.Tests`: `AiTestRunnerViewModelTests` (`RequestEditorViewModel` append-on-regenerate, `AiTestRunnerViewModel` generate & run, missing API key handling, `CollectionsViewModel` event wiring).
- `Ghostman.Desktop.Tests`: `AiTestRunnerViewTests` (sidebar context menus, `AiTestRunnerView` tab opening, `PostResponseScriptTab` controls, `TestSummaryBadgeButton` navigation, `CodeEditor` `ScriptCompletion` suggestions).
