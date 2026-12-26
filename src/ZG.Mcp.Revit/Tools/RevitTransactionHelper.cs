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
    /// and errors via IFailuresPreprocessor so Revit never freezes on a modal failure dialog.
    /// Dry runs execute and commit inside a rolled-back TransactionGroup so Revit runs full failure checks.
    /// </summary>
    internal static class RevitTransactionHelper
    {
        private sealed class FailureCollector : IFailuresPreprocessor
        {
            public List<string> Warnings { get; } = new List<string>();
            public List<CapturedFailure> Errors { get; } = new List<CapturedFailure>();

            public FailureProcessingResult PreprocessFailures(FailuresAccessor failuresAccessor)
            {
                IList<FailureMessageAccessor> failures = failuresAccessor.GetFailureMessages();
                bool hasError = false;

                foreach (FailureMessageAccessor f in failures)
                {
                    FailureSeverity severity = f.GetSeverity();
                    string text = f.GetDescriptionText();
                    ICollection<ElementId> idColl = f.GetFailingElementIds();
                    long[] ids = idColl != null && idColl.Count > 0
                        ? idColl.Select(RevitCompat.GetIdValue).ToArray()
                        : Array.Empty<long>();

                    if (severity == FailureSeverity.Warning)
                    {
                        if (!string.IsNullOrWhiteSpace(text) || ids.Length > 0)
                            Warnings.Add(RevitFailureHelper.FormatFailure(text, ids));
                        failuresAccessor.DeleteWarning(f);
                    }
                    else if (severity == FailureSeverity.Error || severity == FailureSeverity.DocumentCorruption)
                    {
                        Errors.Add(new CapturedFailure(isError: true, text, ids));
                        hasError = true;
                    }
                }

                return hasError
                    ? FailureProcessingResult.ProceedWithRollBack
                    : FailureProcessingResult.Continue;
            }
        }

        /// <summary>
        /// Single shared entry point for creating and starting a Revit Transaction with non-modal
        /// failure preprocessing. No other file in ZG.Mcp.Revit may construct a raw Transaction.
        /// </summary>
        private static Transaction StartConfiguredTransaction(Document doc, string transactionName, FailureCollector collector)
        {
            var tx = new Transaction(doc, transactionName);
            tx.Start();
            FailureHandlingOptions fho = tx.GetFailureHandlingOptions();
            fho.SetFailuresPreprocessor(collector);
            fho.SetForcedModalHandling(false);
            fho.SetClearAfterRollback(true);
            tx.SetFailureHandlingOptions(fho);
            return tx;
        }

        /// <summary>
        /// Executes temporary graphics or export work inside a failure-protected transaction
        /// that is always rolled back (even on exceptions).
        /// </summary>
        public static void RunRolledBack(
            Document doc,
            string transactionName,
            Action<List<string>> action,
            List<string> warningsOut = null)
        {
            var collector = new FailureCollector();
            var localWarnings = warningsOut ?? new List<string>();

            using (Transaction tx = StartConfiguredTransaction(doc, transactionName, collector))
            {
                try
                {
                    action(localWarnings);
                }
                finally
                {
                    if (tx.GetStatus() == TransactionStatus.Started)
                        tx.RollBack();
                }
            }

            if (warningsOut != null)
            {
                foreach (string w in collector.Warnings)
                {
                    if (!warningsOut.Contains(w))
                        warningsOut.Add(w);
                }
            }
        }

        public static ToolResult RunWrite(
            Document doc,
            string transactionName,
            bool dryRun,
            Func<List<string>, ToolResult> action)
        {
            if (dryRun)
            {
                using (var tg = new TransactionGroup(doc, transactionName + " (dry run)"))
                {
                    tg.Start();
                    try
                    {
                        return ExecuteWriteTransaction(doc, transactionName, dryRun: true, action);
                    }
                    finally
                    {
                        if (tg.GetStatus() == TransactionStatus.Started)
                            tg.RollBack();
                    }
                }
            }

            return ExecuteWriteTransaction(doc, transactionName, dryRun: false, action);
        }

        private static ToolResult ExecuteWriteTransaction(
            Document doc,
            string transactionName,
            bool dryRun,
            Func<List<string>, ToolResult> action)
        {
            var collector = new FailureCollector();
            var toolWarnings = new List<string>();
            ToolResult result;

            using (Transaction tx = StartConfiguredTransaction(doc, transactionName, collector))
            {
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

                if (!result.IsOk)
                {
                    if (tx.GetStatus() == TransactionStatus.Started)
                        tx.RollBack();
                }
                else
                {
                    TransactionStatus status = tx.Commit();
                    if (status != TransactionStatus.Committed)
                    {
                        return RevitFailureHelper.BuildCommitFailureResult(
                            transactionName,
                            status.ToString(),
                            collector.Errors,
                            collector.Warnings);
                    }
                }
            }

            if (!result.IsOk)
                return result;

            var mergedWarnings = new List<string>(result.Warnings);
            foreach (string w in toolWarnings)
            {
                if (!mergedWarnings.Contains(w)) mergedWarnings.Add(w);
            }
            foreach (string w in collector.Warnings)
            {
                if (!mergedWarnings.Contains(w)) mergedWarnings.Add(w);
            }

            JObject dataObj = result.Data as JObject ?? (result.Data == null ? new JObject() : new JObject { ["result"] = result.Data });
            dataObj["document"] = doc.Title;

            if (dryRun)
            {
                dataObj["dryRun"] = true;
                return ToolResult.Ok("[DRY RUN] " + result.Summary, dataObj, mergedWarnings);
            }

            return ToolResult.Ok(result.Summary, dataObj, mergedWarnings);
        }
    }
}
