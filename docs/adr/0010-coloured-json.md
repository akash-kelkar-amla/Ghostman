# ADR 0010: Coloured JSON in the response viewer

Status: accepted (builds on ADR 0009; stacked on the response-viewer branch)

## Context
The Pretty view showed indented JSON as plain black text. Colour makes keys, strings, numbers and literals easy to tell apart.

## Decision
- **Control:** a read-only `RichTextBox` replaces the text box for the Pretty and Raw views (a `TextBox` cannot colour parts of its text). The document is one paragraph of runs - one per token and one per gap - so a character offset in the text maps straight onto a run. A plain `TextBox` remains only for bodies over 200,000 characters (`MaxRichChars`): a rich document of tens of thousands of runs makes the window sluggish, and the text box handles big text well.
- **Tokenizing lives in Core** (`JsonHighlighter.Tokenize` -> `JsonToken(Start, Length, Kind)`): a small scanner that returns tokens only when the text is valid JSON, so plain text and HTML are never coloured by accident. Offsets are character offsets. Colours are a view decision (`ColouredTextBehavior`): keys blue, strings green, numbers orange, true/false/null purple, punctuation grey.
- **Pretty is coloured, Raw is the same control without tokens** (exactly as received, plain). Non-JSON text in Pretty is plain too. Tree view uses neither text control.
- **The view model hands over one `ColouredText` (text + tokens)**, built from the same string the search runs on, so the match offsets and the painted text cannot disagree.
- **Search match mark:** the current match gets a yellow background, not a text selection. Inactive selection is drawn in a faint system colour that cannot be restyled and only appears when the control is not focused, which is exactly when the search box has focus. Moving the mark re-splits only the segments the match touches and puts the original runs back, so stepping through matches is cheap and never rebuilds the document; a match spanning several tokens keeps their colours. The mark also scrolls the match into view.
- **Pretty output is now readable:** `BodyFormatter.Pretty` and the JSON tree use the relaxed encoder, so quotes show as `\"` and accented/CJK text stays as typed instead of `"` / `é` (text goes to a text control, never HTML).

## Options considered
- A syntax-highlighting editor control (AvalonEdit): rejected, a new dependency for what a 100-line behaviour does.
- Colouring in the tree only: the user asked for the Pretty view.
- Rebuilding the document for every mark move: simpler, but O(n) per click on large bodies.
- Selection-based match highlight (kept for the plain box only): faint and focus-dependent.

## Trade-offs
- Each new response or view switch rebuilds the document (one `Run` per token); fine under the 200k limit, so larger bodies lose colour.
- Pretty text is indented with the platform line ending (CRLF on Windows), as before.
- Colours are fixed (light theme); dark mode would need a second palette.
