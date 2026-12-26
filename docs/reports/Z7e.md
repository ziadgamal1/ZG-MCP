# Z7e: Release Blockers Fix Report

All six release blockers from `docs/reports/Z7T3-review.md` and the three small follow-ups are implemented, unit-tested, revert-verified, and built cleanly across `Release R22`–`Release R27`, `ZG.Mcp.Shim`, and `ZG.Mcp.Core.Tests` with 0 errors and 0 warnings. No Revit session was started or called; all verification is offline against the real Core, Shim, and Revit-source code paths.

## Blockers Fixed & Revert-Verified Tests

### 1. Signal exception leaves a runnable write
- **Fix:** `src/ZG.Mcp.Core/OperationTracker.cs` (`WorkQueueDispatcher<TContext>.EnqueueAndWaitAsync`) catches any exception thrown by `signalWorker()`, attempts atomic `item.State.TryCancel()`, and returns `REVIT_BUSY` ("nothing was executed") if the item had not started (guaranteeing `Drain` skips it later). If a drain already claimed the item (`TryCancel()` returns `false`), execution falls through to the normal wait / completion / `STILL_RUNNING` arbitration path.
- **Failing tests with fix removed (verified by reverting the catch block and running `--filter FullyQualifiedName~Z7eTests.Blocker1_`):**
  - `Z7eTests.Blocker1_SignalWorkerThrows_WhileQueued_CancelsAtomicallyAndNeverRunsLater` — failed with uncaught `System.InvalidOperationException: raise failed` (leaving the queued item runnable).
  - `Z7eTests.Blocker1_SignalWorkerThrows_AfterDrainTookItem_FollowsNormalCompletionAndStillRunningPaths` — failed with uncaught `System.InvalidOperationException: raise threw after drain`.

### 2. Slope across equipment & real height difference across fittings
- **Fix:**
  - `src/ZG.Mcp.Core/SlopeRunPlanner.cs`: added `MepRunOwnerKind`, `CanTraverseThroughOwner`, `FindConnectedSelectedPipesAtEnd`, and `WalkConnectedCurveRun`. Pipe runs traverse only pipe fittings (`OST_PipeFitting`), pipe accessories (`OST_PipeAccessory`), and direct pipe-to-pipe links; any other owner (such as mechanical equipment) ends the run. Updated `SlopeRunPlanner.TryPlan` to preserve `origDeltaZ = nextEntryPt.Z - exitPt.Z` whenever `|origDeltaZ|` exceeds what the horizontal fitting slope explains (`max(coincidentToleranceMm, |expectedSlopeDeltaZ| + coincidentToleranceMm)`).
  - `src/ZG.Mcp.Revit/Tools/MepHelpers.cs` & `src/ZG.Mcp.Revit/Tools/Z3MepEditTools.cs`: wired `GetConnectedPipeIdsAtEnd` to `SlopeRunPlanner.FindConnectedSelectedPipesAtEnd` and `size_and_slope` `wholeRun: true` to `MepHelpers.WalkMepCurveRun` (`SlopeRunPlanner.WalkConnectedCurveRun`) instead of `WalkConnectedElements`.
- **Failing tests with fix removed (verified by reverting `CanTraverseThroughOwner` and the `origDeltaZ` check in `SlopeRunPlanner.cs` and running `--filter FullyQualifiedName~Z7eTests.Blocker2_`):**
  - `Z7eTests.Blocker2_SlopeRunPlanner_JoinedPipesWithHeightOffset_KeepsRealHeightDifferenceAcrossFitting` — failed (`Expected: 510, Actual: 11`, pulling Pipe 2 down by 499 mm).
  - `Z7eTests.Blocker2_RunTraversal_StopsAtEquipment_AllowsPipeFittingAccessoryAndDirectPipe` — failed (`Assert.Empty() Failure: Collection: [20]`, crossing equipment to Pipe 20).

