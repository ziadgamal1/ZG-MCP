using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using ZG.Mcp.Core;
using ZG.Mcp.Revit.Compat;
using ZG.Mcp.Revit.Dispatch;

namespace ZG.Mcp.Revit.Tools
{
    public static class Z0Tools
    {
        public static void RegisterAll(
            ToolRegistry registry,
            RevitDispatcher dispatcher,
            Func<PermissionProfile> getPermission,
            Func<DateTime?> getServerStartedUtc)
        {
            registry.Register(BuildRevitStatus(dispatcher, getPermission, getServerStartedUtc));
            registry.Register(BuildGetOperation(dispatcher));
            registry.Register(BuildModelSummary(dispatcher));
            registry.Register(BuildFindElements(dispatcher));
            registry.Register(BuildGetElement(dispatcher));
        }

        private static ToolDefinition BuildGetOperation(RevitDispatcher dispatcher)
        {
            var schema = new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["operationId"] = new JObject
                    {
                        ["type"] = "string",
                        ["description"] = "The operationId returned by a STILL_RUNNING timeout error."
                    }
                },
                ["required"] = new JArray("operationId"),
                ["additionalProperties"] = false
            };

            return new ToolDefinition(
                name: "get_operation",
                description: "Check status or fetch the final result of a timed-out STILL_RUNNING operation without waiting on Revit's API thread. Example: {\"operationId\":\"a1b2c3d4e5f6\"}",
                inputSchema: schema,
                requiredPermission: PermissionProfile.ReadOnly,
                handler: (args, ctx) => System.Threading.Tasks.Task.FromResult(
                    dispatcher.GetOperationStatus(args?["operationId"]?.Value<string>())));
        }

        private static ToolDefinition BuildRevitStatus(
            RevitDispatcher dispatcher,
            Func<PermissionProfile> getPermission,
            Func<DateTime?> getServerStartedUtc)
        {
            var schema = new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject(),
                ["additionalProperties"] = false
            };

            return new ToolDefinition(
                name: "revit_status",
                description: "Get live Revit version, build, open documents, active document/view, permission profile, and server uptime. Call first to orient yourself. Example: {}",
                inputSchema: schema,
                requiredPermission: PermissionProfile.ReadOnly,
                handler: (args, ctx) => dispatcher.ExecuteOnRevitThreadAsync(uiApp =>
                {
                    var app = uiApp.Application;
                    Document activeDoc = uiApp.ActiveUIDocument?.Document;
                    View activeView = uiApp.ActiveUIDocument?.ActiveView;

                    var docs = new JArray();
                    foreach (Document d in app.Documents)
                    {
                        if (d == null || d.IsLinked) continue;
                        docs.Add(new JObject
                        {
                            ["title"] = d.Title,
                            ["path"] = string.IsNullOrEmpty(d.PathName) ? null : d.PathName,
                            ["isActive"] = activeDoc != null && d.Equals(activeDoc),
                            ["isFamilyDocument"] = d.IsFamilyDocument,
                            ["isWorkshared"] = d.IsWorkshared,
                            ["isModified"] = d.IsModified
                        });
                    }

                    DateTime? started = getServerStartedUtc();
                    double uptimeSec = started.HasValue
                        ? Math.Round((DateTime.UtcNow - started.Value).TotalSeconds, 1)
                        : 0.0;

                    PermissionProfile perm = getPermission();
                    JObject viewObj = activeView == null
                        ? null
                        : new JObject
                        {
                            ["id"] = RevitCompat.GetIdValue(activeView.Id),
                            ["name"] = activeView.Name,
                            ["viewType"] = activeView.ViewType.ToString()
                        };

                    var data = new JObject
                    {
                        ["serverVersion"] = ZgMcpVersionInfo.Current,
                        ["version"] = app.VersionNumber,
                        ["versionName"] = app.VersionName,
                        ["build"] = app.VersionBuild,
                        ["pid"] = Process.GetCurrentProcess().Id,
                        ["permissionProfile"] = PermissionProfiles.ToDisplayName(perm),
                        ["serverUptimeSeconds"] = uptimeSec,
                        ["startedUtc"] = started?.ToString("O"),
                        ["documentCount"] = docs.Count,
                        ["documents"] = docs,
                        ["activeDocument"] = activeDoc?.Title,
                        ["activeView"] = viewObj
                    };

                    string activeDesc = activeDoc != null
                        ? $"active '{activeDoc.Title}'" + (activeView != null ? $" ({activeView.Name})" : "")
                        : "no active document";

                    return ToolResult.Ok(
                        $"ZG MCP v{ZgMcpVersionInfo.Current} on Revit {app.VersionNumber} ({app.VersionBuild}), {docs.Count} open doc(s), {activeDesc}, profile {PermissionProfiles.ToDisplayName(perm)}.",
                        data);
                }, cancellationToken: ctx.CancellationToken));
        }

        private static ToolDefinition BuildModelSummary(RevitDispatcher dispatcher)
        {
            var schema = new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject
                    {
                        ["type"] = "string",
                        ["description"] = "Optional open document title. Defaults to the active document."
                    }
                },
                ["additionalProperties"] = false
            };

            return new ToolDefinition(
                name: "model_summary",
                description: "Summarize the active or named Revit document: levels (mm), grids, phases, worksets, links, top 40 category counts, units, path, and worksharing state. Example: {}",
                inputSchema: schema,
                requiredPermission: PermissionProfile.ReadOnly,
                handler: (args, ctx) => dispatcher.ExecuteOnRevitThreadAsync(uiApp =>
                {
                    string requestedDoc = args?["document"]?.Value<string>();
                    Document doc = ResolveDocument(uiApp, requestedDoc, out ToolResult docErr);
                    if (doc == null) return docErr;

                    JObject data = BuildModelSummaryData(doc, out string summary);
                    return ToolResult.Ok(summary, data);
                }, cancellationToken: ctx.CancellationToken));
        }

        internal static JObject BuildModelSummaryData(Document doc, out string summary)
        {
                    string centralPath = null;
                    if (doc.IsWorkshared)
                    {
                        try
                        {
                            ModelPath mp = doc.GetWorksharingCentralModelPath();
                            if (mp != null)
                                centralPath = ModelPathUtils.ConvertModelPathToUserVisiblePath(mp);
                        }
                        catch { }
                    }

                    // Levels
                    var levels = new JArray();
                    foreach (Level lvl in new FilteredElementCollector(doc)
                        .OfClass(typeof(Level))
                        .Cast<Level>()
                        .OrderBy(l => l.Elevation))
                    {
                        levels.Add(new JObject
                        {
                            ["id"] = RevitCompat.GetIdValue(lvl.Id),
                            ["name"] = lvl.Name,
                            ["elevationMm"] = UnitConverter.FeetToMm(lvl.Elevation)
                        });
                    }

                    // Grids
                    var grids = new JArray();
                    foreach (Grid g in new FilteredElementCollector(doc)
                        .OfClass(typeof(Grid))
                        .Cast<Grid>()
                        .OrderBy(gr => gr.Name, StringComparer.OrdinalIgnoreCase))
                    {
                        grids.Add(new JObject
                        {
                            ["id"] = RevitCompat.GetIdValue(g.Id),
                            ["name"] = g.Name
                        });
                    }

                    // Phases
                    var phases = new JArray();
                    foreach (Phase ph in doc.Phases)
                    {
                        phases.Add(new JObject
                        {
                            ["id"] = RevitCompat.GetIdValue(ph.Id),
                            ["name"] = ph.Name
                        });
                    }

                    // Worksets
                    var worksets = new JArray();
                    if (doc.IsWorkshared)
                    {
                        foreach (Workset ws in new FilteredWorksetCollector(doc)
                            .OfKind(WorksetKind.UserWorkset)
                            .OrderBy(w => w.Name, StringComparer.OrdinalIgnoreCase))
                        {
                            worksets.Add(new JObject
                            {
                                ["id"] = ws.Id.IntegerValue,
                                ["name"] = ws.Name,
                                ["kind"] = ws.Kind.ToString(),
                                ["isOpen"] = ws.IsOpen
                            });
                        }
                    }

                    // Revit Links
                    var links = new JArray();
                    foreach (RevitLinkType lt in new FilteredElementCollector(doc)
                        .OfClass(typeof(RevitLinkType))
                        .Cast<RevitLinkType>()
                        .OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase))
                    {
                        bool isLoaded = false;
                        string status = "Unknown";
                        try
                        {
                            isLoaded = RevitLinkType.IsLoaded(doc, lt.Id);
                            status = lt.GetLinkedFileStatus().ToString();
                        }
                        catch { }

                        links.Add(new JObject
                        {
                            ["id"] = RevitCompat.GetIdValue(lt.Id),
                            ["name"] = lt.Name,
                            ["isLoaded"] = isLoaded,
                            ["status"] = status
                        });
                    }

                    // Top 40 category counts (single collector pass)
                    var catCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    int totalInstances = 0;
                    foreach (Element el in new FilteredElementCollector(doc).WhereElementIsNotElementType())
                    {
                        Category cat = el.Category;
                        if (cat == null || string.IsNullOrEmpty(cat.Name)) continue;
                        totalInstances++;
                        if (catCounts.TryGetValue(cat.Name, out int c))
                            catCounts[cat.Name] = c + 1;
                        else
                            catCounts[cat.Name] = 1;
                    }

                    var topCategories = new JArray();
                    foreach (var kv in catCounts.OrderByDescending(k => k.Value).ThenBy(k => k.Key).Take(40))
                    {
                        topCategories.Add(new JObject
                        {
                            ["category"] = kv.Key,
                            ["count"] = kv.Value
                        });
                    }

                    var unitsObj = new JObject
                    {
                        ["length"] = RevitCompat.GetDocumentSpecUnitLabel(doc, SpecTypeId.Length),
                        ["area"] = RevitCompat.GetDocumentSpecUnitLabel(doc, SpecTypeId.Area),
                        ["volume"] = RevitCompat.GetDocumentSpecUnitLabel(doc, SpecTypeId.Volume)
                    };

                    var data = new JObject
                    {
                        ["title"] = doc.Title,
                        ["path"] = string.IsNullOrEmpty(doc.PathName) ? null : doc.PathName,
                        ["isFamilyDocument"] = doc.IsFamilyDocument,
                        ["isWorkshared"] = doc.IsWorkshared,
                        ["centralPath"] = centralPath,
                        ["units"] = unitsObj,
                        ["levels"] = levels,
                        ["grids"] = grids,
                        ["phases"] = phases,
                        ["worksets"] = worksets,
                        ["links"] = links,
                        ["totalCategorizedElements"] = totalInstances,
                        ["categoryCounts"] = topCategories
                    };

                    summary = $"Model '{doc.Title}': {levels.Count} level(s), {grids.Count} grid(s), {links.Count} link(s), {totalInstances} categorized element(s).";
                    return data;
        }

        private static ToolDefinition BuildFindElements(RevitDispatcher dispatcher)
        {
            var schema = new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["category"] = new JObject { ["type"] = "string", ["description"] = "Category name (e.g. 'Walls', 'Pipes') or BuiltInCategory (e.g. 'OST_Walls')." },
                    ["family"] = new JObject { ["type"] = "string", ["description"] = "Case-insensitive substring match on family name." },
                    ["type"] = new JObject { ["type"] = "string", ["description"] = "Case-insensitive substring match on type name." },
                    ["level"] = new JObject { ["type"] = "string", ["description"] = "Case-insensitive match on element level name." },
                    ["parameterName"] = new JObject { ["type"] = "string", ["description"] = "Parameter name to filter on (pair with parameterEquals or parameterContains)." },
                    ["parameterEquals"] = new JObject { ["type"] = "string", ["description"] = "Case-insensitive exact match on the parameter value." },
                    ["parameterContains"] = new JObject { ["type"] = "string", ["description"] = "Case-insensitive substring match on the parameter value." },
                    ["inActiveView"] = new JObject { ["type"] = "boolean", ["description"] = "If true, search only elements visible in the active view." },
                    ["bboxMinMm"] = new JObject
                    {
                        ["type"] = "array",
                        ["items"] = new JObject { ["type"] = "number" },
                        ["minItems"] = 3,
                        ["maxItems"] = 3,
                        ["description"] = "Minimum [x, y, z] bounding box corner in mm (requires bboxMaxMm)."
                    },
                    ["bboxMaxMm"] = new JObject
                    {
                        ["type"] = "array",
                        ["items"] = new JObject { ["type"] = "number" },
                        ["minItems"] = 3,
                        ["maxItems"] = 3,
                        ["description"] = "Maximum [x, y, z] bounding box corner in mm (requires bboxMinMm)."
                    },
                    ["limit"] = new JObject { ["type"] = "integer", ["description"] = "Max elements per page (default 50, max 200)." },
                    ["cursor"] = new JObject { ["type"] = "string", ["description"] = "Pagination cursor from a previous find_elements call." }
                },
                ["additionalProperties"] = false
            };

            return new ToolDefinition(
                name: "find_elements",
                description: "Search model elements by category, family, type, level, parameter value, active view, or bounding box (mm); paginated (limit 50). Example: {\"category\":\"Walls\",\"level\":\"Level 1\",\"limit\":25}",
                inputSchema: schema,
                requiredPermission: PermissionProfile.ReadOnly,
                handler: (args, ctx) => dispatcher.ExecuteOnRevitThreadAsync(uiApp =>
                {
                    string requestedDoc = args?["document"]?.Value<string>();
                    Document doc = ResolveDocument(uiApp, requestedDoc, out ToolResult docErr);
                    if (doc == null) return docErr;

                    string cursor = args?["cursor"]?.Value<string>();
                    if (!Pagination.TryParseCursor(cursor, out int offset))
                    {
                        return ToolResult.Error(
                            "INVALID_PARAMS",
                            $"Invalid pagination cursor '{cursor}'.",
                            "Omit cursor for the first page or pass the exact nextCursor value returned previously.");
                    }

                    int limit = args?["limit"]?.Value<int?>() ?? Pagination.DefaultLimit;
                    if (limit <= 0) limit = Pagination.DefaultLimit;
                    if (limit > Pagination.MaxLimit) limit = Pagination.MaxLimit;

                    string categoryFilter = args?["category"]?.Value<string>();
                    string familyFilter = args?["family"]?.Value<string>();
                    string typeFilter = args?["type"]?.Value<string>();
                    string levelFilter = args?["level"]?.Value<string>();
                    string paramName = args?["parameterName"]?.Value<string>();
                    string paramEquals = args?["parameterEquals"]?.Value<string>();
                    string paramContains = args?["parameterContains"]?.Value<string>();
                    bool inActiveView = args?["inActiveView"]?.Value<bool?>() ?? false;

                    if ((paramEquals != null || paramContains != null) && string.IsNullOrWhiteSpace(paramName))
                    {
                        return ToolResult.Error(
                            "INVALID_PARAMS",
                            "parameterEquals/parameterContains requires parameterName.",
                            "Provide parameterName alongside parameterEquals or parameterContains.");
                    }

                    Outline bboxOutline = null;
                    JToken minTok = args?["bboxMinMm"];
                    JToken maxTok = args?["bboxMaxMm"];
                    if (minTok != null || maxTok != null)
                    {
                        if (!TryParsePointMm(minTok, out XYZ minPt) || !TryParsePointMm(maxTok, out XYZ maxPt))
                        {
                            return ToolResult.Error(
                                "INVALID_PARAMS",
                                "Both bboxMinMm and bboxMaxMm must be [x, y, z] numeric arrays in mm.",
                                "Pass e.g. bboxMinMm: [0,0,0], bboxMaxMm: [10000,10000,4000].");
                        }

                        var lo = new XYZ(Math.Min(minPt.X, maxPt.X), Math.Min(minPt.Y, maxPt.Y), Math.Min(minPt.Z, maxPt.Z));
                        var hi = new XYZ(Math.Max(minPt.X, maxPt.X), Math.Max(minPt.Y, maxPt.Y), Math.Max(minPt.Z, maxPt.Z));
                        bboxOutline = new Outline(lo, hi);
                    }

                    FilteredElementCollector collector;
                    if (inActiveView)
                    {
                        View activeView = uiApp.ActiveUIDocument?.ActiveView;
                        if (activeView == null || activeView.Document == null || !activeView.Document.Equals(doc))
                        {
                            return ToolResult.Error(
                                "NO_ACTIVE_VIEW",
                                "No active view found for the target document.",
                                "Switch to a view in the target document or set inActiveView to false.");
                        }
                        collector = new FilteredElementCollector(doc, activeView.Id);
                    }
                    else
                    {
                        collector = new FilteredElementCollector(doc);
                    }

                    collector.WhereElementIsNotElementType();

                    var warnings = new List<string>();
                    bool fallbackCategoryMatch = false;
                    if (!string.IsNullOrWhiteSpace(categoryFilter))
                    {
                        if (TryResolveCategoryId(doc, categoryFilter, out ElementId catId))
                        {
                            collector.OfCategoryId(catId);
                        }
                        else
                        {
                            fallbackCategoryMatch = true;
                            warnings.Add($"Category '{categoryFilter}' did not match an exact Revit category; applied substring match.");
                        }
                    }

                    if (bboxOutline != null)
                    {
                        collector.WherePasses(new BoundingBoxIntersectsFilter(bboxOutline));
                    }

                    // Cache levels and types for fast lookup across many elements.
                    var levelCache = new Dictionary<long, string>();
                    var typeCache = new Dictionary<long, (string Family, string Type)>();

                    var matches = new List<JObject>();
                    foreach (Element el in collector)
                    {
                        Category cat = el.Category;
                        if (cat == null) continue;

                        if (fallbackCategoryMatch &&
                            cat.Name.IndexOf(categoryFilter, StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            continue;
                        }

                        var (famName, typeName) = GetFamilyAndTypeName(doc, el, typeCache);

                        if (!string.IsNullOrWhiteSpace(familyFilter) &&
                            (famName == null || famName.IndexOf(familyFilter, StringComparison.OrdinalIgnoreCase) < 0))
                            continue;

                        if (!string.IsNullOrWhiteSpace(typeFilter) &&
                            (typeName == null || typeName.IndexOf(typeFilter, StringComparison.OrdinalIgnoreCase) < 0))
                            continue;

                        string lvlName = GetElementLevelName(doc, el, levelCache);
                        if (!string.IsNullOrWhiteSpace(levelFilter) &&
                            (lvlName == null || lvlName.IndexOf(levelFilter, StringComparison.OrdinalIgnoreCase) < 0))
                            continue;

                        if (!string.IsNullOrWhiteSpace(paramName) &&
                            !MatchesParameterFilter(doc, el, paramName, paramEquals, paramContains))
                            continue;

                        matches.Add(new JObject
                        {
                            ["id"] = RevitCompat.GetIdValue(el.Id),
                            ["uniqueId"] = el.UniqueId,
                            ["category"] = cat.Name,
                            ["family"] = famName,
                            ["type"] = typeName,
                            ["level"] = lvlName,
                            ["location"] = FormatShortLocation(el)
                        });
                    }

                    PagedResult<JObject> page = Pagination.Paginate(matches, offset, limit, ResultSizer.DefaultMaxBytes);
                    if (page.TruncatedBySize)
                    {
                        warnings.Add($"Page trimmed to {page.Returned} item(s) to stay within the 16 KB response cap. Use nextCursor to continue.");
                    }

                    var data = new JObject
                    {
                        ["items"] = new JArray(page.Items),
                        ["total"] = page.Total,
                        ["returned"] = page.Returned,
                        ["offset"] = page.Offset,
                        ["limit"] = page.Limit,
                        ["hasMore"] = page.HasMore,
                        ["nextCursor"] = page.NextCursor
                    };

                    return ToolResult.Ok(
                        $"Found {page.Total} element(s); returning {page.Returned} (offset {page.Offset}).",
                        data,
                        warnings);
                }, cancellationToken: ctx.CancellationToken));
        }

        private static ToolDefinition BuildGetElement(RevitDispatcher dispatcher)
        {
            var schema = new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject
                {
                    ["document"] = new JObject { ["type"] = "string", ["description"] = "Optional open document title." },
                    ["id"] = new JObject { ["type"] = "integer", ["description"] = "ElementId integer/long value." },
                    ["uniqueId"] = new JObject { ["type"] = "string", ["description"] = "Revit element UniqueId string." },
                    ["includeEmptyParameters"] = new JObject { ["type"] = "boolean", ["description"] = "If true, include parameters with empty/unset values (default false)." }
                },
                ["additionalProperties"] = false
            };

            return new ToolDefinition(
                name: "get_element",
                description: "Inspect one element by id or uniqueId: instance/type parameters, location (mm), bounding box (mm), level, host, MEP connectors with connected ids, workset, and phase. Example: {\"id\":123456}",
                inputSchema: schema,
                requiredPermission: PermissionProfile.ReadOnly,
                handler: (args, ctx) => dispatcher.ExecuteOnRevitThreadAsync(uiApp =>
                {
                    string requestedDoc = args?["document"]?.Value<string>();
                    Document doc = ResolveDocument(uiApp, requestedDoc, out ToolResult docErr);
                    if (doc == null) return docErr;

                    long? idVal = args?["id"]?.Value<long?>();
                    string uniqueId = args?["uniqueId"]?.Value<string>();
                    bool includeEmpty = args?["includeEmptyParameters"]?.Value<bool?>() ?? false;

                    if (!idVal.HasValue && string.IsNullOrWhiteSpace(uniqueId))
                    {
                        return ToolResult.Error(
                            "INVALID_PARAMS",
                            "Provide either 'id' or 'uniqueId'.",
                            "Call find_elements first to obtain an element id or uniqueId.");
                    }

                    Element el = null;
                    if (idVal.HasValue)
                    {
                        try { el = doc.GetElement(RevitCompat.CreateElementId(idVal.Value)); }
                        catch { el = null; }
                    }
                    else
                    {
                        el = doc.GetElement(uniqueId);
                    }

                    if (el == null)
                    {
                        string key = idVal.HasValue ? $"id {idVal.Value}" : $"uniqueId '{uniqueId}'";
                        return ToolResult.Error(
                            "NOT_FOUND",
                            $"Element with {key} was not found in '{doc.Title}'.",
                            "Verify the id/uniqueId with find_elements or specify the correct 'document'.");
                    }

                    ElementId typeId = el.GetTypeId();
                    ElementType elemType = RevitCompat.IsValidId(typeId) ? doc.GetElement(typeId) as ElementType : null;
                    string familyName = elemType?.FamilyName ?? (el as FamilyInstance)?.Symbol?.FamilyName;
                    string typeName = elemType?.Name;

                    // Level
                    JObject levelObj = null;
                    Level lvl = GetElementLevel(doc, el);
                    if (lvl != null)
                    {
                        levelObj = new JObject
                        {
                            ["id"] = RevitCompat.GetIdValue(lvl.Id),
                            ["name"] = lvl.Name,
                            ["elevationMm"] = UnitConverter.FeetToMm(lvl.Elevation)
                        };
                    }

                    // Host
                    JObject hostObj = null;
                    Element hostEl = (el as FamilyInstance)?.Host;
                    if (hostEl != null)
                    {
                        hostObj = new JObject
                        {
                            ["id"] = RevitCompat.GetIdValue(hostEl.Id),
                            ["uniqueId"] = hostEl.UniqueId,
                            ["category"] = hostEl.Category?.Name,
                            ["name"] = hostEl.Name
                        };
                    }

                    // Workset
                    JObject worksetObj = null;
                    if (doc.IsWorkshared && el.WorksetId != null && el.WorksetId != WorksetId.InvalidWorksetId)
                    {
                        Workset ws = doc.GetWorksetTable().GetWorkset(el.WorksetId);
                        if (ws != null)
                        {
                            worksetObj = new JObject
                            {
                                ["id"] = ws.Id.IntegerValue,
                                ["name"] = ws.Name
                            };
                        }
                    }

                    // Phases
                    var phaseObj = new JObject
                    {
                        ["created"] = RevitCompat.IsValidId(el.CreatedPhaseId) ? doc.GetElement(el.CreatedPhaseId)?.Name : null,
                        ["demolished"] = RevitCompat.IsValidId(el.DemolishedPhaseId) ? doc.GetElement(el.DemolishedPhaseId)?.Name : null
                    };

                    // Location
                    JObject locationObj = ExtractLocation(el);

                    // Bounding box
                    JObject bboxObj = null;
                    BoundingBoxXYZ bb = el.get_BoundingBox(null);
                    if (bb != null)
                    {
                        bboxObj = new JObject
                        {
                            ["min"] = new JArray(UnitConverter.PointFeetToMm(bb.Min.X, bb.Min.Y, bb.Min.Z)),
                            ["max"] = new JArray(UnitConverter.PointFeetToMm(bb.Max.X, bb.Max.Y, bb.Max.Z))
                        };
                    }

                    // MEP Connectors
                    JArray connectorsArr = ExtractMepConnectors(el);

                    // Parameters
                    JArray instanceParams = ExtractParameters(doc, el, includeEmpty);
                    JArray typeParams = elemType != null ? ExtractParameters(doc, elemType, includeEmpty) : new JArray();

                    var data = new JObject
                    {
                        ["id"] = RevitCompat.GetIdValue(el.Id),
                        ["uniqueId"] = el.UniqueId,
                        ["name"] = el.Name,
                        ["category"] = el.Category?.Name,
                        ["family"] = familyName,
                        ["type"] = typeName,
                        ["typeId"] = RevitCompat.IsValidId(typeId) ? (JToken)RevitCompat.GetIdValue(typeId) : JValue.CreateNull(),
                        ["level"] = levelObj,
                        ["host"] = hostObj,
                        ["workset"] = worksetObj,
                        ["phase"] = phaseObj,
                        ["location"] = locationObj,
                        ["bboxMm"] = bboxObj,
                        ["mepConnectors"] = connectorsArr,
                        ["instanceParameters"] = instanceParams,
                        ["typeParameters"] = typeParams
                    };

                    string desc = $"{el.Category?.Name ?? "Element"} '{el.Name}' (id {RevitCompat.GetIdValue(el.Id)}): {instanceParams.Count} instance param(s), {typeParams.Count} type param(s), {connectorsArr.Count} MEP connector(s).";
                    return ToolResult.Ok(desc, data);
                }, cancellationToken: ctx.CancellationToken));
        }

        internal static Document ResolveDocument(UIApplication uiApp, string requestedTitle, out ToolResult error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(requestedTitle))
            {
                Document active = uiApp.ActiveUIDocument?.Document;
                if (active != null) return active;

                error = ToolResult.Error(
                    "NO_ACTIVE_DOCUMENT",
                    "No active Revit document is open.",
                    "Open a Revit project or family document and retry.");
                return null;
            }

            var openTitles = new List<string>();
            foreach (Document d in uiApp.Application.Documents)
            {
                if (d == null || d.IsLinked) continue;
                openTitles.Add(d.Title);
                if (d.Title.Equals(requestedTitle, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrEmpty(d.PathName) &&
                     Path.GetFileName(d.PathName).Equals(requestedTitle, StringComparison.OrdinalIgnoreCase)))
                {
                    return d;
                }
            }

            string available = openTitles.Count > 0 ? string.Join(", ", openTitles) : "(none)";
            error = ToolResult.Error(
                "DOCUMENT_NOT_FOUND",
                $"Open document '{requestedTitle}' not found.",
                $"Use one of the currently open documents: {available}.");
            return null;
        }

        internal static bool TryResolveCategoryId(Document doc, string input, out ElementId categoryId)
        {
            categoryId = ElementId.InvalidElementId;
            if (string.IsNullOrWhiteSpace(input)) return false;
            string trimmed = input.Trim();

            if (Enum.TryParse(trimmed, true, out BuiltInCategory bic) && bic != BuiltInCategory.INVALID)
            {
                Category byBic = Category.GetCategory(doc, bic);
                if (byBic != null)
                {
                    categoryId = byBic.Id;
                    return true;
                }
            }

            foreach (Category cat in doc.Settings.Categories)
            {
                if (cat != null && cat.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    categoryId = cat.Id;
                    return true;
                }
            }

            return false;
        }

        private static (string Family, string Type) GetFamilyAndTypeName(
            Document doc,
            Element el,
            Dictionary<long, (string Family, string Type)> cache)
        {
            ElementId typeId = el.GetTypeId();
            if (RevitCompat.IsValidId(typeId))
            {
                long key = RevitCompat.GetIdValue(typeId);
                if (cache.TryGetValue(key, out var cached))
                    return cached;

                ElementType et = doc.GetElement(typeId) as ElementType;
                var pair = (et?.FamilyName, et?.Name ?? el.Name);
                cache[key] = pair;
                return pair;
            }

            return (null, el.Name);
        }

        private static Level GetElementLevel(Document doc, Element el)
        {
            if (RevitCompat.IsValidId(el.LevelId))
            {
                if (doc.GetElement(el.LevelId) is Level direct)
                    return direct;
            }

            BuiltInParameter[] candidates =
            {
                BuiltInParameter.WALL_BASE_CONSTRAINT,
                BuiltInParameter.RBS_START_LEVEL_PARAM,
                BuiltInParameter.FAMILY_LEVEL_PARAM,
                BuiltInParameter.SCHEDULE_LEVEL_PARAM,
                BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM
            };

            foreach (BuiltInParameter bip in candidates)
            {
                Parameter p = el.get_Parameter(bip);
                if (p != null && p.StorageType == StorageType.ElementId)
                {
                    ElementId lid = p.AsElementId();
                    if (RevitCompat.IsValidId(lid) && doc.GetElement(lid) is Level lvl)
                        return lvl;
                }
            }

            return null;
        }

        private static string GetElementLevelName(Document doc, Element el, Dictionary<long, string> cache)
        {
            ElementId lid = el.LevelId;
            if (!RevitCompat.IsValidId(lid))
            {
                Level resolved = GetElementLevel(doc, el);
                return resolved?.Name;
            }

            long key = RevitCompat.GetIdValue(lid);
            if (cache.TryGetValue(key, out string name))
                return name;

            string fetched = (doc.GetElement(lid) as Level)?.Name;
            cache[key] = fetched;
            return fetched;
        }

        private static bool MatchesParameterFilter(
            Document doc,
            Element el,
            string paramName,
            string equalsVal,
            string containsVal)
        {
            Parameter p = el.LookupParameter(paramName);
            if (p == null)
            {
                ElementId typeId = el.GetTypeId();
                if (RevitCompat.IsValidId(typeId))
                {
                    Element typeEl = doc.GetElement(typeId);
                    p = typeEl?.LookupParameter(paramName);
                }
            }

            if (p == null || !p.HasValue) return false;

            string text = FormatParameterValueAsString(doc, p) ?? string.Empty;
            if (equalsVal != null && !text.Equals(equalsVal, StringComparison.OrdinalIgnoreCase))
                return false;
            if (containsVal != null && text.IndexOf(containsVal, StringComparison.OrdinalIgnoreCase) < 0)
                return false;

            return true;
        }

        private static string FormatShortLocation(Element el)
        {
            if (el.Location is LocationPoint lp && lp.Point != null)
            {
                double[] pt = UnitConverter.PointFeetToMm(lp.Point.X, lp.Point.Y, lp.Point.Z, 0);
                return $"pt[{pt[0]},{pt[1]},{pt[2]}]mm";
            }

            if (el.Location is LocationCurve lc && lc.Curve != null)
            {
                XYZ p0 = lc.Curve.GetEndPoint(0);
                XYZ p1 = lc.Curve.GetEndPoint(1);
                double[] s = UnitConverter.PointFeetToMm(p0.X, p0.Y, p0.Z, 0);
                double[] e = UnitConverter.PointFeetToMm(p1.X, p1.Y, p1.Z, 0);
                return $"curve[{s[0]},{s[1]},{s[2]}]->[{e[0]},{e[1]},{e[2]}]mm";
            }

            BoundingBoxXYZ bb = el.get_BoundingBox(null);
            if (bb != null)
            {
                XYZ mid = (bb.Min + bb.Max) * 0.5;
                double[] m = UnitConverter.PointFeetToMm(mid.X, mid.Y, mid.Z, 0);
                return $"bboxCenter[{m[0]},{m[1]},{m[2]}]mm";
            }

            return null;
        }

        private static JObject ExtractLocation(Element el)
        {
            if (el.Location is LocationPoint lp && lp.Point != null)
            {
                double rotDeg = 0;
                try { rotDeg = UnitConverter.RadiansToDegrees(lp.Rotation); } catch { }
                return new JObject
                {
                    ["kind"] = "point",
                    ["pointMm"] = new JArray(UnitConverter.PointFeetToMm(lp.Point.X, lp.Point.Y, lp.Point.Z)),
                    ["rotationDeg"] = rotDeg
                };
            }

            if (el.Location is LocationCurve lc && lc.Curve != null)
            {
                XYZ p0 = lc.Curve.GetEndPoint(0);
                XYZ p1 = lc.Curve.GetEndPoint(1);
                return new JObject
                {
                    ["kind"] = "curve",
                    ["startMm"] = new JArray(UnitConverter.PointFeetToMm(p0.X, p0.Y, p0.Z)),
                    ["endMm"] = new JArray(UnitConverter.PointFeetToMm(p1.X, p1.Y, p1.Z)),
                    ["lengthMm"] = UnitConverter.FeetToMm(lc.Curve.Length)
                };
            }

            return new JObject { ["kind"] = "none" };
        }

        private static JArray ExtractMepConnectors(Element el)
        {
            var result = new JArray();
            ConnectorManager cm = (el as MEPCurve)?.ConnectorManager
                ?? (el as FamilyInstance)?.MEPModel?.ConnectorManager;

            if (cm == null) return result;

            long ownerId = RevitCompat.GetIdValue(el.Id);
            foreach (Connector c in cm.Connectors)
            {
                if (c == null) continue;

                string flowDir = null;
                try
                {
                    if (c.Domain == Domain.DomainHvac || c.Domain == Domain.DomainPiping)
                        flowDir = c.Direction.ToString();
                }
                catch { }

                string sizeMm = null;
                try
                {
                    switch (c.Shape)
                    {
                        case ConnectorProfileType.Round:
                            sizeMm = $"DN {UnitConverter.FeetToMm(c.Radius * 2.0, 1)} mm";
                            break;
                        case ConnectorProfileType.Rectangular:
                        case ConnectorProfileType.Oval:
                            sizeMm = $"{UnitConverter.FeetToMm(c.Width, 1)}x{UnitConverter.FeetToMm(c.Height, 1)} mm";
                            break;
                    }
                }
                catch { }

                var connectedIds = new JArray();
                try
                {
                    if (c.IsConnected && c.AllRefs != null)
                    {
                        foreach (Connector r in c.AllRefs)
                        {
                            if (r?.Owner == null) continue;
                            long refId = RevitCompat.GetIdValue(r.Owner.Id);
                            if (refId != ownerId && !connectedIds.Any(t => t.Value<long>() == refId))
                            {
                                connectedIds.Add(refId);
                            }
                        }
                    }
                }
                catch { }

                XYZ o = c.Origin;
                result.Add(new JObject
                {
                    ["id"] = c.Id,
                    ["domain"] = c.Domain.ToString(),
                    ["flowDirection"] = flowDir,
                    ["shape"] = c.Shape.ToString(),
                    ["sizeMm"] = sizeMm,
                    ["originMm"] = o != null ? new JArray(UnitConverter.PointFeetToMm(o.X, o.Y, o.Z)) : null,
                    ["isConnected"] = c.IsConnected,
                    ["connectedElementIds"] = connectedIds
                });
            }

            return result;
        }

        private static JArray ExtractParameters(Document doc, Element el, bool includeEmpty)
        {
            var items = new List<JObject>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (Parameter p in el.Parameters)
            {
                if (p?.Definition == null) continue;
                string name = p.Definition.Name;
                if (string.IsNullOrEmpty(name)) continue;

                // Deduplicate identical parameter names with identical value/storage if Revit exposes duplicates.
                string valStr = FormatParameterValueAsString(doc, p);
                if (!includeEmpty && (!p.HasValue || string.IsNullOrWhiteSpace(valStr)))
                    continue;

                string dedupeKey = name + "|" + p.StorageType + "|" + (valStr ?? "");
                if (!seen.Add(dedupeKey)) continue;

                items.Add(new JObject
                {
                    ["name"] = name,
                    ["value"] = ExtractParameterJsonValue(doc, p),
                    ["unit"] = RevitCompat.GetParameterUnitLabel(p),
                    ["storage"] = p.StorageType.ToString(),
                    ["readOnly"] = p.IsReadOnly
                });
            }

            items.Sort((a, b) => string.Compare(
                a["name"]?.Value<string>(),
                b["name"]?.Value<string>(),
                StringComparison.OrdinalIgnoreCase));

            return new JArray(items);
        }

        private static JToken ExtractParameterJsonValue(Document doc, Parameter p)
        {
            if (!p.HasValue) return JValue.CreateNull();

            switch (p.StorageType)
            {
                case StorageType.String:
                    return p.AsString() ?? string.Empty;
                case StorageType.Integer:
                {
                    string vs = p.AsValueString();
                    if (!string.IsNullOrEmpty(vs) && !int.TryParse(vs, out _))
                        return vs;
                    return p.AsInteger();
                }
                case StorageType.Double:
                {
                    string vs = p.AsValueString();
                    if (!string.IsNullOrEmpty(vs))
                        return vs;
                    return Math.Round(p.AsDouble(), 4);
                }
                case StorageType.ElementId:
                {
                    ElementId eid = p.AsElementId();
                    if (!RevitCompat.IsValidId(eid)) return JValue.CreateNull();
                    long idNum = RevitCompat.GetIdValue(eid);
                    Element referenced = doc.GetElement(eid);
                    return referenced != null ? $"{referenced.Name} ({idNum})" : idNum.ToString(CultureInfo.InvariantCulture);
                }
                default:
                    return p.AsValueString();
            }
        }

        private static string FormatParameterValueAsString(Document doc, Parameter p)
        {
            if (!p.HasValue) return null;
            string vs = p.AsValueString();
            if (!string.IsNullOrEmpty(vs)) return vs;

            switch (p.StorageType)
            {
                case StorageType.String: return p.AsString();
                case StorageType.Integer: return p.AsInteger().ToString(CultureInfo.InvariantCulture);
                case StorageType.Double: return p.AsDouble().ToString("G", CultureInfo.InvariantCulture);
                case StorageType.ElementId:
                {
                    ElementId eid = p.AsElementId();
                    if (!RevitCompat.IsValidId(eid)) return null;
                    Element referenced = doc.GetElement(eid);
                    long idNum = RevitCompat.GetIdValue(eid);
                    return referenced != null ? $"{referenced.Name} ({idNum})" : idNum.ToString(CultureInfo.InvariantCulture);
                }
                default: return null;
            }
        }

        private static bool TryParsePointMm(JToken token, out XYZ pointFeet)
        {
            pointFeet = null;
            if (!(token is JArray arr) || arr.Count != 3) return false;
            try
            {
                double x = arr[0].Value<double>();
                double y = arr[1].Value<double>();
                double z = arr[2].Value<double>();
                pointFeet = new XYZ(UnitConverter.MmToFeet(x), UnitConverter.MmToFeet(y), UnitConverter.MmToFeet(z));
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
