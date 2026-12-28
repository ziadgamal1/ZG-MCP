# ZG MCP

Open-source Model Context Protocol (MCP) server hosted directly inside Autodesk Revit (2022–2027), built for AI BIM-modeller agents.

## Hard Rule: No Revit, No MCP

ZG MCP **never** pretends to talk to Revit when Revit is closed.

- The MCP server runs **inside** the Revit add-in (`http://127.0.0.1:<free port>/mcp`) only while Revit is running and the server is started (**Add-Ins tab ▸ ZG MCP ▸ Start**, or optional auto-start).
- When Revit exits or you click **Stop**, the server shuts down and deletes its session file (`%LOCALAPPDATA%\ZG-MCP\sessions\<pid>.json`).
- Closing the **ZG MCP** control window does **not** stop the server; reopen it anytime from **Add-Ins ▸ ZG MCP**.
- For stdio MCP clients, `zg-mcp.exe` is a thin proxy. If no live Revit session is running and answering `/health`, `zg-mcp.exe` writes a clear message to `stderr` and **exits with code 2 before completing `initialize`** (no fake tools, no cached state). If Revit closes mid-session, `zg-mcp.exe` exits with code 3.

## Privacy: optional usage statistics

Off by default. The ZG MCP window asks once, and nothing is sent unless you choose **Yes, share**. Change it anytime with the checkbox in the same window.

- **Sent per tool call:** tool name, outcome (ok / refused / timeout / fault), error code, duration, AI app name from a fixed list, ZG MCP version, Revit year, time, and a random installation id.
- **Never sent:** model or file names, paths, element data, parameter values, prompts, tool arguments or error message text.
- **Where:** PostHog Cloud EU (Germany). As with any web request, the server sees your IP address while receiving it; ZG MCP asks PostHog to store `0.0.0.0` instead and to skip location lookup.
- **Stopping** drops unsent events and deletes the random id. The code is `src/ZG.Mcp.Core/UsageTelemetry.cs`.

## Architecture

