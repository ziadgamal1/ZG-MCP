# Z7T1: Independent audit and live test runner (tester: Astra)

You are the TESTER for ZG MCP, an MCP server that runs inside Revit. Another agent (agy) is fixing the bugs in
`docs/FIELD-TEST-1.md` right now, in a different copy of this repo. The team lead (Hermes) reviews both of you.
Your job is to find what is really broken and to build a test that proves the fixes. Do NOT fix product code.

## Read
`docs/FIELD-TEST-1.md`, `.agents/skills/zg-mcp-worker/SKILL.md`, `src/ZG.Mcp.Revit/Tools/**`,
`src/ZG.Mcp.Revit/Dispatch/**`, `src/ZG.Mcp.Core/**` (not `Clients/`), `tests/smoke/smoke.py`.

## Part 1: audit -> `docs/reports/Z7T1-audit.md`
1. For each of the 11 field-test bugs: the real cause with `file:line`, whether the fix proposed there is right, and
   what it would miss.
2. New defects, most serious first, with `file:line`, trigger, effect and suggested fix. Look for: anything that can
   freeze the server or leave Revit in a modal state; work that still runs after the caller was told it timed out
   (double edits on retry); partial results committed; `dry_run` that changes the model; success reported when nothing
   changed; wrong document or view used; unit errors; Revit 2022-2027 differences; errors an AI agent cannot act on.
3. Mark every claim **proven from code** or **needs live Revit**. No guesses presented as facts. Skip style remarks.

## Part 2: live test runner -> `tests/live/field_test.py`
Python 3 standard library only (no `mcp` package). It talks JSON-RPC over stdio to `zg-mcp.exe`
(default `%LOCALAPPDATA%\ZG-MCP\bin\zg-mcp.exe`, `--shim` overrides).
- SAFETY FIRST: it needs `--expect-title TITLE`, checks with `revit_status` that this is the ACTIVE document and that
  the title contains `ZGTEST`, and otherwise exits before any write call. It never saves, syncs or closes a document.
- One case per field-test bug plus the most serious new defects. Each case creates what it needs at its own far-away
  coordinates, checks the MODEL afterwards with read tools (not just `ok: true`), and deletes what it created.
- A call has its own time limit (default 90 s); a hang is a FAIL with the case name, and the run stops there because
  Revit may be showing a dialog.
- Cases for tools or arguments that don't exist yet: check `tools/list` first and report SKIP with the reason.
- For the modal-dialog bug: a call that makes Revit raise an error must return a structured error quickly, leave no
  elements behind, and the next `revit_status` must answer within 5 s.
- `view_capture` cases check the PNG itself (size and that the region crop differs from the full view), decoded with the
  standard library.
- Options: `--list`, `--only a,b`, `--json out.json`. End with a PASS / FAIL / SKIP table and a non-zero exit on FAIL.
- `--self-test` runs the safety checks, result checks and PNG code against a fake server inside the script. Run it and
  make it pass; you have no Revit.

## Rules
Change only `tests/live/**` and `docs/reports/Z7T1-audit.md`. No git commits, no installs, no network, don't start Revit.
Last line of the report exactly: `Z7T1 DONE`
