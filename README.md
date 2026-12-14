# ZG MCP

Open-source Model Context Protocol (MCP) server hosted directly inside Autodesk Revit (2022–2027), built for AI BIM-modeller agents.

## Hard Rule: No Revit, No MCP

ZG MCP **never** pretends to talk to Revit when Revit is closed.

- The MCP server runs **inside** the Revit add-in (`http://127.0.0.1:<free port>/mcp`) only while Revit is running and you have clicked **ZG tab ▸ MCP ▸ Start Server**.
- When Revit exits or you click **Stop Server**, the server shuts down and deletes its session file (`%LOCALAPPDATA%\ZG-MCP\sessions\<pid>.json`).
- For stdio MCP clients, `zg-mcp.exe` is a thin proxy. If no live Revit session is running and answering `/health`, `zg-mcp.exe` writes a clear message to `stderr` and **exits with code 2 before completing `initialize`** (no fake tools, no cached state). If Revit closes mid-session, `zg-mcp.exe` exits with code 3.

## Architecture

- **`src/ZG.Mcp.Core`** (`netstandard2.0`, pure C#, no Revit): JSON-RPC 2.0 + MCP protocol (`2025-06-18` and `2025-03-26`), tool registry with JSON Schemas, uniform result/error shapes, permission profiles (`ReadOnly` / `Document` / `Model` / `Full`), Revit feet ↔ mm unit helpers, pagination + 16 KB response cap, JSONL audit journal.
- **`src/ZG.Mcp.Revit`** (Revit 2022–2027 add-in: R22–R24 `net48`, R25–R26 `net8.0-windows`, R27 `net10.0-windows`): **ZG** ribbon tab → **MCP** panel (Start/Stop, Permission dropdown defaulting to Read Only, Copy client config, Activity Log window), localhost Streamable HTTP server, single `ExternalEvent` API-thread dispatcher (60 s timeout → `REVIT_BUSY`).
- **`src/ZG.Mcp.Shim`** (`net8.0`, `zg-mcp.exe`): stdio ↔ localhost HTTP proxy with live session discovery (`--revit 2024`, `--pid <N>`).

## Z0 Read-Only Tools

| Tool | Description |
|---|---|
| `revit_status` | Revit version, build, open documents, active doc/view, permission profile, uptime |
| `model_summary` | Levels (mm), grids, phases, worksets, links (loaded?), top 40 category counts, units, path, worksharing |
| `find_elements` | Search by category, family, type, level, parameter equals/contains, active view, or bbox (mm); paginated (50/page) |
| `get_element` | Inspect by `id` or `uniqueId`: instance + type parameters, location (mm), bbox (mm), level, host, MEP connectors, workset, phase |

## Install (Revit 2022–2027)

Requires .NET 8 SDK (and .NET 10 SDK if building R27).

```powershell
.\deploy\install.ps1 -Version 2024
```

This builds the add-in + shim, copies the add-in and `.addin` manifest to `%APPDATA%\Autodesk\Revit\Addins\2024\`, and installs the stdio shim to `%LOCALAPPDATA%\ZG-MCP\bin\zg-mcp.exe`.

Then in Revit:
1. Open the **ZG** ribbon tab → **MCP** panel.
2. Click **Start Server** (status icon turns green).
3. Click **Copy Config** to put ready-to-paste stdio and live HTTP snippets on your clipboard.

## Client Configuration Snippets

Replace `<YOUR_USER>` with your Windows username (or click **ZG ▸ Copy Config** inside Revit to copy the exact path automatically).

### Claude Code (`~/.claude.json` or project `.mcp.json`)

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

Start the server in Revit and click **ZG ▸ Copy Config** to get the current session's port and bearer token (both rotate every time the server starts):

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
- **Human-controlled permissions**: Permission profile defaults to **Read Only** and can only be changed from the Revit ribbon dropdown—never by an AI client.
- **Audit journal**: Every tool call is logged to `%LOCALAPPDATA%\ZG-MCP\logs\journal.jsonl` and visible live in **ZG ▸ Activity Log**.

## License

MIT License — Copyright (c) 2026 Ziad Gamal. See [LICENSE](LICENSE).
