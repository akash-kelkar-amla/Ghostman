# ADR 0017: Colours in the request body editor

Status: accepted

## Context
The response viewer is coloured (ADR 0010) but the request body is a plain `TextBox`. A `TextBox` cannot colour parts of its text, and an editable `RichTextBox` would need its colours re-applied while keeping the caret, selection and undo - which `RichTextBox` does not allow without wiping the undo stack. No editor packages are allowed in the app.

## Decision
- **Overlay:** the body stays a normal `TextBox` (editing, selection, undo, IME all native). When its language has colours the box turns transparent (a `Tag=True` trigger in the `MonoTextBox` style makes Foreground and Background transparent; caret and selection stay visible) and a read-only `RichTextBox` with the same font and insets shows through underneath, painted by the existing `ColouredTextBehavior`. The window scrolls the copy in step with the box (view wiring in `MainWindow.xaml.cs`). Neither wraps (the copy's `FlowDocument.PageWidth` is huge via the new `NoWrap` property) so their lines cannot drift apart. A test compares character positions of both; they match to the pixel, also after scrolling.
- **Tokens (Core, UI-free):** `BodyHighlighter` picks the tokenizer from the language (ADR 0015; `Auto` goes by the first character via the new `RawLanguages.Detect`, shared with Beautify). JSON uses a new **loose** scan (`JsonHighlighter.TokenizeLoose`): it colours half-typed or invalid JSON and gives each `{{variable}}` - also inside a string - its own `Variable` token. The strict `Tokenize` used for responses is unchanged. XML (`<?...?>`, tags, attribute names, attribute values, comments, variables) uses one regular expression. Text, HTML and JavaScript are not coloured.
- **Palette:** a `JsonVariableBrush` in both themes (orange family) so variables stand out in the body; token colours are resource references, so the copy restyles on theme change.
- **Limits:** bodies over 200,000 characters are not coloured (the copy is rebuilt per keystroke).
- The fixed-width text boxes (body, response body, headers) now use one `MonoTextBox` style based on the themed `TextBox`, so they get the same rounded look and insets as other boxes.

## Options considered
- An editable `RichTextBox` recolouring on every change: rejected (undo/caret problems above).
- Colouring only when the box loses focus: rejected, the point is seeing the colours while typing.
- A third-party editor control: rejected (no packages without an ADR; this is small).

## Trade-offs
- No word wrap in the body box (it scrolls sideways), and the coloured copy is re-tokenized on each keystroke.
- Selected text is shown by the box's selection highlight over the coloured copy; its tint is the stock selection colour.
- Tab characters and unusual fonts could in theory drift the two layers apart; Consolas with spaces is what is tested.
