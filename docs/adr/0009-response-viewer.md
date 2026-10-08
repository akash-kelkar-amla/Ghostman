# ADR 0009: Response viewer upgrades (Pretty/Raw/Tree, Copy, find in body)

Status: accepted

## Context
The response body was a single read-only text box showing indented JSON. Users want the exact bytes back, a way to copy, find text in long bodies, and to fold large JSON.

## Decision
- **The response keeps the body exactly as received.** `RequestExecutor` no longer indents it; views format on demand (`BodyFormatter.Pretty`). Saved responses therefore store the raw body too, and Postman examples export it unchanged. Anything saved earlier was already indented, and indenting indented JSON is a no-op, so old data still displays correctly.
- **Three views** (`ResponseView`): **Pretty** (indented JSON; the default), **Raw** (as received), **Tree** (collapsible JSON). The chosen view sticks per tab across responses. Non-JSON text is shown unchanged in the text views; the tree says "Response is not JSON." instead.
- **Tree:** built in Core (`JsonTreeBuilder` -> `JsonTreeNode`, pure and unit-tested), only while the tree is on screen. The first two levels start expanded; Expand all / Collapse all act from code (`JsonTreeNode.IsExpanded` notifies). Documents over 5000 nodes are cut off with a final "truncated" line so the UI stays responsive. Strings are shown with readable escapes (relaxed encoder; the text goes to a `TextBlock`, never HTML).
- **Copy** puts the text the viewer shows (indented or raw) on the clipboard through a view-supplied delegate (`SetClipboardText`, wired to every tab like the file picker). A locked clipboard is reported in the notice instead of throwing. **Export** now writes exactly what the viewer shows too (`ResponseFile.WriteText`).
- **Find in body:** case-insensitive, non-overlapping matches over the shown text (capped at 10,000), "3 of 12" summary, Next/Previous (Enter / Shift+Enter) that wrap around. It follows Pretty/Raw because it searches the displayed text, and is off in Tree view.
- **Highlight:** `TextBox.SelectionStart` is not bindable, so a small attached property (`TextBoxHighlight.Span`) selects and scrolls to the current match (`HighlightSpan`) and keeps the selection visible while the search box has focus. It applies after the text binding has settled.

- **Scrolling:** the text views wrap long lines (a minified JSON body is one very long line, so with no wrap there is nothing to scroll vertically and the wheel appears dead). The tree view uses `ScrollBehavior.WheelScrolls`: a `TreeView`'s scroll viewer only receives wheel events that start on an item, so over the empty space beside or below the items (or the tree's border) the wheel was ignored; the behaviour handles the tunnelling `PreviewMouseWheel` and scrolls the inner viewer wherever the pointer is, and steps aside when there is nothing to scroll. The actual reason the tree never scrolled was an empty "not JSON" message `TextBlock` stacked on top of the whole tree: it took every click and wheel notch, so nothing reached the tree. It is now `IsHitTestVisible="False"`. `ResponseScrollTests` drives the real window off-screen and raises wheel events on whatever `InputHitTest` says the pointer hits at a grid of points (not on hand-picked elements, which is how the first fix missed the overlay), and checks that nothing overlays the body in any view.

## Options considered
- Store both raw and pretty on `ResponseResult`: rejected, doubles memory and changes the record every test constructs; pretty is cheap to derive.
- A syntax-highlighting editor control (AvalonEdit): rejected for now, a new dependency just to highlight matches; the attached property is ~20 lines.
- Search inside the tree: deferred; tree search needs match-and-expand logic.

## Trade-offs
- Pretty-printing runs each time the view or response changes (fine for typical bodies; a multi-megabyte body costs a parse per switch).
- The tree is capped at 5000 nodes; use Pretty or Raw for the rest.
- Image and HTML preview are not included.
