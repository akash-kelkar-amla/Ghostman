# ADR 0016: Beautify the request body

Status: accepted

## Context
Raw request bodies are typed or pasted as one minified line. Postman has a "Beautify" action; Ghostman only indented *responses* (`BodyFormatter.Pretty`).

## Decision
- A **Beautify** button (raw bodies only, next to the language picker) rewrites the body in place and shows a one-line result next to it ("Formatted as JSON.", "Not valid JSON (line 4).", ...). The message clears when the body is edited or another request is loaded.
- Logic lives in Core (`BodyBeautifier`, UI-free), the editor view model only exposes the command and message. It never throws: a body that cannot be formatted comes back unchanged with the reason.
- **Which formatter:** the language picker (ADR 0015) decides - `Json`, `Xml`, or for `Auto` the first character (`{`/`[` JSON, `<` XML). Text, HTML and JavaScript say "Beautify supports JSON and XML."
- **JSON** reuses `BodyFormatter` (now with `TryPretty`, which also reports the error line; `Pretty` behaves as before). Numbers are written as typed (`1.50`, big integers) and key order is kept. `{{variables}}` outside strings are not valid JSON, so each is swapped for a numeric placeholder, formatted, and swapped back.
- **XML** uses `XDocument` with the declaration kept. DTDs are refused (`DtdProcessing.Prohibit`): a request body has no use for them and they are how XML bombs are built.
- Output uses `\n` line endings so it does not depend on the platform.

## Options considered
- Beautify on send or on paste: rejected, silently changing what is sent is surprising; it stays an explicit action.
- Also minify / HTML formatting: deferred, not asked for.

## Trade-offs
- XML formatting drops whitespace-only text nodes (insignificant whitespace), which can matter for mixed content.
- A variable used as a JSON *key* (`{{k}}: 1`) is still reported as invalid.
- The numeric placeholder could in theory clash with a number in the body that has the same digits; ignored.
