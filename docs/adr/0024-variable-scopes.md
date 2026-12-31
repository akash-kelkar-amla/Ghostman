# ADR 0024: Variable scopes - globals, collection variables, secrets

Status: accepted

## Context
`{{variables}}` came only from the active environment. Postman also has global variables and collection variables,
with a fixed precedence, and a secret variable type. Importing a Postman collection turned its variables into an extra
environment named `<collection> variables`, which the user then had to pick by hand, and an export lost them.

## Decision
- **Three scopes, Postman's precedence.** A name is looked up in the active environment, then in the variables of the
  collection the request is stored in, then in the globals. The first enabled match wins.
- **Merged at the edge (Core).** `VariableScope.Merge(environment, collection variables, globals)` returns one
  `EnvironmentSet` with the lists in that order. `VariableResolver` already takes the first enabled match, so
  `RequestBuilder`, `RequestExecutor` and `CodeGenerator` keep their `EnvironmentSet?` parameter and do not change.
- **Storage.** `AppData.Globals` and `Collection.Variables`, both lists of `Variable` (a `KeyValue` with `Secret`).
  Environments use `Variable` too. Older files load unchanged: a missing list is empty, a missing `Secret` is false.
- **Which collection.** A tab uses the collection that holds its stored request; an unsaved or history tab has no
  collection scope. Sending, the Code dialog, colouring and `{{` suggestions all use the tab's own scope.
- **Postman.** Collection import fills `Collection.Variables` instead of creating an environment; collection export
  writes them as `variable`. Postman's `type: "secret"` maps to `Secret`.
- **Secrets.** Shown as dots in the variable grids (plain while the cell is edited). Exports (environment and
  collection) write a secret's type but not its value, so a shared file carries no secret.
- **UI.** One `VariablesGrid` control edits any list. The Environments dialog has **Globals...**; a collection's context
  menu has **Variables...**. Both open the same small dialog.

## Options considered
- Pass three lists through builder, executor and code generator: wider change for the same result. Rejected.
- `Secret` on `KeyValue` itself: every header and param would carry it, changing every shared request's content hash
  (all would look edited and re-upload). Rejected for the subclass.
- Share collection variables with teammates: needs a new server field and conflict rules for collection-level data.
  Deferred; they stay local like environments, which also keeps secrets off the server.
- Postman's initial vs current values: only matters when variables are shared. Deferred with sharing; added by ADR 0095.

## Trade-offs
- In a shared collection each person keeps their own collection variables.
- Secrets are still plain text in `data.json` (as all values are); masking protects the screen and exports only.
- A request moved to another collection picks up that collection's variables when its tab is next selected.
