# Z7T2 review of Z7a

Reviewed `git diff c647a40 c40f522 -- src tests` against the Z7a task and report. Locations refer to c40f522. Z7b work is excluded from the findings.

## Confirmed defects, highest impact first

1. **Polling can lose the entire outcome of a write** — **proven from code**. `OperationTracker.cs:185`, `ToolResult.cs:122-128`, `Pagination.cs:148-175`. Let a late write return a failure with more than 16 KiB of Revit text. A direct error bypasses the success cap. Polling wraps it in a successful result, so the cap can replace the entire data object with a truncation notice. The caller loses even the operation status and error code. Repeated polls do the same. Reserve space for the envelope and terminal outcome, then limit or page the inner detail.

2. **Automatic selection can silently cross duct shapes** — **proven from code**. `MepRoutingSelection.cs:41-58`, `Z3MepAnalysisTools.cs:334-335,522-523`, `MepHelpers.cs:303`. Ask for a rectangular duct in a round-only project. The empty shape pool is repopulated with every type. Separately, an oval equipment port becomes a rectangular size and that shape wins even when an oval type exists. Keep the connector profile separate from its dimensions, fall back only within that profile and reject an empty pool before creation.

3. **A rectangular route size becomes a pipe diameter** — **proven from code**. `Z3MepAnalysisTools.cs:249,290-312,368`, `MepHelpers.cs:157-160`, `MepMath.cs:21`. On piping, `size="12x10in"` passes rectangular parsing and requests a 304.8 mm diameter. The smaller dimension disappears. Restrict rectangular overrides by domain before planning, as in create_pipes. Reject duct overrides incompatible with a named or inherited profile too.

4. **Real routes never supply the elbow minimum** — **proven from code**. `Z3MepAnalysisTools.cs:260,268-275,373-380`, `MepMath.cs:455,550-560`. With clear space and a 2,000 × 40 mm offset, a bend needing 100 mm passes the 25 mm default. A single straight leg with an elbow at a port also bypasses the bend minimum. The tool attempts creation and may blame routing preferences. Resolve the type and size before final validation, account for takeoff at both ends of each leg, and report available and required length. Preserve the independent 25 mm snap rule.

5. **A supplied type name can be ignored** — **proven from code**. `Z3MepCreateTools.cs:75-76,126-132`, `RevitModellingHelpers.cs:135-146,162-168`. Supply a valid type ID and a different or unknown name. The ID returns immediately, with automatic selection reported false. Duplicate short names also select the first match. Reject conflicting inputs and require a qualified label or ID for ambiguous names.

6. **Elbow eligibility ignores size** — **proven from code**. `MepHelpers.cs:225-239,342-357`, `MepRoutingSelection.cs:51-55`. Put a type with an existing elbow restricted to 25–50 mm before one serving 100 mm. A 100 mm bend selects the first and can recommend that same failing type in NO_FITTING. Resolve the routing rule for the requested dimensions and use that result for both selection and suggestions. This exceeds the task's minimum part-existence check.

7. **Non-duct type arguments can disappear** — **proven from code**. `Z3MepAnalysisTools.cs:236-242,342-356`. Pass a bogus pipeType or ductType between conduit ends. Both guards miss the cable tray/conduit domain and the conduit branch ignores the name. Reject each argument unless its own domain matches.

8. **Late captures lose their image** — **proven from code**. `Z1ViewTools.cs:845`, `OperationTracker.cs:185`, `ToolResult.cs:97-120,141-152`. If view_capture finishes after STILL_RUNNING, the tracker serializes only the JSON payload. The successful poll has no image block. Forward the stored attachments on the outer result and test the serialized MCP response.

9. **Malformed sizes produce usable wrong values** — **proven from code**. `MepMath.cs:294-303,312-334`. The floating-point fraction parser accepts `1 1/Infinity"` as 25.4 mm because the fraction becomes zero. A finite `1e307in` overflows during multiplication after the finite check. Require finite integer fraction components, a positive denominator and a finite converted value. The specified ordinary examples and mixed-unit rejections look clean.

