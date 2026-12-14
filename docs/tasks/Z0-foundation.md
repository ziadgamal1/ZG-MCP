# Z0: ZG MCP foundation (in-Revit MCP server, stdio shim, first read tools)

Read first: `docs/PLAN.md` (whole file, the **Decisions** section overrides the older Architecture text).
Reference for Revit add-in multi-targeting (copy the pattern, not the code): `D:\Turbo-Revit\addin\TurboClash\
TurboClash.csproj` (Configurations per Revit year, Nice3point.Revit.Api packages, net48/net8/net10).
.NET SDKs: `C:\Users\ziad\.dotnet` (8 and 10). If NuGet fails with "Value cannot be null (path1)", export
ProgramData='C:\ProgramData' ProgramFiles='C:\Program Files' and 'ProgramFiles(x86)=C:\Program Files (x86)'.
Revit 2024 is installed at `D:\Autodesk\Revit 2024` (you cannot run it; the user tests).

## Build this (repo D:\ZG-MCP, empty except docs/)
1. `git init`, MIT `LICENSE` (copyright Ziad Gamal), `README.md` (what it is, the no-Revit-no-MCP rule, install,
   client config snippets for Claude Code / Claude Desktop / agy (Antigravity) / Hermes / generic, security notes),
   `.gitignore` (bin/obj/node etc.), `ZG.Mcp.sln`.
2. `src/ZG.Mcp.Core` (netstandard2.0, pure, no Revit): JSON-RPC 2.0 + MCP protocol (initialize with protocol version
   negotiation incl. 2025-06-18 and 2025-03-26, tools/list, tools/call, ping, notifications/initialized,
   resources/list empty, prompts/list empty), tool registry with JSON Schema per tool, result shape
   `{ok, summary, data, warnings}` returned as MCP text content (+ structuredContent), error shape
   `{ok:false, code, message, fix}` as `isError:true`, permission profiles (ReadOnly/Document/Model/Full) with a
   per-tool required level, units helpers (Revit internal feet <-> mm), result size cap (default 16 KB, paginated
   with `cursor`), audit journal writer (jsonl). Use the official `ModelContextProtocol` NuGet ONLY if it runs
   in-process on net48 AND net8 without ASP.NET Core; otherwise implement the protocol subset yourself (likely):
   it is small, write it cleanly and test it.
3. `src/ZG.Mcp.Revit` (the add-in; configurations R22..R27): ribbon tab **ZG**, panel **MCP**: Start/Stop (state
   icon), Permission profile dropdown (default Read Only), "Copy client config" (puts the stdio + HTTP snippets on
   the clipboard), Activity log window (last 500 calls: time, client, tool, ok/error, ms). Server: `HttpListener`
   on `http://127.0.0.1:<free port>/mcp`, streamable HTTP POST (JSON responses; SSE not needed for Z0), bearer
   token required, `Origin` check (reject non-localhost origins), session file
   `%LOCALAPPDATA%\ZG-MCP\sessions\<revit pid>.json` = {pid, revitVersion, port, token, documents, startedUtc};
   deleted on Stop, on `ApplicationClosing`, and stale files (dead pid) ignored/cleaned. Every tool call runs on
   Revit's API thread through ONE ExternalEvent queue (ConcurrentQueue, timeout 60 s → error `REVIT_BUSY` with fix
   "Revit is in a modal dialog or editing mode; finish it and retry"). Never call the Revit API off that thread.
4. `src/ZG.Mcp.Shim` (net8.0, `zg-mcp.exe`): stdio MCP <-> HTTP proxy. On start: find a live session file (pid
   alive AND `GET /health` answers with matching pid) → proxy every JSON-RPC line both ways adding the token.
   `--revit 2024` / `--pid N` pick a session when several Revits run; several and none chosen → use the most
   recent and say so on stderr. **No live Revit → write "ZG MCP: Revit is not running (or the ZG MCP server is not
   started in Revit: ZG tab ▸ Start). Nothing to connect to." to stderr and exit code 2 BEFORE answering
   `initialize`.** Revit exits mid-session → shim exits code 3. The shim never answers any MCP method itself.
5. Tools (Z0, all ReadOnly, all with schema + one-line "when to use" + example in description):
   `revit_status` (version, build, documents open, active doc/view, permission profile, server uptime),
   `model_summary` (active or named doc: levels with elevations mm, grids, phases, worksets, links (loaded?),
   counts per category top 40, units, file path, workshared/central),
   `find_elements` (category / family / type / level / parameter equals-or-contains / in active view / bbox mm;
   paginated limit 50, returns id, uniqueId, category, family, type, level, short location),
   `get_element` (by id or uniqueId: instance + type parameters (name, value, unit, storage, readOnly), location
   point/curve mm, bbox mm, level, host, MEP connectors with connected ids, workset, phase).
   ElementId int (R22–R23) vs long (R24+) behind one compat helper.
6. Tests: `tests/ZG.Mcp.Core.Tests` (xunit): protocol (initialize/version negotiation, tools/list, tools/call ok/
   error, unknown method -32601, bad params -32602, notifications get no response), permissions, pagination, size
   cap, units. `tests/smoke/smoke.py` (python, uses the `mcp` package client over stdio to `zg-mcp.exe`): with no
   Revit → asserts the shim exits 2 and prints the message (run it, it must pass here); with Revit → lists tools and
   calls revit_status (the user runs this part). Also a shim unit test with a fake HTTP server (live session →
   proxies; dead pid → exit 2).
7. `deploy/install.ps1 -Version 2024` (copies the add-in + .addin manifest to `%APPDATA%\Autodesk\Revit\Addins\
   <ver>`, shim to `%LOCALAPPDATA%\ZG-MCP\bin`), new AddInId GUID.
8. Workspace skill for yourself: `.agents/skills/zg-mcp-worker/SKILL.md` (build commands, env quirks above, rules:
   API thread only, compat helper, no-Revit-no-MCP rule, result/error shape, test commands). Keep it short.

## Done means
R22, R24, R25, R27 build 0 errors 0 warnings (all six if the packages exist); core tests green; shim builds; the
no-Revit smoke test passes here. Do not commit (boss commits). Report `docs/reports/Z0.md`: files, design choices
(SDK or own protocol and why), test results, exact steps for the user to test in Revit 2024 (install, Start, Claude
Code / agy config, 5 prompts to try), `## Lessons recorded`. End with: Z0 DONE
