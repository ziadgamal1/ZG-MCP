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

            MepRouteDomain routeDomain = ClassifyRouteDomain(cFrom.Domain, eFrom, eTo);
            string ductTypeArg = args?["ductType"]?.Value<string>();
            string pipeTypeArg = args?["pipeType"]?.Value<string>();

            // Validate domain-specific type and size arguments before planning.
            ToolResult domainTypeErr = MepRoutingSelection.ValidateRouteDomainArgs(routeDomain, ductTypeArg, pipeTypeArg, null);
            if (domainTypeErr != null) return domainTypeErr;

            bool allowRectSize = routeDomain == MepRouteDomain.Hvac || routeDomain == MepRouteDomain.CableTray;
            if (!MepHelpers.TryResolveSizeArgs(args, allowRect: allowRectSize, requireSize: false, out MepSizeSpec explicitSize, out ToolResult sizeErr))
                return sizeErr;

            ToolResult domainSizeErr = MepRoutingSelection.ValidateRouteDomainArgs(routeDomain, ductTypeArg, pipeTypeArg, explicitSize);
            if (domainSizeErr != null) return domainSizeErr;

            string order = (args?["order"]?.Value<string>() ?? "xy_first").Trim().ToLowerInvariant();
            double clearanceMm = args?["clearanceMm"]?.Value<double?>() ?? 50.0;
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            // Keep connector profile separate from dimensions.
            MepShapeKind? connectorProfile = MepHelpers.MapConnectorProfile(cFrom.Shape);
            MepSizeSpec size = explicitSize ?? ExtractSizeFromConnector(cFrom);

            var startMm = new Vec3Mm(UnitConverter.FeetToMm(cFrom.Origin.X, 2), UnitConverter.FeetToMm(cFrom.Origin.Y, 2), UnitConverter.FeetToMm(cFrom.Origin.Z, 2));
            var endMm = new Vec3Mm(UnitConverter.FeetToMm(cTo.Origin.X, 2), UnitConverter.FeetToMm(cTo.Origin.Y, 2), UnitConverter.FeetToMm(cTo.Origin.Z, 2));
            Vec3Mm? startDir = TryGetConnectorDirection(cFrom);
            Vec3Mm? endDir = TryGetConnectorDirection(cTo);

            // Predict bend need from endpoints and connector normals so type & size are resolved before final planning.
            bool routeHasBend = MepMath.RouteNeedsElbow(startMm, endMm, startDir, endDir);

            Level level = (eFrom as MEPCurve)?.ReferenceLevel
                ?? (RevitCompat.IsValidId(eFrom.LevelId) ? doc.GetElement(eFrom.LevelId) as Level : null)
                ?? RevitModellingHelpers.ResolveLevel(doc, null, null, out _);

            string sysOverride = args?["systemType"]?.Value<string>();
            Func<XYZ, XYZ, MEPCurve> createSeg;
            string domainLabel;
            string resolvedTypeProp = null;
            string resolvedTypeLabel = null;
            bool typeChosenAutomatically = false;

            if (routeDomain == MepRouteDomain.Piping)
            {
                domainLabel = "pipe";
                PipingSystemType sysType = ResolveEndpointPipingSystem(doc, eFrom, sysOverride, out ToolResult sErr);
                if (sysType == null) return sErr;

                PipeType pipeType;
                if (!string.IsNullOrWhiteSpace(pipeTypeArg))
                {
                    pipeType = MepHelpers.ResolvePipeType(doc, null, pipeTypeArg, routeHasBend, out typeChosenAutomatically, out ToolResult ptErr, size);
                    if (pipeType == null) return ptErr;
                }
                else if (eFrom is Pipe startPipe && startPipe.PipeType != null)
                {
                    pipeType = startPipe.PipeType;
                    typeChosenAutomatically = false;
                }
                else
                {
                    pipeType = MepHelpers.ResolvePipeType(doc, null, null, routeHasBend, out typeChosenAutomatically, out ToolResult ptErr, size);
                    if (pipeType == null) return ptErr;
                }

                resolvedTypeProp = "pipeType";
                resolvedTypeLabel = RevitModellingHelpers.FormatTypeLabel(pipeType);
                createSeg = (p0, p1) => Pipe.Create(doc, sysType.Id, pipeType.Id, level.Id, p0, p1);
            }
            else if (routeDomain == MepRouteDomain.Hvac)
            {
                domainLabel = "duct";
                MechanicalSystemType sysType = ResolveEndpointMechSystem(doc, eFrom, sysOverride, out ToolResult sErr);
                if (sysType == null) return sErr;

                DuctType ductType;
                if (!string.IsNullOrWhiteSpace(ductTypeArg))
                {
                    ductType = MepHelpers.ResolveDuctType(doc, null, ductTypeArg, null, routeHasBend, out typeChosenAutomatically, out ToolResult dtErr, size);
                    if (ductType == null) return dtErr;
                }
                else if (eFrom is Duct startDuct && startDuct.DuctType != null)
                {
                    ductType = startDuct.DuctType;
                    typeChosenAutomatically = false;
                }
                else
                {
                    if (connectorProfile.HasValue && explicitSize != null)
                    {
                        ToolResult connProfileErr = MepRoutingSelection.ValidateSizeAgainstProfile(
                            explicitSize, connectorProfile.Value, $"{connectorProfile.Value} connector");
                        if (connProfileErr != null) return connProfileErr;
                    }

                    MepShapeKind? desiredShape = connectorProfile ?? explicitSize?.Shape;
                    ductType = MepHelpers.ResolveDuctType(doc, null, null, desiredShape, routeHasBend, out typeChosenAutomatically, out ToolResult dtErr, size);
                    if (ductType == null) return dtErr;
                }

                MepShapeKind? resolvedProfile = MepHelpers.MapConnectorProfile(ductType.Shape);
                if (resolvedProfile.HasValue)
                {
                    ToolResult profileErr = MepRoutingSelection.ValidateSizeAgainstProfile(
                        explicitSize ?? size, resolvedProfile.Value, RevitModellingHelpers.FormatTypeLabel(ductType));
                    if (profileErr != null) return profileErr;
                }

                resolvedTypeProp = "ductType";
                resolvedTypeLabel = RevitModellingHelpers.FormatTypeLabel(ductType);
                createSeg = (p0, p1) => Duct.Create(doc, sysType.Id, ductType.Id, level.Id, p0, p1);
            }
            else if (routeDomain == MepRouteDomain.CableTray)
            {
                domainLabel = "cable tray";
                ElementId ctTypeId = (eFrom as CableTray)?.GetTypeId() ?? (eTo as CableTray)?.GetTypeId() ?? ElementId.InvalidElementId;
                if (!RevitCompat.IsValidId(ctTypeId))
                {
                    CableTrayType ctType = RevitModellingHelpers.ResolveElementType<CableTrayType>(doc, null, null, null, out ToolResult ctErr);
                    if (ctType == null) return ctErr;
                    ctTypeId = ctType.Id;
                }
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

            // Collect nearby obstacle bounding boxes inside the search corridor (excluding endpoints).
            List<BboxMm> obstacles = CollectCorridorObstacles(doc, startMm, endMm, clearanceMm + 500.0, fromId.Value, toId.Value);

            // Collect other open connectors on start/end elements so a double-back refusal can suggest the opposite port.
            List<OpenConnectorInfo> startOtherOpen = CollectOtherOpenConnectors(eFrom, cFrom.Id);
            List<OpenConnectorInfo> endOtherOpen = CollectOtherOpenConnectors(eTo, cTo.Id);

            // Final plan uses resolved size and both endpoint connector directions for elbow takeoff and double-back checks.
            if (!MepMath.TryPlanOrthogonalRoute(
                startMm,
                endMm,
                order,
                clearanceMm,
                obstacles,
                out OrthogonalRoutePlan plan,
                out string planErr,
                size: size,
                startDirection: startDir,
                endDirection: endDir,
                startOtherOpenConnectors: startOtherOpen,
                endOtherOpenConnectors: endOtherOpen))
            {
                bool isObstacleError = planErr != null && planErr.IndexOf("collide", StringComparison.OrdinalIgnoreCase) >= 0;
                bool isDoubleBack = planErr != null && planErr.IndexOf("double", StringComparison.OrdinalIgnoreCase) >= 0;
                if (isObstacleError)
                {
                    return ToolResult.Error("NO_CLEAR_ROUTE", planErr, "Try switching 'order' between xy_first and z_first, reducing clearanceMm, or routing manually with create_pipes/create_ducts.");
                }

                string fix = isDoubleBack
                    ? "Select the open connector facing the route direction (see connector id in message) or route around the element manually."
                    : "Check endpoint spacing or connect close ends directly with connect_elements.";
                return ToolResult.Error("INVALID_GEOMETRY", planErr, fix);
            }

            if (!MepMath.TryAnalyzeRoutePolyline(plan.PointsMm, null, out RouteAnalysisResult analysis, out string routeErr))
                return ToolResult.Error("INVALID_GEOMETRY", routeErr, "Check endpoint connector spacing.");

            var plannedPointsArr = new JArray(plan.PointsMm.Select(p => new JArray(p.ToArray())));
            int fromConnId = cFrom.Id;
            int toConnId = cTo.Id;
            XYZ fromOriginFeet = cFrom.Origin;
            XYZ toOriginFeet = cTo.Origin;

            return RevitTransactionHelper.RunWrite(doc, $"ZG: route {domainLabel} between {fromId.Value} and {toId.Value}", dryRun, warnings =>
            {
                foreach (string pw in plan.Warnings)
                {
                    if (!warnings.Contains(pw)) warnings.Add(pw);
                }

                var segments = new List<MEPCurve>(analysis.Legs.Count);
                var segmentIds = new JArray();
                var fittingIds = new JArray();

                foreach (RouteLegMm leg in analysis.Legs)
                {
                    MEPCurve seg = createSeg(RevitModellingHelpers.ToXyzFeet(leg.Start), RevitModellingHelpers.ToXyzFeet(leg.End));
                    if (size != null && !MepHelpers.TryApplyCurveSize(seg, size, out ToolResult sizeFailErr))
                        return sizeFailErr;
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

                // Identify target route-leg connector IDs before attempting endpoint joins.
                MEPCurve firstSeg = segments[0];
                MEPCurve lastSeg = segments[segments.Count - 1];
                int? startLegConnId = FindClosestOpenConnectorId(firstSeg, fromOriginFeet, excludeConnectorId: null);
                int? endLegConnId = FindClosestOpenConnectorId(
                    lastSeg,
                    toOriginFeet,
                    excludeConnectorId: segments.Count == 1 ? startLegConnId : null);

                // Best-effort connect both ends in isolated SubTransactions, checking commit and rollback status.
                EndConnectAttempt startAttempt = TryConnectLegEnd(doc, eFrom, fromConnId, firstSeg, startLegConnId);
                if (startAttempt.RollbackPending)
                    return RevitFailureHelper.BuildRollbackPendingResult($"connect route start {fromId.Value}", startAttempt.RollbackStatus, startAttempt.FailReason);

                EndConnectAttempt endAttempt = TryConnectLegEnd(doc, eTo, toConnId, lastSeg, endLegConnId);
                if (endAttempt.RollbackPending)
                    return RevitFailureHelper.BuildRollbackPendingResult($"connect route end {toId.Value}", endAttempt.RollbackStatus, endAttempt.FailReason);

                // Regenerate and re-acquire connectors after BOTH connection attempts so reported truth reflects final state.
                doc.Regenerate();

                EndpointConnectorSnapshot finalFrom = BuildConnectorSnapshot(doc, eFrom.Id, fromConnId);
                EndpointConnectorSnapshot finalStartLeg = startLegConnId.HasValue
                    ? BuildConnectorSnapshot(doc, firstSeg.Id, startLegConnId.Value)
                    : null;
                long? validStartFitId = startAttempt.Committed && startAttempt.NewFittingId.HasValue &&
                                        doc.GetElement(RevitCompat.CreateElementId(startAttempt.NewFittingId.Value)) != null
                    ? startAttempt.NewFittingId
                    : null;

                EndpointConnectorSnapshot finalTo = BuildConnectorSnapshot(doc, eTo.Id, toConnId);
                EndpointConnectorSnapshot finalEndLeg = endLegConnId.HasValue
                    ? BuildConnectorSnapshot(doc, lastSeg.Id, endLegConnId.Value)
                    : null;
                long? validEndFitId = endAttempt.Committed && endAttempt.NewFittingId.HasValue &&
                                      doc.GetElement(RevitCompat.CreateElementId(endAttempt.NewFittingId.Value)) != null
                    ? endAttempt.NewFittingId
                    : null;

                EndpointTruthResult startTruth = EndpointTruthEvaluator.Evaluate(
                    finalFrom, finalStartLeg, validStartFitId, startAttempt.Committed, "start", fromId.Value, startAttempt.FailReason);
                EndpointTruthResult endTruth = EndpointTruthEvaluator.Evaluate(
                    finalTo, finalEndLeg, validEndFitId, endAttempt.Committed, "end", toId.Value, endAttempt.FailReason);

                if (startTruth.Connected && validStartFitId.HasValue)
                    fittingIds.Add(validStartFitId.Value);
                if (endTruth.Connected && validEndFitId.HasValue)
                    fittingIds.Add(validEndFitId.Value);

                if (!string.IsNullOrWhiteSpace(startTruth.Warning))
                    warnings.Add(startTruth.Warning);
                if (!string.IsNullOrWhiteSpace(endTruth.Warning))
                    warnings.Add(endTruth.Warning);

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
                    ["startConnected"] = startTruth.Connected,
                    ["endConnected"] = endTruth.Connected,
                    ["startGapMm"] = startTruth.GapMm.HasValue ? (JToken)startTruth.GapMm.Value : JValue.CreateNull(),
                    ["endGapMm"] = endTruth.GapMm.HasValue ? (JToken)endTruth.GapMm.Value : JValue.CreateNull()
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

        private static MepRouteDomain ClassifyRouteDomain(Domain domain, Element eFrom, Element eTo)
        {
            if (domain == Domain.DomainPiping) return MepRouteDomain.Piping;
            if (domain == Domain.DomainHvac) return MepRouteDomain.Hvac;
            if (domain == Domain.DomainCableTrayConduit)
                return (eFrom is CableTray || eTo is CableTray) ? MepRouteDomain.CableTray : MepRouteDomain.Conduit;
            return MepRouteDomain.Other;
        }

        private static Vec3Mm? TryGetConnectorDirection(Connector c)
        {
            if (c == null) return null;
            try
            {
                XYZ dir = c.CoordinateSystem?.BasisZ;
                if (dir == null) return null;
                return new Vec3Mm(dir.X, dir.Y, dir.Z);
            }
            catch
            {
                return null;
            }
        }

        private static List<OpenConnectorInfo> CollectOtherOpenConnectors(Element el, int excludeConnectorId)
        {
            var result = new List<OpenConnectorInfo>();
            if (el == null) return result;
            foreach (Connector c in MepHelpers.GetConnectors(el))
            {
                if (c == null || c.IsConnected || c.Id == excludeConnectorId) continue;
                Vec3Mm? dir = TryGetConnectorDirection(c);
                if (dir.HasValue)
                    result.Add(new OpenConnectorInfo(c.Id, dir.Value));
            }
            return result;
        }

        private static MepSizeSpec ExtractSizeFromConnector(Connector c)
        {
            try
            {
                if (c.Shape == ConnectorProfileType.Round)
                    return new MepSizeSpec { Shape = MepShapeKind.Round, DiameterMm = UnitConverter.FeetToMm(c.Radius * 2.0, 1) };
                if (c.Shape == ConnectorProfileType.Rectangular)
                    return new MepSizeSpec { Shape = MepShapeKind.Rectangular, WidthMm = UnitConverter.FeetToMm(c.Width, 1), HeightMm = UnitConverter.FeetToMm(c.Height, 1) };
                if (c.Shape == ConnectorProfileType.Oval)
                    return new MepSizeSpec { Shape = MepShapeKind.Oval, WidthMm = UnitConverter.FeetToMm(c.Width, 1), HeightMm = UnitConverter.FeetToMm(c.Height, 1) };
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

        private sealed class EndConnectAttempt
        {
            public bool Committed { get; set; }
            public long? NewFittingId { get; set; }
            public string FailReason { get; set; }
            public bool RollbackPending { get; set; }
            public string RollbackStatus { get; set; }
        }

        private static int? FindClosestOpenConnectorId(MEPCurve curve, XYZ targetFeet, int? excludeConnectorId)
        {
            Connector best = null;
            double bestDist = double.MaxValue;
            foreach (Connector c in MepHelpers.GetConnectors(curve))
            {
                if (c == null || c.IsConnected) continue;
                if (excludeConnectorId.HasValue && c.Id == excludeConnectorId.Value) continue;
                double d = c.Origin.DistanceTo(targetFeet);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = c;
                }
            }
            return best?.Id;
        }

        private static Connector FindConnectorById(Element el, int connectorId)
        {
            if (el == null) return null;
            foreach (Connector c in MepHelpers.GetConnectors(el))
            {
                if (c != null && c.Id == connectorId)
                    return c;
            }
            return null;
        }

        private static EndpointConnectorSnapshot BuildConnectorSnapshot(Document doc, ElementId ownerId, int connectorId)
        {
            Element owner = doc.GetElement(ownerId);
            Connector c = FindConnectorById(owner, connectorId);
            if (c == null) return null;

            long ownerLongId = RevitCompat.GetIdValue(ownerId);
            var pointMm = new Vec3Mm(
                UnitConverter.FeetToMm(c.Origin.X, 4),
                UnitConverter.FeetToMm(c.Origin.Y, 4),
                UnitConverter.FeetToMm(c.Origin.Z, 4));

            var peers = new List<EndpointConnectorPeer>();
            try
            {
                if (c.IsConnected && c.AllRefs != null)
                {
                    foreach (Connector other in c.AllRefs)
                    {
                        if (other?.Owner == null || other.Owner is MEPSystem) continue;
                        long otherOwnerId = RevitCompat.GetIdValue(other.Owner.Id);
                        if (otherOwnerId == ownerLongId && other.Id == c.Id) continue;

                        peers.Add(new EndpointConnectorPeer(
                            otherOwnerId,
                            other.Id,
                            new Vec3Mm(
                                UnitConverter.FeetToMm(other.Origin.X, 4),
                                UnitConverter.FeetToMm(other.Origin.Y, 4),
                                UnitConverter.FeetToMm(other.Origin.Z, 4))));
                    }
                }
            }
            catch { }

            return new EndpointConnectorSnapshot(ownerLongId, c.Id, pointMm, peers);
        }

        private static EndConnectAttempt TryConnectLegEnd(
            Document doc,
            Element existingElement,
            int existingConnectorId,
            MEPCurve newLeg,
            int? legConnectorId)
        {
            if (!legConnectorId.HasValue)
                return new EndConnectAttempt { Committed = false, FailReason = "no open connector found on route leg" };

            Connector existingEnd = FindConnectorById(existingElement, existingConnectorId);
            Connector legEnd = FindConnectorById(newLeg, legConnectorId.Value);
            if (existingEnd == null || legEnd == null)
                return new EndConnectAttempt { Committed = false, FailReason = "endpoint connector not found" };

            if (existingEnd.IsConnected || legEnd.IsConnected)
                return new EndConnectAttempt { Committed = false, FailReason = "connector is already connected" };

            using (var st = new SubTransaction(doc))
            {
                TransactionStatus startStatus = st.Start();
                if (startStatus != TransactionStatus.Started)
                    return new EndConnectAttempt { Committed = false, FailReason = $"SubTransaction failed to start (status: {startStatus})" };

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
                        if (fit == null)
                        {
                            TransactionStatus rbStatus = st.RollBack();
                            if (rbStatus != TransactionStatus.RolledBack)
                            {
                                return new EndConnectAttempt
                                {
                                    Committed = false,
                                    RollbackPending = true,
                                    RollbackStatus = rbStatus.ToString(),
                                    FailReason = "Revit returned null elbow fitting"
                                };
                            }
                            return new EndConnectAttempt { Committed = false, FailReason = "Revit returned null elbow fitting" };
                        }
                    }

                    long? fitId = fit != null ? (long?)RevitCompat.GetIdValue(fit.Id) : null;
                    TransactionStatus commitStatus = st.Commit();
                    if (commitStatus != TransactionStatus.Committed)
                    {
                        return new EndConnectAttempt
                        {
                            Committed = false,
                            FailReason = $"SubTransaction commit returned {commitStatus}"
                        };
                    }

                    return new EndConnectAttempt { Committed = true, NewFittingId = fitId };
                }
                catch (Exception ex)
                {
                    if (st.GetStatus() == TransactionStatus.Started)
                    {
                        TransactionStatus rbStatus = st.RollBack();
                        if (rbStatus != TransactionStatus.RolledBack)
                        {
                            return new EndConnectAttempt
                            {
                                Committed = false,
                                RollbackPending = true,
                                RollbackStatus = rbStatus.ToString(),
                                FailReason = ex.Message
                            };
                        }
                    }
                    return new EndConnectAttempt { Committed = false, FailReason = ex.Message };
                }
            }
        }
    }
}
