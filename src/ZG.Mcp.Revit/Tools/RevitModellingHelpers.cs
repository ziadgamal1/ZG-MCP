using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Newtonsoft.Json.Linq;
using ZG.Mcp.Core;
using ZG.Mcp.Revit.Compat;

namespace ZG.Mcp.Revit.Tools
{
    internal static class RevitModellingHelpers
    {
        public static bool CheckBatchLimit(int count, string label, out ToolResult error)
        {
            error = null;
            if (ModellingMath.TryValidateBatchCount(count, label, out string msg, out string fix))
                return true;

            error = ToolResult.Error("TOO_MANY", msg, fix);
            return false;
        }

        /// <summary>
        /// Checks worksharing checkout &amp; central-update status before writing. Refuses non-editable
        /// elements with owner names and never syncs with central.
        /// </summary>
        public static bool CheckWorksharingEditable(Document doc, IEnumerable<ElementId> ids, out ToolResult error)
        {
            error = null;
            if (doc == null || !doc.IsWorkshared || ids == null)
                return true;

            var ownedByOthers = new List<string>();
            var outOfDate = new List<string>();

            foreach (ElementId id in ids.Distinct())
            {
                if (!RevitCompat.IsValidId(id)) continue;
                long idVal = RevitCompat.GetIdValue(id);

                CheckoutStatus checkout = WorksharingUtils.GetCheckoutStatus(doc, id, out string owner);
                if (checkout == CheckoutStatus.OwnedByOtherUser)
                {
                    ownedByOthers.Add($"{idVal} (owner: {owner})");
                    continue;
                }

                ModelUpdatesStatus updates = WorksharingUtils.GetModelUpdatesStatus(doc, id);
                if (updates == ModelUpdatesStatus.UpdatedInCentral || updates == ModelUpdatesStatus.DeletedInCentral)
                {
                    outOfDate.Add($"{idVal} ({updates})");
                }
            }

            if (ownedByOthers.Count > 0)
            {
                string list = string.Join(", ", ownedByOthers.Take(10));
                if (ownedByOthers.Count > 10) list += $" (+{ownedByOthers.Count - 10} more)";
                error = ToolResult.Error(
                    "ELEMENT_NOT_EDITABLE",
                    $"Cannot modify workshared element(s) owned by another user: {list}.",
                    "Ask the owner(s) to relinquish or place a borrowing request in Revit, then retry.");
                return false;
            }

            if (outOfDate.Count > 0)
            {
                string list = string.Join(", ", outOfDate.Take(10));
                if (outOfDate.Count > 10) list += $" (+{outOfDate.Count - 10} more)";
                error = ToolResult.Error(
                    "ELEMENT_OUT_OF_DATE",
                    $"Workshared element(s) are out of date with the central model: {list}.",
                    "Run Reload Latest in Revit before modifying these elements.");
                return false;
            }

            return true;
        }

