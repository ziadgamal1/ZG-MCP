# Z7T3 release review

**Hold the release.** I found six blockers in the reviewed paths. The highest priority is a write that can run after the caller receives an error. A second risk is changing pipes across independent equipment ports.

Reviewed `c40f522..4ed551a` in `src` and `tests/ZG.Mcp.Core.Tests`, with `966f845` as the v1.1.0 baseline. References below use HEAD line numbers. I left product code unchanged and excluded the Z7d implementation from findings.

## Release findings

### 1. BLOCKER — A failed external event signal leaves a runnable write

`OperationTracker.cs:266–274,329–364` queues the action before calling `signalWorker()`. A false return attempts cancellation. An exception bypasses cancellation, waiting and operation registration. The adapter passes `_externalEvent.Raise()` directly at `RevitDispatcher.cs:87`. The handler catch at `McpServer.cs:264–272` reports `TOOL_ERROR`.

Exact reproduction in Core — enqueue a counter increment with a one-second timeout and `signalWorker: () => throw new Exception("raise")`. The task was already `Faulted`. Calling `Drain(1)` afterwards incremented the counter once. A later successful signal can therefore execute the supposedly failed write without a result or poll ID. Retrying can run a second copy. This proves the exception path, without assuming how often Raise throws in Revit. Test both a still-queued action and a drain that wins before the throw. The latter needs the normal completion or polling path.

### 2. BLOCKER — Independent equipment ports become one slope run

Select two pipes connected to separate ports of one mechanical equipment family, for example supply and return at different elevations. Use `size_and_slope` with both IDs, `slopePercent:1` and default `wholeRun:false`. `MepHelpers.cs:16–31,208–256` enqueues every connected connector on every intermediate non-curve owner except MEPSystem. It never tests whether the owner is a fitting or accessory, or whether the ports share a system. Two selected pipes produce exactly one neighbor each, so the branch check passes.

I fed the resulting links to `SlopeRunPlanner.TryPlan` at 10 per mille. Pipe 1 goes from (0,0,0) to (1000,0,0), pipe 2 from (1000,100,500) to (2000,100,500), with 1.end linked to 2.start. The planner returned elevations **0 → 10 and 11 → 21 mm**. Pipe 2 should retain its independent 500 mm start. `SlopeRunPlanner.cs:239–278` adds just the XY gap times the slope. `Z3MepEditTools.cs:471–490,522–564` assigns those lines and can commit successful edits even when another fails. Live constraints determine whether the move succeeds. The incorrect move request is deterministic. The older whole-run walk at `MepHelpers.cs:607–667` also crosses equipment, so test both selection modes.

### 3. BLOCKER — A failed rectangular resize can commit half the change

Use two rectangular ducts or trays and request `size:"400x250"`. On A let width change from 300 to 400 and height reject 250 (read-only, false Set or caught exception). Let B accept both. `MepHelpers.cs:185–201,738–764` writes width before checking height. `Z3MepEditTools.cs:500–569` records A as failed, counts B and returns OK because the successful count is nonzero. There is no per-element rollback. A retains the new width and old height when that transaction commits. A successful slope in the same call also suffices. The size error list cannot be treated as a list of untouched elements.

Related creation path — `MepHelpers.cs:153–156` discards the failure result entirely. `Z3MepAnalysisTools.cs:412–418` and `Z3MepCreateTools.BuildMepRoute` can continue with default or partially set dimensions. Test a straight segment with no intermediate elbows so no subsequent fitting failure masks it.

### 4. BLOCKER — Conflicting ID aliases pass a destructive call

For an existing deletable element 12, send `delete_elements {"elementIds":[12],"ids":[12.0000000001],"dry_run":false}`. I verified that the actual schema and validator accept it. The fractional list alone would fail. `ToolArgumentValidator.cs:52–79,372–401` uses a double comparison with tolerance 1e-9 before validating either list and removes the alias. Even two distinct integers, 9007199254740992 and 9007199254740993, passed as equivalent. `ElementIdParser` sees only the canonical 12 and `Z2ModifyTools.cs:512–538` reaches Delete. Compare validated normalized integers exactly, including array entries.

### 5. BLOCKER — A rollback in progress is reported as complete

Run a non-preview atomic `set_parameters` batch with one successful update and one failed update. Have the started transaction return `Pending` from RollBack. With a fake `ITransactionHandle` and the real `ParameterBatchHelper.BuildResult`, I got “rolled back all updates” and “Nothing was changed in the model” despite the unconfirmed rollback. `SafeEditHelpers.cs:304–319` builds this text before rollback. `RevitFailureHelper.cs:309–314` discards the status and returns that text. The Revit adapter passes the status through at `RevitTransactionHelper.cs:87`. The same branch returns purge's IN_USE reassurance. Scratch rollback at lines 209–210 also ignores status. Pending **commit** has separate handling and the existing commit test misses this case. This proves a false assurance, not persistence of the pending edit.

### 6. BLOCKER — Valid timestamp strings fail schema validation

`set_parameters {"updates":[{"id":12345,"name":"Comments","value":"2026-12-26T12:00:00Z"}]}` is schema-valid. `McpServer.cs:67` uses default `JToken.Parse`, which converts the quoted ISO timestamp to a Date token. The actual validator returned `INVALID_PARAMS` at `updates[0].value`, “expected string or number or boolean, got date”. This affects other string fields such as text notes too. v1.1.0 passed the value through to the handler, which could stringify it (`Z2ModifyTools.cs:598–611`). Disable automatic date parsing at the wire boundary to preserve the original string.

