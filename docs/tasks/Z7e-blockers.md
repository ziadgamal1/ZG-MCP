# Z7e: The six release blockers

Source: `docs/reports/Z7T3-review.md` (read it fully). ZG MCP v1.3.0 is published only when these are fixed. Astra reproduced
most of them by running the Core code. You have no Revit, so never write "works in Revit" in the report.

## Read first (only these)
- `.agents/skills/zg-mcp-worker/SKILL.md`, `docs/reports/Z7T3-review.md`, and the files and lines it names, as they are now

## Blockers
1. **Signal exception leaves a runnable write.** If `signalWorker` throws: cancel atomically; if the item had not started,
   return `REVIT_BUSY` "nothing was executed", and it can never run later. If a drain already took it, follow the normal
   wait / `STILL_RUNNING` path. Test both orders.
2. **Slope across equipment.** Runs connect only through pipe fittings and pipe accessories (and direct pipe-to-pipe). Any
   other owner ends the run. Apply it to `wholeRun` too. Two joined pipes whose ends differ in height by more than the
   fitting explains must not be pulled together: keep the real height difference across the fitting.
3. **Half a resize.** Size changes of one element are all or nothing: both dimensions in one SubTransaction, checked after,
   rolled back together. size_and_slope as a whole: any failed element rolls back everything by default, `allowPartial: true`
   keeps the good ones (same rule as set_parameters). Creation paths (`create_ducts`, `create_pipes`, `create_cable_trays`,
   `route_between`) fail when the requested size was not applied, instead of continuing with a default size.
4. **Alias comparison.** `ids` and `elementIds` are both validated first, then compared as exact integers. No double
   tolerance anywhere for integers; 5.0 is accepted, 12.0000000001 is not. Out-of-range numbers give `INVALID_PARAMS` /
   `INVALID_ID`, never an exception (also wrap validation in the normal error envelope). `null` in either spelling means
   "not given".
5. **Rollback that is not confirmed.** Check the status of every rollback. If it is not `RolledBack`, return
   `ROLLBACK_PENDING`: outcome unknown, check the model, do not retry. No text may say "nothing was changed" or "rolled back"
   before the rollback is confirmed: build that text afterwards. Includes scratch rollbacks and the stairs scope of Z7d.
6. **Timestamps.** Parse JSON with `DateParseHandling.None` (and no float surprises for big integers) at every place where the
   server, the shim or the pipe reads JSON. Test a string value that looks like an ISO date through the whole path.

## Also, small
- `highlight_ids: []` in view_capture means no highlight.
- Orthogonal planner: also try X-Z-Y and Y-Z-X orders.
- purge: also collect ElementId values of instance parameters as used types.

## Tests
A failing test first for each blocker, using the real classes (not a copy of the logic). In the report, for each: the test
that fails with the fix removed; actually remove the fix once to check. Existing tests stay unweakened, except one that asserts
the wrong behaviour above: name it and say why. Build `Release R22` ... `Release R27`, shim and tests: 0 errors, 0 warnings.

## Change only
`src/**` (not `Clients/`, except JSON date parsing if it reads user config that is written back), `tests/ZG.Mcp.Core.Tests/**`,
`README.md`, `.agents/skills/zg-mcp-worker/**`, `docs/reports/Z7e.md`. No git, no version change, no install, don't start or
call Revit. Don't touch `tests/live/**`.

Report `docs/reports/Z7e.md`; last line exactly: `Z7e DONE`
