using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using ZG.Mcp.Core;
using ZG.Mcp.Revit.Compat;

namespace ZG.Mcp.Revit.Tools
{
    /// <summary>
    /// Runs Revit document writes inside a single named undo transaction, capturing Revit warnings
    /// and errors via IFailuresPreprocessor so Revit never freezes on a modal failure dialog.
    /// Dry runs execute and commit inside a rolled-back TransactionGroup so Revit runs full failure checks.
    /// Delegates lifecycle edges (ownership before configuration, group start/rollback verification,
    /// Commit Pending handling) to TransactionLifecycle in ZG.Mcp.Core.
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

        private sealed class RevitTransactionHandle : ITransactionHandle
        {
            private readonly Transaction _tx;
            private readonly FailureCollector _collector = new FailureCollector();

            /// <summary>
            /// Single shared entry point for constructing a Revit Transaction.
            /// No other file in ZG.Mcp.Revit may construct a raw Transaction.
            /// </summary>
            public RevitTransactionHandle(Document doc, string transactionName)
            {
                _tx = new Transaction(doc, transactionName);
            }

            public bool IsStarted => _tx.GetStatus() == TransactionStatus.Started;
            public IReadOnlyList<CapturedFailure> CapturedErrors => _collector.Errors;
            public IReadOnlyList<string> CapturedWarnings => _collector.Warnings;

            public string Start() => _tx.Start().ToString();

            public void ConfigureFailureHandling()
            {
                FailureHandlingOptions fho = _tx.GetFailureHandlingOptions();
                fho.SetFailuresPreprocessor(_collector);
                fho.SetForcedModalHandling(false);
                fho.SetClearAfterRollback(true);
                _tx.SetFailureHandlingOptions(fho);
            }

            public string Commit() => _tx.Commit().ToString();
            public string RollBack() => _tx.RollBack().ToString();
            public void Dispose() => _tx.Dispose();
        }

        private sealed class RevitTransactionGroupHandle : ITransactionGroupHandle
        {
            private readonly TransactionGroup _tg;

            public RevitTransactionGroupHandle(Document doc, string groupName)
            {
                _tg = new TransactionGroup(doc, groupName);
            }

            public bool IsStarted => _tg.GetStatus() == TransactionStatus.Started;
            public string Start() => _tg.Start().ToString();
            public string RollBack() => _tg.RollBack().ToString();
            public void Dispose() => _tg.Dispose();
        }

        private sealed class RevitTransactionHost : ITransactionHost
        {
            private readonly Document _doc;

            public RevitTransactionHost(Document doc)
            {
                _doc = doc;
            }

            public string DocumentTitle => _doc.Title;
            public ITransactionHandle CreateTransaction(string transactionName) => new RevitTransactionHandle(_doc, transactionName);
            public ITransactionGroupHandle CreateTransactionGroup(string groupName) => new RevitTransactionGroupHandle(_doc, groupName);
        }

        private sealed class RevitSubTransactionHandle : ISubTransactionHandle
        {
            private readonly SubTransaction _st;

            public RevitSubTransactionHandle(Document doc)
            {
                _st = new SubTransaction(doc);
            }

            public bool IsStarted => _st.GetStatus() == TransactionStatus.Started;
            public string Start() => _st.Start().ToString();
            public string Commit() => _st.Commit().ToString();
            public string RollBack() => _st.RollBack().ToString();
            public void Dispose() => _st.Dispose();
        }

        public static ISubTransactionHandle CreateSubTransactionHandle(Document doc) =>
            new RevitSubTransactionHandle(doc);

        /// <summary>
        /// Executes temporary graphics or export work inside a failure-protected transaction
        /// that is always rolled back (even on exceptions), returning ROLLBACK_PENDING if rollback is not confirmed.
        /// </summary>
        public static ToolResult RunRolledBack(
            Document doc,
            string transactionName,
            Action<List<string>> action,
            List<string> warningsOut = null)
        {
            return TransactionLifecycle.RunRolledBack(new RevitTransactionHost(doc), transactionName, action, warningsOut);
        }

        private sealed class RevitStairsEditScopeHandle : IEditScopeHandle
        {
            private readonly StairsEditScope _scope;
            private readonly ElementId _baseLevelId;
            private readonly ElementId _topLevelId;
            private readonly FailureCollector _collector = new FailureCollector();

            public RevitStairsEditScopeHandle(Document doc, string scopeName, ElementId baseLevelId, ElementId topLevelId)
            {
                _scope = new StairsEditScope(doc, scopeName);
                _baseLevelId = baseLevelId;
                _topLevelId = topLevelId;
            }

            public bool IsActive => _scope.IsActive;
            public IReadOnlyList<CapturedFailure> CapturedErrors => _collector.Errors;
            public IReadOnlyList<string> CapturedWarnings => _collector.Warnings;

            public long Start()
            {
                ElementId id = _scope.Start(_baseLevelId, _topLevelId);
                return RevitCompat.IsValidId(id) ? RevitCompat.GetIdValue(id) : -1;
            }

            public string Commit()
            {
                _scope.Commit(_collector);
                return _collector.Errors.Count > 0 ? "RolledBack" : "Committed";
            }

            public void Cancel() => _scope.Cancel();
            public void Dispose() => _scope.Dispose();
        }

        public static ToolResult RunWrite(
            Document doc,
            string transactionName,
            bool dryRun,
            Func<List<string>, ToolResult> action)
        {
            return TransactionLifecycle.RunWrite(new RevitTransactionHost(doc), transactionName, dryRun, action);
        }

        /// <summary>
        /// Runs stairs creation inside a StairsEditScope + inner failure-protected transaction.
        /// Any inner or scope failure, exception, or dryRun cancels the entire scope so nothing persists.
        /// </summary>
        public static ToolResult RunInStairsEditScope(
            Document doc,
            string scopeName,
            ElementId baseLevelId,
            ElementId topLevelId,
            bool dryRun,
            Func<ElementId, List<string>, ToolResult> action)
        {
            var host = new RevitTransactionHost(doc);
            var scope = new RevitStairsEditScopeHandle(doc, scopeName, baseLevelId, topLevelId);
            return TransactionLifecycle.RunInEditScope(
                host,
                scope,
                scopeName,
                dryRun,
                (stairsIdVal, warnings) => action(RevitCompat.CreateElementId(stairsIdVal), warnings));
        }
    }
}