## Other findings

* **LATER — Integer overflow bypasses the normal error envelope.** `elementIds:[9223372036854775808.0]` threw OverflowException in `ToolArgumentValidator.cs:347–353`. Double conversion rounds long.MaxValue up to the same value. Validation at `McpServer.cs:251` is outside the handler catch. This differs from the existing integer-token range test. Also, `dry_run:null,dryRun:true` conflicts before optional null removal. Test null with each alias in both directions.
* **LATER — v1.1.0 compatibility edges.** Numeric strings such as `elementIds:["12"]` formerly converted via `Value<long>()` and now fail strict integer validation. This matches the new type rule. String-valued parameter updates and size strings remain legal. `view_capture {"highlight_ids":[]}` now fails at `Z1ViewTools.cs:767–772` even though the schema has no minimum and empty highlighting has no broader write fallback. Explicit bounding boxes bypass ID parsing at lines 1071–1106, so a box plus invalid element IDs can still reach the handler's success path.
* **LATER — Incomplete route search after the size reorder.** With no obstacles, zero clearance, start (0,0,0) facing +X, end (95,95,2000) facing −Y, and round 100 mm size, the actual Core planner accepted the unsized call and refused the sized call with 95 available and 100 needed. `MepMath.cs:602–655,770–849` tries XYZ, YXZ, ZXY and ZYX. Each puts two elbows on a 95 mm leg. XZY needs only one on each short leg, above the 50 mm floor and inside the warning band. It never gets tried. Actual buildability requires a fitting with takeoff sufficiently below 95 mm and enough straight length. I cannot establish that for a loaded family offline.
* **LATER — Endpoint evidence can be incomplete.** `Z3MepAnalysisTools.cs:715–738,767–794` swallows peer enumeration errors and only records an explicit elbow ID. If ConnectTo inserts a fitting, or a peer throws before the relevant reference, `EndpointTruthEvaluator` can report disconnected despite a physical join. Its fitting check compares owner IDs without checking distinct fitting ports. Direct mutual pairs, missing-connector null gaps and regenerated measured gaps are handled. Recheck against committed connector graphs, especially auto-inserted fittings. No live false positive is claimed.
* **LATER — Purge cannot see every surviving reference.** `Z6aFamilyTools.cs:608–653,712–737,757–790` checks instance type IDs, type parameters and routing rules, but skips instance ElementId parameters. A family-type selector on an instance referencing a symbol with no placed instances is a candidate. If Revit clears that parameter without deleting the owner, the deleted-ID check cannot see the loss. The dependent allowlist also infers ownership from null category and no owner view plus class exclusions. Verify with an instance family-type parameter and compare its value before and after a disposable purge. Actual cascade behavior is unproven.

## Verification and final live run

I compiled an isolated offline probe from the Core sources with the installed .NET 8 SDK and SDK Newtonsoft.Json. The compiler emitted CS1701 for the SDK assembly reference. I removed the temporary probe. All **62/62** description examples passed the real validator using 57 shared schemas and five inline Z0 schema initializers. The schema walk alone checks argument names. It cannot expose wire-token conversion, alias precision or rollback status. I found no wrong index in the filtered document list or duplicate-title/path resolution. Omitting the document still binds at execution time. The normal queue timeout race has a single start transition and synchronized result registration. The signal exception above bypasses both protections.

`python -B tests/live/field_test.py --self-test` passed **20/20** offline. The new fake test detects area, category, watched-element and preview-ID leaks. `--list` exposes 31 cases. `git diff --check` passed. No live Revit calls, installs, network, product edits or commits. The supplied first-run results are prior evidence only.

Run on an idle disposable Full-permission ZGTEST project with a usable plan, assignable scope box, room tags, stair and railing types, pipe and duct routing parts, and a OneLevelBased electrical fixture with one free Power connector. The runner uses English category and parameter names. Missing schemas or prerequisites can skip cases. Inspect every skip before release.

* `05_rooms`, `11_room_tags` and `purge_preview` exercise category tagging, explicit room IDs, default visible rooms by view name, duplicate suppression, TAG_FAILED on an untaggable view, invalid tag type and tag inventory.
* `07_scope` checks named refusal, unchanged scope and crop after temporary region export, explicit detach, actual crop bounds and decoded region equality after detach.
* `09_stairs` and `09_landing` cover vector and degree directions, run and landing counts, railings, rise and extents, previews and invalid equal levels.
* `10_tee` and `10_duct_tee` cover existing branch and free-point creation, split and tap connectivity, both header ends, a parallel branch and proximity to an existing fitting. `11_circuit` checks a mixed invalid selection, invalid panel, preview, creation and duplicate assignment. No panel is required for the success path.
* `route_rollback` requires INVALID_GEOMETRY for start-only, end-only and both-end reversals. Snapshots include Revit-created Center Lines. Every new tool compares the area before and after previews and failures, supplemented by affected element or category checks. These checks cover observable model state only. Undo history, modal behavior and actual fitting availability still require Revit.

Z7T3 DONE