- **`src/ZG.Mcp.Core`** (`netstandard2.0`, pure C#, no Revit): JSON-RPC 2.0 + MCP protocol (`2025-06-18` and `2025-03-26`), tool registry with JSON Schemas, uniform result/error shapes, permission profiles (`ReadOnly` / `Document` / `Model` / `Full`), Revit feet ↔ mm unit helpers, pagination + 16 KB response cap, JSONL audit journal.
- **`src/ZG.Mcp.Revit`** (Revit 2022–2027 add-in: R22–R24 `net48`, R25–R26 `net8.0-windows`, R27 `net10.0-windows`): **Add-Ins** tab → **ZG MCP** panel → one **ZG MCP** button (32 px icon with live green/grey state dot and status tooltip) opening a modeless control window (Server Start/Stop + auto-start checkbox, Permission profile dropdown with explanations, one-click Copy Client Config buttons, embedded 500-call Activity Log), localhost Streamable HTTP server, single `ExternalEvent` API-thread dispatcher (60 s timeout → `REVIT_BUSY`).
- **`src/ZG.Mcp.Shim`** (`net8.0`, `zg-mcp.exe`): stdio ↔ localhost HTTP proxy with live session discovery (`--revit 2024`, `--pid <N>`).
- **Single-source version**: defined once in `Directory.Build.props` (`ZgMcpVersion`) and surfaced in the ZG MCP window title, `revit_status`, MCP `serverInfo`, and the Windows installer filename.

## Tools (Z0–Z4 + Z6a Families — 66 Tools)

| Tool | Permission | Description |
|---|---|---|
| `revit_status` | Read Only | ZG MCP version, Revit version/build, open documents, active doc/view, permission profile, uptime |
| `get_operation` | Read Only | Poll status or retrieve the final result of a timed-out `STILL_RUNNING` operation without waiting on Revit's API thread |
| `model_summary` | Read Only | Levels (mm), grids, phases, worksets, links (loaded?), top 40 category counts, units, path, worksharing |
| `find_elements` | Read Only | Search by category, family, type, level, parameter equals/contains, active view, or bbox (mm); paginated (50/page) |
| `get_element` | Read Only | Inspect by `id` or `uniqueId`: instance + type parameters, location (mm), bbox (mm), level, host, MEP connectors, workset, phase |
| `list_views` | Read Only | List views by type, level, name, template flag, or sheet placement (paginated) |
| `open_view` | Read Only | Activate and bring a view to the front in Revit by id or name |
| `view_capture` | Read Only | Export a view (plan, section, 3D, or sheet) as PNG base64 image with optional element highlight and region crop |
| `create_view` | Document | Create floor/ceiling/structural plan, section, elevation, 3D isometric, or drafting view (`dry_run`, `unique_name`) |
| `set_view_range` | Document | Set a plan view's top, cut, bottom, and depth planes in mm (`dry_run`) |
| `crop_view` | Document | Crop a view from bbox (mm) or element ids + padding, verify crop within 5 mm, and optionally detach a controlling scope box (`dry_run`) |
| `set_view_properties` | Document | Update scale, detail level, discipline, visual style, phase, and phase filter (`dry_run`) |
| `apply_view_template` | Document | Apply or clear a view template by name or id (`dry_run`) |
| `isolate_elements` | Document | Temporarily isolate or hide elements/categories in a view, or reset (`dry_run`) |
| `create_levels` | Model | Create levels at mm elevations, optionally creating floor plans (`dry_run`) |
| `create_grids` | Model | Create straight or arc grid lines in mm (`dry_run`) |
| `create_walls` | Model | Create open/closed wall polylines with type, base/top constraints or height, structural flag, location line (`dry_run`) |
| `create_floors` | Model | Create floor slabs from closed boundary polygons with optional inner holes (`dry_run`) |
| `create_ceilings` | Model | Create ceilings (`Ceiling.Create`, R22+) from boundary polygons + height mm (`dry_run`) |
| `create_roofs` | Model | Create footprint roofs with flat or per-edge slopes in degrees (`dry_run`) |
| `place_doors_windows` | Model | Place doors/windows in host walls by offset mm or point, sill height, flip hand/facing (`dry_run`) |
| `create_rooms` | Model | Place rooms by point or automatically in all enclosed regions on a level (`dry_run`) |
| `place_columns` | Model | Place structural or architectural columns with base/top levels, offsets, rotation (`dry_run`) |
| `create_beams` | Model | Create structural framing beams with z justification (`dry_run`) |
| `create_openings` | Model | Create shaft, rectangular wall, or polygon floor openings (`dry_run`) |
| `create_stairs` | Model | Create a straight stair run or two runs with mid-height landing (straight/left/right) and railings inside `StairsEditScope` (`dry_run`) |
| `modify_elements` | Model | Move, rotate, mirror, copy, or linearly array elements (`dry_run`) |
| `set_parameters` | Model | Bulk-set instance or type parameters with mm/m²/m³/deg unit conversion (`dry_run`) |
| `change_type` | Model | Change element family type by `'Family: Type'` name or id (`dry_run`) |
| `join_or_cut` | Model | Join, unjoin, switch join order, cut, or uncut geometry pairs (`dry_run`) |
| `delete_elements` | Full | Delete elements (`dry_run` defaults to `true`; previews cascaded dependent elements before deleting) |
| `create_pipes` | Model | Create pipe polyline routes with automatic Routing Preferences elbows and optional slope (‰ or %) (`dry_run`) |
| `create_ducts` | Model | Create round/rectangular duct polyline routes with automatic elbows (`dry_run`) |
| `create_cable_trays` | Model | Create cable tray polyline routes with automatic elbows (`dry_run`) |
| `create_conduits` | Model | Create conduit polyline routes with automatic elbows (`dry_run`) |
| `connect_elements` | Model | Connect MEP connectors via auto/direct/union/transition/elbow/tee (`dry_run`) |
| `disconnect` | Model | Disconnect connectors between two MEP elements or all connectors on one element (`dry_run`) |
| `tee_into` | Model | Split a pipe/duct header and add a perpendicular branch + tee (or duct takeoff tap without splitting) in one atomic transaction (`dry_run`) |
| `assign_circuit` | Model | Create an electrical circuit from elements and optionally assign it to a panel after validating connectors and voltages (`dry_run`) |
| `place_mep_equipment` | Model | Place mechanical, electrical, or plumbing equipment (R23+) with optional pipe/duct auto-connect (`dry_run`) |
| `place_fixtures` | Model | Place plumbing/lighting/sprinkler fixtures with optional host face and connect (`dry_run`) |
| `place_terminals` | Model | Place air terminals (diffusers/grilles) with optional ceiling face host and duct connect (`dry_run`) |
| `size_and_slope` | Model | Resize MEP segments/runs and apply pipe slopes keeping start fixed (`dry_run`) |
| `trace_system` | Read Only | Walk connected MEP connectors returning elements, branches, open ends, and system name (paginated) |
| `disconnected_ends` | Read Only | Find open MEP connectors by view/level/system/all and category (paginated) |
| `route_between` | Model | Plan and build a clash-checked 3-leg orthogonal route (XY-first or Z-first) between two open connectors (`dry_run`) |
| `insulate` | Model | Apply or remove pipe/duct insulation by ids or system name (`dry_run`) |
| `place_supports` | Model | Place generic point-based MEP hangers/supports along pipe/duct runs with size-based spacing and fitting exclusions (`dry_run`) |
| `create_sheets` | Document | Create drawing sheets with unique numbers, names, and title block types (`dry_run`) |
| `place_views_on_sheet` | Document | Place views on a sheet at explicit mm coordinates or auto shelf-packed inside title block usable area (`dry_run`) |
| `list_sheets` | Read Only | List sheets with number, name, title block, viewport count, and current revision (paginated) |
| `tag_elements` | Document | Tag elements (including rooms, areas, and spaces) by ids or category with optional leader, overlap-avoiding nudging, and skip-already-tagged (`dry_run`) |
| `create_room_tags` | Document | Tag specific rooms or all placed rooms visible in a view, skipping already-tagged rooms unless `retag:true` (`dry_run`) |
| `dimension_elements` | Document | Create continuous dimension strings across grids, wall faces/centerlines, or family centers (`dry_run`) |
| `create_text_note` | Document | Place text note annotations in a view at [x,y,z] mm (`dry_run`) |
| `revision_cloud` | Document | Create revision cloud polygons linked to existing or newly created ISO 19650 revisions (`dry_run`) |
| `create_schedule` | Document | Create category schedules with fields, filters, and sorting/grouping (`dry_run`) |
| `export_schedule_csv` | Read Only | Export schedule data as paginated CSV text or UTF-8 CSV file |
| `export` | Document | Export sheets/views to PDF, DWG, IFC, or NWC with validated ISO 19650-2 container names (`dry_run`) |
| `find_family_files` | Read Only | Search `.rfa` files in Revit library paths, default year libraries, and configured Family folders (max depth 6, 5000 files, 10 s; paginated) |
| `load_family` | Model | Load `.rfa` by path or name search with overwrite mode (`IFamilyLoadOptions`), type-catalog `.txt` subset, and newer-version guard (`dry_run`) |
| `list_loaded_families` | Read Only | List loaded families filtered by category, name, or in-place flag with types, ids, and instance counts (paginated) |
| `place_family_instance` | Model | Generic placement for any loadable family matching `FamilyPlacementType` (level, two-level, hosted, nearest-face, line-based, view-based) (`dry_run`) |
| `duplicate_family_type` | Model | Duplicate an existing family/element type with optional unit-aware parameter overrides (`dry_run`) |
| `reload_family` | Model | Reload an already-loaded family from `.rfa` with `types_only` or `types_and_parameters` overwrite (`dry_run`) |
| `purge_unused_family_types` | Full | Purge loadable family types with zero placed instances (`dry_run` defaults to `true`) |

### MCP Resources

- `revit://model/summary` (`application/json`) — active model summary
- `revit://view/active` (`application/json`) — active view name, type, level, scale, crop box, and plan view range
- `revit://mep/systems` (`application/json`) — Piping, Mechanical (HVAC), and Electrical system types with counts
- `revit://standards` (`application/json`) — ISO 19650-2 (UK National Annex) container naming rules, code lists, and CDE states (`standards/iso19650.json`, overridable in `%LOCALAPPDATA%\ZG-MCP\standards\iso19650.json`)

## Install (Revit 2022–2027)

### Option 1 — Windows Installer (recommended, per-user, no admin required)

Build or download `ZG-MCP-Setup-<version>.exe` (built into `deploy/installer/output/`):

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\deploy\build-installer.ps1 -Version 1.4.0
```

Run `ZG-MCP-Setup-1.4.0.exe` (with Revit closed):
- Displays the MIT license.
- Pre-ticks every Revit year (2022–2027) detected in `%APPDATA%\Autodesk\Revit\Addins\<year>`.
- Optional final page pre-ticks detected AI apps (Claude Desktop, Claude Code, Antigravity, Gemini CLI, Cursor, Windsurf, VS Code, OpenAI Codex, Hermes) to connect `zg-revit` automatically with backups.
- Installs each selected year's add-in + `.addin` manifest and copies the stdio shim to `%LOCALAPPDATA%\ZG-MCP\bin\zg-mcp.exe`.
- The uninstaller cleanly removes all installed add-ins, manifests, `%LOCALAPPDATA%\ZG-MCP\bin`, and `%LOCALAPPDATA%\ZG-MCP\sessions`.

### Option 2 — Developer PowerShell Script (single Revit version)

Requires .NET 8 SDK (and .NET 10 SDK if building R27):

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\deploy\install.ps1 -Version 2024
```

### Using ZG MCP in Revit (No CLI Needed)

1. Open Revit and go to the built-in **Add-Ins** ribbon tab → **ZG MCP** panel.
2. Click the **ZG MCP** button to open the modeless control window.
3. Click **Start** (the button badge turns green, and you can optionally tick **Start automatically when Revit opens**).
4. In the **Connect your AI app** tab, click **Connect** next to Claude, Antigravity, VS Code, Hermes, Cursor, Windsurf, Gemini CLI, or Codex (or click **Connect all detected**). Every config file is backed up (`*.zgbak-<time>`) before editing. See [docs/clients.md](docs/clients.md) for exact paths and formats.

### Optional IT / CLI Auto-Connect Subcommands

`zg-mcp.exe` also exposes non-MCP utility subcommands (they never answer MCP handshake methods):

```powershell
zg-mcp.exe list-apps
zg-mcp.exe connect --app claude-desktop
zg-mcp.exe connect --all
zg-mcp.exe disconnect --app claude-desktop
```

## Several agents at once

- Calls run one at a time. Agents take turns, and Revit gets its thread back between calls (after about 0.1 s of work), so the window keeps responding.
- An agent may have 8 calls waiting, all agents together 32. More are refused with `QUEUE_FULL`; nothing runs.
- An edited element is reserved for that agent for 30 seconds. Another agent's edit gets `ELEMENT_IN_USE` with `retryAfterSeconds`; nothing runs. Reads and dry runs are never blocked.
- Stopping ZG MCP or closing Revit cancels waiting calls (`SERVER_STOPPED`).

Give each agent its own area or discipline. Direct HTTP clients should send their own `X-ZG-Client` header, so they are not mixed up.

## Client Configuration Snippets

Replace `<YOUR_USER>` with your Windows username (or use the copy buttons inside the **ZG MCP** window in Revit).

### Claude Code

CLI command:
```powershell
claude mcp add --transport stdio zg-revit -- "C:\Users\<YOUR_USER>\AppData\Local\ZG-MCP\bin\zg-mcp.exe"
```

Or in `~/.claude.json` / `.mcp.json`:
```json
{
  "mcpServers": {
    "zg-revit": {
      "command": "C:\\Users\\<YOUR_USER>\\AppData\\Local\\ZG-MCP\\bin\\zg-mcp.exe",
      "args": ["--revit", "2024"]
    }
  }
}
```

### Claude Desktop (`%APPDATA%\Claude\claude_desktop_config.json`)

```json
{
  "mcpServers": {
    "zg-revit": {
      "command": "C:\\Users\\<YOUR_USER>\\AppData\\Local\\ZG-MCP\\bin\\zg-mcp.exe"
    }
  }
}
```

### Antigravity / `agy` (`~/.gemini/antigravity/mcp_config.json` or CLI MCP config)

```json
{
  "mcpServers": {
    "zg-revit": {
      "command": "C:\\Users\\<YOUR_USER>\\AppData\\Local\\ZG-MCP\\bin\\zg-mcp.exe",
      "args": ["--revit", "2024"]
    }
  }
}
```

### Hermes (`~/.hermes/config.yaml`)

```yaml
mcp_servers:
  zg-revit:
    command: "C:\\Users\\<YOUR_USER>\\AppData\\Local\\ZG-MCP\\bin\\zg-mcp.exe"
    args: ["--revit", "2024"]
```

### Generic Streamable HTTP Client (multi-agent / direct HTTP)

Start the server in Revit and click **Copy HTTP endpoint (+token)** in the **ZG MCP** window (both the port and Bearer token rotate every time the server starts):

```json
{
  "mcpServers": {
    "zg-revit-http": {
      "url": "http://127.0.0.1:<PORT>/mcp",
      "headers": {
        "Authorization": "Bearer <SESSION_TOKEN>"
      }
    }
  }
}
```

## Security Notes

- **Loopback only**: `HttpListener` binds strictly to `127.0.0.1` on an ephemeral free port.
- **Per-session Bearer token**: 256-bit cryptographically random hex token required on every `/mcp` and `/health` request, verified in constant time.
- **Origin validation**: Any request carrying a non-localhost `Origin` header is rejected with `403 Forbidden` (prevents browser CSRF / DNS rebinding).
- **Human-controlled permissions**: Permission profile defaults to **Read Only** and can only be changed from the **ZG MCP** window in Revit—never by an AI client.
- **Audit journal**: Every tool call is logged to `%LOCALAPPDATA%\ZG-MCP\logs\journal.jsonl` and visible live in the **ZG MCP** window's Activity Log.

## License

MIT License — Copyright (c) 2026 Ziad Gamal. See [LICENSE](LICENSE).
