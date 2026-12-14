# Z0b: one "ZG MCP" button on the Add-Ins tab + installer exe

## 1. Ribbon (user request)
Remove the custom **ZG** tab. Put a panel **ZG MCP** on Revit's built-in **Add-Ins** tab
(`application.CreateRibbonPanel("ZG MCP")`, no tab name) with ONE button **ZG MCP** (32 px icon with a state dot:
grey = stopped, green = running; tooltip shows state, port, permission).
Clicking it opens (or brings to front) one modeless **ZG MCP** window (WPF, code-behind, same style as the Activity
Log) holding everything the old tab had:
- Server: status line (Running on 127.0.0.1:port / Stopped), **Start** / **Stop** button, "Start automatically when
  Revit opens" checkbox (remembered, default off).
- Permission profile dropdown (Read Only default / Document / Model / Full) with a one-line explanation of each.
- **Copy client config** buttons: Claude Code command, Claude Desktop / agy / generic JSON, HTTP endpoint (+token
  note).
- Activity log (embedded list, last 500 calls) — reuse the existing store/view.
Window closing does not stop the server. Keep `ApplicationClosing` cleanup. Update README screenshots/text.

## 2. Installer exe
`deploy/installer/ZG-MCP.iss` (Inno Setup 6 at `%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe`) +
`deploy/build-installer.ps1 -Version 0.1.0`: builds R22..R27 Release + shim, then `ZG-MCP-Setup-0.1.0.exe` in
`deploy/installer/output/`. Per-user install (no admin): page with checkboxes for every Revit year 2022–2027
(pre-tick the years whose `%APPDATA%\Autodesk\Revit\Addins\<year>` folder exists); installs each year's add-in
folder + `.addin` manifest, and the shim to `%LOCALAPPDATA%\ZG-MCP\bin\zg-mcp.exe`; uninstaller removes them and
`%LOCALAPPDATA%\ZG-MCP\sessions`; MIT licence page; refuses to install while Revit is running (message). Version from
one place (Directory.Build.props `ZgMcpVersion`), shown in the window title and `revit_status`.

## Rules
R22–R27 0 errors/0 warnings, core tests green, no-Revit shim test still exits 2. Do not commit.
Report `docs/reports/Z0b.md`, `## Lessons recorded`. End with: Z0b DONE
