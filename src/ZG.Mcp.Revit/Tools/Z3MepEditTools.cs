using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using ZG.Mcp.Core;
using ZG.Mcp.Revit.Compat;
using ZG.Mcp.Revit.Dispatch;

namespace ZG.Mcp.Revit.Tools
{
    public static class Z3MepEditTools
    {
        public static void RegisterAll(ToolRegistry registry, RevitDispatcher dispatcher)
        {
            Register(registry, dispatcher, Z3ToolSchemas.ConnectElements, HandleConnectElements);
            Register(registry, dispatcher, Z3ToolSchemas.Disconnect, HandleDisconnect);
            Register(registry, dispatcher, Z3ToolSchemas.PlaceMepEquipment, (ui, a) => HandlePlaceMepFamily(ui, a, MepPlacementKind.Equipment));
            Register(registry, dispatcher, Z3ToolSchemas.PlaceFixtures, (ui, a) => HandlePlaceMepFamily(ui, a, MepPlacementKind.Fixture));
            Register(registry, dispatcher, Z3ToolSchemas.PlaceTerminals, (ui, a) => HandlePlaceMepFamily(ui, a, MepPlacementKind.Terminal));
            Register(registry, dispatcher, Z3ToolSchemas.SizeAndSlope, HandleSizeAndSlope);
            Register(registry, dispatcher, Z3ToolSchemas.Insulate, HandleInsulate);
            Register(registry, dispatcher, Z3ToolSchemas.PlaceSupports, HandlePlaceSupports);
        }

        private enum MepPlacementKind { Equipment, Fixture, Terminal }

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
        // 5. connect_elements
        // =====================================================================
        private static ToolResult HandleConnectElements(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            long? id1 = args?["firstId"]?.Value<long?>();
            long? id2 = args?["secondId"]?.Value<long?>();
            long? id3 = args?["thirdId"]?.Value<long?>();
            if (!id1.HasValue || !id2.HasValue)
                return ToolResult.Error("INVALID_PARAMS", "Provide 'firstId' and 'secondId'.", "Pass two MEP element ids.");

            Element e1 = doc.GetElement(RevitCompat.CreateElementId(id1.Value));
            Element e2 = doc.GetElement(RevitCompat.CreateElementId(id2.Value));
            Element e3 = id3.HasValue ? doc.GetElement(RevitCompat.CreateElementId(id3.Value)) : null;

            if (e1 == null || e2 == null || (id3.HasValue && e3 == null))
                return ToolResult.Error("NOT_FOUND", "One or more specified MEP elements were not found.", "Verify ids with find_elements.");

            var checkIds = new List<ElementId> { e1.Id, e2.Id };
            if (e3 != null) checkIds.Add(e3.Id);
            if (!RevitModellingHelpers.CheckWorksharingEditable(doc, checkIds, out ToolResult wsErr))
                return wsErr;

            XYZ nearPt = RevitModellingHelpers.TryParseVec3Mm(args?["nearPointMm"], out Vec3Mm npMm)
                ? RevitModellingHelpers.ToXyzFeet(npMm)
                : null;

            int? c1Idx = args?["firstConnector"]?.Value<int?>();
            int? c2Idx = args?["secondConnector"]?.Value<int?>();

            // Choose closest pair of open connectors when nearPt and explicit indices are omitted.
            Connector c1, c2;
            if (!c1Idx.HasValue && !c2Idx.HasValue && nearPt == null)
            {
                if (!TryFindClosestOpenPair(e1, e2, out c1, out c2, out string pairErr))
                    return ToolResult.Error("NO_OPEN_CONNECTOR", pairErr, "Disconnect an existing connector or verify both elements have open ends.");
            }
            else
            {
                c1 = MepHelpers.ResolveOpenConnector(e1, c1Idx, nearPt, out string e1Err);
                if (c1 == null) return ToolResult.Error("NO_OPEN_CONNECTOR", e1Err, "Check connectors with get_element.");
                c2 = MepHelpers.ResolveOpenConnector(e2, c2Idx, nearPt ?? c1.Origin, out string e2Err);
                if (c2 == null) return ToolResult.Error("NO_OPEN_CONNECTOR", e2Err, "Check connectors with get_element.");
            }

            if (c1.Domain != c2.Domain)
            {
                return ToolResult.Error(
                    "DOMAIN_MISMATCH",
                    $"Cannot connect {c1.Domain} (element {id1.Value}) to {c2.Domain} (element {id2.Value}).",
                    "Connect elements belonging to the same MEP domain.");
            }

            string strategy = (args?["fitting"]?.Value<string>() ?? "auto").Trim().ToLowerInvariant();
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            return RevitTransactionHelper.RunWrite(doc, $"ZG: connect {id1.Value} and {id2.Value}", dryRun, warnings =>
            {
                string usedMethod;
                long? fittingId = null;

                if (strategy == "tee" || e3 != null)
                {
                    if (e3 == null)
                        return ToolResult.Error("INVALID_PARAMS", "Tee fitting requires 'thirdId' (branch element).", "Provide firstId, secondId (main), and thirdId (branch).");

                    Connector c3 = MepHelpers.ResolveOpenConnector(e3, null, c1.Origin, out string e3Err);
                    if (c3 == null) return ToolResult.Error("NO_OPEN_CONNECTOR", e3Err, "Verify thirdId has an open connector.");

                    try
                    {
                        FamilyInstance tee = doc.Create.NewTeeFitting(c1, c2, c3);
                        fittingId = tee != null ? (long?)RevitCompat.GetIdValue(tee.Id) : null;
                        usedMethod = "tee";
                    }
                    catch (Exception ex)
                    {
                        return ToolResult.Error("NO_FITTING", $"Failed to create tee fitting: {ex.Message}", "Check tee routing preferences and connector alignment.");
                    }
                }
                else
                {
                    if (strategy == "auto")
                    {
                        strategy = ChooseAutoConnectionStrategy(c1, c2);
                    }

                    try
                    {
                        switch (strategy)
                        {
                            case "direct":
                                c1.ConnectTo(c2);
                                usedMethod = "direct";
                                break;
                            case "union":
                                FamilyInstance u = doc.Create.NewUnionFitting(c1, c2);
                                fittingId = u != null ? (long?)RevitCompat.GetIdValue(u.Id) : null;
                                usedMethod = "union";
                                break;
                            case "transition":
                                FamilyInstance tr = doc.Create.NewTransitionFitting(c1, c2);
                                fittingId = tr != null ? (long?)RevitCompat.GetIdValue(tr.Id) : null;
                                usedMethod = "transition";
                                break;
                            case "elbow":
                                FamilyInstance el = doc.Create.NewElbowFitting(c1, c2);
                                fittingId = el != null ? (long?)RevitCompat.GetIdValue(el.Id) : null;
                                usedMethod = "elbow";
                                break;
                            default:
                                return ToolResult.Error("INVALID_PARAMS", $"Unknown fitting strategy '{strategy}'.", "Use auto, direct, union, transition, elbow, or tee.");
                        }
                    }
                    catch (Exception ex)
                    {
                        return ToolResult.Error(
                            "CONNECT_FAILED",
                            $"Could not connect via '{strategy}': {ex.Message}",
                            "Check Routing Preferences, connector alignment, or use route_between for offset open ends.");
                    }
                }

                var data = new JObject
                {
                    ["firstId"] = id1.Value,
                    ["secondId"] = id2.Value,
                    ["method"] = usedMethod,
                    ["fittingId"] = fittingId.HasValue ? (JToken)fittingId.Value : JValue.CreateNull()
                };
                if (fittingId.HasValue) data["ids"] = new JArray(fittingId.Value);

                return ToolResult.Ok(
                    $"Connected {id1.Value} and {id2.Value} using '{usedMethod}'" + (fittingId.HasValue ? $" (fitting id {fittingId.Value})." : "."),
                    data,
                    warnings);
            });
        }

