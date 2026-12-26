using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace ZG.Mcp.Core
{
    /// <summary>
    /// Strict all-or-nothing ElementId list parser with Revit version range checks.
    /// </summary>
    public static class ElementIdParser
    {
        public static long GetMaxSupportedId(bool is64BitIds) =>
            is64BitIds ? long.MaxValue : int.MaxValue;

        public static bool TryParse(
            JToken token,
            string paramName,
            bool is64BitIds,
            out List<long> ids,
            out bool wasProvided,
            out ToolResult error)
        {
            ids = new List<long>();
            wasProvided = false;
            error = null;

            string label = string.IsNullOrWhiteSpace(paramName) ? "elementIds" : paramName;
            long maxId = GetMaxSupportedId(is64BitIds);

            if (token == null || token.Type == JTokenType.Null)
                return true;

            wasProvided = true;

            if (!(token is JArray arr))
            {
                error = ToolResult.Error(
                    "INVALID_ID",
                    $"Invalid '{label}': expected an array of integer element ids in range 1..{maxId}, got {token.Type}.",
                    $"Pass an array of positive integer ids (1..{maxId}) for '{label}'.");
                return false;
            }

            for (int i = 0; i < arr.Count; i++)
            {
                if (!TryParseOneToken(arr[i], maxId, out long parsed))
                {
                    string rawVal = FormatRawValue(arr[i]);
                    error = ToolResult.Error(
                        "INVALID_ID",
                        $"Invalid element id in '{label}' at index {i}: {rawVal}. Supported id range for this Revit version is 1..{maxId}.",
                        $"Fix or remove entry at index {i} in '{label}' (supported range 1..{maxId}); nothing was changed.",
                        new JObject
                        {
                            ["parameter"] = label,
                            ["index"] = i,
                            ["value"] = arr[i]?.DeepClone() ?? JValue.CreateNull(),
                            ["minId"] = 1L,
                            ["maxId"] = maxId
                        });
                    return false;
                }

                ids.Add(parsed);
            }

            return true;
        }

        public static bool TryParseSingle(
            JToken token,
            string paramName,
            bool is64BitIds,
            out long id,
            out ToolResult error)
        {
            id = 0;
            error = null;
            string label = string.IsNullOrWhiteSpace(paramName) ? "id" : paramName;
            long maxId = GetMaxSupportedId(is64BitIds);

            if (TryParseOneToken(token, maxId, out id))
                return true;

            string rawVal = FormatRawValue(token);
            error = ToolResult.Error(
                "INVALID_ID",
                $"Invalid element id for '{label}': {rawVal}. Supported id range for this Revit version is 1..{maxId}.",
                $"Pass a positive integer id in range 1..{maxId} for '{label}'.");
            return false;
        }

        private static bool TryParseOneToken(JToken tok, long maxId, out long value)
        {
            value = 0;
            if (!ToolArgumentValidator.TryExtractExactInt64(tok, out long parsed))
                return false;
            if (parsed < 1L || parsed > maxId)
                return false;
            value = parsed;
            return true;
        }

        private static string FormatRawValue(JToken tok)
        {
            if (tok == null || tok.Type == JTokenType.Null) return "null";
            return tok.Type == JTokenType.String ? $"\"{(string)tok}\"" : tok.ToString(Newtonsoft.Json.Formatting.None);
        }
    }

    /// <summary>
    /// Plain-data snapshot of an open Revit document used for pure document resolution.
    /// </summary>
    public sealed class OpenDocumentInfo
    {
        public int Index { get; }
        public string Title { get; }
        public string PathName { get; }

        public OpenDocumentInfo(int index, string title, string pathName)
        {
            Index = index;
            Title = title ?? string.Empty;
            PathName = pathName ?? string.Empty;
        }
    }

    /// <summary>
    /// Resolves an open document by full path, exact title (takes precedence over filename), or filename,
    /// returning AMBIGUOUS_DOCUMENT with full paths whenever multiple open documents match.
    /// </summary>
    public static class DocumentResolver
    {
        public static bool Resolve(
            IReadOnlyList<OpenDocumentInfo> openDocs,
            int? activeIndex,
            string requested,
            out int matchedIndex,
            out ToolResult error)
        {
            matchedIndex = -1;
            error = null;

            IReadOnlyList<OpenDocumentInfo> docs = openDocs ?? Array.Empty<OpenDocumentInfo>();

            if (string.IsNullOrWhiteSpace(requested))
            {
                if (activeIndex.HasValue && activeIndex.Value >= 0 && activeIndex.Value < docs.Count)
                {
                    matchedIndex = docs[activeIndex.Value].Index;
                    return true;
                }

                error = ToolResult.Error(
                    "NO_ACTIVE_DOCUMENT",
                    "No active Revit document is open.",
                    "Open a Revit project or family document and retry.");
                return false;
            }

            string trimmed = requested.Trim();
            string normalizedRequestedPath = NormalizePath(trimmed);

            // 1. Full path match
            var pathMatches = docs
                .Where(d => !string.IsNullOrWhiteSpace(d.PathName) &&
                            NormalizePath(d.PathName).Equals(normalizedRequestedPath, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (pathMatches.Count == 1)
            {
                matchedIndex = pathMatches[0].Index;
                return true;
            }
            if (pathMatches.Count > 1)
            {
                error = BuildAmbiguousError(trimmed, pathMatches);
                return false;
            }

            // 2. Exact title match (wins over file name match)
            var titleMatches = docs
                .Where(d => d.Title.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (titleMatches.Count == 1)
            {
                matchedIndex = titleMatches[0].Index;
                return true;
            }
            if (titleMatches.Count > 1)
            {
                error = BuildAmbiguousError(trimmed, titleMatches);
                return false;
            }

            // 3. File name match
            var fileMatches = docs
                .Where(d => !string.IsNullOrWhiteSpace(d.PathName) &&
                            Path.GetFileName(d.PathName).Equals(trimmed, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (fileMatches.Count == 1)
            {
                matchedIndex = fileMatches[0].Index;
                return true;
            }
            if (fileMatches.Count > 1)
            {
                error = BuildAmbiguousError(trimmed, fileMatches);
                return false;
            }

            string available = docs.Count > 0
                ? string.Join(", ", docs.Select(FormatDocLabel))
                : "(none)";
            error = ToolResult.Error(
                "DOCUMENT_NOT_FOUND",
                $"Open document '{trimmed}' not found.",
                $"Use one of the currently open documents: {available}.");
            return false;
        }

        private static ToolResult BuildAmbiguousError(string requested, List<OpenDocumentInfo> matches)
        {
            var paths = new JArray(matches.Select(m => string.IsNullOrWhiteSpace(m.PathName) ? "(unsaved)" : m.PathName));
            string listed = string.Join("; ", matches.Select(m =>
                string.IsNullOrWhiteSpace(m.PathName) ? $"'{m.Title}' (unsaved)" : m.PathName));

            return ToolResult.Error(
                "AMBIGUOUS_DOCUMENT",
                $"Multiple open documents match '{requested}': {listed}.",
                "Pass the full document path as 'document' to target the exact open document.",
                new JObject
                {
                    ["requested"] = requested,
                    ["matches"] = paths
                });
        }

        private static string FormatDocLabel(OpenDocumentInfo d) =>
            string.IsNullOrWhiteSpace(d.PathName) ? d.Title : $"{d.Title} ({d.PathName})";

        private static string NormalizePath(string raw)
        {
            string replaced = raw.Replace('/', '\\').TrimEnd('\\');
            try
            {
                if (Path.IsPathRooted(replaced))
                    return Path.GetFullPath(replaced).TrimEnd('\\');
            }
            catch
            {
                // Keep normalized string if path characters are unusual.
            }
            return replaced;
        }
    }

    /// <summary>
    /// Formats set_parameters results for atomic (default) vs allowPartial mode.
    /// </summary>
    public static class ParameterBatchHelper
    {
        public static ToolResult BuildResult(
            int totalRequested,
            JArray succeeded,
            JArray errors,
            bool allowPartial,
            List<string> warnings)
        {
            succeeded = succeeded ?? new JArray();
            errors = errors ?? new JArray();

            if (!allowPartial && errors.Count > 0)
            {
                string firstMsg = errors[0]["message"]?.Value<string>() ?? "Parameter update failed.";
                string code = errors.Count == 1
                    ? (errors[0]["code"]?.Value<string>() ?? "SET_PARAMETER_FAILED")
                    : "SET_PARAMETER_FAILED";

                return ToolResult.Error(
                    code,
                    $"{errors.Count}/{totalRequested} parameter update(s) failed. First error: {firstMsg}",
                    "Fix the errors in data.errors and retry, or pass allowPartial: true to commit valid updates.",
                    new JObject
                    {
                        ["updatedCount"] = 0,
                        ["wouldHaveUpdatedCount"] = succeeded.Count,
                        ["errorCount"] = errors.Count,
                        ["errors"] = errors
                    });
            }

            if (succeeded.Count == 0 && errors.Count > 0)
            {
                string firstMsg = errors[0]["message"]?.Value<string>() ?? "All parameter updates failed.";
                return ToolResult.Error(
                    errors[0]["code"]?.Value<string>() ?? "SET_PARAMETER_FAILED",
                    $"0/{totalRequested} parameter updates succeeded. First error: {firstMsg}",
                    "Inspect parameter names, storage types, and readOnly flags with get_element.",
                    new JObject
                    {
                        ["updatedCount"] = 0,
                        ["errorCount"] = errors.Count,
                        ["errors"] = errors
                    });
            }

            if (errors.Count > 0 && warnings != null)
                warnings.Add($"{errors.Count} parameter update(s) failed (see data.errors).");

            return ToolResult.Ok(
                $"Updated {succeeded.Count}/{totalRequested} parameter(s)" + (errors.Count > 0 ? $" ({errors.Count} error(s))." : "."),
                new JObject
                {
                    ["updatedCount"] = succeeded.Count,
                    ["errorCount"] = errors.Count,
                    ["updated"] = succeeded,
                    ["errors"] = errors
                },
                warnings);
        }
    }

    /// <summary>
    /// Plain-data description of an element removed by Document.Delete during family type purge.
    /// </summary>
    public sealed class PurgeDeletedElementInfo
    {
        public long Id { get; }
        public bool IsTargetType { get; }
        public bool IsTargetFamily { get; }
        public bool IsAllowedSubElement { get; }
        public string Label { get; }

        public PurgeDeletedElementInfo(
            long id,
            bool isTargetType,
            bool isTargetFamily,
            bool isAllowedSubElement,
            string label = null)
        {
            Id = id;
            IsTargetType = isTargetType;
            IsTargetFamily = isTargetFamily;
            IsAllowedSubElement = isAllowedSubElement;
            Label = label ?? string.Empty;
        }
    }

    /// <summary>
    /// Verifies that purge_unused_family_types did not cascade-delete live elements outside the purged types/families.
    /// </summary>
    public static class PurgeSafetyHelper
    {
        public static List<PurgeDeletedElementInfo> FindUnexpectedDeletions(IReadOnlyList<PurgeDeletedElementInfo> deleted)
        {
            var unexpected = new List<PurgeDeletedElementInfo>();
            if (deleted == null) return unexpected;

            foreach (PurgeDeletedElementInfo item in deleted)
            {
                if (item == null) continue;
                if (!item.IsTargetType && !item.IsTargetFamily && !item.IsAllowedSubElement)
                {
                    unexpected.Add(item);
                }
            }

            return unexpected;
        }

        public static HashSet<long> CollectUsedTypeIds(
            IEnumerable<long> instanceTypeIds,
            IEnumerable<long> instanceSubComponentTypeIds,
            IEnumerable<long> instanceParameterElementIds,
            IEnumerable<long> elementTypeParameterElementIds,
            IEnumerable<long> routingPreferencePartIds)
        {
            var used = new HashSet<long>();
            AddPositive(used, instanceTypeIds);
            AddPositive(used, instanceSubComponentTypeIds);
            AddPositive(used, instanceParameterElementIds);
            AddPositive(used, elementTypeParameterElementIds);
            AddPositive(used, routingPreferencePartIds);
            return used;
        }

        private static void AddPositive(HashSet<long> target, IEnumerable<long> ids)
        {
            if (ids == null) return;
            foreach (long id in ids)
            {
                if (id > 0) target.Add(id);
            }
        }

        public static ToolResult BuildInUseError(IReadOnlyList<PurgeDeletedElementInfo> unexpected)
        {
            IReadOnlyList<PurgeDeletedElementInfo> items = unexpected ?? Array.Empty<PurgeDeletedElementInfo>();
            var idArr = new JArray(items.Select(x => x.Id));
            string preview = string.Join(", ", items.Take(10).Select(x =>
                string.IsNullOrWhiteSpace(x.Label) ? x.Id.ToString() : $"{x.Id} ({x.Label})"));
            if (items.Count > 10)
                preview += $" (+{items.Count - 10} more)";

            return ToolResult.Error(
                "IN_USE",
                $"Aborted purge because deleting the selected family type(s) would also delete {items.Count} dependent element(s): {preview}.",
                "Filter by a narrower category or familyName, or inspect the reported dependent ids.",
                new JObject
                {
                    ["dependentIds"] = idArr,
                    ["dependentCount"] = items.Count
                });
        }
    }

    public interface ISubTransactionHandle : IDisposable
    {
        bool IsStarted { get; }
        string Start();
        string Commit();
        string RollBack();
    }

    public sealed class ResizeDimensionOp
    {
        public string Name { get; }
        public double RequestedMm { get; }
        public Func<(bool Ok, string Error)> Apply { get; }
        public Func<double?> ReadActualMm { get; }

        public ResizeDimensionOp(
            string name,
            double requestedMm,
            Func<(bool Ok, string Error)> apply,
            Func<double?> readActualMm)
        {
            Name = name ?? string.Empty;
            RequestedMm = requestedMm;
            Apply = apply ?? throw new ArgumentNullException(nameof(apply));
            ReadActualMm = readActualMm ?? throw new ArgumentNullException(nameof(readActualMm));
        }
    }

    /// <summary>
    /// Applies all dimension changes of one MEP element inside a single SubTransaction, verifies
    /// every dimension after application, and rolls back all dimensions together on any failure.
    /// </summary>
    public static class MepResizeHelper
    {
        public const double DefaultSizeToleranceMm = 0.5;

        public static bool TryApplyDimensionsAtomically(
            Func<ISubTransactionHandle> createSubTransaction,
            IReadOnlyList<ResizeDimensionOp> dimensions,
            Action afterApplyBeforeCheck,
            out string error,
            out bool rollbackUnconfirmed,
            out string rollbackStatus,
            double toleranceMm = DefaultSizeToleranceMm)
        {
            error = null;
            rollbackUnconfirmed = false;
            rollbackStatus = null;

            if (createSubTransaction == null)
            {
                error = "Missing SubTransaction factory.";
                return false;
            }
            if (dimensions == null || dimensions.Count == 0)
            {
                error = "No target dimensions specified.";
                return false;
            }

            using (ISubTransactionHandle subTx = createSubTransaction())
            {
                string startStatus = subTx.Start();
                if (!string.Equals(startStatus, "Started", StringComparison.OrdinalIgnoreCase))
                {
                    error = $"Revit did not start resize SubTransaction (status: {startStatus}).";
                    return false;
                }

                try
                {
                    for (int i = 0; i < dimensions.Count; i++)
                    {
                        ResizeDimensionOp dim = dimensions[i];
                        var (ok, applyErr) = dim.Apply();
                        if (!ok)
                        {
                            error = string.IsNullOrWhiteSpace(applyErr)
                                ? $"Revit refused to set '{dim.Name}' to {dim.RequestedMm} mm."
                                : applyErr;
                            RollBackSubTx(subTx, out rollbackUnconfirmed, out rollbackStatus);
                            return false;
                        }
                    }

                    afterApplyBeforeCheck?.Invoke();

                    for (int i = 0; i < dimensions.Count; i++)
                    {
                        ResizeDimensionOp dim = dimensions[i];
                        double? actualMm = dim.ReadActualMm();
                        if (!actualMm.HasValue || Math.Abs(actualMm.Value - dim.RequestedMm) > toleranceMm)
                        {
                            string actualText = actualMm.HasValue ? $"{Math.Round(actualMm.Value, 2)} mm" : "(unavailable)";
                            error = $"Requested {dim.Name} ({Math.Round(dim.RequestedMm, 2)} mm) was not applied (actual: {actualText}).";
                            RollBackSubTx(subTx, out rollbackUnconfirmed, out rollbackStatus);
                            return false;
                        }
                    }

                    string commitStatus = subTx.Commit();
                    if (!string.Equals(commitStatus, "Committed", StringComparison.OrdinalIgnoreCase))
                    {
                        error = $"Resize SubTransaction did not commit (status: {commitStatus}).";
                        if (subTx.IsStarted)
                            RollBackSubTx(subTx, out rollbackUnconfirmed, out rollbackStatus);
                        return false;
                    }

                    return true;
                }
                catch (Exception ex)
                {
                    error = $"Resize failed: {ex.Message}";
                    if (subTx.IsStarted)
                        RollBackSubTx(subTx, out rollbackUnconfirmed, out rollbackStatus);
                    return false;
                }
            }
        }

        private static void RollBackSubTx(ISubTransactionHandle subTx, out bool unconfirmed, out string status)
        {
            unconfirmed = false;
            status = "RolledBack";
            if (subTx == null || !subTx.IsStarted)
                return;

            try
            {
                status = subTx.RollBack();
            }
            catch (Exception ex)
            {
                status = $"RollBack threw: {ex.Message}";
                unconfirmed = true;
                return;
            }

            if (!string.Equals(status, "RolledBack", StringComparison.OrdinalIgnoreCase))
                unconfirmed = true;
        }
    }

    /// <summary>
    /// Formats size_and_slope results for atomic (default) vs allowPartial mode.
    /// Does not claim rollback before TransactionLifecycle confirms RollBack().
    /// </summary>
    public static class SizeSlopeBatchHelper
    {
        public static ToolResult BuildResult(
            int totalSegments,
            JArray ids,
            int sizedCount,
            int slopedCount,
            double? slopePermille,
            JArray sizeErrors,
            JArray slopeErrors,
            bool allowPartial,
            List<string> warnings)
        {
            ids = ids ?? new JArray();
            sizeErrors = sizeErrors ?? new JArray();
            slopeErrors = slopeErrors ?? new JArray();

            int totalErrors = sizeErrors.Count + slopeErrors.Count;
            if (!allowPartial && totalErrors > 0)
            {
                string firstReason = (sizeErrors.Count > 0 ? sizeErrors[0]["reason"] : slopeErrors[0]["reason"])?.Value<string>()
                    ?? "Revit rejected one or more size/slope updates.";
                return ToolResult.Error(
                    "SIZE_SLOPE_FAILED",
                    $"{totalErrors} size/slope update(s) failed across {totalSegments} segment(s). First error: {firstReason}",
                    "Fix the errors in data.sizeErrors/data.slopeErrors and retry, or pass allowPartial: true to commit valid segments.",
                    new JObject
                    {
                        ["sizedCount"] = 0,
                        ["slopedCount"] = 0,
                        ["wouldHaveSizedCount"] = sizedCount,
                        ["wouldHaveSlopedCount"] = slopedCount,
                        ["sizeErrors"] = sizeErrors,
                        ["slopeErrors"] = slopeErrors
                    });
            }

            if (sizedCount == 0 && slopedCount == 0 && totalErrors > 0)
            {
                string firstReason = (sizeErrors.Count > 0 ? sizeErrors[0]["reason"] : slopeErrors[0]["reason"])?.Value<string>()
                    ?? "Revit rejected all requested size/slope updates.";
                return ToolResult.Error(
                    "SIZE_SLOPE_FAILED",
                    $"0/{totalSegments} MEP segment(s) updated. First error: {firstReason}",
                    "Check segment profile/read-only state and retry.",
                    new JObject
                    {
                        ["sizedCount"] = 0,
                        ["slopedCount"] = 0,
                        ["sizeErrors"] = sizeErrors,
                        ["slopeErrors"] = slopeErrors
                    });
            }

            if (sizeErrors.Count > 0 && warnings != null)
                warnings.Add($"{sizeErrors.Count} segment(s) could not be resized (see data.sizeErrors).");
            if (slopeErrors.Count > 0 && warnings != null)
                warnings.Add($"{slopeErrors.Count} pipe(s) could not be sloped (see data.slopeErrors).");

            return ToolResult.Ok(
                $"Updated {totalSegments} MEP segment(s) (sized: {sizedCount}, sloped: {slopedCount}).",
                new JObject
                {
                    ["ids"] = ids,
                    ["sizedCount"] = sizedCount,
                    ["slopedCount"] = slopedCount,
                    ["slopePermille"] = slopePermille.HasValue ? (JToken)slopePermille.Value : JValue.CreateNull(),
                    ["sizeErrors"] = sizeErrors,
                    ["slopeErrors"] = slopeErrors
                },
                warnings);
        }
    }
}
