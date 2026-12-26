using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using Newtonsoft.Json.Linq;
using ZG.Mcp.Core;
using ZG.Mcp.Revit.Compat;

namespace ZG.Mcp.Revit.Tools
{
    internal static class MepHelpers
    {
        public static ConnectorManager GetConnectorManager(Element el)
        {
            if (el is MEPCurve curve) return curve.ConnectorManager;
            if (el is FamilyInstance fi) return fi.MEPModel?.ConnectorManager;
            return null;
        }

        public static List<Connector> GetConnectors(Element el)
        {
            var list = new List<Connector>();
            ConnectorManager cm = GetConnectorManager(el);
            if (cm == null) return list;
            foreach (Connector c in cm.Connectors)
            {
                if (c != null) list.Add(c);
            }
            return list;
        }

        public static Connector FindClosestConnector(Element el, XYZ targetFeet, bool openOnly = false)
        {
            Connector best = null;
            double bestDist = double.MaxValue;
            foreach (Connector c in GetConnectors(el))
            {
                if (openOnly && c.IsConnected) continue;
                double d = c.Origin.DistanceTo(targetFeet);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = c;
                }
            }
            return best;
        }

        public static Connector ResolveOpenConnector(Element el, int? connectorId, XYZ nearPointFeet, out string error)
        {
            error = null;
            List<Connector> all = GetConnectors(el);
            if (all.Count == 0)
            {
                error = $"Element {RevitCompat.GetIdValue(el.Id)} has no MEP connectors.";
                return null;
            }

            if (connectorId.HasValue)
            {
                Connector match = all.FirstOrDefault(c => c.Id == connectorId.Value);
                if (match == null)
                {
                    string ids = string.Join(", ", all.Select(c => c.Id));
                    error = $"Connector {connectorId.Value} not found on element {RevitCompat.GetIdValue(el.Id)} (available: {ids}).";
                    return null;
                }
                if (match.IsConnected)
                {
                    error = $"Connector {connectorId.Value} on element {RevitCompat.GetIdValue(el.Id)} is already connected.";
                    return null;
                }
                return match;
            }

            var open = all.Where(c => !c.IsConnected).ToList();
            if (open.Count == 0)
            {
                error = $"Element {RevitCompat.GetIdValue(el.Id)} has no open (unconnected) connectors.";
                return null;
            }

            if (nearPointFeet == null)
                return open[0];

            return open.OrderBy(c => c.Origin.DistanceTo(nearPointFeet)).First();
        }

        public static bool TryResolveSizeArgs(JObject args, bool allowRect, bool requireSize, out MepSizeSpec size, out ToolResult error)
        {
            size = null;
            error = null;

            string sizeStr = args?["size"]?.Value<string>();
            if (!string.IsNullOrWhiteSpace(sizeStr))
            {
                if (!MepMath.TryParseSize(sizeStr, out size, out string parseErr))
                {
                    error = ToolResult.Error("INVALID_PARAMS", parseErr, "Pass size such as 'Ø100', 'DN50', '300x200', '12\"x10\"', '12x10in', '6\"', or '1 1/2\"'.");
                    return false;
                }
                if (!allowRect && size.Shape == MepShapeKind.Rectangular)
                {
                    error = ToolResult.Error("INVALID_PARAMS", $"Rectangular size '{sizeStr}' is not valid for a round element.", "Pass a diameter such as 'Ø100' or diameterMm: 100.");
                    return false;
                }
                return true;
            }

            double? dia = args?["diameterMm"]?.Value<double?>();
            double? w = args?["widthMm"]?.Value<double?>();
            double? h = args?["heightMm"]?.Value<double?>();

            if (dia.HasValue)
            {
                if (dia.Value <= 1.0)
                {
                    error = ToolResult.Error("INVALID_PARAMS", "diameterMm must be > 1 mm.", "Pass a positive nominal diameter in mm.");
                    return false;
                }
                size = new MepSizeSpec { Shape = MepShapeKind.Round, DiameterMm = dia.Value };
                return true;
            }

            if (w.HasValue || h.HasValue)
            {
                if (!allowRect)
                {
                    error = ToolResult.Error("INVALID_PARAMS", "widthMm/heightMm are only valid for rectangular ducts or cable trays.", "Use diameterMm instead.");
                    return false;
                }
                if (!w.HasValue || !h.HasValue || w.Value <= 1.0 || h.Value <= 1.0)
                {
                    error = ToolResult.Error("INVALID_PARAMS", "Both widthMm and heightMm (> 1 mm) are required for rectangular size.", "Pass e.g. widthMm: 300, heightMm: 200.");
                    return false;
                }
                size = new MepSizeSpec { Shape = MepShapeKind.Rectangular, WidthMm = w.Value, HeightMm = h.Value };
                return true;
            }

            if (requireSize)
            {
                error = ToolResult.Error("INVALID_PARAMS", "Provide 'size' (e.g. 'Ø100' or '300x200') or diameterMm / widthMm+heightMm.", "Specify the target MEP size in mm.");
                return false;
            }

            return true;
        }

