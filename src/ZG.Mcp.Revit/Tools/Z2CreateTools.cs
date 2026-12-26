using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using ZG.Mcp.Core;
using ZG.Mcp.Revit.Compat;
using ZG.Mcp.Revit.Dispatch;

namespace ZG.Mcp.Revit.Tools
{
    public static class Z2CreateTools
    {
        public static void RegisterAll(ToolRegistry registry, RevitDispatcher dispatcher)
        {
            Register(registry, dispatcher, Z2ToolSchemas.CreateLevels, HandleCreateLevels);
            Register(registry, dispatcher, Z2ToolSchemas.CreateGrids, HandleCreateGrids);
            Register(registry, dispatcher, Z2ToolSchemas.CreateWalls, HandleCreateWalls);
            Register(registry, dispatcher, Z2ToolSchemas.CreateFloors, HandleCreateFloors);
            Register(registry, dispatcher, Z2ToolSchemas.CreateCeilings, HandleCreateCeilings);
            Register(registry, dispatcher, Z2ToolSchemas.CreateRoofs, HandleCreateRoofs);
            Register(registry, dispatcher, Z2ToolSchemas.PlaceDoorsWindows, HandlePlaceDoorsWindows);
            Register(registry, dispatcher, Z2ToolSchemas.CreateRooms, HandleCreateRooms);
            Register(registry, dispatcher, Z2ToolSchemas.PlaceColumns, HandlePlaceColumns);
            Register(registry, dispatcher, Z2ToolSchemas.CreateBeams, HandleCreateBeams);
            Register(registry, dispatcher, Z2ToolSchemas.CreateOpenings, HandleCreateOpenings);
            Register(registry, dispatcher, Z2ToolSchemas.CreateStairs, HandleCreateStairs);
        }

        private static void Register(
            ToolRegistry registry,
            RevitDispatcher dispatcher,
            ToolSchemaSpec spec,
            Func<UIApplication, JObject, ToolResult> handler)
        {
            registry.Register(new ToolDefinition(
                spec.Name,
                spec.Description,
                spec.InputSchema,
                spec.RequiredPermission,
                (args, ctx) => dispatcher.ExecuteOnRevitThreadAsync(uiApp => handler(uiApp, args), cancellationToken: ctx.CancellationToken)));
        }

        // =====================================================================
        // 1. create_levels
        // =====================================================================
        private static ToolResult HandleCreateLevels(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            if (!(args?["levels"] is JArray levelArr) || levelArr.Count == 0)
                return ToolResult.Error("INVALID_PARAMS", "Provide a non-empty 'levels' array.", "Pass e.g. levels: [{\"name\":\"Level 2\",\"elevationMm\":4000}].");

            if (!RevitModellingHelpers.CheckBatchLimit(levelArr.Count, "levels", out ToolResult batchErr))
                return batchErr;

            bool createPlans = args?["createPlanViews"]?.Value<bool?>() ?? false;
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            ViewFamilyType floorVft = createPlans
                ? new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                    .FirstOrDefault(v => v.ViewFamily == ViewFamily.FloorPlan)
                : null;

            return RevitTransactionHelper.RunWrite(doc, $"ZG: create {levelArr.Count} level(s)", dryRun, warnings =>
            {
                var created = new JArray();
                var createdPlanIds = new JArray();

                foreach (JToken tok in levelArr)
                {
                    if (!(tok is JObject item))
                        return ToolResult.Error("INVALID_PARAMS", "Each level item must be an object with name and elevationMm.", "Pass {\"name\":\"Level 2\",\"elevationMm\":4000}.");

                    string name = item["name"]?.Value<string>()?.Trim();
                    double? elevMm = item["elevationMm"]?.Value<double?>();
                    if (string.IsNullOrEmpty(name) || !elevMm.HasValue)
                        return ToolResult.Error("INVALID_PARAMS", "Each level requires 'name' and numeric 'elevationMm'.", "Pass {\"name\":\"Level 2\",\"elevationMm\":4000}.");

                    Level lvl = Level.Create(doc, UnitConverter.MmToFeet(elevMm.Value));
                    lvl.Name = name;

                    long? planId = null;
                    if (createPlans)
                    {
                        if (floorVft != null)
                        {
                            ViewPlan vp = ViewPlan.Create(doc, floorVft.Id, lvl.Id);
                            planId = RevitCompat.GetIdValue(vp.Id);
                            createdPlanIds.Add(planId.Value);
                        }
                        else
                        {
                            warnings.Add("No FloorPlan ViewFamilyType found; skipped plan view creation.");
                        }
                    }

                    created.Add(new JObject
                    {
                        ["id"] = RevitCompat.GetIdValue(lvl.Id),
                        ["name"] = lvl.Name,
                        ["elevationMm"] = UnitConverter.FeetToMm(lvl.Elevation),
                        ["planViewId"] = planId.HasValue ? (JToken)planId.Value : JValue.CreateNull()
                    });
                }

                return ToolResult.Ok(
                    $"Created {created.Count} level(s).",
                    new JObject
                    {
                        ["ids"] = new JArray(created.Select(c => c["id"])),
                        ["levels"] = created,
                        ["planViewIds"] = createdPlanIds
                    },
                    warnings);
            });
        }

        // =====================================================================
        // 2. create_grids
        // =====================================================================
        private static ToolResult HandleCreateGrids(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            if (!(args?["grids"] is JArray gridArr) || gridArr.Count == 0)
                return ToolResult.Error("INVALID_PARAMS", "Provide a non-empty 'grids' array.", "Pass e.g. grids: [{\"name\":\"A\",\"startMm\":[0,0,0],\"endMm\":[0,12000,0]}].");

            if (!RevitModellingHelpers.CheckBatchLimit(gridArr.Count, "grids", out ToolResult batchErr))
                return batchErr;

            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            return RevitTransactionHelper.RunWrite(doc, $"ZG: create {gridArr.Count} grid(s)", dryRun, warnings =>
            {
                var created = new JArray();

                for (int i = 0; i < gridArr.Count; i++)
                {
                    if (!(gridArr[i] is JObject item))
                        return ToolResult.Error("INVALID_PARAMS", $"Grid item {i} must be an object.", "Pass startMm and endMm.");

                    if (!RevitModellingHelpers.TryParseVec3Mm(item["startMm"], out Vec3Mm startMm) ||
                        !RevitModellingHelpers.TryParseVec3Mm(item["endMm"], out Vec3Mm endMm))
                        return ToolResult.Error("INVALID_PARAMS", $"Grid item {i} requires startMm and endMm [x,y,z] arrays.", "Pass e.g. startMm: [0,0,0], endMm: [0,12000,0].");

                    XYZ p0 = RevitModellingHelpers.ToXyzFeet(startMm);
                    XYZ p1 = RevitModellingHelpers.ToXyzFeet(endMm);
                    if (p0.DistanceTo(p1) < UnitConverter.MmToFeet(ModellingMath.MinEdgeLengthMm))
                        return ToolResult.Error("INVALID_PARAMS", $"Grid item {i} is shorter than {ModellingMath.MinEdgeLengthMm} mm.", "Use startMm and endMm further apart.");

                    Grid grid;
                    if (item["midPointMm"] != null && item["midPointMm"].Type != JTokenType.Null)
                    {
                        if (!RevitModellingHelpers.TryParseVec3Mm(item["midPointMm"], out Vec3Mm midMm))
                            return ToolResult.Error("INVALID_PARAMS", $"Grid item {i} midPointMm must be [x,y,z] mm.", "Pass a valid non-collinear arc point.");
                        Arc arc = Arc.Create(p0, p1, RevitModellingHelpers.ToXyzFeet(midMm));
                        grid = Grid.Create(doc, arc);
                    }
                    else
                    {
                        grid = Grid.Create(doc, Line.CreateBound(p0, p1));
                    }

                    string name = item["name"]?.Value<string>()?.Trim();
                    if (!string.IsNullOrEmpty(name))
                        grid.Name = name;

                    created.Add(new JObject
                    {
                        ["id"] = RevitCompat.GetIdValue(grid.Id),
                        ["name"] = grid.Name
                    });
                }

                return ToolResult.Ok(
                    $"Created {created.Count} grid(s).",
                    new JObject
                    {
                        ["ids"] = new JArray(created.Select(c => c["id"])),
                        ["grids"] = created
                    },
                    warnings);
            });
        }

