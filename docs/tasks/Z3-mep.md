# Z3: MEP modelling tools

Plan `docs/PLAN.md` (toolset "mep", safety model, Decisions). Read `.agents/skills/zg-mcp-worker/SKILL.md` first;
reuse Z2 patterns (RevitTransactionHelper, dry run, one undo step, journal, warnings, 500 cap, worksharing check,
closest-name errors). Permission **Model** for writes, ReadOnly for reads.

## Tools
- `create_pipes` / `create_ducts` / `create_cable_trays` / `create_conduits`: polyline route points mm (≥2), system
  type (pipes/ducts: name or id; error lists available), segment/element type, size (pipe nominal diameter mm; duct
  round Ø or w×h mm; tray w×h; conduit Ø), level + offset or absolute z, optional slope (‰ or %, pipes) →
  creates one segment per leg and the elbows at every bend via `NewElbowFitting` from the type's Routing
  Preferences; returns segment + fitting ids. A bend Revit cannot fit (angle/size not in routing preferences)
  → rollback with code `NO_FITTING` + fix.
- `connect_elements` (two connectors: element id + connector index or "nearest open end to point"; direct /
  transition / union / elbow / tee chosen like a modeller would; refuse with reason), `disconnect`.
- `place_mep_equipment` / `place_fixtures` / `place_terminals` (family type, point mm, level, rotation; optional host
  face for terminals on ceilings; optional connect to a duct/pipe by id).
- `size_and_slope` (set size on ids or whole run; set slope ‰ on a pipe run keeping the start fixed).
- `trace_system` (start element → walk connectors; returns ordered elements, branches, open ends, system name;
  paginated), `disconnected_ends` (scope: view / level / system / all; category filter → list of open connectors
  with element, point mm, size, direction; paginated), `route_between` (two open connectors → simple orthogonal
  route (max 3 legs, Z-first or XY-first option, clearance mm from other elements checked by bbox) → creates it like
  create_pipes; dry run shows legs).
- `insulate` (pipes/ducts ids or system: insulation type + thickness mm; remove option).
- `place_supports` (pipes/ducts ids or run: spacing mm by size table (default table in Core, overridable), skip
  within X mm of fittings/reducers/transitions, support family type (point-based, error lists loaded families with
  "hanger/support" in name), level/host; returns support ids). Keep it generic (no dependency on Turbo-Revit).
- Resource `revit://mep/systems` (system types per domain with counts).

## Tests
Core xunit: polyline → legs/bend angles, slope maths, orthogonal route planner (3 legs, clearance by bbox), support
spacing with exclusion zones, size parsing ("Ø100", "300x200"). Schemas. R22–R27 0/0 (MEP API differences across
years via compat). Installer 0.5.0 (build it, the boss uploads the final one). Do not commit.
Report `docs/reports/Z3.md` with 6 prompts. End with: Z3 DONE
