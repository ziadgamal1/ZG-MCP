using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using Newtonsoft.Json.Linq;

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

        public static ToolResult BuildRollbackPendingResult(
            string operationName,
            string rollbackStatus,
            string contextDetail = null,
            JToken data = null)
        {
            string statusText = string.IsNullOrWhiteSpace(rollbackStatus) ? "(unknown)" : rollbackStatus.Trim();
            string extra = string.IsNullOrWhiteSpace(contextDetail) ? string.Empty : $" Context: {contextDetail}";
            return ToolResult.Error(
                "ROLLBACK_PENDING",
                $"Revit rollback for '{operationName}' did not confirm RolledBack (status: {statusText}); the outcome is unknown.{extra}",
                "The rollback outcome is unknown; do NOT retry. Check the Revit model and undo history to verify its state.",
                data);
        }

        public static ToolResult AppendConfirmedRollbackNote(ToolResult errorResult)
        {
            if (errorResult == null || errorResult.IsOk)
                return errorResult;

            if (string.Equals(errorResult.Code, "ROLLBACK_PENDING", StringComparison.Ordinal) ||
                string.Equals(errorResult.Code, "COMMIT_PENDING", StringComparison.Ordinal))
            {
                return errorResult;
            }

            const string confirmed = "Transaction rolled back; nothing was changed in the model.";
            string fix = string.IsNullOrWhiteSpace(errorResult.Fix)
                ? confirmed
                : $"{confirmed} {errorResult.Fix}";
            return ToolResult.Error(errorResult.Code, errorResult.Message, fix, errorResult.Data);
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

            bool rollbackConfirmed = string.Equals(status, "RolledBack", StringComparison.OrdinalIgnoreCase);

            if (!rollbackConfirmed)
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
                string detail = contextParts.Count > 0 ? string.Join("; ", contextParts) : null;
                return BuildRollbackPendingResult(transactionName, status, detail);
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
                "Nothing was changed in the model. Resolve the Revit failure/constraint and retry.");
        }

        public static ToolResult BuildDryRunGroupError(string transactionName, string phase, string status)
        {
            if (string.Equals(phase, "roll back", StringComparison.OrdinalIgnoreCase))
            {
                return BuildRollbackPendingResult(transactionName + " (dry run)", status);
            }

            return ToolResult.Error(
                "TRANSACTION_FAILED",
                $"Revit dry-run transaction group failed to {phase} '{transactionName}' (status: {status}).",
                "Finish any active Revit command or transaction and retry.");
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
        private static bool IsStartedStatus(string status) =>
            string.Equals(status, "Started", StringComparison.OrdinalIgnoreCase);

        private static bool IsCommittedStatus(string status) =>
            string.Equals(status, "Committed", StringComparison.OrdinalIgnoreCase);

        private static bool IsRolledBackStatus(string status) =>
            string.Equals(status, "RolledBack", StringComparison.OrdinalIgnoreCase);

        private static bool TryConfirmRollBack(ITransactionHandle tx, out string status)
        {
            status = "RolledBack";
            if (tx == null || !tx.IsStarted)
                return true;

            try
            {
                status = tx.RollBack();
            }
            catch (Exception ex)
            {
                status = $"RollBack threw: {ex.Message}";
                return false;
            }

            return IsRolledBackStatus(status);
        }

        private static bool TryConfirmRollBack(ITransactionGroupHandle tg, out string status)
        {
            status = "RolledBack";
            if (tg == null || !tg.IsStarted)
                return true;

            try
            {
                status = tg.RollBack();
            }
            catch (Exception ex)
            {
                status = $"RollBack threw: {ex.Message}";
                return false;
            }

            return IsRolledBackStatus(status);
        }

        private static bool TryConfirmCancelScope(IEditScopeHandle scope, out string status)
        {
            status = "RolledBack";
            if (scope == null || !scope.IsActive)
                return true;

            try
            {
                scope.Cancel();
            }
            catch (Exception ex)
            {
                status = $"Cancel threw: {ex.Message}";
                return false;
            }

            if (scope.IsActive)
            {
                status = "ScopeStillActive";
                return false;
            }

            return true;
        }

        private static bool TryRollbackInnerAndCancelScope(
            ITransactionHandle tx,
            IEditScopeHandle scope,
            string scopeName,
            string contextDetail,
            JToken data,
            out ToolResult pendingError)
        {
            pendingError = null;

            if (tx != null && tx.IsStarted && !TryConfirmRollBack(tx, out string txRbStatus))
            {
                // Still best-effort cancel the outer scope, but report ROLLBACK_PENDING regardless.
                TryConfirmCancelScope(scope, out _);
                pendingError = RevitFailureHelper.BuildRollbackPendingResult(scopeName, txRbStatus, contextDetail, data);
                return false;
            }

            if (scope != null && scope.IsActive && !TryConfirmCancelScope(scope, out string scopeCancelStatus))
            {
                pendingError = RevitFailureHelper.BuildRollbackPendingResult(scopeName, scopeCancelStatus, contextDetail, data);
                return false;
            }

            return true;
        }

        /// <summary>
        /// Runs scratch work inside a transaction and confirms RollBack() == RolledBack.
        /// Returns null when the action succeeded and rollback was confirmed; returns ROLLBACK_PENDING
        /// whenever rollback is not confirmed (even if the action threw). Rethrows an action exception
        /// only after rollback is confirmed RolledBack.
        /// </summary>
        public static ToolResult RunRolledBack(
            ITransactionHost host,
            string transactionName,
            Action<List<string>> action,
            List<string> warningsOut = null)
        {
            var localWarnings = warningsOut ?? new List<string>();
            IReadOnlyList<string> capturedWarnings;
            Exception actionException = null;

            using (ITransactionHandle tx = host.CreateTransaction(transactionName))
            {
                string startStatus = tx.Start();
                if (!IsStartedStatus(startStatus))
                {
                    return ToolResult.Error(
                        "TRANSACTION_FAILED",
                        $"Revit did not start transaction '{transactionName}' (status: {startStatus}).",
                        "Finish any active Revit command or transaction and retry.");
                }

                try
                {
                    tx.ConfigureFailureHandling();
                    action(localWarnings);
                }
                catch (Exception ex)
                {
                    actionException = ex;
                }

                if (tx.IsStarted && !TryConfirmRollBack(tx, out string rbStatus))
                {
                    return RevitFailureHelper.BuildRollbackPendingResult(
                        transactionName,
                        rbStatus,
                        actionException?.Message);
                }

                capturedWarnings = tx.CapturedWarnings;
            }

            if (warningsOut != null && capturedWarnings != null)
            {
                foreach (string w in capturedWarnings)
                {
                    if (!warningsOut.Contains(w))
                        warningsOut.Add(w);
                }
            }

            if (actionException != null)
            {
                ExceptionDispatchInfo.Capture(actionException).Throw();
            }

            return null;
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
                    if (!IsStartedStatus(groupStart))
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

                    if (tg.IsStarted && !TryConfirmRollBack(tg, out string rollbackStatus))
                    {
                        return RevitFailureHelper.BuildRollbackPendingResult(
                            transactionName + " (dry run)",
                            rollbackStatus,
                            innerResult?.IsOk == false ? innerResult.Message : null,
                            innerResult?.Data);
                    }

                    return innerResult;
                }
            }

            return ExecuteWriteTransaction(host, transactionName, dryRun: false, action);
        }

        /// <summary>
        /// Runs work inside a Revit EditScope (such as StairsEditScope) plus an inner failure-protected
        /// transaction. Both inner commit and scope commit route failures through IFailuresPreprocessor.
        /// Every rollback and edit-scope cancellation is verified before claiming nothing was changed;
        /// any unconfirmed rollback or stuck scope returns ROLLBACK_PENDING.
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
                        if (!TryConfirmCancelScope(scope, out string cancelStatus))
                            return RevitFailureHelper.BuildRollbackPendingResult(scopeName, cancelStatus, "Edit scope did not return a valid element id.");

                        return ToolResult.Error(
                            "TRANSACTION_FAILED",
                            $"Revit did not start edit scope '{scopeName}'.",
                            "Finish any active Revit edit mode or command and retry.");
                    }
                }
                catch (Exception ex)
                {
                    if (!TryConfirmCancelScope(scope, out string cancelStatus))
                        return RevitFailureHelper.BuildRollbackPendingResult(scopeName, cancelStatus, ex.Message);

                    return ToolResult.Error("TRANSACTION_FAILED", $"Failed to start edit scope '{scopeName}': {ex.Message}", "Finish any active Revit edit mode and retry.");
                }

                // Inner transaction inside the active EditScope
                IReadOnlyList<string> innerCapturedWarnings;
                using (ITransactionHandle tx = host.CreateTransaction(scopeName))
                {
                    try
                    {
                        string startStatus = tx.Start();
                        if (!IsStartedStatus(startStatus))
                        {
                            if (!TryConfirmCancelScope(scope, out string cancelStatus))
                                return RevitFailureHelper.BuildRollbackPendingResult(scopeName, cancelStatus, $"Inner transaction start status: {startStatus}");

                            return ToolResult.Error(
                                "TRANSACTION_FAILED",
                                $"Revit did not start inner transaction for '{scopeName}' (status: {startStatus}).",
                                "Edit scope cancelled; nothing was changed in the model. Finish any active command and retry.");
                        }

                        tx.ConfigureFailureHandling();
                        result = action(elementId, toolWarnings);
                    }
                    catch (Exception ex)
                    {
                        if (!TryRollbackInnerAndCancelScope(tx, scope, scopeName, ex.Message, null, out ToolResult pendingErr))
                            return pendingErr;

                        return ToolResult.Error("TOOL_ERROR", ex.Message, "Transaction rolled back; nothing was changed in the model. Check arguments and Revit model state.");
                    }

                    if (result == null)
                    {
                        if (!TryRollbackInnerAndCancelScope(tx, scope, scopeName, "Edit scope tool returned null result.", null, out ToolResult pendingErr))
                            return pendingErr;

                        return ToolResult.Error("TOOL_ERROR", "Edit scope tool returned null result.", "Transaction rolled back; nothing was changed in the model. Check Activity Log.");
                    }

                    if (!result.IsOk)
                    {
                        if (!TryRollbackInnerAndCancelScope(tx, scope, scopeName, result.Message, result.Data, out ToolResult pendingErr))
                            return pendingErr;

                        return RevitFailureHelper.AppendConfirmedRollbackNote(result);
                    }

                    string commitStatus = tx.Commit();
                    if (!IsCommittedStatus(commitStatus))
                    {
                        if (!TryConfirmCancelScope(scope, out string cancelStatus))
                            return RevitFailureHelper.BuildRollbackPendingResult(scopeName, cancelStatus, $"Inner commit status: {commitStatus}");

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
                    if (!TryConfirmCancelScope(scope, out string cancelStatus))
                        return RevitFailureHelper.BuildRollbackPendingResult(scopeName + " (dry run)", cancelStatus);

                    JObject dryData = result.Data as JObject
                        ?? (result.Data == null
                            ? new JObject()
                            : new JObject { ["result"] = result.Data });
                    dryData["document"] = host.DocumentTitle;
                    dryData["dryRun"] = true;
                    return ToolResult.Ok("[DRY RUN] " + result.Summary, dryData, mergedWarnings);
                }

                try
                {
                    string scopeCommitStatus = scope.Commit();
                    bool scopeHasErrors = scope.CapturedErrors != null && scope.CapturedErrors.Count > 0;
                    if (!IsCommittedStatus(scopeCommitStatus) || scopeHasErrors)
                    {
                        if (string.Equals(scopeCommitStatus, "Pending", StringComparison.OrdinalIgnoreCase))
                        {
                            TryConfirmCancelScope(scope, out _);
                            return RevitFailureHelper.BuildCommitFailureResult(
                                scopeName,
                                "Pending",
                                scope.CapturedErrors,
                                scope.CapturedWarnings);
                        }

                        if (!TryConfirmCancelScope(scope, out string cancelStatus))
                            return RevitFailureHelper.BuildRollbackPendingResult(scopeName, cancelStatus, $"Scope commit status: {scopeCommitStatus}");

                        string effectiveStatus = IsRolledBackStatus(scopeCommitStatus) || (scopeHasErrors && IsCommittedStatus(scopeCommitStatus))
                            ? "RolledBack"
                            : scopeCommitStatus;
                        return RevitFailureHelper.BuildCommitFailureResult(
                            scopeName,
                            effectiveStatus,
                            scope.CapturedErrors,
                            scope.CapturedWarnings);
                    }
                }
                catch (Exception ex)
                {
                    if (!TryConfirmCancelScope(scope, out string cancelStatus))
                        return RevitFailureHelper.BuildRollbackPendingResult(scopeName, cancelStatus, ex.Message);

                    if (scope.CapturedErrors != null && scope.CapturedErrors.Count > 0)
                    {
                        return RevitFailureHelper.BuildCommitFailureResult(
                            scopeName,
                            "RolledBack",
                            scope.CapturedErrors,
                            scope.CapturedWarnings);
                    }
                    return ToolResult.Error("REVIT_FAILURE", $"Revit failed to commit '{scopeName}': {ex.Message}", "Edit scope cancelled; nothing was changed in the model. Resolve the error and retry.");
                }

                if (scope.CapturedWarnings != null)
                {
                    foreach (string w in scope.CapturedWarnings)
                        if (!mergedWarnings.Contains(w)) mergedWarnings.Add(w);
                }
            }

            JObject dataObj = result.Data as JObject
                ?? (result.Data == null
                    ? new JObject()
                    : new JObject { ["result"] = result.Data });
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
                    if (!IsStartedStatus(startStatus))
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
                    if (tx.IsStarted && !TryConfirmRollBack(tx, out string rbStatus))
                    {
                        return RevitFailureHelper.BuildRollbackPendingResult(transactionName, rbStatus, ex.Message);
                    }
                    return ToolResult.Error("TOOL_ERROR", ex.Message, "Transaction rolled back; nothing was changed in the model. Check arguments and Revit model state.");
                }

                if (result == null)
                {
                    if (tx.IsStarted && !TryConfirmRollBack(tx, out string rbStatus))
                    {
                        return RevitFailureHelper.BuildRollbackPendingResult(transactionName, rbStatus, "Write tool returned null result.");
                    }
                    return ToolResult.Error("TOOL_ERROR", "Write tool returned null result.", "Transaction rolled back; nothing was changed in the model. Check Activity Log.");
                }

                if (!result.IsOk)
                {
                    if (tx.IsStarted && !TryConfirmRollBack(tx, out string rbStatus))
                    {
                        return RevitFailureHelper.BuildRollbackPendingResult(transactionName, rbStatus, result.Message, result.Data);
                    }
                    return RevitFailureHelper.AppendConfirmedRollbackNote(result);
                }

                string commitStatus = tx.Commit();
                if (!IsCommittedStatus(commitStatus))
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

            JObject dataObj = result.Data as JObject
                ?? (result.Data == null
                    ? new JObject()
                    : new JObject { ["result"] = result.Data });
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
