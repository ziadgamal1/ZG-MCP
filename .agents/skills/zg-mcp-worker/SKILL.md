---
name: zg-mcp-worker
description: Workspace build, test, and architecture rules for working on D:\ZG-MCP (ZG MCP Revit server).
---

# ZG MCP Worker Rules

## Environment & Build Commands

- .NET SDKs live in `C:\Users\ziad\.dotnet` (.NET 8 and .NET 10). Always prepend `C:\Users\ziad\.dotnet` to `PATH`.
- If NuGet fails with `Value cannot be null (path1)`, set:
  ```powershell
  $env:ProgramData = 'C:\ProgramData'
  $env:ProgramFiles = 'C:\Program Files'
  ${env:ProgramFiles(x86)} = 'C:\Program Files (x86)'
  ```
- Build Revit add-in per target (`R22`, `R23`, `R24` -> `net48`; `R25`, `R26` -> `net8.0-windows`; `R27` -> `net10.0-windows`):
  ```powershell
  & 'C:\Users\ziad\.dotnet\dotnet.exe' build src\ZG.Mcp.Revit\ZG.Mcp.Revit.csproj -c "Release R24"
  ```
- Build shim:
  ```powershell
  & 'C:\Users\ziad\.dotnet\dotnet.exe' build src\ZG.Mcp.Shim\ZG.Mcp.Shim.csproj -c Release
  ```
- Run unit tests (Core + Shim):
  ```powershell
  & 'C:\Users\ziad\.dotnet\dotnet.exe' test tests\ZG.Mcp.Core.Tests\ZG.Mcp.Core.Tests.csproj -c Release
  ```
- Run smoke test (no-Revit check runs offline; `--live` requires running Revit with server started):
  ```powershell
  python tests\smoke\smoke.py
  python tests\smoke\smoke.py --live
  ```
- Build Windows installer exe (Inno Setup 6 at `%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe`):
  ```powershell
  .\deploy\build-installer.ps1 -Version 0.1.0
  ```
- Single-source version lives in `Directory.Build.props` (`ZgMcpVersion`); do not hardcode versions in `.csproj` or C#.
- Revit 2024 is at `D:\Autodesk\Revit 2024`; agents cannot launch Revit—the user tests live Revit behavior.

## Hard Architecture Rules

1. **No Revit, no MCP**: The MCP server lives inside `ZG.Mcp.Revit` only while Revit runs and the user clicked Start. `zg-mcp.exe` never answers MCP methods itself—if no live Revit session responds to `/health` with matching PID, it writes to stderr and exits code `2` before `initialize`; if Revit exits mid-session, it exits code `3`.
2. **Revit API thread only**: Every Revit API call inside tools MUST run through `RevitDispatcher.ExecuteOnRevitThreadAsync` (single `ExternalEvent` queue, 60 s timeout -> `REVIT_BUSY`). Never call Revit API on HTTP listener threads.
3. **Version compat layer**: Never access `ElementId.IntegerValue` or `ElementId.Value` directly in tool code. Always use `ZG.Mcp.Revit.Compat.RevitCompat` (`GetIdValue`, `CreateElementId`, `IsValidId`).
4. **Uniform result & error shapes**:
   - Ok: `{ ok: true, summary, data, warnings }` (returned in `content[0].text` + `structuredContent`, `isError: false`, capped at 16 KB).
   - Error: `{ ok: false, code, message, fix }` (`isError: true`).