### 3. Half a resize, `size_and_slope` atomicity, and creation-path sizing
- **Fix:**
  - `src/ZG.Mcp.Core/SafeEditHelpers.cs`: added `ISubTransactionHandle`, `ResizeDimensionOp`, `MepResizeHelper.TryApplyDimensionsAtomically` (applies all dimensions of one element in one `SubTransaction`, runs post-apply callback/`Regenerate()`, verifies every dimension read-back within tolerance, rolls back all dimensions together on any failure, and checks `SubTransaction.RollBack()` status), and `SizeSlopeBatchHelper.BuildResult` (rolls back all segments by default on any error; `allowPartial: true` keeps valid segments).
  - `src/ZG.Mcp.Core/Z3ToolSchemas.cs`: declared `allowPartial` (boolean) on `SizeAndSlope`.
  - `src/ZG.Mcp.Revit/Tools/RevitTransactionHelper.cs` & `MepHelpers.cs`: added `CreateSubTransactionHandle`; removed void `ApplyCurveSize`; updated `TryApplyCurveSize` to execute via `MepResizeHelper.TryApplyDimensionsAtomically` and propagate `ROLLBACK_PENDING` if SubTransaction rollback is unconfirmed.
  - `src/ZG.Mcp.Revit/Tools/Z3MepEditTools.cs`, `Z3MepCreateTools.cs`, `Z3MepAnalysisTools.cs`: `size_and_slope` defaults to atomic rollback unless `allowPartial: true`; `create_pipes`, `create_ducts`, `create_cable_trays`, `create_conduits` (`BuildMepRoute`), `route_between`, and `tee_into` fail immediately when the requested size is not applied instead of continuing with default sizes.
- **Failing tests with fix removed (verified by reverting the `RollBackSubTx` call and the `!allowPartial` atomic branch in `SafeEditHelpers.cs` and running `--filter FullyQualifiedName~Z7eTests.Blocker3_`):**
  - `Z7eTests.Blocker3_AtomicSingleElementResize_RollsBackBothDimensionsTogetherOnFailureOrMismatch` — failed (`subTx1.RolledBack` was `False`, leaving width mutated to 400).
  - `Z7eTests.Blocker3_SizeAndSlopeBatch_RollsBackAllByDefault_KeepsGoodWithAllowPartial` — failed (`atomicRes.IsOk` was `True` instead of rolling back).
  - Also covered: `Z7eTests.Blocker3_SizeAndSlopeSchema_DeclaresAllowPartial` and `Z7eTests.Blocker3_CreationPaths_DoNotSilentlyDiscardSizeApplicationErrors`.

### 4. Alias comparison, exact integer handling, overflow safety, and null aliases
- **Fix:**
  - `src/ZG.Mcp.Core/ToolArgumentValidator.cs`: added `TryExtractExactInt64` handling `long`, `int`, `BigInteger`, `decimal`, and `double` with exact bounds (`[-2^63, 2^63)` exclusive on upper bound for `double`) and zero tolerance; updated `NormalizeTopLevelAliases` so `null` in either spelling means "not given" and when both spellings are non-null both are schema-validated first and then compared with exact integer/decimal equality (`AreEquivalentJsonValues`, no `1e-9` double fudge).
  - `src/ZG.Mcp.Core/SafeEditHelpers.cs`: `ElementIdParser.TryParseOneToken` delegates to `ToolArgumentValidator.TryExtractExactInt64` so out-of-range floats/integers return `INVALID_ID` and never throw.
  - `src/ZG.Mcp.Core/McpServer.cs`: wrapped `ToolArgumentValidator.ValidateAndNormalize` in `try/catch` inside `HandleToolCallAsync` so validation stays inside the normal error envelope.
- **Failing tests with fix removed (verified by reverting `NormalizeTopLevelAliases`, `TryExtractExactInt64` upper bound, and `AreEquivalentJsonValues` in `ToolArgumentValidator.cs` and running `--filter FullyQualifiedName~Z7eTests.Blocker4_`):**
  - `Z7eTests.Blocker4_AliasComparison_RejectsFractionalAndNearEqualLargeIntegers_AcceptsExactWholeFloat` — failed (`delete_elements` with `ids:[12.0000000001]` reached the handler).
  - `Z7eTests.Blocker4_OutOfRangeNumbers_ReturnInvalidParamsOrInvalidId_NeverThrow` — failed with `System.OverflowException` in `Convert.ToInt64`.
  - `Z7eTests.Blocker4_NullInEitherAliasSpelling_MeansNotGiven` — failed (`dry_run:null, dryRun:true` rejected as conflict).

