# Z4: Documentation tools (sheets, tags, dims, schedules, export with ISO 19650 names)

Plan `docs/PLAN.md` (toolset "documentation", Decisions incl. ISO 19650). Read `.agents/skills/zg-mcp-worker/SKILL.md`
first; reuse patterns. Permission **Document** for writes.

## Tools
- `create_sheets` (list of {number, name, title block family type}; error lists title blocks; numbers unique),
  `place_views_on_sheet` (sheet + views with position mm on sheet or "auto" grid layout inside the title block
  usable area; viewport type; refuse views already on another sheet with the sheet number), `list_sheets`.
- `tag_elements` (view + element ids or category in view; tag family type or "default for category"; leader on/off;
  placement: centre / offset mm / avoid overlaps with simple bbox nudging; skip already tagged unless
  `retag:true`; returns tag ids + skipped with reasons), `dimension_elements` (view + references: grids, walls
  faces/centrelines, element centres; a string along a direction; offset mm; returns dim id; reasons when Revit
  refuses a reference), `create_text_note` (view, point mm, text, type), `revision_cloud` (view, polygon mm,
  revision by sequence/name; create revision optional with ISO 19650 revision code P01/C01 in description).
- `create_schedule` (category, fields by parameter name, filters (param op value), sorting/grouping, name),
  `export_schedule_csv` (schedule → CSV text paginated or file path).
- `export` (format pdf | dwg | ifc | nwc; sheets/views by ids or "all sheets"; folder (default
  `<model folder>\ZG-MCP\exports\`); PDF via `PDFExportOptions` R22+; NWC only when the Navisworks exporter is
  installed (detect, else error with fix); IFC with default setup or named setup). **File names per ISO 19650**:
  `Project-Originator-Volume-Level-Type-Role-Number[_Status_Revision]` built from a `naming` argument object
  {project, originator, volume, level, type, role, number, status, revision} with per-sheet overrides, OR from
  sheet parameters when they exist; validate each field against code lists (ISO 19650-2 UK NA role codes etc.) in
  Core and refuse invalid with the allowed values. Return written file paths and sizes.
- Resource `revit://standards` now serves the ISO 19650 default (naming pattern, field code lists, status and
  revision codes, CDE states) from `standards/iso19650.json` (create it; ISO 19650 governs naming/process, not Revit
  view/family names: say so in the file).

## Tests
Core xunit: ISO 19650 name builder + validator (good/bad fields, status/revision formats S0..S4, A1.., P01.01,
C01), sheet auto-layout packing in a usable area, tag nudging (no overlaps for simple boxes), schedule filter
parsing. Schemas. R22–R27 0/0. Installer **1.0.0** (final for this batch; boss uploads it). Do not commit.
Report `docs/reports/Z4.md` with 6 prompts. End with: Z4 DONE
