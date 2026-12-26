using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using ZG.Mcp.Core;
using ZG.Mcp.Revit.Compat;
using ZG.Mcp.Revit.Dispatch;

namespace ZG.Mcp.Revit.Tools
{
    public static class Z2ModifyTools
    {
        public static void RegisterAll(ToolRegistry registry, RevitDispatcher dispatcher)
        {
            Register(registry, dispatcher, Z2ToolSchemas.ModifyElements, HandleModifyElements);
            Register(registry, dispatcher, Z2ToolSchemas.SetParameters, HandleSetParameters);
            Register(registry, dispatcher, Z2ToolSchemas.ChangeType, HandleChangeType);
            Register(registry, dispatcher, Z2ToolSchemas.JoinOrCut, HandleJoinOrCut);
            Register(registry, dispatcher, Z2ToolSchemas.DeleteElements, HandleDeleteElements);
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
        // 12. modify_elements (move, rotate, mirror, copy, array)
        // =====================================================================
        private static ToolResult HandleModifyElements(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            string op = args?["operation"]?.Value<string>()?.Trim().ToLowerInvariant();
            if (!RevitModellingHelpers.TryParseElementIds(args?["elementIds"], "elementIds", out List<ElementId> ids, out _, out ToolResult idErr))
                return idErr;
            if (ids.Count == 0)
                return ToolResult.Error("INVALID_PARAMS", "Provide a non-empty 'elementIds' array.", "Call find_elements to get valid element ids.");

            if (!RevitModellingHelpers.CheckBatchLimit(ids.Count, "elements", out ToolResult batchErr))
                return batchErr;

            var missingIds = ids.Where(id => doc.GetElement(id) == null).Select(RevitCompat.GetIdValue).ToList();
            if (missingIds.Count > 0)
                return RevitModellingHelpers.BuildMissingElementsError(missingIds, "elementIds");

            // Copy / mirror(copy=true) / array do not edit originals; move / rotate / mirror(copy=false) do.
            bool copyFlag = args?["copy"]?.Value<bool?>() ?? true;
            bool modifiesOriginals = op == "move" || op == "rotate" || (op == "mirror" && !copyFlag);
            if (modifiesOriginals && !RevitModellingHelpers.CheckWorksharingEditable(doc, ids, out ToolResult wsErr))
                return wsErr;

            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            if (op == "move" || op == "copy")
            {
                if (!RevitModellingHelpers.TryParseVec3Mm(args?["vectorMm"], out Vec3Mm vecMm))
                    return ToolResult.Error("INVALID_PARAMS", $"operation '{op}' requires 'vectorMm': [dx, dy, dz] in mm.", "Pass e.g. vectorMm: [1000, 0, 0].");

                XYZ vecFt = RevitModellingHelpers.ToXyzFeet(vecMm);
                return RevitTransactionHelper.RunWrite(doc, $"ZG: {op} {ids.Count} element(s)", dryRun, warnings =>
                {
                    if (op == "move")
                    {
                        ElementTransformUtils.MoveElements(doc, ids, vecFt);
                        return ToolResult.Ok(
                            $"Moved {ids.Count} element(s) by [{vecMm.X}, {vecMm.Y}, {vecMm.Z}] mm.",
                            new JObject
                            {
                                ["operation"] = "move",
                                ["ids"] = new JArray(ids.Select(RevitCompat.GetIdValue))
                            },
                            warnings);
                    }
                    else
                    {
                        ICollection<ElementId> newIds = ElementTransformUtils.CopyElements(doc, ids, vecFt);
                        var newIdArr = new JArray(newIds.Select(RevitCompat.GetIdValue));
                        return ToolResult.Ok(
                            $"Copied {ids.Count} element(s) by [{vecMm.X}, {vecMm.Y}, {vecMm.Z}] mm -> {newIds.Count} new element(s).",
                            new JObject
                            {
                                ["operation"] = "copy",
                                ["sourceIds"] = new JArray(ids.Select(RevitCompat.GetIdValue)),
                                ["ids"] = newIdArr,
                                ["newIds"] = newIdArr
                            },
                            warnings);
                    }
                });
            }

            if (op == "rotate")
            {
                if (!RevitModellingHelpers.TryParseVec3Mm(args?["originMm"], out Vec3Mm originMm))
                    return ToolResult.Error("INVALID_PARAMS", "rotate requires 'originMm': [x, y, z] in mm.", "Pass the pivot point in mm.");
                double? angleDeg = args?["angleDeg"]?.Value<double?>();
                if (!angleDeg.HasValue)
                    return ToolResult.Error("INVALID_PARAMS", "rotate requires 'angleDeg'.", "Pass angleDeg in degrees (e.g. 90).");

                Vec3Mm axisVec = RevitModellingHelpers.TryParseVec3Mm(args?["axis"], out Vec3Mm parsedAxis)
                    ? parsedAxis
                    : new Vec3Mm(0, 0, 1);

                XYZ dir = new XYZ(axisVec.X, axisVec.Y, axisVec.Z);
                if (dir.GetLength() < 1e-6)
                    return ToolResult.Error("INVALID_PARAMS", "Rotation 'axis' cannot be zero-length.", "Omit axis for vertical Z [0,0,1] or provide a non-zero vector.");

                XYZ originFt = RevitModellingHelpers.ToXyzFeet(originMm);
                Line axisLine = Line.CreateBound(originFt, originFt + dir.Normalize());
                double angleRad = UnitConverter.DegreesToRadians(angleDeg.Value);

                return RevitTransactionHelper.RunWrite(doc, $"ZG: rotate {ids.Count} element(s)", dryRun, warnings =>
                {
                    ElementTransformUtils.RotateElements(doc, ids, axisLine, angleRad);
                    return ToolResult.Ok(
                        $"Rotated {ids.Count} element(s) by {angleDeg.Value} deg.",
                        new JObject
                        {
                            ["operation"] = "rotate",
                            ["ids"] = new JArray(ids.Select(RevitCompat.GetIdValue)),
                            ["angleDeg"] = angleDeg.Value
                        },
                        warnings);
                });
            }

            if (op == "mirror")
            {
                if (!RevitModellingHelpers.TryParseVec3Mm(args?["originMm"], out Vec3Mm originMm) ||
                    !RevitModellingHelpers.TryParseVec3Mm(args?["planeNormal"], out Vec3Mm normalMm))
                {
                    return ToolResult.Error("INVALID_PARAMS", "mirror requires 'originMm' and 'planeNormal'.", "Pass e.g. originMm: [5000,0,0], planeNormal: [1,0,0].");
                }

                XYZ normal = new XYZ(normalMm.X, normalMm.Y, normalMm.Z);
                if (normal.GetLength() < 1e-6)
                    return ToolResult.Error("INVALID_PARAMS", "planeNormal cannot be zero-length.", "Use e.g. [1,0,0] or [0,1,0].");

                Plane plane = Plane.CreateByNormalAndOrigin(normal.Normalize(), RevitModellingHelpers.ToXyzFeet(originMm));

                return RevitTransactionHelper.RunWrite(doc, $"ZG: mirror {ids.Count} element(s)", dryRun, warnings =>
                {
                    IList<ElementId> newIds = ElementTransformUtils.MirrorElements(doc, ids, plane, copyFlag);
                    var newIdArr = new JArray(newIds.Select(RevitCompat.GetIdValue));
                    return ToolResult.Ok(
                        $"Mirrored {ids.Count} element(s) (copy={copyFlag}); returned {newIds.Count} id(s).",
                        new JObject
                        {
                            ["operation"] = "mirror",
                            ["copy"] = copyFlag,
                            ["ids"] = copyFlag ? newIdArr : new JArray(ids.Select(RevitCompat.GetIdValue)),
                            ["newIds"] = newIdArr
                        },
                        warnings);
                });
            }

            if (op == "array")
            {
                int count = args?["count"]?.Value<int?>() ?? 0;
                if (!RevitModellingHelpers.TryParseVec3Mm(args?["vectorMm"], out Vec3Mm stepMm))
                    return ToolResult.Error("INVALID_PARAMS", "array requires 'vectorMm' (spacing step per copy in mm).", "Pass e.g. count: 4, vectorMm: [3000, 0, 0].");

                if (!ModellingMath.TryComputeLinearArrayOffsets(count, stepMm, out List<Vec3Mm> offsetsMm, out string arrErr))
                    return ToolResult.Error("INVALID_PARAMS", arrErr, "Provide count >= 2 and non-zero vectorMm.");

                int totalNew = ids.Count * offsetsMm.Count;
                if (!RevitModellingHelpers.CheckBatchLimit(totalNew, "arrayed elements", out ToolResult arrBatchErr))
                    return arrBatchErr;

                return RevitTransactionHelper.RunWrite(doc, $"ZG: linear array {ids.Count} x {count}", dryRun, warnings =>
                {
                    var allNew = new JArray();
                    foreach (Vec3Mm off in offsetsMm)
                    {
                        ICollection<ElementId> copyIds = ElementTransformUtils.CopyElements(doc, ids, RevitModellingHelpers.ToXyzFeet(off));
                        foreach (ElementId cid in copyIds)
                            allNew.Add(RevitCompat.GetIdValue(cid));
                    }

                    return ToolResult.Ok(
                        $"Linearly arrayed {ids.Count} element(s) x {count} (step [{stepMm.X},{stepMm.Y},{stepMm.Z}] mm) -> {allNew.Count} new element(s).",
                        new JObject
                        {
                            ["operation"] = "array",
                            ["count"] = count,
                            ["sourceIds"] = new JArray(ids.Select(RevitCompat.GetIdValue)),
                            ["ids"] = allNew,
                            ["newIds"] = allNew
                        },
                        warnings);
                });
            }

            return ToolResult.Error("INVALID_PARAMS", $"Unsupported modify operation '{op}'.", "Use move, rotate, mirror, copy, or array.");
        }

        // =====================================================================
        // 13. set_parameters (bulk instance or type parameters)
        // =====================================================================
        private static ToolResult HandleSetParameters(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            if (!(args?["updates"] is JArray updatesArr) || updatesArr.Count == 0)
                return ToolResult.Error("INVALID_PARAMS", "Provide a non-empty 'updates' array.", "Pass e.g. updates: [{\"id\":12345,\"name\":\"Comments\",\"value\":\"OK\"}].");

            if (!RevitModellingHelpers.CheckBatchLimit(updatesArr.Count, "parameter updates", out ToolResult batchErr))
                return batchErr;

            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;
            bool allowPartial = args?["allowPartial"]?.Value<bool?>() ?? false;

            // Collect all target ElementIds (including ElementType ids when type:true) for worksharing check.
            var targetIds = new List<ElementId>();
            foreach (JToken tok in updatesArr)
            {
                if (!(tok is JObject item)) continue;
                if (!ElementIdParser.TryParseSingle(item["id"], "updates[].id", RevitCompat.Supports64BitIds, out long idVal, out _))
                    continue;
                ElementId eid = RevitCompat.CreateElementId(idVal);
                Element el = doc.GetElement(eid);
                if (el == null) continue;

                bool onType = item["type"]?.Value<bool?>() ?? false;
                if (onType && RevitCompat.IsValidId(el.GetTypeId()))
                    targetIds.Add(el.GetTypeId());
                else
                    targetIds.Add(eid);
            }
            if (!RevitModellingHelpers.CheckWorksharingEditable(doc, targetIds, out ToolResult wsErr))
                return wsErr;

            return RevitTransactionHelper.RunWrite(doc, $"ZG: set {updatesArr.Count} parameter(s)", dryRun, warnings =>
            {
                var succeeded = new JArray();
                var errors = new JArray();

                for (int i = 0; i < updatesArr.Count; i++)
                {
                    if (!(updatesArr[i] is JObject item))
                    {
                        errors.Add(PerItemError(0, null, "INVALID_PARAMS", $"Update {i} is not an object."));
                        continue;
                    }

                    string paramName = item["name"]?.Value<string>()?.Trim();
                    JToken valTok = item["value"];
                    bool onType = item["type"]?.Value<bool?>() ?? false;

                    if (!ElementIdParser.TryParseSingle(item["id"], $"updates[{i}].id", RevitCompat.Supports64BitIds, out long idVal, out ToolResult itemIdErr))
                    {
                        errors.Add(PerItemError(0, paramName, itemIdErr.Code, itemIdErr.Message));
                        continue;
                    }

                    if (string.IsNullOrEmpty(paramName) || valTok == null)
                    {
                        errors.Add(PerItemError(idVal, paramName, "INVALID_PARAMS", "Requires id, name, and value."));
                        continue;
                    }

                    Element el = doc.GetElement(RevitCompat.CreateElementId(idVal));
                    if (el == null)
                    {
                        errors.Add(PerItemError(idVal, paramName, "NOT_FOUND", $"Element {idVal} not found."));
                        continue;
                    }

                    Element target = el;
                    if (onType)
                    {
                        ElementId tid = el.GetTypeId();
                        target = RevitCompat.IsValidId(tid) ? doc.GetElement(tid) : null;
                        if (target == null)
                        {
                            errors.Add(PerItemError(idVal, paramName, "TYPE_NOT_FOUND", $"Element {idVal} has no ElementType."));
                            continue;
                        }
                    }

                    Parameter p = FindParameter(target, paramName);
                    if (p == null)
                    {
                        errors.Add(PerItemError(idVal, paramName, "PARAMETER_NOT_FOUND", $"Parameter '{paramName}' not found on {(onType ? "type of " : "")}element {idVal}."));
                        continue;
                    }

                    if (p.IsReadOnly)
                    {
                        errors.Add(PerItemError(idVal, paramName, "READ_ONLY", $"Parameter '{paramName}' is read-only."));
                        continue;
                    }

                    if (!TrySetParameterValue(p, valTok, out string setErr))
                    {
                        errors.Add(PerItemError(idVal, paramName, "INVALID_VALUE", setErr));
                        continue;
                    }

                    succeeded.Add(new JObject
                    {
                        ["id"] = idVal,
                        ["name"] = p.Definition.Name,
                        ["type"] = onType,
                        ["value"] = p.AsValueString() ?? valTok.ToString()
                    });
                }

                return ParameterBatchHelper.BuildResult(updatesArr.Count, succeeded, errors, allowPartial, warnings);
            });
        }

        // =====================================================================
        // 14. change_type
        // =====================================================================
        private static ToolResult HandleChangeType(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            if (!RevitModellingHelpers.TryParseElementIds(args?["elementIds"], "elementIds", out List<ElementId> ids, out _, out ToolResult idErr))
                return idErr;
            if (ids.Count == 0)
                return ToolResult.Error("INVALID_PARAMS", "Provide a non-empty 'elementIds' array.", "Pass element ids to change type on.");

            if (!RevitModellingHelpers.CheckBatchLimit(ids.Count, "elements", out ToolResult batchErr))
                return batchErr;

            var missingIds = ids.Where(id => doc.GetElement(id) == null).Select(RevitCompat.GetIdValue).ToList();
            if (missingIds.Count > 0)
                return RevitModellingHelpers.BuildMissingElementsError(missingIds, "elementIds");

            long? typeIdArg = args?["typeId"]?.Value<long?>();
            string typeNameArg = args?["type"]?.Value<string>()?.Trim();
            if (!typeIdArg.HasValue && string.IsNullOrEmpty(typeNameArg))
                return ToolResult.Error("INVALID_PARAMS", "Provide 'type' ('Family: Type' or Type name) or 'typeId'.", "Example: {\"elementIds\":[12345],\"type\":\"Basic Wall: Generic - 200mm\"}.");

            Element firstEl = doc.GetElement(ids[0]);
            if (firstEl == null)
                return ToolResult.Error("NOT_FOUND", $"Element {RevitCompat.GetIdValue(ids[0])} not found.", "Verify elementIds with find_elements.");

            ICollection<ElementId> validTypeIds = firstEl.GetValidTypes();
            var validTypes = validTypeIds
                .Select(tid => doc.GetElement(tid) as ElementType)
                .Where(t => t != null)
                .ToList();

            ElementType newType = null;
            if (typeIdArg.HasValue)
            {
                newType = validTypes.FirstOrDefault(t => RevitCompat.GetIdValue(t.Id) == typeIdArg.Value);
            }
            else
            {
                newType = validTypes.FirstOrDefault(t => RevitModellingHelpers.FormatTypeLabel(t).Equals(typeNameArg, StringComparison.OrdinalIgnoreCase))
                    ?? validTypes.FirstOrDefault(t => t.Name.Equals(typeNameArg, StringComparison.OrdinalIgnoreCase));
            }

            if (newType == null)
            {
                List<string> closest = ModellingMath.FindClosestNames(typeNameArg, validTypes.Select(RevitModellingHelpers.FormatTypeLabel), 5);
                string suggest = closest.Count > 0 ? string.Join(", ", closest) : "(no valid types)";
                return ToolResult.Error(
                    "TYPE_NOT_FOUND",
                    $"Type '{(typeIdArg.HasValue ? typeIdArg.Value.ToString() : typeNameArg)}' is not a valid type for element {RevitCompat.GetIdValue(ids[0])}.",
                    $"Closest valid types: {suggest}.");
            }

            if (!RevitModellingHelpers.CheckWorksharingEditable(doc, ids, out ToolResult wsErr))
                return wsErr;

            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;
            return RevitTransactionHelper.RunWrite(doc, $"ZG: change type of {ids.Count} element(s)", dryRun, warnings =>
            {
                var changedIds = new JArray();
                foreach (ElementId eid in ids)
                {
                    Element el = doc.GetElement(eid);
                    if (el == null)
                        return ToolResult.Error("NOT_FOUND", $"Element {RevitCompat.GetIdValue(eid)} not found.", "Verify all elementIds.");
                    if (!el.IsValidType(newType.Id))
                        return ToolResult.Error("INVALID_TYPE", $"Type '{RevitModellingHelpers.FormatTypeLabel(newType)}' is not valid for element {RevitCompat.GetIdValue(eid)}.", "Ensure all elementIds share compatible categories.");

                    el.ChangeTypeId(newType.Id);
                    changedIds.Add(RevitCompat.GetIdValue(eid));
                }

                return ToolResult.Ok(
                    $"Changed {changedIds.Count} element(s) to '{RevitModellingHelpers.FormatTypeLabel(newType)}'.",
                    new JObject
                    {
                        ["ids"] = changedIds,
                        ["typeId"] = RevitCompat.GetIdValue(newType.Id),
                        ["type"] = RevitModellingHelpers.FormatTypeLabel(newType)
                    },
                    warnings);
            });
        }

        // =====================================================================
        // 15. join_or_cut
        // =====================================================================
        private static ToolResult HandleJoinOrCut(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            string op = args?["operation"]?.Value<string>()?.Trim().ToLowerInvariant();
            if (!(args?["pairs"] is JArray pairsArr) || pairsArr.Count == 0)
                return ToolResult.Error("INVALID_PARAMS", "Provide a non-empty 'pairs' array.", "Pass pairs: [{\"firstId\":123,\"secondId\":456}].");

            if (!RevitModellingHelpers.CheckBatchLimit(pairsArr.Count, "pairs", out ToolResult batchErr))
                return batchErr;

            var involvedIds = new List<ElementId>();
            foreach (JToken tok in pairsArr)
            {
                if (!(tok is JObject p)) continue;
                long? a = p["firstId"]?.Value<long?>();
                long? b = p["secondId"]?.Value<long?>();
                if (a.HasValue) involvedIds.Add(RevitCompat.CreateElementId(a.Value));
                if (b.HasValue) involvedIds.Add(RevitCompat.CreateElementId(b.Value));
            }
            if (!RevitModellingHelpers.CheckWorksharingEditable(doc, involvedIds, out ToolResult wsErr))
                return wsErr;

            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;

            return RevitTransactionHelper.RunWrite(doc, $"ZG: {op} {pairsArr.Count} pair(s)", dryRun, warnings =>
            {
                int done = 0;
                for (int i = 0; i < pairsArr.Count; i++)
                {
                    if (!(pairsArr[i] is JObject pair))
                        return ToolResult.Error("INVALID_PARAMS", $"Pair {i} must be an object with firstId and secondId.", "Pass integer element ids.");

                    long? id1 = pair["firstId"]?.Value<long?>();
                    long? id2 = pair["secondId"]?.Value<long?>();
                    if (!id1.HasValue || !id2.HasValue)
                        return ToolResult.Error("INVALID_PARAMS", $"Pair {i} requires firstId and secondId.", "Pass two valid element ids.");

                    Element e1 = doc.GetElement(RevitCompat.CreateElementId(id1.Value));
                    Element e2 = doc.GetElement(RevitCompat.CreateElementId(id2.Value));
                    if (e1 == null || e2 == null)
                        return ToolResult.Error("NOT_FOUND", $"Pair {i}: element {(e1 == null ? id1.Value : id2.Value)} not found.", "Verify ids with find_elements.");

                    switch (op)
                    {
                        case "join":
                            if (!JoinGeometryUtils.AreElementsJoined(doc, e1, e2))
                                JoinGeometryUtils.JoinGeometry(doc, e1, e2);
                            break;
                        case "unjoin":
                            if (JoinGeometryUtils.AreElementsJoined(doc, e1, e2))
                                JoinGeometryUtils.UnjoinGeometry(doc, e1, e2);
                            break;
                        case "switch_join_order":
                            if (!JoinGeometryUtils.AreElementsJoined(doc, e1, e2))
                                JoinGeometryUtils.JoinGeometry(doc, e1, e2);
                            JoinGeometryUtils.SwitchJoinOrder(doc, e1, e2);
                            break;
                        case "cut":
                            if (e2 is FamilyInstance && InstanceVoidCutUtils.CanBeCutWithVoid(e1) && InstanceVoidCutUtils.IsVoidInstanceCuttingElement(e2))
                                InstanceVoidCutUtils.AddInstanceVoidCut(doc, e1, e2);
                            else
                                SolidSolidCutUtils.AddCutBetweenSolids(doc, e1, e2);
                            break;
                        case "uncut":
                            if (InstanceVoidCutUtils.InstanceVoidCutExists(e1, e2))
                                InstanceVoidCutUtils.RemoveInstanceVoidCut(doc, e1, e2);
                            else
                                SolidSolidCutUtils.RemoveCutBetweenSolids(doc, e1, e2);
                            break;
                        default:
                            return ToolResult.Error("INVALID_PARAMS", $"Unsupported operation '{op}'.", "Use join, unjoin, switch_join_order, cut, or uncut.");
                    }

                    done++;
                }

                return ToolResult.Ok(
                    $"Applied '{op}' to {done} element pair(s).",
                    new JObject { ["operation"] = op, ["processedPairs"] = done },
                    warnings);
            });
        }

        // =====================================================================
        // 16. delete_elements (Full permission, dry_run defaults to TRUE!)
        // =====================================================================
        private static ToolResult HandleDeleteElements(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            if (!RevitModellingHelpers.TryParseElementIds(args?["elementIds"], "elementIds", out List<ElementId> ids, out _, out ToolResult idErr))
                return idErr;
            if (ids.Count == 0)
                return ToolResult.Error("INVALID_PARAMS", "Provide a non-empty 'elementIds' array.", "Pass element ids to delete.");

            if (!RevitModellingHelpers.CheckBatchLimit(ids.Count, "elements to delete", out ToolResult batchErr))
                return batchErr;

            // Default dry_run is TRUE for destructive delete!
            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? true;

            var missingIds = ids.Where(id => doc.GetElement(id) == null).Select(RevitCompat.GetIdValue).ToList();
            if (missingIds.Count > 0)
                return RevitModellingHelpers.BuildMissingElementsError(missingIds, "elementIds");

            var requestedSet = new HashSet<long>(ids.Select(RevitCompat.GetIdValue));

            if (!RevitModellingHelpers.CheckWorksharingEditable(doc, ids, out ToolResult wsErr))
                return wsErr;

            // Execute delete inside transaction (rolled back on dryRun=true) and capture all cascaded dependent ids.
            List<long> allDeletedLongIds = null;
            List<long> dependentLongIds = null;

            ToolResult txResult = RevitTransactionHelper.RunWrite(doc, $"ZG: delete {ids.Count} element(s)", dryRun, warnings =>
            {
                ICollection<ElementId> deleted = doc.Delete(ids);
                allDeletedLongIds = deleted.Select(RevitCompat.GetIdValue).ToList();
                dependentLongIds = allDeletedLongIds.Where(d => !requestedSet.Contains(d)).ToList();

                var data = new JObject
                {
                    ["requestedIds"] = new JArray(requestedSet),
                    ["deletedIds"] = new JArray(allDeletedLongIds),
                    ["totalDeletedCount"] = allDeletedLongIds.Count,
                    ["dependentIds"] = new JArray(dependentLongIds),
                    ["dependentCount"] = dependentLongIds.Count
                };

                string summary = dryRun
                    ? $"Would delete {allDeletedLongIds.Count} element(s) ({requestedSet.Count} requested + {dependentLongIds.Count} dependent). Pass dry_run:false to commit."
                    : $"Deleted {allDeletedLongIds.Count} element(s) ({requestedSet.Count} requested + {dependentLongIds.Count} dependent).";

                return ToolResult.Ok(summary, data, warnings);
            });

            // On dry_run=true, transaction was rolled back so every dependent element still exists — enrich with category + name!
            if (dryRun && txResult.IsOk && dependentLongIds != null && dependentLongIds.Count > 0 && txResult.Data is JObject dataObj)
            {
                var depDetails = new JArray();
                foreach (long depId in dependentLongIds.Take(50))
                {
                    Element depEl = doc.GetElement(RevitCompat.CreateElementId(depId));
                    if (depEl == null) continue;
                    depDetails.Add(new JObject
                    {
                        ["id"] = depId,
                        ["category"] = depEl.Category?.Name,
                        ["name"] = depEl.Name
                    });
                }
                dataObj["dependentElements"] = depDetails;
            }

            return txResult;
        }

        internal static Parameter FindParameter(Element el, string nameOrBip)
        {
            Parameter p = el.LookupParameter(nameOrBip);
            if (p != null) return p;

            if (Enum.TryParse(nameOrBip, true, out BuiltInParameter bip) && bip != BuiltInParameter.INVALID)
            {
                p = el.get_Parameter(bip);
                if (p != null) return p;
            }

            foreach (Parameter candidate in el.Parameters)
            {
                if (candidate?.Definition != null &&
                    candidate.Definition.Name.Equals(nameOrBip, StringComparison.OrdinalIgnoreCase))
                    return candidate;
            }
            return null;
        }

        internal static bool TrySetParameterValue(Parameter p, JToken valTok, out string error)
        {
            error = null;
            try
            {
                switch (p.StorageType)
                {
                    case StorageType.String:
                        if (!p.Set(valTok.Type == JTokenType.String ? valTok.Value<string>() : valTok.ToString()))
                        {
                            error = $"Revit refused to set string parameter '{p.Definition.Name}'.";
                            return false;
                        }
                        return true;

                    case StorageType.Integer:
                        if (valTok.Type == JTokenType.Boolean)
                        {
                            if (!p.Set(valTok.Value<bool>() ? 1 : 0))
                            {
                                error = $"Revit refused to set boolean/integer parameter '{p.Definition.Name}'.";
                                return false;
                            }
                            return true;
                        }
                        string sInt = valTok.ToString().Trim();
                        if (bool.TryParse(sInt, out bool bVal))
                        {
                            if (!p.Set(bVal ? 1 : 0))
                            {
                                error = $"Revit refused to set boolean/integer parameter '{p.Definition.Name}'.";
                                return false;
                            }
                            return true;
                        }
                        if (int.TryParse(sInt, NumberStyles.Integer, CultureInfo.InvariantCulture, out int iVal))
                        {
                            if (!p.Set(iVal))
                            {
                                error = $"Revit refused to set integer parameter '{p.Definition.Name}' to {iVal}.";
                                return false;
                            }
                            return true;
                        }
                        error = $"Cannot convert '{sInt}' to integer/boolean for '{p.Definition.Name}'.";
                        return false;

                    case StorageType.Double:
                        double displayNum;
                        if (valTok.Type == JTokenType.Float || valTok.Type == JTokenType.Integer)
                        {
                            displayNum = valTok.Value<double>();
                        }
                        else if (!double.TryParse(valTok.ToString().Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out displayNum))
                        {
                            error = $"Cannot convert '{valTok}' to number for '{p.Definition.Name}'.";
                            return false;
                        }

                        ForgeTypeId dataType = p.Definition.GetDataType();
                        ParameterValueSpec spec = RevitModellingHelpers.MapForgeSpec(dataType);
                        double internalVal = ModellingMath.ConvertParameterDisplayToInternal(displayNum, spec);
                        if (!p.Set(internalVal))
                        {
                            error = $"Revit refused to set numeric parameter '{p.Definition.Name}' to {displayNum}.";
                            return false;
                        }
                        return true;

                    case StorageType.ElementId:
                        string sId = valTok.ToString().Trim();
                        if (long.TryParse(sId, NumberStyles.Integer, CultureInfo.InvariantCulture, out long eidVal))
                        {
                            if (!p.Set(RevitCompat.CreateElementId(eidVal)))
                            {
                                error = $"Revit refused to set ElementId parameter '{p.Definition.Name}' to {eidVal}.";
                                return false;
                            }
                            return true;
                        }
                        error = $"Cannot convert '{sId}' to ElementId integer for '{p.Definition.Name}'.";
                        return false;

                    default:
                        error = $"Unsupported parameter storage type '{p.StorageType}'.";
                        return false;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static JObject PerItemError(long id, string param, string code, string message) => new JObject
        {
            ["id"] = id,
            ["name"] = param,
            ["code"] = code,
            ["message"] = message
        };
    }
}
