# Z7a Report — Reliability, Honest Timeouts, Active Document Equality, and MEP Routing

## Changes by Section

### 1. Non-modal Revit failure handling, honest `dry_run`, and dialog dismissal
- Added `src/ZG.Mcp.Core/RevitFailureHelper.cs` (`CapturedFailure`, `FormatFailure`, `BuildCommitFailureResult`, `FormatDialogWarning`) to keep failure result construction and formatting pure and unit-tested in `ZG.Mcp.Core`.
- Updated `src/ZG.Mcp.Revit/Tools/RevitTransactionHelper.cs`:
  - `FailureCollector.PreprocessFailures` collects `Warning` messages (and calls `DeleteWarning` so warning dialogs never block), and collects `Error` and `DocumentCorruption` messages with failing element IDs and returns `FailureProcessingResult.ProceedWithRollBack`.
  - Centralized transaction creation in `StartConfiguredTransaction` with `SetForcedModalHandling(false)` and `SetClearAfterRollback(true)` — the only `new Transaction(` in `ZG.Mcp.Revit`.
  - Rolled-back commits with captured errors return `REVIT_FAILURE` containing Revit's own message(s), failing element IDs, and a `fix` stating nothing was changed; `TRANSACTION_FAILED` remains only for failed commits with no captured error.
  - Updated `RunWrite` so `dry_run: true` executes inside `TransactionGroup` -> `Transaction.Commit()` -> `TransactionGroup.RollBack()` in a `finally` block (rolling back on every path, including exceptions) so dry runs surface the same `REVIT_FAILURE` errors as real writes.
  - Added `RunRolledBack` and migrated `view_capture` (`Z1ViewTools.cs`) and IFC export (`Z4ScheduleExportTools.cs`) to use it.
- Subscribed `UIControlledApplication.DialogBoxShowing` in `ZgMcpApplication.OnStartup` (unsubscribed in `OnShutdown`) to `RevitDispatcher.OnDialogBoxShowing`: only while a tool is actively executing on Revit's API thread, dismisses non-failure dialogs with Cancel (falling back to Close) and appends dialog id + message to that tool result's warnings. Dialogs shown when no tool is executing are untouched.

### 2. Atomic dispatcher state, `STILL_RUNNING`, and `get_operation`
- Added `src/ZG.Mcp.Core/OperationTracker.cs`:
  - `WorkItemStateMachine` enforces lock-free atomic transitions (`Queued -> Running -> Done` or `Queued -> Cancelled`) via `Interlocked.CompareExchange`.
  - `OperationTracker` tracks timed-out still-running operations and retains the latest 20 completed late results (never evicting still-running entries), with `BuildQueuedTimeoutError` (`REVIT_BUSY`, nothing executed, safe to retry), `BuildStillRunningError` (`STILL_RUNNING`, do NOT retry, with `operationId` in message, fix, and `data.operationId`), and `BuildGetOperationResult` (`running`, `done`, or `not_found`).