        // =====================================================================
        // 6. disconnect
        // =====================================================================
        private static ToolResult HandleDisconnect(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            long? id1 = args?["firstId"]?.Value<long?>();
            long? id2 = args?["secondId"]?.Value<long?>();
            if (!id1.HasValue)
                return ToolResult.Error("INVALID_PARAMS", "Provide 'firstId'.", "Pass an MEP element id to disconnect.");

            Element e1 = doc.GetElement(RevitCompat.CreateElementId(id1.Value));
            if (e1 == null) return ToolResult.Error("NOT_FOUND", $"Element {id1.Value} not found.", "Verify id with find_elements.");

            var checkIds = new List<ElementId> { e1.Id };
            if (id2.HasValue) checkIds.Add(RevitCompat.CreateElementId(id2.Value));
            if (!RevitModellingHelpers.CheckWorksharingEditable(doc, checkIds, out ToolResult wsErr))
                return wsErr;

            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            return RevitTransactionHelper.RunWrite(doc, $"ZG: disconnect element {id1.Value}", dryRun, warnings =>
            {
                int disconnectedCount = 0;
                foreach (Connector c in MepHelpers.GetConnectors(e1))
                {
                    if (!c.IsConnected) continue;
                    var refs = new List<Connector>();
                    foreach (Connector other in c.AllRefs)
                    {
                        if (other?.Owner == null || other.Owner is MEPSystem) continue;
                        long otherId = RevitCompat.GetIdValue(other.Owner.Id);
                        if (otherId == id1.Value) continue;
                        if (id2.HasValue && otherId != id2.Value) continue;
                        refs.Add(other);
                    }
                    foreach (Connector r in refs)
                    {
                        c.DisconnectFrom(r);
                        disconnectedCount++;
                    }
                }

                return ToolResult.Ok(
                    $"Disconnected {disconnectedCount} connector link(s) on element {id1.Value}.",
                    new JObject
                    {
                        ["firstId"] = id1.Value,
                        ["secondId"] = id2.HasValue ? (JToken)id2.Value : JValue.CreateNull(),
                        ["disconnectedCount"] = disconnectedCount
                    },
                    warnings);
            });
        }

        // =====================================================================
        // 7-9. place_mep_equipment / place_fixtures / place_terminals
        // =====================================================================
        private static ToolResult HandlePlaceMepFamily(UIApplication uiApp, JObject args, MepPlacementKind kind)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            if (!RevitModellingHelpers.TryParseVec3Mm(args?["pointMm"], out Vec3Mm ptMm))
                return ToolResult.Error("INVALID_PARAMS", "Provide 'pointMm': [x,y,z] in mm.", "Pass a 3D placement point in mm.");