10. **Dialog dismissal can be falsely reported** — **proven from code**. `RevitDispatcher.cs:72-77`, `RevitFailureHelper.cs:73-78`. If both overrides return false the code still records “Dismissed”. Check the second return value, distinguish refusal from dismissal and preserve the dialog ID and text. Whether a particular dialog stays open needs a live test.

## Risks that need runtime evidence

- **Transaction lifetime** — **needs live Revit**. `RevitTransactionHelper.cs:61-68,116-127,144,171-178`, `RevitFailureHelper.cs:48-69`. Inject an exception while applying options after Start. The caller's using scope has yet to acquire the transaction. Also test Pending from non-modal Commit. Every non-Committed status immediately produces failure and retry guidance, even if the outcome is unresolved. Group start and rollback statuses go unchecked. Own the transaction before configuration, check start and final rollback, and defer the response until finalization. Verify geometry and undo history on preview and exceptions. No persistent preview change was demonstrated.
- **Endpoint truth** — **needs live Revit**. `Z3MepAnalysisTools.cs:383-400,586-593,611-639`. Try a snapped offset with opposed normals and a failed second join. Two independent IsConnected flags before subtransaction commit do not establish a mutual link. The commit status is ignored, a connected end always gets zero, no open tip yields −1, and a measured zero can be replaced with the earlier gap. A second join can also move the first end. Check commit, regenerate, reacquire both pairs after both attempts, verify direct or fitting adjacency and measure final open gaps. Explicitly mark unavailable measurements. Compare with get_element after the outer commit.
- **Dialog ownership** — **needs live Revit**. `RevitDispatcher.cs:59-77,172-185`. Trigger unrelated UI in a nested message loop during a tool. The global active list establishes timing alone. An unrelated event in that window would also be overridden. Verify event thread and origin, limiting overrides to attributable tool dialogs. No idle-user dismissal path was found.

## Tests that miss regressions

- **Proven from code** — `Z7aTests.cs:21-93`. Removing the preprocessor hookup, dry-run group or event subscription leaves the formatter and constructor-count checks green. A fully qualified Transaction constructor also bypasses the regex. Exercise failure injection through the gateway and inspect constructor symbols.
- **Proven from code** — `Z7aTests.cs:139-185,187-259`. Removing the dispatcher's completion continuation leaves the standalone race and tracker tests green. Gate completion before and after registration, then assert one action invocation and a retrievable terminal result including errors and attachments.
- **Proven from code** — `Z7aTests.cs:264-324,390-425`. Removing type selection from the handlers or omitting the elbow minimum still passes. The test supplies 100 mm directly and the schema check only checks property types. Exercise the actual planning inputs and type decisions with missing shapes, conflicting names, restricted rules and endpoint elbows.

## Clean paths and verification

The normal write path rejects rolled-back commits. The dry-run finally covers ordinary action failures and exceptions. Warning deletion and error rollback are wired into the shared transaction factory. The document comparisons and R22 plumbing guard look clean.

In `RevitDispatcher.cs:101-159,165-197`, cancellation and start compete for the same queued state. I found no double start or false “nothing was executed” on these paths. Completion between the timeout check and continuation registration remains observable. A poll can briefly say running before publication. Running entries survive completed-result eviction and get_operation bypasses the Revit queue. A unique explicit duct or pipe name alone bypasses automatic replacement.

Updated `tests/live/field_test.py` for preview and real failures, bounded operation polling without replay, independent route honesty and connection outcomes, and Z7b argument, ID, parameter, slope and purge checks. A pre-commit rejection skips the modal reproduction. A purge that safely excludes the used tag can succeed without triggering IN_USE.

Offline `python -B tests/live/field_test.py --self-test` passed 19 cases with no failures or skips. No Revit run, network, installation, product edit or commit.

Z7T2 DONE
