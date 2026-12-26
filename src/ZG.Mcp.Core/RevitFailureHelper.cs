using System;
using System.Collections.Generic;
using System.Linq;

namespace ZG.Mcp.Core
{
    /// <summary>
    /// Plain-data representation of a Revit failure message captured by IFailuresPreprocessor.
    /// </summary>
    public sealed class CapturedFailure
    {
        public bool IsError { get; }
        public string Message { get; }
        public IReadOnlyList<long> ElementIds { get; }

        public CapturedFailure(bool isError, string message, IReadOnlyList<long> elementIds = null)
        {
            IsError = isError;
            Message = message ?? string.Empty;
            ElementIds = elementIds ?? Array.Empty<long>();
        }
    }

    /// <summary>
    /// Pure formatting and ToolResult builders for Revit failures and auto-dismissed dialogs.
    /// </summary>
    public static class RevitFailureHelper
    {
        public static string FormatFailure(string text, IReadOnlyList<long> elementIds)
        {
            string cleanText = string.IsNullOrWhiteSpace(text) ? "(no Revit message)" : text.Trim();
            if (elementIds != null && elementIds.Count > 0)
            {
                string idList = string.Join(", ", elementIds.Take(6));
                if (elementIds.Count > 6)
                    idList += $" (+{elementIds.Count - 6} more)";
                return $"{cleanText} [elements: {idList}]";
            }
            return cleanText;
        }

        public static ToolResult BuildCommitFailureResult(
            string transactionName,
            string status,
            IReadOnlyList<CapturedFailure> errors,
            IReadOnlyList<string> warnings)
        {
            if (errors != null && errors.Count > 0)
            {
                var parts = new List<string>(errors.Count);
                for (int i = 0; i < errors.Count; i++)
                {
                    parts.Add(FormatFailure(errors[i].Message, errors[i].ElementIds));
                }

                string detail = string.Join("; ", parts);
                return ToolResult.Error(
                    "REVIT_FAILURE",
                    $"Revit rolled back '{transactionName}': {detail}",
                    "Nothing was changed in the model. Resolve the Revit error above and retry.");
            }

            string warnDetail = warnings != null && warnings.Count > 0
                ? " Warnings: " + string.Join("; ", warnings)
                : string.Empty;

            return ToolResult.Error(
                "TRANSACTION_FAILED",
                $"Revit did not commit '{transactionName}' (status: {status}).{warnDetail}",
                "Resolve the Revit failure/constraint and retry.");
        }

        public static string FormatDialogWarning(string dialogId, string text)
        {
            string id = string.IsNullOrWhiteSpace(dialogId) ? "(unknown)" : dialogId.Trim();
            if (string.IsNullOrWhiteSpace(text))
                return $"Dismissed Revit dialog '{id}'.";
            return $"Dismissed Revit dialog '{id}': {text.Trim()}";
        }

        public static ToolResult AttachDialogWarnings(ToolResult result, IReadOnlyList<string> dialogWarnings)
        {
            if (result == null || dialogWarnings == null || dialogWarnings.Count == 0)
                return result;

            var distinct = new List<string>();
            foreach (string w in dialogWarnings)
            {
                if (!string.IsNullOrWhiteSpace(w) && !distinct.Contains(w))
                    distinct.Add(w);
            }
            if (distinct.Count == 0)
                return result;

            if (result.IsOk)
            {
                foreach (string w in distinct)
                {
                    if (!result.Warnings.Contains(w))
                        result.Warnings.Add(w);
                }
                return result;
            }

            string appended = string.IsNullOrWhiteSpace(result.Message)
                ? string.Join(" ", distinct)
                : result.Message + " " + string.Join(" ", distinct);

            return ToolResult.Error(result.Code, appended, result.Fix, result.Data);
        }
    }
}