            BuiltInCategory[] allowedCats;
            string kindLabel;
            switch (kind)
            {
                case MepPlacementKind.Equipment:
#if !REVIT2022
                    allowedCats = new[] { BuiltInCategory.OST_MechanicalEquipment, BuiltInCategory.OST_ElectricalEquipment, BuiltInCategory.OST_PlumbingEquipment };
#else
                    allowedCats = new[] { BuiltInCategory.OST_MechanicalEquipment, BuiltInCategory.OST_ElectricalEquipment };
#endif
                    kindLabel = "MEP equipment";
                    break;
                case MepPlacementKind.Fixture:
                    allowedCats = new[] { BuiltInCategory.OST_PlumbingFixtures, BuiltInCategory.OST_LightingFixtures, BuiltInCategory.OST_Sprinklers, BuiltInCategory.OST_ElectricalFixtures };
                    kindLabel = "MEP fixture";
                    break;
                default:
                    allowedCats = new[] { BuiltInCategory.OST_DuctTerminal };
                    kindLabel = "air terminal";
                    break;
            }

            var allowedSet = new HashSet<long>(allowedCats.Select(c => (long)c));
            FamilySymbol symbol = RevitModellingHelpers.ResolveElementType<FamilySymbol>(
                doc,
                args?["typeId"]?.Value<long?>(),
                args?["type"]?.Value<string>(),
                allowedCats.Length == 1 ? (BuiltInCategory?)allowedCats[0] : null,
                out ToolResult symErr,
                predicate: allowedCats.Length == 1 ? null : (Func<FamilySymbol, bool>)(fs => fs.Category != null && allowedSet.Contains(RevitCompat.GetIdValue(fs.Category.Id))));
            if (symbol == null) return symErr;

            Level level = RevitModellingHelpers.ResolveLevel(doc, args?["levelId"]?.Value<long?>(), args?["level"]?.Value<string>(), out ToolResult lvlErr);
            if (level == null) return lvlErr;

            double? elevOffsetMm = args?["elevationOffsetMm"]?.Value<double?>();
            double rotDeg = args?["rotationDeg"]?.Value<double?>() ?? 0.0;
            long? hostIdVal = args?["hostId"]?.Value<long?>();
            long? connectToIdVal = args?["connectToId"]?.Value<long?>();
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            Element hostEl = null;
            if (hostIdVal.HasValue)
            {
                hostEl = doc.GetElement(RevitCompat.CreateElementId(hostIdVal.Value));
                if (hostEl == null)
                    return ToolResult.Error("NOT_FOUND", $"Host element {hostIdVal.Value} not found.", "Verify hostId with find_elements.");
            }

            Element connectTarget = null;
            if (connectToIdVal.HasValue)
            {
                connectTarget = doc.GetElement(RevitCompat.CreateElementId(connectToIdVal.Value));
                if (connectTarget == null)
                    return ToolResult.Error("NOT_FOUND", $"connectToId {connectToIdVal.Value} not found.", "Verify connectToId with find_elements.");
                if (!RevitModellingHelpers.CheckWorksharingEditable(doc, new[] { connectTarget.Id }, out ToolResult wsErr))
                    return wsErr;
            }

