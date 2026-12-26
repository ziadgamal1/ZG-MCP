# Z7d: Room tags, scope boxes, stairs, branches, circuits

Source: `docs/FIELD-TEST-1.md` bugs 5, 6, 7, 9, 10, 11 and the live run of 2026-12-26 on Revit 2024. Astra tests your work live;
you have no Revit, so never write "works in Revit" in the report.

Live run results that matter here:
- tag_elements on a room: ok=true with 0 tags, "There is no loaded tag type that can be used when tagging referenceToTag".
- crop_view on a plan with a Scope Box: ok=true, crop unchanged.
- view_capture with a region on a plan WITHOUT scope box: works. Only the scope box case is open.
- route_between that would run back over its own start stub: ok=true, both ends unconnected, new pipe on top of the stubs.

## Read first (only these)
- `.agents/skills/zg-mcp-worker/SKILL.md`
- `Tools/Z4AnnotationTools.cs`, `Z4ToolSchemas.cs` (tag_elements), `Z1ViewTools.cs` (crop_view, view_capture and their crop
  helpers), `Z3MepEditTools.cs` (connect_elements), `Z3MepAnalysisTools.cs` (route_between), `Z2CreateTools.cs`,
  `Z2ToolSchemas.cs`, `Z3ToolSchemas.cs`, `RevitTransactionHelper.cs`, `MepHelpers.cs`
- the cases 05, 06, 07, 09, 10, 11 in `tests/live/field_test.py`: the argument names it accepts are your contract

## 1. Rooms, areas and spaces in tag_elements, plus `create_room_tags`
- `NewRoomTag(LinkElementId, UV, viewId)` for rooms, `NewAreaTag`, `NewSpaceTag`; `tagType` applies to them too. Position is
  the room's location point; unplaced rooms are skipped with a reason. Rooms already tagged count as tagged (retag rule).
- `create_room_tags`: `viewId`/`viewName`, optional `roomIds` (default: all placed rooms visible in that view), `tagType`,
  `retag`, `dry_run`. Same shared code.
- Nothing tagged and at least one failure -> error `TAG_FAILED` with the reasons, not ok. All already tagged -> ok, 0 new.

## 2. Scope boxes
- crop_view with a box on a view controlled by a Scope Box -> `SCOPE_BOX_CONTROLS_CROP`, naming the scope box, nothing
  changed. New optional `detachScopeBox: true` removes it from the view and crops. When a view template controls it: say so.
- After setting a crop: regenerate, compare the real crop with the requested one (5 mm), and error if it differs.
- view_capture region: detach the scope box inside its rolled-back transaction, so the view itself stays as it was.
- The world-to-view box transform uses all 8 corners, not 2 (rotated plans and sections). Core, with tests.

## 3. create_stairs (new)
- One straight run: `baseLevel`/`baseLevelId`, `topLevel`/`topLevelId`, `startMm`, `direction` ([x,y,z] or degrees),
  `widthMm` (default 1000), optional `stairsType`, `railings` (default true), `dry_run`. Optional `landing: true` makes two
  runs with a landing at mid height, `turn`: straight | left | right.
- `StairsEditScope` + inner transaction, both through the shared failure handling: no dialog may open, a failure cancels the
  whole scope, dry_run cancels it too. Extend `RevitTransactionHelper` with one method for this; keep the source guard.
- Riser count, tread depth and run length in Core with tests; check them against the type's limits and give the allowed
  values in the error. Return `stairsId`, `runIds`, `landingIds`, `railingIds`, risers, riserMm, treadMm, `ids`.

## 4. tee_into (new)
- `headerId`, `branchPointMm` (free end of the branch) or `branchId` (an existing pipe or duct with an open end), optional
  `size`, `pipeType`/`ductType`, `dry_run`. Splits the header at the foot point (`PlumbingUtils.BreakCurve` /
  `MechanicalUtils.BreakCurve`), makes the branch and one tee. For ducts whose routing preference is taps:
  `NewTakeoffFitting` without a split.
- All in one transaction: any failure leaves the header whole. Refuse a foot point too close to a header end or an existing
  fitting, with the free length. The branch must meet the header at 90 degrees within what the fitting allows; otherwise a
  clear error. Return `teeId`, `headerIds`, `branchId`, `ids`.

## 5. assign_circuit (new)
- `elementIds`, `systemType` (default Power), optional `panelId`. `ElectricalSystem.Create`, then `SelectPanel`. Elements
  without a fitting open connector, already on a circuit, or with a voltage that does not fit: error per element, nothing
  changed. Return `circuitId`, `circuitNumber`, `panel`, `ids`.

## 6. route_between must not double back
Refuse (`INVALID_GEOMETRY`) a route whose first or last leg runs back over its own start or end element (the leg points into
the element instead of out of its connector). Say which connector is open in the other direction, if there is one.

## Tests, permissions, docs
New tools need the `Model` permission, a schema entry, a README line and the schema walk test. Failing tests first for all
Core logic. Existing tests stay unweakened. Build `Release R22` ... `Release R27`, shim and tests: 0 errors, 0 warnings.

## Change only
`src/**` (not `Clients/`), `tests/ZG.Mcp.Core.Tests/**`, `README.md`, `.agents/skills/zg-mcp-worker/**`,
`docs/reports/Z7d.md`. No git, no version change, no install, don't start or call Revit. Don't touch `tests/live/**`.

Report `docs/reports/Z7d.md`: what changed per section, API differences R22-R27, tests, build results, what only live Revit
can prove, `## Lessons recorded`. Last line exactly: `Z7d DONE`