- Updated `src/ZG.Mcp.Core/ToolResult.cs` to support optional structured error `data` on `ToolResult.Error` (omitted when `null` so existing error payloads stay unchanged).
- Updated `src/ZG.Mcp.Revit/Dispatch/RevitDispatcher.cs` to use `WorkItemStateMachine` and `OperationTracker`, preventing double-execution races when a call times out after starting on Revit's thread.
- Registered read-only `get_operation` tool in `src/ZG.Mcp.Revit/Tools/Z0Tools.cs` (returns directly from `OperationTracker` without ever queueing or waiting on Revit's API thread) and added it to `README.md`.

### 3. `open_view`, `isActive`, and Revit `Document` equality
- Replaced all 6 `ReferenceEquals` comparisons on Revit `Document` wrappers with `.Equals(...)`:
  - `src/ZG.Mcp.Revit/Tools/Z0Tools.cs` (`revit_status` `isActive`, `find_elements` `inActiveView`)
  - `src/ZG.Mcp.Revit/Tools/Z1ViewTools.cs` (`open_view`, `ResolveView`)
  - `src/ZG.Mcp.Revit/Tools/Z3MepAnalysisTools.cs` (`disconnected_ends` `scope='view'`)
  - `src/ZG.Mcp.Revit/Tools/Z4AnnotationTools.cs` (active view document check)
- Added a Core source-guard test ensuring zero `ReferenceEquals(` calls remain in `src/ZG.Mcp.Revit`.

### 4. Duct and pipe elbow-capable type selection and `NO_FITTING` suggestions
- Added `src/ZG.Mcp.Core/MepRoutingSelection.cs` (`MepTypeCandidate`, `SelectAutoType`, `GetElbowCapableTypeNames`, `BuildNoFittingFix`) and `MepShapeKind.Oval` in `MepMath.cs`.
- Updated `src/ZG.Mcp.Revit/Tools/MepHelpers.cs` with `HasValidElbowRule` (checks `RoutingPreferenceManager` `Elbows` rules for a valid existing part), `ResolveDuctType`, `ResolvePipeType`, and `BuildNoFittingFix`.
- Updated `src/ZG.Mcp.Revit/Tools/Z3MepCreateTools.cs` (`create_ducts`, `create_pipes`) and `src/ZG.Mcp.Revit/Tools/Z3MepAnalysisTools.cs` (`route_between`):
  - When no type is specified and the route has a bend, auto-selects a type of the matching shape with a valid elbow rule (falling back to the first matching type if none has one); caller-named types are never replaced.
  - Returns `ductType`/`pipeType` (exact `Family: Type` label) and `typeChosenAutomatically` in the tool result.
  - `NO_FITTING` errors for ducts and pipes list up to 5 elbow-capable types of the same shape by the exact name accepted by `ductType`/`pipeType`.

### 5. `route_between` type overrides, 25 mm snapping, `SubTransaction` connections, and imperial sizes
- Updated `src/ZG.Mcp.Core/Z3ToolSchemas.cs` to expose optional `ductType` and `pipeType` on `route_between` and document imperial size formats.
- Updated `src/ZG.Mcp.Core/MepMath.cs`:
  - `TryPlanOrthogonalRoute` snaps per-axis offsets strictly under 25 mm to the start coordinate (preventing zero or tiny legs), reports `StartGapMm` and `EndGapMm`, rejects routes where all axes are under 25 mm or where a bent leg is shorter than `minElbowLegMm` with clear geometry errors rather than misleading obstacle-collision messages.
  - `TryParseSize` supports imperial inches (`12"x10"`, `12x10in`, `6"`, `1/2"`, `1 1/2"`, `3/4"`, `2 1/2 in`) while keeping bare numbers in mm and rejecting mixed units (`300x10"`, `12"x200`, `300mmx10in`, `DN6"`).
- Updated `src/ZG.Mcp.Revit/Tools/Z3MepAnalysisTools.cs`:
  - Supports `ductType` and `pipeType` on `route_between` (unknown names return `TYPE_NOT_FOUND` with closest suggestions; cross-domain mismatches return `INVALID_PARAMS`), and auto-chooses elbow-capable types when `fromId` is not itself a duct/pipe.
  - Runs `dry_run` through `RevitTransactionHelper.RunWrite` (`TransactionGroup` rollback) so dry runs validate real Revit failures and elbow rules.
  - Wraps each endpoint connection in `TryConnectLegEnd` inside its own `SubTransaction`, verifies actual connector attachment before committing, and reports `startConnected`, `endConnected`, `startGapMm`, `endGapMm`, plus a warning whenever an end is not connected.

### 6. `place_mep_equipment` Plumbing Equipment support
- Verified `BuiltInCategory.OST_PlumbingEquipment` across Nice3point Revit API packages for R22–R27: absent in R22 (`2022.1.80`), present in R23–R27 (`2023.1.90`–`2027.4.0`).
- Added `BuiltInCategory.OST_PlumbingEquipment` to `place_mep_equipment` in `src/ZG.Mcp.Revit/Tools/Z3MepEditTools.cs` guarded by `#if !REVIT2022`, and updated `Z3ToolSchemas.PlaceMepEquipment` and `README.md`.

## Files Changed
- `src/ZG.Mcp.Core/ToolResult.cs`
- `src/ZG.Mcp.Core/RevitFailureHelper.cs` (new)
- `src/ZG.Mcp.Core/OperationTracker.cs` (new)
- `src/ZG.Mcp.Core/MepRoutingSelection.cs` (new)
- `src/ZG.Mcp.Core/MepMath.cs`
- `src/ZG.Mcp.Core/Z3ToolSchemas.cs`
- `src/ZG.Mcp.Revit/ZgMcpApplication.cs`
- `src/ZG.Mcp.Revit/Dispatch/RevitDispatcher.cs`
- `src/ZG.Mcp.Revit/Tools/RevitTransactionHelper.cs`
- `src/ZG.Mcp.Revit/Tools/Z0Tools.cs`
- `src/ZG.Mcp.Revit/Tools/Z1ViewTools.cs`
- `src/ZG.Mcp.Revit/Tools/Z3MepCreateTools.cs`
- `src/ZG.Mcp.Revit/Tools/Z3MepAnalysisTools.cs`
- `src/ZG.Mcp.Revit/Tools/Z3MepEditTools.cs`
- `src/ZG.Mcp.Revit/Tools/MepHelpers.cs`
- `src/ZG.Mcp.Revit/Tools/Z4AnnotationTools.cs`
- `src/ZG.Mcp.Revit/Tools/Z4ScheduleExportTools.cs`
- `tests/ZG.Mcp.Core.Tests/Z7aTests.cs` (new)
- `README.md`
- `.agents/skills/zg-mcp-worker/SKILL.md`
- `docs/reports/Z7a.md` (new)

## Build and Test Results
- `ZG.Mcp.Revit` `Release R22`: succeeded, 0 warnings, 0 errors
- `ZG.Mcp.Revit` `Release R23`: succeeded, 0 warnings, 0 errors
- `ZG.Mcp.Revit` `Release R24`: succeeded, 0 warnings, 0 errors
- `ZG.Mcp.Revit` `Release R25`: succeeded, 0 warnings, 0 errors
- `ZG.Mcp.Revit` `Release R26`: succeeded, 0 warnings, 0 errors
- `ZG.Mcp.Revit` `Release R27`: succeeded, 0 warnings, 0 errors
- `ZG.Mcp.Shim` `Release`: succeeded, 0 warnings, 0 errors
- `ZG.Mcp.Core.Tests` `Release`: **163 passed, 0 failed, 0 skipped** (all existing tests untouched + new `Z7aTests` written failing-first and now passing, including `new Transaction(` and `ReferenceEquals(` source guards, 400-iteration concurrent `TryStart`/`TryCancel` race test, 20-entry `OperationTracker` cap, elbow selection/suggestions, 0/0.5/1/5/24/25/26 mm X/Y/Z snapping, and imperial/metric/mixed size parsing).

## What Only Live Revit Can Prove
No live Revit instance was run during Z7a. Live testing in Revit (e.g., by Astra) is required to verify:
1. Triggering a real Revit `FailureSeverity.Error` (e.g., opposite-direction pipe/duct modification) returns `REVIT_FAILURE` immediately without opening a modal error dialog or hanging the API thread, in both normal execution and `dry_run: true`, while leaving the document and undo stack completely unchanged.
2. Triggering a non-failure Revit `TaskDialog`/`MessageBox` during a tool call auto-dismisses it and surfaces its id/text in `warnings`, while user-triggered Revit dialogs outside tool calls remain completely interactive.
3. A deliberately slow (>60 s) Revit operation returns `STILL_RUNNING` with an `operationId` while `get_operation` responds immediately off the Revit thread with `running` and then `done` once Revit finishes, and a queued item behind it times out with `REVIT_BUSY` and never executes.
4. `revit_status` reports `isActive: true` on the active document and `open_view` switches views without `DOCUMENT_NOT_ACTIVE`.
5. `create_ducts` (Imperial template without `ductType`), `create_pipes`, and `route_between` auto-select elbow-capable types, report `NO_FITTING` suggestions when forced onto a no-elbow type, snap <25 mm axis offsets while honestly reporting `startConnected`/`endConnected`/`startGapMm`/`endGapMm` + warnings when an end stays disconnected, and keep the route intact when an endpoint `SubTransaction` rolls back.
6. `place_mep_equipment` places Plumbing Equipment families (e.g., Water Heater) in Revit 2023+ models.

## Lessons recorded
Added four general rules to `.agents/skills/zg-mcp-worker/SKILL.md`:
- **Single failure-safe transaction gateway**: Never call `new Transaction(` outside `RevitTransactionHelper`; all write and rolled-back scratch transactions attach non-modal `IFailuresPreprocessor`, and `dry_run` uses `TransactionGroup` -> `Transaction.Commit` -> group `RollBack` (enforced by unit test grep).
- **Revit wrapper equality**: Never use `ReferenceEquals` on Revit API objects (`Document`, `View`, `Element`, etc.) because Revit returns fresh managed wrappers; always use `.Equals(...)` (enforced by unit test grep).
- **Dialog dismissal & honest timeouts**: Dismiss `DialogBoxShowing` only while a tool executes on Revit's API thread, and use atomic `WorkItemStateMachine` + `OperationTracker` (`get_operation` off-thread) to separate `REVIT_BUSY` (not started) from `STILL_RUNNING`.
- **R22 category compatibility**: `BuiltInCategory.OST_PlumbingEquipment` was introduced in Revit 2023 and does not exist in R22; guard with `#if !REVIT2022`.

Z7a DONE
