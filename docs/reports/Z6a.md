# Z6a Report — Family Tools (Find, Load, Place, Types) & Installer v1.1.0

## Summary of Changes

### 1. Core Family Logic & Schemas (`src/ZG.Mcp.Core`)
- **`FamilyLogic.cs`**: Pure, unit-tested family rules shared across all Revit versions:
  - `TryValidateFamilyPath`: enforces absolute path, `.rfa` extension, existence on disk, rejects HTTP/HTTPS/FTP/file URLs, and rejects UNC (`\\server\share\...`) paths unless explicitly inside a configured `familyFolders` root.
  - `IsWholeDriveRoot`: blocks whole-drive root scans (e.g., `C:\`, `D:\`).
  - `SearchFamilyFiles`: searches `.rfa` files by `nameContains` and optional `category` path/name hint across search roots while skipping Revit backup files (`*.0001.rfa`), enforcing max depth 6, max 5,000 scanned files per call, and a 10-second time budget (returning `partial: true` with `nextCursor` on budget/page exhaustion).
  - `TryParseOverwriteMode` & `MapOverwriteOptions`: parses `none | types_only | types_and_parameters` into `IFamilyLoadOptions` `(allowOverwrite, overwriteParameterValues)` flags.
  - `IsFileNewerThanRevit`: parses Revit saved year from `BasicFileInfo.Format` and blocks loading `.rfa` files saved in a newer Revit version.
  - `TryParseTypeCatalog`: parses Revit `.txt` type catalogs (CSV with `##LENGTH##MILLIMETERS` / `##OTHER##` parameter headers) into typed column headers and available type names.
  - `ValidatePlacementInputs`: maps `FamilyPlacementKind` (`OneLevelBased`, `TwoLevelsBased`, `OneLevelBasedHosted`, `WorkPlaneBased`, `CurveBased`, `CurveBasedDetail`, `ViewBased`, `Adaptive`) to exact required inputs (`pointMm`, `hostId`, `startMm`/`endMm`) and returns actionable error/fix hints on wrong mode.
- **`Z6aToolSchemas.cs`**: Flat JSON Schemas for all 7 Z6a tools (`find_family_files`, `load_family`, `list_loaded_families`, `place_family_instance`, `duplicate_family_type`, `reload_family`, `purge_unused_family_types`).

### 2. Settings, UI & Revit Family Tools (`src/ZG.Mcp.Revit`)
- **`Settings/UserSettings.cs` & `ZgMcpApplication.cs`**: Added persisted `familyFolders` (`string[]`) in `%LOCALAPPDATA%\ZG-MCP\settings.json` with `GetFamilyFolders()`, `AddFamilyFolder()`, and `RemoveFamilyFolder()`, and registered all 7 Z6a tools (61 tools total across Z0–Z6a + 4 live MCP resources).
- **`UI/ZgMcpWindow.cs`**: Added a **Family folders** tab with folder list (`ListBox`), path input, **Browse…**, **Add**, and **Remove** controls wired directly to `settings.json`.
- **`Tools/Z2ModifyTools.cs`**: Exposed `FindParameter` and `TrySetParameterValue` as `internal` so `duplicate_family_type` shares the exact same parameter-setting rules as `set_parameters`.
- **`Tools/Z6aFamilyTools.cs`**:
  1. `find_family_files` (`ReadOnly`): searches `Application.GetLibraryPaths()`, installed Revit year default family library/template folders, and `settings.json` `familyFolders`; returns path, fileName, sizeBytes, modifiedUtc, paginated, with depth/count/time budgets.
  2. `load_family` (`Model`, `dry_run`): loads by validated `.rfa` path or unique name match from the library search (ambiguous match returns error listing candidates). Uses `BasicFileInfo.Extract` to refuse newer-Revit files (reporting saved version), refuses loading into a family document of the same family, supports `overwrite_existing` (`none` | `types_only` | `types_and_parameters`) via `IFamilyLoadOptions`, returns ok `"already loaded"` when already present with `none`, and uses `LoadFamilySymbol` for `.txt` type-catalog families (listing available catalog types on invalid type name).
  3. `list_loaded_families` (`ReadOnly`, paginated): filters by `category`, `nameContains`, and `inPlace` (`true`/`false`), returning per-family types with IDs and placed instance counts.
  4. `place_family_instance` (`Model`, `dry_run`): inspects `Family.FamilyPlacementType` and dispatches the matching `NewFamilyInstance` overload (point + level + offset + rotation, wall/floor/ceiling host + point, nearest planar host face via `GeometryElement` projection, curve/line-based `startMm`/`endMm`, work-plane on level, or view-based), reports which strategy was used, and returns `WRONG_PLACEMENT_MODE` with exact required inputs on mismatch.
  5. `duplicate_family_type` (`Model`, `dry_run`): duplicates an existing `FamilySymbol` under a unique new type name and optionally sets type parameters using `set_parameters` value rules.
  6. `reload_family` (`Full`, `dry_run`): reloads an existing loaded family from an explicit `.rfa` path or matched library file with `overwrite_existing` (`types_only` default or `types_and_parameters`), enforcing the same version/path guards.
  7. `purge_unused_family_types` (`Full`, `dry_run` default `true`): scans loadable `FamilySymbol`s with zero placed instances (optional `category` / `familyNameContains` filters), reports what would be deleted in dry-run preview by default, and deletes unused types in a single undoable transaction when `dry_run: false`.
- **`Directory.Build.props` & `README.md`**: Bumped version to **`1.1.0`** and updated the README tool list (61 tools) and installer version.

## Verification Results

| Check | Result | Details |
|---|---|---|
| `dotnet test tests/ZG.Mcp.Core.Tests -c Release` | PASS | 107/107 passed (+6 new Z6a test methods covering all 7 schemas, search filters/backups/depth/budget/pagination, path & UNC allowlist validation, overwrite mapping + newer-version check, placement-type required-inputs table, and `.txt` type-catalog parsing) |
| `build-installer.ps1 -Version 1.1.0` (`Release R22`..`R27` + Shim) | PASS | All 6 Revit targets + Shim built with 0 warnings, 0 errors |
| Inno Setup 6 (`ISCC.exe`) | PASS | Built `deploy/installer/output/ZG-MCP-Setup-1.1.0.exe` (2,744.7 KB) |
| `python tests/smoke/smoke.py` (no-Revit mode) | PASS | Exit code `2` before `initialize` |

## 5 Prompts to Try in Revit 2024

Install `deploy/installer/output/ZG-MCP-Setup-1.1.0.exe` (with Revit closed), open a project in Revit 2024, start ZG MCP (**Add-Ins ▸ ZG MCP ▸ Start**), optionally add a local family folder in the **Family folders** tab, switch Permission Profile to **Model** (or **Full** for prompts 4–5), and try:

1. **Discover & Load Families (Including Type Catalogs)**:
   *"Use `find_family_files` to search for `Door` or `Desk` families in my Revit libraries and configured family folders, then load one with `load_family` (if it has a `.txt` type catalog, pass a specific `types` subset or test an invalid type name first to see the available types listed)."*
2. **Inspect Loaded Families & Duplicate a Type with New Dimensions**:
   *"Call `list_loaded_families` filtered to `Doors` (or `Furniture`) with `inPlace: false` to see each family's types and instance counts, then use `duplicate_family_type` to create a new type named `ZG-Custom-1200` and set its `Width` or `Comments` parameter."*
3. **Generic Placement Across Placement Modes**:
   *"Use `place_family_instance` to place a freestanding family on Level 1 at `[3000, 2000, 0]` rotated `45` degrees, then place a wall-hosted door or window by passing a `hostId` wall and a `pointMm` on that wall. Also test calling `place_family_instance` on a hosted family without `hostId` to verify `WRONG_PLACEMENT_MODE` tells you the required inputs."*
4. **Reload a Family with Parameter Overwrite (Full Profile)**:
   *"Switch Permission Profile to **Full**, then run `reload_family` on a loaded family with `overwrite_existing: "types_and_parameters"` and `dry_run: true` first to preview, then `dry_run: false` to reload."*
5. **Safe Dry-Run Purge of Unused Family Types (Full Profile)**:
   *"Run `purge_unused_family_types` with no `dry_run` flag (it defaults to `true`) to preview all unused loadable family types in the model, then narrow it with `familyNameContains` and run with `dry_run: false` to clean up unused types in one undoable step."*

## Lessons Recorded

- **Short-circuit `out` variable assignment on `net48` / C# 7.3**: Chaining two `TryParse...(..., out var a) && TryParse...(..., out var b)` calls leaves `b` unassigned when the first call returns `false`, triggering `CS0165` on downstream branches even when guarded by a separate boolean helper (`ValidatePlacementInputs`). Initializing `Vec3Mm endMm = default;` before the short-circuit `&&` keeps `R22`–`R27` compiling at 0 warnings / 0 errors.
- **UNC & whole-drive safety in pure Core**: Enforcing `.rfa` extension, URL rejection, whole-drive root blocking, depth/file/time budgets, and UNC allowlisting (only under user-configured `familyFolders`) inside `ZG.Mcp.Core.FamilyLogic` makes both `find_family_files` and `load_family` deterministic and testable without Revit.
- **Type-catalog `.txt` validation before `LoadFamilySymbol`**: Parsing the sibling `<FamilyName>.txt` file in Core before invoking `doc.LoadFamilySymbol` lets `load_family` immediately reject unknown type names with the exact list of catalog types rather than failing opaquely inside the Revit API.

Z6a DONE
