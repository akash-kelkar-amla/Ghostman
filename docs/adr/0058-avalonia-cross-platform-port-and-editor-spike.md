# ADR 0058: Avalonia Cross-Platform Port and Editor Spike

Status: accepted (2026-11-21; plan Phase 5, step 5.1)

## Context
ADR 0027 ("Direction for accounts, cloud sync and cross-platform") established that Ghostman will expand from Windows-only to macOS and Linux desktop via an Avalonia port, ultimately retiring WPF at feature parity.

In preparation for this port:
1. **Phase 1 (ADR 0032)** extracted all ViewModels, commands, and presentation state out of WPF into the portable `Ghostman.Presentation` library (`net10.0`, no WPF or other UI references; its one package is `CommunityToolkit.Mvvm`, ADR 0045).
2. **Phase 4 (ADRs 0054–0057)** completed personal cloud sync, scopes, zero-knowledge secret isolation, onboarding, conflicts, and credential leak scanning in Core and Presentation.
3. **Editor Abstraction (ADR 0042)** unified multi-line editing under AvalonEdit in WPF by establishing an architecture where Core and Presentation (`ColouredText`, `TextSpan`, `JsonHighlighter`, `ScriptSyntax`) serve as the single source of truth for syntax tokens, while a view-level transformer (`SpanColorizer`) renders the tokens onto the editor document.

Step 5.1 is the Phase 5 spike:
- Evaluate `Avalonia.AvaloniaEdit` for macOS/Linux/Windows cross-platform editing parity.
- Prototype `VariableTextBox` (single-line with `{{variables}}` highlight and autocomplete popup) in Avalonia.
- Establish `Ghostman.Desktop` as the Avalonia front-end project.

---

## Package Evaluation

1. **`Avalonia` (11.3.x)**:
   - **License**: MIT.
   - **Maturity**: Production-ready, industry standard for cross-platform .NET desktop apps.
   - **Platforms**: Windows (Win32), macOS (Metal/Skia), Linux (X11/Wayland).

2. **`Avalonia.AvaloniaEdit` (11.4.x)**:
   - **License**: MIT.
   - **Author**: Official Avalonia team port of SharpDevelop's AvalonEdit.
   - **Architecture Parity**: Shares the identical document model (`TextDocument`), rendering pipeline (`DocumentColorizingTransformer`, `IBackgroundRenderer`), folding infrastructure (`FoldingManager`), search panel (`SearchPanel`), and code completion (`CompletionWindow`).
   - **Dependencies**: Depends only on Avalonia core.

3. **Placement**:
   - `Avalonia` and `Avalonia.AvaloniaEdit` are referenced **ONLY** in `src/Ghostman.Desktop/Ghostman.Desktop.csproj`.
   - `Ghostman.Core` and `Ghostman.Presentation` gain no package and stay platform-agnostic (their existing packages, Jint per ADR 0035 and CommunityToolkit.Mvvm per ADR 0045, are pure managed code).
   - `Avalonia.Fonts.Inter` (11.3.23, MIT) is also referenced by `Ghostman.Desktop`, for the Fluent theme's default font on every OS.
   - Tests: `tests/Ghostman.Desktop.Tests` uses `Avalonia.Headless.XUnit` and `Avalonia.Skia` (11.3.23, MIT) to run the controls without a window, on any OS.

---

## Decision

### 1. New Front-End Project: `Ghostman.Desktop`
Create `src/Ghostman.Desktop/Ghostman.Desktop.csproj`:
- Targets `net10.0`.
- References `Ghostman.Core` and `Ghostman.Presentation`.
- Includes `Avalonia`, `Avalonia.Desktop`, `Avalonia.Themes.Fluent`, `Avalonia.Fonts.Inter` (all 11.3.23) and `Avalonia.AvaloniaEdit` (11.4.1, which needs Avalonia 11.0 or later).
- **Why 11.3 and not 11.2:** every Avalonia 11.2 release, up to 11.2.8, pulls in `Tmds.DBus.Protocol` 0.20.0, which has a high-severity advisory (GHSA-xrw6-gwf8-vvr9: a malicious D-Bus peer can spoof signals and exhaust file descriptors on Linux; fixed in 0.21.3). Avalonia 11.3.23 depends on 0.21.3. The vulnerability warnings (NU1900/NU1903) stay on; they are not suppressed.
- Avalonia 12 exists but is a major version and AvaloniaEdit 11.x targets 11; moving to 12 is a separate decision when 5.2 needs it.
- Coexists alongside `src/Ghostman.App` (WPF) until Phase 5 achieves full parity across all QA charter workflows.

