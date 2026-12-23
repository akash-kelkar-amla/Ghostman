# ADR 0095: Initial and current variable values

Status: accepted (2026-12-23; issue #243, BL-10). Extends ADR 0024 (scopes), ADR 0054/0055 (sync) and ADR 0082 (what sync sends).

## Context
A variable had one value. A script that stored a session token with `gm.environment.set` put it into the value that
exports write and sync uploads, and marked the environment as changed. Postman keeps two values: the shared initial
value and the local current value. ADR 0024 deferred this until variables were shared; environments, globals and
collection variables now are.

## Options considered
- **Add `Initial` beside `Value`, which stays the current value (chosen).** Everything that resolves, sends or scripts
  already reads and writes `Value`, so only what leaves the device changes.
- Rename to `InitialValue` / `CurrentValue`: clearer names, but it breaks the saved file, the wire format and older
  clients for no change in behaviour.
- Keep current values in a separate local file: nothing can leak from a file that never syncs, but rows would have to be
  matched by name across two stores, and names are not unique.

## Decision
- **Model.** `Variable.Initial` (Core). `Value` is the current value. `Initial` is empty unless set on purpose, so code
  that forgets it shares nothing.
- **Scripts** write `Value` only. A variable a script adds has an empty initial value.
- **Leaving the device.** Postman exports and the sync copy (`SyncSecrets.ForUpload(Variable)`) carry `Initial`. The
  wire format is unchanged: the `Value` of a synced variable is its initial value, so older clients and the server keep
  working. Content hashes cover `Initial`, so a new current value is not a change to sync. The token scan before an
  upload looks at `Initial`.
- **Coming in.** An imported or newly pulled variable starts with both values equal. On a pull
  (`SyncSecrets.KeepLocal`) the initial value is replaced; the current value follows unless it was overridden here. A
  secret keeps both of its local values.
- **Secrets** still never leave the device. Both values are encrypted at rest.
- **Migration.** Data version 29 copies every `Value` to `Initial`, so hashes, exports and sync are as before the upgrade.
- **UI.** `VariablesGrid` shows **Initial value** and **Current value**. Typing an initial value also sets the current
  one while the two are equal.

## Trade-offs
- A value typed only under Current is not shared. That is the point, but it differs from before; the column tooltips and
  the hint under the grid say so.
- A session token that a script stored before the upgrade becomes the initial value too, because the old data does not
  say where a value came from. It has to be cleared by hand.
- `unset` in a script still removes the variable, as before, and that removal syncs.
- An overridden current value hides a new initial value from a teammate until it is edited here.
- No "reset current to initial" or "persist current" command yet; copy the text between the two cells.