            return RevitTransactionHelper.RunWrite(doc, $"ZG: place {kindLabel} '{symbol.Name}'", dryRun, warnings =>
            {
                if (!symbol.IsActive)
                {
                    symbol.Activate();
                    doc.Regenerate();
                }

                XYZ ptFeet = elevOffsetMm.HasValue
                    ? new XYZ(UnitConverter.MmToFeet(ptMm.X), UnitConverter.MmToFeet(ptMm.Y), level.Elevation + UnitConverter.MmToFeet(elevOffsetMm.Value))
                    : RevitModellingHelpers.ToXyzFeet(ptMm);

                FamilyInstance inst;
                if (hostEl is HostObject hostObj)
                {
                    // Place on bottom face for ceilings/floors, or host directly if not face-based.
                    IList<Reference> bottomFaces = null;
                    try { bottomFaces = HostObjectUtils.GetBottomFaces(hostObj); } catch { }
                    if (bottomFaces != null && bottomFaces.Count > 0)
                    {
                        inst = doc.Create.NewFamilyInstance(bottomFaces[0], ptFeet, XYZ.BasisX, symbol);
                    }
                    else
                    {
                        inst = doc.Create.NewFamilyInstance(ptFeet, symbol, hostEl, level, StructuralType.NonStructural);
                    }
                }
                else
                {
                    inst = doc.Create.NewFamilyInstance(ptFeet, symbol, level, StructuralType.NonStructural);
                    if (elevOffsetMm.HasValue)
                    {
                        Parameter ep = inst.get_Parameter(BuiltInParameter.INSTANCE_ELEVATION_PARAM)
                            ?? inst.get_Parameter(BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM);
                        if (ep != null && !ep.IsReadOnly)
                            ep.Set(UnitConverter.MmToFeet(elevOffsetMm.Value));
                    }
                }

                if (Math.Abs(rotDeg) > 1e-6)
                {
                    Line axis = Line.CreateBound(ptFeet, ptFeet + XYZ.BasisZ);
                    ElementTransformUtils.RotateElement(doc, inst.Id, axis, UnitConverter.DegreesToRadians(rotDeg));
                }

                bool connected = false;
                if (connectTarget != null)
                {
                    doc.Regenerate();
                    if (TryFindClosestOpenPair(inst, connectTarget, out Connector cNew, out Connector cTarget, out string pairErr))
                    {
                        try
                        {
                            string autoStrat = ChooseAutoConnectionStrategy(cNew, cTarget);
                            if (autoStrat == "direct") cNew.ConnectTo(cTarget);
                            else if (autoStrat == "elbow") doc.Create.NewElbowFitting(cNew, cTarget);
                            else if (autoStrat == "transition") doc.Create.NewTransitionFitting(cNew, cTarget);
                            else cNew.ConnectTo(cTarget);
                            connected = true;
                        }
                        catch (Exception ex)
                        {
                            warnings.Add($"Placed element, but auto-connect to {connectToIdVal.Value} failed: {ex.Message}");
                        }
                    }
                    else
                    {
                        warnings.Add($"Placed element, but could not auto-connect: {pairErr}");
                    }
                }

                long iid = RevitCompat.GetIdValue(inst.Id);
                return ToolResult.Ok(
                    $"Placed {kindLabel} '{RevitModellingHelpers.FormatTypeLabel(symbol)}' (id {iid}).",
                    new JObject
                    {
                        ["ids"] = new JArray(iid),
                        ["id"] = iid,
                        ["type"] = RevitModellingHelpers.FormatTypeLabel(symbol),
                        ["category"] = inst.Category?.Name,
                        ["level"] = level.Name,
                        ["connected"] = connected
                    },
                    warnings);
            });
        }

