# ADR 0039: Side-by-Side (Horizontal Split) Pane Layout Orientation

Status: accepted

## Context
Ghostman previously arranged the request editor and response viewer exclusively in a vertically stacked layout (request on top, response on the bottom separated by a horizontal splitter). While effective on standard laptop displays, modern wide and ultra-wide desktop monitors offer substantial horizontal screen real estate. On wide displays, vertical scrolling of headers and response JSON occurs while substantial horizontal space remains unused.

Users require the ability to toggle between two distinct layout modes:
1. **Stacked (Vertical Split)**: Request builder on top, Response viewer on the bottom (default).
2. **Side-by-Side (Horizontal Split)**: Request builder on the left, Response viewer on the right.

Constraints & Architecture:
- **Core Decoupling (`Ghostman.Core`)**: Must add layout orientation and split memory to `UiState` without any WPF dependencies. Older schema versions (1–8) without layout configuration must migrate cleanly and default to `Stacked`.
- **Presentation Decoupling (`Ghostman.Presentation`)**: `MainViewModel` must expose layout state, dynamic toggle commands, and picker choices without knowledge of WPF layout controls or dispatchers.
- **Visual Tree Stability**: Switching between layout modes must not recreate or destroy controls. In particular, transparent text overlays (dual-layer syntax editors in Body and Script tabs), scroll positions, tab selection, and in-flight HTTP requests must remain completely uninterrupted during layout toggling.
- **Zero-Package Architecture**: Pure .NET 8 WPF with native controls, commands, and triggers. No external layout libraries (e.g. AvalonDock).

## Decision

1. **Core Data Model & Persistence (`Ghostman.Core`)**:
   - Created `Ghostman.Core.Models.PaneLayout` with constants `Stacked = "Stacked"` and `SideBySide = "SideBySide"`, along with `Normalize(string?)` to safely map any input (including `"Side-by-side"` and unrecognized strings) to valid layout constants.
   - Added `PaneLayout`, `StackedSplitRatio`, and `SideBySideSplitRatio` to `UiState`.
   - Updated `DataMigrations.cs` to bump schema version to 9, defaulting missing layout fields to `"Stacked"`.

2. **Presentation Layer (`Ghostman.Presentation`)**:
   - In `MainViewModel`, exposed:
     - `public string PaneLayout { get; set; }` and `public bool IsSideBySide => PaneLayout == PaneLayout.SideBySide;`.
     - `public RelayCommand TogglePaneLayoutCommand { get; }` to toggle between modes.
     - `public static readonly IReadOnlyList<string> PaneLayouts = ["Stacked", "Side-by-side"];` for UI pickers.
     - Dynamic button metadata: `PaneLayoutToggleTooltip` and `PaneLayoutToggleGlyph` (`\uE740` and `\uE799`).
     - Split ratios: `StackedSplitRatio` and `SideBySideSplitRatio`.
     - `CaptureUiState()` and `RestoreUiState()` to round-trip settings to/from `UiState`.

3. **Workspace View Encapsulation & Dynamic Orientation (`Ghostman.App`)**:
   - Encapsulated the workspace area into three distinct controls in `MainWindow.xaml`:
     - `RequestPane` (Grid row 0 / col 0 containing request bar and editor tabs).
     - `ResponseSplitter` (GridSplitter).
     - `ResponsePane` (DockPanel containing status header, toolbar, and response viewer tabs).
   - In `MainWindow.xaml.cs`, implemented `ApplyPaneLayout(bool isSideBySide)`:
     - **When Stacked**: 3 rows (`Height="*" MinHeight="120"`, `Height="Auto"`, `Height="*" MinHeight="120"`), 1 active column (`Width="*"`). Splitter configured with `ResizeDirection="Rows"`, `Cursor="SizeNS"`, `HorizontalAlignment="Stretch"`, `Height="8"`.
     - **When Side-by-Side**: 1 row (`Height="*"`), 3 columns (`Width="*" MinWidth="360"`, `Width="Auto"`, `Width="*" MinWidth="360"`). Splitter configured with `ResizeDirection="Columns"`, `Cursor="SizeWE"`, `VerticalAlignment="Stretch"`, `Width="8"`.
     - Restores proportional Star widths/heights according to `SideBySideSplitRatio` or `StackedSplitRatio`.
   - Preserves user adjustments on `ResponseSplitter.DragCompleted` by persisting proportional ratios to the ViewModel.
   - Attached `Alt+L` keyboard shortcut binding in `MainWindow.xaml` and window key handling.
   - Added `ToggleLayoutButton` to the top-right toolbar next to `SettingsButton` with Segoe MDL2 icon glyph, tooltip, and accessibility name.
   - Added `PaneLayoutPicker` ComboBox under the **Appearance** category in `SettingsDialog.xaml` using `PaneLayoutConverter` for user-friendly display labels (`"Stacked"` and `"Side-by-side"`).

## Options Considered

- **Separate DataTemplates for Stacked and Side-by-Side**:
  *Rejected*: Swapping templates destroys existing control instances, aborting in-flight requests, wiping dual-layer syntax editor scroll offsets, and causing UI flicker.
- **Pure XAML Style Triggers for Grid Rows/Columns**:
  *Rejected*: In WPF, dragging a `GridSplitter` assigns local values directly to `RowDefinition.Height` or `ColumnDefinition.Width`. In WPF's dependency property precedence system, local values override Style triggers, causing subsequent orientation switches to retain corrupt dimensions. Explicit programmatic reconfiguration in `ApplyPaneLayout` cleanly resets dimensions while respecting user ratios.
- **External Docking Framework (e.g., AvalonDock)**:
  *Rejected*: Violates Ghostman's zero-package architecture rule and introduces significant overhead.

## Trade-offs
- Setting `MinWidth="360"` on both panes in side-by-side mode ensures comfortable editing and response inspection, but requires windows below ~740px width to clip or scroll if dragged below minimum bounds. Ghostman's minimum window size is set to `820 × 520`, ensuring neither pane collapses.