        // =====================================================================
        // 3. create_walls
        // =====================================================================
        private static ToolResult HandleCreateWalls(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            if (!RevitModellingHelpers.TryParsePointListMm(args?["pointsMm"], out List<Vec3Mm> points))
                return ToolResult.Error("INVALID_PARAMS", "Provide 'pointsMm' as an array of [x,y,z] mm points.", "Pass e.g. pointsMm: [[0,0,0],[10000,0,0]].");

            bool closed = args?["closed"]?.Value<bool?>() ?? false;
            if (!ModellingMath.TrySegmentPolyline(points, closed, out List<LineSegmentMm> segments, out string segErr, ModellingMath.MinEdgeLengthMm))
                return ToolResult.Error("INVALID_GEOMETRY", segErr, "Ensure consecutive wall vertices are at least 1.2 mm apart.");

            if (!RevitModellingHelpers.CheckBatchLimit(segments.Count, "walls", out ToolResult batchErr))
                return batchErr;

            Level baseLevel = RevitModellingHelpers.ResolveLevel(doc, args?["levelId"]?.Value<long?>(), args?["level"]?.Value<string>(), out ToolResult lvlErr);
            if (baseLevel == null) return lvlErr;

            Level topLevel = null;
            if (args?["topLevelId"] != null || !string.IsNullOrWhiteSpace(args?["topLevel"]?.Value<string>()))
            {
                topLevel = RevitModellingHelpers.ResolveLevel(doc, args?["topLevelId"]?.Value<long?>(), args?["topLevel"]?.Value<string>(), out ToolResult topErr);
                if (topLevel == null) return topErr;
            }

            string wallTypeName = args?["wallType"]?.Value<string>();
            long? wallTypeId = args?["wallTypeId"]?.Value<long?>();
            WallType wallType = RevitModellingHelpers.ResolveElementType<WallType>(
                doc,
                wallTypeId,
                wallTypeName,
                categoryFilter: null,
                out ToolResult wtErr,
                predicate: (!wallTypeId.HasValue && string.IsNullOrWhiteSpace(wallTypeName)) ? (Func<WallType, bool>)(wt => wt.Kind == WallKind.Basic) : null);
            if (wallType == null)
            {
                // Fallback to any wall type if no Basic wall type found when omitted
                if (!wallTypeId.HasValue && string.IsNullOrWhiteSpace(wallTypeName))
                    wallType = RevitModellingHelpers.ResolveElementType<WallType>(doc, null, null, null, out wtErr);
                if (wallType == null) return wtErr;
            }

            double baseOffsetMm = args?["baseOffsetMm"]?.Value<double?>() ?? 0.0;
            double topOffsetMm = args?["topOffsetMm"]?.Value<double?>() ?? 0.0;
            double heightMm = args?["heightMm"]?.Value<double?>() ?? 3000.0;
            if (topLevel == null && heightMm <= 1.0)
                return ToolResult.Error("INVALID_PARAMS", "heightMm must be > 1 mm.", "Pass e.g. heightMm: 3000.");

            bool structural = args?["structural"]?.Value<bool?>() ?? false;
            bool flip = args?["flip"]?.Value<bool?>() ?? false;
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            int? locLineVal = ParseWallLocationLine(args?["locationLine"]?.Value<string>(), out string locErr);
            if (locErr != null)
                return ToolResult.Error("INVALID_PARAMS", locErr, "Use wall_centerline, core_centerline, finish_exterior, finish_interior, core_exterior, or core_interior.");

            double baseOffsetFeet = UnitConverter.MmToFeet(baseOffsetMm);
            double heightFeet = topLevel != null
                ? Math.Max(UnitConverter.MmToFeet(100.0), topLevel.Elevation + UnitConverter.MmToFeet(topOffsetMm) - (baseLevel.Elevation + baseOffsetFeet))
                : UnitConverter.MmToFeet(heightMm);

            return RevitTransactionHelper.RunWrite(doc, $"ZG: create {segments.Count} wall(s)", dryRun, warnings =>
            {
                var ids = new JArray();
                var items = new JArray();

                foreach (LineSegmentMm seg in segments)
                {
                    XYZ p0 = RevitModellingHelpers.ToXyzFeetAtZ(seg.Start, baseLevel.Elevation);
                    XYZ p1 = RevitModellingHelpers.ToXyzFeetAtZ(seg.End, baseLevel.Elevation);
                    Line line = Line.CreateBound(p0, p1);

                    Wall wall = Wall.Create(doc, line, wallType.Id, baseLevel.Id, heightFeet, baseOffsetFeet, flip, structural);

                    if (locLineVal.HasValue)
                    {
                        Parameter lp = wall.get_Parameter(BuiltInParameter.WALL_KEY_REF_PARAM);
                        if (lp != null && !lp.IsReadOnly) lp.Set(locLineVal.Value);
                    }

                    if (topLevel != null)
                    {
                        Parameter tp = wall.get_Parameter(BuiltInParameter.WALL_HEIGHT_TYPE);
                        if (tp != null && !tp.IsReadOnly) tp.Set(topLevel.Id);
                        Parameter to = wall.get_Parameter(BuiltInParameter.WALL_TOP_OFFSET);
                        if (to != null && !to.IsReadOnly) to.Set(UnitConverter.MmToFeet(topOffsetMm));
                    }

                    long wid = RevitCompat.GetIdValue(wall.Id);
                    ids.Add(wid);
                    items.Add(new JObject
                    {
                        ["id"] = wid,
                        ["lengthMm"] = Math.Round(seg.LengthMm, 1)
                    });
                }

                return ToolResult.Ok(
                    $"Created {ids.Count} wall(s) ({RevitModellingHelpers.FormatTypeLabel(wallType)}) on '{baseLevel.Name}'.",
                    new JObject
                    {
                        ["ids"] = ids,
                        ["wallType"] = RevitModellingHelpers.FormatTypeLabel(wallType),
                        ["level"] = baseLevel.Name,
                        ["walls"] = items
                    },
                    warnings);
            });
        }