        // =====================================================================
        // 10. size_and_slope
        // =====================================================================
        private static ToolResult HandleSizeAndSlope(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            if (!RevitModellingHelpers.TryParseElementIds(args?["elementIds"], "elementIds", out List<ElementId> seedIds, out _, out ToolResult idErr))
                return idErr;
            if (seedIds.Count == 0)
                return ToolResult.Error("INVALID_PARAMS", "Provide a non-empty 'elementIds' array.", "Pass pipe/duct/tray/conduit ids.");

            var missingSeeds = seedIds.Where(id => doc.GetElement(id) == null).Select(RevitCompat.GetIdValue).ToList();
            if (missingSeeds.Count > 0)
                return RevitModellingHelpers.BuildMissingElementsError(missingSeeds, "elementIds");

            bool wholeRun = args?["wholeRun"]?.Value<bool?>() ?? false;
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            if (!MepHelpers.TryResolveSizeArgs(args, allowRect: true, requireSize: false, out MepSizeSpec size, out ToolResult sizeErr))
                return sizeErr;

            double? slopePermilleArg = args?["slopePermille"]?.Value<double?>();
            double? slopePercentArg = args?["slopePercent"]?.Value<double?>();
            bool hasSlope = slopePermilleArg.HasValue || slopePercentArg.HasValue;
            double slopePermille = MepMath.ResolveSlopePermille(slopePermilleArg, slopePercentArg);

            if (size == null && !hasSlope)
                return ToolResult.Error("INVALID_PARAMS", "Provide a target size and/or slopePermille/slopePercent.", "Example: {\"elementIds\":[12345],\"size\":\"Ø100\",\"slopePermille\":-10}.");

            var curves = new List<MEPCurve>();
            if (wholeRun)
            {
                Element startEl = doc.GetElement(seedIds[0]);
                List<Element> walked = MepHelpers.WalkConnectedElements(doc, startEl, 500, out _, out _);
                foreach (Element e in walked)
                {
                    if (e is MEPCurve mc) curves.Add(mc);
                }
            }
            else
            {
                foreach (ElementId id in seedIds)
                {
                    if (doc.GetElement(id) is MEPCurve mc) curves.Add(mc);
                    else return ToolResult.Error("INVALID_ELEMENT", $"Element {RevitCompat.GetIdValue(id)} is not a pipe, duct, cable tray, or conduit.", "Pass MEPCurve element ids.");
                }
            }

            if (curves.Count == 0)
                return ToolResult.Error("NOT_FOUND", "No MEP segments found to update.", "Verify elementIds.");

            if (!RevitModellingHelpers.CheckBatchLimit(curves.Count, "MEP segments", out ToolResult batchErr))
                return batchErr;

            List<SlopedPipeUpdate> slopePlan = null;
            var pipesById = new Dictionary<long, Pipe>();
            if (hasSlope)
            {
                var pipes = curves.OfType<Pipe>().ToList();
                if (pipes.Count == 0)
                {
                    return ToolResult.Error(
                        "INVALID_ELEMENT",
                        "Slope can only be applied to Pipe elements, but none of the selected segments are pipes.",
                        "Select Pipe element(s) or omit slopePermille/slopePercent.");
                }

                var selectedPipeIds = new HashSet<long>(pipes.Select(p => RevitCompat.GetIdValue(p.Id)));
                var pipeInputs = new List<PipeSegmentInput>();
                foreach (Pipe pipe in pipes)
                {
                    long pid = RevitCompat.GetIdValue(pipe.Id);
                    pipesById[pid] = pipe;
                    if (!(pipe.Location is LocationCurve lc) || !(lc.Curve is Line line))
                        continue;

                    XYZ p0 = line.GetEndPoint(0);
                    XYZ p1 = line.GetEndPoint(1);
                    var v0 = new Vec3Mm(UnitConverter.FeetToMm(p0.X, 4), UnitConverter.FeetToMm(p0.Y, 4), UnitConverter.FeetToMm(p0.Z, 4));
                    var v1 = new Vec3Mm(UnitConverter.FeetToMm(p1.X, 4), UnitConverter.FeetToMm(p1.Y, 4), UnitConverter.FeetToMm(p1.Z, 4));
                    List<long> conn0 = MepHelpers.GetConnectedPipeIdsAtEnd(pipe, p0, selectedPipeIds);
                    List<long> conn1 = MepHelpers.GetConnectedPipeIdsAtEnd(pipe, p1, selectedPipeIds);
                    pipeInputs.Add(new PipeSegmentInput(pid, v0, v1, conn0, conn1));
                }

                if (!SlopeRunPlanner.TryPlan(pipeInputs, slopePermille, out slopePlan, out ToolResult planErr))
                    return planErr;
            }

            if (!RevitModellingHelpers.CheckWorksharingEditable(doc, curves.Select(c => c.Id), out ToolResult wsErr))
                return wsErr;

            return RevitTransactionHelper.RunWrite(doc, $"ZG: size/slope {curves.Count} MEP segment(s)", dryRun, warnings =>
            {
                int sizedCount = 0;
                int slopedCount = 0;
                var sizeErrors = new JArray();
                var slopeErrors = new JArray();

                if (size != null)
                {
                    foreach (MEPCurve c in curves)
                    {
                        if (MepHelpers.TryApplyCurveSize(c, size, out string sizeFail))
                        {
                            sizedCount++;
                        }
                        else
                        {
                            sizeErrors.Add(new JObject
                            {
                                ["id"] = RevitCompat.GetIdValue(c.Id),
                                ["reason"] = sizeFail
                            });
                        }
                    }
                }

                if (hasSlope && slopePlan != null)
                {
                    foreach (SlopedPipeUpdate upd in slopePlan)
                    {
                        if (!pipesById.TryGetValue(upd.Id, out Pipe pipe) || !(pipe.Location is LocationCurve lc))
                            continue;
                        try
                        {
                            XYZ newStart = RevitModellingHelpers.ToXyzFeet(upd.NewStartMm);
                            XYZ newEnd = RevitModellingHelpers.ToXyzFeet(upd.NewEndMm);
                            lc.Curve = Line.CreateBound(newStart, newEnd);
                            slopedCount++;
                        }
                        catch (Exception ex)
                        {
                            slopeErrors.Add(new JObject
                            {
                                ["id"] = upd.Id,
                                ["reason"] = ex.Message
                            });
                        }
                    }
                }

                if (sizeErrors.Count > 0)
                    warnings.Add($"{sizeErrors.Count} segment(s) could not be resized (see data.sizeErrors).");
                if (slopeErrors.Count > 0)
                    warnings.Add($"{slopeErrors.Count} pipe(s) could not be sloped (see data.slopeErrors).");

                if (sizedCount == 0 && slopedCount == 0 && (sizeErrors.Count > 0 || slopeErrors.Count > 0))
                {
                    string firstReason = (sizeErrors.Count > 0 ? sizeErrors[0]["reason"] : slopeErrors[0]["reason"])?.Value<string>()
                        ?? "Revit rejected all requested size/slope updates.";
                    return ToolResult.Error(
                        "SIZE_SLOPE_FAILED",
                        $"0/{curves.Count} MEP segment(s) updated. First error: {firstReason}",
                        "Nothing was changed in the model. Check segment profile/read-only state and retry.",
                        new JObject
                        {
                            ["sizedCount"] = 0,
                            ["slopedCount"] = 0,
                            ["sizeErrors"] = sizeErrors,
                            ["slopeErrors"] = slopeErrors
                        });
                }

                return ToolResult.Ok(
                    $"Updated {curves.Count} MEP segment(s) (sized: {sizedCount}, sloped: {slopedCount}).",
                    new JObject
                    {
                        ["ids"] = new JArray(curves.Select(c => RevitCompat.GetIdValue(c.Id))),
                        ["sizedCount"] = sizedCount,
                        ["slopedCount"] = slopedCount,
                        ["slopePermille"] = hasSlope ? (JToken)slopePermille : JValue.CreateNull(),
                        ["sizeErrors"] = sizeErrors,
                        ["slopeErrors"] = slopeErrors
                    },
                    warnings);
            });
        }

