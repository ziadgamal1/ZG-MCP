# Z2: Architecture / structure modelling tools

Plan `docs/PLAN.md` (toolset "architecture / structure", safety model, agent rules, Decisions). Read
`.agents/skills/zg-mcp-worker/SKILL.md` first; reuse `RevitTransactionHelper` (dry run = transaction + rollback,
one named undo step "ZG: …", journal, warnings), schemas from Core, compat layer, R22–R27.

## Permissions
Create/modify tools: **Model**. Delete: **Full**, `dry_run` defaults to TRUE for delete (caller must pass
`dry_run:false` explicitly). Max 500 elements per write call (error `TOO_MANY` with fix "split into batches").
Workshared: before writing, check `WorksharingUtils.GetCheckoutStatus` / editability; refuse non-editable ids with
reason (owner name), never sync.

## Tools (lengths mm, angles deg, points [x,y,z] mm; levels by name or id; types by "Family: Type" name or id;
on a missing level/type the error lists the closest existing names)
- `create_levels` (name, elevation mm; optional create plan views), `create_grids` (lines: start/end mm, name;
  arcs optional), `create_walls` (polyline points, closed?, wall type, base level + offset, top: level+offset or
  unconnected height, structural?, location line), `create_floors` (boundary polygon(s) incl. holes, floor type,
  level, offset, structural?), `create_ceilings` (R22+ API `Ceiling.Create`; boundary, type, level, height),
  `create_roofs` (footprint polygon + slope deg per edge or flat, roof type, level), `place_doors_windows` (host
  wall id, family type, offset along wall mm from start or point, sill height for windows, flip hand/facing),
  `create_rooms` (level + point, or "all enclosed regions" on a level; name/number), `place_columns` (points, type,
  base/top level + offsets, structural or architectural, rotation), `create_beams` (start/end mm, type, level,
  z justification), `create_openings` (shaft by polygon between levels, or wall/floor opening by rectangle),
  `modify_elements` (move vector / rotate about point+axis / mirror by plane / copy with offset / linear array n +
  spacing; returns new ids for copies), `set_parameters` (bulk: list of {id, param name or BuiltInParameter,
  value as number in display units mm/m²/deg or string/bool}; type parameters with `type:true`; read-only params →
  per-item error), `change_type` (ids → new type), `join_or_cut` (join/unjoin geometry, cut, switch join order),
  `delete_elements` (Full; dry run default; returns what else Revit would delete with it, e.g. hosted doors).
- Every create returns ids + a short summary; warnings from Revit failures preprocessor (e.g. overlapping walls)
  go into `warnings`, errors roll back with code + fix.

## Tests
Revit-free maths/validation in Core with xunit: polygon validation (closed, self-intersection, min edge 1 mm,
holes inside), wall polyline segmentation, roof slope per edge, array/copy offsets, unit conversion of parameter
values by spec (length/area/angle), name suggestion. Schemas for all tools (dry_run present on writes, delete
default true). R22–R27 0/0. Installer 0.4.0. Do not commit. Report `docs/reports/Z2.md` with 6 prompts to try
(e.g. "draw a 10 × 6 m room with 200 mm walls on Level 1, a door and two windows, a floor and a ceiling").
End with: Z2 DONE
