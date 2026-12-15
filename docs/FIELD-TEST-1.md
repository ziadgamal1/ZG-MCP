# ZG MCP — Field test 1 (live Revit 2024, 3-storey house), 2026-12-15

First real run of ZG MCP 1.1.0 inside Revit 2024.2, driven over MCP stdio (`zg-mcp.exe`).
Result: a full 3-storey house: arch, structure, FCU HVAC + CHW, plumbing and electrical. About 600 tool calls.
Model: `C:\Users\ziad\Documents\ZG House\ZG_American_House_3Storey.rvt`.

## Worked first time
These tools worked with no problems:
- create_levels, create_grids
- create_walls, place_doors_windows (41 items in one call)
- create_floors (with holes), create_ceilings, create_roofs (hip by slope)
- create_rooms, place_columns, create_beams
- find_family_files, load_family (14 families)
- place_mep_equipment, place_terminals, place_fixtures
- place_family_instance: WorkPlaneBased hosting on ceilings and walls works well
- create_pipes (Standard / Chilled Water / PVC - DWV), with elbows
- connect_elements: direct, auto, and tee with thirdId
- set_parameters, set_view_properties, create_view, apply_view_template, create_text_note
- delete_elements, model_summary, get_element (mepConnectors are very useful)

## Bugs to fix (priority order)
1. **Revit modal error dialog blocks the server.**
   - Trigger: a connect or create fails inside Revit, e.g. "The duct/pipe has been modified to be in the opposite direction…".
   - Effect: Revit shows the "Error - cannot be ignored" dialog. The tool call hangs, then returns "Revit did not respond within 60 seconds".
   - Fix: add an `IFailuresPreprocessor` to every write transaction. It should roll back on errors and return a `REVIT_FAILURE` code with the message text.
2. **open_view always returns DOCUMENT_NOT_ACTIVE.**
   - Happens even when there is only one open document, saved or unsaved.
   - revit_status reports `documents[0].isActive=false`, so the active-doc comparison is wrong. Compare `UIApplication.ActiveUIDocument.Document` by reference, or by `Equals`.
3. **create_ducts defaults to "Rectangular Duct: Default".**
   - That type has no elbow in Routing Preferences in the Imperial templates, so every bend fails with NO_FITTING.
   - Fix: if no ductType is given, prefer a type with an elbow rule ("Radius Elbows / Tees").
   - On NO_FITTING, list the duct types that do have elbows.
4. **route_between has two problems:**
   - It fails with "points too close: minimum 1/10 inch" when the two connectors differ by only a few mm on one axis. Snap tiny offsets (under 25 mm) to the other point and drop zero-length legs.
   - It has no ductType/pipeType argument, so it hits bug 3. Add one.
   - Its size string accepts only mm ("300x200"). Also accept imperial (`12"x10"`).
5. **tag_elements with category Rooms skips everything** with "no loaded tag type… referenceToTag".
   - Rooms need `doc.Create.NewRoomTag(LinkElementId, UV, viewId)`; areas and spaces need their own creators.
6. **view_capture ignores regionMinMm/regionMaxMm.** It reports `regionCropped:true`, but the image still shows the whole view extent, including elevation markers. Apply a temporary crop box, or use ImageExportOptions with an explicit zoom region.
7. **crop_view returns ok but does nothing** when the view has a Scope Box (template views use "Views Overall"). Detect the scope box and clear it, or refuse with a clear message.
8. **place_mep_equipment rejects Plumbing Equipment** (e.g. "Water Heater: 50 Gallon", reported as TYPE_NOT_FOUND). Plumbing Equipment should be accepted; place_family_instance worked for it.
9. **No stair tool.** Stairs had to be left out. Add `create_stairs`: StairsEditScope with a run between two levels and a width.
10. **create_pipes with collinear points inserts couplings at every vertex.** Then tee needs those deleted first. Add a `splitAt` option, or a `tee_into` tool: given a header and a branch end point, split the header and insert a tee.
11. **Nice to have:**
    - delete_elements uses `elementIds`, but most other tools use `ids`. Accept both.
    - An `assign_circuit` tool for electrical systems.
    - A `create_room_tags` convenience tool.

## Helper notes
- Coordinates are absolute mm, including z. Connector origins from get_element can be fed straight into create_ducts / create_pipes.
- FCU "Fan Coil Unit - Ceiling Ducted - CHW" connectors: 4 = supply air (-Y), 5 = return air (+Y), 1 and 2 = CHW, 3 = condensate.
- For a header with branches: create header segments split at the branch x positions → delete the coupling fittings → connect_elements(segA, segB, thirdId=branch, fitting=tee).
