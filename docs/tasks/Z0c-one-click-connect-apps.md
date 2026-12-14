# Z0c: one-click "Connect to my AI app" (no CLI for non-technical users)

User (Ziad): "Press a button for Claude, Antigravity and other AI agent software to add the MCP directly in them, so
non-technical people can use it without any CLI."

## Behaviour (in the ZG MCP window, new section "Connect your AI app")
A list of supported apps, one row each: icon/name · status (Connected / Not connected / Not installed /
Needs restart) · **Connect** or **Disconnect** button. "Connect all detected" button on top.
Apps (verify every config path/format on THIS machine and against current docs in the app's own files before
writing code; document each in `docs/clients.md` with the source):
- Claude Desktop: `%APPDATA%\Claude\claude_desktop_config.json` `mcpServers` (also the MSIX location
  `%LOCALAPPDATA%\Packages\Claude_*\LocalCache\Roaming\Claude\` if that is where it lives).
- Claude Code: user scope `~\.claude.json` `mcpServers` (type stdio).
- Antigravity (agy CLI and the Antigravity IDE): find the real MCP config file(s) under `~\.gemini\` (look at what
  exists here, e.g. `~\.gemini\config\mcp_config.json`, `~\.gemini\antigravity\mcp_config.json`).
- Gemini CLI `~\.gemini\settings.json` `mcpServers`; Cursor `~\.cursor\mcp.json`; Windsurf
  `~\.codeium\windsurf\mcp_config.json`; VS Code (Copilot) `%APPDATA%\Code\User\mcp.json` (`servers`, type stdio);
  OpenAI Codex `~\.codex\config.toml` `[mcp_servers.zg-revit]`; Hermes `D:\Hermes\home\config.yaml` /
  `~\.hermes\config.yaml` `mcp_servers` (YAML: edit as text, minimal insert, keep comments).
Entry everywhere: name `zg-revit`, command = installed shim `%LOCALAPPDATA%\ZG-MCP\bin\zg-mcp.exe` (absolute,
escaped correctly per format), no args (shim picks the live Revit).

## Safety
- "Not installed" = the app's folder/exe not found; Connect disabled with a tooltip.
- Before any write: timestamped backup next to the file (`*.zgbak-<time>`); parse → merge only our key → write
  atomically (temp + replace); keep every other server, formatting as close as possible (indent 2), UTF-8 no BOM.
  If the file doesn't parse, do NOT overwrite: status "Config file has errors, open it" + button to open folder.
- Disconnect removes only `zg-revit`. Idempotent.
- After Connect: message "Restart <app> to load ZG MCP" (status Needs restart until the app's process restarts, if
  detectable; otherwise just the message).
- Pure logic (detect, merge JSON/TOML/YAML text, remove) in `ZG.Mcp.Core` (or a new `ZG.Mcp.Clients`
  netstandard2.0 lib) with xunit tests per app format, incl. existing servers kept, broken file untouched, Windows
  path escaping, idempotent connect, disconnect. No Revit API needed (runs on the UI thread, file IO only).
- Installer: optional final page "Connect ZG MCP to these apps" with the detected apps pre-ticked (uses the same
  logic via a small `zg-mcp.exe connect --app <id>` / `--all` / `disconnect` command in the shim; also useful for
  IT). Keep the shim's no-Revit rule: `connect`/`disconnect`/`list-apps` subcommands never answer MCP.

## Done
R22–R27 0/0, tests green, no-Revit shim test still exit 2, installer rebuilt as 0.2.0. Do not commit.
Report `docs/reports/Z0c.md` (per app: path verified on this machine? Y/N, format, test), `## Lessons recorded`.
End with: Z0c DONE