### 5. Rollback that is not confirmed (`ROLLBACK_PENDING`)
- **Fix:**
  - `src/ZG.Mcp.Core/RevitFailureHelper.cs`: added `BuildRollbackPendingResult` (`ROLLBACK_PENDING`: outcome unknown, check the model, do not retry) and `AppendConfirmedRollbackNote`. Updated `TransactionLifecycle.RunWrite`, `ExecuteWriteTransaction`, `RunRolledBack` (now returns `ToolResult` instead of `void`), `RunInEditScope` (verifying both inner transaction rollback status and `scope.Cancel()` / `!scope.IsActive` on dry run and every failure path), and `BuildCommitFailureResult` so every non-`RolledBack` rollback returns `ROLLBACK_PENDING`, and confirmed-rollback text ("Transaction rolled back; nothing was changed in the model.") is built only after rollback is confirmed.
  - `src/ZG.Mcp.Core/SafeEditHelpers.cs`, `src/ZG.Mcp.Revit/Tools/RevitTransactionHelper.cs`, `Z1ViewTools.cs`, `Z3MepEditTools.cs`, `Z3MepAnalysisTools.cs`, `Z4ScheduleExportTools.cs`: removed pre-rollback "nothing was changed" / "rolled back" wording from `ParameterBatchHelper.BuildResult`, `PurgeSafetyHelper.BuildInUseError`, and error returns inside `RunWrite` callbacks; checked `RunRolledBack` returns in `view_capture` and IFC `export`, and checked `SubTransaction.RollBack()` statuses in `TryConnectLegEnd` and `TryApplyCurveSize`.
- **Failing tests with fix removed (verified by reverting `TryConfirmRollBack` and `TryConfirmCancelScope` in `RevitFailureHelper.cs` and running `--filter FullyQualifiedName~Z7eTests.Blocker5_`):**
  - `Z7eTests.Blocker5_UnconfirmedRollback_SetParametersAndPurge_ReturnRollbackPendingWithoutFalseReassurance` — failed (`Expected: "ROLLBACK_PENDING", Actual: "READ_ONLY"`).
  - `Z7eTests.Blocker5_ScratchRunRolledBack_ReturnsRollbackPendingWhenNotConfirmed` — failed (`Assert.NotNull() Failure: Value is null`).
  - `Z7eTests.Blocker5_StairsEditScope_UnconfirmedInnerRollbackOrFailedCancel_ReturnsRollbackPending` — failed (`Expected: "ROLLBACK_PENDING", Actual: "INVALID_GEOMETRY"`).

### 6. Timestamps (`DateParseHandling.None`) & big-integer precision
- **Fix:**
  - `src/ZG.Mcp.Core/McpServer.cs`: added `SafeJson` (`DateParseHandling.None`, `FloatParseHandling.Decimal` with `Double` fallback only for >decimal overflow while preserving `DateParseHandling.None`) and wired `McpServer.HandleJsonAsync` to `SafeJson.ParseToken`.
  - Wired all other JSON read paths to `SafeJson`: `src/ZG.Mcp.Shim/ShimRunner.cs` (`CheckHealthAsync`), `src/ZG.Mcp.Core/SessionInfo.cs` (`SessionStore.TryReadSession`), `src/ZG.Mcp.Core/Clients/ConfigFileEditors.cs` (`JsonConfigEditor.TryParseRoot`, which reads user configs written back), and `src/ZG.Mcp.Revit/Settings/UserSettings.cs` (`UserSettings.Load`).
