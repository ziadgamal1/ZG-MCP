using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using ZG.Mcp.Core;

namespace ZG.Mcp.Revit.Dispatch
{
    /// <summary>
    /// Marshals every tool invocation onto Revit's API thread through a single ExternalEvent queue,
    /// tracks timed-out still-running operations without double-execution races, and dismisses
    /// non-failure Revit dialogs only while a tool is actively executing.
    /// </summary>
    public sealed class RevitDispatcher : IExternalEventHandler
    {
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

        private sealed class WorkItem
        {
            public string OperationId;
            public Func<UIApplication, ToolResult> Action;
            public TaskCompletionSource<ToolResult> Completion;
            public WorkItemStateMachine State = new WorkItemStateMachine();
        }

        private readonly ConcurrentQueue<WorkItem> _queue = new ConcurrentQueue<WorkItem>();
        private readonly OperationTracker _operations = new OperationTracker();
        private ExternalEvent _externalEvent;
        private volatile List<string> _activeDialogWarnings;

        public bool IsInitialized => _externalEvent != null;

        /// <summary>
        /// Must be called on Revit's API thread (during OnStartup).
        /// </summary>
        public void Initialize()
        {
            if (_externalEvent == null)
            {
                _externalEvent = ExternalEvent.Create(this);
            }
        }

        /// <summary>
        /// Returns status/result of a previously timed-out operation without waiting on the Revit thread.
        /// </summary>
        public ToolResult GetOperationStatus(string operationId)
        {
            return _operations.BuildGetOperationResult(operationId);
        }

        /// <summary>
        /// Subscribed to UIControlledApplication.DialogBoxShowing.
        /// Dismisses dialogs ONLY while a tool is executing on the Revit thread; user dialogs are untouched.
        /// </summary>
        public void OnDialogBoxShowing(object sender, DialogBoxShowingEventArgs e)
        {
            List<string> sink = _activeDialogWarnings;
            if (sink == null || e == null)
                return;

            string dialogId = e.DialogId ?? string.Empty;
            string text = string.Empty;
            if (e is TaskDialogShowingEventArgs td)
                text = td.Message ?? string.Empty;
            else if (e is MessageBoxShowingEventArgs mb)
                text = mb.Message ?? string.Empty;

            if (!e.OverrideResult((int)TaskDialogResult.Cancel))
            {
                e.OverrideResult((int)TaskDialogResult.Close);
            }

            sink.Add(RevitFailureHelper.FormatDialogWarning(dialogId, text));
        }

        public async Task<ToolResult> ExecuteOnRevitThreadAsync(
            Func<UIApplication, ToolResult> work,
            TimeSpan? timeout = null,
            CancellationToken cancellationToken = default)
        {
            if (work == null) throw new ArgumentNullException(nameof(work));
            if (_externalEvent == null)
            {
                return ToolResult.Error(
                    "DISPATCHER_NOT_READY",
                    "Revit ExternalEvent dispatcher is not initialized.",
                    "Restart Revit or reload the ZG MCP add-in.");
            }

            var item = new WorkItem
            {
                OperationId = OperationTracker.NewOperationId(),
                Action = work,
                Completion = new TaskCompletionSource<ToolResult>(TaskCreationOptions.RunContinuationsAsynchronously)
            };

            _queue.Enqueue(item);

            ExternalEventRequest req = _externalEvent.Raise();
            if (req == ExternalEventRequest.Denied && item.State.TryCancel())
            {
                return ToolResult.Error(
                    "REVIT_BUSY",
                    "Revit denied the external event request; nothing was executed.",
                    "Nothing was executed; Revit is in a modal dialog or editing mode. Finish it and retry.");
            }

            TimeSpan effectiveTimeout = timeout ?? DefaultTimeout;
            using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                Task delayTask = Task.Delay(effectiveTimeout, timeoutCts.Token);
                Task completed = await Task.WhenAny(item.Completion.Task, delayTask).ConfigureAwait(false);
                if (completed == item.Completion.Task)
                {
                    timeoutCts.Cancel();
                    return await item.Completion.Task.ConfigureAwait(false);
                }

                // Atomic compare-exchange decides whether the work never started (Cancelled) or is Running.
                if (item.State.TryCancel())
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        return ToolResult.Error(
                            "CANCELLED",
                            "Request was cancelled before Revit started it; nothing was executed.",
                            "Nothing was executed; safe to retry.");
                    }

                    return OperationTracker.BuildQueuedTimeoutError((int)effectiveTimeout.TotalSeconds);
                }

                // Work already transitioned to Running (or finished in the instant after WhenAny).
                if (item.Completion.Task.IsCompleted)
                {
                    return await item.Completion.Task.ConfigureAwait(false);
                }

                _operations.RegisterRunning(item.OperationId);
                _ = item.Completion.Task.ContinueWith(
                    t =>
                    {
                        ToolResult finalRes = t.Status == TaskStatus.RanToCompletion
                            ? t.Result
                            : ToolResult.Error(
                                "TOOL_ERROR",
                                t.Exception?.GetBaseException().Message ?? "Operation failed.",
                                "Check the Revit Activity Log.");
                        _operations.Complete(item.OperationId, finalRes);
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);

                return OperationTracker.BuildStillRunningError(item.OperationId, (int)effectiveTimeout.TotalSeconds);
            }
        }

        public void Execute(UIApplication app)
        {
            while (_queue.TryDequeue(out WorkItem item))
            {
                if (!item.State.TryStart())
                    continue;

                var dialogWarnings = new List<string>();
                ToolResult result;
                _activeDialogWarnings = dialogWarnings;
                try
                {
                    result = item.Action(app)
                        ?? ToolResult.Error("TOOL_ERROR", "Tool returned null.", "Check the Revit Activity Log.");
                }
                catch (Exception ex)
                {
                    result = ToolResult.Error("TOOL_ERROR", ex.Message, "Check tool arguments or the Revit Activity Log.");
                }
                finally
                {
                    _activeDialogWarnings = null;
                }

                if (dialogWarnings.Count > 0 && result.IsOk)
                {
                    foreach (string w in dialogWarnings)
                    {
                        if (!result.Warnings.Contains(w))
                            result.Warnings.Add(w);
                    }
                }

                item.State.TryComplete();
                item.Completion.TrySetResult(result);
            }
        }

        public string GetName() => "ZG MCP ExternalEvent Dispatcher";
    }
}
