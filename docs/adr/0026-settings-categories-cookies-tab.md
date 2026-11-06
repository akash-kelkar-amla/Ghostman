# ADR 0026: Settings by category; cookies as a response tab

Status: accepted

## Context
The toolbar held a theme drop-down, a Cookies button that opened a popup, and a Settings button for a small dialog
with three request options. There was no place for more settings, and cookies were a step away from the response
that set them.

## Decision
- **Settings dialog with categories.** A list of categories on the left, the selected one's sections on the right
  (like Postman's settings). Each row is a title, a one-line description and its control; on/off settings use a
  `Switch` style (a styled `CheckBox`, so keyboard and screen readers work unchanged).
  - **General**: Request (timeout, follow redirects), Security (SSL certificate verification).
  - **Appearance**: Theme (System, Light, Dark), moved out of the toolbar.
  The dialog's data context is `MainViewModel` (`Settings` and `Theme`); values still change in place and apply at
  once. A new category is another `TabItem` in `SettingsDialog.xaml`; no new view model is needed until a category has
  logic of its own.
- **Cookies tab.** The response area gets a **Cookies** tab beside Body and Headers, listing the session's cookie jar
  (ADR 0023) with delete and delete all. The header shows the count. The list refreshes after every send. The popup
  and the toolbar button are removed.

## Options considered
- Keep the popup and add a link from the response: two places for one list. Rejected.
- Show only the cookies the last response set: the jar is what later requests send, so it is the useful view. Kept
  the whole jar.
- A separate settings view model: nothing to hold yet beyond two existing properties. Deferred.