- **Failing tests with fix removed (verified by reverting `SafeJson.ParseTokenCore` to `DateParseHandling.DateTime` + `FloatParseHandling.Double` and running `--filter FullyQualifiedName~Z7eTests.Blocker6_`):**
  - `Z7eTests.Blocker6_IsoTimestampString_PassesThroughShimAndMcpServerAsExactString` — failed (`INVALID_PARAMS` at `updates[0].value`: `expected string or number or boolean, got date` across the full `ShimRunner` -> `McpServer` pipe).
  - `Z7eTests.Blocker6_BigIntegerFloatAndUserConfigTimestamps_HaveNoDateOrFloatSurprises` — failed (`9007199254740993.0` rounded to `9007199254740992` and passed alias check; ISO timestamp in user config mutated).

## Small Fixes
- **`view_capture` `highlight_ids: []`:** removed empty-array rejection in `src/ZG.Mcp.Revit/Tools/Z1ViewTools.cs` so `highlight_ids: []` means no highlight (`Z7eTests.Small1_ViewCapture_AllowsEmptyHighlightIdsArray`).
- **Orthogonal route planner:** added `x_z_y` and `y_z_x` candidates in `src/ZG.Mcp.Core/MepMath.cs` (`Z7eTests.Small2_OrthogonalPlanner_TriesXzyAndYzxOrders` verifies both the `(0,0,0) +X -> (95,95,2000) -Y` review case and symmetric `y_z_x`).
- **`purge_unused_family_types`:** collected `StorageType.ElementId` values of instance parameters (`el.Parameters`) in `src/ZG.Mcp.Revit/Tools/Z6aFamilyTools.cs` via `PurgeSafetyHelper.CollectUsedTypeIds` (`Z7eTests.Small3_Purge_CollectsInstanceParameterElementIds`).

## Existing Tests Updated (Asserted Pre-Z7e Blocker 5 Behaviour)
1. `Z7cTests.Fix8_TransactionLifecycle_ChecksDryRunGroupStartAndRollbackStatus` (`tests/ZG.Mcp.Core.Tests/Z7cTests.cs:546`): previously asserted `"TRANSACTION_FAILED"` when dry-run `TransactionGroup.RollBack()` returned `"Error"`. Updated to assert `"ROLLBACK_PENDING"`, matching Blocker 5's rule that every non-`RolledBack` rollback returns `ROLLBACK_PENDING`.
2. `Z7bTests.SetParameters_AtomicByDefaultAndAllowPartialSchema` (`tests/ZG.Mcp.Core.Tests/Z7bTests.cs:763`): previously asserted `ParameterBatchHelper.BuildResult(...)` directly contained `"nothing was changed"` before any rollback ran. Updated to assert the pre-rollback helper omits `"nothing was changed"` / `"rolled back"`, and that `RevitFailureHelper.AppendConfirmedRollbackNote(...)` appends `"nothing was changed"` after rollback confirmation.
3. `Z7bTests.PurgeSafetyHelper_AllowsPurgedTypeFamilyAndOwnSubElements_FlagsUnexpectedLiveDeletes` (`tests/ZG.Mcp.Core.Tests/Z7bTests.cs:912`): previously asserted `PurgeSafetyHelper.BuildInUseError(...)` directly contained `"nothing was purged"` before rollback. Updated to assert the pre-rollback helper omits `"rolled back"`, and that `RevitFailureHelper.AppendConfirmedRollbackNote(...)` appends `"nothing was changed"` after rollback confirmation.

## Build & Test Results
All non-incremental builds and tests passed with **0 errors, 0 warnings**:
- `ZG.Mcp.Revit` (`Release R22`): 0 errors, 0 warnings
- `ZG.Mcp.Revit` (`Release R23`): 0 errors, 0 warnings
- `ZG.Mcp.Revit` (`Release R24`): 0 errors, 0 warnings
- `ZG.Mcp.Revit` (`Release R25`): 0 errors, 0 warnings
- `ZG.Mcp.Revit` (`Release R26`): 0 errors, 0 warnings
- `ZG.Mcp.Revit` (`Release R27`): 0 errors, 0 warnings
- `ZG.Mcp.Shim` (`Release`): 0 errors, 0 warnings
- `ZG.Mcp.Core.Tests` (`Release`): 0 errors, 0 warnings — **262 passed, 0 failed, 0 skipped**

Z7e DONE