        // =====================================================================
        // 4. create_floors
        // =====================================================================
        private static ToolResult HandleCreateFloors(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            if (!RevitModellingHelpers.TryParsePointListMm(args?["boundaryMm"], out List<Vec3Mm> outerRaw))
                return ToolResult.Error("INVALID_PARAMS", "Provide 'boundaryMm' as a closed list of [x,y,z] mm vertices.", "Pass at least 3 points.");

            var holesRaw = new List<IReadOnlyList<Vec3Mm>>();
            if (args?["holesMm"] is JArray holesArr)
            {
                foreach (JToken hTok in holesArr)
                {
                    if (!RevitModellingHelpers.TryParsePointListMm(hTok, out List<Vec3Mm> holePts))
                        return ToolResult.Error("INVALID_PARAMS", "Each item in 'holesMm' must be a list of [x,y,z] mm points.", "Pass valid inner polygon loops.");
                    holesRaw.Add(holePts);
                }
            }

            if (!ModellingMath.TryValidatePolygonWithHoles(outerRaw, holesRaw, out List<Vec3Mm> outer, out List<List<Vec3Mm>> holes, out string polyErr, ModellingMath.MinEdgeLengthMm))
                return ToolResult.Error("INVALID_GEOMETRY", polyErr, "Ensure the boundary is non-self-intersecting with edges >= 1.2 mm and all holes lie strictly inside.");

            Level level = RevitModellingHelpers.ResolveLevel(doc, args?["levelId"]?.Value<long?>(), args?["level"]?.Value<string>(), out ToolResult lvlErr);
            if (level == null) return lvlErr;

            FloorType floorType = RevitModellingHelpers.ResolveElementType<FloorType>(
                doc, args?["floorTypeId"]?.Value<long?>(), args?["floorType"]?.Value<string>(), null, out ToolResult ftErr);
            if (floorType == null) return ftErr;

            double offsetMm = args?["offsetMm"]?.Value<double?>() ?? 0.0;
            bool structural = args?["structural"]?.Value<bool?>() ?? false;
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            return RevitTransactionHelper.RunWrite(doc, $"ZG: create floor on '{level.Name}'", dryRun, warnings =>
            {
                var loops = new List<CurveLoop> { RevitModellingHelpers.BuildCurveLoop(outer, level.Elevation) };
                foreach (List<Vec3Mm> hole in holes)
                    loops.Add(RevitModellingHelpers.BuildCurveLoop(hole, level.Elevation));

                Floor floor = Floor.Create(doc, loops, floorType.Id, level.Id, structural, null, 0.0);
                if (Math.Abs(offsetMm) > 1e-6)
                {
                    Parameter p = floor.get_Parameter(BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM);
                    if (p != null && !p.IsReadOnly) p.Set(UnitConverter.MmToFeet(offsetMm));
                }

                long fid = RevitCompat.GetIdValue(floor.Id);
                return ToolResult.Ok(
                    $"Created floor (id {fid}, {RevitModellingHelpers.FormatTypeLabel(floorType)}) on '{level.Name}' with {holes.Count} hole(s).",
                    new JObject
                    {
                        ["ids"] = new JArray(fid),
                        ["id"] = fid,
                        ["floorType"] = RevitModellingHelpers.FormatTypeLabel(floorType),
                        ["level"] = level.Name,
                        ["holeCount"] = holes.Count
                    },
                    warnings);
            });
        }

        // =====================================================================
        // 5. create_ceilings
        // =====================================================================
        private static ToolResult HandleCreateCeilings(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            if (!RevitModellingHelpers.TryParsePointListMm(args?["boundaryMm"], out List<Vec3Mm> outerRaw))
                return ToolResult.Error("INVALID_PARAMS", "Provide 'boundaryMm' as a list of [x,y,z] mm vertices.", "Pass at least 3 points.");

            var holesRaw = new List<IReadOnlyList<Vec3Mm>>();
            if (args?["holesMm"] is JArray holesArr)
            {
                foreach (JToken hTok in holesArr)
                {
                    if (!RevitModellingHelpers.TryParsePointListMm(hTok, out List<Vec3Mm> holePts))
                        return ToolResult.Error("INVALID_PARAMS", "Each item in 'holesMm' must be a list of [x,y,z] mm points.", "Pass valid inner loops.");
                    holesRaw.Add(holePts);
                }
            }

            if (!ModellingMath.TryValidatePolygonWithHoles(outerRaw, holesRaw, out List<Vec3Mm> outer, out List<List<Vec3Mm>> holes, out string polyErr, ModellingMath.MinEdgeLengthMm))
                return ToolResult.Error("INVALID_GEOMETRY", polyErr, "Ensure the ceiling boundary is non-self-intersecting with edges >= 1.2 mm.");

            Level level = RevitModellingHelpers.ResolveLevel(doc, args?["levelId"]?.Value<long?>(), args?["level"]?.Value<string>(), out ToolResult lvlErr);
            if (level == null) return lvlErr;

            CeilingType ceilingType = RevitModellingHelpers.ResolveElementType<CeilingType>(
                doc, args?["ceilingTypeId"]?.Value<long?>(), args?["ceilingType"]?.Value<string>(), null, out ToolResult ctErr);
            if (ceilingType == null) return ctErr;

            double heightMm = args?["heightMm"]?.Value<double?>() ?? 2600.0;
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            return RevitTransactionHelper.RunWrite(doc, $"ZG: create ceiling on '{level.Name}'", dryRun, warnings =>
            {
                var loops = new List<CurveLoop> { RevitModellingHelpers.BuildCurveLoop(outer, level.Elevation) };
                foreach (List<Vec3Mm> hole in holes)
                    loops.Add(RevitModellingHelpers.BuildCurveLoop(hole, level.Elevation));

                Ceiling ceiling = Ceiling.Create(doc, loops, ceilingType.Id, level.Id);
                Parameter hp = ceiling.get_Parameter(BuiltInParameter.CEILING_HEIGHTABOVELEVEL_PARAM);
                if (hp != null && !hp.IsReadOnly) hp.Set(UnitConverter.MmToFeet(heightMm));

                long cid = RevitCompat.GetIdValue(ceiling.Id);
                return ToolResult.Ok(
                    $"Created ceiling (id {cid}, {RevitModellingHelpers.FormatTypeLabel(ceilingType)}) on '{level.Name}' at +{heightMm} mm.",
                    new JObject
                    {
                        ["ids"] = new JArray(cid),
                        ["id"] = cid,
                        ["ceilingType"] = RevitModellingHelpers.FormatTypeLabel(ceilingType),
                        ["level"] = level.Name,
                        ["heightMm"] = heightMm
                    },
                    warnings);
            });
        }

