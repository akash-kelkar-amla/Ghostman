# ADR 0037: Description column on variables and key-value fields

Status: accepted

## Context
Postman allows users to document their request parameters, headers, body fields (form-data and urlencoded), path variables, and scoped variables (environment, collection, and global) with a "Description" column.
Ghostman previously had only Key/Value (and Secret/File where applicable) on these grids, with no way to document what a variable or parameter is for.

Constraints:
- All key-value and variable rows inherit from `KeyValue`.
- Data schema versioning (ADR 0028): any change to the saved shape bumps the data version, requires a migration step (here 7 -> 8), and a corresponding corpus file.
- Postman compatibility: importing and exporting collections and environments should preserve descriptions on variables, query parameters, headers, path variables, and body fields.

## Decision
1. **`Description` property on `KeyValue`**:
   - `KeyValue` gains `string description = "";` and a notifying property `Description`.
   - As `Variable` and `FormField` derive from `KeyValue`, every scoped variable (environment, collection, globals), request parameter, header, path variable, and body field automatically has `Description`.
2. **Storage and Schema Version 8**:
   - Bumps `DataMigrations.Current` from 7 to 8 with a passthrough migration step for 7 -> 8. Older files load with `Description` defaulted to `""`.
   - Added corpus shape file `30-schema-version-8.json`.
3. **UI: Description column across all key-value grids**:
   - `VariablesGrid` (used for environment variables, collection variables, and globals) includes a `Description` column before the delete action button.
   - `MainWindow`: `ParamsGrid` (Query Params), `PathParamsGrid` (Path Params), `HeadersGrid`, `UrlEncodedGrid`, and `FormDataGrid` (before the browse button) all include a `Description` column (`Width="2*"`).
4. **Postman Import/Export**:
   - `PostmanImporter`: reads `description` from variables, headers, query parameters, path variables, urlencoded fields, and form-data fields (supporting both plain string descriptions and object descriptions `{ content: "..." }`).
   - `PostmanExporter` and `PostmanEnvironment`: writes `description` when non-empty.

## Trade-offs
- Saved files now carry `Description` properties on all key-value rows.
- Schema version 8 ensures older versions do not silently strip descriptions if opened in an older build without knowledge of the schema.
