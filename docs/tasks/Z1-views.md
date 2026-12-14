# Z1: View tools + view capture + resources

Plan `docs/PLAN.md` (tool catalogue "view" + agent-friendliness rules + Decisions). Read
`.agents/skills/zg-mcp-worker/SKILL.md` first. Same patterns as Z0 tools (schema, one-line when-to-use + example,
result/error shape, pagination, API thread via dispatcher, compat helper, R22–R27).

## Permissions
Write tools introduced here need profile **Document** (views are documentation); reads stay ReadOnly.
Every write tool: `dry_run` arg (default false for these non-destructive ones; implemented as transaction +
rollback returning what would happen), one named Revit undo step per call ("ZG: create 3 views"), journal entry,
Revit warnings returned in `warnings`, created ids returned.

## Tools
- `list_views` (type filter: floor/ceiling/section/elevation/3d/drafting/legend/schedule/sheet; level; name contains;
  template yes/no; on sheet yes/no; paginated) → id, name, type, level, scale, template, sheet number if placed.
- `open_view` (id or name) → makes it active (UIDocument.RequestViewChange / ActiveView on API thread).
- `create_view` kind: `floor_plan` | `ceiling_plan` | `structural_plan` (level, view family type optional, name),
  `section` (two points mm + depth/height mm, or from element bbox + padding), `elevation` (point + direction),
  `3d` (isometric, optional section box from element ids / bbox mm), `drafting`. Name collisions → error with fix
  (suggest name) unless `unique_name:true` appends " (2)".
- `set_view_range` (plan: top/cut/bottom/depth offsets mm + levels), `crop_view` (bbox mm or element ids + padding;
  crop visible/annotation crop), `set_view_properties` (scale, detail level, discipline, visual style, phase,
  phase filter), `apply_view_template` (template name/id; list available on error), `isolate_elements`
  (temporary hide/isolate: elements or categories; `reset`).
- `view_capture` (view id/name or active; width px ≤ 2048, default 1280; optional `highlight_ids` coloured via
  temporary graphic overrides restored after; optional `region` bbox mm) → MCP **image content** (PNG base64) plus
  text summary. Use `ImageExportOptions` to a temp folder, delete after; respect the 16 KB text cap (image is
  separate). Works for plans, sections, 3D, sheets.
- MCP **resources** (now real, update resources/list + resources/read): `revit://model/summary`,
  `revit://view/active` (name, type, level, scale, crop, view range), `revit://standards` (placeholder text:
  "ISO 19650 standard file arrives in Z5").

## Tests
Core: schema validation for each tool, image content shape, resources list/read. Revit-free logic (section box
maths from two points, crop bbox + padding, unique name) in Core with xunit. R22–R27 0/0. Installer 0.3.0.
Do not commit. Report `docs/reports/Z1.md` with 6 prompts for the user to try. End with: Z1 DONE
