# Z6a: Family tools (load, find, place, types)

Read `.agents/skills/zg-mcp-worker/SKILL.md` first; reuse patterns (schemas in Core, RevitTransactionHelper with
dry run + one undo step + journal, closest-name errors, compat R22–R27). Permission **Model** for writes.

## Tools
- `find_family_files` (ReadOnly): search .rfa files by name contains / category guess, in: Revit's library paths
  (`Application.GetLibraryPaths()`), the default family template/library folders of the installed Revit year, and
  extra folders from settings (`%LOCALAPPDATA%\ZG-MCP\settings.json` `familyFolders`, editable in the ZG MCP window:
  "Family folders" list with Add/Remove). Returns path, file name, size, modified; paginated; never scans whole
  drives (max depth 6, max 5000 files per call, time budget 10 s → partial + cursor).
- `load_family` (Model): by absolute path (must end .rfa and exist; no network/URL downloads) or by name found via
  the same search (ambiguous → error listing candidates). Options: `overwrite_existing` (none | types_only |
  types_and_parameters) via `IFamilyLoadOptions`; `types` subset to load for type-catalog families
  (`LoadFamilySymbol` per type when a .txt type catalog exists; error lists available types). Returns family id,
  name, category, type names + ids. Already loaded and overwrite none → ok with "already loaded" (no change).
  Refuse when the document is a family document of the same family, or the file's Revit version is newer than the
  running Revit (report the file's saved version via `BasicFileInfo`).
- `list_loaded_families` (ReadOnly): category filter, name contains, in-place yes/no; per family its types with
  ids and instance counts; paginated.
- `place_family_instance` (Model): generic placement for any loadable family type: point mm + level (+ offset),
  rotation deg, or host (wall/floor/ceiling id + point, or face by element + nearest face to point), or line-based
  (start/end mm), or work-plane based on a level. Picks the right `NewFamilyInstance` overload from the family's
  placement type (`FamilyPlacementType`), and says which one it used; wrong mode → error with the right inputs.
  Returns instance ids.
- `duplicate_family_type` (Model): new type name from an existing type + optional parameter values (same value rules
  as `set_parameters`). `reload_family` / `purge_unused_family_types` (Full, dry run default true for purge).

## Tests
Core xunit: search filters + budget/pagination, path validation (rfa, exists, no UNC unless in settings), overwrite
option mapping, placement-type → required inputs table, type-catalog parsing (Revit .txt format with
`##LENGTH##MILLIMETERS` headers). Schemas. R22–R27 0/0. Installer **1.1.0**. README tool list updated.
Do not commit. Report `docs/reports/Z6a.md` with 5 prompts. End with: Z6a DONE
