# ADR 0040: Optimize Vertical Space and Prevent Editor Cramping at Compact Window Sizes

Status: accepted

## Context
At compact window heights—specifically Ghostman's minimum supported window dimensions of `820 × 520` (as well as split-screen / snapped window arrangements)—vertical editing space was severely constrained. Fixed UI chrome, including nested tab headers, multi-line explanatory text banners, redundant subheaders, and an equal 1:1 default row allocation for empty response panes consumed approximately 75% of available vertical height.

As documented in defect QA-045 (issue #143), the critical text editors in the Pre-request and Post-response script tabs (`PreRequestScriptBox` and `PostResponseScriptBox`) were squeezed down to approximately 10–30px high (a barely visible sliver displaying less than one full line of code) upon opening or after executing requests. The Request Body raw editor and Params grid suffered from similar vertical pressure.

Constraints & Architecture:
- **Zero New Dependencies**: Pure WPF .NET 8 with native controls, triggers, and templates. No external layout libraries.
- **Strict MVVM Separation**: Presentation view models (`Ghostman.Presentation`) remain decoupled from WPF controls and dispatchers. View-specific responsiveness resides in `Ghostman.App`.
- **Large & Maximized Screen Balance**: Streamlining compact layout must not compromise visual hierarchy, comfort, or aesthetics on standard (`1200 × 760`) or high-resolution displays.
- **Scroll Integrity & Dual-Layer Syntax Editors**: Body and Script tabs use layered text boxes (`TextBox` overlaid on `TextBlock` with `ColouredTextBehavior`). Layout changes must preserve internal line scrolling, scroll synchronization, and text selection without measuring to infinity.

## Decision

1. **Eliminate Explanatory Text Banners in Favor of Tooltips (`MainWindow.xaml`)**:
   - Removed wrapped multi-line informational banners from `PreRequestScriptTab` and `PostResponseScriptTab`.
   - Replaced with subtle `&#xE946;` (Segoe Fluent Icons / MDL2 info glyph) badges directly in the tab headers (`TabItem.Header`), moving the full explanatory documentation to `ToolTip`.
   - Directly recovered 35–45px of vertical space in both script editors.

2. **Compact Inner Tab Headers & Enforce Editor MinHeight (`MainWindow.xaml`)**:
   - Tightened `ScriptKindTabs` margin (`Margin="0,1,0,0"`) and reduced tab header padding (`Padding="8,3,8,3"`).
   - Enforced strict `MinHeight="80"` on `PreRequestScriptBox` and `PostResponseScriptBox`, ensuring at least 5–6 visible lines of code under all supported resolutions.

3. **Conditional "Query Params" Subheader (`MainWindow.xaml`)**:
   - In the `Params` tab, bound `"Query Params"` (`QueryParamsHeader`) visibility to `Editor.HasPathVariables` using `BooleanToVisibilityConverter`.
   - When no path variables exist, the subheader collapses completely (as the outer tab is already labeled "Params"), recovering ~25px.
   - When path variables are present (`HasPathVariables == true`), section headers for `"Query Params"` and `"Path Params"` appear cleanly as dividers.

4. **Streamline Request Body Toolbar (`MainWindow.xaml`)**:
   - Reduced `Body` tab toolbar margins from `0,4,0,4` to `0,2,0,3`.
   - Enforced `MinHeight="80"` on `RawBodyBox` and `RawBodyColoured`.

5. **Tighten Global Spacing & Dividers (`MainWindow.xaml`)**:
   - Reduced URL bar grid margin from `0,4,0,10` to `0,3,0,6`.
   - Reduced Response header DockPanel margin from `0,14,0,4` to `0,4,0,3`.
   - Redesigned `ResponseSplitter` template to display a subtle 2px visual border/line (`AccentBrush` on hover) while maintaining an invisible 8px hit-testing region.

6. **Adaptive Workspace Response Split Allocation (`MainWindow.xaml.cs`)**:
   - Dynamically adjusted default row allocation in `MainWindow.xaml.cs`:
     - When no response has been received (`HasResponse == false`), workspace row grid distributes `2*` to Request and `1*` to Response, prioritizing request composition.
     - When a response arrives (`HasResponse == true`), workspace grid smoothly transitions to `1*` and `1*` (equal split).
   - Manual user resizing via `GridSplitter` persists to `StackedSplitRatio` / `SideBySideSplitRatio` and permanently overrides adaptive defaults.

7. **ScrollViewer Viewport-Aware Fallback (`MainWindow.xaml`)**:
   - Wrapped outer contents of Request tab items (Params, Headers, Authorization, Body, Scripts) in `ScrollViewer` controls with `VerticalScrollBarVisibility="Auto"` and `HorizontalScrollBarVisibility="Disabled"`.
   - Bound inner editor heights using `Height="{Binding ViewportHeight, RelativeSource={RelativeSource AncestorType=ScrollViewer}}"` and `MinHeight="120"`. This prevents WPF's infinite height measure issue (which would disable inner editor scrollbars), preserving internal editor scrolling during normal display while providing outer container scrolling during extreme display scaling (e.g. 150% DPI on 768p).

## Options Considered

- **Collapsing Empty Response Pane Entirely**:
  *Rejected*: Collapsing to zero or a minimal 24px bar removed visual affordances and caused jarring layout jumps when responses arrived. A 2:1 default split provides ample request editing height while preserving the visible response status bar and tabs.
- **External Docking Framework**:
  *Rejected*: Violates zero-package constraint and introduces excessive binary weight.
- **Pure Dynamic CSS-Style Media Queries**:
  *Rejected*: WPF lacks native media query triggers. Proportional Star grid rows combined with Viewport-aware ScrollViewers achieve responsive behavior natively with minimal overhead.

## Consequences

- **Recovered Space**: 60–100px of vertical space recovered across request composition tabs.
- **Defect QA-045 Resolved**: At minimum window size (`820 × 520`), Pre-request and Post-response script editors display 5–6 full lines of code on launch without touching the splitter. Body editor displays 6–8 lines, and Params grid displays at least 3 full rows.
- **Aesthetic Balance**: Default and maximized layouts maintain clean visual hierarchy without feeling crowded.
- **Zero Package Impact**: 100% native WPF implementation.