        public static bool TryApplyCurveSize(MEPCurve curve, MepSizeSpec size, out ToolResult errorResult)
        {
            errorResult = null;
            if (TryApplyCurveSize(curve, size, out string err, out bool rollbackUnconfirmed, out string rollbackStatus))
                return true;

            if (rollbackUnconfirmed)
            {
                string label = curve != null ? $"{curve.GetType().Name} {RevitCompat.GetIdValue(curve.Id)}" : "MEP segment";
                errorResult = RevitFailureHelper.BuildRollbackPendingResult($"resize {label}", rollbackStatus, err);
                return false;
            }

            errorResult = ToolResult.Error(
                "SIZE_NOT_APPLIED",
                err ?? "Requested MEP size could not be applied.",
                "Verify the requested size matches the element profile (round vs rectangular) and valid routing/family size constraints.");
            return false;
        }

        public static bool TryApplyCurveSize(
            MEPCurve curve,
            MepSizeSpec size,
            out string error,
            out bool rollbackUnconfirmed,
            out string rollbackStatus)
        {
            error = null;
            rollbackUnconfirmed = false;
            rollbackStatus = null;

            if (curve == null || size == null)
            {
                error = "Missing curve or size.";
                return false;
            }

            var dims = new List<ResizeDimensionOp>();
            if (curve is Pipe)
            {
                if (size.Shape != MepShapeKind.Round)
                {
                    error = $"Rectangular/2D size ({size.WidthMm}x{size.HeightMm} mm) is not valid for a pipe.";
                    return false;
                }
                dims.Add(BuildDimensionOp(curve, BuiltInParameter.RBS_PIPE_DIAMETER_PARAM, "Diameter", size.DiameterMm));
            }
            else if (curve is Conduit)
            {
                if (size.Shape != MepShapeKind.Round)
                {
                    error = $"Rectangular/2D size ({size.WidthMm}x{size.HeightMm} mm) is not valid for a conduit.";
                    return false;
                }
                dims.Add(BuildDimensionOp(curve, BuiltInParameter.RBS_CONDUIT_DIAMETER_PARAM, "Diameter", size.DiameterMm));
            }
            else if (curve is CableTray)
            {
                double w = size.Shape == MepShapeKind.Rectangular ? size.WidthMm : size.DiameterMm;
                double h = size.Shape == MepShapeKind.Rectangular ? size.HeightMm : Math.Max(50.0, size.DiameterMm * 0.5);
                dims.Add(BuildDimensionOp(curve, BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM, "Width", w));
                dims.Add(BuildDimensionOp(curve, BuiltInParameter.RBS_CABLETRAY_HEIGHT_PARAM, "Height", h));
            }
            else if (curve is Duct)
            {
                if (size.Shape == MepShapeKind.Round)
                {
                    dims.Add(BuildDimensionOp(curve, BuiltInParameter.RBS_CURVE_DIAMETER_PARAM, "Diameter", size.DiameterMm));
                }
                else
                {
                    dims.Add(BuildDimensionOp(curve, BuiltInParameter.RBS_CURVE_WIDTH_PARAM, "Width", size.WidthMm));
                    dims.Add(BuildDimensionOp(curve, BuiltInParameter.RBS_CURVE_HEIGHT_PARAM, "Height", size.HeightMm));
                }
            }
            else
            {
                error = $"Unsupported MEP curve type '{curve.GetType().Name}'.";
                return false;
            }

            Document doc = curve.Document;
            return MepResizeHelper.TryApplyDimensionsAtomically(
                () => RevitTransactionHelper.CreateSubTransactionHandle(doc),
                dims,
                () => doc.Regenerate(),
                out error,
                out rollbackUnconfirmed,
                out rollbackStatus);
        }