        // =====================================================================
        // 14. insulate
        // =====================================================================
        private static ToolResult HandleInsulate(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            bool remove = args?["remove"]?.Value<bool?>() ?? false;
            double? thicknessMm = args?["thicknessMm"]?.Value<double?>();
            if (!remove && (!thicknessMm.HasValue || thicknessMm.Value <= 0.1))
                return ToolResult.Error("INVALID_PARAMS", "Provide positive 'thicknessMm' (or pass remove: true).", "Example: {\"elementIds\":[12345],\"thicknessMm\":25}.");

            string systemFilter = args?["system"]?.Value<string>()?.Trim();
            List<Element> targets = new List<Element>();

            if (!RevitModellingHelpers.TryParseElementIds(args?["elementIds"], "elementIds", out List<ElementId> explicitIds, out bool hasElemIds, out ToolResult idErr))
                return idErr;

            if (hasElemIds)
            {
                if (explicitIds.Count == 0)
                    return ToolResult.Error("INVALID_PARAMS", "'elementIds' was provided as an empty array; refusing to fall back to system filter.", "Provide at least one element id or omit 'elementIds'.");

                var missingIds = new List<long>();
                foreach (ElementId id in explicitIds)
                {
                    Element el = doc.GetElement(id);
                    if (el == null) missingIds.Add(RevitCompat.GetIdValue(id));
                    else targets.Add(el);
                }
                if (missingIds.Count > 0)
                    return RevitModellingHelpers.BuildMissingElementsError(missingIds, "elementIds");
            }
            else if (!string.IsNullOrEmpty(systemFilter))
            {
                foreach (MEPCurve mc in new FilteredElementCollector(doc).OfClass(typeof(MEPCurve)).Cast<MEPCurve>())
                {
                    if (!(mc is Pipe) && !(mc is Duct)) continue;
                    string sName = MepHelpers.GetMepSystemName(mc);
                    if (!string.IsNullOrEmpty(sName) && sName.IndexOf(systemFilter, StringComparison.OrdinalIgnoreCase) >= 0)
                        targets.Add(mc);
                }
            }
            else
            {
                return ToolResult.Error("INVALID_PARAMS", "Provide 'elementIds' or 'system'.", "Pass pipe/duct elementIds or an existing system name.");
            }

            if (targets.Count == 0)
                return ToolResult.Error("NOT_FOUND", "No matching pipe/duct elements found to insulate.", "Provide valid elementIds or an existing system name.");

            if (!RevitModellingHelpers.CheckBatchLimit(targets.Count, "insulated elements", out ToolResult batchErr))
                return batchErr;

            if (!RevitModellingHelpers.CheckWorksharingEditable(doc, targets.Select(t => t.Id), out ToolResult wsErr))
                return wsErr;

            string insTypeName = args?["insulationType"]?.Value<string>();
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            return RevitTransactionHelper.RunWrite(doc, $"ZG: {(remove ? "remove" : "apply")} insulation on {targets.Count} element(s)", dryRun, warnings =>
            {
                var createdIds = new JArray();
                int removedCount = 0;

                PipeInsulationType pipeInsType = null;
                DuctInsulationType ductInsType = null;

                foreach (Element el in targets)
                {
                    ICollection<ElementId> existing = InsulationLiningBase.GetInsulationIds(doc, el.Id);
                    if (existing != null && existing.Count > 0)
                    {
                        doc.Delete(existing);
                        removedCount += existing.Count;
                    }

                    if (remove) continue;

                    bool isPipe = el is Pipe ||
                        (el.Category != null && (RevitCompat.GetIdValue(el.Category.Id) == (long)BuiltInCategory.OST_PipeFitting ||
                                                 RevitCompat.GetIdValue(el.Category.Id) == (long)BuiltInCategory.OST_PipeAccessory));

                    if (isPipe)
                    {
                        if (pipeInsType == null)
                        {
                            pipeInsType = RevitModellingHelpers.ResolveElementType<PipeInsulationType>(doc, null, insTypeName, null, out ToolResult piErr);
                            if (pipeInsType == null) return piErr;
                        }
                        PipeInsulation pi = PipeInsulation.Create(doc, el.Id, pipeInsType.Id, UnitConverter.MmToFeet(thicknessMm.Value));
                        createdIds.Add(RevitCompat.GetIdValue(pi.Id));
                    }
                    else
                    {
                        if (ductInsType == null)
                        {
                            ductInsType = RevitModellingHelpers.ResolveElementType<DuctInsulationType>(doc, null, insTypeName, null, out ToolResult diErr);
                            if (ductInsType == null) return diErr;
                        }
                        DuctInsulation di = DuctInsulation.Create(doc, el.Id, ductInsType.Id, UnitConverter.MmToFeet(thicknessMm.Value));
                        createdIds.Add(RevitCompat.GetIdValue(di.Id));
                    }
                }

                return ToolResult.Ok(
                    remove
                        ? $"Removed {removedCount} insulation element(s) across {targets.Count} target(s)."
                        : $"Applied {thicknessMm.Value} mm insulation to {createdIds.Count} element(s).",
                    new JObject
                    {
                        ["ids"] = createdIds,
                        ["insulatedCount"] = createdIds.Count,
                        ["removedCount"] = removedCount
                    },
                    warnings);
            });
        }

