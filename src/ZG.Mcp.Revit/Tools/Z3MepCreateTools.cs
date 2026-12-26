using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using ZG.Mcp.Core;
using ZG.Mcp.Revit.Compat;
using ZG.Mcp.Revit.Dispatch;

namespace ZG.Mcp.Revit.Tools
{
    public static class Z3MepCreateTools
    {
        public static void RegisterAll(ToolRegistry registry, RevitDispatcher dispatcher)
        {
            Register(registry, dispatcher, Z3ToolSchemas.CreatePipes, HandleCreatePipes);
            Register(registry, dispatcher, Z3ToolSchemas.CreateDucts, HandleCreateDucts);
            Register(registry, dispatcher, Z3ToolSchemas.CreateCableTrays, HandleCreateCableTrays);
            Register(registry, dispatcher, Z3ToolSchemas.CreateConduits, HandleCreateConduits);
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
        // 1. create_pipes
        // =====================================================================
        private static ToolResult HandleCreatePipes(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            if (!RevitModellingHelpers.TryParsePointListMm(args?["pointsMm"], out List<Vec3Mm> rawPts))
                return ToolResult.Error("INVALID_PARAMS", "Provide 'pointsMm' as an array of >= 2 [x,y,z] mm points.", "Example: [[0,0,2800],[5000,0,2800]].");

            Level level = RevitModellingHelpers.ResolveLevel(doc, args?["levelId"]?.Value<long?>(), args?["level"]?.Value<string>(), out ToolResult lvlErr);
            if (level == null) return lvlErr;

            PipingSystemType sysType = RevitModellingHelpers.ResolveElementType<PipingSystemType>(
                doc, args?["systemTypeId"]?.Value<long?>(), args?["systemType"]?.Value<string>(), null, out ToolResult sysErr);
            if (sysType == null) return sysErr;

            if (!MepHelpers.TryResolveSizeArgs(args, allowRect: false, requireSize: false, out MepSizeSpec size, out ToolResult sizeErr))
                return sizeErr;

            double? offsetMm = args?["offsetMm"]?.Value<double?>();
            List<Vec3Mm> positioned = MepHelpers.ApplyOptionalLevelOffset(rawPts, level, offsetMm);

            double slopePermille = MepMath.ResolveSlopePermille(
                args?["slopePermille"]?.Value<double?>(),
                args?["slopePercent"]?.Value<double?>());

            if (!MepMath.TryAnalyzeRoutePolyline(positioned, Math.Abs(slopePermille) > 1e-9 ? (double?)slopePermille : null, out RouteAnalysisResult analysis, out string routeErr))
                return ToolResult.Error("INVALID_GEOMETRY", routeErr, "Provide >=2 distinct points (>= 1.2 mm per leg, no 180° hairpin turns).");

            if (!RevitModellingHelpers.CheckBatchLimit(analysis.Legs.Count, "pipe legs", out ToolResult batchErr))
                return batchErr;

            bool routeHasBend = analysis.Bends.Any(b => b.TurnAngleDeg > 0.5);
            PipeType pipeType = MepHelpers.ResolvePipeType(
                doc, args?["pipeTypeId"]?.Value<long?>(), args?["pipeType"]?.Value<string>(), routeHasBend, out bool typeChosenAutomatically, out ToolResult ptErr, size);
            if (pipeType == null) return ptErr;

            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;
            return BuildMepRoute(
                doc,
                $"ZG: create {analysis.Legs.Count} pipe leg(s)",
                "pipe",
                analysis,
                size,
                dryRun,
                (p0, p1) => Pipe.Create(doc, sysType.Id, pipeType.Id, level.Id, p0, p1),
                new JObject
                {
                    ["systemType"] = sysType.Name,
                    ["pipeType"] = RevitModellingHelpers.FormatTypeLabel(pipeType),
                    ["typeChosenAutomatically"] = typeChosenAutomatically,
                    ["level"] = level.Name,
                    ["slopePermille"] = slopePermille
                });
        }

        // =====================================================================
        // 2. create_ducts
        // =====================================================================
        private static ToolResult HandleCreateDucts(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            if (!RevitModellingHelpers.TryParsePointListMm(args?["pointsMm"], out List<Vec3Mm> rawPts))
                return ToolResult.Error("INVALID_PARAMS", "Provide 'pointsMm' as an array of >= 2 [x,y,z] mm points.", "Example: [[0,0,3000],[6000,0,3000]].");

            Level level = RevitModellingHelpers.ResolveLevel(doc, args?["levelId"]?.Value<long?>(), args?["level"]?.Value<string>(), out ToolResult lvlErr);
            if (level == null) return lvlErr;

            MechanicalSystemType sysType = RevitModellingHelpers.ResolveElementType<MechanicalSystemType>(
                doc, args?["systemTypeId"]?.Value<long?>(), args?["systemType"]?.Value<string>(), null, out ToolResult sysErr);
            if (sysType == null) return sysErr;

            if (!MepHelpers.TryResolveSizeArgs(args, allowRect: true, requireSize: false, out MepSizeSpec size, out ToolResult sizeErr))
                return sizeErr;

            List<Vec3Mm> positioned = MepHelpers.ApplyOptionalLevelOffset(rawPts, level, args?["offsetMm"]?.Value<double?>());
            if (!MepMath.TryAnalyzeRoutePolyline(positioned, null, out RouteAnalysisResult analysis, out string routeErr))
                return ToolResult.Error("INVALID_GEOMETRY", routeErr, "Provide >=2 distinct points (>= 1.2 mm per leg, no 180° hairpin turns).");

            if (!RevitModellingHelpers.CheckBatchLimit(analysis.Legs.Count, "duct legs", out ToolResult batchErr))
                return batchErr;

            string ductTypeName = args?["ductType"]?.Value<string>();
            long? ductTypeId = args?["ductTypeId"]?.Value<long?>();
            bool routeHasBend = analysis.Bends.Any(b => b.TurnAngleDeg > 0.5);
            MepShapeKind? desiredShape = size?.Shape;

            DuctType ductType = MepHelpers.ResolveDuctType(
                doc, ductTypeId, ductTypeName, desiredShape, routeHasBend, out bool typeChosenAutomatically, out ToolResult dtErr, size);
            if (ductType == null) return dtErr;

            MepShapeKind? ductProfile = MepHelpers.MapConnectorProfile(ductType.Shape);
            if (size != null && ductProfile.HasValue)
            {
                ToolResult profileErr = MepRoutingSelection.ValidateSizeAgainstProfile(
                    size, ductProfile.Value, RevitModellingHelpers.FormatTypeLabel(ductType));
                if (profileErr != null) return profileErr;
            }

            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;
            return BuildMepRoute(
                doc,
                $"ZG: create {analysis.Legs.Count} duct leg(s)",
                "duct",
                analysis,
                size,
                dryRun,
                (p0, p1) => Duct.Create(doc, sysType.Id, ductType.Id, level.Id, p0, p1),
                new JObject
                {
                    ["systemType"] = sysType.Name,
                    ["ductType"] = RevitModellingHelpers.FormatTypeLabel(ductType),
                    ["typeChosenAutomatically"] = typeChosenAutomatically,
                    ["level"] = level.Name
                });
        }

        // =====================================================================
        // 3. create_cable_trays
        // =====================================================================
        private static ToolResult HandleCreateCableTrays(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            if (!RevitModellingHelpers.TryParsePointListMm(args?["pointsMm"], out List<Vec3Mm> rawPts))
                return ToolResult.Error("INVALID_PARAMS", "Provide 'pointsMm' as an array of >= 2 [x,y,z] mm points.", "Example: [[0,0,2900],[5000,0,2900]].");

            Level level = RevitModellingHelpers.ResolveLevel(doc, args?["levelId"]?.Value<long?>(), args?["level"]?.Value<string>(), out ToolResult lvlErr);
            if (level == null) return lvlErr;

            CableTrayType trayType = RevitModellingHelpers.ResolveElementType<CableTrayType>(
                doc, args?["trayTypeId"]?.Value<long?>(), args?["trayType"]?.Value<string>(), null, out ToolResult ttErr);
            if (trayType == null) return ttErr;

            if (!MepHelpers.TryResolveSizeArgs(args, allowRect: true, requireSize: false, out MepSizeSpec size, out ToolResult sizeErr))
                return sizeErr;

            List<Vec3Mm> positioned = MepHelpers.ApplyOptionalLevelOffset(rawPts, level, args?["offsetMm"]?.Value<double?>());
            if (!MepMath.TryAnalyzeRoutePolyline(positioned, null, out RouteAnalysisResult analysis, out string routeErr))
                return ToolResult.Error("INVALID_GEOMETRY", routeErr, "Provide >=2 distinct points (>= 1.2 mm per leg).");

            if (!RevitModellingHelpers.CheckBatchLimit(analysis.Legs.Count, "cable tray legs", out ToolResult batchErr))
                return batchErr;

            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;
            return BuildMepRoute(
                doc,
                $"ZG: create {analysis.Legs.Count} cable tray leg(s)",
                "cable tray",
                analysis,
                size,
                dryRun,
                (p0, p1) => CableTray.Create(doc, trayType.Id, p0, p1, level.Id),
                new JObject
                {
                    ["trayType"] = trayType.Name,
                    ["level"] = level.Name
                });
        }

        // =====================================================================
        // 4. create_conduits
        // =====================================================================
        private static ToolResult HandleCreateConduits(UIApplication uiApp, JObject args)
        {
            Document doc = Z0Tools.ResolveDocument(uiApp, args?["document"]?.Value<string>(), out ToolResult docErr);
            if (doc == null) return docErr;

            if (!RevitModellingHelpers.TryParsePointListMm(args?["pointsMm"], out List<Vec3Mm> rawPts))
                return ToolResult.Error("INVALID_PARAMS", "Provide 'pointsMm' as an array of >= 2 [x,y,z] mm points.", "Example: [[0,0,2850],[4000,0,2850]].");

            Level level = RevitModellingHelpers.ResolveLevel(doc, args?["levelId"]?.Value<long?>(), args?["level"]?.Value<string>(), out ToolResult lvlErr);
            if (level == null) return lvlErr;

            ConduitType conduitType = RevitModellingHelpers.ResolveElementType<ConduitType>(
                doc, args?["conduitTypeId"]?.Value<long?>(), args?["conduitType"]?.Value<string>(), null, out ToolResult ctErr);
            if (conduitType == null) return ctErr;

            if (!MepHelpers.TryResolveSizeArgs(args, allowRect: false, requireSize: false, out MepSizeSpec size, out ToolResult sizeErr))
                return sizeErr;

            List<Vec3Mm> positioned = MepHelpers.ApplyOptionalLevelOffset(rawPts, level, args?["offsetMm"]?.Value<double?>());
            if (!MepMath.TryAnalyzeRoutePolyline(positioned, null, out RouteAnalysisResult analysis, out string routeErr))
                return ToolResult.Error("INVALID_GEOMETRY", routeErr, "Provide >=2 distinct points (>= 1.2 mm per leg).");

            if (!RevitModellingHelpers.CheckBatchLimit(analysis.Legs.Count, "conduit legs", out ToolResult batchErr))
                return batchErr;

            bool dryRun = args?["dry_run"]?.Value<bool?>() ?? false;
            return BuildMepRoute(
                doc,
                $"ZG: create {analysis.Legs.Count} conduit leg(s)",
                "conduit",
                analysis,
                size,
                dryRun,
                (p0, p1) => Conduit.Create(doc, conduitType.Id, p0, p1, level.Id),
                new JObject
                {
                    ["conduitType"] = conduitType.Name,
                    ["level"] = level.Name
                });
        }

        internal static ToolResult BuildMepRoute(
            Document doc,
            string undoName,
            string label,
            RouteAnalysisResult analysis,
            MepSizeSpec size,
            bool dryRun,
            Func<XYZ, XYZ, MEPCurve> createSegment,
            JObject extraData)
        {
            return RevitTransactionHelper.RunWrite(doc, undoName, dryRun, warnings =>
            {
                var segments = new List<MEPCurve>(analysis.Legs.Count);
                var segmentIds = new JArray();
                var fittingIds = new JArray();

                for (int i = 0; i < analysis.Legs.Count; i++)
                {
                    RouteLegMm leg = analysis.Legs[i];
                    XYZ p0 = RevitModellingHelpers.ToXyzFeet(leg.Start);
                    XYZ p1 = RevitModellingHelpers.ToXyzFeet(leg.End);

                    MEPCurve curve = createSegment(p0, p1);
                    if (size != null && !MepHelpers.TryApplyCurveSize(curve, size, out ToolResult sizeFailErr))
                        return sizeFailErr;

                    segments.Add(curve);
                    segmentIds.Add(RevitCompat.GetIdValue(curve.Id));
                }

                // Insert elbows at every bend using Routing Preferences; rollback with NO_FITTING if Revit cannot fit.
                for (int i = 0; i < segments.Count - 1; i++)
                {
                    RouteBendMm bend = analysis.Bends.FirstOrDefault(b => b.VertexIndex == i + 1);
                    double turnDeg = bend?.TurnAngleDeg ?? 0.0;
                    XYZ vertexFt = RevitModellingHelpers.ToXyzFeet(analysis.Points[i + 1]);

                    if (turnDeg <= 0.5)
                    {
                        // Collinear join: union or direct connect
                        Connector c1 = MepHelpers.FindClosestConnector(segments[i], vertexFt, openOnly: true);
                        Connector c2 = MepHelpers.FindClosestConnector(segments[i + 1], vertexFt, openOnly: true);
                        if (c1 != null && c2 != null)
                        {
                            try
                            {
                                FamilyInstance u = doc.Create.NewUnionFitting(c1, c2);
                                if (u != null) fittingIds.Add(RevitCompat.GetIdValue(u.Id));
                            }
                            catch
                            {
                                c1.ConnectTo(c2);
                            }
                        }
                        continue;
                    }

                    if (!MepHelpers.TryInsertElbowAtBend(doc, segments[i], segments[i + 1], vertexFt, turnDeg, out FamilyInstance elbow, out ToolResult fitErr))
                        return fitErr;

                    fittingIds.Add(RevitCompat.GetIdValue(elbow.Id));
                }

                var data = extraData != null ? (JObject)extraData.DeepClone() : new JObject();
                data["segmentIds"] = segmentIds;
                data["fittingIds"] = fittingIds;
                data["ids"] = new JArray(segmentIds.Concat(fittingIds));
                data["totalLengthMm"] = Math.Round(analysis.TotalLengthMm, 1);

                return ToolResult.Ok(
                    $"Created {segmentIds.Count} {label} segment(s) and {fittingIds.Count} fitting(s) (total {Math.Round(analysis.TotalLengthMm, 0)} mm).",
                    data,
                    warnings);
            });
        }
    }
}
