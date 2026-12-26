using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using ZG.Mcp.Core;
using ZG.Mcp.Revit.Compat;
using ZG.Mcp.Revit.Dispatch;

namespace ZG.Mcp.Revit.Tools
{
    public static class Z6aFamilyTools
    {
        private sealed class ZgFamilyLoadOptions : IFamilyLoadOptions
        {
            private readonly bool _allowOverwrite;
            private readonly bool _overwriteParameterValues;

            public ZgFamilyLoadOptions(FamilyOverwriteMode mode)
            {
                var mapped = FamilyLogic.MapOverwriteOptions(mode);
                _allowOverwrite = mapped.AllowOverwrite;
                _overwriteParameterValues = mapped.OverwriteParameterValues;
            }

            public bool OnFamilyFound(bool familyInUse, out bool overwriteParameterValues)
            {
                overwriteParameterValues = _overwriteParameterValues;
                return _allowOverwrite;
            }

            public bool OnSharedFamilyFound(Family sharedFamily, bool familyInUse, out FamilySource source, out bool overwriteParameterValues)
            {
                source = FamilySource.Family;
                overwriteParameterValues = _overwriteParameterValues;
                return _allowOverwrite;
            }
        }

        public static void RegisterAll(
            ToolRegistry registry,
            RevitDispatcher dispatcher,
            Func<List<string>> getConfiguredFamilyFolders)
        {
            Register(registry, dispatcher, Z6aToolSchemas.FindFamilyFiles, (ui, a) => HandleFindFamilyFiles(ui, a, getConfiguredFamilyFolders));
            Register(registry, dispatcher, Z6aToolSchemas.LoadFamily, (ui, a) => HandleLoadFamily(ui, a, getConfiguredFamilyFolders));
            Register(registry, dispatcher, Z6aToolSchemas.ListLoadedFamilies, HandleListLoadedFamilies);
            Register(registry, dispatcher, Z6aToolSchemas.PlaceFamilyInstance, HandlePlaceFamilyInstance);
            Register(registry, dispatcher, Z6aToolSchemas.DuplicateFamilyType, HandleDuplicateFamilyType);
            Register(registry, dispatcher, Z6aToolSchemas.ReloadFamily, (ui, a) => HandleReloadFamily(ui, a, getConfiguredFamilyFolders));
            Register(registry, dispatcher, Z6aToolSchemas.PurgeUnusedFamilyTypes, HandlePurgeUnusedFamilyTypes);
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
        // 1. find_family_files (ReadOnly)
        // =====================================================================
        private static ToolResult HandleFindFamilyFiles(
            UIApplication uiApp,
            JObject args,
            Func<List<string>> getConfiguredFamilyFolders)
        {
            string cursor = args?["cursor"]?.Value<string>();
            if (!Pagination.TryParseCursor(cursor, out int offset))
                return ToolResult.Error("INVALID_PARAMS", $"Invalid cursor '{cursor}'.", "Pass previous nextCursor or omit.");

            int limit = args?["limit"]?.Value<int?>() ?? Pagination.DefaultLimit;
            string nameContains = args?["nameContains"]?.Value<string>();
            string categoryGuess = args?["categoryGuess"]?.Value<string>();

            List<string> roots = CollectFamilySearchRoots(uiApp, getConfiguredFamilyFolders);
            FamilySearchResult search = FamilyLogic.SearchFamilyFiles(roots, nameContains, categoryGuess);

            var items = search.Matches.Select(m => new JObject
            {
                ["path"] = m.Path,
                ["fileName"] = m.FileName,
                ["familyName"] = m.FamilyName,
                ["folder"] = m.FolderHint,
                ["sizeBytes"] = m.SizeBytes,
                ["modifiedUtc"] = m.ModifiedUtc
            }).ToList();

            PagedResult<JObject> page = Pagination.Paginate(items, offset, limit, ResultSizer.DefaultMaxBytes);
            var warnings = new List<string>();
            if (search.Partial && !string.IsNullOrEmpty(search.PartialReason))
                warnings.Add(search.PartialReason);
            if (page.TruncatedBySize)
                warnings.Add($"Page trimmed to {page.Returned} file(s) to stay within the 16 KB cap.");

            var data = new JObject
            {
                ["total"] = page.Total,
                ["returned"] = page.Returned,
                ["offset"] = page.Offset,
                ["hasMore"] = page.HasMore,
                ["nextCursor"] = page.NextCursor,
                ["partial"] = search.Partial,
                ["filesScanned"] = search.FilesScanned,
                ["rootsSearched"] = new JArray(search.RootsSearched),
                ["files"] = new JArray(page.Items)
            };

            return ToolResult.Ok(
                $"Found {page.Total} .rfa file(s) across {search.RootsSearched.Count} root(s) (scanned {search.FilesScanned}); returning {page.Returned}.",
                data,
                warnings);
        }

        // =====================================================================
        // 2. load_family (Model)
        // =====================================================================
        private static ToolResult HandleLoadFamily(
            UIApplication uiApp,
            JObject args,
            Func<List<string>> getConfiguredFamilyFolders)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            string rawPath = args?["path"]?.Value<string>()?.Trim();
            string searchName = args?["name"]?.Value<string>()?.Trim();
            string categoryGuess = args?["categoryGuess"]?.Value<string>()?.Trim();
            string overwriteStr = args?["overwrite_existing"]?.Value<string>() ?? "none";
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            if (!FamilyLogic.TryParseOverwriteMode(overwriteStr, out FamilyOverwriteMode overwriteMode, out string owErr))
                return ToolResult.Error("INVALID_PARAMS", owErr, "Use 'none', 'types_only', or 'types_and_parameters'.");

            List<string> configuredFolders = getConfiguredFamilyFolders?.Invoke() ?? new List<string>();
            string resolvedPath;

            if (!string.IsNullOrEmpty(rawPath))
            {
                if (!FamilyLogic.TryValidateFamilyPath(rawPath, configuredFolders, out resolvedPath, out string pErr, out string pFix))
                    return ToolResult.Error("INVALID_PATH", pErr, pFix);
            }
            else if (!string.IsNullOrEmpty(searchName))
            {
                List<string> roots = CollectFamilySearchRoots(uiApp, getConfiguredFamilyFolders);
                FamilySearchResult search = FamilyLogic.SearchFamilyFiles(roots, searchName, categoryGuess);

                // Prefer exact family-name match before substring matches.
                var exact = search.Matches.Where(m => m.FamilyName.Equals(searchName, StringComparison.OrdinalIgnoreCase)).ToList();
                var pool = exact.Count > 0 ? exact : search.Matches;

                if (pool.Count == 0)
                {
                    return ToolResult.Error(
                        "FAMILY_FILE_NOT_FOUND",
                        $"No .rfa file matching '{searchName}' was found in Revit library paths or configured Family folders.",
                        "Add the folder containing your .rfa files in ZG MCP -> Family folders, or pass an explicit absolute 'path'.");
                }

                if (pool.Count > 1)
                {
                    string list = string.Join("; ", pool.Take(8).Select(m => m.Path));
                    return ToolResult.Error(
                        "AMBIGUOUS_FAMILY",
                        $"Multiple .rfa files match '{searchName}' ({pool.Count} found).",
                        $"Pass the exact 'path' from: {list}");
                }

                resolvedPath = pool[0].Path;
            }
            else
            {
                return ToolResult.Error("INVALID_PARAMS", "Provide either 'path' (absolute .rfa) or 'name' to search.", "Example: {\"name\":\"Single-Flush\"} or {\"path\":\"C:\\...\\Single-Flush.rfa\"}.");
            }

            List<string> requestedTypes = new List<string>();
            if (args?["types"] is JArray typesArr)
            {
                foreach (JToken t in typesArr)
                {
                    string tn = t.Value<string>()?.Trim();
                    if (!string.IsNullOrEmpty(tn)) requestedTypes.Add(tn);
                }
            }

            return LoadFamilyFromPath(doc, uiApp.Application.VersionNumber, resolvedPath, overwriteMode, requestedTypes, dryRun, isReload: false);
        }

