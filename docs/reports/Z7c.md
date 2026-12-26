# Z7c Report: Review Fixes for Z7a

Source review: `docs/reports/Z7T2-review.md`  
Task brief: `docs/tasks/Z7c-review-fixes.md`  
Environment: offline Windows build/test host (no live Revit instance).

## Changes by item

1. **get_operation never loses the outcome (review #1, #8)**
   - `src/ZG.Mcp.Core/Pagination.cs`: Added `ResultSizer.CapOperationEnvelope` inside `ResultSizer.CapPayload` so operation poll envelopes (`data.operationId`, `data.status`, `data.startedUtc`, `data.completedUtc`, `data.result.ok`, `data.result.code`) always survive the 16 KiB size cap. Only inner detail (`data.result.data`, `data.result.warnings`, and long `message`/`fix`/`summary` strings) is shortened on UTF-8/surrogate boundaries, keeping leading prefixes of `message` and `fix`, appending `... [truncated]`, setting `data.result.truncated = true`, and recording a truncation warning.
   - `src/ZG.Mcp.Core/ToolResult.cs` & `src/ZG.Mcp.Core/OperationTracker.cs`: Added `ToolResult.OkWithImages` and forwarded `snapshot.Result.Images` in `OperationTracker.BuildGetOperationResult` so late `view_capture` polls emit real MCP `{"type":"image","data":...,"mimeType":...}` content blocks.

2. **Shape isolation and oval profile preservation (review #2)**
   - `src/ZG.Mcp.Core/MepRoutingSelection.cs`: Removed the cross-shape fallback in `MepRoutingSelection.SelectAutoType` so requesting a shape not present in the pool returns `null`. Added `BuildMissingShapeError` returning `TYPE_NOT_FOUND` naming both the requested shape and the loaded shapes/type labels.
   - `src/ZG.Mcp.Revit/Tools/MepHelpers.cs`: Wired `ResolveDuctType` to return `BuildMissingShapeError` when no type of `desiredShape` is loaded.
   - `src/ZG.Mcp.Revit/Tools/Z3MepAnalysisTools.cs`: Fixed `ExtractSizeFromConnector` so `ConnectorProfileType.Oval` preserves `MepShapeKind.Oval` instead of converting to `Rectangular`, and kept `connectorProfile` separate from `explicitSize` when choosing `desiredShape`.

3. **Sizes fit the domain, profile compatibility, and strict fractions (review #3, #9)**
   - `src/ZG.Mcp.Core/MepRoutingSelection.cs`: Added `MepRouteDomain`, `ValidateRouteDomainArgs` (rejecting rectangular/2D sizes on piping and conduit routes with `INVALID_PARAMS` before planning), and `ValidateSizeAgainstProfile` (rejecting rectangular/2D size with a round type and round size with a rectangular/oval type, while allowing 2D `WxH` with oval).
   - `src/ZG.Mcp.Revit/Tools/Z3MepAnalysisTools.cs`, `src/ZG.Mcp.Revit/Tools/Z3MepCreateTools.cs`, `src/ZG.Mcp.Revit/Tools/MepHelpers.cs`: Validated domain size arguments before planning in `route_between`, validated size against resolved/inherited duct profile in both `route_between` and `create_ducts`, and added defensive non-round rejection in `MepHelpers.TryApplyCurveSize` for `Pipe` and `Conduit`.
   - `src/ZG.Mcp.Core/MepMath.cs`: Tightened `TryParseImperialFraction` to require whole-number integer components (`long.TryParse(..., NumberStyles.None)`), positive numerator and denominator (`num > 0`, `den > 0`), and a finite value; tightened `TryParsePositiveDimension` to verify finiteness after multiplying by `25.4` and rounding (rejecting `1 1/Infinity"`, `1.5/2"`, `1e307in`, etc.).

4. **Elbow room and pre-plan type/size resolution (review #4)**
   - `src/ZG.Mcp.Core/MepMath.cs`: Added documented `ElbowTakeoffEstimate` and `MepMath.EstimateElbowTakeoff(size, turnAngleDeg, isVerticalTurn)` (`HardMinMm = 0.5 * minCrossSection * tan(angle / 2)` geometric lower bound; `NominalMm = 1.0 * inPlaneCrossSection * tan(angle / 2)` typical estimate), plus `MepMath.RouteNeedsElbow` and `OrthogonalRoutePlan.Warnings`. Updated `TryPlanOrthogonalRoute` to count both ends of every leg (including port elbows on single-leg and multi-leg routes), reject legs below `HardMinMm` with an error reporting both available and needed lengths, warn without refusing when a leg falls in the uncertain `[HardMinMm, NominalMm)` band (letting Revit decide), and keep the 25 mm axis-snap rule separate.
   - `src/ZG.Mcp.Revit/Tools/Z3MepAnalysisTools.cs`: Reordered `HandleRouteBetween` to resolve type and size before final orthogonal planning, pass `size`, `startDirection`, and `endDirection` into `TryPlanOrthogonalRoute`, and forward `plan.Warnings` to the tool result.

5. **Named types and domain type-arg guards (review #5, #7)**
   - `src/ZG.Mcp.Core/MepRoutingSelection.cs` & `src/ZG.Mcp.Revit/Tools/RevitModellingHelpers.cs`: Added `NamedTypeCandidate` and `ElementTypeResolver.Resolve` and wired `RevitModellingHelpers.ResolveElementType<T>` to it. Conflicting `typeId` + `typeName` now returns `INVALID_PARAMS`; ambiguous short names matching multiple families now return `AMBIGUOUS_TYPE` listing all matching `Family: Type` labels.
   - `src/ZG.Mcp.Core/MepRoutingSelection.cs` & `src/ZG.Mcp.Revit/Tools/Z3MepAnalysisTools.cs`: `ValidateRouteDomainArgs` rejects `ductType` outside HVAC and `pipeType` outside Piping—including CableTray and Conduit domains.

6. **Size-aware elbow selection and NO_FITTING suggestions (review #6)**
   - `src/ZG.Mcp.Core/MepRoutingSelection.cs`: Added `MepElbowRule`, `MepRoutingSelection.HasApplicableElbowRule`, and optional `size` parameter on `SelectAutoType` and `GetElbowCapableTypeNames` (preserving the any-valid-elbow check when `size == null`).
   - `src/ZG.Mcp.Revit/Tools/MepHelpers.cs`, `Z3MepCreateTools.cs`, `Z3MepAnalysisTools.cs`: Updated `HasValidElbowRule(MEPCurveType, MepSizeSpec)` to query `RoutingPreferenceManager.GetMEPPartId` with `RoutingCondition(MmToFeet(size.NominalMaxDimensionMm))` (with `ExtractElbowRules` `PrimarySizeCriterion` fallback) when `size != null`, extracted curve size in `BuildNoFittingFix` for size-aware `NO_FITTING` suggestions, and passed `size` into `ResolvePipeType`/`ResolveDuctType`.

7. **Dialog override honesty (review #10)**
   - `src/ZG.Mcp.Revit/Dispatch/RevitDispatcher.cs` & `src/ZG.Mcp.Core/RevitFailureHelper.cs`: Checked the boolean return of both `e.OverrideResult(Cancel)` and `e.OverrideResult(Close)` and updated `FormatDialogWarning(dialogId, text, dismissed)` to report `"Dismissed Revit dialog ..."` only when `dismissed == true`, otherwise `"Revit dialog '<id>' could not be closed..."` while preserving dialog ID and message text.

8. **Transaction edges and `COMMIT_PENDING`**
   - `src/ZG.Mcp.Core/RevitFailureHelper.cs` & `src/ZG.Mcp.Revit/Tools/RevitTransactionHelper.cs`: Added `TransactionLifecycle` (`ITransactionHost`, `ITransactionHandle`, `ITransactionGroupHandle`) so every `Transaction` is owned inside `using` before `Start()` and `ConfigureFailureHandling()` (ensuring rollback and disposal on exceptions), checks `TransactionGroup.Start()` and `TransactionGroup.RollBack()` statuses before returning dry-run results, and maps `TransactionStatus.Pending` to `COMMIT_PENDING` stating the outcome is unknown and must be checked (never claiming "nothing was changed").

9. **Endpoint truth after both connection attempts**
   - `src/ZG.Mcp.Core/MepRoutingSelection.cs` & `src/ZG.Mcp.Revit/Tools/Z3MepAnalysisTools.cs`: Added `EndpointConnectorSnapshot`, `EndpointConnectorPeer`, and `EndpointTruthEvaluator.Evaluate`. `HandleRouteBetween` checks both `SubTransaction.Start()` and `SubTransaction.Commit() == TransactionStatus.Committed`, runs `doc.Regenerate()` after both connection attempts, re-acquires fresh connector snapshots, reports `connected: true` only when the two connectors are mutually joined directly or through the same committed new fitting, measures final gaps after regeneration (preserving measured `0.0` on unconnected coincident ends), and emits JSON `null` (never `-1` or `0`) when a gap cannot be measured.

10. **Core dispatcher and qualified Transaction source guard**
    - `src/ZG.Mcp.Core/OperationTracker.cs` & `src/ZG.Mcp.Revit/Dispatch/RevitDispatcher.cs`: Moved queue/timeout/cancel/late-completion arbitration into `WorkQueueDispatcher<TContext>` with synchronous tracker publication under `item.TrackGate` (eliminating the async `ContinueWith` publication lag), and made `RevitDispatcher` a thin adapter over it.
    - `tests/ZG.Mcp.Core.Tests/Z7aTests.cs` & `tests/ZG.Mcp.Core.Tests/Z7cTests.cs`: Strengthened the raw transaction source guard regex to `\bnew\s+(?:global::)?(?:[A-Za-z_][A-Za-z0-9_]*\.)*Transaction\s*\(` so qualified forms such as `new Autodesk.Revit.DB.Transaction(` are caught across `src/ZG.Mcp.Revit`.

## Tests and fail-without-fix verification

All 221 tests in `tests/ZG.Mcp.Core.Tests` pass (including 26 new test cases in `tests/ZG.Mcp.Core.Tests/Z7cTests.cs`; all existing tests remain unweakened).

Each fix below was verified by temporarily removing/disabling the fix, confirming the listed test failed at runtime, and restoring the fix:

| Fix | Regression test(s) that fail without the fix | Verified failure without fix |
|---|---|---|
| 1 (cap preserves outcome) | `Z7cTests.Fix1_GetOperation_LargeErrorPreservesOutcomeAndShortensInnerDetail`, `Fix1_GetOperation_LargeOkResultPreservesEnvelopeAndMarksInnerDataTruncated` | `data.status` became `null` / payload exceeded cap when `CapOperationEnvelope` was removed |
| 1 (late image block) | `Z7cTests.Fix1_GetOperation_LateViewCaptureReturnsRealImageBlock` | `content.Count` was `1` (expected `2`, missing image block) when image forwarding was disabled |
| 2 (no cross-shape fallback) | `Z7cTests.Fix2_SelectAutoType_NeverFallsBackAcrossShapesAndBuildsInformativeError`, `Fix2_SelectAutoType_OvalConnectorSelectsOvalTypeEvenWhenRectExists` | Returned `Round Duct: Tees` instead of `null` when cross-shape fallback was re-enabled |
| 3 (domain rectangular guard) | `Z7cTests.Fix3_ValidateRouteDomainArgs_RejectsRectangularSizeOnPipeAndConduit` | Returned `null` (accepted rectangular size on Piping/Conduit) when domain guard was disabled |
| 3 (round/rect profile guard) | `Z7cTests.Fix3_ValidateSizeAgainstProfile_RejectsCrossProfileMismatchAndAllowsOval2D` | Returned `null` (accepted rectangular size on round duct) when profile check was disabled |
| 3 (strict fractions & overflow) | `Z7cTests.Fix3_SizeParsing_RejectsNonIntegerFractionsAndOverflow` | Accepted `1 1/Infinity"`, `1.5/2"`, `1/2.5"`, `1 1.5/2"`, `1e307in`, `1e307"`, `1e307x10in` |
| 4 (elbow takeoff & port ends) | `Z7cTests.Fix4_ElbowRoom_RejectsWhenBelowGeometricFloorReportingAvailableAndNeeded`, `Fix4_ElbowRoom_CountsBothEndsIncludingPortElbowAndSingleStraightLeg`, `Fix4_ElbowRoom_UncertainBandWarnsAndLetsRevitDecideWhile25MmSnapStaysSeparate` | `HardMinMm` returned `0` instead of `50` and 40 mm bend leg was not rejected when takeoff rule was disabled |
| 5 (id/name conflict) | `Z7cTests.Fix5_ElementTypeResolver_RejectsConflictingIdAndName` | Returned candidate id `10` instead of `null` (`INVALID_PARAMS`) when name mismatch check was disabled |
| 5 (ambiguous short name) | `Z7cTests.Fix5_ElementTypeResolver_RejectsAmbiguousShortNameListingFullLabels` | Silently returned first match instead of `AMBIGUOUS_TYPE` when short-name ambiguity check was disabled |
| 5 (`ductType`/`pipeType` domain) | `Z7cTests.Fix5_ValidateRouteDomainArgs_RejectsDuctTypeAndPipeTypeOutsideOwnDomain` | Accepted `ductType` on `Conduit` and `CableTray` when guard was restricted to `Piping` only |
| 6 (size-aware elbow rules) | `Z7cTests.Fix6_ElbowSelectionAndSuggestions_RespectSizeRestrictedRoutingRules` | Picked small-only type id `1` instead of id `2` for 100 mm when size filtering was bypassed |
| 7 (dialog dismissal truth) | `Z7cTests.Fix7_FormatDialogWarning_DistinguishesDismissedVsCouldNotBeClosed` | Output contained `"Dismissed"` for `dismissed: false` when branch was bypassed |
| 8 (tx own/rollback/dispose) | `Z7cTests.Fix8_TransactionLifecycle_DisposesAndRollsBackOnConfigureException` | `fakeTx.RolledBack` was `false` when rollback on configure exception was removed |
| 8 (dry-run group checks) | `Z7cTests.Fix8_TransactionLifecycle_ChecksDryRunGroupStartAndRollbackStatus` | Inner action still ran on failed `Start()` when group start status check was disabled |
| 8 (`COMMIT_PENDING`) | `Z7cTests.Fix8_TransactionLifecycle_PendingCommitReturnsCommitPendingWithoutNothingWasChanged` | Returned `REVIT_FAILURE` with `"Nothing was changed"` instead of `COMMIT_PENDING` |
| 9 (mutual endpoint truth) | `Z7cTests.Fix9_EndpointTruth_RequiresMutualDirectOrSameNewFittingLink` | Reported `Connected = true` for unrelated peers when mutual link check was relaxed |
| 9 (null unavailable gap) | `Z7cTests.Fix9_EndpointTruth_UnavailableGapIsNullAndZeroMeasuredGapIsPreserved` | Returned `-1.0` instead of `null` for unavailable gap |
| Dispatcher (before/after reg, 1x, late error & image) | `Z7cTests.Dispatcher_CompletionBeforeRegistration_ExecutesOnceAndReturnsResult`, `Dispatcher_CompletionAfterRegistration_ExecutesOnceAndDeliversLateErrorAndLateImage` | Poll stayed `"running"` instead of `"done"` when late tracker completion in `Drain` was removed |
| Source guard (`Autodesk.Revit.DB.Transaction(`) | `Z7cTests.SourceGuard_CatchesQualifiedAutodeskRevitDbTransactionAndChecksRevitSources`, `Z7aTests.SourceGuard_OnlyRevitTransactionHelperCreatesRawTransactions` | Both guards failed with non-empty violation list when `new Autodesk.Revit.DB.Transaction(` was injected into `MepHelpers.cs` |

## Build results

All targets built cleanly with **0 errors, 0 warnings**:

- `ZG.Mcp.Revit` (`Release R22`, `net48`): 0 warnings, 0 errors
- `ZG.Mcp.Revit` (`Release R23`, `net48`): 0 warnings, 0 errors
- `ZG.Mcp.Revit` (`Release R24`, `net48`): 0 warnings, 0 errors
- `ZG.Mcp.Revit` (`Release R25`, `net8.0-windows`): 0 warnings, 0 errors
- `ZG.Mcp.Revit` (`Release R26`, `net8.0-windows`): 0 warnings, 0 errors
- `ZG.Mcp.Revit` (`Release R27`, `net10.0-windows`): 0 warnings, 0 errors
- `ZG.Mcp.Shim` (`Release`, `net8.0`): 0 warnings, 0 errors
- `ZG.Mcp.Core.Tests` (`Release`, `net8.0`): 221 passed, 0 failed, 0 skipped, 0 warnings

## What only live Revit can prove

Because no live Revit process was executed during Z7c, the following runtime behaviors must be verified by Astra on live Revit:

1. **Real Revit `RoutingPreferenceManager.GetMEPPartId` behavior across pipe and rectangular/oval duct families**: confirming how Revit evaluates `RoutingCondition(NominalMaxDimensionMm)` for size-restricted elbow rules across R22–R27 and whether any family triggers the `PrimarySizeCriterion` fallback.
2. **Real elbow geometry in the uncertain takeoff band**: confirming that routes with legs between `0.5 * dim * tan(angle/2)` and `1.0 * dim * tan(angle/2)` emit warnings and succeed when Revit's loaded elbow family fits, while failing cleanly with `NO_FITTING` (and size-filtered suggestions) when it does not.
3. **Real `TransactionStatus.Pending`, `TransactionGroup` rollback, and undo-stack cleanliness**: verifying under live Revit failure scenarios that dry-run previews leave zero persistent model or undo-stack artifacts and that non-modal `Pending` commits surface `COMMIT_PENDING` without false rollback claims.
4. **Live `route_between` post-regenerate endpoint truth**: verifying against `get_element` after outer transaction commit when a snapped offset has opposed normals or when a second endpoint join shifts or breaks the first endpoint.
5. **Live `DialogBoxShowing` dismissal and dialog ownership**: verifying whether specific Revit dialogs honor `OverrideResult(Cancel/Close)` vs return `false`, and checking dialog attribution during nested message loops on the Revit UI thread.
6. **Live late `view_capture` and oversized failure polling**: confirming end-to-end MCP serialization over the shim/named pipe when a real Revit call exceeds timeout and completes late with PNG image blocks or >16 KiB failure output.

## Lessons recorded

- Recorded in `.agents/skills/zg-mcp-worker/SKILL.md` (rule #13):
  - `ResultSizer.CapPayload` must preserve `get_operation` envelopes and only trim inner detail; `OperationTracker` must forward image attachments on completed polls.
  - `TaskCompletionSource` with `RunContinuationsAsynchronously` causes `ContinueWith(..., ExecuteSynchronously)` to lag behind `Drain()` on the thread pool; synchronous publication under a per-item lock inside `WorkQueueDispatcher<TContext>` eliminates the transient `"running"` window after completion.
  - `TransactionLifecycle` owns transactions before start/configuration, validates `TransactionGroup` start/rollback statuses, and maps `Pending` to `COMMIT_PENDING`; raw transaction source guards must match namespace-qualified `new ...Transaction(`.
  - MEP routing must keep connector profile separate from dimensions, reject cross-shape fallbacks and domain/profile mismatches before planning, check size-applicable elbow rules, count both ends of every leg for elbow takeoff while warning (not refusing) in the uncertain band, and evaluate endpoint connectivity/gaps only after `doc.Regenerate()` with `null` for unavailable gaps.

Z7c DONE
