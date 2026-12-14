using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.UI;
using ZG.Mcp.Core;

namespace ZG.Mcp.Revit.Dispatch
{
    /// <summary>
    /// Marshals every tool invocation onto Revit's API thread through a single ExternalEvent queue.
    /// Never call the Revit API off this dispatcher.
    /// </summary>
    public sealed class RevitDispatcher : IExternalEventHandler
    {
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

        private sealed class WorkItem
        {
            public Func<UIApplication, ToolResult> Action;
            public TaskCompletionSource<ToolResult> Completion;
            public volatile bool Cancelled;
        }

        private readonly ConcurrentQueue<WorkItem> _queue = new ConcurrentQueue<WorkItem>();
        private ExternalEvent _externalEvent;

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
                Action = work,
                Completion = new TaskCompletionSource<ToolResult>(TaskCreationOptions.RunContinuationsAsynchronously)
            };

            _queue.Enqueue(item);

            ExternalEventRequest req = _externalEvent.Raise();
            if (req == ExternalEventRequest.Denied)
            {
                item.Cancelled = true;
                return ToolResult.Error(
                    "REVIT_BUSY",
                    "Revit denied the external event request.",
                    "Revit is in a modal dialog or editing mode; finish it and retry.");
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

                item.Cancelled = true;
                if (cancellationToken.IsCancellationRequested)
                {
                    return ToolResult.Error(
                        "CANCELLED",
                        "Request was cancelled before Revit completed it.",
                        "Retry the tool call.");
                }

                return ToolResult.Error(
                    "REVIT_BUSY",
                    $"Revit did not respond within {(int)effectiveTimeout.TotalSeconds} seconds.",
                    "Revit is in a modal dialog or editing mode; finish it and retry.");
            }
        }

        public void Execute(UIApplication app)
        {
            while (_queue.TryDequeue(out WorkItem item))
            {
                if (item.Cancelled)
                    continue;

                try
                {
                    ToolResult result = item.Action(app);
                    item.Completion.TrySetResult(
                        result ?? ToolResult.Error("TOOL_ERROR", "Tool returned null.", "Check the Revit Activity Log."));
                }
                catch (Exception ex)
                {
                    item.Completion.TrySetResult(
                        ToolResult.Error("TOOL_ERROR", ex.Message, "Check tool arguments or the Revit Activity Log."));
                }
            }
        }

        public string GetName() => "ZG MCP ExternalEvent Dispatcher";
    }
}
