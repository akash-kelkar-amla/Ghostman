# ADR 0042: AvalonEdit text editor in Ghostman.App and editor abstraction

Status: accepted

## Context
Ghostman's text editing and viewing surfaces previously relied on stock WPF `TextBox` and `RichTextBox` controls:
- **Request body:** A dual-layer overlay hack (ADR 0017) where an editable, transparent `TextBox` sat directly on top of a read-only `RichTextBox` (`RawBodyColoured`), synchronized in lockstep via codebehind scroll handlers (`ColouredTextBehavior.Follow`).
- **Scripts (pre-request and post-response):** The same dual-layer overlay hack (ADR 0035) with `ScriptTextBox` over `PreRequestScriptColoured` / `PostResponseScriptColoured`.
- **Response viewer:** A read-only `RichTextBox` (`ResponseBodyColoured`) using `ColouredTextBehavior` (ADR 0010) for bodies up to 200,000 characters, falling back to a plain `TextBox` (`ResponseBody`) with `TextBoxHighlight` for larger bodies.

ADR 0017 previously rejected a third-party editor control ("no packages without an ADR; this is small"). However, that overlay design reached fundamental limits:
1. Rebuilding `FlowDocument` paragraphs and runs on every keystroke is inefficient.
2. Word wrap cannot be supported because line breaks in `TextBox` and `RichTextBox` drift apart, forcing horizontal scrolling only.
3. A hard cutoff at 200,000 characters was necessary to prevent UI freezing.
4. Scroll synchronization was fragile and required bespoke code in `MainWindow.xaml.cs` and `ParentSettingsDialog.xaml.cs`.
5. Modern editor capabilities (line numbers, code folding, bracket highlighting, and in-editor search) were impossible without custom implementation.

### Relation to ADR 0027
ADR 0027 ("Direction for accounts, cloud sync and cross-platform") planned an Avalonia port to support Linux and macOS, reserving "0042 Avalonia UI and editor control" in its follow-on list. Intermediate feature work (ADRs 0035 through 0041, with duplicated 0039 and 0040 numbers) claimed the numbers up to 0041. ADR 0042 is the next free number on disk.

This ADR adopts 0042 to address the text editor architecture in WPF today while explicitly structuring the abstraction so the future Avalonia port only swaps the WPF view adapter for `AvalonEdit`'s sister library, `AvaloniaEdit` (`Avalonia.AvaloniaEdit`).

## Package Evaluation
- **Package:** `AvalonEdit` (pinned to `6.3.1.120`, author: SharpDevelop / Daniel Grunwald).
- **License:** MIT (permissive, commercial-friendly).
- **Dependencies:** None (zero external NuGet dependencies; targets .NET 6/7/8 and .NET Framework natively).
- **Placement:** Referenced in `src/Ghostman.App` ONLY. `Ghostman.Core` and `Ghostman.Presentation` remain 100% package-free and WPF-free.

## Decision

1. **Editor Surfaces to Migrate:**
   The multi-line editor and viewer surfaces are migrated to AvalonEdit `TextEditor`:
   - Request Raw Body editor (`RawBodyBox` in `MainWindow.xaml`).
   - Pre-request script editor (`PreRequestScriptBox` in `MainWindow.xaml` and `ParentPreRequestBox` in `ParentSettingsDialog.xaml`).
   - Post-response script editor (`PostResponseScriptBox` in `MainWindow.xaml` and `ParentPostResponseBox` in `ParentSettingsDialog.xaml`).
   - Response body viewer (`ResponseBodyEditor` in `MainWindow.xaml`, replacing both `ResponseBodyColoured` and `ResponseBody`).

2. **Single-Line Fields Remain TextBoxes:**
   Single-line fields—specifically the URL bar (`UrlBox`), Authorization inputs (`AuthEditor.xaml`), and DataGrid editing cells (`VariableTextColumn.cs`)—stay `VariableTextBox` (TextBox). Multi-line code editor controls are ill-suited for single-line inputs and data grid cell templates.

3. **Core and Presentation Stay the Single Source of Highlighting:**
   AvalonEdit's built-in `.xshd` syntax definition XML files are deliberately NOT used. Using `.xshd` would duplicate tokenization logic and fork the styling from Core.
   Instead, `Ghostman.Core.Http.BodyHighlighter`, `JsonHighlighter`, and `Ghostman.Core.Scripting.ScriptSyntax` along with `Ghostman.ViewModels.ColouredText` and `TextSpan` remain the authoritative source of syntax spans.
   In `Ghostman.App`, a single adapter (`SpanColorizer : DocumentColorizingTransformer`) paints AvalonEdit document lines based on the `ColouredText` tokens and maps token kinds to theme brushes (`JsonKeyBrush`, `JsonStringBrush`, `VariableBrush`, `MissingVariableBrush`, etc.).

4. **Dynamic Theming:**
   `SpanColorizer` dynamically resolves palette brushes from the active application theme resources (`Themes/Light.xaml` and `Themes/Dark.xaml`). ThemeManager switching immediately triggers editor redraws with zero editor-specific code in ThemeManager.

5. **Two-Way Text Binding:**
   Because AvalonEdit's `Text` property is a plain CLR property rather than a DependencyProperty, a unified attached behavior (`AvalonEditBehavior.Text`) provides two-way binding with `UpdateSourceTrigger=PropertyChanged`, caret preservation during external updates, and prompt dirty tracking for tab state (`IsDirty`).

6. **Autocomplete and Completion:**
   Variable completion (`{{...}}`) in request bodies and script completion (`gm.*` / variables) in scripts utilize AvalonEdit's native `CompletionWindow`, fed directly by existing Core completion logic (`VariableScanner` / `VariablesViewModel` and `ScriptCompletion`).

7. **Free Features Enabled:**
   - Line numbers (`ShowLineNumbers="True"`).
   - Code folding: Fast brace/tag folding strategy for JSON and XML based on document line parsing.
   - Search panel: Built-in `SearchPanel.Install(editor)` wired to Ctrl+F.
   - Bracket highlighting for matching `{}` and `[]`.
   - Word wrap configurable (`WordWrap="True"` where appropriate).

8. **Retirement of Dead Code:**
   - Remove `ColouredTextBehavior.cs` (269 lines).
   - Remove dual-layer RichTextBox copies (`RawBodyColoured`, `PreRequestScriptColoured`, `PostResponseScriptColoured`, `ParentPreRequestColoured`, `ParentPostResponseColoured`, `ResponseBodyColoured`).
   - Remove scroll-following code in `MainWindow.xaml.cs` and `ParentSettingsDialog.xaml.cs`.
   - Keep `ScrollBehavior.cs` (used by `ResponseTree` `TreeView`).

9. **Avalonia Port Path:**
   When porting to Avalonia (ADR 0027), `Avalonia.AvaloniaEdit` provides the identical `DocumentColorizingTransformer`, `CompletionWindow`, `FoldingManager`, and document model. The Core highlighters and Presentation view models remain unchanged; only the WPF `SpanColorizer` and attached behaviors are swapped for their Avalonia equivalents.

## Consequences
- Single unified editor control across all multi-line text surfaces; eliminates the dual-layer overlay hack and scroll drift.
- Large responses (including 5 MB+ JSON) render and scroll smoothly due to AvalonEdit's line virtualization.
- Word wrap is fully supported without line drifting.
- Small net reduction in lines of code across `Ghostman.App`.
