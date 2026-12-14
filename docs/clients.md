# Supported AI Apps & Config Formats (`docs/clients.md`)

ZG MCP registers a single server entry named **`zg-revit`** pointing to the installed stdio shim:

```text
%LOCALAPPDATA%\ZG-MCP\bin\zg-mcp.exe
```

No extra CLI arguments are added (`zg-mcp.exe` automatically discovers the active Revit session and exits with code 2 when Revit is closed).

## Verified Client Matrix

| App ID | Display Name | Config Path (Windows) | Format & Root Key | Entry Written | Verified on This PC? | Source |
|---|---|---|---|---|---|---|
| `claude-desktop` | Claude Desktop | `%APPDATA%\Claude\claude_desktop_config.json` (or MSIX `%LOCALAPPDATA%\Packages\Claude_*\LocalCache\Roaming\Claude\claude_desktop_config.json` if present) | JSON (`mcpServers`) | `{"command": "..."}` | No (app not installed on this PC) | Anthropic Claude Desktop MCP docs & Windows Store MSIX virtualization path |
| `claude-code` | Claude Code | `~\.claude.json` | JSON (`mcpServers`) | `{"type": "stdio", "command": "..."}` | Partial (`~\.claude` dir present on this PC; `~\.claude.json` created on first user-scope MCP write) | Anthropic Claude Code user-scope MCP config docs |
| `antigravity` | Antigravity (agy) | `~\.gemini\config\mcp_config.json` | JSON (`mcpServers`) | `{"command": "..."}` | **Yes** (19 existing servers verified; `agy.exe` present at `%LOCALAPPDATA%\agy\bin\agy.exe`) | Local built-in doc `~\.gemini\antigravity-cli\builtin\skills\agy-customizations\docs\mcp_servers.md` + live file inspection |
| `antigravity-ide` | Antigravity IDE | `~\.gemini\antigravity\mcp_config.json` | JSON (`mcpServers`) | `{"command": "..."}` | **Yes** (`Antigravity.exe` at `%LOCALAPPDATA%\Programs\antigravity\Antigravity.exe` + live file with `mcpServers`) | Live file inspection on this PC |
| `gemini-cli` | Gemini CLI | `~\.gemini\settings.json` | JSON (`mcpServers`) | `{"command": "..."}` | **Yes** (`~\.gemini\settings.json` present with `security` + `mcpServers` keys) | Live file inspection + Google Gemini CLI docs |
| `cursor` | Cursor | `~\.cursor\mcp.json` | JSON (`mcpServers`) | `{"command": "..."}` | No (app not installed on this PC) | Cursor global MCP configuration docs |
| `windsurf` | Windsurf | `~\.codeium\windsurf\mcp_config.json` | JSON (`mcpServers`) | `{"command": "..."}` | No (app not installed on this PC) | Codeium Windsurf MCP configuration docs |
| `vscode` | VS Code (Copilot) | `%APPDATA%\Code\User\mcp.json` | JSON (`servers`) | `{"type": "stdio", "command": "..."}` | **Yes** (`%APPDATA%\Code\User` + `Code.exe` present on this PC; `mcp.json` created on connect) | VS Code Copilot user-level MCP configuration docs |
| `codex` | OpenAI Codex | `~\.codex\config.toml` | TOML (`[mcp_servers.zg-revit]`) | `command = "C:\\...\\zg-mcp.exe"` | No (app not installed on this PC) | OpenAI Codex CLI `config.toml` MCP docs |
| `hermes` | Hermes | `%HERMES_HOME%\config.yaml` → `D:\Hermes\home\config.yaml` (if present) → `~\.hermes\config.yaml` | YAML (`mcp_servers`) | `zg-revit:\n  command: "C:\\...\\zg-mcp.exe"\n  enabled: true` | **Yes** (`HERMES_HOME=D:\Hermes\home`, `D:\Hermes\home\config.yaml` verified with `mcp_servers:` + `hermes.exe`) | Live file inspection on this PC (`D:\Hermes\home\config.yaml` lines 2522–2530) |

## Detection Rules ("Not installed")

An app is marked **Not installed** (and its **Connect** button is disabled with a tooltip) when neither its expected config directory/file nor its known Windows executable is present:

- **Claude Desktop**: `%APPDATA%\Claude`, `%LOCALAPPDATA%\Packages\Claude_*`, `%LOCALAPPDATA%\AnthropicClaude\claude.exe`, or `%LOCALAPPDATA%\Programs\claude\Claude.exe`.
- **Claude Code**: `~\.claude.json`, `~\.claude`, `%USERPROFILE%\.local\bin\claude.exe`, `%APPDATA%\npm\claude.cmd`, or `claude` on `PATH`.
- **Antigravity (agy)**: `~\.gemini\config\mcp_config.json`, `~\.gemini\config`, `%LOCALAPPDATA%\agy\bin\agy.exe`, or `agy` on `PATH`.
- **Antigravity IDE**: `~\.gemini\antigravity\mcp_config.json`, `~\.gemini\antigravity`, or `%LOCALAPPDATA%\Programs\antigravity\Antigravity.exe`.
- **Gemini CLI**: `~\.gemini\settings.json`, `%APPDATA%\npm\gemini.cmd`, or `gemini` on `PATH`.
- **Cursor**: `~\.cursor`, `%LOCALAPPDATA%\Programs\cursor\Cursor.exe`, or `cursor` on `PATH`.
- **Windsurf**: `~\.codeium\windsurf`, `%LOCALAPPDATA%\Programs\windsurf\Windsurf.exe`, or `windsurf` on `PATH`.
- **VS Code (Copilot)**: `%APPDATA%\Code\User`, `%LOCALAPPDATA%\Programs\Microsoft VS Code\Code.exe`, `C:\Program Files\Microsoft VS Code\Code.exe`, or `code` on `PATH`.
- **OpenAI Codex**: `~\.codex`, `%APPDATA%\npm\codex.cmd`, or `codex` on `PATH`.
- **Hermes**: `%HERMES_HOME%\config.yaml`, `D:\Hermes\home\config.yaml`, `~\.hermes`, or `hermes` on `PATH`.

## Safety & Atomic Write Guarantees

1. **Backup before write**: Whenever an existing config file is modified, a timestamped copy is created right next to it (`<filename>.zgbak-yyyyMMdd-HHmmss`) before touching the original.
2. **Parse & validate before write**:
   - **JSON**: parsed with `Newtonsoft.Json` (`JObject.Parse`). Invalid JSON or non-object roots are never overwritten; status reports `"Config file has errors, open it"`.
   - **TOML**: validated line-by-line (balanced quotes/headers, valid section structure) and updated via targeted `[mcp_servers.zg-revit]` section edit, preserving all comments and unrelated tables.
   - **YAML**: validated (rejects tab indentation and malformed top-level `mcp_servers` scalar values) and updated as text, inserting or replacing only the `zg-revit` child block under `mcp_servers:` while keeping every comment and existing server untouched.
3. **Atomic write**: written to a temporary file in the same directory using UTF-8 without BOM and 2-space indentation, then moved into place.
4. **Idempotent Connect & Disconnect**: connecting twice produces the exact same entry without duplicating blocks; disconnecting removes only `zg-revit` and leaves all other servers intact.
5. **Restart tracking**: if a target desktop app process (e.g., `Claude`, `Antigravity`, `Code`, `Cursor`, `Windsurf`) is running at the moment of Connect, the UI remembers the process start signature and shows **Needs restart** until that process restarts.
