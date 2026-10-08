# ADR 0012: Postman environments and collection variables

Status: accepted

## Context
ADR 0005 imported collections but skipped environments, and only warned about collection variables, so imported requests with `{{baseUrl}}` did not resolve.

## Decision
- `PostmanEnvironment` (Core) reads and writes Postman environment files (`name`, `values[{key,value,type,enabled}]`); anything without a `values` list is rejected, so a collection file chosen by mistake gives a clear error.
- Collection variables are imported as an environment named `<collection> variables`, returned in `PostmanImportResult.Variables`. `CollectionsViewModel` raises `VariablesImported`; `MainViewModel` hands it to `EnvironmentsViewModel.AddImported`, so the collections view model stays unaware of environments. The "variables not imported" warning is gone.
- `EnvironmentsViewModel` gets Import/Export commands (file pickers via delegates, like collections) and a notice; the buttons live in the environment dialog. Names never merge: `Name (2)` via the same `UniqueName` helper collections use.
- Export writes the environment being edited as `<name>.postman_environment.json`.

## Options considered
- Variables as a hidden per-collection scope: rejected, would add a second resolution layer; an ordinary environment works with what exists.
- Exporting collection variables with the collection: deferred; environments already round-trip.

## Trade-offs
- The imported variables are not tied to the collection afterwards; the user selects the environment to use them.
- Secret-typed values are imported and exported as plain `default` values.
