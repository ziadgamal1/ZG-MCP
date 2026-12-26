---
name: zg-mcp-worker
description: Workspace build, test, and architecture rules for working on D:\ZG-MCP (ZG MCP Revit server).
---

# ZG MCP Worker Rules

## Environment & Build Commands

- .NET SDKs live in `C:\Users\ziad\.dotnet` (.NET 8 and .NET 10). Always prepend `C:\Users\ziad\.dotnet` to `PATH`.
- If NuGet fails with `Value cannot be null (path1)`, set:
  ```powershell
  $env:ProgramData = 'C:\ProgramData'
  $env:ProgramFiles = 'C:\Program Files'
  ${env:ProgramFiles(x86)} = 'C:\Program Files (x86)'
  ```
- Build Revit add-in per target (`R22`, `R23`, `R24` -> `net48`; `R25`, `R26` -> `net8.0-windows`; `R27` -> `net10.0-windows`):
  ```powershell
  & 'C:\Users\ziad\.dotnet\dotnet.exe' build src\ZG.Mcp.Revit\ZG.Mcp.Revit.csproj -c "Release R24"
  ```
- Build shim:
  ```powershell
  & 'C:\Users\ziad\.dotnet\dotnet.exe' build src\ZG.Mcp.Shim\ZG.Mcp.Shim.csproj -c Release
  ```
- Run unit tests (Core + Shim):
  ```powershell
  & 'C:\Users\ziad\.dotnet\dotnet.exe' test tests\ZG.Mcp.Core.Tests\ZG.Mcp.Core.Tests.csproj -c Release
  ```
- Run smoke test (no-Revit check runs offline; `--live` requires running Revit with server started):
  ```powershell
  python tests\smoke\smoke.py
  python tests\smoke\smoke.py --live
  ```
- Build Windows installer exe (Inno Setup 6 at `%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe`):
  ```powershell
  .\deploy\build-installer.ps1 -Version 0.1.0
  ```
- Single-source version lives in `Directory.Build.props` (`ZgMcpVersion`); do not hardcode versions in `.csproj` or C#.
- Revit 2024 is at `D:\Autodesk\Revit 2024`; agents cannot launch Revit—the user tests live Revit behavior.

## Hard Architecture Rules

1. **No Revit, no MCP**: The MCP server lives inside `ZG.Mcp.Revit` only while Revit runs and the user clicked Start. `zg-mcp.exe` never answers MCP methods itself—if no live Revit session responds to `/health` with matching PID, it writes to stderr and exits code `2` before `initialize`; if Revit exits mid-session, it exits code `3`.
2. **Revit API thread only**: Every Revit API call inside tools MUST run through `RevitDispatcher.ExecuteOnRevitThreadAsync` (single `ExternalEvent` queue, 60 s timeout -> `REVIT_BUSY`). Never call Revit API on HTTP listener threads.
3. **Version compat layer**: Never access `ElementId.IntegerValue` or `ElementId.Value` directly in tool code. Always use `ZG.Mcp.Revit.Compat.RevitCompat` (`GetIdValue`, `CreateElementId`, `IsValidId`).
4. **Uniform result & error shapes**:
   - Ok: `{ ok: true, summary, data, warnings }` (returned in `content[0].text` + `structuredContent`, `isError: false`, capped at 16 KB).
   - Error: `{ ok: false, code, message, fix }` (`isError: true`).
5. **External units**: All lengths/coordinates in **mm** (`UnitConverter`), angles in degrees, flat JSON Schemas, one-line "when to use" + example call in every tool description.
6. **Zero warnings**: Keep all configurations (R22–R27), Core, Shim, and Tests building with 0 errors and 0 warnings. Do not commit unless explicitly told.
7. **Single failure-safe transaction gateway**: Never call `new Transaction(` outside `RevitTransactionHelper`. Every write and rolled-back scratch transaction must attach non-modal `IFailuresPreprocessor` (`SetForcedModalHandling(false)`, `SetClearAfterRollback(true)`, delete warnings, roll back on `Error`/`DocumentCorruption`). Dry runs must execute `TransactionGroup` -> `Transaction.Commit` -> group `RollBack` so Revit runs real failure checks. A unit test greps `src/ZG.Mcp.Revit` to enforce this.
8. **Revit wrapper equality**: Never use `ReferenceEquals` on Revit API objects (`Document`, `View`, `Element`, etc.) because the Revit API returns new managed wrappers on each call; always use `.Equals(...)`. A unit test greps `src/ZG.Mcp.Revit` for `ReferenceEquals(`.
9. **Dialog dismissal & honest timeouts**: `UIControlledApplication.DialogBoxShowing` may only dismiss dialogs (Cancel/Close) while a tool is actively executing on Revit's API thread, recording dialog id + text as warnings; never touch dialogs belonging to the user. Queued work items use atomic `WorkItemStateMachine` (`Queued -> Running -> Done` or `Queued -> Cancelled`) so timeouts distinguish `REVIT_BUSY` (not started, safe to retry) from `STILL_RUNNING` (running, do NOT retry, poll `get_operation` off the Revit thread).
10. **R22 category compatibility**: `BuiltInCategory.OST_PlumbingEquipment` was introduced in Revit 2023 and does not exist in Revit 2022; always guard it with `#if !REVIT2022`.
