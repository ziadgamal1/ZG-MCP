# Z7b Report: Never edit the wrong thing, never edit by surprise

Source brief: `docs/tasks/Z7b-safe-edits.md` (audit findings B, C, D, F, G from `docs/reports/Z7T1-audit.md`).
No Revit instance was started during this task; all runtime behavior inside Revit awaits Astra's live Revit verification.

## Changes by section

### 1. Pre-dispatch argument validation, aliases, and notification rejection
- Added `src/ZG.Mcp.Core/ToolArgumentValidator.cs` and wired it into `McpServer.HandleToolCallAsync` before any tool handler executes.
- Rejects unknown top-level arguments, missing required arguments, wrong JSON types, values outside `enum`, and invalid nested object properties / array items (`minItems`, `maxItems`, item schemas) with `INVALID_PARAMS`, naming the offending argument, closest valid name, and valid list.
- Normalizes aliases in one place (`dryRun` -> `dry_run`, `ids` -> `elementIds`) only when the target property exists in the tool's schema; rejects conflicting values when both spellings are supplied.
- Accepts whole-number floats (e.g. `5.0`) for `integer` schema fields (normalizing them to `long`) and treats JSON `null` on optional arguments as omitted (while rejecting `null` on required arguments).
- Updated `McpServer.HandleToolCallAsync` so any `tools/call` without a JSON-RPC `id` (notification) is never executed and is written to `AuditJournal` (and `_onCallCompleted`) as rejected (`Code = "NOTIFICATION_REJECTED"`).
- Added the schema walk test `AllRegisteredToolSchemas_DeclareEveryArgumentReadByHandlers` in `tests/ZG.Mcp.Core.Tests/Z7bTests.cs`, covering all 62 registered tools (`Z0` inline schemas + `Z1..Z6a` shared schemas) and transitive `JObject args` helper calls.

### 2. All-or-nothing ElementId list parsing
- Added `ElementIdParser` (`TryParse` and `TryParseSingle`) in `src/ZG.Mcp.Core/SafeEditHelpers.cs` and `RevitCompat.Supports64BitIds` in `src/ZG.Mcp.Revit/Compat/RevitCompat.cs`.
- Replaced `RevitModellingHelpers.ParseElementIds` with `RevitModellingHelpers.TryParseElementIds` + `BuildMissingElementsError`, and deleted both `RevitModellingHelpers.ParseElementIds` and the private duplicate `Z1ViewTools.ParseElementIds`. Guarded by `SourceGuard_OldParseElementIdsDeletedEverywhereInRevitProject`.
- Fails on the first invalid entry with `INVALID_ID`, reporting parameter name, index, offending value, and the supported range for the running Revit version (`1..2147483647` on R22–R23, `1..9223372036854775807` on R24–R27).
- Converted all callers across `Z1ViewTools.cs` (`isolate_elements`, `view_capture`, `TryResolveWorldBboxFromArgs`), `Z2ModifyTools.cs` (`modify_elements`, `change_type`, `delete_elements`), `Z3MepEditTools.cs` (`size_and_slope`, `insulate`, `place_supports`), `Z4AnnotationTools.cs` (`tag_elements`, `dimension_elements`), and `Z4ScheduleExportTools.cs` (`export`).
- Explicitly provided lists (including empty `[]`) never fall back to `category`, `categories`, `system`, `allSheets`, or whole-model scope. Missing element IDs fail with `NOT_FOUND` listing all missing IDs.

