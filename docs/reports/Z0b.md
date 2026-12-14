# Z0b Report — Single Add-Ins Button, Unified Window & Inno Setup Installer

## Summary of Changes

### 1. Single-Source Version (`Directory.Build.props`)
- Added `Directory.Build.props` defining `<ZgMcpVersion>0.1.0</ZgMcpVersion>` and deriving `Version`, `AssemblyVersion`, and `FileVersion` across all C# projects.
- Removed hardcoded `<Version>` tags from `ZG.Mcp.Core.csproj`, `ZG.Mcp.Revit.csproj`, and `ZG.Mcp.Shim.csproj`.
- Added `src/ZG.Mcp.Core/ZgMcpVersionInfo.cs` to read the assembly version at runtime and surface it in:
  - The modeless **ZG MCP** window title (`ZG MCP v0.1.0`).
  - `revit_status` (`data.serverVersion` and summary text).
  - MCP `initialize` `serverInfo.version`.
  - The ribbon button tooltip and the Windows installer filename (`ZG-MCP-Setup-0.1.0.exe`).

### 2. Built-in Add-Ins Ribbon Button & Unified Control Window
- **`src/ZG.Mcp.Revit/ZgMcpApplication.cs`**:
  - Removed the custom **ZG** ribbon tab.
  - Added panel **ZG MCP** directly on Revit's built-in **Add-Ins** tab (`application.CreateRibbonPanel("ZG MCP")`) with ONE button **ZG MCP**.
  - Updated tooltip dynamically with state, `127.0.0.1:<port>` (when running), and active permission profile.
  - Added auto-start on Revit startup when enabled in `%LOCALAPPDATA%\ZG-MCP\settings.json` (default `false`).
  - Kept `ApplicationClosing` and `OnShutdown` server/session cleanup intact; closing the window does **not** stop the server.
- **`src/ZG.Mcp.Revit/UI/RibbonIcons.cs`**:
  - Renders crisp 32 px and 16 px **ZG** emblems with a top-right state dot (grey = stopped, green = running).
- **`src/ZG.Mcp.Revit/UI/ZgMcpWindow.cs`** (supersedes removed `ActivityLogWindow.cs`):
  - Single modeless WPF window (pure code-behind) containing:
    - **Server**: green/grey status dot, `Running on 127.0.0.1:<port>` / `Stopped` line, **Start** / **Stop** button, and `"Start automatically when Revit opens"` checkbox persisted via `src/ZG.Mcp.Revit/Settings/UserSettings.cs`.
    - **Permission Profile**: dropdown (`Read Only` default, `Document`, `Model`, `Full`) with live one-line explanation for each profile.
    - **Copy Client Config**: three one-click buttons — **Copy Claude Code command**, **Copy Claude Desktop / agy / generic JSON**, and **Copy HTTP endpoint (+token)** (with per-session rotation note and inline feedback).
    - **Activity Log**: embedded `DataGrid` reusing `ActivityLogStore` and `ActivityRow` (last 500 calls, live updates, Clear button).
- **`src/ZG.Mcp.Revit/UI/RibbonCommands.cs`**:
  - Simplified to `AlwaysAvailable` and `OpenZgMcpWindowCommand` (opens or brings existing window to front and refreshes open document titles on the API thread).
- Updated user-facing hints in `ShimRunner.NoRevitMessage`, `McpServer.cs` (`PERMISSION_DENIED` fix), `deploy/install.ps1`, `README.md`, `.gitignore`, and `.agents/skills/zg-mcp-worker/SKILL.md`.

### 3. Per-User Inno Setup 6 Installer
- **`deploy/installer/ZG-MCP.iss`**:
  - Per-user install (`PrivilegesRequired=lowest`, no elevation required).
  - MIT license page (`LICENSE`).
  - `InitializeSetup` and `InitializeUninstall` check WMI `Win32_Process` for `Revit.exe` and refuse to run with a clear message if Revit is open.
  - Custom `TInputOptionWizardPage` (`Select Revit Versions`) listing Revit 2022–2027 checkboxes, automatically pre-ticking each year whose `%APPDATA%\Autodesk\Revit\Addins\<year>` directory exists.
  - Installs selected years' add-in binaries (`*.dll`, `*.pdb`, `*.json`) to `%APPDATA%\Autodesk\Revit\Addins\<year>\ZG.Mcp\` and writes `%APPDATA%\Autodesk\Revit\Addins\<year>\ZG.Mcp.addin` (`AddInId: 7B4E9C21-6D3A-4F88-9C12-5A7E3B1F40D2`).
  - Always installs the stdio shim to `%LOCALAPPDATA%\ZG-MCP\bin\zg-mcp.exe`.
  - `[UninstallDelete]` cleans all installed Revit add-in folders, `.addin` manifests, `%LOCALAPPDATA%\ZG-MCP\bin`, and `%LOCALAPPDATA%\ZG-MCP\sessions`.
- **`deploy/build-installer.ps1`**:
  - Reads `<ZgMcpVersion>` from `Directory.Build.props` if `-Version` is omitted, builds `Release R22`..`Release R27` + `ZG.Mcp.Shim` (`Release`) passing `/p:ZgMcpVersion=$Version`, then compiles `deploy/installer/ZG-MCP.iss` via `%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe` into `deploy/installer/output/ZG-MCP-Setup-<Version>.exe`.

## Verification Results

| Check | Result | Details |
|---|---|---|
| `build-installer.ps1 -Version 0.1.0` — `Release R22`..`Release R27` | PASS | All 6 Revit targets built with 0 warnings, 0 errors |
| `build-installer.ps1 -Version 0.1.0` — `ZG.Mcp.Shim` (`Release`) | PASS | 0 warnings, 0 errors |
| Inno Setup 6 (`ISCC.exe`) | PASS | Built `deploy/installer/output/ZG-MCP-Setup-0.1.0.exe` (2,494.8 KB) in 4.9 s |
| `dotnet test tests/ZG.Mcp.Core.Tests -c Release` | PASS | 33/33 passed (including version assertion against `ZgMcpVersionInfo.Current`) |
| `python tests/smoke/smoke.py` (no-Revit mode) | PASS | Exit code `2`, updated `Add-Ins tab ▸ ZG MCP ▸ Start` stderr message, handshake rejected before `initialize` |

## Lessons Recorded

- **Modeless WPF Start button must stay off the Revit API thread**: clicking **Start** inside a modeless WPF window does not run inside an `IExternalCommand` context, so caching `_revitVersion` at `OnStartup` and refreshing open document titles in `OpenOrFocusWindow` / `DocumentOpened` / `ViewActivated` avoids any off-thread Revit API calls when toggling the server.
- **Inno Setup wildcard `.json` files across `net48` vs `net8/10`**: R22–R24 (`net48`) output has no `.deps.json` while R25–R27 (`net8.0-windows` / `net10.0-windows`) emits `ZG.Mcp.Revit.deps.json`. Marking `*.json` and `*.pdb` entries with `skipifsourcedoesntexist` while keeping `*.dll` strict guarantees every year's DLLs are present without failing on `net48` targets.
- **PowerShell execution policy on Windows**: invoke repo scripts with `powershell -NoProfile -ExecutionPolicy Bypass -File .\deploy\build-installer.ps1 -Version 0.1.0` when the local execution policy is restricted.

Z0b DONE
