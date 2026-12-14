# ZG MCP: Revit 2022–2027 MCP server for AI BIM-modeller agents — plan (draft for Ziad's OK)

## Goal
One MCP server that lets any capable AI agent (agy/Gemini, Claude, Nemotron, Qwen/DeepSeek/Kimi/GLM and similar)
work in a live Revit 2022–2027 session **like a professional BIM modeller**: understand the model, model and
modify elements to standards, document (views, sheets, tags, schedules), check its own work, and never damage
the model silently. Built for agents first: predictable tools, compact results, clear errors, safe by default.

## Who uses it and what that means for the design
| Client | Implication |
|---|---|
| agy, Claude Code, Hermes | strong tool use; can handle ~40–60 tools, long JSON |
| Nemotron, Chinese models (Qwen, DeepSeek, GLM, Kimi) via OpenAI-compatible clients | weaker with huge tool lists and nested schemas → **flat schemas, short names, ≤ 25 tools per toolset**, enums over free text, examples in descriptions, results ≤ ~4 KB by default |
| Vision models | `view_capture` returns PNG images of views so the agent can *see* what it modelled |
| Several agents at once | one Revit session, many clients: HTTP transport + a per-client session + a lock on write tools |

## Architecture
```
Agent (any MCP client)
   │ stdio  or  streamable HTTP (localhost)
ZG.Mcp.exe  (.NET 8 standalone bridge: MCP protocol, tool schemas, auth, toolsets, logging)
   │ named pipe (JSON-RPC, local machine only)
ZG.Revit add-in (one per Revit version 2022–2027, loaded in Revit)
   │ ExternalEvent queue → Revit API thread
Revit
```
- **Bridge exe** is version-independent (.NET 8, official `ModelContextProtocol` C# SDK); it starts even when Revit
  is closed and answers `revit_status` ("Revit not running" / which versions + documents are open). Several Revits
  open at once → each add-in registers its own pipe; the agent picks the session.
- **Add-in** multi-targets: 2022/2023/2024 = .NET Framework 4.8, 2025/2026 = .NET 8, 2027 = .NET 10
  (Nice3point Revit API packages per version, same pattern as Turbo-Revit). Version differences (ElementId int →
  long in 2024+, ForgeTypeId units, removed APIs) live in one `Compat` layer.
- **Ribbon**: tab "ZG", panel "MCP": Start/Stop server, status light, **Permission profile** dropdown, Activity log,
  Undo last agent action.
- **Core library** (pure C#, unit-tested without Revit): schemas, validation, unit conversion, result shaping,
  permission rules, audit log.

## Safety model (the part that makes it "professional")
1. **Permission profiles** set by the human in Revit, not by the agent: `Read only` · `Document` (views, sheets,
   tags, dims, schedules) · `Model` (create/modify elements) · `Full` (delete, purge, run C#, save/sync).
2. **Every write tool has `dry_run`** (default true for destructive tools): returns what *would* change (counts,
   element ids, warnings) without committing — done by running the change in a transaction and rolling back.
3. **One agent action = one named Undo step** ("ZG: create 12 walls"); `undo_last` tool + ribbon button.
4. **Change journal**: every committed action recorded (who/which client, tool, args, element ids created/changed/
   deleted, Revit warnings) in `<model folder>\ZG-MCP\journal.jsonl` and visible in the Activity window.
5. **Revit warnings and failures returned to the agent** (not swallowed): "Wall 123 overlaps wall 456".
6. Workshared models: checks element ownership/borrowing before writing; never syncs unless profile = Full and the
   tool is called with `confirm: true`.
7. Limits: max elements per write call (default 500), max result size, timeout per call; long jobs return a job id.

## Tool catalogue (grouped into toolsets the client can enable)
Names are verbs on BIM objects. All lengths in **mm** in and out by default (`units` option), angles in degrees,
points as `[x,y,z]`, elements referenced by id **or** UniqueId.

**core (always on, ~10)**: `revit_status`, `list_documents`, `set_active_document`, `model_summary` (levels,
grids, phases, worksets, links, disciplines, counts per category), `find_elements` (category, family/type, level,
parameter filters, bbox, in view; paginated), `get_element` (params, location, type, host, connectivity),
`get_types` (loaded family types per category), `undo_last`, `journal`, `toolsets`.

**view (~8)**: `list_views`, `open_view`, `view_capture` (PNG of a view/region, optional element highlight),
`create_view` (plan, ceiling, section by line/box, 3D, elevation), `set_view_range`, `crop_view`,
`apply_view_template`, `isolate_elements`.

**architecture / structure (~15)**: `create_levels`, `create_grids`, `create_walls` (polyline, type, base/top
constraint), `create_floors`, `create_ceilings`, `create_roofs`, `place_doors_windows` (host wall + offset),
`create_rooms`, `place_columns`, `create_beams`, `create_openings`, `join_or_cut`, `modify_elements` (move/rotate/
mirror/copy/array), `set_parameters` (bulk, typed), `change_type`.

**mep (~15)**: `create_pipes` / `create_ducts` / `create_cable_trays` / `create_conduits` (polyline routes with auto
fittings, system, size, slope, offset), `connect_elements`, `place_mep_equipment` / `place_fixtures` /
`place_terminals`, `size_and_slope`, `trace_system` (walk connectors), `disconnected_ends`, `route_between`
(simple orthogonal routing with clearance), `place_supports` (Turbo-Support engine), `insulate`.

**families (~6)**: `load_family`, `place_family_instance` (point, host, face), `list_family_parameters`,
`create_family_type`, `edit_family_parameters` (in family doc), `create_simple_family` (from templates, like the
built-in support families).

**documentation (~10)**: `create_sheets`, `place_views_on_sheet`, `tag_elements`, `dimension_elements`,
`auto_annotate_view` (Turbo-ShopDraw engine), `create_schedule`, `export_schedule_csv`, `create_text_note`,
`revision_cloud`, `export` (PDF/DWG/IFC/NWC).

**qa (~8)**: `model_warnings`, `clash_check` (category vs category, host + links), `audit_model` (unplaced
rooms, unhosted elements, duplicate marks, empty tags, unjoined walls, in-place families, file size drivers),
`check_parameters` (required parameters filled per category), `standards_check` (naming, worksets, view templates
against a rules file), `compare_snapshots` (what changed since a saved snapshot).

**data (~5)**: `export_elements` (CSV/JSON), `import_parameters` (CSV/Excel → params, dry run first),
`snapshot_model`, `links_info`, `coordinates` (survey/project base points, shared coords).

**expert (Full profile only)**: `run_csharp` (sandboxed: transaction wrapper, timeout, dry run), `run_dynamo_graph`
(optional, later).

Total ~85 tools, but a client only sees the toolsets it enables (default for small models: `core + view + one
discipline`). `toolsets` lets the agent turn groups on/off at runtime (`tools/list_changed` notification).

## Agent-friendliness rules (applied to every tool, enforced by tests)
- Description: one line *when to use* + one example call. Flat args, enums, sensible defaults.
- Results: `{ok, summary (1 line human text), data, warnings, next_hints}`; lists paginated (`cursor`), default
  limit 50; big outputs written to a file and the path returned.
- Errors: `{ok:false, code, message, fix}` — e.g. `LEVEL_NOT_FOUND`, "Level 'L3' not found; existing: L1, L2,
  Roof" — so weaker models can self-correct.
- Ids returned for everything created, so the next call can chain.
- Same names/args across Revit versions; version gaps reported as `NOT_SUPPORTED_IN_VERSION`.
- **MCP resources** for read-only context the agent can pull: `revit://model/summary`, `revit://view/active`,
  `revit://standards` (the office BIM standard the agent must follow).
- **MCP prompts** (playbooks): "Model a floor from a CAD plan", "Route and size a drainage system", "Prepare
  shop-drawing sheets", "QA the model before submission" — step-by-step instructions that make smaller models
  behave like a modeller.

## Testing
- Core: unit tests (schemas, units, permission rules, result shaping).
- Add-in: an in-Revit test runner (ribbon "Self test") that runs every tool on a sample model per version and writes
  a report — this is how 2022–2027 are verified (only Revit 2024 is installed on this PC; other versions on
  machines that have them).
- Agent evals: a fixed task set (e.g. "create 4 walls and a door", "tag all pipes in view L1", "find disconnected
  ducts") run with agy, Claude, and one Chinese model; measure success, tool calls, errors. Tool descriptions are
  tuned from these results.
- MCP smoke client (from the mcp-builder skill) in CI for the bridge.

## Distribution
Installer exe (Inno Setup, same as Turbo-Revit): add-ins for each installed Revit 2022–2027 + `ZG.Mcp.exe`; prints
the config snippets for Claude Desktop / Claude Code / agy / Hermes / generic OpenAI-compatible clients; optional
HTTP mode with a local token.

## Phases
| Phase | Weeks | Deliverable |
|---|---|---|
| Z0 Foundation | 1–2 | Solution (bridge + add-in 2022–2027 + core + tests), pipe protocol, ExternalEvent dispatcher, ribbon, permission profiles, journal, `revit_status`/`model_summary`/`find_elements`/`get_element`; smoke test from Hermes |
| Z1 Read + view | 3 | core + view toolsets incl. `view_capture`, resources |
| Z2 Model (arch/struct) | 4–5 | levels, grids, walls, floors, doors, columns, beams, modify, parameters; dry run + undo for all |
| Z3 MEP | 6–7 | pipes/ducts/trays/conduit with fittings, connect, trace, disconnected ends, supports (Turbo-Support engine) |
| Z4 Documentation | 8–9 | sheets, views on sheets, tags, dims, schedules, export, ShopDraw engine |
| Z5 QA + data | 10 | warnings, clash, audit, standards check, CSV in/out, snapshots |
| Z6 Families + expert | 11 | family tools, `run_csharp` sandbox |
| Z7 Agent evals + hardening | 12–13 | eval suite with 3 model families, description tuning, multi-client HTTP, installer, docs |

## Open decisions (need your OK)
1. Name/branding: "ZG MCP", ribbon tab **ZG**, namespace `ZG.*` — OK?
2. Separate product from Turbo-Revit (own repo `D:\ZG-MCP`, own installer), reusing Turbo-Support / ShopDraw engines
   as shared libraries — recommended. Or ship inside Turbo-Revit?
3. Transport default: stdio for single agent + optional HTTP for multi-agent — OK?
4. Revit 2022/2023 support: I can build for them, but only 2024 is installed here — can you test 22/23/25/26/27
   on another machine, or should I install trial versions?
5. `run_csharp` in v1 (powerful, risky) or later?
6. Office BIM standard file (naming, worksets, view templates, required parameters) — do you have one, or do I write
   a default?


## Decisions (Ziad, 2026-12-14; recommended options taken where he did not choose)
1. **Open source** (MIT licence), own repo `D:\ZG-MCP` (GitHub `ziadgamal1/ZG-MCP`, public when Z0 passes his test).
   Name "ZG MCP", ribbon tab **ZG**, namespaces `ZG.*`. Separate from Turbo-Revit; no Turbo-Revit code copied in
   Z0 (engines can be added later as separate packages).
2. **No Revit, no MCP (hard rule).** The MCP server must not run, list tools or answer anything when Revit is not
   running: an agent must never think it is talking to Revit when it isn't. Therefore the MCP server is **hosted
   inside the Revit add-in** (streamable HTTP on `127.0.0.1`, random free port + per-session token, written to
   `%LOCALAPPDATA%\ZG-MCP\sessions\<pid>.json`, deleted on Revit exit / server stop). The server exists only while
   Revit runs and the user started it (ribbon Start; optional auto-start setting).
   For stdio clients a tiny `zg-mcp.exe` shim proxies stdio <-> that HTTP endpoint; if no live Revit session file
   (or the pid is dead / endpoint not answering), it prints a clear error to stderr and **exits non-zero without
   completing the MCP handshake** (no fake tools, no cached data). If Revit closes mid-session, the shim exits.
   This replaces the "bridge answers revit_status when Revit is closed" idea above.
3. Transport: in-Revit streamable HTTP (multi-agent) + stdio shim (single agent).
4. Revit 2022–2027 built (R22–R24 net48, R25–R26 net8, R27 net10); only 2024 is installed here, the user tests 2024
   first; other versions as he gets machines.
5. `run_csharp`: later (Z6), Full profile only.
6. BIM standard: **ISO 19650** (Ziad). Default `standards/iso19650.json` used by `standards_check`, the
   `revit://standards` resource and the QA playbook (Z5):
   - Information container naming per ISO 19650-2 national annex (UK NA field order):
     `Project-Originator-Volume/System-Level/Location-Type-Role-Number`, fields from configurable code lists
     (role codes A, B, C, D, E, F, G, H, I, K, L, M, P, Q, S, T, W, X, Y, Z; level codes like ZZ / XX / 00 / 01 / B1 /
     RF), applied to the model file name, sheets (number + name) and exports (PDF / DWG / IFC / NWC file names).
   - Status codes (S0 WIP, S1-S4 shared, A1..An published, B1..Bn, CR) and revisions (P01.01 WIP, P01 preliminary,
     C01 contractual) on sheets and in exports.
   - CDE states (WIP / Shared / Published / Archived) recorded in the change journal and export metadata.
   - Model checks the standard implies, tuned by the project's BEP/EIR: shared coordinates set, project base and
     survey points, units, required parameters per category (configurable), worksets per discipline/volume.
   ISO 19650 sets the information management process and naming; it does NOT define Revit view, family or workset
   names, so those rules stay office-configurable on top of it. Project-specific code lists come from the BEP.
