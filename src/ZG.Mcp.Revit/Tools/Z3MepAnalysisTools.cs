using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ZG.Mcp.Core;
using ZG.Mcp.Revit.Compat;
using ZG.Mcp.Revit.Dispatch;

namespace ZG.Mcp.Revit.Tools
{
    public static class Z3MepAnalysisTools
    {
        public static void RegisterAll(ToolRegistry registry, ResourceRegistry resources, RevitDispatcher dispatcher)
        {
            Register(registry, dispatcher, Z3ToolSchemas.TraceSystem, HandleTraceSystem);
            Register(registry, dispatcher, Z3ToolSchemas.DisconnectedEnds, HandleDisconnectedEnds);
            Register(registry, dispatcher, Z3ToolSchemas.RouteBetween, HandleRouteBetween);

            resources.Register(new ResourceDefinition(
                uri: "revit://mep/systems",
                name: "MEP Systems Summary",
                description: "Read-only JSON summary of Piping, Mechanical (HVAC), and Electrical system types in the active Revit model with instance counts.",
                mimeType: "application/json",
                handler: async ctx =>
                {
                    ToolResult res = await dispatcher.ExecuteOnRevitThreadAsync(uiApp =>
                    {
                        Document doc = Z0Tools.ResolveDocument(uiApp, null, out ToolResult err);
                        if (doc == null) return err;
                        return BuildMepSystemsSummary(doc);
                    }, cancellationToken: ctx.CancellationToken).ConfigureAwait(false);

                    JObject payload = ResultSizer.CapPayload(res.ToPayloadObject(), ResultSizer.DefaultMaxBytes);
                    return new ResourceContentResult("revit://mep/systems", "application/json", payload.ToString(Formatting.Indented));
                }));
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
        // 11. trace_system (ReadOnly, paginated)
        // =====================================================================
        private static ToolResult HandleTraceSystem(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            long? startId = args?["startId"]?.Value<long?>();
            if (!startId.HasValue)
                return ToolResult.Error("INVALID_PARAMS", "Provide 'startId'.", "Pass an MEP element id to begin tracing.");

            Element startEl = doc.GetElement(RevitCompat.CreateElementId(startId.Value));
            if (startEl == null)
                return ToolResult.Error("NOT_FOUND", $"Element {startId.Value} not found.", "Verify startId with find_elements.");

            string cursor = args?["cursor"]?.Value<string>();
            if (!Pagination.TryParseCursor(cursor, out int offset))
                return ToolResult.Error("INVALID_PARAMS", $"Invalid cursor '{cursor}'.", "Pass the exact nextCursor from a previous call.");

            int limit = args?["limit"]?.Value<int?>() ?? Pagination.DefaultLimit;
            int maxDepth = Math.Min(2000, Math.Max(1, args?["maxDepth"]?.Value<int?>() ?? 500));

            List<Element> ordered = MepHelpers.WalkConnectedElements(doc, startEl, maxDepth, out List<long> branches, out List<JObject> openEnds);
            string systemName = MepHelpers.GetMepSystemName(startEl);

            var items = ordered.Select(e => new JObject
            {
                ["id"] = RevitCompat.GetIdValue(e.Id),
                ["category"] = e.Category?.Name,
                ["name"] = e.Name,
                ["system"] = MepHelpers.GetMepSystemName(e)
            }).ToList();

            PagedResult<JObject> page = Pagination.Paginate(items, offset, limit, ResultSizer.DefaultMaxBytes - 2048);
            var warnings = new List<string>();
            if (page.TruncatedBySize)
                warnings.Add($"Page trimmed to {page.Returned} element(s) to stay within the 16 KB cap.");

            var data = new JObject
            {
                ["startId"] = startId.Value,
                ["systemName"] = systemName,
                ["totalElements"] = page.Total,
                ["returned"] = page.Returned,
                ["offset"] = page.Offset,
                ["hasMore"] = page.HasMore,
                ["nextCursor"] = page.NextCursor,
                ["elements"] = new JArray(page.Items),
                ["branchIds"] = new JArray(branches.Take(50)),
                ["openEndCount"] = openEnds.Count,
                ["openEnds"] = new JArray(openEnds.Take(20))
            };

            return ToolResult.Ok(
                $"Traced {page.Total} connected element(s) in system '{systemName ?? "(unnamed)"}' ({branches.Count} branch(es), {openEnds.Count} open end(s)).",
                data,
                warnings);
        }

        // =====================================================================
        // 12. disconnected_ends (ReadOnly, paginated)
        // =====================================================================
        private static ToolResult HandleDisconnectedEnds(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            string cursor = args?["cursor"]?.Value<string>();
            if (!Pagination.TryParseCursor(cursor, out int offset))
                return ToolResult.Error("INVALID_PARAMS", $"Invalid cursor '{cursor}'.", "Omit cursor or pass previous nextCursor.");

            int limit = args?["limit"]?.Value<int?>() ?? Pagination.DefaultLimit;
            string scope = (args?["scope"]?.Value<string>() ?? "all").Trim().ToLowerInvariant();
            string levelFilter = args?["level"]?.Value<string>()?.Trim();
            string systemFilter = args?["system"]?.Value<string>()?.Trim();
            string categoryFilter = args?["category"]?.Value<string>()?.Trim();

            FilteredElementCollector collector;
            if (scope == "view")
            {
                View active = uiApp.ActiveUIDocument?.ActiveView;
                if (active == null || active.Document == null || !active.Document.Equals(doc))
                    return ToolResult.Error("NO_ACTIVE_VIEW", "No active view found for scope='view'.", "Open a view or use scope='all'.");
                collector = new FilteredElementCollector(doc, active.Id);
            }
            else
            {
                collector = new FilteredElementCollector(doc);
            }

            collector.WhereElementIsNotElementType();
            if (!string.IsNullOrEmpty(categoryFilter) && Z0Tools.TryResolveCategoryId(doc, categoryFilter, out ElementId catId))
            {
                collector.OfCategoryId(catId);
            }

            var openConnectors = new List<JObject>();
            foreach (Element el in collector)
            {
                if (!(el is MEPCurve) && !(el is FamilyInstance)) continue;
                ConnectorManager cm = MepHelpers.GetConnectorManager(el);
                if (cm == null) continue;

                if (scope == "level" && !string.IsNullOrEmpty(levelFilter))
                {
                    string lvlName = (el as MEPCurve)?.ReferenceLevel?.Name
                        ?? (RevitCompat.IsValidId(el.LevelId) ? doc.GetElement(el.LevelId)?.Name : null);
                    if (lvlName == null || lvlName.IndexOf(levelFilter, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                }

                if (scope == "system" && !string.IsNullOrEmpty(systemFilter))
                {
                    string sysName = MepHelpers.GetMepSystemName(el);
                    if (sysName == null || sysName.IndexOf(systemFilter, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                }

                foreach (Connector c in cm.Connectors)
                {
                    if (c == null || c.IsConnected) continue;
                    openConnectors.Add(MepHelpers.FormatConnectorJson(el, c));
                }
            }

            PagedResult<JObject> page = Pagination.Paginate(openConnectors, offset, limit, ResultSizer.DefaultMaxBytes);
            var warnings = new List<string>();
            if (page.TruncatedBySize)
                warnings.Add($"Page trimmed to {page.Returned} connector(s) to stay within the 16 KB cap.");

            var data = new JObject
            {
                ["scope"] = scope,
                ["total"] = page.Total,
                ["returned"] = page.Returned,
                ["offset"] = page.Offset,
                ["hasMore"] = page.HasMore,
                ["nextCursor"] = page.NextCursor,
                ["openConnectors"] = new JArray(page.Items)
            };

            return ToolResult.Ok(
                $"Found {page.Total} disconnected MEP connector(s) (scope '{scope}'); returning {page.Returned}.",
                data,
                warnings);
        }

        // =====================================================================
        // 13. route_between (Model, dry_run, 3-leg orthogonal + bbox clearance)
        // =====================================================================
        private static ToolResult HandleRouteBetween(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            long? fromId = args?["fromId"]?.Value<long?>();
            long? toId = args?["toId"]?.Value<long?>();
            if (!fromId.HasValue || !toId.HasValue)
                return ToolResult.Error("INVALID_PARAMS", "Provide 'fromId' and 'toId'.", "Pass two MEP element ids with open connectors.");

            Element eFrom = doc.GetElement(RevitCompat.CreateElementId(fromId.Value));
            Element eTo = doc.GetElement(RevitCompat.CreateElementId(toId.Value));
            if (eFrom == null || eTo == null)
                return ToolResult.Error("NOT_FOUND", $"Element {(eFrom == null ? fromId.Value : toId.Value)} not found.", "Verify ids with find_elements or disconnected_ends.");

            if (!RevitModellingHelpers.CheckWorksharingEditable(doc, new[] { eFrom.Id, eTo.Id }, out ToolResult wsErr))
                return wsErr;

            Connector cFrom = MepHelpers.ResolveOpenConnector(eFrom, args?["fromConnector"]?.Value<int?>(), null, out string fErr);
            if (cFrom == null) return ToolResult.Error("NO_OPEN_CONNECTOR", fErr, "Use disconnected_ends to find open connectors.");

            Connector cTo = MepHelpers.ResolveOpenConnector(eTo, args?["toConnector"]?.Value<int?>(), cFrom.Origin, out string tErr);
            if (cTo == null) return ToolResult.Error("NO_OPEN_CONNECTOR", tErr, "Use disconnected_ends to find open connectors.");

            if (cFrom.Domain != cTo.Domain)
                return ToolResult.Error("DOMAIN_MISMATCH", $"Cannot route between {cFrom.Domain} and {cTo.Domain}.", "Select connectors in the same MEP domain.");

            string ductTypeArg = args?["ductType"]?.Value<string>();
            string pipeTypeArg = args?["pipeType"]?.Value<string>();
            if (cFrom.Domain == Domain.DomainPiping && !string.IsNullOrWhiteSpace(ductTypeArg))
                return ToolResult.Error("INVALID_PARAMS", "'ductType' only applies to HVAC duct routes.", "Use 'pipeType' for piping routes.");
            if (cFrom.Domain == Domain.DomainHvac && !string.IsNullOrWhiteSpace(pipeTypeArg))
                return ToolResult.Error("INVALID_PARAMS", "'pipeType' only applies to piping routes.", "Use 'ductType' for HVAC duct routes.");

            string order = (args?["order"]?.Value<string>() ?? "xy_first").Trim().ToLowerInvariant();
            double clearanceMm = args?["clearanceMm"]?.Value<double?>() ?? 50.0;
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            // Infer size from explicit override or start connector.
            MepSizeSpec size = null;
            if (!MepHelpers.TryResolveSizeArgs(args, allowRect: true, requireSize: false, out size, out ToolResult sizeErr))
                return sizeErr;
            if (size == null)
                size = ExtractSizeFromConnector(cFrom);

            var startMm = new Vec3Mm(UnitConverter.FeetToMm(cFrom.Origin.X, 2), UnitConverter.FeetToMm(cFrom.Origin.Y, 2), UnitConverter.FeetToMm(cFrom.Origin.Z, 2));
            var endMm = new Vec3Mm(UnitConverter.FeetToMm(cTo.Origin.X, 2), UnitConverter.FeetToMm(cTo.Origin.Y, 2), UnitConverter.FeetToMm(cTo.Origin.Z, 2));

            // Collect nearby obstacle bounding boxes inside the search corridor (excluding endpoints).
            List<BboxMm> obstacles = CollectCorridorObstacles(doc, startMm, endMm, clearanceMm + 500.0, fromId.Value, toId.Value);

            if (!MepMath.TryPlanOrthogonalRoute(startMm, endMm, order, clearanceMm, obstacles, out OrthogonalRoutePlan plan, out string planErr))
            {
                bool isObstacleError = planErr != null && planErr.IndexOf("collide", StringComparison.OrdinalIgnoreCase) >= 0;
                return isObstacleError
                    ? ToolResult.Error("NO_CLEAR_ROUTE", planErr, "Try switching 'order' between xy_first and z_first, reducing clearanceMm, or routing manually with create_pipes/create_ducts.")
                    : ToolResult.Error("INVALID_GEOMETRY", planErr, "Check endpoint spacing or connect close ends directly with connect_elements.");
            }

            if (!MepMath.TryAnalyzeRoutePolyline(plan.PointsMm, null, out RouteAnalysisResult analysis, out string routeErr))
                return ToolResult.Error("INVALID_GEOMETRY", routeErr, "Check endpoint connector spacing.");

            var plannedPointsArr = new JArray(plan.PointsMm.Select(p => new JArray(p.ToArray())));

            bool routeHasBend = analysis.Bends.Any(b => b.TurnAngleDeg > 0.5)
                || EndpointNeedsElbow(cFrom, analysis.Legs[0])
                || EndpointNeedsElbow(cTo, analysis.Legs[analysis.Legs.Count - 1]);

            Level level = (eFrom as MEPCurve)?.ReferenceLevel
                ?? (RevitCompat.IsValidId(eFrom.LevelId) ? doc.GetElement(eFrom.LevelId) as Level : null)
                ?? RevitModellingHelpers.ResolveLevel(doc, null, null, out _);

            string sysOverride = args?["systemType"]?.Value<string>();
            Func<XYZ, XYZ, MEPCurve> createSeg;
            string domainLabel;
            string resolvedTypeProp = null;
            string resolvedTypeLabel = null;
            bool typeChosenAutomatically = false;

            if (cFrom.Domain == Domain.DomainPiping)
            {
                domainLabel = "pipe";
                PipingSystemType sysType = ResolveEndpointPipingSystem(doc, eFrom, sysOverride, out ToolResult sErr);
                if (sysType == null) return sErr;

                PipeType pipeType;
                if (!string.IsNullOrWhiteSpace(pipeTypeArg))
                {
                    pipeType = MepHelpers.ResolvePipeType(doc, null, pipeTypeArg, routeHasBend, out typeChosenAutomatically, out ToolResult ptErr);
                    if (pipeType == null) return ptErr;
                }
                else if (eFrom is Pipe startPipe && startPipe.PipeType != null)
                {
                    pipeType = startPipe.PipeType;
                    typeChosenAutomatically = false;
                }
                else
                {
                    pipeType = MepHelpers.ResolvePipeType(doc, null, null, routeHasBend, out typeChosenAutomatically, out ToolResult ptErr);
                    if (pipeType == null) return ptErr;
                }

                resolvedTypeProp = "pipeType";
                resolvedTypeLabel = RevitModellingHelpers.FormatTypeLabel(pipeType);
                createSeg = (p0, p1) => Pipe.Create(doc, sysType.Id, pipeType.Id, level.Id, p0, p1);
            }
            else if (cFrom.Domain == Domain.DomainHvac)
            {
                domainLabel = "duct";
                MechanicalSystemType sysType = ResolveEndpointMechSystem(doc, eFrom, sysOverride, out ToolResult sErr);
                if (sysType == null) return sErr;

                DuctType ductType;
                if (!string.IsNullOrWhiteSpace(ductTypeArg))
                {
                    ductType = MepHelpers.ResolveDuctType(doc, null, ductTypeArg, null, routeHasBend, out typeChosenAutomatically, out ToolResult dtErr);
                    if (ductType == null) return dtErr;
                }
                else if (eFrom is Duct startDuct && startDuct.DuctType != null)
                {
                    ductType = startDuct.DuctType;
                    typeChosenAutomatically = false;
                }
                else
                {
                    MepShapeKind? desiredShape = size?.Shape ?? MepHelpers.MapConnectorProfile(cFrom.Shape);
                    ductType = MepHelpers.ResolveDuctType(doc, null, null, desiredShape, routeHasBend, out typeChosenAutomatically, out ToolResult dtErr);
                    if (ductType == null) return dtErr;
                }

                resolvedTypeProp = "ductType";
                resolvedTypeLabel = RevitModellingHelpers.FormatTypeLabel(ductType);
                createSeg = (p0, p1) => Duct.Create(doc, sysType.Id, ductType.Id, level.Id, p0, p1);
            }
            else if (cFrom.Domain == Domain.DomainCableTrayConduit && eFrom is CableTray ct)
            {
                domainLabel = "cable tray";
                ElementId ctTypeId = ct.GetTypeId();
                createSeg = (p0, p1) => CableTray.Create(doc, ctTypeId, p0, p1, level.Id);
            }
            else
            {
                domainLabel = "conduit";
                ConduitType cType = (eFrom as Conduit)?.GetTypeId() is ElementId cid && RevitCompat.IsValidId(cid)
                    ? doc.GetElement(cid) as ConduitType
                    : RevitModellingHelpers.ResolveElementType<ConduitType>(doc, null, null, null, out _);
                if (cType == null) return ToolResult.Error("TYPE_NOT_FOUND", "No ConduitType found in model.", "Load a ConduitType first.");
                createSeg = (p0, p1) => Conduit.Create(doc, cType.Id, p0, p1, level.Id);
            }

            return RevitTransactionHelper.RunWrite(doc, $"ZG: route {domainLabel} between {fromId.Value} and {toId.Value}", dryRun, warnings =>
            {
                var segments = new List<MEPCurve>(analysis.Legs.Count);
                var segmentIds = new JArray();
                var fittingIds = new JArray();

                foreach (RouteLegMm leg in analysis.Legs)
                {
                    MEPCurve seg = createSeg(RevitModellingHelpers.ToXyzFeet(leg.Start), RevitModellingHelpers.ToXyzFeet(leg.End));
                    if (size != null) MepHelpers.ApplyCurveSize(seg, size);
                    segments.Add(seg);
                    segmentIds.Add(RevitCompat.GetIdValue(seg.Id));
                }

                // Elbows between route legs
                for (int i = 0; i < segments.Count - 1; i++)
                {
                    RouteBendMm bend = analysis.Bends.FirstOrDefault(b => b.VertexIndex == i + 1);
                    if (!MepHelpers.TryInsertElbowAtBend(doc, segments[i], segments[i + 1], RevitModellingHelpers.ToXyzFeet(analysis.Points[i + 1]), bend?.TurnAngleDeg ?? 90.0, out FamilyInstance elb, out ToolResult fitErr))
                        return fitErr;
                    fittingIds.Add(RevitCompat.GetIdValue(elb.Id));
                }

                // Best-effort connect start & end legs in isolated SubTransactions so a failed end never spoils the route
                EndConnectStatus startConn = TryConnectLegEnd(doc, cFrom, segments[0], "start", fromId.Value, fittingIds, warnings);
                EndConnectStatus endConn = TryConnectLegEnd(doc, cTo, segments[segments.Count - 1], "end", toId.Value, fittingIds, warnings);

                var data = new JObject
                {
                    ["fromId"] = fromId.Value,
                    ["toId"] = toId.Value,
                    ["strategy"] = plan.Strategy,
                    ["legCount"] = plan.LegCount,
                    ["pointsMm"] = plannedPointsArr,
                    ["segmentIds"] = segmentIds,
                    ["fittingIds"] = fittingIds,
                    ["ids"] = new JArray(segmentIds.Concat(fittingIds)),
                    ["totalLengthMm"] = plan.TotalLengthMm,
                    ["obstaclesChecked"] = obstacles.Count,
                    ["startConnected"] = startConn.Connected,
                    ["endConnected"] = endConn.Connected,
                    ["startGapMm"] = startConn.GapMm,
                    ["endGapMm"] = endConn.GapMm
                };
                if (resolvedTypeProp != null)
                {
                    data[resolvedTypeProp] = resolvedTypeLabel;
                    data["typeChosenAutomatically"] = typeChosenAutomatically;
                }

                return ToolResult.Ok(
                    $"Routed {segments.Count} {domainLabel} leg(s) and {fittingIds.Count} fitting(s) ({plan.Strategy}, {plan.TotalLengthMm} mm) between {fromId.Value} and {toId.Value}.",
                    data,
                    warnings);
            });
        }

        private static ToolResult BuildMepSystemsSummary(Document doc)
        {
            var pipingCounts = CountSystemsByType<PipingSystem>(doc);
            var mechCounts = CountSystemsByType<MechanicalSystem>(doc);
            var elecCounts = CountSystemsByType<ElectricalSystem>(doc);

            var piping = new JArray();
            foreach (PipingSystemType st in new FilteredElementCollector(doc).OfClass(typeof(PipingSystemType)).Cast<PipingSystemType>().OrderBy(s => s.Name))
            {
                long tid = RevitCompat.GetIdValue(st.Id);
                piping.Add(new JObject
                {
                    ["id"] = tid,
                    ["name"] = st.Name,
                    ["classification"] = st.SystemClassification.ToString(),
                    ["systemCount"] = pipingCounts.TryGetValue(tid, out int c) ? c : 0
                });
            }

            var mechanical = new JArray();
            foreach (MechanicalSystemType st in new FilteredElementCollector(doc).OfClass(typeof(MechanicalSystemType)).Cast<MechanicalSystemType>().OrderBy(s => s.Name))
            {
                long tid = RevitCompat.GetIdValue(st.Id);
                mechanical.Add(new JObject
                {
                    ["id"] = tid,
                    ["name"] = st.Name,
                    ["classification"] = st.SystemClassification.ToString(),
                    ["systemCount"] = mechCounts.TryGetValue(tid, out int c) ? c : 0
                });
            }

            var electrical = new JArray();
            foreach (var kv in elecCounts)
            {
                Element et = doc.GetElement(RevitCompat.CreateElementId(kv.Key));
                electrical.Add(new JObject
                {
                    ["id"] = kv.Key,
                    ["name"] = et?.Name ?? kv.Key.ToString(),
                    ["systemCount"] = kv.Value
                });
            }

            var data = new JObject
            {
                ["piping"] = piping,
                ["mechanical"] = mechanical,
                ["electrical"] = electrical,
                ["totals"] = new JObject
                {
                    ["pipingTypes"] = piping.Count,
                    ["mechanicalTypes"] = mechanical.Count,
                    ["electricalSystems"] = elecCounts.Values.Sum()
                }
            };

            return ToolResult.Ok(
                $"MEP systems in '{doc.Title}': {piping.Count} piping type(s), {mechanical.Count} mechanical type(s), {elecCounts.Values.Sum()} electrical circuit(s).",
                data);
        }

        private static Dictionary<long, int> CountSystemsByType<T>(Document doc) where T : MEPSystem
        {
            var counts = new Dictionary<long, int>();
            foreach (T sys in new FilteredElementCollector(doc).OfClass(typeof(T)).Cast<T>())
            {
                long tid = RevitCompat.GetIdValue(sys.GetTypeId());
                counts[tid] = counts.TryGetValue(tid, out int c) ? c + 1 : 1;
            }
            return counts;
        }

        private static List<BboxMm> CollectCorridorObstacles(Document doc, Vec3Mm start, Vec3Mm end, double marginMm, long exclude1, long exclude2)
        {
            var corridor = ViewMath.ExpandBbox(new BboxMm(start, end), marginMm);
            var outline = new Outline(RevitModellingHelpers.ToXyzFeet(corridor.Min), RevitModellingHelpers.ToXyzFeet(corridor.Max));

            var obstacles = new List<BboxMm>();
            var collector = new FilteredElementCollector(doc)
                .WhereElementIsNotElementType()
                .WherePasses(new BoundingBoxIntersectsFilter(outline));

            foreach (Element el in collector)
            {
                long id = RevitCompat.GetIdValue(el.Id);
                if (id == exclude1 || id == exclude2) continue;
                if (el is MEPCurve || el is Wall || el is Floor || el is FamilyInstance)
                {
                    BoundingBoxXYZ bb = el.get_BoundingBox(null);
                    if (bb == null) continue;
                    obstacles.Add(new BboxMm(
                        new Vec3Mm(UnitConverter.FeetToMm(bb.Min.X), UnitConverter.FeetToMm(bb.Min.Y), UnitConverter.FeetToMm(bb.Min.Z)),
                        new Vec3Mm(UnitConverter.FeetToMm(bb.Max.X), UnitConverter.FeetToMm(bb.Max.Y), UnitConverter.FeetToMm(bb.Max.Z))));
                    if (obstacles.Count >= 200) break;
                }
            }
            return obstacles;
        }

        private static MepSizeSpec ExtractSizeFromConnector(Connector c)
        {
            try
            {
                if (c.Shape == ConnectorProfileType.Round)
                    return new MepSizeSpec { Shape = MepShapeKind.Round, DiameterMm = UnitConverter.FeetToMm(c.Radius * 2.0, 1) };
                if (c.Shape == ConnectorProfileType.Rectangular || c.Shape == ConnectorProfileType.Oval)
                    return new MepSizeSpec { Shape = MepShapeKind.Rectangular, WidthMm = UnitConverter.FeetToMm(c.Width, 1), HeightMm = UnitConverter.FeetToMm(c.Height, 1) };
            }
            catch { }
            return null;
        }

        private static PipingSystemType ResolveEndpointPipingSystem(Document doc, Element endpoint, string sysOverride, out ToolResult err)
        {
            if (string.IsNullOrWhiteSpace(sysOverride) && endpoint is Pipe p && p.MEPSystem != null)
            {
                PipingSystemType fromPipe = doc.GetElement(p.MEPSystem.GetTypeId()) as PipingSystemType;
                if (fromPipe != null) { err = null; return fromPipe; }
            }
            return RevitModellingHelpers.ResolveElementType<PipingSystemType>(doc, null, sysOverride, null, out err);
        }

        private static MechanicalSystemType ResolveEndpointMechSystem(Document doc, Element endpoint, string sysOverride, out ToolResult err)
        {
            if (string.IsNullOrWhiteSpace(sysOverride) && endpoint is Duct d && d.MEPSystem != null)
            {
                MechanicalSystemType fromDuct = doc.GetElement(d.MEPSystem.GetTypeId()) as MechanicalSystemType;
                if (fromDuct != null) { err = null; return fromDuct; }
            }
            return RevitModellingHelpers.ResolveElementType<MechanicalSystemType>(doc, null, sysOverride, null, out err);
        }

        private sealed class EndConnectStatus
        {
            public bool Connected { get; set; }
            public double GapMm { get; set; }
        }

        private static bool EndpointNeedsElbow(Connector c, RouteLegMm leg)
        {
            if (c == null || leg == null) return false;
            try
            {
                XYZ dir = c.CoordinateSystem?.BasisZ;
                if (dir == null) return false;
                double dx = leg.End.X - leg.Start.X;
                double dy = leg.End.Y - leg.Start.Y;
                double dz = leg.End.Z - leg.Start.Z;
                double len = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (len < 1e-6) return false;
                double dot = Math.Abs((dir.X * dx + dir.Y * dy + dir.Z * dz) / len);
                return dot < 0.98;
            }
            catch
            {
                return false;
            }
        }

        private static EndConnectStatus TryConnectLegEnd(
            Document doc,
            Connector existingEnd,
            MEPCurve newLeg,
            string endLabel,
            long endElementId,
            JArray fittingIds,
            List<string> warnings)
        {
            Connector legEnd = MepHelpers.FindClosestConnector(newLeg, existingEnd.Origin, openOnly: true);
            if (legEnd == null)
            {
                warnings.Add($"Route {endLabel} endpoint (element {endElementId}) was not connected: no open connector found on route leg.");
                return new EndConnectStatus { Connected = false, GapMm = -1.0 };
            }

            double preGapMm = Math.Round(UnitConverter.FeetToMm(existingEnd.Origin.DistanceTo(legEnd.Origin), 2), 2);
            string failReason = null;
            bool connected = false;

            using (var st = new SubTransaction(doc))
            {
                st.Start();
                try
                {
                    double dot = existingEnd.CoordinateSystem.BasisZ.DotProduct(legEnd.CoordinateSystem.BasisZ);
                    FamilyInstance fit = null;
                    if (dot < -0.98)
                    {
                        existingEnd.ConnectTo(legEnd);
                    }
                    else
                    {
                        fit = doc.Create.NewElbowFitting(existingEnd, legEnd);
                    }

                    if (existingEnd.IsConnected && legEnd.IsConnected)
                    {
                        st.Commit();
                        connected = true;
                        if (fit != null)
                            fittingIds.Add(RevitCompat.GetIdValue(fit.Id));
                    }
                    else
                    {
                        st.RollBack();
                        failReason = "connectors did not join";
                    }
                }
                catch (Exception ex)
                {
                    if (st.GetStatus() == TransactionStatus.Started)
                        st.RollBack();
                    failReason = ex.Message;
                }
            }

            if (connected)
                return new EndConnectStatus { Connected = true, GapMm = 0.0 };

            double postGapMm = Math.Round(UnitConverter.FeetToMm(existingEnd.Origin.DistanceTo(legEnd.Origin), 2), 2);
            double reportedGap = postGapMm > 0 ? postGapMm : preGapMm;
            string detail = string.IsNullOrWhiteSpace(failReason) ? string.Empty : $" ({failReason})";
            warnings.Add($"Route {endLabel} endpoint (element {endElementId}) was not connected; gap is {reportedGap} mm{detail}.");
            return new EndConnectStatus { Connected = false, GapMm = reportedGap };
        }
    }
}
