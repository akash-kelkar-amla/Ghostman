# ADR 0041: Environment Quick-Look / Variable Peek Popup

Status: accepted

## Context
Inspecting active variable values in Ghostman previously required clicking the gear icon next to the Environment selector to open the modal `EnvironmentDialog` (and subdialogs like `VariablesDialog`). While functional, modal dialogs block the entire workspace and interrupt the developer's editing and testing flow.

As established in **ADR 0024** (Variable Scopes):
- Precedence order: **Active Environment** > **Collection Variables** (for the collection of the active tab's stored request) > **Globals**.
- Unsaved and history tabs operate with no collection scope.
- Variables can be flagged as secrets (`Secret == true`), requiring screen masking.

Developers need an immediate, non-modal peek flyout—accessible via an "Eye" icon next to the environment selector in the sidebar—to inspect all resolved variables in their respective scopes without leaving the request editor.

## Decision

1. **Presentation Snapshot Layer (`VariablesViewModel.cs`)**:
   - Exposed structured snapshot properties for direct UI binding:
     - `ActiveEnvironmentTitle`, `ActiveEnvironmentVars`, `HasActiveEnvironment`, `IsActiveEnvironmentNone`, `IsActiveEnvironmentEmpty`
     - `CollectionScopeTitle`, `CollectionScopeVars`, `HasCollectionScope`, `IsCollectionScopeNone`, `IsCollectionScopeEmpty`
     - `GlobalVars`, `HasGlobals`
   - Ensured property changed notifications are raised whenever:
     - The active environment selection changes (`Environments.Selected`).
     - The selected tab changes (`MainViewModel.FollowSelectedTab()` updates `Variables.Collection`).
     - Any variable is added, edited, or removed across any of the three scopes (via `VariableListWatcher`).
     - The active environment or collection is renamed (via `INotifyPropertyChanged`).

2. **Sidebar Toolbar Trigger (`MainWindow.xaml`)**:
   - Added `QuickLookButton` directly to the right of `EnvironmentPicker` (adjacent to `EditEnvironmentButton`):
     - Glyph: `&#xE890;` (View / Eye glyph from `Segoe Fluent Icons, Segoe MDL2 Assets`).
     - Accessible tooltips and automation naming ("Environment Quick Look").

3. **Flyout Popup & Layout (`QuickLookPopup`)**:
   - Implemented as a native WPF `Popup` attached to `QuickLookButton` with `StaysOpen="False"`, `AllowsTransparency="True"`, `PopupAnimation="Fade"`, `VerticalOffset="4"`, and `HorizontalOffset="-280"`.
   - **Shell Styling**: `Border` with `DynamicResource InputBackground`, `BorderBrushX`, `Radius`, `Width="340"`, and `MaxHeight="460"`, hosting an inner `ScrollViewer` (`VerticalScrollBarVisibility="Auto"`).
   - **Three Hierarchy Sections**:
     - **Active Environment**: Displays active environment title, empty/muted states when none is selected or defined, list of variables, and an "Edit" action opening `EnvironmentDialog`.
     - **Collection Variables**: Displays collection scope title (e.g. `"<Collection> Variables"`), contextual empty labels ("Unsaved requests have no collection scope." or "No collection variables."), list of variables, and an "Edit" action opening the collection's `VariablesDialog`.
     - **Globals**: Displays global variables, empty state, and an "Edit" action opening `VariablesDialog` for globals.
     - Separated by subtle 1px hairline dividers (`BorderBrushX`).

4. **Variable Row Template & Secret Masking**:
   - **Key**: Monospace text (`MonoFont`), semi-bold, `AccentBrush`, fixed width (110px) with character ellipsis.
   - **Value**: Monospace text (`MonoFont`), `TextBrush`, character ellipsis.
   - **Secret Masking**: Variables with `Secret == true` display masked dots (`••••••••`) in `MutedBrush` with tooltip "Secret masked".
   - **Hover Action (Copy)**: Row hover reveals a subtle copy button (`&#xE8C8;`) that copies the actual decrypted value (`Variable.Value`) to the clipboard and briefly displays a "Copied!" tooltip.

5. **Dismissal & Keyboard Navigation (`MainWindow.xaml.cs`)**:
   - `StaysOpen="False"` provides native light dismiss when clicking outside.
   - Pressing `Escape` while focused within the popup or window closes the popup and restores focus to `QuickLookButton`.
   - Debounced toggle click handling prevents accidental re-opening during light-dismiss click events.
   - Modal edit shortcut buttons dismiss the popup before opening their respective modal dialogs.

## Consequences & Trade-offs
- **Zero Third-Party Packages**: Strictly built using native WPF `Popup`, `ScrollViewer`, `ItemsControl`, and existing application theme brushes.
- **Ultra-Fast Rendering**: Uses lightweight `ItemsControl` stacks with text trimming rather than heavy editable `DataGrid` controls, rendering within milliseconds.
- **Dynamic Theming**: Adapts seamlessly to Light, Dark, and System themes using existing dynamic resource brushes.
