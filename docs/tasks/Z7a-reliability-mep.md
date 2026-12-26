# Z7a: No more freezes, honest timeouts, open_view, ducts and routes that work

Source: `docs/FIELD-TEST-1.md` bugs 1, 2, 3, 4, 8. Causes below were checked in code by the team lead. A second agent
(Astra) tests your work on live Revit afterwards; you have no Revit, so never write "works in Revit" in the report.

## Read first (only these)
- `.agents/skills/zg-mcp-worker/SKILL.md`, `docs/FIELD-TEST-1.md`
- `src/ZG.Mcp.Revit/Tools/RevitTransactionHelper.cs`, `src/ZG.Mcp.Revit/Dispatch/RevitDispatcher.cs`
- `src/ZG.Mcp.Revit/Tools/Z0Tools.cs` 40-75, `Z1ViewTools.cs` 145-205 and 765-830, `Z4ScheduleExportTools.cs` 350-400
- `src/ZG.Mcp.Revit/Tools/Z3MepCreateTools.cs`, `MepHelpers.cs`, `Z3MepAnalysisTools.cs` 200-375 and its
  `TryConnectLegEnd`, `Z3MepEditTools.cs` 46-185 and 248-385, `RevitModellingHelpers.cs` 110-185
- `src/ZG.Mcp.Core/MepMath.cs` 111-200 and 285-403, `Z3ToolSchemas.cs` (create_ducts, create_pipes, route_between,
  place_mep_equipment)

## 1. Revit's error dialog freezes the server (most important)
Cause: `WarningCollector.PreprocessFailures` handles only warnings and returns `Continue`, so an ERROR opens Revit's
modal dialog and blocks the API thread.
- Collect severity Error and DocumentCorruption (text + element ids) and return `ProceedWithRollBack`. Warnings: collect,
  then `DeleteWarning`, so no warning window opens. Set `SetForcedModalHandling(false)` and keep `SetClearAfterRollback(true)`.
- A rolled-back commit returns `REVIT_FAILURE` with Revit's own message(s) and failing ids, and a `fix` saying nothing was
  changed. `TRANSACTION_FAILED` stays only for a failed commit without a captured error.
- Every other `new Transaction(` in the add-in (view_capture, IFC export) uses the same failure handling through one shared
  method. A test greps the sources so that a new raw transaction without it fails the build's tests.
- **dry_run hides errors**: it rolls back before Revit checks for failures, so a dry run says OK and the real call fails.
  Run a dry run as `TransactionGroup` > `Transaction.Commit` > group `RollBack`, so it reports the same `REVIT_FAILURE`.
  The group must roll back on every path, including exceptions.
- Dialogs that are not failures (`UIControlledApplication.DialogBoxShowing`): only while a tool is executing on the Revit
  thread, dismiss with Cancel/Close and add the dialog id + text to that result's warnings. Never touch a dialog when no
  tool is running: that one belongs to the user.

## 2. A timed-out call can still run and be done twice
Cause: after the 60 s timeout `Cancelled` stops only work that has not started. Work already running finishes later, while
the agent was told "retry".
- One atomic state per work item: Queued -> Running -> Done, or Queued -> Cancelled (compare-exchange, no race). Put it in
  `ZG.Mcp.Core` with unit tests, including a race test.
- Timed out while Queued: `REVIT_BUSY`, "nothing was executed, safe to retry".
- Timed out while Running: new code `STILL_RUNNING`, "Revit is still working on it; do NOT retry", with an `operationId`.
  Keep the last 20 late results and add a read-only `get_operation` tool (`operationId`) that returns running / the final
  result / not found, and that never waits on the Revit thread.

## 3. open_view and isActive
`ReferenceEquals` on `Document` is always false because the API hands out new wrappers. Use `Equals` in `Z1ViewTools.cs`
(open_view) and `Z0Tools.cs` (`isActive`), and grep for any other reference comparison of Revit objects.

## 4. Ducts and pipes need a type that has elbows
- No type given and the route has a bend: choose a type of the right shape whose `RoutingPreferenceManager` has at least one
  Elbows rule with a valid part. If none has one, keep the first type. A type the caller named is never replaced.
- Put `ductType`/`pipeType` and `typeChosenAutomatically` in the result.
- `NO_FITTING` for ducts and pipes lists up to 5 types of the same shape that do have elbow rules, by the exact name the
  tool accepts.
- Same choice in `route_between` when the start element is not itself a duct or pipe.

## 5. route_between
- New optional `ductType`, `pipeType`; an unknown name is an error with suggestions.
- Offsets under 25 mm on an axis: don't build a leg for them (no zero or tiny legs, also none shorter than an elbow can take
  without a clear error). Pure geometry in Core, with tests for 0, 0.5, 1, 5, 24, 25 and 26 mm on each axis.
- Snapping means the last leg can miss the end connector by up to 25 mm. Never hide it: return `startConnected`,
  `endConnected` and `gapMm` per end, and a warning when an end is not connected. Try each end's connection in a
  `SubTransaction` so that a failed one does not spoil the route.
- Sizes also in inches, everywhere `TryParseSize` is used: `12"x10"`, `12x10in`, `6"`, `1/2"`, `1 1/2"`. A bare number stays
  mm. Mixed units (`300x10"`) are an error.

## 6. place_mep_equipment
Accept Plumbing Equipment. Check that the enum value exists in all targets R22-R27 before using it directly.

## Tests
Write failing tests first for everything that lives in Core. Move decisions into Core where possible (failure result
building, type choice from plain data, snapping, size parsing, operation state). Existing tests stay unweakened.
Build all of `Release R22` ... `Release R27`, shim and tests: 0 errors, 0 warnings.

## Change only
`src/**` (not `Clients/`), `tests/ZG.Mcp.Core.Tests/**`, `README.md` (tool list), `.agents/skills/zg-mcp-worker/**`,
`docs/reports/Z7a.md`. No git, no version change, no install, don't start Revit. Don't explore beyond the listed files
except the greps named above.

Report `docs/reports/Z7a.md`: what changed per section, files, build and test results, what only live Revit can prove, and
`## Lessons recorded` (general rules added to the worker skill). Last line exactly: `Z7a DONE`