        private static ResizeDimensionOp BuildDimensionOp(MEPCurve curve, BuiltInParameter bip, string label, double targetMm)
        {
            double targetFeet = UnitConverter.MmToFeet(targetMm);
            return new ResizeDimensionOp(
                label,
                targetMm,
                apply: () =>
                {
                    bool ok = TrySetDoubleParam(curve, bip, targetFeet, label, out string err);
                    return (ok, err);
                },
                readActualMm: () =>
                {
                    Parameter p = curve.get_Parameter(bip);
                    if (p == null || !p.HasValue) return null;
                    return UnitConverter.FeetToMm(p.AsDouble(), 4);
                });
        }

        public static MepRunOwnerKind ClassifyRunOwner(Element el)
        {
            if (el == null || el is MEPSystem)
                return MepRunOwnerKind.Other;

            if (el is Pipe) return MepRunOwnerKind.Pipe;
            if (el is Duct) return MepRunOwnerKind.Duct;
            if (el is CableTray) return MepRunOwnerKind.CableTray;
            if (el is Conduit) return MepRunOwnerKind.Conduit;

            if (el.Category == null)
                return MepRunOwnerKind.Other;

            long catId = RevitCompat.GetIdValue(el.Category.Id);
            if (catId == (long)BuiltInCategory.OST_PipeFitting) return MepRunOwnerKind.PipeFitting;
            if (catId == (long)BuiltInCategory.OST_PipeAccessory) return MepRunOwnerKind.PipeAccessory;
            if (catId == (long)BuiltInCategory.OST_DuctFitting) return MepRunOwnerKind.DuctFitting;
            if (catId == (long)BuiltInCategory.OST_DuctAccessory) return MepRunOwnerKind.DuctAccessory;
            if (catId == (long)BuiltInCategory.OST_CableTrayFitting) return MepRunOwnerKind.CableTrayFitting;
            if (catId == (long)BuiltInCategory.OST_ConduitFitting) return MepRunOwnerKind.ConduitFitting;
            return MepRunOwnerKind.Other;
        }

        private static IEnumerable<long> GetConnectedOwnerIds(Document doc, long elementId)
        {
            Element el = doc.GetElement(RevitCompat.CreateElementId(elementId));
            if (el == null) yield break;

            var seen = new HashSet<long> { elementId };
            foreach (Connector conn in GetConnectors(el))
            {
                if (conn == null || !conn.IsConnected) continue;
                foreach (Connector other in conn.AllRefs)
                {
                    if (other?.Owner == null || other.Owner is MEPSystem) continue;
                    long oid = RevitCompat.GetIdValue(other.Owner.Id);
                    if (seen.Add(oid))
                        yield return oid;
                }
            }
        }

        public static List<long> GetConnectedPipeIdsAtEnd(Pipe pipe, XYZ endPointFeet, HashSet<long> selectedPipeIds)
        {
            if (pipe == null || endPointFeet == null || selectedPipeIds == null || selectedPipeIds.Count == 0)
                return new List<long>();

            Connector startConn = FindClosestConnector(pipe, endPointFeet, openOnly: false);
            if (startConn == null || !startConn.IsConnected)
                return new List<long>();

            Document doc = pipe.Document;
            long selfId = RevitCompat.GetIdValue(pipe.Id);
            var directOwners = new List<long>();
            foreach (Connector other in startConn.AllRefs)
            {
                if (other?.Owner == null || other.Owner is MEPSystem) continue;
                long ownerId = RevitCompat.GetIdValue(other.Owner.Id);
                if (ownerId != selfId)
                    directOwners.Add(ownerId);
            }

            return SlopeRunPlanner.FindConnectedSelectedPipesAtEnd(
                selfId,
                directOwners,
                selectedPipeIds,
                id => ClassifyRunOwner(doc.GetElement(RevitCompat.CreateElementId(id))),
                id => GetConnectedOwnerIds(doc, id));
        }

        public static List<MEPCurve> WalkMepCurveRun(Document doc, MEPCurve startCurve, int maxDepth)
        {
            var curves = new List<MEPCurve>();
            if (doc == null || startCurve == null)
                return curves;

            MepRunOwnerKind curveKind = ClassifyRunOwner(startCurve);
            long startId = RevitCompat.GetIdValue(startCurve.Id);
            List<long> curveIds = SlopeRunPlanner.WalkConnectedCurveRun(
                startId,
                curveKind,
                maxDepth,
                id => ClassifyRunOwner(doc.GetElement(RevitCompat.CreateElementId(id))),
                id => GetConnectedOwnerIds(doc, id));

            foreach (long cid in curveIds)
            {
                if (doc.GetElement(RevitCompat.CreateElementId(cid)) is MEPCurve mc)
                    curves.Add(mc);
            }
            return curves;
        }

