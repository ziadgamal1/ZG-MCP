# Z7T2: Break the first batch of fixes (tester: Astra)

agy finished Z7a. Review the change as an opponent: find where it is still wrong. Do NOT fix product code.

## Read
`docs/tasks/Z7a-reliability-mep.md`, `docs/reports/Z7a.md`, and the diff `git diff c647a40 c40f522 -- src tests`.
A second batch (`docs/tasks/Z7b-safe-edits.md`) is being written now; don't report what it already covers.

## Check especially
1. `RevitTransactionHelper`: any path where a dialog can still open, a dry run can leave a change, a group stays open, or a
   rolled-back result is reported as OK.
2. `RevitDispatcher` + `OperationTracker`: lost results, a call reported as "nothing was executed" that did execute, work
   started twice, the race between timeout and completion, dialog handling touching a user's own dialog.
3. Type choice: wrong shape chosen silently, caller-named type replaced, elbow rule that does not fit the size.
4. `route_between`: legs from 25 mm up to what an elbow needs, gaps reported wrongly, `endConnected` true when it is not.
5. Size parsing: inputs that parse to a wrong size instead of an error.
6. Tests that would still pass if the fix were removed.

## Also
Update `tests/live/field_test.py` for the real Z7a and planned Z7b behaviour (`REVIT_FAILURE`, `STILL_RUNNING`,
`get_operation`, `startConnected` / `endConnected` / gaps, `INVALID_PARAMS` for a misspelled argument, `INVALID_ID`,
`AMBIGUOUS_RUN`, `IN_USE`, `allowPartial`). A route that honestly reports an unconnected end with its gap is a PASS for
honesty and a separate FAIL for connection. Keep `--self-test` passing.

## Report
`docs/reports/Z7T2-review.md`: confirmed defects first, most serious first, each with `file:line`, trigger, effect, suggested
fix, and **proven from code** or **needs live Revit**. Say plainly when an area is clean. No style remarks.
Change only `tests/live/**` and that report. No git commits, no installs, no network, don't start Revit.
Last line exactly: `Z7T2 DONE`
