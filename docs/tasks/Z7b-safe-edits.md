# Z7b: Never edit the wrong thing, never edit by surprise

Source: `docs/reports/Z7T1-audit.md` findings B, C, D, F, G. The team lead confirmed each cause below in code. Astra tests
your work on live Revit later; you have no Revit, so never write "works in Revit" in the report.

## Read first (only these)
- `.agents/skills/zg-mcp-worker/SKILL.md`, findings B, C, D, F, G in `docs/reports/Z7T1-audit.md`
- `src/ZG.Mcp.Core/McpServer.cs`, `ToolRegistry.cs` / `ToolDefinition.cs`, `OperationTracker.cs`, `RevitFailureHelper.cs`
- `src/ZG.Mcp.Revit/Dispatch/RevitDispatcher.cs`, `Tools/RevitModellingHelpers.cs` (ParseElementIds), `Compat/RevitCompat.cs`
- `Tools/Z0Tools.cs` ResolveDocument and revit_status, `Z1ViewTools.cs` create_view and ResolveView
- `Tools/Z2ModifyTools.cs` set_parameters and delete_elements, `Z3MepEditTools.cs` size_and_slope,
  `MepHelpers.cs` WalkConnectedElements and ApplyCurveSize, `Z4AnnotationTools.cs` tag_elements,
  `Z6aFamilyTools.cs` purge_unused_family_types and its active-view use
- every caller of `ParseElementIds` (grep), and the `*ToolSchemas.cs` entries of the tools you change

## 1. Arguments are checked before anything runs (most important)
Cause: the server never compares arguments with the tool's schema, so `dryRun: true` on create_walls is ignored and the walls
are really built.
- In Core, before the handler: unknown top-level argument, missing required argument, wrong JSON type or a value outside an
  `enum` returns `INVALID_PARAMS`, naming the argument, the closest valid name and the valid list. Nothing runs.
- Validate nested objects and array items too where the schema declares them.
- Accept exactly these spellings as aliases, normalised in one place: `dryRun` -> `dry_run`, `ids` -> `elementIds` (only for
  tools whose schema has the target). Both spellings with different values is an error.
- Integers sent as 5.0 are fine. JSON null for an optional argument means "not given".
- A test walks EVERY registered schema and every argument name the handlers read (`args?["..."]` grep), and fails when a
  handler reads a name its schema lacks. Fix the schemas it finds; otherwise this change breaks working calls.
- A `tools/call` without an `id` is a notification: never execute it. Journal it as rejected.

## 2. Element id lists are all or nothing
Cause: `ParseElementIds` drops ids it cannot read. delete_elements then deletes the rest, and tag_elements with only bad ids
falls through to tagging the whole category.
- Replace it with a parser that fails on the first bad entry (`INVALID_ID`, with index, value and the range this Revit
  supports). Convert all callers and delete the old method.
- An explicitly passed list, even an empty one, never falls back to a category or to "everything".
- tag_elements and other callers that skip missing elements: `NOT_FOUND` listing the missing ids.

## 3. The right document and view
- `ResolveDocument`: more than one open document matching the title or file name -> `AMBIGUOUS_DOCUMENT` with full paths.
  Accept the full path as `document`. An exact title match wins over a file name match.
- With no `document`, bind the active document when the call ARRIVES in the queue is not possible off-thread, so report it
  instead: every write result carries `document` (title).
- create_view elevation and the family tools take the active view only when it belongs to the resolved document (`Equals`).

## 4. set_parameters
All or nothing by default: any failed update rolls everything back and returns the per-item errors, with a `fix` that says
nothing was changed. New optional `allowPartial: true` keeps the old behaviour. Check the bool that `Parameter.Set` returns.

## 5. size_and_slope
Cause: each pipe starts at the previous pipe's end height, even when the two are not connected.
- Chain heights only through real connections or coincident ends (1 mm), following the run from its first open end and
  respecting which end is the start. Separate runs each keep their own start height.
- A branch inside the selected set -> `AMBIGUOUS_RUN`, nothing changed.
- Slope with no pipe in the selection -> `INVALID_ELEMENT`. Counts contain only verified changes; a size Revit refused or
  that is read-only is reported per element.
- Put ordering and height calculation in Core with tests: two separate pipes, reversed pipe, 3-pipe run, branch, loop.

## 6. purge_unused_family_types
Used types = every element's type id in the document (tags, annotation, detail items, nested), not only FamilyInstance. After
`Delete`, if anything removed is not a purged type, its family or their own sub-elements, roll back and return
`IN_USE` with those ids.

## 7. Dismissed dialogs on failed calls
A dialog closed while a tool runs is reported only when the result is OK. On an error, append it to the message: the closed
dialog is often the reason for the failure.

## Tests
Failing tests first for everything in Core. Existing tests stay unweakened. Build `Release R22` ... `Release R27`, shim and
tests: 0 errors, 0 warnings.

## Change only
`src/**` (not `Clients/`), `tests/ZG.Mcp.Core.Tests/**`, `README.md`, `.agents/skills/zg-mcp-worker/**`,
`docs/reports/Z7b.md`. No git, no version change, no install, don't start Revit. Don't touch `tests/live/**`.

Report `docs/reports/Z7b.md`: what changed per section, schemas corrected by the walk test, files, build and test results,
what only live Revit can prove, `## Lessons recorded`. Last line exactly: `Z7b DONE`