        public static double GetCurveNominalSizeMm(MEPCurve curve)
        {
            if (curve is Pipe)
            {
                Parameter p = curve.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);
                if (p != null && p.HasValue) return UnitConverter.FeetToMm(p.AsDouble(), 1);
            }
            else if (curve is Duct)
            {
                Parameter d = curve.get_Parameter(BuiltInParameter.RBS_CURVE_DIAMETER_PARAM);
                if (d != null && d.HasValue && d.AsDouble() > 0) return UnitConverter.FeetToMm(d.AsDouble(), 1);
                Parameter w = curve.get_Parameter(BuiltInParameter.RBS_CURVE_WIDTH_PARAM);
                Parameter h = curve.get_Parameter(BuiltInParameter.RBS_CURVE_HEIGHT_PARAM);
                double maxFt = Math.Max(w?.AsDouble() ?? 0.0, h?.AsDouble() ?? 0.0);
                if (maxFt > 0) return UnitConverter.FeetToMm(maxFt, 1);
            }
            else if (curve is CableTray)
            {
                Parameter w = curve.get_Parameter(BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM);
                if (w != null && w.HasValue) return UnitConverter.FeetToMm(w.AsDouble(), 1);
            }
            else if (curve is Conduit)
            {
                Parameter d = curve.get_Parameter(BuiltInParameter.RBS_CONDUIT_DIAMETER_PARAM);
                if (d != null && d.HasValue) return UnitConverter.FeetToMm(d.AsDouble(), 1);
            }
            return 100.0;
        }

        public static MepShapeKind? MapConnectorProfile(ConnectorProfileType profile)
        {
            switch (profile)
            {
                case ConnectorProfileType.Round: return MepShapeKind.Round;
                case ConnectorProfileType.Rectangular: return MepShapeKind.Rectangular;
                case ConnectorProfileType.Oval: return MepShapeKind.Oval;
                default: return null;
            }
        }

        public static MepSizeSpec ExtractSizeFromCurve(MEPCurve curve)
        {
            if (curve is Pipe)
            {
                Parameter p = curve.get_Parameter(BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);
                if (p != null && p.HasValue && p.AsDouble() > 0)
                    return new MepSizeSpec { Shape = MepShapeKind.Round, DiameterMm = UnitConverter.FeetToMm(p.AsDouble(), 2) };
            }
            else if (curve is Duct duct)
            {
                MepShapeKind? shape = duct.DuctType != null ? MapConnectorProfile(duct.DuctType.Shape) : null;
                if (shape == MepShapeKind.Round)
                {
                    Parameter d = curve.get_Parameter(BuiltInParameter.RBS_CURVE_DIAMETER_PARAM);
                    if (d != null && d.HasValue && d.AsDouble() > 0)
                        return new MepSizeSpec { Shape = MepShapeKind.Round, DiameterMm = UnitConverter.FeetToMm(d.AsDouble(), 2) };
                }
                else
                {
                    Parameter w = curve.get_Parameter(BuiltInParameter.RBS_CURVE_WIDTH_PARAM);
                    Parameter h = curve.get_Parameter(BuiltInParameter.RBS_CURVE_HEIGHT_PARAM);
                    if (w != null && w.HasValue && w.AsDouble() > 0 && h != null && h.HasValue && h.AsDouble() > 0)
                    {
                        return new MepSizeSpec
                        {
                            Shape = shape ?? MepShapeKind.Rectangular,
                            WidthMm = UnitConverter.FeetToMm(w.AsDouble(), 2),
                            HeightMm = UnitConverter.FeetToMm(h.AsDouble(), 2)
                        };
                    }
                    Parameter d = curve.get_Parameter(BuiltInParameter.RBS_CURVE_DIAMETER_PARAM);
                    if (d != null && d.HasValue && d.AsDouble() > 0)
                        return new MepSizeSpec { Shape = MepShapeKind.Round, DiameterMm = UnitConverter.FeetToMm(d.AsDouble(), 2) };
                }
            }
            else if (curve is Conduit)
            {
                Parameter d = curve.get_Parameter(BuiltInParameter.RBS_CONDUIT_DIAMETER_PARAM);
                if (d != null && d.HasValue && d.AsDouble() > 0)
                    return new MepSizeSpec { Shape = MepShapeKind.Round, DiameterMm = UnitConverter.FeetToMm(d.AsDouble(), 2) };
            }
            else if (curve is CableTray)
            {
                Parameter w = curve.get_Parameter(BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM);
                Parameter h = curve.get_Parameter(BuiltInParameter.RBS_CABLETRAY_HEIGHT_PARAM);
                if (w != null && w.HasValue && w.AsDouble() > 0 && h != null && h.HasValue && h.AsDouble() > 0)
                    return new MepSizeSpec { Shape = MepShapeKind.Rectangular, WidthMm = UnitConverter.FeetToMm(w.AsDouble(), 2), HeightMm = UnitConverter.FeetToMm(h.AsDouble(), 2) };
            }

            return null;
        }

        public static List<MepElbowRule> ExtractElbowRules(MEPCurveType curveType)
        {
            var rules = new List<MepElbowRule>();
            if (curveType == null) return rules;
            RoutingPreferenceManager rpm = curveType.RoutingPreferenceManager;
            if (rpm == null) return rules;

            int count = rpm.GetNumberOfRules(RoutingPreferenceRuleGroupType.Elbows);
            for (int i = 0; i < count; i++)
            {
                RoutingPreferenceRule rule = rpm.GetRule(RoutingPreferenceRuleGroupType.Elbows, i);
                if (rule == null) continue;

                bool hasValidPart = RevitCompat.IsValidId(rule.MEPPartId)
                    && curveType.Document.GetElement(rule.MEPPartId) != null;

                double? minMm = null;
                double? maxMm = null;
                for (int c = 0; c < rule.NumberOfCriteria; c++)
                {
                    if (rule.GetCriterion(c) is PrimarySizeCriterion psc)
                    {
                        if (psc.MinimumSize > 0.0 && psc.MinimumSize < 1e9)
                            minMm = UnitConverter.FeetToMm(psc.MinimumSize, 4);
                        if (psc.MaximumSize > 0.0 && psc.MaximumSize < 1e9)
                            maxMm = UnitConverter.FeetToMm(psc.MaximumSize, 4);
                        break;
                    }
                }

                rules.Add(new MepElbowRule(hasValidPart, minMm, maxMm));
            }

            return rules;
        }

        public static bool HasValidElbowRule(MEPCurveType curveType, MepSizeSpec size = null)
        {
            if (curveType == null) return false;
            RoutingPreferenceManager rpm = curveType.RoutingPreferenceManager;
            if (rpm == null) return false;

            if (size == null)
            {
                int count = rpm.GetNumberOfRules(RoutingPreferenceRuleGroupType.Elbows);
                for (int i = 0; i < count; i++)
                {
                    RoutingPreferenceRule rule = rpm.GetRule(RoutingPreferenceRuleGroupType.Elbows, i);
                    if (rule != null &&
                        RevitCompat.IsValidId(rule.MEPPartId) &&
                        curveType.Document.GetElement(rule.MEPPartId) != null)
                    {
                        return true;
                    }
                }
                return false;
            }

            try
            {
                var conditions = new RoutingConditions(RoutingPreferenceErrorLevel.None);
                conditions.AppendCondition(new RoutingCondition(UnitConverter.MmToFeet(size.NominalMaxDimensionMm)));
                ElementId partId = rpm.GetMEPPartId(RoutingPreferenceRuleGroupType.Elbows, conditions);
                return RevitCompat.IsValidId(partId) && curveType.Document.GetElement(partId) != null;
            }
            catch
            {
                return MepRoutingSelection.HasApplicableElbowRule(ExtractElbowRules(curveType), size);
            }
        }

        public static List<MepTypeCandidate> CollectDuctTypeCandidates(
            Document doc,
            out Dictionary<long, DuctType> byId,
            MepSizeSpec size = null)
        {
            byId = new Dictionary<long, DuctType>();
            var list = new List<MepTypeCandidate>();
            foreach (DuctType dt in new FilteredElementCollector(doc).OfClass(typeof(DuctType)).Cast<DuctType>())
            {
                if (dt == null) continue;
                long id = RevitCompat.GetIdValue(dt.Id);
                byId[id] = dt;
                list.Add(new MepTypeCandidate(
                    id,
                    RevitModellingHelpers.FormatTypeLabel(dt),
                    dt.Name,
                    MapConnectorProfile(dt.Shape),
                    HasValidElbowRule(dt, size)));
            }
            return list;
        }

        public static List<MepTypeCandidate> CollectPipeTypeCandidates(
            Document doc,
            out Dictionary<long, PipeType> byId,
            MepSizeSpec size = null)
        {
            byId = new Dictionary<long, PipeType>();
            var list = new List<MepTypeCandidate>();
            foreach (PipeType pt in new FilteredElementCollector(doc).OfClass(typeof(PipeType)).Cast<PipeType>())
            {
                if (pt == null) continue;
                long id = RevitCompat.GetIdValue(pt.Id);
                byId[id] = pt;
                list.Add(new MepTypeCandidate(
                    id,
                    RevitModellingHelpers.FormatTypeLabel(pt),
                    pt.Name,
                    MepShapeKind.Round,
                    HasValidElbowRule(pt, size)));
            }
            return list;
        }

        public static DuctType ResolveDuctType(
            Document doc,
            long? typeId,
            string typeName,
            MepShapeKind? desiredShape,
            bool routeHasBend,
            out bool chosenAutomatically,
            out ToolResult error,
            MepSizeSpec size = null)
        {
            if (typeId.HasValue || !string.IsNullOrWhiteSpace(typeName))
            {
                chosenAutomatically = false;
                return RevitModellingHelpers.ResolveElementType<DuctType>(doc, typeId, typeName, null, out error);
            }

            chosenAutomatically = true;
            error = null;
            List<MepTypeCandidate> candidates = CollectDuctTypeCandidates(doc, out Dictionary<long, DuctType> byId, size);
            MepTypeCandidate selected = MepRoutingSelection.SelectAutoType(candidates, desiredShape, routeHasBend, size);
            if (selected != null && byId.TryGetValue(selected.Id, out DuctType resolved))
                return resolved;

            if (desiredShape.HasValue)
            {
                error = MepRoutingSelection.BuildMissingShapeError(desiredShape.Value, candidates, doc.Title);
                return null;
            }

            error = ToolResult.Error(
                "TYPE_NOT_FOUND",
                $"No DuctType loaded in '{doc.Title}'.",
                "Load a duct type into the Revit model first.");
            return null;
        }

        public static PipeType ResolvePipeType(
            Document doc,
            long? typeId,
            string typeName,
            bool routeHasBend,
            out bool chosenAutomatically,
            out ToolResult error,
            MepSizeSpec size = null)
        {
            if (typeId.HasValue || !string.IsNullOrWhiteSpace(typeName))
            {
                chosenAutomatically = false;
                return RevitModellingHelpers.ResolveElementType<PipeType>(doc, typeId, typeName, null, out error);
            }

            chosenAutomatically = true;
            error = null;
            List<MepTypeCandidate> candidates = CollectPipeTypeCandidates(doc, out Dictionary<long, PipeType> byId, size);
            MepTypeCandidate selected = MepRoutingSelection.SelectAutoType(candidates, MepShapeKind.Round, routeHasBend, size);
            if (selected != null && byId.TryGetValue(selected.Id, out PipeType resolved))
                return resolved;

            error = ToolResult.Error(
                "TYPE_NOT_FOUND",
                $"No PipeType loaded in '{doc.Title}'.",
                "Load a pipe type into the Revit model first.");
            return null;
        }

        /// <summary>
        /// Advice for a failed tee: names types of the same kind and shape whose routing preferences do have a junction part.
        /// </summary>
        public static string BuildNoTeeFix(Document doc, MEPCurve header, string defaultFix)
        {
            if (!(header is Pipe) && !(header is Duct)) return defaultFix;
            var headerType = doc.GetElement(header.GetTypeId()) as MEPCurveType;
            if (headerType == null || HasJunctionRule(headerType)) return defaultFix;

            List<string> names = new FilteredElementCollector(doc)
                .OfClass(headerType.GetType())
                .Cast<MEPCurveType>()
                .Where(t => t.Shape == headerType.Shape && HasJunctionRule(t))
                .Select(RevitModellingHelpers.FormatTypeLabel)
                .Take(5)
                .ToList();

            string cause = $"Type '{RevitModellingHelpers.FormatTypeLabel(headerType)}' has no tee in its Routing Preferences.";
            return names.Count > 0
                ? $"{cause} Change the header to a type that has one (change_type), e.g. {string.Join(", ", names)}, or add a tee to its Routing Preferences."
                : $"{cause} Load a tee family and add it to the type's Routing Preferences (Junctions).";
        }

        private static bool HasJunctionRule(MEPCurveType type)
        {
            RoutingPreferenceManager rpm = type?.RoutingPreferenceManager;
            if (rpm == null) return false;
            int count = rpm.GetNumberOfRules(RoutingPreferenceRuleGroupType.Junctions);
            for (int i = 0; i < count; i++)
            {
                RoutingPreferenceRule rule = rpm.GetRule(RoutingPreferenceRuleGroupType.Junctions, i);
                if (rule != null && RevitCompat.IsValidId(rule.MEPPartId) && type.Document.GetElement(rule.MEPPartId) != null)
                    return true;
            }
            return false;
        }

        public static string BuildNoFittingFix(Document doc, MEPCurve curve, string defaultFix, MepSizeSpec size = null)
        {
            MepSizeSpec effectiveSize = size ?? ExtractSizeFromCurve(curve);

            if (curve is Duct duct)
            {
                MepShapeKind? shape = duct.DuctType != null ? MapConnectorProfile(duct.DuctType.Shape) : null;
                List<MepTypeCandidate> candidates = CollectDuctTypeCandidates(doc, out _, effectiveSize);
                List<string> elbowTypes = MepRoutingSelection.GetElbowCapableTypeNames(candidates, shape, maxCount: 5, size: effectiveSize);
                return MepRoutingSelection.BuildNoFittingFix(defaultFix, elbowTypes, "ductType");
            }

            if (curve is Pipe)
            {
                List<MepTypeCandidate> candidates = CollectPipeTypeCandidates(doc, out _, effectiveSize);
                List<string> elbowTypes = MepRoutingSelection.GetElbowCapableTypeNames(candidates, MepShapeKind.Round, maxCount: 5, size: effectiveSize);
                return MepRoutingSelection.BuildNoFittingFix(defaultFix, elbowTypes, "pipeType");
            }

            return defaultFix;
        }

        public static bool TryInsertElbowAtBend(
            Document doc,
            MEPCurve seg1,
            MEPCurve seg2,
            XYZ vertexFeet,
            double turnAngleDeg,
            out FamilyInstance elbow,
            out ToolResult error)
        {
            elbow = null;
            error = null;

            Connector c1 = FindClosestConnector(seg1, vertexFeet, openOnly: true);
            Connector c2 = FindClosestConnector(seg2, vertexFeet, openOnly: true);
            if (c1 == null || c2 == null)
            {
                error = ToolResult.Error(
                    "NO_FITTING",
                    $"Could not locate open connectors at bend ({turnAngleDeg} deg).",
                    "Verify the route legs do not overlap or collapse.");
                return false;
            }

            try
            {
                elbow = doc.Create.NewElbowFitting(c1, c2);
                if (elbow == null)
                {
                    string fix = BuildNoFittingFix(
                        doc,
                        seg1,
                        "Configure an elbow family for this size and angle in the type's Routing Preferences.");
                    error = ToolResult.Error(
                        "NO_FITTING",
                        $"Revit returned null when creating elbow fitting at {turnAngleDeg} deg bend.",
                        fix);
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                string fix = BuildNoFittingFix(
                    doc,
                    seg1,
                    "Check the pipe/duct/tray/conduit type's Routing Preferences (elbow family and size range) or adjust the bend angle.");
                error = ToolResult.Error(
                    "NO_FITTING",
                    $"Cannot create elbow at {turnAngleDeg} deg bend: {ex.Message}",
                    fix);
                return false;
            }
        }

        public static List<Element> WalkConnectedElements(
            Document doc,
            Element startEl,
            int maxDepth,
            out List<long> branchIds,
            out List<JObject> openEnds)
        {
            branchIds = new List<long>();
            openEnds = new List<JObject>();

            var visited = new HashSet<long>();
            var ordered = new List<Element>();
            var queue = new Queue<(Element El, int Depth)>();

            long startId = RevitCompat.GetIdValue(startEl.Id);
            visited.Add(startId);
            queue.Enqueue((startEl, 0));

            while (queue.Count > 0)
            {
                var (curr, depth) = queue.Dequeue();
                ordered.Add(curr);
                long currId = RevitCompat.GetIdValue(curr.Id);

                List<Connector> conns = GetConnectors(curr);
                int connectedNeighbors = 0;

                foreach (Connector c in conns)
                {
                    if (!c.IsConnected)
                    {
                        openEnds.Add(FormatConnectorJson(curr, c));
                        continue;
                    }

                    bool hasOther = false;
                    foreach (Connector other in c.AllRefs)
                    {
                        if (other?.Owner == null) continue;
                        long otherId = RevitCompat.GetIdValue(other.Owner.Id);
                        if (otherId == currId) continue;
                        // Skip MEPSystem logical owners
                        if (other.Owner is MEPSystem) continue;

                        hasOther = true;
                        if (depth < maxDepth && visited.Add(otherId))
                        {
                            queue.Enqueue((other.Owner, depth + 1));
                        }
                    }

                    if (hasOther) connectedNeighbors++;
                }

                if (connectedNeighbors >= 3)
                {
                    branchIds.Add(currId);
                }
            }

            return ordered;
        }

        public static JObject FormatConnectorJson(Element owner, Connector c)
        {
            string sizeMm = null;
            try
            {
                switch (c.Shape)
                {
                    case ConnectorProfileType.Round:
                        sizeMm = $"Ø{UnitConverter.FeetToMm(c.Radius * 2.0, 1)}";
                        break;
                    case ConnectorProfileType.Rectangular:
                    case ConnectorProfileType.Oval:
                        sizeMm = $"{UnitConverter.FeetToMm(c.Width, 1)}x{UnitConverter.FeetToMm(c.Height, 1)}";
                        break;
                }
            }
            catch { }

            XYZ dir = null;
            try { dir = c.CoordinateSystem?.BasisZ; } catch { }

            return new JObject
            {
                ["elementId"] = RevitCompat.GetIdValue(owner.Id),
                ["category"] = owner.Category?.Name,
                ["name"] = owner.Name,
                ["connectorId"] = c.Id,
                ["domain"] = c.Domain.ToString(),
                ["shape"] = c.Shape.ToString(),
                ["sizeMm"] = sizeMm,
                ["pointMm"] = new JArray(UnitConverter.PointFeetToMm(c.Origin.X, c.Origin.Y, c.Origin.Z)),
                ["direction"] = dir != null
                    ? new JArray(Math.Round(dir.X, 3), Math.Round(dir.Y, 3), Math.Round(dir.Z, 3))
                    : null
            };
        }

        public static string GetMepSystemName(Element el)
        {
            if (el is MEPCurve curve && curve.MEPSystem != null)
                return curve.MEPSystem.Name;

            Parameter sysParam = el.get_Parameter(BuiltInParameter.RBS_SYSTEM_NAME_PARAM);
            if (sysParam != null && sysParam.HasValue)
                return sysParam.AsString();

            return null;
        }

        public static bool ConnectorsMatchSizeAndShape(Connector a, Connector b)
        {
            if (a.Shape != b.Shape) return false;
            try
            {
                if (a.Shape == ConnectorProfileType.Round)
                    return Math.Abs(a.Radius - b.Radius) < 1e-4;
                if (a.Shape == ConnectorProfileType.Rectangular || a.Shape == ConnectorProfileType.Oval)
                    return Math.Abs(a.Width - b.Width) < 1e-4 && Math.Abs(a.Height - b.Height) < 1e-4;
            }
            catch { }
            return true;
        }

        public static bool SetDoubleParam(Element el, BuiltInParameter bip, double val)
        {
            return TrySetDoubleParam(el, bip, val, bip.ToString(), out _);
        }

        public static bool TrySetDoubleParam(Element el, BuiltInParameter bip, double val, string label, out string error)
        {
            error = null;
            Parameter p = el.get_Parameter(bip);
            if (p == null)
            {
                error = $"Parameter '{label}' is not available on this element (check round vs rectangular profile).";
                return false;
            }
            if (p.IsReadOnly)
            {
                error = $"Parameter '{label}' is read-only.";
                return false;
            }
            try
            {
                if (!p.Set(val))
                {
                    error = $"Revit refused to set '{label}' to requested size.";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = $"Revit rejected '{label}': {ex.Message}";
                return false;
            }
        }

        public static List<Vec3Mm> ApplyOptionalLevelOffset(List<Vec3Mm> points, Level level, double? offsetMm)
        {
            if (!offsetMm.HasValue) return points;
            double targetZMm = UnitConverter.FeetToMm(level.Elevation, 4) + offsetMm.Value;
            return points.Select(p => new Vec3Mm(p.X, p.Y, targetZMm)).ToList();
        }
    }
}
