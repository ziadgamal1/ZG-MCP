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
            if (string.Equals(status, "Pending", StringComparison.OrdinalIgnoreCase))
            {
                var contextParts = new List<string>();
                if (errors != null && errors.Count > 0)
                {
                    for (int i = 0; i < errors.Count; i++)
                        contextParts.Add(FormatFailure(errors[i].Message, errors[i].ElementIds));
                }
                if (warnings != null && warnings.Count > 0)
                {
                    contextParts.Add("Warnings: " + string.Join("; ", warnings));
                }

                string extra = contextParts.Count > 0 ? " Details: " + string.Join("; ", contextParts) : string.Empty;
                return ToolResult.Error(
                    "COMMIT_PENDING",
                    $"Revit commit for '{transactionName}' returned Pending; the outcome is unknown.{extra}",
                    "The commit outcome is unknown; do NOT retry blindly. Check the Revit model and undo history to verify whether the change took effect.");
            }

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

        public static ToolResult BuildDryRunGroupError(string transactionName, string phase, string status)
        {
            string fix = string.Equals(phase, "roll back", StringComparison.OrdinalIgnoreCase)
                ? "Dry-run rollback did not confirm RolledBack; check the Revit model and undo history before continuing."
                : "Finish any active Revit command or transaction and retry.";

            return ToolResult.Error(
                "TRANSACTION_FAILED",
                $"Revit dry-run transaction group failed to {phase} '{transactionName}' (status: {status}).",
                fix);
        }

        public static string FormatDialogWarning(string dialogId, string text, bool dismissed = true)
        {
            string id = string.IsNullOrWhiteSpace(dialogId) ? "(unknown)" : dialogId.Trim();
            if (dismissed)
            {
                if (string.IsNullOrWhiteSpace(text))
                    return $"Dismissed Revit dialog '{id}'.";
                return $"Dismissed Revit dialog '{id}': {text.Trim()}";
            }

            if (string.IsNullOrWhiteSpace(text))
                return $"Revit dialog '{id}' could not be closed.";
            return $"Revit dialog '{id}' could not be closed: {text.Trim()}";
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

    /// <summary>
    /// Minimal handle interfaces allowing TransactionLifecycle to be shared by RevitTransactionHelper
    /// and tested directly in ZG.Mcp.Core.Tests without Revit.
    /// </summary>
    public interface ITransactionHandle : IDisposable
    {
        bool IsStarted { get; }
        string Start();
        void ConfigureFailureHandling();
        string Commit();
        string RollBack();
        IReadOnlyList<CapturedFailure> CapturedErrors { get; }
        IReadOnlyList<string> CapturedWarnings { get; }
    }

    public interface ITransactionGroupHandle : IDisposable
    {
        bool IsStarted { get; }
        string Start();
        string RollBack();
    }

    public interface ITransactionHost
    {
        string DocumentTitle { get; }
        ITransactionHandle CreateTransaction(string transactionName);
        ITransactionGroupHandle CreateTransactionGroup(string groupName);
    }

    public interface IEditScopeHandle : IDisposable
    {
        bool IsActive { get; }
        long Start();
        string Commit();
        void Cancel();
        IReadOnlyList<CapturedFailure> CapturedErrors { get; }
        IReadOnlyList<string> CapturedWarnings { get; }
    }

    /// <summary>
    /// Pure transaction lifecycle coordinator: owns each transaction before configuring failure handling,
    /// verifies group start/rollback statuses for dry runs, and distinguishes Commit Pending from RollBack.
    /// </summary>
    public static class TransactionLifecycle
    {
        public static void RunRolledBack(
            ITransactionHost host,
            string transactionName,
            Action<List<string>> action,
            List<string> warningsOut = null)
        {
            var localWarnings = warningsOut ?? new List<string>();
            IReadOnlyList<string> capturedWarnings;

            using (ITransactionHandle tx = host.CreateTransaction(transactionName))
            {
                try
                {
                    string startStatus = tx.Start();
                    if (!string.Equals(startStatus, "Started", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException($"Revit did not start transaction '{transactionName}' (status: {startStatus}).");

                    tx.ConfigureFailureHandling();
                    action(localWarnings);
                }
                finally
                {
                    if (tx.IsStarted)
                        tx.RollBack();
                    capturedWarnings = tx.CapturedWarnings;
                }
            }

            if (warningsOut != null && capturedWarnings != null)
            {
                foreach (string w in capturedWarnings)
                {
                    if (!warningsOut.Contains(w))
                        warningsOut.Add(w);
                }
            }
        }

        public static ToolResult RunWrite(
            ITransactionHost host,
            string transactionName,
            bool dryRun,
            Func<List<string>, ToolResult> action)
        {
            if (dryRun)
            {
                using (ITransactionGroupHandle tg = host.CreateTransactionGroup(transactionName + " (dry run)"))
                {
                    string groupStart = tg.Start();
                    if (!string.Equals(groupStart, "Started", StringComparison.OrdinalIgnoreCase))
                    {
                        return RevitFailureHelper.BuildDryRunGroupError(transactionName, "start", groupStart);
                    }

                    ToolResult innerResult;
                    try
                    {
                        innerResult = ExecuteWriteTransaction(host, transactionName, dryRun: true, action);
                    }
                    catch (Exception ex)
                    {
                        innerResult = ToolResult.Error("TOOL_ERROR", ex.Message, "Check arguments and Revit model state.");
                    }

                    if (tg.IsStarted)
                    {
                        string rollbackStatus = tg.RollBack();
                        if (!string.Equals(rollbackStatus, "RolledBack", StringComparison.OrdinalIgnoreCase))
                        {
                            return RevitFailureHelper.BuildDryRunGroupError(transactionName, "roll back", rollbackStatus);
                        }
                    }

                    return innerResult;
                }
            }

            return ExecuteWriteTransaction(host, transactionName, dryRun: false, action);
        }

        /// <summary>
        /// Runs work inside a Revit EditScope (such as StairsEditScope) plus an inner failure-protected
        /// transaction. Both inner commit and scope commit route failures through IFailuresPreprocessor.
        /// Any error, exception, or dry_run cancels the entire scope so nothing persists.
        /// </summary>
        public static ToolResult RunInEditScope(
            ITransactionHost host,
            IEditScopeHandle scope,
            string scopeName,
            bool dryRun,
            Func<long, List<string>, ToolResult> action)
        {
            if (scope == null)
                return ToolResult.Error("TOOL_ERROR", "Edit scope handle was null.", "Internal error.");

            var toolWarnings = new List<string>();
            var mergedWarnings = new List<string>();
            ToolResult result;

            using (scope)
            {
                long elementId;
                try
                {
                    elementId = scope.Start();
                    if (elementId <= 0)
                    {
                        if (scope.IsActive) scope.Cancel();
                        return ToolResult.Error(
                            "TRANSACTION_FAILED",
                            $"Revit did not start edit scope '{scopeName}'.",
                            "Finish any active Revit edit mode or command and retry.");
                    }
                }
                catch (Exception ex)
                {
                    if (scope.IsActive)
                    {
                        try { scope.Cancel(); } catch { }
                    }
                    return ToolResult.Error("TRANSACTION_FAILED", $"Failed to start edit scope '{scopeName}': {ex.Message}", "Finish any active Revit edit mode and retry.");
                }

                // Inner transaction inside the active EditScope
                IReadOnlyList<string> innerCapturedWarnings;
                using (ITransactionHandle tx = host.CreateTransaction(scopeName))
                {
                    try
                    {
                        string startStatus = tx.Start();
                        if (!string.Equals(startStatus, "Started", StringComparison.OrdinalIgnoreCase))
                        {
                            if (scope.IsActive) scope.Cancel();
                            return ToolResult.Error(
                                "TRANSACTION_FAILED",
                                $"Revit did not start inner transaction for '{scopeName}' (status: {startStatus}).",
                                "Nothing was changed in the model. Finish any active command and retry.");
                        }

                        tx.ConfigureFailureHandling();
                        result = action(elementId, toolWarnings);
                    }
                    catch (Exception ex)
                    {
                        if (tx.IsStarted) { try { tx.RollBack(); } catch { } }
                        if (scope.IsActive) { try { scope.Cancel(); } catch { } }
                        return ToolResult.Error("TOOL_ERROR", ex.Message, "Nothing was changed in the model. Check arguments and Revit model state.");
                    }

                    if (result == null)
                    {
                        if (tx.IsStarted) tx.RollBack();
                        if (scope.IsActive) scope.Cancel();
                        return ToolResult.Error("TOOL_ERROR", "Edit scope tool returned null result.", "Check Activity Log.");
                    }

                    if (!result.IsOk)
                    {
                        if (tx.IsStarted) tx.RollBack();
                        if (scope.IsActive) scope.Cancel();
                        return result;
                    }

                    string commitStatus = tx.Commit();
                    if (!string.Equals(commitStatus, "Committed", StringComparison.OrdinalIgnoreCase))
                    {
                        if (scope.IsActive) scope.Cancel();
                        return RevitFailureHelper.BuildCommitFailureResult(
                            scopeName,
                            commitStatus,
                            tx.CapturedErrors,
                            tx.CapturedWarnings);
                    }

                    innerCapturedWarnings = tx.CapturedWarnings;
                }

                foreach (string w in result.Warnings)
                    if (!mergedWarnings.Contains(w)) mergedWarnings.Add(w);
                foreach (string w in toolWarnings)
                    if (!mergedWarnings.Contains(w)) mergedWarnings.Add(w);
                if (innerCapturedWarnings != null)
                {
                    foreach (string w in innerCapturedWarnings)
                        if (!mergedWarnings.Contains(w)) mergedWarnings.Add(w);
                }

                if (dryRun)
                {
                    if (scope.IsActive)
                        scope.Cancel();

                    Newtonsoft.Json.Linq.JObject dryData = result.Data as Newtonsoft.Json.Linq.JObject
                        ?? (result.Data == null
                            ? new Newtonsoft.Json.Linq.JObject()
                            : new Newtonsoft.Json.Linq.JObject { ["result"] = result.Data });
                    dryData["document"] = host.DocumentTitle;
                    dryData["dryRun"] = true;
                    return ToolResult.Ok("[DRY RUN] " + result.Summary, dryData, mergedWarnings);
                }

                try
                {
                    string scopeCommitStatus = scope.Commit();
                    bool scopeHasErrors = scope.CapturedErrors != null && scope.CapturedErrors.Count > 0;
                    if (!string.Equals(scopeCommitStatus, "Committed", StringComparison.OrdinalIgnoreCase) || scopeHasErrors)
                    {
                        if (scope.IsActive)
                        {
                            try { scope.Cancel(); } catch { }
                        }
                        return RevitFailureHelper.BuildCommitFailureResult(
                            scopeName,
                            scopeHasErrors ? "RolledBack" : scopeCommitStatus,
                            scope.CapturedErrors,
                            scope.CapturedWarnings);
                    }
                }
                catch (Exception ex)
                {
                    if (scope.IsActive)
                    {
                        try { scope.Cancel(); } catch { }
                    }
                    if (scope.CapturedErrors != null && scope.CapturedErrors.Count > 0)
                    {
                        return RevitFailureHelper.BuildCommitFailureResult(
                            scopeName,
                            "RolledBack",
                            scope.CapturedErrors,
                            scope.CapturedWarnings);
                    }
                    return ToolResult.Error("REVIT_FAILURE", $"Revit failed to commit '{scopeName}': {ex.Message}", "Nothing was changed in the model. Resolve the error and retry.");
                }

                if (scope.CapturedWarnings != null)
                {
                    foreach (string w in scope.CapturedWarnings)
                        if (!mergedWarnings.Contains(w)) mergedWarnings.Add(w);
                }
            }

            Newtonsoft.Json.Linq.JObject dataObj = result.Data as Newtonsoft.Json.Linq.JObject
                ?? (result.Data == null
                    ? new Newtonsoft.Json.Linq.JObject()
                    : new Newtonsoft.Json.Linq.JObject { ["result"] = result.Data });
            dataObj["document"] = host.DocumentTitle;
            return ToolResult.Ok(result.Summary, dataObj, mergedWarnings);
        }

        private static ToolResult ExecuteWriteTransaction(
            ITransactionHost host,
            string transactionName,
            bool dryRun,
            Func<List<string>, ToolResult> action)
        {
            var toolWarnings = new List<string>();
            IReadOnlyList<string> capturedWarnings;
            ToolResult result;

            using (ITransactionHandle tx = host.CreateTransaction(transactionName))
            {
                try
                {
                    string startStatus = tx.Start();
                    if (!string.Equals(startStatus, "Started", StringComparison.OrdinalIgnoreCase))
                    {
                        return ToolResult.Error(
                            "TRANSACTION_FAILED",
                            $"Revit did not start transaction '{transactionName}' (status: {startStatus}).",
                            "Finish any active Revit command or transaction and retry.");
                    }

                    tx.ConfigureFailureHandling();
                    result = action(toolWarnings);
                }
                catch (Exception ex)
                {
                    if (tx.IsStarted)
                    {
                        try { tx.RollBack(); } catch { }
                    }
                    return ToolResult.Error("TOOL_ERROR", ex.Message, "Check arguments and Revit model state.");
                }

                if (result == null)
                {
                    if (tx.IsStarted)
                        tx.RollBack();
                    return ToolResult.Error("TOOL_ERROR", "Write tool returned null result.", "Check Activity Log.");
                }

                if (!result.IsOk)
                {
                    if (tx.IsStarted)
                        tx.RollBack();
                    return result;
                }

                string commitStatus = tx.Commit();
                if (!string.Equals(commitStatus, "Committed", StringComparison.OrdinalIgnoreCase))
                {
                    return RevitFailureHelper.BuildCommitFailureResult(
                        transactionName,
                        commitStatus,
                        tx.CapturedErrors,
                        tx.CapturedWarnings);
                }

                capturedWarnings = tx.CapturedWarnings;
            }

            var mergedWarnings = new List<string>(result.Warnings);
            foreach (string w in toolWarnings)
            {
                if (!mergedWarnings.Contains(w)) mergedWarnings.Add(w);
            }
            if (capturedWarnings != null)
            {
                foreach (string w in capturedWarnings)
                {
                    if (!mergedWarnings.Contains(w)) mergedWarnings.Add(w);
                }
            }

            Newtonsoft.Json.Linq.JObject dataObj = result.Data as Newtonsoft.Json.Linq.JObject
                ?? (result.Data == null
                    ? new Newtonsoft.Json.Linq.JObject()
                    : new Newtonsoft.Json.Linq.JObject { ["result"] = result.Data });
            dataObj["document"] = host.DocumentTitle;

            if (dryRun)
            {
                dataObj["dryRun"] = true;
                return ToolResult.Ok("[DRY RUN] " + result.Summary, dataObj, mergedWarnings);
            }

            return ToolResult.Ok(result.Summary, dataObj, mergedWarnings);
        }
    }
}