        // =====================================================================
        // 15. place_supports (generic point-based hanger/support placement)
        // =====================================================================
        private static ToolResult HandlePlaceSupports(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            if (!RevitModellingHelpers.TryParseElementIds(args?["elementIds"], "elementIds", out List<ElementId> seedIds, out _, out ToolResult idErr))
                return idErr;
            if (seedIds.Count == 0)
                return ToolResult.Error("INVALID_PARAMS", "Provide a non-empty 'elementIds' array.", "Pass pipe or duct element ids.");

            var missingIds = seedIds.Where(id => doc.GetElement(id) == null).Select(RevitCompat.GetIdValue).ToList();
            if (missingIds.Count > 0)
                return RevitModellingHelpers.BuildMissingElementsError(missingIds, "elementIds");

            // Resolve generic support/hanger FamilySymbol; on error list loaded families containing "hanger" or "support".
            long? supTypeId = args?["supportTypeId"]?.Value<long?>();
            string supTypeName = args?["supportType"]?.Value<string>()?.Trim();
            FamilySymbol supportSymbol = ResolveSupportSymbol(doc, supTypeId, supTypeName, out ToolResult symErr);
            if (supportSymbol == null) return symErr;

            bool wholeRun = args?["wholeRun"]?.Value<bool?>() ?? false;
            double? spacingOverrideMm = args?["spacingMm"]?.Value<double?>();
            double exclusionMm = args?["exclusionMm"]?.Value<double?>() ?? 300.0;
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            Level overrideLevel = !string.IsNullOrWhiteSpace(args?["level"]?.Value<string>())
                ? RevitModellingHelpers.ResolveLevel(doc, null, args?["level"]?.Value<string>(), out ToolResult lvlErr)
                : null;
            if (!string.IsNullOrWhiteSpace(args?["level"]?.Value<string>()) && overrideLevel == null)
                return RevitModellingHelpers.ResolveLevel(doc, null, args?["level"]?.Value<string>(), out ToolResult e2) == null ? e2 : null;

            var segments = new List<MEPCurve>();
            if (wholeRun)
            {
                Element startEl = doc.GetElement(seedIds[0]);
                if (startEl == null) return ToolResult.Error("NOT_FOUND", $"Element {RevitCompat.GetIdValue(seedIds[0])} not found.", "Verify elementIds.");
                foreach (Element e in MepHelpers.WalkConnectedElements(doc, startEl, 500, out _, out _))
                {
                    if (e is Pipe || e is Duct) segments.Add((MEPCurve)e);
                }
            }
            else
            {
                foreach (ElementId id in seedIds)
                {
                    if (doc.GetElement(id) is MEPCurve mc && (mc is Pipe || mc is Duct))
                        segments.Add(mc);
                }
            }

            if (segments.Count == 0)
                return ToolResult.Error("NOT_FOUND", "No pipe or duct segments found for support placement.", "Pass Pipe or Duct element ids.");

            // Pre-plan all support points to enforce the 500-element batch cap before opening transaction.
            var planned = new List<(Vec3Mm PointMm, Level Level, double AngleRad, long SegmentId)>();
            Level fallbackLevel = overrideLevel ?? RevitModellingHelpers.ResolveLevel(doc, null, null, out _);

            foreach (MEPCurve seg in segments)
            {
                if (!(seg.Location is LocationCurve lc) || !(lc.Curve is Line line)) continue;
                XYZ p0 = line.GetEndPoint(0);
                XYZ p1 = line.GetEndPoint(1);
                var startMm = new Vec3Mm(UnitConverter.FeetToMm(p0.X, 4), UnitConverter.FeetToMm(p0.Y, 4), UnitConverter.FeetToMm(p0.Z, 4));
                var endMm = new Vec3Mm(UnitConverter.FeetToMm(p1.X, 4), UnitConverter.FeetToMm(p1.Y, 4), UnitConverter.FeetToMm(p1.Z, 4));

                double sizeMm = MepHelpers.GetCurveNominalSizeMm(seg);
                double spacing = spacingOverrideMm.HasValue && spacingOverrideMm.Value > 10.0
                    ? spacingOverrideMm.Value
                    : MepMath.LookupSupportSpacingMm(sizeMm, isDuct: seg is Duct);

                List<Vec3Mm> pts = MepMath.ComputeSupportPositions(startMm, endMm, spacing, exclusionMm);
                Level segLvl = overrideLevel
                    ?? (seg.ReferenceLevel ?? fallbackLevel);

                XYZ dir = (p1 - p0);
                double angle = Math.Atan2(dir.Y, dir.X);
                long segId = RevitCompat.GetIdValue(seg.Id);
                foreach (Vec3Mm pt in pts)
                {
                    planned.Add((pt, segLvl, angle, segId));
                }
            }

            if (!RevitModellingHelpers.CheckBatchLimit(planned.Count, "supports", out ToolResult batchErr))
                return batchErr;

            return RevitTransactionHelper.RunWrite(doc, $"ZG: place {planned.Count} MEP support(s)", dryRun, warnings =>
            {
                if (!supportSymbol.IsActive)
                {
                    supportSymbol.Activate();
                    doc.Regenerate();
                }

                var ids = new JArray();
                foreach (var item in planned)
                {
                    XYZ locFt = RevitModellingHelpers.ToXyzFeet(item.PointMm);
                    FamilyInstance sup = doc.Create.NewFamilyInstance(locFt, supportSymbol, item.Level, StructuralType.NonStructural);

                    double offsetFt = locFt.Z - item.Level.Elevation;
                    Parameter ep = sup.get_Parameter(BuiltInParameter.INSTANCE_ELEVATION_PARAM)
                        ?? sup.get_Parameter(BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM);
                    if (ep != null && !ep.IsReadOnly) ep.Set(offsetFt);

                    if (Math.Abs(item.AngleRad) > 1e-6)
                    {
                        Line axis = Line.CreateBound(locFt, locFt + XYZ.BasisZ);
                        ElementTransformUtils.RotateElement(doc, sup.Id, axis, item.AngleRad);
                    }

                    ids.Add(RevitCompat.GetIdValue(sup.Id));
                }

                return ToolResult.Ok(
                    $"Placed {ids.Count} support(s) ({RevitModellingHelpers.FormatTypeLabel(supportSymbol)}) across {segments.Count} segment(s).",
                    new JObject
                    {
                        ["ids"] = ids,
                        ["supportType"] = RevitModellingHelpers.FormatTypeLabel(supportSymbol),
                        ["segmentCount"] = segments.Count,
                        ["supportCount"] = ids.Count
                    },
                    warnings);
            });
        }