        // =====================================================================
        // 6. create_roofs
        // =====================================================================
        private static ToolResult HandleCreateRoofs(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            if (!RevitModellingHelpers.TryParsePointListMm(args?["boundaryMm"], out List<Vec3Mm> rawPts))
                return ToolResult.Error("INVALID_PARAMS", "Provide 'boundaryMm' as a list of [x,y,z] mm vertices.", "Pass at least 3 points.");

            if (!ModellingMath.TryValidateClosedPolygon(rawPts, out List<Vec3Mm> loop, out string polyErr, ModellingMath.MinEdgeLengthMm))
                return ToolResult.Error("INVALID_GEOMETRY", polyErr, "Ensure roof footprint is a valid closed non-self-intersecting polygon.");

            var edgeSlopes = new List<double>();
            if (args?["edgeSlopesDeg"] is JArray esArr)
            {
                foreach (JToken t in esArr) edgeSlopes.Add(t.Value<double>());
            }

            double? uniformSlope = args?["slopeDeg"]?.Value<double?>();
            if (!ModellingMath.TryResolveRoofSlopes(loop.Count, edgeSlopes, uniformSlope, out double[] slopesRiseRun, out bool[] definesSlope, out string slopeErr))
                return ToolResult.Error("INVALID_PARAMS", slopeErr, "Pass slopeDeg in [0, 85) or edgeSlopesDeg matching the number of footprint edges.");

            Level level = RevitModellingHelpers.ResolveLevel(doc, args?["levelId"]?.Value<long?>(), args?["level"]?.Value<string>(), out ToolResult lvlErr);
            if (level == null) return lvlErr;

            RoofType roofType = RevitModellingHelpers.ResolveElementType<RoofType>(
                doc, args?["roofTypeId"]?.Value<long?>(), args?["roofType"]?.Value<string>(), null, out ToolResult rtErr);
            if (roofType == null) return rtErr;

            double offsetMm = args?["offsetMm"]?.Value<double?>() ?? 0.0;
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            return RevitTransactionHelper.RunWrite(doc, $"ZG: create roof on '{level.Name}'", dryRun, warnings =>
            {
                CurveArray footprint = RevitModellingHelpers.BuildCurveArray(loop, level.Elevation);
                ModelCurveArray mapping = new ModelCurveArray();
                FootPrintRoof roof = doc.Create.NewFootPrintRoof(footprint, level, roofType, out mapping);

                int count = Math.Min(mapping.Size, definesSlope.Length);
                for (int i = 0; i < count; i++)
                {
                    ModelCurve mc = mapping.get_Item(i);
                    roof.set_DefinesSlope(mc, definesSlope[i]);
                    if (definesSlope[i])
                    {
                        roof.set_SlopeAngle(mc, slopesRiseRun[i]);
                    }
                }

                if (Math.Abs(offsetMm) > 1e-6)
                {
                    Parameter op = roof.get_Parameter(BuiltInParameter.ROOF_LEVEL_OFFSET_PARAM);
                    if (op != null && !op.IsReadOnly) op.Set(UnitConverter.MmToFeet(offsetMm));
                }

                long rid = RevitCompat.GetIdValue(roof.Id);
                return ToolResult.Ok(
                    $"Created footprint roof (id {rid}, {RevitModellingHelpers.FormatTypeLabel(roofType)}) on '{level.Name}'.",
                    new JObject
                    {
                        ["ids"] = new JArray(rid),
                        ["id"] = rid,
                        ["roofType"] = RevitModellingHelpers.FormatTypeLabel(roofType),
                        ["level"] = level.Name,
                        ["edgeCount"] = loop.Count
                    },
                    warnings);
            });
        }

        // =====================================================================
        // 7. place_doors_windows
        // =====================================================================
        private static ToolResult HandlePlaceDoorsWindows(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            if (!(args?["items"] is JArray itemsArr) || itemsArr.Count == 0)
                return ToolResult.Error("INVALID_PARAMS", "Provide a non-empty 'items' array.", "Pass e.g. items: [{\"wallId\":12345,\"kind\":\"door\",\"offsetMm\":2000}].");

            if (!RevitModellingHelpers.CheckBatchLimit(itemsArr.Count, "doors/windows", out ToolResult batchErr))
                return batchErr;

            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            // Pre-check worksharing editability on all host walls.
            var hostWallIds = new List<ElementId>();
            foreach (JToken tok in itemsArr)
            {
                long? wid = (tok as JObject)?["wallId"]?.Value<long?>();
                if (wid.HasValue) hostWallIds.Add(RevitCompat.CreateElementId(wid.Value));
            }
            if (!RevitModellingHelpers.CheckWorksharingEditable(doc, hostWallIds, out ToolResult wsErr))
                return wsErr;

            return RevitTransactionHelper.RunWrite(doc, $"ZG: place {itemsArr.Count} door(s)/window(s)", dryRun, warnings =>
            {
                var ids = new JArray();
                var placed = new JArray();

                for (int i = 0; i < itemsArr.Count; i++)
                {
                    if (!(itemsArr[i] is JObject item))
                        return ToolResult.Error("INVALID_PARAMS", $"Item {i} must be an object.", "Include wallId and offsetMm or pointMm.");

                    long? wallIdVal = item["wallId"]?.Value<long?>();
                    if (!wallIdVal.HasValue)
                        return ToolResult.Error("INVALID_PARAMS", $"Item {i} requires 'wallId'.", "Pass the host Wall ElementId.");

                    Wall wall = doc.GetElement(RevitCompat.CreateElementId(wallIdVal.Value)) as Wall;
                    if (wall == null)
                        return ToolResult.Error("NOT_FOUND", $"Host wall id {wallIdVal.Value} not found.", "Use find_elements with category 'Walls' to get valid wall ids.");

                    LocationCurve lc = wall.Location as LocationCurve;
                    if (lc?.Curve == null)
                        return ToolResult.Error("INVALID_HOST", $"Wall {wallIdVal.Value} has no location curve.", "Pick a standard linear or curved wall.");

                    string kind = item["kind"]?.Value<string>()?.Trim().ToLowerInvariant();
                    BuiltInCategory? catFilter = kind == "door"
                        ? BuiltInCategory.OST_Doors
                        : (kind == "window" ? BuiltInCategory.OST_Windows : (BuiltInCategory?)null);

                    FamilySymbol symbol = RevitModellingHelpers.ResolveElementType<FamilySymbol>(
                        doc,
                        item["typeId"]?.Value<long?>(),
                        item["type"]?.Value<string>(),
                        catFilter,
                        out ToolResult symErr,
                        predicate: catFilter.HasValue ? null : (Func<FamilySymbol, bool>)(fs =>
                        {
                            long cid = fs.Category != null ? RevitCompat.GetIdValue(fs.Category.Id) : 0;
                            return cid == (long)BuiltInCategory.OST_Doors || cid == (long)BuiltInCategory.OST_Windows;
                        }));
                    if (symbol == null) return symErr;

                    if (!symbol.IsActive)
                    {
                        symbol.Activate();
                        doc.Regenerate();
                    }

                    XYZ placePt;
                    double? offsetMm = item["offsetMm"]?.Value<double?>();
                    if (offsetMm.HasValue)
                    {
                        double offsetFt = UnitConverter.MmToFeet(offsetMm.Value);
                        if (offsetFt <= 0 || offsetFt >= lc.Curve.Length)
                        {
                            return ToolResult.Error(
                                "INVALID_PARAMS",
                                $"Item {i} offsetMm ({offsetMm.Value} mm) is outside wall length ({UnitConverter.FeetToMm(lc.Curve.Length)} mm).",
                                "Choose an offsetMm strictly between 0 and the wall length.");
                        }
                        placePt = lc.Curve.Evaluate(offsetFt, normalized: false);
                    }
                    else if (RevitModellingHelpers.TryParseVec3Mm(item["pointMm"], out Vec3Mm ptMm))
                    {
                        IntersectionResult proj = lc.Curve.Project(RevitModellingHelpers.ToXyzFeet(ptMm));
                        placePt = proj != null ? proj.XYZPoint : RevitModellingHelpers.ToXyzFeet(ptMm);
                    }
                    else
                    {
                        placePt = lc.Curve.Evaluate(0.5, normalized: true);
                    }

                    Level lvl = RevitCompat.IsValidId(wall.LevelId)
                        ? doc.GetElement(wall.LevelId) as Level
                        : RevitModellingHelpers.ResolveLevel(doc, null, null, out _);

                    FamilyInstance fi = doc.Create.NewFamilyInstance(placePt, symbol, wall, lvl, StructuralType.NonStructural);

                    double? sillMm = item["sillHeightMm"]?.Value<double?>();
                    if (sillMm.HasValue)
                    {
                        Parameter sp = fi.get_Parameter(BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM);
                        if (sp != null && !sp.IsReadOnly) sp.Set(UnitConverter.MmToFeet(sillMm.Value));
                    }

                    if (item["flipHand"]?.Value<bool?>() == true) fi.flipHand();
                    if (item["flipFacing"]?.Value<bool?>() == true) fi.flipFacing();

                    long fid = RevitCompat.GetIdValue(fi.Id);
                    ids.Add(fid);
                    placed.Add(new JObject
                    {
                        ["id"] = fid,
                        ["wallId"] = wallIdVal.Value,
                        ["type"] = RevitModellingHelpers.FormatTypeLabel(symbol),
                        ["category"] = fi.Category?.Name
                    });
                }

                return ToolResult.Ok(
                    $"Placed {ids.Count} door(s)/window(s).",
                    new JObject { ["ids"] = ids, ["items"] = placed },
                    warnings);
            });
        }

