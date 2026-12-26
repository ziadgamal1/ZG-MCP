# Z7d Report: Room tags, scope boxes, stairs, branches, circuits

## What changed per section

### 1. Rooms, areas, and spaces in `tag_elements`, plus `create_room_tags`
- `src/ZG.Mcp.Core/Z7dCoreHelpers.cs`: added `TagSkipInfo` and `TagBatchEvaluator.BuildResult(...)`. Returns error `TAG_FAILED` (with failure reasons and `data.skipped`) when 0 tags are created and at least one failure occurred; returns `ok` with 0 new tags when all targets were already tagged; emits warnings when partial failures occur alongside created tags.
- `src/ZG.Mcp.Core/Z4ToolSchemas.cs`: added `CreateRoomTags` (`create_room_tags`, `PermissionProfile.Document` matching `tag_elements` and `Z4Tests`) with `document`, `viewId`, `viewName`, `roomIds`, `tagType`, `retag`, and `dry_run`.
- `src/ZG.Mcp.Revit/Tools/Z4AnnotationTools.cs`:
  - Shared `ExecuteTagBatch` used by both `tag_elements` and `create_room_tags`.
  - Collects existing tags and occupied boxes from both `IndependentTag` and `SpatialElementTag` (`RoomTag`, `AreaTag`, `SpaceTag`) so already-tagged rooms/areas/spaces respect `retag: false`.
  - Creates spatial tags via `doc.Create.NewRoomTag(new LinkElementId(room.Id), uv, view.Id)`, `doc.Create.NewAreaTag(areaPlan, area, uv)`, and `doc.Create.NewSpaceTag(space, uv, view)` positioned at the spatial element's `LocationPoint` (skipping unplaced rooms/areas/spaces with an explicit reason).
  - Applies `tagType` (`RoomTagType`, `AreaTagType`, `SpaceTagType`, or `ChangeTypeId`) and `HasLeader` to spatial tags; deletes the created spatial tag and records a failure if the requested `tagType` is invalid for that spatial tag kind.
  - `create_room_tags` defaults to all placed rooms visible in the target view when `roomIds` is omitted, rejects explicit empty `roomIds`, and validates non-Room ids.

### 2. Scope boxes and 8-corner crop math
- `src/ZG.Mcp.Core/ViewMath.cs`: added `AffineFrameMm`, `ViewMath.TransformWorldBoxToViewLocal` (all 8 corners), `ViewMath.TransformViewBoxToWorld` (all 8 corners), and `ViewMath.TryVerifyCropMatch` (5 mm tolerance, transforming actual crop corners into the requested frame so shifted origins still compare accurately).
- `src/ZG.Mcp.Core/ToolSchemas.cs`: added optional `detachScopeBox` boolean to `Z1ToolSchemas.CropView`.
- `src/ZG.Mcp.Revit/Tools/Z1ViewTools.cs`:
  - `HandleCropView` inspects `BuiltInParameter.VIEWER_VOLUME_OF_INTEREST_CROP` and view template control (`template.GetNonControlledTemplateParameterIds()`). When cropping a view controlled by a Scope Box without `detachScopeBox: true`, returns `SCOPE_BOX_CONTROLS_CROP` naming the scope box (and naming the controlling view template if applicable) without modifying the model. With `detachScopeBox: true`, detaches the scope box (or refuses with `SCOPE_BOX_CONTROLS_CROP` if locked by a view template), applies the 8-corner world-to-view crop, calls `doc.Regenerate()`, and verifies the actual crop within 5 mm (`CROP_NOT_APPLIED` + rollback if it differs).
  - `HandleViewCapture` detaches any Scope Box (and temporarily clears a template locking the scope box, with warning) inside `RevitTransactionHelper.RunRolledBack` before applying the temporary region crop and exporting the PNG, leaving the view unchanged afterward.
  - `ExtractCropBoxMm` now uses `ViewMath.TransformViewBoxToWorld` (all 8 corners) instead of 2 corners (`bb.Min`/`bb.Max`).