        private static FamilySymbol ResolveSupportSymbol(Document doc, long? typeId, string typeName, out ToolResult error)
        {
            error = null;
            var allSymbols = new FilteredElementCollector(doc)
                .OfClass(typeof(FamilySymbol))
                .Cast<FamilySymbol>()
                .Where(s => s != null)
                .ToList();

            var hangerCandidates = allSymbols
                .Where(s =>
                    (s.FamilyName != null && (s.FamilyName.IndexOf("hanger", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                              s.FamilyName.IndexOf("support", StringComparison.OrdinalIgnoreCase) >= 0)) ||
                    (s.Name != null && (s.Name.IndexOf("hanger", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                        s.Name.IndexOf("support", StringComparison.OrdinalIgnoreCase) >= 0)))
                .ToList();

            if (typeId.HasValue)
            {
                FamilySymbol byId = doc.GetElement(RevitCompat.CreateElementId(typeId.Value)) as FamilySymbol;
                if (byId != null) return byId;
            }
            else if (!string.IsNullOrWhiteSpace(typeName))
            {
                FamilySymbol match = allSymbols.FirstOrDefault(s =>
                    RevitModellingHelpers.FormatTypeLabel(s).Equals(typeName, StringComparison.OrdinalIgnoreCase) ||
                    s.Name.Equals(typeName, StringComparison.OrdinalIgnoreCase));
                if (match != null) return match;
            }
            else if (hangerCandidates.Count > 0)
            {
                return hangerCandidates[0];
            }

            List<string> suggestions = hangerCandidates.Count > 0
                ? ModellingMath.FindClosestNames(typeName, hangerCandidates.Select(RevitModellingHelpers.FormatTypeLabel), 8)
                : new List<string>();

            string fix = suggestions.Count > 0
                ? $"Loaded hanger/support families: {string.Join(", ", suggestions)}."
                : "No families with 'hanger' or 'support' in their name are loaded. Load a point-based MEP hanger/support family first.";

            error = ToolResult.Error(
                "SUPPORT_FAMILY_NOT_FOUND",
                string.IsNullOrWhiteSpace(typeName)
                    ? "No default hanger/support family found in the document."
                    : $"Support family type '{typeName}' not found.",
                fix);
            return null;
        }

        private static bool TryFindClosestOpenPair(Element e1, Element e2, out Connector best1, out Connector best2, out string error)
        {
            best1 = null;
            best2 = null;
            error = null;

            var open1 = MepHelpers.GetConnectors(e1).Where(c => !c.IsConnected).ToList();
            var open2 = MepHelpers.GetConnectors(e2).Where(c => !c.IsConnected).ToList();

            if (open1.Count == 0)
            {
                error = $"Element {RevitCompat.GetIdValue(e1.Id)} has no open connectors.";
                return false;
            }
            if (open2.Count == 0)
            {
                error = $"Element {RevitCompat.GetIdValue(e2.Id)} has no open connectors.";
                return false;
            }

            double bestDist = double.MaxValue;
            foreach (Connector a in open1)
            {
                foreach (Connector b in open2)
                {
                    double d = a.Origin.DistanceTo(b.Origin);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        best1 = a;
                        best2 = b;
                    }
                }
            }

            return best1 != null && best2 != null;
        }

        private static string ChooseAutoConnectionStrategy(Connector c1, Connector c2)
        {
            double distFt = c1.Origin.DistanceTo(c2.Origin);
            XYZ d1 = c1.CoordinateSystem.BasisZ;
            XYZ d2 = c2.CoordinateSystem.BasisZ;
            double dot = d1.DotProduct(d2);

            // Nearly opposing collinear connectors
            if (dot < -0.98)
            {
                if (!MepHelpers.ConnectorsMatchSizeAndShape(c1, c2))
                    return "transition";
                return distFt < UnitConverter.MmToFeet(2.0) ? "direct" : "union";
            }

            // Angled connectors -> elbow
            if (Math.Abs(dot) < 0.98)
                return "elbow";

            return "direct";
        }
    }
}