        // =====================================================================
        // 8. create_rooms
        // =====================================================================
        private static ToolResult HandleCreateRooms(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            Level level = RevitModellingHelpers.ResolveLevel(doc, args?["levelId"]?.Value<long?>(), args?["level"]?.Value<string>(), out ToolResult lvlErr);
            if (level == null) return lvlErr;

            bool allEnclosed = args?["allEnclosed"]?.Value<bool?>() ?? false;
            JArray roomsArr = args?["rooms"] as JArray;
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            if (!allEnclosed && (roomsArr == null || roomsArr.Count == 0))
                return ToolResult.Error("INVALID_PARAMS", "Pass allEnclosed: true or a non-empty 'rooms' array.", "Example: {\"level\":\"Level 1\",\"allEnclosed\":true}.");

            if (roomsArr != null && !RevitModellingHelpers.CheckBatchLimit(roomsArr.Count, "rooms", out ToolResult batchErr))
                return batchErr;

            return RevitTransactionHelper.RunWrite(doc, $"ZG: create room(s) on '{level.Name}'", dryRun, warnings =>
            {
                var ids = new JArray();
                var created = new JArray();

                if (allEnclosed)
                {
                    PlanTopology topo = doc.get_PlanTopology(level);
                    int count = 0;
                    if (topo != null)
                    {
                        foreach (PlanCircuit circuit in topo.Circuits)
                        {
                            if (circuit == null || circuit.IsRoomLocated) continue;
                            if (count >= ModellingMath.MaxWriteBatchSize)
                            {
                                warnings.Add($"Stopped at {ModellingMath.MaxWriteBatchSize} rooms (max batch size).");
                                break;
                            }
                            Room room = doc.Create.NewRoom(null, circuit);
                            if (room != null)
                            {
                                count++;
                                long rid = RevitCompat.GetIdValue(room.Id);
                                ids.Add(rid);
                                created.Add(new JObject
                                {
                                    ["id"] = rid,
                                    ["name"] = room.Name,
                                    ["number"] = room.Number,
                                    ["areaSqM"] = UnitConverter.SqFeetToSqMeters(room.Area)
                                });
                            }
                        }
                    }
                }
                else
                {
                    foreach (JToken tok in roomsArr)
                    {
                        if (!(tok is JObject item) || !RevitModellingHelpers.TryParseVec3Mm(item["pointMm"], out Vec3Mm ptMm))
                            return ToolResult.Error("INVALID_PARAMS", "Each room requires 'pointMm': [x,y,z] in mm.", "Pass a point inside an enclosed wall boundary.");

                        Room room = doc.Create.NewRoom(level, new UV(UnitConverter.MmToFeet(ptMm.X), UnitConverter.MmToFeet(ptMm.Y)));
                        string name = item["name"]?.Value<string>()?.Trim();
                        string number = item["number"]?.Value<string>()?.Trim();
                        if (!string.IsNullOrEmpty(name)) room.Name = name;
                        if (!string.IsNullOrEmpty(number)) room.Number = number;

                        long rid = RevitCompat.GetIdValue(room.Id);
                        ids.Add(rid);
                        created.Add(new JObject
                        {
                            ["id"] = rid,
                            ["name"] = room.Name,
                            ["number"] = room.Number,
                            ["areaSqM"] = UnitConverter.SqFeetToSqMeters(room.Area)
                        });
                    }
                }

                return ToolResult.Ok(
                    $"Created {ids.Count} room(s) on '{level.Name}'.",
                    new JObject { ["ids"] = ids, ["level"] = level.Name, ["rooms"] = created },
                    warnings);
            });
        }

        // =====================================================================
        // 9. place_columns
        // =====================================================================
        private static ToolResult HandlePlaceColumns(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            if (!RevitModellingHelpers.TryParsePointListMm(args?["pointsMm"], out List<Vec3Mm> points) || points.Count == 0)
                return ToolResult.Error("INVALID_PARAMS", "Provide a non-empty 'pointsMm' array.", "Pass e.g. pointsMm: [[0,0,0],[6000,0,0]].");

            if (!RevitModellingHelpers.CheckBatchLimit(points.Count, "columns", out ToolResult batchErr))
                return batchErr;

            bool structural = args?["structural"]?.Value<bool?>() ?? true;
            BuiltInCategory cat = structural ? BuiltInCategory.OST_StructuralColumns : BuiltInCategory.OST_Columns;

            FamilySymbol symbol = RevitModellingHelpers.ResolveElementType<FamilySymbol>(
                doc, args?["typeId"]?.Value<long?>(), args?["type"]?.Value<string>(), cat, out ToolResult symErr);
            if (symbol == null) return symErr;

            Level baseLevel = RevitModellingHelpers.ResolveLevel(doc, args?["baseLevelId"]?.Value<long?>(), args?["baseLevel"]?.Value<string>(), out ToolResult baseErr);
            if (baseLevel == null) return baseErr;

            Level topLevel = null;
            if (args?["topLevelId"] != null || !string.IsNullOrWhiteSpace(args?["topLevel"]?.Value<string>()))
            {
                topLevel = RevitModellingHelpers.ResolveLevel(doc, args?["topLevelId"]?.Value<long?>(), args?["topLevel"]?.Value<string>(), out ToolResult topErr);
                if (topLevel == null) return topErr;
            }

            double baseOffsetMm = args?["baseOffsetMm"]?.Value<double?>() ?? 0.0;
            double topOffsetMm = args?["topOffsetMm"]?.Value<double?>() ?? 0.0;
            double rotDeg = args?["rotationDeg"]?.Value<double?>() ?? 0.0;
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            return RevitTransactionHelper.RunWrite(doc, $"ZG: place {points.Count} column(s)", dryRun, warnings =>
            {
                if (!symbol.IsActive)
                {
                    symbol.Activate();
                    doc.Regenerate();
                }

                var ids = new JArray();
                StructuralType st = structural ? StructuralType.Column : StructuralType.NonStructural;

                foreach (Vec3Mm pt in points)
                {
                    XYZ loc = RevitModellingHelpers.ToXyzFeetAtZ(pt, baseLevel.Elevation);
                    FamilyInstance col = doc.Create.NewFamilyInstance(loc, symbol, baseLevel, st);

                    Parameter bo = col.get_Parameter(BuiltInParameter.FAMILY_BASE_LEVEL_OFFSET_PARAM);
                    if (bo != null && !bo.IsReadOnly) bo.Set(UnitConverter.MmToFeet(baseOffsetMm));

                    if (topLevel != null)
                    {
                        Parameter tl = col.get_Parameter(BuiltInParameter.FAMILY_TOP_LEVEL_PARAM);
                        if (tl != null && !tl.IsReadOnly) tl.Set(topLevel.Id);
                        Parameter to = col.get_Parameter(BuiltInParameter.FAMILY_TOP_LEVEL_OFFSET_PARAM);
                        if (to != null && !to.IsReadOnly) to.Set(UnitConverter.MmToFeet(topOffsetMm));
                    }

                    if (Math.Abs(rotDeg) > 1e-6)
                    {
                        Line axis = Line.CreateBound(loc, loc + XYZ.BasisZ);
                        ElementTransformUtils.RotateElement(doc, col.Id, axis, UnitConverter.DegreesToRadians(rotDeg));
                    }

                    ids.Add(RevitCompat.GetIdValue(col.Id));
                }

                return ToolResult.Ok(
                    $"Placed {ids.Count} {(structural ? "structural" : "architectural")} column(s) ({RevitModellingHelpers.FormatTypeLabel(symbol)}) on '{baseLevel.Name}'.",
                    new JObject
                    {
                        ["ids"] = ids,
                        ["type"] = RevitModellingHelpers.FormatTypeLabel(symbol),
                        ["baseLevel"] = baseLevel.Name,
                        ["topLevel"] = topLevel?.Name
                    },
                    warnings);
            });
        }

