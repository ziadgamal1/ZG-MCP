using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Newtonsoft.Json.Linq;
using ZG.Mcp.Core;
using ZG.Mcp.Revit.Compat;

namespace ZG.Mcp.Revit.Tools
{
    /// <summary>
    /// Runs Revit document writes inside a single named undo transaction, capturing Revit warnings
    /// via IFailuresPreprocessor and supporting dry_run (execute + rollback).
    /// </summary>
    internal static class RevitTransactionHelper
    {
        private sealed class WarningCollector : IFailuresPreprocessor
        {
            public List<string> Warnings { get; } = new List<string>();

            public FailureProcessingResult PreprocessFailures(FailuresAccessor failuresAccessor)
            {
                IList<FailureMessageAccessor> failures = failuresAccessor.GetFailureMessages();
                foreach (FailureMessageAccessor f in failures)
                {
                    if (f.GetSeverity() == FailureSeverity.Warning)
                    {
                        string text = f.GetDescriptionText();
                        ICollection<ElementId> ids = f.GetFailingElementIds();
                        if (ids != null && ids.Count > 0)
                        {
                            string idList = string.Join(", ", ids.Take(6).Select(RevitCompat.GetIdValue));
                            if (ids.Count > 6) idList += $" (+{ids.Count - 6} more)";
                            Warnings.Add($"{text} [elements: {idList}]");
                        }
                        else if (!string.IsNullOrWhiteSpace(text))
                        {
                            Warnings.Add(text);
                        }
                    }
                }
                return FailureProcessingResult.Continue;
            }
        }

        public static ToolResult RunWrite(
            Document doc,
            string transactionName,
            bool dryRun,
            Func<List<string>, ToolResult> action)
        {
            var collector = new WarningCollector();
            var toolWarnings = new List<string>();
            ToolResult result;

            using (var tx = new Transaction(doc, transactionName))
            {
                tx.Start();
                FailureHandlingOptions fho = tx.GetFailureHandlingOptions();
                fho.SetFailuresPreprocessor(collector);
                fho.SetClearAfterRollback(true);
                tx.SetFailureHandlingOptions(fho);

                try
                {
                    result = action(toolWarnings);
                }
                catch (Exception ex)
                {
                    if (tx.GetStatus() == TransactionStatus.Started)
                        tx.RollBack();
                    return ToolResult.Error("TOOL_ERROR", ex.Message, "Check arguments and Revit model state.");
                }

                if (result == null)
                {
                    if (tx.GetStatus() == TransactionStatus.Started)
                        tx.RollBack();
                    return ToolResult.Error("TOOL_ERROR", "Write tool returned null result.", "Check Activity Log.");
                }

                if (!result.IsOk || dryRun)
                {
                    if (tx.GetStatus() == TransactionStatus.Started)
                        tx.RollBack();
                }
                else
                {
                    TransactionStatus status = tx.Commit();
                    if (status != TransactionStatus.Committed)
                    {
                        string warnDetail = collector.Warnings.Count > 0
                            ? " Warnings: " + string.Join("; ", collector.Warnings)
                            : string.Empty;
                        return ToolResult.Error(
                            "TRANSACTION_FAILED",
                            $"Revit did not commit '{transactionName}' (status: {status}).{warnDetail}",
                            "Resolve the Revit failure/constraint and retry.");
                    }
                }
            }

            if (!result.IsOk)
                return result;

            // Merge tool warnings + Revit FailurePreprocessor warnings.
            var mergedWarnings = new List<string>(result.Warnings);
            foreach (string w in toolWarnings)
            {
                if (!mergedWarnings.Contains(w)) mergedWarnings.Add(w);
            }
            foreach (string w in collector.Warnings)
            {
                if (!mergedWarnings.Contains(w)) mergedWarnings.Add(w);
            }

            if (dryRun)
            {
                JObject dataObj = result.Data as JObject ?? new JObject { ["result"] = result.Data };
                dataObj["dryRun"] = true;
                return ToolResult.Ok("[DRY RUN] " + result.Summary, dataObj, mergedWarnings);
            }

            return ToolResult.Ok(result.Summary, result.Data, mergedWarnings);
        }
    }
}