5. **External units**: All lengths/coordinates in **mm** (`UnitConverter`), angles in degrees, flat JSON Schemas, one-line "when to use" + example call in every tool description.
6. **Zero warnings**: Keep all configurations (R22–R27), Core, Shim, and Tests building with 0 errors and 0 warnings. Do not commit unless explicitly told.
7. **Single failure-safe transaction gateway**: Never call `new Transaction(` outside `RevitTransactionHelper`. Every write and rolled-back scratch transaction must attach non-modal `IFailuresPreprocessor` (`SetForcedModalHandling(false)`, `SetClearAfterRollback(true)`, delete warnings, roll back on `Error`/`DocumentCorruption`). Dry runs must execute `TransactionGroup` -> `Transaction.Commit` -> group `RollBack` so Revit runs real failure checks. A unit test greps `src/ZG.Mcp.Revit` to enforce this.
8. **Revit wrapper equality**: Never use `ReferenceEquals` on Revit API objects (`Document`, `View`, `Element`, etc.) because the Revit API returns new managed wrappers on each call; always use `.Equals(...)`. A unit test greps `src/ZG.Mcp.Revit` for `ReferenceEquals(`.
9. **Dialog dismissal & honest timeouts**: `UIControlledApplication.DialogBoxShowing` may only dismiss dialogs (Cancel/Close) while a tool is actively executing on Revit's API thread, recording dialog id + text as warnings (appended to `Warnings` on OK and to `Message` on errors via `RevitFailureHelper.AttachDialogWarnings`); never touch dialogs belonging to the user. Queued work items use atomic `WorkItemStateMachine` (`Queued -> Running -> Done` or `Queued -> Cancelled`) so timeouts distinguish `REVIT_BUSY` (not started, safe to retry) from `STILL_RUNNING` (running, do NOT retry, poll `get_operation` off the Revit thread).
10. **R22 category compatibility**: `BuiltInCategory.OST_PlumbingEquipment` was introduced in Revit 2023 and does not exist in Revit 2022; always guard it with `#if !REVIT2022`.
11. **Pre-dispatch schema validation & strict IDs**: `McpServer` validates and normalizes every `tools/call` against its registered `InputSchema` (`ToolArgumentValidator`, aliases `dryRun`->`dry_run` and `ids`->`elementIds` only when the schema declares the target) before running any handler, and rejects id-less `tools/call` notifications (journaled, never executed). Keep schemas in sync with every `args?["..."]` read by handlers (`AllRegisteredToolSchemas_DeclareEveryArgumentReadByHandlers` enforces this across all 66 tools). Never drop invalid IDs: parse ElementId arrays with `RevitModellingHelpers.TryParseElementIds` (`ElementIdParser`) so bad entries fail with `INVALID_ID`, explicit empty arrays never fall back to category/all, and missing elements return `NOT_FOUND`.
12. **Document/view binding & safe writes**: Resolve documents via `DocumentResolver` (`AMBIGUOUS_DOCUMENT` with full paths on duplicate title/filename; full path accepted; exact title beats filename), emit `document` (title) on every write result (`RevitTransactionHelper`), and only take `ActiveUIDocument.ActiveView` when `activeView.Document.Equals(doc)`. Default bulk parameter edits (`set_parameters`) to atomic rollback unless `allowPartial: true`, check `Parameter.Set` bool returns, plan pipe slopes per connected unbranched run via `SlopeRunPlanner` (`AMBIGUOUS_RUN` on branches/loops), and verify `purge_unused_family_types` post-delete cascades (`IN_USE` + rollback on unexpected deletions).
13. **Z7c robustness invariants**:
    - `ResultSizer.CapPayload` preserves `get_operation` envelopes (`status`, `operationId`, `result.ok`, `result.code`, prefix of `message`/`fix`) and only trims inner detail; `OperationTracker` forwards image blocks on late `view_capture` polls.
    - `WorkQueueDispatcher<TContext>` owns timeout/cancel/late-completion arbitration and publishes completed results synchronously into `OperationTracker` (avoiding `TaskCreationOptions.RunContinuationsAsynchronously` publication lag).
    - `TransactionLifecycle` owns every `Transaction` before starting/configuring failure handling, checks `TransactionGroup` start/rollback statuses, and maps `TransactionStatus.Pending` to `COMMIT_PENDING` (never "nothing was changed"). Source guards forbid both unqualified and namespace-qualified `new ...Transaction(` outside `RevitTransactionHelper.cs`.
    - `OnDialogBoxShowing` checks both `OverrideResult` booleans and reports "could not be closed" when both return `false`.
    - MEP routing keeps connector profile separate from dimensions, never crosses duct shapes on auto-selection (`TYPE_NOT_FOUND` listing loaded shapes/types), validates domain-specific type/size arguments and id/name conflicts/ambiguous short names before planning, uses size-aware elbow routing rules, counts geometric elbow takeoff at both ends of every leg (warning rather than refusing in the uncertain band while keeping the 25 mm snap rule separate), and verifies `route_between` endpoint connections after `doc.Regenerate()` with `null` for unavailable gaps.
