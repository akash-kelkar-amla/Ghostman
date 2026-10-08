# ADR 0013: Light / dark / system theme

Status: accepted

## Context
Colours were hard-coded (grey notes, the JSON palette) or came from WPF's stock Aero2 theme, which cannot be recoloured wholesale and ignores the Windows dark mode. Dark needs a second palette, restyled controls and a way to switch at runtime. No NuGet packages (.NET 8 has no built-in Fluent theme).

## Decision
- `Themes/Light.xaml` and `Dark.xaml` define the same keys: app brushes (`WindowBackground`, `TextBrush`, `MutedBrush`, `JsonKeyBrush` ...) and the `SystemColors` brushes that stock controls read (text boxes, trees, menus, selection).
- `Themes/Styles.xaml` replaces the templates of only the controls that hard-code colours (Button, CheckBox, ComboBox/Item, TabItem, ListBoxItem, ScrollBar) and tints the rest (TextBox, DataGrid, TreeView, ...). It reads the palette with `DynamicResource`, so swapping the palette restyles live.
- `ThemeManager` (App/Mvvm) merges palette + styles into each attached window's own resources (not the Application's, so windows also work without an `Application`, as in tests) and swaps the palette on change. It also asks Windows for a dark title bar (`DwmSetWindowAttribute`). State is per UI thread.
- The JSON colours and the match background come from palette keys: `ColouredTextBehavior` sets resource references on runs instead of fixed brushes.
- `ThemeChoice` (System, Light, Dark) is stored by name in `AppData.Theme` (default System = Windows "app mode", read when the app starts or the choice changes) and picked in a box next to the **+** tab button.

## Options considered
- Reusing the stock look for Light and styling only Dark: rejected, two sets of templates to maintain; Light now shares the flatter styles (slightly different look from before).
- A third-party theme package: rejected, no packages in the app without an ADR and the need is small.

## Trade-offs
- Not themed: DataGrid check boxes still use the stock look, and the context-menu/popups only follow the palette through `SystemColors`.
- System follows Windows only when the app starts or the picker changes, not while it runs.
