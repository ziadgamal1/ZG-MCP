# Z7T3: Break batches two and three, prepare the last live run (tester: Astra)

Review as an opponent. Do NOT fix product code.

## Read
`docs/tasks/Z7b-safe-edits.md`, `docs/tasks/Z7c-review-fixes.md`, `docs/reports/Z7b.md`, `docs/reports/Z7c.md`, and the diff
`git diff c40f522 HEAD -- src tests/ZG.Mcp.Core.Tests`. agy is now doing `docs/tasks/Z7d-features.md`; don't report what that covers.
Live facts from Revit 2024: the first 26 cases ran; open_view, ducts, routes, region capture, dry run, slopes, argument checks
all passed. Revit adds a "Center Line" element to every pipe, so compare an area with a snapshot, not with a list of ids.

## Check especially
1. `ToolArgumentValidator`: a valid call that is now refused (every tool's documented examples, numbers as strings, nested
   objects, `null`), and a wrong call that still gets through.
2. `ElementIdParser`, `DocumentResolver`, `SlopeRunPlanner`, `PurgeSafetyHelper`: wrong element, document or pipe changed;
   something still in use purged.
3. `WorkQueueDispatcher`, `TransactionLifecycle`: lost result, double run, group or transaction left open, wrong claim that
   nothing was changed.
4. `route_between` after the reorder: a route Revit could build that is now refused; connected / gap claims.
5. Regressions compared with v1.1.0 in tools these batches touched.

This is the last review before a public release. Mark each finding **BLOCKER** (can damage a model, freeze Revit, lose a
result, or break a normal call) or **LATER**. Prove blockers from code with the exact trigger.

## Also
Prepare `tests/live/field_test.py` for the contract in `docs/tasks/Z7d-features.md` (`create_room_tags`, `TAG_FAILED`,
`SCOPE_BOX_CONTROLS_CROP` + `detachScopeBox`, region capture on a view with a scope box, `create_stairs` with and without
landing and with `dry_run`, `tee_into` for pipe and duct including the refused positions, `assign_circuit`, the
double-back route refused). Check that each new tool leaves nothing behind after `dry_run` and after a failure. Keep
`--self-test` passing.

Report `docs/reports/Z7T3-review.md`. Change only `tests/live/**` and that report. No git commits, no installs, no network,
don't start or call Revit. Last line exactly: `Z7T3 DONE`