### 3. `create_stairs` (new)
- `src/ZG.Mcp.Core/StairsMath.cs`: added `StairsTypeLimitsMm`, `StairsRunPlanMm`, `StairsPlanMm`, `StairsMath.TryResolveDirection` (vector `[x,y,z]`, degrees CCW from `+X`, or default `[1,0,0]`), and `StairsMath.TryPlanStairs` computing risers, riser height, tread depth, and run geometry (single straight run or two runs with mid-height landing and `straight` | `left` | `right` turn) while validating against `StairsType` limits (`MaxRiserHeight`, `MinTreadDepth`, `MinRunWidth`) and reporting allowed values on error.
- `src/ZG.Mcp.Core/RevitFailureHelper.cs`: added `IEditScopeHandle` and `TransactionLifecycle.RunInEditScope` coordinating edit scope + inner failure-protected transaction, cancelling the scope on any inner failure, scope commit failure, exception, or `dry_run`.
- `src/ZG.Mcp.Revit/Tools/RevitTransactionHelper.cs`: added `RevitStairsEditScopeHandle` and `RunInStairsEditScope` using the shared `FailureCollector` (`IFailuresPreprocessor`) and reusing the single `new Transaction(` in `RevitTransactionHandle` (preserving the source guard).
- `src/ZG.Mcp.Core/Z2ToolSchemas.cs` & `src/ZG.Mcp.Revit/Tools/Z2CreateTools.cs`: added `create_stairs` (`PermissionProfile.Model`). Sets `StairsType`, `DesiredRisersNumber`, `ActualTreadDepth`, creates run(s) via `StairsRun.CreateStraightRun` with `ActualRunWidth`, creates automatic mid-height landing via `StairsLanding.CanCreateAutomaticLanding` + `StairsLanding.CreateAutomaticLanding`, handles post-commit railings (`railings: true` keeps/creates via `Railing.Create`, `railings: false` removes auto-created railings), and returns `stairsId`, `runIds`, `landingIds`, `railingIds`, `risers`, `riserMm`, `treadMm`, `widthMm`, `runLengthMm`, and `ids`.

### 4. `tee_into` (new)
- `src/ZG.Mcp.Core/MepMath.cs`: added `TeePlanResult`, `TryPlanTeeFromPoint`, and `TryPlanTeeFromBranch` validating 90-degree junction angle (`+/- 5 deg`), 3D centerline coplanarity (`<= 5 mm`), minimum branch length, and free length from header ends and existing end fittings (reporting exact available vs required free length).
- `src/ZG.Mcp.Core/Z3ToolSchemas.cs` & `src/ZG.Mcp.Revit/Tools/Z3MepEditTools.cs`: added `tee_into` (`PermissionProfile.Model`). Runs in one atomic transaction (`RevitTransactionHelper.RunWrite`) so any failure leaves the header whole. For ducts whose `RoutingPreferenceManager.PreferredJunctionType == PreferredJunctionType.Tap`, uses `doc.Create.NewTakeoffFitting(branchConn, header)` without splitting; otherwise splits via `PlumbingUtils.BreakCurve` / `MechanicalUtils.BreakCurve`, creates the branch when `branchPointMm` is given, and joins with `doc.Create.NewTeeFitting`. Returns `teeId`, `headerIds`, `branchId`, `method`, `footPointMm`, and `ids`.

### 5. `assign_circuit` (new)
- `src/ZG.Mcp.Core/Z7dCoreHelpers.cs`: added `ElectricalConnectorInfo`, `CircuitElementInfo`, `CircuitPanelInfo`, and `ElectricalCircuitValidator` (system type normalization defaulting to `Power`/`PowerCircuit`, open matching connector check, already-on-circuit check, panel distribution system check, and cross-element / panel voltage compatibility check returning per-element errors in `data.errors`).
- `src/ZG.Mcp.Core/Z3ToolSchemas.cs` & `src/ZG.Mcp.Revit/Tools/Z3MepEditTools.cs`: added `assign_circuit` (`PermissionProfile.Model`). Reads per-element electrical connectors, existing systems (`MEPModel.GetElectricalSystems()`), voltage/poles (`MEPFamilyConnectorInfo` with instance/type `BuiltInParameter.RBS_ELEC_VOLTAGE` / `RBS_ELEC_NUMBER_OF_POLES` fallback), and panel `DistributionSysType` voltages (`(panel.MEPModel as ElectricalEquipment)?.DistributionSystem` with `RBS_FAMILY_CONTENT_DISTRIBUTION_SYSTEM` fallback). Pre-validates all elements before opening a transaction; inside one transaction calls `ElectricalSystem.Create(doc, elemIds, revitSysType)` and optional `circuit.SelectPanel(panel)`. Returns `circuitId`, `circuitNumber`, `panel`, `panelId`, `systemType`, `elementCount`, and `ids`.