        // =====================================================================
        // 3. list_loaded_families (ReadOnly, paginated)
        // =====================================================================
        private static ToolResult HandleListLoadedFamilies(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            string cursor = args?["cursor"]?.Value<string>();
            if (!Pagination.TryParseCursor(cursor, out int offset))
                return ToolResult.Error("INVALID_PARAMS", $"Invalid cursor '{cursor}'.", "Pass previous nextCursor or omit.");

            int limit = args?["limit"]?.Value<int?>() ?? Pagination.DefaultLimit;
            string catFilter = args?["category"]?.Value<string>()?.Trim();
            string nameContains = args?["nameContains"]?.Value<string>()?.Trim();
            bool? inPlaceFilter = args?["inPlace"]?.Value<bool?>();

            ElementId filterCatId = ElementId.InvalidElementId;
            if (!string.IsNullOrEmpty(catFilter) && Z0Tools.TryResolveCategoryId(doc, catFilter, out ElementId cid))
                filterCatId = cid;

            // Single pass counting placed FamilyInstances per FamilySymbol id.
            var symbolCounts = new Dictionary<long, int>();
            foreach (FamilyInstance fi in new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>())
            {
                long sid = RevitCompat.GetIdValue(fi.GetTypeId());
                symbolCounts[sid] = symbolCounts.TryGetValue(sid, out int c) ? c + 1 : 1;
            }

            var families = new FilteredElementCollector(doc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .Where(f => f != null)
                .OrderBy(f => f.FamilyCategory?.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase);

            var items = new List<JObject>();
            foreach (Family fam in families)
            {
                if (inPlaceFilter.HasValue && fam.IsInPlace != inPlaceFilter.Value)
                    continue;

                if (!string.IsNullOrEmpty(nameContains) && fam.Name.IndexOf(nameContains, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                if (!string.IsNullOrEmpty(catFilter))
                {
                    if (RevitCompat.IsValidId(filterCatId))
                    {
                        if (fam.FamilyCategory == null || RevitCompat.GetIdValue(fam.FamilyCategory.Id) != RevitCompat.GetIdValue(filterCatId))
                            continue;
                    }
                    else if (fam.FamilyCategory == null || fam.FamilyCategory.Name.IndexOf(catFilter, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }
                }

                var typesArr = new JArray();
                int totalInstances = 0;
                foreach (ElementId symId in fam.GetFamilySymbolIds())
                {
                    if (!(doc.GetElement(symId) is FamilySymbol sym)) continue;
                    long sid = RevitCompat.GetIdValue(symId);
                    int cnt = symbolCounts.TryGetValue(sid, out int c) ? c : 0;
                    totalInstances += cnt;
                    typesArr.Add(new JObject
                    {
                        ["id"] = sid,
                        ["name"] = sym.Name,
                        ["instanceCount"] = cnt
                    });
                }

                items.Add(new JObject
                {
                    ["id"] = RevitCompat.GetIdValue(fam.Id),
                    ["name"] = fam.Name,
                    ["category"] = fam.FamilyCategory?.Name,
                    ["isInPlace"] = fam.IsInPlace,
                    ["placementType"] = fam.FamilyPlacementType.ToString(),
                    ["totalInstances"] = totalInstances,
                    ["types"] = typesArr
                });
            }

            PagedResult<JObject> page = Pagination.Paginate(items, offset, limit, ResultSizer.DefaultMaxBytes);
            return ToolResult.Ok(
                $"Found {page.Total} loaded family(ies); returning {page.Returned} (offset {page.Offset}).",
                new JObject
                {
                    ["total"] = page.Total,
                    ["returned"] = page.Returned,
                    ["offset"] = page.Offset,
                    ["hasMore"] = page.HasMore,
                    ["nextCursor"] = page.NextCursor,
                    ["families"] = new JArray(page.Items)
                });
        }

        // =====================================================================
        // 4. place_family_instance (Model)
        // =====================================================================
        private static ToolResult HandlePlaceFamilyInstance(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            FamilySymbol symbol = RevitModellingHelpers.ResolveElementType<FamilySymbol>(
                doc, args?["typeId"]?.Value<long?>(), args?["type"]?.Value<string>(), null, out ToolResult symErr);
            if (symbol == null) return symErr;

            FamilyPlacementKind kind = MapPlacementType(symbol.Family.FamilyPlacementType);

            bool hasPoint = RevitModellingHelpers.TryParseVec3Mm(args?["pointMm"], out Vec3Mm ptMm);
            Vec3Mm endMm = default;
            bool hasLine = RevitModellingHelpers.TryParseVec3Mm(args?["startMm"], out Vec3Mm startMm) &&
                           RevitModellingHelpers.TryParseVec3Mm(args?["endMm"], out endMm);
            long? hostIdVal = args?["hostId"]?.Value<long?>();
            bool hasHost = hostIdVal.HasValue;

            if (!FamilyLogic.ValidatePlacementInputs(kind, hasPoint, hasHost, hasLine, out string strategy, out string pErr, out string pFix))
            {
                return ToolResult.Error("WRONG_PLACEMENT_MODE", pErr, pFix);
            }

            Element hostEl = null;
            if (hasHost)
            {
                hostEl = doc.GetElement(RevitCompat.CreateElementId(hostIdVal.Value));
                if (hostEl == null)
                    return ToolResult.Error("NOT_FOUND", $"Host element {hostIdVal.Value} not found.", "Verify hostId with find_elements.");
                if (!RevitModellingHelpers.CheckWorksharingEditable(doc, new[] { hostEl.Id }, out ToolResult wsErr))
                    return wsErr;
            }

            Level level = RevitModellingHelpers.ResolveLevel(doc, args?["levelId"]?.Value<long?>(), args?["level"]?.Value<string>(), out ToolResult lvlErr);
            if (level == null && kind != FamilyPlacementKind.ViewBased && kind != FamilyPlacementKind.CurveBasedDetail)
                return lvlErr;

            Level topLevel = !string.IsNullOrWhiteSpace(args?["topLevel"]?.Value<string>())
                ? RevitModellingHelpers.ResolveLevel(doc, null, args?["topLevel"]?.Value<string>(), out ToolResult topErr)
                : null;
            if (!string.IsNullOrWhiteSpace(args?["topLevel"]?.Value<string>()) && topLevel == null)
                return RevitModellingHelpers.ResolveLevel(doc, null, args?["topLevel"]?.Value<string>(), out ToolResult tErr2) == null ? tErr2 : null;

            double? elevOffsetMm = args?["elevationOffsetMm"]?.Value<double?>();
            double rotDeg = args?["rotationDeg"]?.Value<double?>() ?? 0.0;
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            View targetView = null;
            if (kind == FamilyPlacementKind.ViewBased || kind == FamilyPlacementKind.CurveBasedDetail)
            {
                long? vid = args?["viewId"]?.Value<long?>();
                if (vid.HasValue)
                {
                    targetView = doc.GetElement(RevitCompat.CreateElementId(vid.Value)) as View;
                    if (targetView == null)
                        return ToolResult.Error("VIEW_NOT_FOUND", $"View id {vid.Value} not found in '{doc.Title}'.", "Call list_views to get valid view ids.");
                }
                else
                {
                    View activeView = uiApp.ActiveUIDocument?.ActiveView;
                    targetView = (activeView != null && activeView.Document != null && activeView.Document.Equals(doc))
                        ? activeView
                        : null;
                    if (targetView == null)
                        return ToolResult.Error("NO_ACTIVE_VIEW", $"{kind} placement requires an active view belonging to '{doc.Title}' or explicit 'viewId'.", "Open a view in that document or pass viewId.");
                }
            }

            return RevitTransactionHelper.RunWrite(doc, $"ZG: place '{symbol.Name}'", dryRun, warnings =>
            {
                if (!symbol.IsActive)
                {
                    symbol.Activate();
                    doc.Regenerate();
                }

                FamilyInstance inst = null;
                XYZ placedPtFt = hasPoint ? RevitModellingHelpers.ToXyzFeet(ptMm) : XYZ.Zero;

                if (elevOffsetMm.HasValue && level != null && hasPoint)
                {
                    placedPtFt = new XYZ(placedPtFt.X, placedPtFt.Y, level.Elevation + UnitConverter.MmToFeet(elevOffsetMm.Value));
                }

                switch (kind)
                {
                    case FamilyPlacementKind.OneLevelBased:
                    case FamilyPlacementKind.TwoLevelsBased:
                        inst = doc.Create.NewFamilyInstance(placedPtFt, symbol, level, StructuralType.NonStructural);
                        if (elevOffsetMm.HasValue)
                        {
                            Parameter ep = inst.get_Parameter(BuiltInParameter.INSTANCE_ELEVATION_PARAM)
                                ?? inst.get_Parameter(BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM);
                            if (ep != null && !ep.IsReadOnly) ep.Set(UnitConverter.MmToFeet(elevOffsetMm.Value));
                        }
                        if (topLevel != null)
                        {
                            Parameter tp = inst.get_Parameter(BuiltInParameter.FAMILY_TOP_LEVEL_PARAM);
                            if (tp != null && !tp.IsReadOnly) tp.Set(topLevel.Id);
                        }
                        break;

                    case FamilyPlacementKind.OneLevelBasedHosted:
                        if (hostEl is Wall hostWall && hostWall.Location is LocationCurve wlc && wlc.Curve != null)
                        {
                            IntersectionResult proj = wlc.Curve.Project(placedPtFt);
                            if (proj != null) placedPtFt = proj.XYZPoint;
                        }
                        inst = doc.Create.NewFamilyInstance(placedPtFt, symbol, hostEl, level, StructuralType.NonStructural);
                        break;

                    case FamilyPlacementKind.WorkPlaneBased:
                        if (hostEl != null)
                        {
                            if (!TryFindNearestFaceReference(hostEl, placedPtFt, out Reference faceRef, out XYZ projectedPt, out XYZ refDir))
                            {
                                return ToolResult.Error(
                                    "NO_HOST_FACE",
                                    $"Could not find a planar host face on element {hostIdVal.Value} near pointMm.",
                                    "Pick a solid host element (Wall, Floor, Ceiling) or omit hostId to place on the level work plane.");
                            }
                            inst = doc.Create.NewFamilyInstance(faceRef, projectedPt, refDir, symbol);
                            placedPtFt = projectedPt;
                        }
                        else
                        {
                            inst = doc.Create.NewFamilyInstance(placedPtFt, symbol, level, StructuralType.NonStructural);
                            if (elevOffsetMm.HasValue)
                            {
                                Parameter ep = inst.get_Parameter(BuiltInParameter.INSTANCE_ELEVATION_PARAM)
                                    ?? inst.get_Parameter(BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM);
                                if (ep != null && !ep.IsReadOnly) ep.Set(UnitConverter.MmToFeet(elevOffsetMm.Value));
                            }
                        }
                        break;

                    case FamilyPlacementKind.CurveBased:
                    case FamilyPlacementKind.CurveBasedDetail:
                        XYZ sFt = RevitModellingHelpers.ToXyzFeet(startMm);
                        XYZ eFt = RevitModellingHelpers.ToXyzFeet(endMm);
                        if (sFt.DistanceTo(eFt) < UnitConverter.MmToFeet(ModellingMath.MinEdgeLengthMm))
                            return ToolResult.Error("INVALID_GEOMETRY", "Line-based placement startMm and endMm are too close (< 1.2 mm).", "Provide distinct endpoints.");
                        Line curve = Line.CreateBound(sFt, eFt);
                        inst = kind == FamilyPlacementKind.CurveBasedDetail
                            ? doc.Create.NewFamilyInstance(curve, symbol, targetView)
                            : doc.Create.NewFamilyInstance(curve, symbol, level, StructuralType.NonStructural);
                        break;

                    case FamilyPlacementKind.ViewBased:
                        inst = doc.Create.NewFamilyInstance(placedPtFt, symbol, targetView);
                        break;
                }

                if (inst == null)
                    return ToolResult.Error("PLACE_FAILED", $"Revit failed to place '{RevitModellingHelpers.FormatTypeLabel(symbol)}'.", "Verify host, level, and coordinates.");

                if (Math.Abs(rotDeg) > 1e-6 && kind != FamilyPlacementKind.CurveBased && kind != FamilyPlacementKind.CurveBasedDetail)
                {
                    Line axis = Line.CreateBound(placedPtFt, placedPtFt + XYZ.BasisZ);
                    ElementTransformUtils.RotateElement(doc, inst.Id, axis, UnitConverter.DegreesToRadians(rotDeg));
                }

                long iid = RevitCompat.GetIdValue(inst.Id);
                return ToolResult.Ok(
                    $"Placed '{RevitModellingHelpers.FormatTypeLabel(symbol)}' (id {iid}) via {kind} ({strategy}).",
                    new JObject
                    {
                        ["ids"] = new JArray(iid),
                        ["id"] = iid,
                        ["type"] = RevitModellingHelpers.FormatTypeLabel(symbol),
                        ["placementType"] = kind.ToString(),
                        ["overloadUsed"] = strategy,
                        ["category"] = inst.Category?.Name
                    },
                    warnings);
            });
        }

        // =====================================================================
        // 5. duplicate_family_type (Model)
        // =====================================================================
        private static ToolResult HandleDuplicateFamilyType(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            string newTypeName = args?["newTypeName"]?.Value<string>()?.Trim();
            if (string.IsNullOrEmpty(newTypeName))
                return ToolResult.Error("INVALID_PARAMS", "'newTypeName' is required.", "Pass a unique new type name.");

            ElementType source = RevitModellingHelpers.ResolveElementType<ElementType>(
                doc, args?["sourceTypeId"]?.Value<long?>(), args?["sourceType"]?.Value<string>(), null, out ToolResult stErr);
            if (source == null) return stErr;

            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;
            JObject paramUpdates = args?["parameters"] as JObject;

            return RevitTransactionHelper.RunWrite(doc, $"ZG: duplicate type '{source.Name}' -> '{newTypeName}'", dryRun, warnings =>
            {
                ElementType dup = source.Duplicate(newTypeName);
                var paramErrors = new JArray();
                int updatedCount = 0;

                if (paramUpdates != null)
                {
                    foreach (JProperty prop in paramUpdates.Properties())
                    {
                        Parameter p = Z2ModifyTools.FindParameter(dup, prop.Name);
                        if (p == null)
                        {
                            paramErrors.Add(new JObject { ["name"] = prop.Name, ["code"] = "PARAMETER_NOT_FOUND", ["message"] = $"Parameter '{prop.Name}' not found on duplicated type." });
                            continue;
                        }
                        if (p.IsReadOnly)
                        {
                            paramErrors.Add(new JObject { ["name"] = prop.Name, ["code"] = "READ_ONLY", ["message"] = $"Parameter '{prop.Name}' is read-only." });
                            continue;
                        }
                        if (!Z2ModifyTools.TrySetParameterValue(p, prop.Value, out string setErr))
                        {
                            paramErrors.Add(new JObject { ["name"] = prop.Name, ["code"] = "INVALID_VALUE", ["message"] = setErr });
                            continue;
                        }
                        updatedCount++;
                    }
                }

                if (paramErrors.Count > 0)
                    warnings.Add($"{paramErrors.Count} parameter(s) could not be set on duplicated type (see data.parameterErrors).");

                long newId = RevitCompat.GetIdValue(dup.Id);
                return ToolResult.Ok(
                    $"Duplicated '{RevitModellingHelpers.FormatTypeLabel(source)}' -> '{RevitModellingHelpers.FormatTypeLabel(dup)}' (id {newId}, {updatedCount} param(s) updated).",
                    new JObject
                    {
                        ["ids"] = new JArray(newId),
                        ["id"] = newId,
                        ["name"] = dup.Name,
                        ["family"] = dup.FamilyName,
                        ["updatedParameters"] = updatedCount,
                        ["parameterErrors"] = paramErrors
                    },
                    warnings);
            });
        }

        // =====================================================================
        // 6. reload_family (Model)
        // =====================================================================
        private static ToolResult HandleReloadFamily(
            UIApplication uiApp,
            JObject args,
            Func<List<string>> getConfiguredFamilyFolders)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            long? famId = args?["familyId"]?.Value<long?>();
            string famName = args?["familyName"]?.Value<string>()?.Trim();
            Family loaded = ResolveLoadedFamily(doc, famId, famName, out ToolResult fErr);
            if (loaded == null) return fErr;

            string overwriteStr = args?["overwrite_existing"]?.Value<string>() ?? "types_only";
            if (!FamilyLogic.TryParseOverwriteMode(overwriteStr, out FamilyOverwriteMode mode, out string owErr) || mode == FamilyOverwriteMode.None)
                return ToolResult.Error("INVALID_PARAMS", owErr ?? "reload_family requires overwrite_existing 'types_only' or 'types_and_parameters'.", "Pass types_only or types_and_parameters.");

            List<string> configured = getConfiguredFamilyFolders?.Invoke() ?? new List<string>();
            string rawPath = args?["path"]?.Value<string>()?.Trim();
            string resolvedPath;

            if (!string.IsNullOrEmpty(rawPath))
            {
                if (!FamilyLogic.TryValidateFamilyPath(rawPath, configured, out resolvedPath, out string pErr, out string pFix))
                    return ToolResult.Error("INVALID_PATH", pErr, pFix);
            }
            else
            {
                List<string> roots = CollectFamilySearchRoots(uiApp, getConfiguredFamilyFolders);
                FamilySearchResult search = FamilyLogic.SearchFamilyFiles(roots, loaded.Name);
                var exact = search.Matches.Where(m => m.FamilyName.Equals(loaded.Name, StringComparison.OrdinalIgnoreCase)).ToList();
                if (exact.Count == 0)
                    return ToolResult.Error("FAMILY_FILE_NOT_FOUND", $"Could not locate '{loaded.Name}.rfa' in library paths.", "Pass explicit 'path' to reload from.");
                if (exact.Count > 1)
                    return ToolResult.Error("AMBIGUOUS_FAMILY", $"Multiple '{loaded.Name}.rfa' files found.", "Pass explicit 'path' from: " + string.Join("; ", exact.Take(6).Select(m => m.Path)));
                resolvedPath = exact[0].Path;
            }

            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;
            return LoadFamilyFromPath(doc, uiApp.Application.VersionNumber, resolvedPath, mode, new List<string>(), dryRun, isReload: true);
        }

        // =====================================================================
        // 7. purge_unused_family_types (Full, dry_run defaults to TRUE)
        // =====================================================================
        private static ToolResult HandlePurgeUnusedFamilyTypes(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            // Default dry_run is TRUE for destructive purge!
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? true;
            string catFilter = args?["category"]?.Value<string>()?.Trim();
            string famFilter = args?["familyName"]?.Value<string>()?.Trim();

            // Collect every used type id across ALL elements in the document (tags, annotations,
            // detail items, nested sub-components, instance ElementId parameters, and ElementType references).
            var instanceTypeIds = new List<long>();
            var instanceSubComponentTypeIds = new List<long>();
            var instanceParamElementIds = new List<long>();
            var typeParamElementIds = new List<long>();
            var routingPartIds = new List<long>();

            foreach (Element el in new FilteredElementCollector(doc).WhereElementIsNotElementType())
            {
                if (el == null) continue;
                ElementId tid = el.GetTypeId();
                if (RevitCompat.IsValidId(tid))
                    instanceTypeIds.Add(RevitCompat.GetIdValue(tid));

                if (el is FamilyInstance fi)
                {
                    foreach (ElementId subId in fi.GetSubComponentIds())
                    {
                        Element sub = doc.GetElement(subId);
                        if (sub != null && RevitCompat.IsValidId(sub.GetTypeId()))
                            instanceSubComponentTypeIds.Add(RevitCompat.GetIdValue(sub.GetTypeId()));
                    }
                }

                try
                {
                    foreach (Parameter p in el.Parameters)
                    {
                        if (p == null || p.StorageType != StorageType.ElementId) continue;
                        ElementId refId = p.AsElementId();
                        if (RevitCompat.IsValidId(refId))
                            instanceParamElementIds.Add(RevitCompat.GetIdValue(refId));
                    }
                }
                catch
                {
                    // Skip elements whose parameter collection is not accessible.
                }
            }

            foreach (ElementType et in new FilteredElementCollector(doc).WhereElementIsElementType().Cast<ElementType>())
            {
                if (et == null) continue;
                foreach (Parameter p in et.Parameters)
                {
                    if (p == null || p.StorageType != StorageType.ElementId) continue;
                    ElementId refId = p.AsElementId();
                    if (RevitCompat.IsValidId(refId))
                        typeParamElementIds.Add(RevitCompat.GetIdValue(refId));
                }

                if (et is MEPCurveType mct && mct.RoutingPreferenceManager != null)
                {
                    foreach (RoutingPreferenceRuleGroupType grp in Enum.GetValues(typeof(RoutingPreferenceRuleGroupType)))
                    {
                        int count;
                        try { count = mct.RoutingPreferenceManager.GetNumberOfRules(grp); }
                        catch { continue; }
                        for (int i = 0; i < count; i++)
                        {
                            RoutingPreferenceRule rule = mct.RoutingPreferenceManager.GetRule(grp, i);
                            if (rule != null && RevitCompat.IsValidId(rule.MEPPartId))
                                routingPartIds.Add(RevitCompat.GetIdValue(rule.MEPPartId));
                        }
                    }
                }
            }

            HashSet<long> usedTypeIds = PurgeSafetyHelper.CollectUsedTypeIds(
                instanceTypeIds,
                instanceSubComponentTypeIds,
                instanceParamElementIds,
                typeParamElementIds,
                routingPartIds);

            var unused = new List<FamilySymbol>();
            foreach (FamilySymbol sym in new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>())
            {
                if (sym == null || sym.Family == null || sym.Family.IsInPlace) continue;
                if (usedTypeIds.Contains(RevitCompat.GetIdValue(sym.Id))) continue;

                if (!string.IsNullOrEmpty(catFilter) &&
                    (sym.Category == null || sym.Category.Name.IndexOf(catFilter, StringComparison.OrdinalIgnoreCase) < 0))
                    continue;

                if (!string.IsNullOrEmpty(famFilter) &&
                    sym.FamilyName.IndexOf(famFilter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                unused.Add(sym);
            }

            if (unused.Count == 0)
            {
                return ToolResult.Ok("No unused loadable family types matched the filter.", new JObject
                {
                    ["document"] = doc.Title,
                    ["dryRun"] = dryRun,
                    ["purgedCount"] = 0,
                    ["ids"] = new JArray(),
                    ["types"] = new JArray()
                });
            }

            if (!RevitModellingHelpers.CheckBatchLimit(unused.Count, "unused family types", out ToolResult batchErr))
                return batchErr;

            List<ElementId> targetIds = unused.Select(s => s.Id).ToList();
            if (!RevitModellingHelpers.CheckWorksharingEditable(doc, targetIds, out ToolResult wsErr))
                return wsErr;

            var targetTypeIds = new HashSet<long>(unused.Select(s => RevitCompat.GetIdValue(s.Id)));
            var targetFamilyIds = new HashSet<long>(unused.Where(s => s.Family != null).Select(s => RevitCompat.GetIdValue(s.Family.Id)));

            // Snapshot dependent element metadata BEFORE Delete so we can detect any unexpected cascade and roll back.
            var preDeleteMeta = new Dictionary<long, (bool IsAllowedSub, string Label)>();
            foreach (FamilySymbol sym in unused)
            {
                CaptureDependents(doc, sym, targetTypeIds, targetFamilyIds, preDeleteMeta);
                if (sym.Family != null)
                    CaptureDependents(doc, sym.Family, targetTypeIds, targetFamilyIds, preDeleteMeta);
            }

            var summaryList = new JArray(unused.Select(s => new JObject
            {
                ["id"] = RevitCompat.GetIdValue(s.Id),
                ["category"] = s.Category?.Name,
                ["type"] = RevitModellingHelpers.FormatTypeLabel(s)
            }));

            return RevitTransactionHelper.RunWrite(doc, $"ZG: purge {unused.Count} unused family type(s)", dryRun, warnings =>
            {
                ICollection<ElementId> deleted = doc.Delete(targetIds);
                var deletedInfos = new List<PurgeDeletedElementInfo>(deleted.Count);
                foreach (ElementId delId in deleted)
                {
                    long raw = RevitCompat.GetIdValue(delId);
                    bool isTargetType = targetTypeIds.Contains(raw);
                    bool isTargetFamily = targetFamilyIds.Contains(raw);
                    bool isAllowedSub = false;
                    string label = null;
                    if (!isTargetType && !isTargetFamily && preDeleteMeta.TryGetValue(raw, out var meta))
                    {
                        isAllowedSub = meta.IsAllowedSub;
                        label = meta.Label;
                    }
                    deletedInfos.Add(new PurgeDeletedElementInfo(raw, isTargetType, isTargetFamily, isAllowedSub, label));
                }

                List<PurgeDeletedElementInfo> unexpected = PurgeSafetyHelper.FindUnexpectedDeletions(deletedInfos);
                if (unexpected.Count > 0)
                {
                    // Returning an error causes RevitTransactionHelper.RunWrite to roll back the transaction.
                    return PurgeSafetyHelper.BuildInUseError(unexpected);
                }

                var deletedIds = new JArray(deleted.Select(RevitCompat.GetIdValue));

                string msg = dryRun
                    ? $"Would purge {unused.Count} unused family type(s) ({deleted.Count} total elements removed). Pass dry_run:false to commit."
                    : $"Purged {unused.Count} unused family type(s) ({deleted.Count} total elements removed).";

                return ToolResult.Ok(
                    msg,
                    new JObject
                    {
                        ["ids"] = deletedIds,
                        ["purgedCount"] = unused.Count,
                        ["totalDeletedCount"] = deleted.Count,
                        ["types"] = summaryList
                    },
                    warnings);
            });
        }

        private static void CaptureDependents(
            Document doc,
            Element owner,
            HashSet<long> targetTypeIds,
            HashSet<long> targetFamilyIds,
            Dictionary<long, (bool IsAllowedSub, string Label)> meta)
        {
            IList<ElementId> depIds;
            try { depIds = owner.GetDependentElements(null); }
            catch { return; }

            if (depIds == null) return;
            foreach (ElementId depId in depIds)
            {
                long raw = RevitCompat.GetIdValue(depId);
                if (targetTypeIds.Contains(raw) || targetFamilyIds.Contains(raw) || meta.ContainsKey(raw))
                    continue;

                Element dep = doc.GetElement(depId);
                if (dep == null) continue;

                bool isAllowedInternalSub =
                    !(dep is FamilyInstance) &&
                    !(dep is IndependentTag) &&
                    !(dep is SpatialElementTag) &&
                    !(dep is ElementType) &&
                    !(dep is Family) &&
                    !(dep is View) &&
                    dep.Category == null &&
                    !RevitCompat.IsValidId(dep.OwnerViewId);

                string label = dep.Category != null
                    ? $"{dep.Category.Name}: {dep.Name}"
                    : (!string.IsNullOrWhiteSpace(dep.Name) ? dep.Name : dep.GetType().Name);
                meta[raw] = (isAllowedInternalSub, label);
            }
        }

        // =====================================================================
        // Helpers
        // =====================================================================
        private static ToolResult LoadFamilyFromPath(
            Document doc,
            string runningRevitVersion,
            string resolvedPath,
            FamilyOverwriteMode overwriteMode,
            List<string> requestedTypes,
            bool dryRun,
            bool isReload)
        {
            string familyName = Path.GetFileNameWithoutExtension(resolvedPath);

            // Guard 1: refuse if active document is a family doc of the same family.
            if (doc.IsFamilyDocument && doc.Title.Equals(familyName, StringComparison.OrdinalIgnoreCase))
            {
                return ToolResult.Error(
                    "SAME_FAMILY_DOCUMENT",
                    $"Cannot load '{familyName}.rfa' into its own family document.",
                    "Open a target Revit project document before loading this family.");
            }

            // Guard 2: refuse .rfa saved in a newer Revit version.
            try
            {
                BasicFileInfo bfi = BasicFileInfo.Extract(resolvedPath);
                if (bfi != null && FamilyLogic.IsFileNewerThanRevit(bfi.Format, runningRevitVersion, out int fileYear, out int runYear))
                {
                    return ToolResult.Error(
                        "NEWER_REVIT_VERSION",
                        $"Family '{familyName}.rfa' was saved in Revit {fileYear}, which is newer than running Revit {runYear}.",
                        $"Open a Revit {fileYear} (or older-saved) copy of this family.");
                }
            }
            catch
            {
                // Non-fatal if BasicFileInfo fails on unusual files; Revit will validate during load.
            }

            // Guard 3: already loaded + overwrite_existing == none -> ok (no-op).
            Family existing = new FilteredElementCollector(doc)
                .OfClass(typeof(Family))
                .Cast<Family>()
                .FirstOrDefault(f => f != null && f.Name.Equals(familyName, StringComparison.OrdinalIgnoreCase));

            if (existing != null && overwriteMode == FamilyOverwriteMode.None && requestedTypes.Count == 0)
            {
                return ToolResult.Ok(
                    $"Family '{existing.Name}' is already loaded (overwrite_existing='none', no changes made).",
                    BuildLoadedFamilyPayload(doc, existing, alreadyLoaded: true));
            }

            // Optional type-catalog validation when .txt exists next to .rfa and types subset is requested.
            string catalogTxtPath = Path.ChangeExtension(resolvedPath, ".txt");
            bool hasCatalog = File.Exists(catalogTxtPath);
            if (requestedTypes.Count > 0 && hasCatalog)
            {
                string txt = File.ReadAllText(catalogTxtPath, Encoding.UTF8);
                if (FamilyLogic.TryParseTypeCatalog(txt, out FamilyTypeCatalog catalog, out _))
                {
                    foreach (string req in requestedTypes)
                    {
                        if (!catalog.Rows.ContainsKey(req))
                        {
                            List<string> closest = ModellingMath.FindClosestNames(req, catalog.TypeNames, 8);
                            return ToolResult.Error(
                                "CATALOG_TYPE_NOT_FOUND",
                                $"Type '{req}' not found in type catalog '{Path.GetFileName(catalogTxtPath)}'.",
                                $"Available catalog types: {string.Join(", ", closest)}.");
                        }
                    }
                }
            }

            var loadOpts = new ZgFamilyLoadOptions(overwriteMode);
            string txName = isReload ? $"ZG: reload family '{familyName}'" : $"ZG: load family '{familyName}'";

            return RevitTransactionHelper.RunWrite(doc, txName, dryRun, warnings =>
            {
                Family loadedFam = null;

                if (requestedTypes.Count > 0)
                {
                    var loadedSymbols = new List<FamilySymbol>();
                    foreach (string typeName in requestedTypes)
                    {
                        bool symOk = doc.LoadFamilySymbol(resolvedPath, typeName, loadOpts, out FamilySymbol sym);
                        if (!symOk || sym == null)
                        {
                            return ToolResult.Error(
                                "LOAD_SYMBOL_FAILED",
                                $"Failed to load type '{typeName}' from '{resolvedPath}'.",
                                "Verify the exact type name in the family or its .txt type catalog.");
                        }
                        loadedSymbols.Add(sym);
                        if (loadedFam == null) loadedFam = sym.Family;
                    }
                }
                else
                {
                    bool ok = doc.LoadFamily(resolvedPath, loadOpts, out loadedFam);
                    if (!ok && loadedFam == null)
                    {
                        // Revit returns false when family was already loaded identically; check if present.
                        loadedFam = new FilteredElementCollector(doc)
                            .OfClass(typeof(Family))
                            .Cast<Family>()
                            .FirstOrDefault(f => f != null && f.Name.Equals(familyName, StringComparison.OrdinalIgnoreCase));

                        if (loadedFam == null)
                        {
                            return ToolResult.Error(
                                "LOAD_FAMILY_FAILED",
                                $"Revit could not load family '{resolvedPath}'.",
                                "Check that the .rfa file is valid and compatible with this Revit version.");
                        }
                    }
                }

                JObject payload = BuildLoadedFamilyPayload(doc, loadedFam, alreadyLoaded: false);
                payload["path"] = resolvedPath;
                return ToolResult.Ok(
                    $"{(isReload ? "Reloaded" : "Loaded")} family '{loadedFam.Name}' ({loadedFam.FamilyCategory?.Name}) with {loadedFam.GetFamilySymbolIds().Count} type(s).",
                    payload,
                    warnings);
            });
        }

        private static JObject BuildLoadedFamilyPayload(Document doc, Family fam, bool alreadyLoaded)
        {
            var types = new JArray();
            var ids = new JArray();
            foreach (ElementId sid in fam.GetFamilySymbolIds())
            {
                if (!(doc.GetElement(sid) is FamilySymbol sym)) continue;
                long idVal = RevitCompat.GetIdValue(sid);
                ids.Add(idVal);
                types.Add(new JObject { ["id"] = idVal, ["name"] = sym.Name });
            }

            return new JObject
            {
                ["document"] = doc.Title,
                ["familyId"] = RevitCompat.GetIdValue(fam.Id),
                ["name"] = fam.Name,
                ["category"] = fam.FamilyCategory?.Name,
                ["alreadyLoaded"] = alreadyLoaded,
                ["typeIds"] = ids,
                ["types"] = types
            };
        }

        private static List<string> CollectFamilySearchRoots(UIApplication uiApp, Func<List<string>> getConfiguredFamilyFolders)
        {
            var roots = new List<string>();
            try
            {
                IDictionary<string, string> libPaths = uiApp.Application.GetLibraryPaths();
                if (libPaths != null)
                    roots.AddRange(libPaths.Values.Where(v => !string.IsNullOrWhiteSpace(v)));
            }
            catch { }

            string ver = uiApp.Application.VersionNumber;
            if (!string.IsNullOrWhiteSpace(ver))
            {
                string progData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                if (!string.IsNullOrEmpty(progData))
                {
                    roots.Add(Path.Combine(progData, "Autodesk", $"RVT {ver}", "Libraries"));
                    roots.Add(Path.Combine(progData, "Autodesk", $"RVT {ver}", "Family Templates"));
                }
            }

            List<string> extra = getConfiguredFamilyFolders?.Invoke();
            if (extra != null)
                roots.AddRange(extra);

            return roots;
        }

        private static Family ResolveLoadedFamily(Document doc, long? familyId, string familyName, out ToolResult error)
        {
            error = null;
            if (familyId.HasValue)
            {
                Family byId = doc.GetElement(RevitCompat.CreateElementId(familyId.Value)) as Family;
                if (byId != null) return byId;
                error = ToolResult.Error("FAMILY_NOT_FOUND", $"Loaded family id {familyId.Value} not found.", "Call list_loaded_families to find valid family ids.");
                return null;
            }

            if (!string.IsNullOrWhiteSpace(familyName))
            {
                var all = new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>().Where(f => f != null && !f.IsInPlace).ToList();
                Family match = all.FirstOrDefault(f => f.Name.Equals(familyName.Trim(), StringComparison.OrdinalIgnoreCase));
                if (match != null) return match;

                List<string> closest = ModellingMath.FindClosestNames(familyName, all.Select(f => f.Name), 6);
                error = ToolResult.Error("FAMILY_NOT_FOUND", $"Loaded family '{familyName}' not found.", $"Closest loaded families: {string.Join(", ", closest)}.");
                return null;
            }

            error = ToolResult.Error("INVALID_PARAMS", "Provide 'familyName' or 'familyId'.", "Call list_loaded_families to list loaded families.");
            return null;
        }

        private static FamilyPlacementKind MapPlacementType(FamilyPlacementType pt)
        {
            switch (pt)
            {
                case FamilyPlacementType.OneLevelBased: return FamilyPlacementKind.OneLevelBased;
                case FamilyPlacementType.TwoLevelsBased: return FamilyPlacementKind.TwoLevelsBased;
                case FamilyPlacementType.OneLevelBasedHosted: return FamilyPlacementKind.OneLevelBasedHosted;
                case FamilyPlacementType.WorkPlaneBased: return FamilyPlacementKind.WorkPlaneBased;
                case FamilyPlacementType.CurveBased: return FamilyPlacementKind.CurveBased;
                case FamilyPlacementType.CurveBasedDetail: return FamilyPlacementKind.CurveBasedDetail;
                case FamilyPlacementType.ViewBased: return FamilyPlacementKind.ViewBased;
                case FamilyPlacementType.Adaptive: return FamilyPlacementKind.Adaptive;
                default: return FamilyPlacementKind.Invalid;
            }
        }

        private static bool TryFindNearestFaceReference(Element hostEl, XYZ targetPtFt, out Reference faceRef, out XYZ projectedPt, out XYZ refDir)
        {
            faceRef = null;
            projectedPt = targetPtFt;
            refDir = XYZ.BasisX;

            var opts = new Options
            {
                ComputeReferences = true,
                IncludeNonVisibleObjects = false,
                DetailLevel = ViewDetailLevel.Fine
            };

            GeometryElement geom = hostEl.get_Geometry(opts);
            if (geom == null) return false;

            double bestDist = double.MaxValue;
            PlanarFace bestFace = null;
            XYZ bestProj = null;

            foreach (GeometryObject obj in geom)
            {
                InspectGeometryForNearestPlanarFace(obj, targetPtFt, ref bestDist, ref bestFace, ref bestProj);
            }

            if (bestFace == null || bestFace.Reference == null) return false;

            faceRef = bestFace.Reference;
            projectedPt = bestProj ?? targetPtFt;
            refDir = bestFace.XVector != null && bestFace.XVector.GetLength() > 1e-6 ? bestFace.XVector.Normalize() : XYZ.BasisX;
            return true;
        }

        private static void InspectGeometryForNearestPlanarFace(
            GeometryObject obj,
            XYZ targetPtFt,
            ref double bestDist,
            ref PlanarFace bestFace,
            ref XYZ bestProj)
        {
            if (obj is Solid solid && solid.Faces.Size > 0)
            {
                foreach (Face face in solid.Faces)
                {
                    if (!(face is PlanarFace pf) || pf.Reference == null) continue;
                    IntersectionResult ir = pf.Project(targetPtFt);
                    if (ir != null && ir.Distance < bestDist)
                    {
                        bestDist = ir.Distance;
                        bestFace = pf;
                        bestProj = ir.XYZPoint;
                    }
                }
            }
            else if (obj is GeometryInstance gi)
            {
                GeometryElement instGeom = gi.GetInstanceGeometry();
                if (instGeom != null)
                {
                    foreach (GeometryObject sub in instGeom)
                        InspectGeometryForNearestPlanarFace(sub, targetPtFt, ref bestDist, ref bestFace, ref bestProj);
                }
            }
        }
    }
}
