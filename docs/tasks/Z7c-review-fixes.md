# Z7c: Close the holes Astra found in Z7a

Source: `docs/reports/Z7T2-review.md` (read it fully; the numbers below are its numbers). Astra tests on live Revit later;
you have no Revit, so never write "works in Revit" in the report.

## Read first (only these)
- `.agents/skills/zg-mcp-worker/SKILL.md`, `docs/reports/Z7T2-review.md`
- the files and lines that review names, as they are now (Z7b changed some of them), and `tests/ZG.Mcp.Core.Tests/Z7aTests.cs`

## Fix
1. **get_operation must never lose the outcome (1, 8).** Status, operationId, ok, code and the first part of message and fix
   always survive the size cap; only inner detail is shortened, and it says so. Images of a late `view_capture` are returned
   as real image blocks of the poll result.
2. **Shape (2).** Never fall back to a type of another shape: `TYPE_NOT_FOUND` naming the shape and what is loaded. An oval
   connector looks for an oval type. Keep profile and dimensions separate.
3. **Sizes fit the domain (3, 9).** Rectangular size on a pipe or conduit route is `INVALID_PARAMS`, before planning.
   Rectangular size with a round type, and the reverse, too. Fractions: whole numbers only, denominator above 0, final
   value finite.
4. **Elbow room (4).** Work out the type and size before the final plan. Estimate the elbow takeoff from the size and angle
   (Core, documented rule), count both ends of every leg including an elbow at a port, and pass it to the planner. The error
   gives the available and the needed length. When the estimate is uncertain, warn and let Revit decide: never refuse a
   route that Revit could build because of a rough estimate. The 25 mm snap rule stays separate.
5. **Named types (5, 7).** Id and name that disagree: error. A short name that matches several types: error listing the full
   `Family: Type` names. `ductType` / `pipeType` outside their own domain: error, for cable tray and conduit too.
6. **Elbow choice knows the size (6).** Use the routing preference rule that applies to the requested size, for the automatic
   choice and for the `NO_FITTING` suggestions. With no size, keep the present check.
7. **Dialogs (10).** Report "dismissed" only when `OverrideResult` returned true; otherwise say it could not be closed.
8. **Transaction edges.** Own the transaction before configuring it, so an exception there still disposes it. Check the
   status of group start and rollback. `Pending` is not a failure with "nothing was changed": return a separate
   `COMMIT_PENDING` that says the outcome is unknown and must be checked.
9. **Endpoint truth.** After both connection attempts: regenerate, fetch the connectors again, and report connected only when
   the two are joined to each other directly or through the same new fitting. Gaps are measured then. An unavailable gap is
   `null`, never -1 or 0. Check the SubTransaction commit status.

## Tests that prove it
The review shows Z7a tests that stay green with the fix removed. Move the dispatcher's timeout/complete logic behind a small
Core class that a test can drive, and cover: completion before and after registration, one execution only, late error, late
image. Guard sources also against `Autodesk.Revit.DB.Transaction(`. In the report, list for each fix the test that fails
without it; actually remove the fix once to check.

Build `Release R22` ... `Release R27`, shim and tests: 0 errors, 0 warnings. Existing tests stay unweakened.

## Change only
`src/**` (not `Clients/`), `tests/ZG.Mcp.Core.Tests/**`, `README.md`, `.agents/skills/zg-mcp-worker/**`,
`docs/reports/Z7c.md`. No git, no version change, no install, don't start Revit. Don't touch `tests/live/**`.

Report `docs/reports/Z7c.md`: what changed per number, tests, build results, what only live Revit can prove,
`## Lessons recorded`. Last line exactly: `Z7c DONE`