        // =====================================================================
        // 10. create_beams
        // =====================================================================
        private static ToolResult HandleCreateBeams(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            if (!(args?["beams"] is JArray beamArr) || beamArr.Count == 0)
                return ToolResult.Error("INVALID_PARAMS", "Provide a non-empty 'beams' array.", "Pass e.g. beams: [{\"startMm\":[0,0,4000],\"endMm\":[6000,0,4000]}].");

            if (!RevitModellingHelpers.CheckBatchLimit(beamArr.Count, "beams", out ToolResult batchErr))
                return batchErr;

            FamilySymbol symbol = RevitModellingHelpers.ResolveElementType<FamilySymbol>(
                doc, args?["typeId"]?.Value<long?>(), args?["type"]?.Value<string>(), BuiltInCategory.OST_StructuralFraming, out ToolResult symErr);
            if (symbol == null) return symErr;

            Level level = RevitModellingHelpers.ResolveLevel(doc, args?["levelId"]?.Value<long?>(), args?["level"]?.Value<string>(), out ToolResult lvlErr);
            if (level == null) return lvlErr;

            int? zJust = ParseZJustification(args?["zJustification"]?.Value<string>(), out string zErr);
            if (zErr != null) return ToolResult.Error("INVALID_PARAMS", zErr, "Use top, center, origin, or bottom.");

            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            return RevitTransactionHelper.RunWrite(doc, $"ZG: create {beamArr.Count} beam(s)", dryRun, warnings =>
            {
                if (!symbol.IsActive)
                {
                    symbol.Activate();
                    doc.Regenerate();
                }

                var ids = new JArray();
                for (int i = 0; i < beamArr.Count; i++)
                {
                    if (!(beamArr[i] is JObject item) ||
                        !RevitModellingHelpers.TryParseVec3Mm(item["startMm"], out Vec3Mm sMm) ||
                        !RevitModellingHelpers.TryParseVec3Mm(item["endMm"], out Vec3Mm eMm))
                        return ToolResult.Error("INVALID_PARAMS", $"Beam {i} requires startMm and endMm [x,y,z] mm.", "Pass two distinct 3D points.");

                    XYZ p0 = RevitModellingHelpers.ToXyzFeet(sMm);
                    XYZ p1 = RevitModellingHelpers.ToXyzFeet(eMm);
                    if (p0.DistanceTo(p1) < UnitConverter.MmToFeet(ModellingMath.MinEdgeLengthMm))
                        return ToolResult.Error("INVALID_GEOMETRY", $"Beam {i} length is below {ModellingMath.MinEdgeLengthMm} mm.", "Increase beam span length.");

                    FamilyInstance beam = doc.Create.NewFamilyInstance(Line.CreateBound(p0, p1), symbol, level, StructuralType.Beam);
                    if (zJust.HasValue)
                    {
                        Parameter zp = beam.get_Parameter(BuiltInParameter.Z_JUSTIFICATION);
                        if (zp != null && !zp.IsReadOnly) zp.Set(zJust.Value);
                    }

                    ids.Add(RevitCompat.GetIdValue(beam.Id));
                }

                return ToolResult.Ok(
                    $"Created {ids.Count} beam(s) ({RevitModellingHelpers.FormatTypeLabel(symbol)}) on '{level.Name}'.",
                    new JObject
                    {
                        ["ids"] = ids,
                        ["type"] = RevitModellingHelpers.FormatTypeLabel(symbol),
                        ["level"] = level.Name
                    },
                    warnings);
            });
        }

        // =====================================================================
        // 11. create_openings
        // =====================================================================
        private static ToolResult HandleCreateOpenings(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            string kind = args?["kind"]?.Value<string>()?.Trim().ToLowerInvariant();
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            if (kind == "shaft")
            {
                if (!RevitModellingHelpers.TryParsePointListMm(args?["boundaryMm"], out List<Vec3Mm> rawPts))
                    return ToolResult.Error("INVALID_PARAMS", "Shaft opening requires 'boundaryMm'.", "Pass a closed polygon of [x,y,z] mm vertices.");
                if (!ModellingMath.TryValidateClosedPolygon(rawPts, out List<Vec3Mm> loop, out string polyErr, ModellingMath.MinEdgeLengthMm))
                    return ToolResult.Error("INVALID_GEOMETRY", polyErr, "Pass a valid non-self-intersecting polygon.");

                Level bottomLevel = RevitModellingHelpers.ResolveLevel(doc, null, args?["bottomLevel"]?.Value<string>(), out ToolResult bErr);
                if (bottomLevel == null) return bErr;
                Level topLevel = RevitModellingHelpers.ResolveLevel(doc, null, args?["topLevel"]?.Value<string>(), out ToolResult tErr);
                if (topLevel == null) return tErr;

                return RevitTransactionHelper.RunWrite(doc, "ZG: create shaft opening", dryRun, warnings =>
                {
                    CurveArray profile = RevitModellingHelpers.BuildCurveArray(loop, bottomLevel.Elevation);
                    Opening opening = doc.Create.NewOpening(bottomLevel, topLevel, profile);
                    long oid = RevitCompat.GetIdValue(opening.Id);
                    return ToolResult.Ok(
                        $"Created shaft opening (id {oid}) from '{bottomLevel.Name}' to '{topLevel.Name}'.",
                        new JObject { ["ids"] = new JArray(oid), ["id"] = oid, ["kind"] = "shaft" },
                        warnings);
                });
            }

            long? hostIdVal = args?["hostId"]?.Value<long?>();
            if (!hostIdVal.HasValue)
                return ToolResult.Error("INVALID_PARAMS", $"Opening kind '{kind}' requires 'hostId'.", "Pass the host Wall or Floor/Roof/Ceiling ElementId.");

            ElementId hostEid = RevitCompat.CreateElementId(hostIdVal.Value);
            Element host = doc.GetElement(hostEid);
            if (host == null)
                return ToolResult.Error("NOT_FOUND", $"Host element {hostIdVal.Value} not found.", "Verify hostId with find_elements.");

            if (!RevitModellingHelpers.CheckWorksharingEditable(doc, new[] { hostEid }, out ToolResult wsErr))
                return wsErr;

            if (kind == "wall")
            {
                if (!(host is Wall wall))
                    return ToolResult.Error("INVALID_HOST", $"Element {hostIdVal.Value} is not a Wall.", "Pass a Wall id for kind='wall'.");
                if (!RevitModellingHelpers.TryParseVec3Mm(args?["corner1Mm"], out Vec3Mm c1) ||
                    !RevitModellingHelpers.TryParseVec3Mm(args?["corner2Mm"], out Vec3Mm c2))
                    return ToolResult.Error("INVALID_PARAMS", "Wall opening requires corner1Mm and corner2Mm [x,y,z] mm.", "Pass two opposite diagonal corners on the wall.");

                return RevitTransactionHelper.RunWrite(doc, $"ZG: create wall opening in {hostIdVal.Value}", dryRun, warnings =>
                {
                    Opening opening = doc.Create.NewOpening(wall, RevitModellingHelpers.ToXyzFeet(c1), RevitModellingHelpers.ToXyzFeet(c2));
                    long oid = RevitCompat.GetIdValue(opening.Id);
                    return ToolResult.Ok(
                        $"Created wall opening (id {oid}) in wall {hostIdVal.Value}.",
                        new JObject { ["ids"] = new JArray(oid), ["id"] = oid, ["kind"] = "wall", ["hostId"] = hostIdVal.Value },
                        warnings);
                });
            }

            if (kind == "floor")
            {
                if (!RevitModellingHelpers.TryParsePointListMm(args?["boundaryMm"], out List<Vec3Mm> rawPts))
                    return ToolResult.Error("INVALID_PARAMS", "Floor opening requires 'boundaryMm'.", "Pass a closed polygon of [x,y,z] mm vertices.");
                if (!ModellingMath.TryValidateClosedPolygon(rawPts, out List<Vec3Mm> loop, out string polyErr, ModellingMath.MinEdgeLengthMm))
                    return ToolResult.Error("INVALID_GEOMETRY", polyErr, "Pass a valid non-self-intersecting polygon.");

                double hostZ = host.get_BoundingBox(null)?.Max.Z ?? 0.0;
                return RevitTransactionHelper.RunWrite(doc, $"ZG: create floor opening in {hostIdVal.Value}", dryRun, warnings =>
                {
                    CurveArray profile = RevitModellingHelpers.BuildCurveArray(loop, hostZ);
                    Opening opening = doc.Create.NewOpening(host, profile, true);
                    long oid = RevitCompat.GetIdValue(opening.Id);
                    return ToolResult.Ok(
                        $"Created floor/slab opening (id {oid}) in host {hostIdVal.Value}.",
                        new JObject { ["ids"] = new JArray(oid), ["id"] = oid, ["kind"] = "floor", ["hostId"] = hostIdVal.Value },
                        warnings);
                });
            }

            return ToolResult.Error("INVALID_PARAMS", $"Unsupported opening kind '{kind}'.", "Use 'shaft', 'wall', or 'floor'.");
        }

