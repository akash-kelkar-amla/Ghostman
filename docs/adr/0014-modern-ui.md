# ADR 0014: Modern look

Status: accepted

## Context
After the theme work (ADR 0013) the app was correctly coloured but still looked like stock WPF: square boxed controls, boxed tab headers, dense spacing, a plain white/grey work area.

## Decision
Style only, no structure change: the palette (`Themes/Light.xaml`, `Dark.xaml`) and control templates (`Themes/Styles.xaml`) carry the look; views change only where a control needs a role.
- Tokens: a calmer neutral palette with one blue accent (`AccentBrush` for lines and focus, `AccentFill` for filled buttons), a `SidebarBackground` that separates the sidebar from the work area, a shared `Radius` (5) and Segoe UI Variable Text 13 pt (set per window by `ThemeManager`, falls back to Segoe UI).
- Controls: rounded Button/TextBox/ComboBox with 28 px minimum height and an accent border on focus; underline-style tabs; borderless data grids with a muted header row and 30 px rows; thin rounded scroll thumbs.
- `AccentButton` marks the single primary action (Send).
- Information colour: HTTP method names (tree, history) and the response status line are coloured by `MethodBrushConverter` and status style classes (ADR 0061) - fixed mid-tone colours that read on both themes.

## Options considered
- Per-theme method/status colours: deferred, the shared mid-tones are readable on both backgrounds.
- A control library or icon font: rejected (no packages in the app without an ADR); glyphs stay text.

## Trade-offs
- Fixed-width glyph buttons (`+`, arrows) set `Padding="0"` so the larger default padding does not clip them.
- Data-grid check boxes, popups and menus still follow the palette only through `SystemColors`.