### 3. Document and view resolution
- Added `DocumentResolver` and `OpenDocumentInfo` in `src/ZG.Mcp.Core/SafeEditHelpers.cs` and wired `Z0Tools.ResolveDocument` to use it.
  - Accepts full document path (normalizing `/` and `\`).
  - Exact title match takes precedence over filename match.
  - Multiple matching open documents (by title, filename, or path) return `AMBIGUOUS_DOCUMENT` listing full paths.
- Added `document` (resolved `doc.Title`) to every write result centrally in `RevitTransactionHelper.ExecuteWriteTransaction` (both normal writes and `dry_run: true`), plus write paths that return `ToolResult.Ok` outside `RunWrite` (`purge_unused_family_types` zero-match return, `export`, and `load_family`/`reload_family` via `BuildLoadedFamilyPayload`).
- Restricted active-view fallback in `Z1ViewTools.HandleCreateView` (`kind == "elevation"`) and `Z6aFamilyTools.HandlePlaceFamilyInstance` (`ViewBased` / `CurveBasedDetail`) so `ActiveUIDocument.ActiveView` is used only when `activeView.Document.Equals(doc)`.

### 4. `set_parameters` atomic by default and `Parameter.Set` checks
- Added `ParameterBatchHelper.BuildResult` in `src/ZG.Mcp.Core/SafeEditHelpers.cs` and optional `allowPartial` boolean to `Z2ToolSchemas.SetParameters`.
- `Z2ModifyTools.HandleSetParameters` now rolls back all updates on any per-item error by default (`allowPartial: false`), returning `data.errors` and a `fix` stating nothing was changed. Passing `allowPartial: true` retains the previous partial-commit behavior.
- `Z2ModifyTools.TrySetParameterValue` now checks the `bool` returned by every `Parameter.Set(...)` call (`String`, `Integer`, `Double`, `ElementId`) and reports a per-item error when Revit returns `false`.

### 5. `size_and_slope` connected-run planning and verified counts
- Added `SlopeRunPlanner`, `PipeSegmentInput`, and `SlopedPipeUpdate` in `src/ZG.Mcp.Core/SlopeRunPlanner.cs`.
  - Chains elevations only through real MEP connections (`MepHelpers.GetConnectedPipeIdsAtEnd`, traversing intermediate fittings/accessories without crossing unselected curves) or coincident endpoints within `1.0 mm`.
  - Follows each connected run from its first open end in input order, respecting endpoint orientation (including reversed pipes).
  - Keeps disconnected runs at their own start elevations.
  - Rejects branches and closed loops inside the selected set with `AMBIGUOUS_RUN` before opening a transaction.
- `Z3MepEditTools.HandleSizeAndSlope` returns `INVALID_ELEMENT` when slope is requested with no `Pipe` in the selection.
- Added `MepHelpers.TryApplyCurveSize` and `MepHelpers.TrySetDoubleParam` so read-only, unavailable, refused (`!Parameter.Set`), or throwing size updates are reported per element in `data.sizeErrors` (and slope failures in `data.slopeErrors`), and `sizedCount` / `slopedCount` count only verified updates.

### 6. `purge_unused_family_types` full usage scan and post-delete cascade guard
- Added `PurgeSafetyHelper` and `PurgeDeletedElementInfo` in `src/ZG.Mcp.Core/SafeEditHelpers.cs`.
- `Z6aFamilyTools.HandlePurgeUnusedFamilyTypes` now collects used type IDs across all non-type elements in the document (`WhereElementIsNotElementType()`, including tags, annotations, detail items, and nested `FamilyInstance.GetSubComponentIds()`), plus `ElementType` ElementId parameters and `MEPCurveType.RoutingPreferenceManager` part references.
- Snapshots dependent element metadata (`GetDependentElements(null)`) before calling `doc.Delete(targetIds)`. After `Delete`, any deleted ID that is not a purged `FamilySymbol`, its parent `Family`, or an uncategorized non-view internal sub-element rolls back the transaction and returns `IN_USE` with the unexpected dependent IDs.

### 7. Dismissed dialogs appended on failed calls
- Added `RevitFailureHelper.AttachDialogWarnings` in `src/ZG.Mcp.Core/RevitFailureHelper.cs` and wired `RevitDispatcher.Execute` to call it for both `Ok` and `Error` results.
- On `Ok`, dismissed dialog warnings are added to `result.Warnings`. On `Error`, they are appended to `result.Message` while preserving `Code`, `Fix`, and `Data`.

## Schemas corrected by the walk test (and Z7b requirements)
- `src/ZG.Mcp.Core/Z3ToolSchemas.cs`:
  - `route_between`: added `diameterMm`, `widthMm`, `heightMm` (read via `MepHelpers.TryResolveSizeArgs`).
  - `create_cable_trays`: added `diameterMm` (read via `MepHelpers.TryResolveSizeArgs`).
  - `place_mep_equipment`: enabled `includeHostFace: true` so `hostId` is declared (read by `HandlePlaceMepFamily`).
- `src/ZG.Mcp.Core/Z2ToolSchemas.cs`:
  - `set_parameters`: added `allowPartial` (`boolean`) and updated `updates[].value` `type` from `"string"` to `["string", "number", "boolean"]` so strict nested validation matches handler behavior.

## Files changed
- `src/ZG.Mcp.Core/ToolArgumentValidator.cs` (new)
- `src/ZG.Mcp.Core/SafeEditHelpers.cs` (new)
- `src/ZG.Mcp.Core/SlopeRunPlanner.cs` (new)
- `src/ZG.Mcp.Core/McpServer.cs`
- `src/ZG.Mcp.Core/RevitFailureHelper.cs`
- `src/ZG.Mcp.Core/Z2ToolSchemas.cs`
- `src/ZG.Mcp.Core/Z3ToolSchemas.cs`
- `src/ZG.Mcp.Revit/Compat/RevitCompat.cs`
- `src/ZG.Mcp.Revit/Dispatch/RevitDispatcher.cs`
- `src/ZG.Mcp.Revit/Tools/RevitTransactionHelper.cs`
- `src/ZG.Mcp.Revit/Tools/RevitModellingHelpers.cs`
- `src/ZG.Mcp.Revit/Tools/MepHelpers.cs`
- `src/ZG.Mcp.Revit/Tools/Z0Tools.cs`
- `src/ZG.Mcp.Revit/Tools/Z1ViewTools.cs`
- `src/ZG.Mcp.Revit/Tools/Z2ModifyTools.cs`
- `src/ZG.Mcp.Revit/Tools/Z3MepEditTools.cs`
- `src/ZG.Mcp.Revit/Tools/Z4AnnotationTools.cs`
- `src/ZG.Mcp.Revit/Tools/Z4ScheduleExportTools.cs`
- `src/ZG.Mcp.Revit/Tools/Z6aFamilyTools.cs`
- `tests/ZG.Mcp.Core.Tests/Z7bTests.cs` (new)
- `.agents/skills/zg-mcp-worker/SKILL.md`
- `docs/reports/Z7b.md` (new)

## Build and test results
- `ZG.Mcp.Revit` (`Release R22`): **0 warnings, 0 errors**
- `ZG.Mcp.Revit` (`Release R23`): **0 warnings, 0 errors**
- `ZG.Mcp.Revit` (`Release R24`): **0 warnings, 0 errors**
- `ZG.Mcp.Revit` (`Release R25`): **0 warnings, 0 errors**
- `ZG.Mcp.Revit` (`Release R26`): **0 warnings, 0 errors**
- `ZG.Mcp.Revit` (`Release R27`): **0 warnings, 0 errors**
- `ZG.Mcp.Shim` (`Release`): **0 warnings, 0 errors**
- `ZG.Mcp.Core.Tests` (`Release`): **182 passed, 0 failed, 0 skipped, 0 warnings** (all existing tests untouched and passing + 18 new Z7b tests written failing-first and now passing).

## What only live Revit can prove
- End-to-end execution of `create_walls` with `dryRun: true` and unknown arguments through the live add-in HTTP/MCP pipeline, verifying no walls are created in the model.
- Mixed valid + out-of-range ElementIds (`> int.MaxValue` on R22–R23, negative/missing on R22–R27) in `delete_elements`, `tag_elements`, `isolate_elements`, `insulate`, and `export`, verifying zero partial deletions or category fallbacks.
- Two simultaneously open Revit projects sharing a title or filename: verifying `AMBIGUOUS_DOCUMENT` paths, full-path targeting, `document` field on write results, and cross-document active-view isolation for `create_view` (`elevation`) and `place_family_instance`.
- `set_parameters` mixed valid + read-only/refused updates confirming true Revit transaction rollback by default (`allowPartial: false`) and partial commit under `allowPartial: true`, plus `Parameter.Set` returning `false` on constrained parameters.
- `size_and_slope` on real connected Revit pipes (including through elbows/couplings/tees, reversed pipes, separate runs, loops, and duct-only selections) verifying post-regeneration elevations and per-element size refusal reporting.
- `purge_unused_family_types` on a model containing used tags, annotations, detail items, nested shared families, and system/routing-preference family symbols, confirming none are purged and that any unexpected cascade rolls back with `IN_USE`.
- Live Revit `DialogBoxShowing` auto-dismissal during a failing tool call confirming the dismissed dialog text appears in the returned error `message`.

## Lessons recorded
Updated `.agents/skills/zg-mcp-worker/SKILL.md` (rules 9, 11, and 12) to document:
- Pre-dispatch schema validation and alias normalization (`ToolArgumentValidator`), rejection/journaling of id-less `tools/call` notifications, and keeping all 62 schemas synchronized with handler `args?["..."]` reads.
- Strict all-or-nothing ElementId parsing (`ElementIdParser` / `TryParseElementIds`) with no silent drops and no fallback from explicit lists to category/all.
- Ambiguity-safe document resolution (`DocumentResolver`), `document` reporting on every write result, `Equals`-guarded active view fallback, atomic default `set_parameters`, connected-run `SlopeRunPlanner`, post-delete `PurgeSafetyHelper`, and attaching dismissed dialogs to error messages via `RevitFailureHelper.AttachDialogWarnings`.

Z7b DONE