### 2. Multi-Line Code Editor: `CodeEditor`
Implement `Ghostman.Desktop.Views.CodeEditor` extending `Avalonia.AvaloniaEdit.TextEditor`:
- **Syntax Highlighting**: Port `SpanColorizer` to Avalonia (`Avalonia.AvaloniaEdit.Rendering.DocumentColorizingTransformer`). It maps tokens from `Ghostman.ViewModels.ColouredText` directly to Avalonia theme brushes.
- **Line Numbers**: Native line number margin (`ShowLineNumbers="True"`).
- **Brace Matching**: `BracketHighlightRenderer` implementing `IBackgroundRenderer`.
- **Code Folding**: `JsonXmlFoldingStrategy` installing into `FoldingManager`.
- **Search Panel**: Native `SearchPanel.Install(editor)` bound to Ctrl+F (Cmd+F on macOS).
- **Two-Way Binding**: `CodeEditor.TextBinding` (two-way), `ColouredText` and `HighlightSpan` styled properties synchronise with the view model.
- **Variable & Script Autocomplete**: Avalonia `CompletionWindow` hooked into `VariablesViewModel` (built in the spike). `ScriptCompletion` (`gm.` members) is wired the same way with the script editors in step 5.3.

### 3. Single-Line Variable Field: `VariableTextBox`
Single-line fields (URL bar, auth headers, query parameters, data grid cells) require `{{variable}}` highlighting and dropdown suggestions.
In Avalonia:
- Implement `Ghostman.Desktop.Views.VariableTextBox` extending `Avalonia.Controls.TextBox`.
- Uses a templated overlay or custom text renderer to paint `{{var}}` in color (green for defined variables, red for undefined/missing) while maintaining standard editing, selection, and clipboard operations.
- Dropdown autocomplete popup directly beneath the caret using Avalonia's `Popup` control (placed below the box from its left edge, offset to the caret's x).

### 4. Shared Presentation Contract
All user-facing logic remains in `Ghostman.Presentation`:
- Variable resolution, scanning, and completions (`VariableScanner`, `VariablesViewModel`).
- Syntax token generation (`ColouredText`).
- Dirty tracking, tabs, collections, requests, responses, and sync states.

Neither Core nor Presentation requires modifications to support Avalonia.

---

## Invariants

1. **Package Isolation**: `Ghostman.Core` and `Ghostman.Presentation` must never reference Avalonia, WPF, or third-party UI packages.
2. **Shared Highlighting Engine**: Syntax tokenization is never duplicated in `.xshd` XML files; `Ghostman.Core` highlighters remain the single source of truth across all platforms.
3. **No Regressions on WPF**: Development on `Ghostman.Desktop` must not touch or break `Ghostman.App`.

---

## Consequences
- The spike answers its question: `Avalonia.AvaloniaEdit` has the same document model and extension points as WPF's `AvalonEdit` (colorizing transformer, background renderer, folding, search panel, completion window), so the shared tokenisers port unchanged and no other editor package is needed. Step 5.2 can proceed.
- macOS and Linux developers can run the spike's demo window; the full app follows with steps 5.2 and 5.3.
- The single-line `VariableTextBox` keeps the layered approach of WPF (ADR 0019): the box's own text is transparent and a coloured `TextBlock` overlay inside its template paints it. The overlay stays aligned while typing, moving the caret and scrolling a long URL (checked in the real window); selected text is drawn by the box itself in the theme's selection colours.
- Lessons for every Avalonia control in steps 5.2 and 5.3 (each one cost a broken window that headless tests did not catch):
  1. A subclass of a templated control (`TextBox`, `TextEditor`) must override `StyleKeyOverride` to return the base type, or it gets no template and draws nothing.
  2. A `Popup` created in code must be added to the owner's `LogicalChildren`, or it gets no styles or theme resources.
  3. Theme brushes live in `ThemeDictionaries`: look them up with the theme variant (`TryFindResource(key, theme, out …)`), and re-apply them when `ActualThemeVariant` changes; brushes copied into runs or properties do not follow a theme switch by themselves.
  4. Tests must show the window (`window.Show()` under `Avalonia.Headless`) and assert on what is drawn; tests that only construct controls passed while the real window was blank.

## Verification (2026-11-23)
- `tests/Ghostman.Desktop.Tests`: 43 headless tests pass: colouring, brace matching, folding, variable completion, package isolation (Core and Presentation reference no Avalonia or WPF assembly), and the shown window (templates applied, text painted, theme switch repaints, suggestion list styled and placed at the caret, commit closes it, selected text visible). The full `dotnet test` passes.
- Real window on Windows 11 (`dotnet run --project src/Ghostman.Desktop`), driven through UI Automation and screenshots: URL and token boxes colour known variables and the undefined one red; typing `{{us` lists `userId` under the caret and Enter inserts `{{userId}}`; the body editor shows coloured JSON, line numbers, folding and brace matching, and `{{to` + Enter inserts `{{token}}`; the script tab is coloured; light / dark toggle repaints everything; the caret and long-URL scrolling stay aligned with the overlay.
- The first real run found four defects the original 37 tests missed (blank boxes and editor, popup unstyled and misplaced, popup reopening after a commit, invisible selected text). All four are fixed, each with a test that failed first.
- Desktop tests are added to the three-OS CI job (`.github/workflows/ci.yml`); CI is out of Actions minutes until 1 Dec 2026, so they have run locally only.
- Not checked: macOS and Linux (no machine available; the CI job will cover the headless tests there), the Ctrl+F search panel by hand, and screen-reader names (the editor exposes no UI Automation element by its name yet; step 5.4 owns the cross-platform driver).
