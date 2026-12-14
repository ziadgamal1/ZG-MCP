# Z0c Report — One-Click "Connect Your AI App" (UI, Core Logic, Shim CLI & Installer 0.2.0)

## Per-App Verification Matrix

| App ID | Display Name | Config Path (Windows) | Verified on This PC? | Format | Unit Test Coverage |
|---|---|---|---|---|---|
| `claude-desktop` | Claude Desktop | `%APPDATA%\Claude\claude_desktop_config.json` (or MSIX `%LOCALAPPDATA%\Packages\Claude_*\LocalCache\Roaming\Claude\claude_desktop_config.json`) | **N** (not installed on this PC; `list-apps` reported `Not installed`) | JSON (`mcpServers`, `{"command": "..."}`) | Standard + MSIX preference, existing servers kept, backup, idempotent connect/disconnect |
| `claude-code` | Claude Code | `~\.claude.json` | **Y** (`~\.claude` dir detected on this PC; `list-apps` reported `Not connected`) | JSON (`mcpServers`, `{"type": "stdio", "command": "..."}`) | Existing servers kept, `type: "stdio"`, backup, UTF-8 no BOM, idempotent connect/disconnect |
| `antigravity` | Antigravity (agy) | `~\.gemini\config\mcp_config.json` | **Y** (live file with 19 servers + `agy.exe` + local built-in `mcp_servers.md` doc verified) | JSON (`mcpServers`, `{"command": "..."}`) | Existing servers kept, Windows path escaping, backup, idempotent connect/disconnect |
| `antigravity-ide` | Antigravity IDE | `~\.gemini\antigravity\mcp_config.json` | **Y** (live file + `Antigravity.exe` verified on this PC) | JSON (`mcpServers`, `{"command": "..."}`) | Existing servers kept, backup, idempotent connect/disconnect |
| `gemini-cli` | Gemini CLI | `~\.gemini\settings.json` | **Y** (live file with `security` + `mcpServers` verified on this PC) | JSON (`mcpServers`, `{"command": "..."}`) | Existing top-level keys + servers kept, backup, idempotent connect/disconnect |
| `cursor` | Cursor | `~\.cursor\mcp.json` | **N** (not installed on this PC; `list-apps` reported `Not installed`) | JSON (`mcpServers`, `{"command": "..."}`) | Existing servers kept, broken JSON untouched (`ConfigError`), shim CLI subcommand test |
| `windsurf` | Windsurf | `~\.codeium\windsurf\mcp_config.json` | **N** (not installed on this PC; `list-apps` reported `Not installed`) | JSON (`mcpServers`, `{"command": "..."}`) | Existing servers kept, backup, idempotent connect/disconnect |
| `vscode` | VS Code (Copilot) | `%APPDATA%\Code\User\mcp.json` | **Y** (`%APPDATA%\Code\User` + `Code.exe` verified on this PC) | JSON (`servers`, `{"type": "stdio", "command": "..."}`) | `servers` root key, `type: "stdio"`, `NeedsRestart` -> `Connected` transition |
| `codex` | OpenAI Codex | `~\.codex\config.toml` | **N** (not installed on this PC; `list-apps` reported `Not installed`) | TOML (`[mcp_servers.zg-revit]`, `command = "C:\\...\\zg-mcp.exe"`) | Comments + existing `[mcp_servers.*]` kept, Windows `\\` escaping, broken TOML untouched, idempotent connect/disconnect |
| `hermes` | Hermes | `%HERMES_HOME%\config.yaml` → `D:\Hermes\home\config.yaml` → `~\.hermes\config.yaml` | **Y** (`HERMES_HOME=D:\Hermes\home`, live 2,530-line `config.yaml` + `hermes.exe` verified on this PC) | YAML text edit (`mcp_servers:` → `zg-revit:`, `command`, `enabled: true`) | Comments + existing servers + following sections kept, Windows `\\` escaping, tab-indented broken YAML untouched, idempotent connect/disconnect |

Full path & schema documentation with sources is recorded in `docs/clients.md`.

## Summary of Changes