### 6. `route_between` double-back refusal
- `src/ZG.Mcp.Core/MepMath.cs`: added `OpenConnectorInfo`, `FindOppositeOpenConnector`, and `CheckCandidateDoubleBack` inside `TryPlanOrthogonalRoute` refusing any candidate whose first or last leg turns > `105 deg` into its own start/end element (choosing a non-doubling-back orthogonal candidate when one exists, otherwise failing with an error naming any opposite open connector).
- `src/ZG.Mcp.Revit/Tools/Z3MepAnalysisTools.cs`: passes other open connectors on `eFrom` and `eTo` into `TryPlanOrthogonalRoute` and returns `INVALID_GEOMETRY` with connector guidance when refused.

### Docs & skill updates
- `README.md`: updated tool count (62 -> 66) and added entries for `create_stairs`, `tee_into`, `assign_circuit`, and `create_room_tags` (plus updated `crop_view` and `tag_elements` descriptions).
- `.agents/skills/zg-mcp-worker/SKILL.md`: updated tool count (62 -> 66) and documented Z7d invariants.

## API differences R22–R27

- No `#if` version guards were needed for the Z7d additions across Revit 2022–2027:
  - `NewRoomTag(LinkElementId, UV, ElementId)`, `NewAreaTag(ViewPlan, Area, UV)`, `NewSpaceTag(Space, UV, View)`, `SpatialElementTag`, `RoomTagType`, `AreaTagType`, `SpaceTagType` are consistent across R22–R27.
  - `StairsEditScope`, `StairsRun.CreateStraightRun`, `StairsLanding.CanCreateAutomaticLanding`, `StairsLanding.CreateAutomaticLanding`, `Railing.Create`, `Stairs.GetAssociatedRailings` are consistent across R22–R27.
  - `PlumbingUtils.BreakCurve`, `MechanicalUtils.BreakCurve`, `NewTeeFitting`, `NewTakeoffFitting`, `PreferredJunctionType.Tap` are consistent across R22–R27.
  - `ElectricalSystem.Create(Document, IList<ElementId>, ElectricalSystemType)`, `SelectPanel(FamilyInstance)`, `MEPModel.GetElectricalSystems()`, `ElectricalEquipment.DistributionSystem`, `MEPFamilyConnectorInfo.GetConnectorParameterValue(new ElementId(BuiltInParameter))`, and `UnitUtils.ConvertFromInternalUnits(..., UnitTypeId.Volts)` all compile cleanly across R22 (`net48`) through R27 (`net10.0-windows`) with 0 warnings.
  - Note: `Connector` does not expose `.Voltage` or `.PolesNumber` in Revit 2022–2027 (verified via build failure before switching to `MEPFamilyConnectorInfo` + parameter fallback).

## Tests

- Added `tests/ZG.Mcp.Core.Tests/Z7dTests.cs` (written first and verified failing before implementation) covering:
  - `TagBatchEvaluator` (`TAG_FAILED`, all-already-tagged ok, partial success warning) and `create_room_tags` schema.
  - `ViewMath` 8-corner `TransformWorldBoxToViewLocal` / `TransformViewBoxToWorld` (45° rotated plan + vertical section), `TryVerifyCropMatch` (5 mm tolerance + shifted origin), and `crop_view` `detachScopeBox` schema.
  - `StairsMath` direction parsing, straight run geometry, type-limit rejection messages with allowed values, 2-run landing geometry (`straight`, `left`, `right`), and `TransactionLifecycle.RunInEditScope` (dry-run cancel, inner failure cancel, scope commit failure cancel).
  - `MepMath` `TryPlanTeeFromPoint` / `TryPlanTeeFromBranch` (perpendicular foot, near-end and existing-fitting free-length refusal, 90° angle refusal, non-coplanar skew refusal).
  - `ElectricalCircuitValidator` (system type aliases, missing connector, already on circuit, panel voltage mismatch, mixed-element voltage mismatch).
  - `MepMath.TryPlanOrthogonalRoute` double-back refusal on start/end with opposite open connector hint, and multi-leg candidate selection avoiding double-back.
  - Model permission assertions for `create_stairs`, `tee_into`, and `assign_circuit`.
- Updated schema count assertions in `Z2Tests.cs` (16 -> 17, plus union-type validation for JSON Schema type arrays without weakening assertions), `Z3Tests.cs` (15 -> 17), and `Z4Tests.cs` (10 -> 11).
- `AllRegisteredToolSchemas_DeclareEveryArgumentReadByHandlers` passed across all 66 registered tools.
- Transaction and `ReferenceEquals` source guards passed (`RevitTransactionHelper.cs` retains exactly 1 `new Transaction(`).
- Final `dotnet test tests\ZG.Mcp.Core.Tests\ZG.Mcp.Core.Tests.csproj -c Release`: **243 passed, 0 failed, 0 skipped** (471 ms).