        // =====================================================================
        // 12. create_stairs
        // =====================================================================
        private static ToolResult HandleCreateStairs(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            if (!RevitModellingHelpers.TryParseVec3Mm(args?["startMm"], out Vec3Mm startMm))
                return ToolResult.Error("INVALID_PARAMS", "Provide 'startMm': [x,y,z] in mm.", "Pass a valid start point in mm.");

            if (args?["baseLevelId"] == null && string.IsNullOrWhiteSpace(args?["baseLevel"]?.Value<string>()))
                return ToolResult.Error("INVALID_PARAMS", "Provide 'baseLevel' or 'baseLevelId'.", "Specify the stair base level.");
            if (args?["topLevelId"] == null && string.IsNullOrWhiteSpace(args?["topLevel"]?.Value<string>()))
                return ToolResult.Error("INVALID_PARAMS", "Provide 'topLevel' or 'topLevelId'.", "Specify the stair top level.");

            Level baseLevel = RevitModellingHelpers.ResolveLevel(doc, args?["baseLevelId"]?.Value<long?>(), args?["baseLevel"]?.Value<string>(), out ToolResult baseErr);
            if (baseLevel == null) return baseErr;

            Level topLevel = RevitModellingHelpers.ResolveLevel(doc, args?["topLevelId"]?.Value<long?>(), args?["topLevel"]?.Value<string>(), out ToolResult topErr);
            if (topLevel == null) return topErr;

            // Parse direction as either [x,y,z] array or numeric angle in degrees (default [1,0,0]).
            Vec3Mm? dirVec = null;
            double? dirDeg = null;
            JToken dirTok = args?["direction"];
            if (dirTok != null && dirTok.Type != JTokenType.Null)
            {
                if (dirTok is JArray)
                {
                    if (!RevitModellingHelpers.TryParseVec3Mm(dirTok, out Vec3Mm parsedVec))
                        return ToolResult.Error("INVALID_PARAMS", "'direction' array must be [x,y,z].", "Pass e.g. [1,0,0] or an angle in degrees.");
                    dirVec = parsedVec;
                }
                else
                {
                    dirDeg = dirTok.Value<double>();
                }
            }

            if (!StairsMath.TryResolveDirection(dirVec, dirDeg, out double ux, out double uy, out string dirErr))
                return ToolResult.Error("INVALID_PARAMS", dirErr, "Pass a non-vertical [x,y,z] vector or angle in degrees.");

            double widthMm = args?["widthMm"]?.Value<double?>() ?? StairsMath.DefaultWidthMm;
            bool landing = args?["landing"]?.Value<bool?>() ?? false;
            string turn = args?["turn"]?.Value<string>() ?? "straight";
            bool wantRailings = args?["railings"]?.Value<bool?>() ?? true;
            int? desiredRisers = args?["risers"]?.Value<int?>();
            double? desiredTreadMm = args?["treadMm"]?.Value<double?>();
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            StairsType stairsType = RevitModellingHelpers.ResolveElementType<StairsType>(
                doc, null, args?["stairsType"]?.Value<string>(), null, out ToolResult stErr);
            if (stairsType == null) return stErr;

            var limits = new StairsTypeLimitsMm(
                maxRiserHeightMm: UnitConverter.FeetToMm(stairsType.MaxRiserHeight, 4),
                minTreadDepthMm: UnitConverter.FeetToMm(stairsType.MinTreadDepth, 4),
                minRunWidthMm: UnitConverter.FeetToMm(stairsType.MinRunWidth, 4));

            if (!StairsMath.TryPlanStairs(
                UnitConverter.FeetToMm(baseLevel.Elevation, 4),
                UnitConverter.FeetToMm(topLevel.Elevation, 4),
                startMm,
                ux,
                uy,
                widthMm,
                landing,
                turn,
                limits,
                out StairsPlanMm plan,
                out string planErr,
                desiredRisers,
                desiredTreadMm))
            {
                return ToolResult.Error("INVALID_STAIRS", planErr, $"Adjust widthMm, risers, treadMm, or choose another stairsType (current '{RevitModellingHelpers.FormatTypeLabel(stairsType)}': maxRiser={Math.Round(limits.MaxRiserHeightMm, 1)} mm, minTread={Math.Round(limits.MinTreadDepthMm, 1)} mm, minWidth={Math.Round(limits.MinRunWidthMm, 1)} mm).");
            }

            long createdStairsIdVal = -1;
            var runIds = new JArray();
            var landingIds = new JArray();

            ToolResult scopeResult = RevitTransactionHelper.RunInStairsEditScope(
                doc,
                $"ZG: create stairs from '{baseLevel.Name}' to '{topLevel.Name}'",
                baseLevel.Id,
                topLevel.Id,
                dryRun,
                (stairsId, warnings) =>
                {
                    Stairs stairs = doc.GetElement(stairsId) as Stairs;
                    if (stairs == null)
                        return ToolResult.Error("CREATE_FAILED", "Revit did not create a Stairs element inside StairsEditScope.", "Verify baseLevel and topLevel.");

                    if (!stairs.GetTypeId().Equals(stairsType.Id))
                    {
                        stairs.ChangeTypeId(stairsType.Id);
                        doc.Regenerate();
                    }

                    stairs.DesiredRisersNumber = plan.Risers;
                    stairs.ActualTreadDepth = UnitConverter.MmToFeet(plan.TreadMm);

                    double widthFt = UnitConverter.MmToFeet(plan.WidthMm);
                    var createdRuns = new List<StairsRun>(plan.Runs.Count);

                    foreach (StairsRunPlanMm runPlan in plan.Runs)
                    {
                        XYZ rStart = RevitModellingHelpers.ToXyzFeet(runPlan.StartMm);
                        XYZ rEnd = RevitModellingHelpers.ToXyzFeet(runPlan.EndMm);
                        Line locLine = Line.CreateBound(rStart, rEnd);
                        StairsRun run = StairsRun.CreateStraightRun(doc, stairsId, locLine, StairsRunJustification.Center);
                        if (run == null)
                            return ToolResult.Error("CREATE_FAILED", "Revit returned null from StairsRun.CreateStraightRun.", "Check startMm, widthMm, and level elevations.");

                        run.ActualRunWidth = widthFt;
                        createdRuns.Add(run);
                        runIds.Add(RevitCompat.GetIdValue(run.Id));
                    }

                    if (plan.HasLanding && createdRuns.Count == 2)
                    {
                        if (!StairsLanding.CanCreateAutomaticLanding(doc, createdRuns[0].Id, createdRuns[1].Id))
                        {
                            return ToolResult.Error(
                                "LANDING_FAILED",
                                $"Revit cannot create an automatic landing between the two stair runs (turn='{plan.Turn}').",
                                "Check stair width, landing clearance, and level height.");
                        }

                        IList<ElementId> lIds = StairsLanding.CreateAutomaticLanding(doc, createdRuns[0].Id, createdRuns[1].Id);
                        if (lIds != null)
                        {
                            foreach (ElementId lid in lIds)
                                landingIds.Add(RevitCompat.GetIdValue(lid));
                        }
                    }

                    createdStairsIdVal = RevitCompat.GetIdValue(stairsId);

                    var data = new JObject
                    {
                        ["stairsId"] = createdStairsIdVal,
                        ["runIds"] = runIds,
                        ["landingIds"] = landingIds,
                        ["railingIds"] = new JArray(),
                        ["risers"] = plan.Risers,
                        ["riserMm"] = plan.RiserMm,
                        ["treadMm"] = plan.TreadMm,
                        ["widthMm"] = plan.WidthMm,
                        ["runLengthMm"] = Math.Round(plan.Runs.Sum(r => r.LengthMm), 1),
                        ["stairsType"] = RevitModellingHelpers.FormatTypeLabel(stairsType),
                        ["baseLevel"] = baseLevel.Name,
                        ["topLevel"] = topLevel.Name,
                        ["ids"] = new JArray(createdStairsIdVal)
                    };

                    return ToolResult.Ok(
                        $"Created stairs (id {createdStairsIdVal}, {plan.Risers} risers @ {plan.RiserMm} mm, tread {plan.TreadMm} mm) from '{baseLevel.Name}' to '{topLevel.Name}'.",
                        data,
                        warnings);
                });

            if (!scopeResult.IsOk || dryRun || createdStairsIdVal <= 0)
                return scopeResult;

            // Post-commit railing handling: Revit may auto-create default railings on StairsEditScope.Commit.
            ElementId committedStairsId = RevitCompat.CreateElementId(createdStairsIdVal);
            Stairs committedStairs = doc.GetElement(committedStairsId) as Stairs;
            var railingIdsArr = new JArray();

            if (committedStairs != null)
            {
                ICollection<ElementId> existingRailings = committedStairs.GetAssociatedRailings();
                if (wantRailings)
                {
                    if (existingRailings != null && existingRailings.Count > 0)
                    {
                        foreach (ElementId rid in existingRailings)
                            railingIdsArr.Add(RevitCompat.GetIdValue(rid));
                    }
                    else
                    {
                        RailingType rType = new FilteredElementCollector(doc)
                            .OfClass(typeof(RailingType))
                            .Cast<RailingType>()
                            .FirstOrDefault();

                        if (rType != null)
                        {
                            ToolResult railRes = RevitTransactionHelper.RunWrite(doc, $"ZG: add railings to stairs {createdStairsIdVal}", dryRun: false, rw =>
                            {
                                ICollection<ElementId> createdRailings = Railing.Create(doc, committedStairsId, rType.Id, RailingPlacementPosition.Treads);
                                var rArr = new JArray();
                                if (createdRailings != null)
                                {
                                    foreach (ElementId rid in createdRailings)
                                        rArr.Add(RevitCompat.GetIdValue(rid));
                                }
                                return ToolResult.Ok("Created railings.", new JObject { ["railingIds"] = rArr }, rw);
                            });

                            if (railRes.IsOk && railRes.Data is JObject rData && rData["railingIds"] is JArray createdArr)
                            {
                                foreach (JToken rt in createdArr) railingIdsArr.Add(rt);
                            }
                            else if (!railRes.IsOk)
                            {
                                scopeResult.Warnings.Add($"Stairs created, but adding railings failed: {railRes.Message}");
                            }
                        }
                        else
                        {
                            scopeResult.Warnings.Add("No RailingType loaded in the model; stairs created without railings.");
                        }
                    }
                }
                else if (existingRailings != null && existingRailings.Count > 0)
                {
                    ToolResult delRailRes = RevitTransactionHelper.RunWrite(doc, $"ZG: remove auto railings on stairs {createdStairsIdVal}", dryRun: false, rw =>
                    {
                        doc.Delete(existingRailings);
                        return ToolResult.Ok("Removed auto railings.", new JObject(), rw);
                    });
                    if (!delRailRes.IsOk)
                        scopeResult.Warnings.Add($"Could not remove auto-created railings: {delRailRes.Message}");
                }
            }

            if (scopeResult.Data is JObject finalData)
            {
                finalData["railingIds"] = railingIdsArr;
                var allIds = new JArray(createdStairsIdVal);
                foreach (JToken rid in railingIdsArr)
                    allIds.Add(rid);
                finalData["ids"] = allIds;
            }

            return scopeResult;
        }

        private static int? ParseWallLocationLine(string value, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(value)) return null;
            switch (value.Trim().ToLowerInvariant())
            {
                case "wall_centerline": return (int)WallLocationLine.WallCenterline;
                case "core_centerline": return (int)WallLocationLine.CoreCenterline;
                case "finish_exterior": return (int)WallLocationLine.FinishFaceExterior;
                case "finish_interior": return (int)WallLocationLine.FinishFaceInterior;
                case "core_exterior": return (int)WallLocationLine.CoreExterior;
                case "core_interior": return (int)WallLocationLine.CoreInterior;
                default:
                    error = $"Invalid wall locationLine '{value}'.";
                    return null;
            }
        }

        private static int? ParseZJustification(string value, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(value)) return null;
            switch (value.Trim().ToLowerInvariant())
            {
                case "top": return 0;
                case "center": return 1;
                case "origin": return 2;
                case "bottom": return 3;
                default:
                    error = $"Invalid zJustification '{value}'.";
                    return null;
            }
        }
    }
}