1. **Pure Client Connector Logic (`src/ZG.Mcp.Core/Clients/`)**:
   - `ClientAppModels.cs`: `ClientAppDefinition`, `ClientEnvironment` (mockable for unit tests), `ClientAppState`, `ClientConnectionStatus` (`NotInstalled`, `NotConnected`, `Connected`, `NeedsRestart`, `ConfigError`), and `ClientOperationResult`.
   - `ConfigFileEditors.cs`: `JsonConfigEditor` (2-space indent, `Newtonsoft.Json`), `TomlConfigEditor` (line-preserving TOML section merge/remove + syntax validation + Windows `\\` escaping), and `YamlConfigEditor` (comment-preserving minimal text YAML edit under `mcp_servers:` + tab/structure validation).
   - `ClientConnector.cs`: detection for all 10 apps, timestamped backup (`*.zgbak-yyyyMMdd-HHmmss`) before every write, atomic UTF-8 no-BOM write (`temp` + `File.Replace`/`File.Move`), refusal to overwrite broken configs, idempotent `Connect` / `Disconnect` / `ConnectAllDetected`, and running-process signature tracking for **Needs restart**.
2. **Shim Utility Subcommands (`src/ZG.Mcp.Shim/ClientCliCommands.cs`, `Program.cs`)**:
   - Added `zg-mcp.exe list-apps [--detected] [--json]`, `connect --app <id> | --all`, and `disconnect --app <id> | --all`.
   - Never reads stdin and never answers any MCP method; default stdio mode still exits code `2` before `initialize` when Revit is closed.
3. **Revit Control Window UI (`src/ZG.Mcp.Revit/UI/ZgMcpWindow.cs`, `ZgMcpApplication.cs`)**:
   - Added the **Connect your AI app** tab (default visible tab below Server & Permission Profile cards) with **Connect all detected** and **Refresh** buttons, one row per app (badge, name, config path subtitle, color-coded status pill, **Connect** / **Disconnect** / **Open folder** button, disabled tooltip for **Not installed**), restart notification banner, and the manual **Copy Client Config** buttons.
   - Kept a single `ClientConnector` instance on `ZgMcpApplication` so **Needs restart** state persists across closing and reopening the modeless window. All file IO runs on the UI thread with zero Revit API calls.
4. **Inno Setup Installer v0.2.0 (`Directory.Build.props`, `deploy/installer/ZG-MCP.iss`)**:
   - Bumped `Directory.Build.props` `<ZgMcpVersion>` to `0.2.0`.
   - Added optional wizard page **"Connect ZG MCP to these apps (optional)"** pre-ticking every detected AI app and invoking `{localappdata}\ZG-MCP\bin\zg-mcp.exe connect --app <id>` during `ssPostInstall` so the installer shares the exact same backup + safe-merge logic.
5. **Documentation & Tests**:
   - Added `docs/clients.md`, updated `README.md`, added `tests/ZG.Mcp.Core.Tests/ClientConnectorTests.cs`, and added shim CLI subcommand coverage in `tests/ZG.Mcp.Core.Tests/ShimTests.cs`.

## Verification Results

| Check | Result | Details |
|---|---|---|
| `build-installer.ps1 -Version 0.2.0` (`Release R22`..`R27` + Shim) | PASS | All 6 Revit targets + Shim built with 0 warnings, 0 errors |
| Inno Setup 6 (`ISCC.exe`) | PASS | Built `deploy/installer/output/ZG-MCP-Setup-0.2.0.exe` (2,523.1 KB) |
| `dotnet test tests/ZG.Mcp.Core.Tests -c Release` | PASS | 49/49 passed (16 new client connector + shim CLI tests) |
| `python tests/smoke/smoke.py` (no-Revit mode) | PASS | Exit code `2` before `initialize` |
| `zg-mcp.exe list-apps` (read-only live check on this PC) | PASS | Accurately detected all 6 installed apps (`claude-code`, `antigravity`, `antigravity-ide`, `gemini-cli`, `vscode`, `hermes`) with 0 parse errors and marked the 4 absent apps `Not installed` |

## Lessons Recorded

- **Antigravity has two distinct global MCP files on machines with both CLI and IDE**: `~\.gemini\config\mcp_config.json` (documented in `agy-customizations/docs/mcp_servers.md` and used by `agy` / Antigravity 2.0) and `~\.gemini\antigravity\mcp_config.json` (used by Antigravity IDE). Exposing both rows lets users see and manage each accurately while **Connect all detected** wires both in one click.
- **Abstract hardcoded fallback paths in `ClientEnvironment`**: Hermes checks `%HERMES_HOME%\config.yaml`, then `D:\Hermes\home\config.yaml`, then `~\.hermes\config.yaml`. Putting `DefaultHermesHome` on `ClientEnvironment` prevents unit tests from ever seeing or modifying a real `D:\Hermes\home\config.yaml` on developer machines.
- **WPF disabled button tooltips require `ToolTipService.SetShowOnDisabled(btn, true)`**: without it, WPF hides tooltips on disabled **Connect** buttons for **Not installed** apps.

Z0c DONE