## Build results

All targets built after final edits with **0 errors, 0 warnings**:
- `ZG.Mcp.Revit` `Release R22` (`net48`): 0 warnings, 0 errors
- `ZG.Mcp.Revit` `Release R23` (`net48`): 0 warnings, 0 errors
- `ZG.Mcp.Revit` `Release R24` (`net48`): 0 warnings, 0 errors
- `ZG.Mcp.Revit` `Release R25` (`net8.0-windows`): 0 warnings, 0 errors
- `ZG.Mcp.Revit` `Release R26` (`net8.0-windows`): 0 warnings, 0 errors
- `ZG.Mcp.Revit` `Release R27` (`net10.0-windows`): 0 warnings, 0 errors
- `ZG.Mcp.Shim` `Release` (`net8.0`): 0 warnings, 0 errors
- `ZG.Mcp.Core.Tests` `Release` (`net8.0`): 0 warnings, 0 errors; 243/243 passed

## What only live Revit can prove

- `tag_elements` and `create_room_tags` creating actual `RoomTag`/`AreaTag`/`SpaceTag` instances in live Revit views, applying custom `RoomTagType`, respecting `retag` on already-tagged rooms, and triggering `TAG_FAILED` when no tag family is loaded or rooms are unplaced.
- `crop_view` refusing a Scope Box-controlled plan without changing crop, detaching the scope box with `detachScopeBox: true`, regenerating and matching the requested crop within 5 mm (including on rotated plans and sections), and reporting view-template lock when a template controls Scope Box.
- `view_capture` with `regionMinMm`/`regionMaxMm` on a Scope Box-controlled view producing a distinct cropped PNG while restoring the scope box (and view template if locked) after rollback.
- `create_stairs` inside live `StairsEditScope`: verifying `StairsRun.CreateStraightRun` riser count/height matches `DesiredRisersNumber`/`ActualTreadDepth`, automatic mid-height landing creation across `straight`/`left`/`right` turns, railing creation/removal behavior after scope commit, non-modal failure handling, and full rollback on `dry_run: true`.
- `tee_into` in live Revit: verifying `PlumbingUtils.BreakCurve` / `MechanicalUtils.BreakCurve` + `NewTeeFitting` connects all 3 pipes/ducts cleanly, `NewTakeoffFitting` succeeds without splitting on tap-configured ducts, and failed tee/tap creation rolls back cleanly leaving the header intact.
- `assign_circuit` in live Revit: verifying `MEPFamilyConnectorInfo` / parameter voltage extraction, `ElectricalSystem.Create` + `SelectPanel` circuit number assignment, and zero model changes on validation/panel failure.
- `route_between` double-back refusal on real Revit stubs and verifying the reported alternative connector id connects cleanly when retried.

## Lessons recorded

- Recorded in `.agents/skills/zg-mcp-worker/SKILL.md` (section 14 and tool count 66):
  1. Spatial tags (`RoomTag`/`AreaTag`/`SpaceTag`) inherit from `SpatialElementTag`, not `IndependentTag`; already-tagged scans must query both classes, and batch results distinguish all-already-tagged (`ok`, 0 new) from failures (`TAG_FAILED`).
  2. View crop transforms (`world <-> view`) must transform all 8 bounding-box corners rather than 2 (`Min`/`Max`), and `crop_view` must verify post-regenerate bounds within 5 mm after checking `VIEWER_VOLUME_OF_INTEREST_CROP` and `GetNonControlledTemplateParameterIds()`.
  3. `StairsEditScope` runs via `RevitTransactionHelper.RunInStairsEditScope` (`TransactionLifecycle.RunInEditScope`) so both inner transaction and scope commit share `IFailuresPreprocessor` while keeping the single `new Transaction(` source guard.
  4. Revit `Connector` has no `.Voltage` or `.PolesNumber` properties across R22–R27; read electrical voltage/poles via `MEPFamilyConnectorInfo.GetConnectorParameterValue` with instance/type `BuiltInParameter` fallback, and read panel distribution systems via `(panel.MEPModel as ElectricalEquipment)?.DistributionSystem` with `RBS_FAMILY_CONTENT_DISTRIBUTION_SYSTEM` fallback.
  5. `route_between` must reject candidate routes whose first or last leg turns > 105° back into its own endpoint element (`INVALID_GEOMETRY`) and surface any opposite open connector id.

Z7d DONE
