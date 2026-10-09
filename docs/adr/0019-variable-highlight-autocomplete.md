# ADR 0019: Variable colours, unknown-variable errors and autocomplete

Status: accepted

## Context
`{{variables}}` were coloured only in a JSON/XML request body. The URL, params, headers, auth fields and the other bodies showed them as plain text, nothing said when a variable did not exist (it was sent as literal `{{name}}`), and names had to be typed from memory.

## Decision
- **Core:** `VariableScanner` finds `{{...}}`, flags the ones an `isKnown` predicate rejects (new token kind `MissingVariable`), and works out the name being typed (`Completing`) and the text after picking one (`Complete`). `BodyHighlighter` now returns the variable tokens alone for Text/HTML/JavaScript bodies.
- **Known means:** an enabled variable of the active environment. No environment chosen = every variable is unknown (that is what Send would leave unresolved).
- **`EnvironmentsViewModel`** answers `IsKnown`/`Names(prefix)` and raises `VariablesChanged` when the active environment or any of its variables changes. `MainViewModel` hands each tab's editor `IsKnownVariable` and calls `RefreshVariables` on that event, so the body copy recolours at once.
- **`VariableTextBox`** (Views) is a TextBox with a `PART_Overlay` TextBlock in its template: the box's own text is transparent and the overlay paints it (same idea as ADR 0017, single line, scrolled in step). It also shows the autocomplete popup under the caret after `{{` (Up/Down, Enter/Tab, Esc, click). The environment arrives through one inherited attached property set on the window. It is used for the URL, auth fields and the raw body (body keeps the RichTextBox copy for JSON/XML colours; the box only adds autocomplete). `VariableTextColumn` gives DataGrid cells (params, headers, url-encoded, form-data) the same box, read-only when shown, editable when edited.
- **Palette:** `VariableBrush` (teal, replaces `JsonVariableBrush`) and `MissingVariableBrush` (red) in both themes; the old orange was too close to red in Light.

## Options considered
- A popup/overlay per control type: rejected, one control and one column cover every field.
- Colouring in the view by asking the environment while painting: rejected, the body's flagged tokens are pure and testable in the view model.

## Trade-offs
- Unknown is red; hovering it in an editable box (URL, auth, body) says it is not defined in the active environment (or that none is selected). Grid cells that are not being edited have no tooltip, and there is no underline.
- Picking a suggestion is a small edit of the box, so undo (Ctrl+Z) still works.
- The environment dialog's own cells are not coloured (they define variables, they do not use them). A value containing `{{other}}` is sent literally - resolution is one pass - so it is deliberately not coloured as a reference; do that together with chained variables.