14. **Z7d invariants (rooms/scope boxes/stairs/tees/circuits/double-back)**:
    - Spatial elements (`Room`, `Area`, `Space`) use `NewRoomTag(LinkElementId, UV, viewId)` / `NewAreaTag` / `NewSpaceTag` and produce `SpatialElementTag` (not `IndependentTag`); collect both when checking already-tagged elements and occupied tag boxes. Returning 0 tags with >=1 failure must return `TAG_FAILED`, whereas all-already-tagged returns `ok` with 0 new tags.
    - View crop transforms (`TransformWorldBoxToViewLocal`, `TransformViewBoxToWorld`) must project all 8 bounding-box corners (never 2) for rotated plans and sections; `crop_view` refuses Scope Box-controlled views (`SCOPE_BOX_CONTROLS_CROP`) unless `detachScopeBox: true`, checks view template control (`GetNonControlledTemplateParameterIds`), and verifies the regenerated crop within 5 mm (`CROP_NOT_APPLIED`). `view_capture` detaches any Scope Box inside its rolled-back transaction.
    - `StairsEditScope` + inner transaction runs via `RevitTransactionHelper.RunInStairsEditScope` (`TransactionLifecycle.RunInEditScope`), keeping the single `new Transaction(` source guard and cancelling the scope on any inner/scope failure or `dry_run`.
    - `Connector` in Revit 2022–2027 does not expose `.Voltage` or `.PolesNumber`; read electrical voltage/poles via `MEPFamilyConnectorInfo.GetConnectorParameterValue(new ElementId(BuiltInParameter.RBS_ELEC_VOLTAGE / RBS_ELEC_NUMBER_OF_POLES))` with instance/type parameter fallback, and panel distribution system via `(panel.MEPModel as ElectricalEquipment)?.DistributionSystem` with `RBS_FAMILY_CONTENT_DISTRIBUTION_SYSTEM` fallback.
    - `route_between` refuses (`INVALID_GEOMETRY`) any route whose first or last leg doubles back (>105° turn into its own element) and suggests an opposite open connector if one exists.
15. **Z7e release-blocker invariants**:
    - `WorkQueueDispatcher<TContext>.EnqueueAndWaitAsync` catches exceptions thrown by `signalWorker`: atomically cancels queued work and returns `REVIT_BUSY` ("nothing was executed", never runs on later drains), or follows the normal completion/`STILL_RUNNING` path if a drain already started it.
    - `SlopeRunPlanner` run traversal (`FindConnectedSelectedPipesAtEnd` and `WalkConnectedCurveRun` for `wholeRun`) crosses only same-kind fittings/accessories (and direct curve-to-curve), stopping at equipment or any other owner; `TryPlan` preserves any real vertical height offset across a fitting exceeding horizontal slope + tolerance instead of pulling pipes together.
    - `MepHelpers.TryApplyCurveSize` (`MepResizeHelper.TryApplyDimensionsAtomically`) applies all dimensions of one element in one `SubTransaction`, regenerates and checks read-back, rolls back all dimensions together on any failure, and checks `SubTransaction.RollBack()` status. `size_and_slope` rolls back all segments by default unless `allowPartial: true`, and MEP creation paths (`create_pipes`, `create_ducts`, `create_cable_trays`, `create_conduits`, `route_between`, `tee_into`) fail instead of continuing with default sizes.
    - `ToolArgumentValidator` validates both alias and canonical values first, compares integers with exact `Int64`/`decimal` arithmetic (no double tolerance, no `OverflowException` on `9223372036854775808.0`), treats `null` in either spelling as not given, and `McpServer` wraps validation inside the normal error envelope.
    - `TransactionLifecycle` (`RunWrite`, `RunRolledBack`, `RunInEditScope`) and `SubTransaction` rollbacks check every rollback/cancel status and return `ROLLBACK_PENDING` whenever rollback is not confirmed `RolledBack`; "nothing was changed" / "rolled back" text is appended only after rollback is confirmed.
    - `SafeJson` parses JSON with `DateParseHandling.None` and `FloatParseHandling.Decimal` (with double fallback only on >decimal overflow) across server, shim, session store, user settings, and JSON config editor. `view_capture` treats `highlight_ids: []` as no highlight, orthogonal routing also tries `x_z_y` and `y_z_x`, and `purge_unused_family_types` collects instance `ElementId` parameter references as used types.