        public static Level ResolveLevel(Document doc, long? levelId, string levelName, out ToolResult error)
        {
            error = null;
            var levels = new FilteredElementCollector(doc)
                .OfClass(typeof(Level))
                .Cast<Level>()
                .OrderBy(l => l.Elevation)
                .ToList();

            if (levelId.HasValue)
            {
                Level byId = doc.GetElement(RevitCompat.CreateElementId(levelId.Value)) as Level;
                if (byId != null) return byId;

                string avail = string.Join(", ", levels.Select(l => $"{l.Name} ({RevitCompat.GetIdValue(l.Id)})"));
                error = ToolResult.Error("LEVEL_NOT_FOUND", $"Level id {levelId.Value} not found.", $"Existing levels: {avail}.");
                return null;
            }

            if (string.IsNullOrWhiteSpace(levelName))
            {
                if (levels.Count > 0)
                    return levels[0];
                error = ToolResult.Error("LEVEL_NOT_FOUND", "No levels exist in the document.", "Create a level with create_levels first.");
                return null;
            }

            string trimmed = levelName.Trim();
            Level exact = levels.FirstOrDefault(l => l.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;

            List<string> closest = ModellingMath.FindClosestNames(trimmed, levels.Select(l => l.Name), 5);
            string suggest = closest.Count > 0 ? string.Join(", ", closest) : "(none)";
            error = ToolResult.Error("LEVEL_NOT_FOUND", $"Level '{trimmed}' not found.", $"Closest existing levels: {suggest}.");
            return null;
        }

        public static T ResolveElementType<T>(
            Document doc,
            long? typeId,
            string typeName,
            BuiltInCategory? categoryFilter,
            out ToolResult error,
            Func<T, bool> predicate = null) where T : ElementType
        {
            error = null;

            FilteredElementCollector col = new FilteredElementCollector(doc).OfClass(typeof(T));
            if (categoryFilter.HasValue)
                col.OfCategory(categoryFilter.Value);

            var candidates = col.Cast<T>()
                .Where(t => t != null && (predicate == null || predicate(t)))
                .ToList();

            if (typeId.HasValue)
            {
                T byId = doc.GetElement(RevitCompat.CreateElementId(typeId.Value)) as T;
                if (byId != null && (predicate == null || predicate(byId)))
                    return byId;

                List<string> top = candidates.Take(5).Select(FormatTypeLabel).ToList();
                error = ToolResult.Error(
                    "TYPE_NOT_FOUND",
                    $"Type id {typeId.Value} not found for {typeof(T).Name}.",
                    $"Available types: {(top.Count > 0 ? string.Join(", ", top) : "(none loaded)")}.");
                return null;
            }

            if (string.IsNullOrWhiteSpace(typeName))
            {
                if (candidates.Count > 0)
                    return candidates[0];

                error = ToolResult.Error(
                    "TYPE_NOT_FOUND",
                    $"No {typeof(T).Name} loaded in '{doc.Title}'.",
                    "Load a suitable family into the Revit model first.");
                return null;
            }

            string trimmed = typeName.Trim();
            // 1. Exact "Family: Type"
            T match = candidates.FirstOrDefault(t => FormatTypeLabel(t).Equals(trimmed, StringComparison.OrdinalIgnoreCase));
            // 2. Exact Type Name
            if (match == null)
                match = candidates.FirstOrDefault(t => t.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
            // 3. Family + space + Type fallback
            if (match == null)
                match = candidates.FirstOrDefault(t => $"{t.FamilyName} {t.Name}".Equals(trimmed, StringComparison.OrdinalIgnoreCase));

            if (match != null) return match;

            List<string> closest = ModellingMath.FindClosestNames(trimmed, candidates.Select(FormatTypeLabel), 5);
            string suggest = closest.Count > 0 ? string.Join(", ", closest) : "(none loaded)";
            error = ToolResult.Error(
                "TYPE_NOT_FOUND",
                $"Type '{trimmed}' not found.",
                $"Closest existing types: {suggest}.");
            return null;
        }

        public static string FormatTypeLabel(ElementType et)
        {
            if (et == null) return string.Empty;
            return string.IsNullOrWhiteSpace(et.FamilyName) ? et.Name : $"{et.FamilyName}: {et.Name}";
        }

        public static bool TryParseVec3Mm(JToken token, out Vec3Mm vec)
        {
            vec = default;
            if (!(token is JArray arr) || arr.Count != 3) return false;
            try
            {
                double x = arr[0].Value<double>();
                double y = arr[1].Value<double>();
                double z = arr[2].Value<double>();
                if (double.IsNaN(x) || double.IsInfinity(x) ||
                    double.IsNaN(y) || double.IsInfinity(y) ||
                    double.IsNaN(z) || double.IsInfinity(z))
                    return false;
                vec = new Vec3Mm(x, y, z);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool TryParsePointListMm(JToken token, out List<Vec3Mm> points)
        {
            points = null;
            if (!(token is JArray arr)) return false;
            var list = new List<Vec3Mm>(arr.Count);
            foreach (JToken item in arr)
            {
                if (!TryParseVec3Mm(item, out Vec3Mm pt))
                    return false;
                list.Add(pt);
            }
            points = list;
            return true;
        }

        public static bool TryParseElementIds(
            JToken token,
            string paramName,
            out List<ElementId> ids,
            out bool wasProvided,
            out ToolResult error)
        {
            ids = new List<ElementId>();
            if (!ElementIdParser.TryParse(token, paramName, RevitCompat.Supports64BitIds, out List<long> rawIds, out wasProvided, out error))
                return false;

            foreach (long raw in rawIds)
                ids.Add(RevitCompat.CreateElementId(raw));
            return true;
        }

        public static ToolResult BuildMissingElementsError(IReadOnlyList<long> missingIds, string paramName = "elementIds")
        {
            string preview = string.Join(", ", missingIds.Take(10));
            if (missingIds.Count > 10)
                preview += $" (+{missingIds.Count - 10} more)";
            return ToolResult.Error(
                "NOT_FOUND",
                $"Element id(s) in '{paramName}' not found: {preview}.",
                "Verify ids with find_elements and retry; nothing was changed.",
                new JObject { ["missingIds"] = new JArray(missingIds) });
        }

        public static XYZ ToXyzFeet(Vec3Mm mm) =>
            new XYZ(UnitConverter.MmToFeet(mm.X), UnitConverter.MmToFeet(mm.Y), UnitConverter.MmToFeet(mm.Z));

        public static XYZ ToXyzFeetAtZ(Vec3Mm mm, double zFeet) =>
            new XYZ(UnitConverter.MmToFeet(mm.X), UnitConverter.MmToFeet(mm.Y), zFeet);

        public static CurveLoop BuildCurveLoop(IReadOnlyList<Vec3Mm> loop, double zFeet)
        {
            var cl = new CurveLoop();
            int n = loop.Count;
            for (int i = 0; i < n; i++)
            {
                XYZ a = ToXyzFeetAtZ(loop[i], zFeet);
                XYZ b = ToXyzFeetAtZ(loop[(i + 1) % n], zFeet);
                cl.Append(Line.CreateBound(a, b));
            }
            return cl;
        }

        public static CurveArray BuildCurveArray(IReadOnlyList<Vec3Mm> loop, double zFeet)
        {
            var arr = new CurveArray();
            int n = loop.Count;
            for (int i = 0; i < n; i++)
            {
                XYZ a = ToXyzFeetAtZ(loop[i], zFeet);
                XYZ b = ToXyzFeetAtZ(loop[(i + 1) % n], zFeet);
                arr.Append(Line.CreateBound(a, b));
            }
            return arr;
        }

        public static ParameterValueSpec MapForgeSpec(ForgeTypeId dataType)
        {
            if (dataType == null || dataType.Empty())
                return ParameterValueSpec.RawDouble;

            if (dataType == SpecTypeId.Length ||
                dataType == SpecTypeId.PipeSize ||
                dataType == SpecTypeId.DuctSize ||
                dataType == SpecTypeId.SectionDimension ||
                dataType == SpecTypeId.SheetLength)
                return ParameterValueSpec.LengthMm;

            if (dataType == SpecTypeId.Area || dataType == SpecTypeId.CrossSection)
                return ParameterValueSpec.AreaSqM;

            if (dataType == SpecTypeId.Volume)
                return ParameterValueSpec.VolumeCuM;

            if (dataType == SpecTypeId.Angle || dataType == SpecTypeId.RotationAngle)
                return ParameterValueSpec.AngleDeg;

            if (dataType == SpecTypeId.Slope)
                return ParameterValueSpec.SlopeDeg;

            return ParameterValueSpec.RawDouble;
        }
    }
}
