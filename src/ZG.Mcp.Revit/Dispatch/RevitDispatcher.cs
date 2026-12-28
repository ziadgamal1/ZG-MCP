using System;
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
    /// delegates atomic timeout/cancel/completion tracking to WorkQueueDispatcher, and dismisses
    /// non-failure Revit dialogs only while a tool is actively executing.
    /// </summary>
    public sealed class RevitDispatcher : IExternalEventHandler
    {
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

        private readonly WorkQueueDispatcher<UIApplication> _core = new WorkQueueDispatcher<UIApplication>();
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
            return _core.GetOperationStatus(operationId);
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

            bool dismissed = e.OverrideResult((int)TaskDialogResult.Cancel)
                || e.OverrideResult((int)TaskDialogResult.Close);

            sink.Add(RevitFailureHelper.FormatDialogWarning(dialogId, text, dismissed));
        }

        public Task<ToolResult> ExecuteOnRevitThreadAsync(
            Func<UIApplication, ToolResult> work,
            TimeSpan? timeout = null,
            CancellationToken cancellationToken = default)
        {
            if (work == null) throw new ArgumentNullException(nameof(work));
            if (_externalEvent == null)
            {
                return Task.FromResult(ToolResult.Error(
                    "DISPATCHER_NOT_READY",
                    "Revit ExternalEvent dispatcher is not initialized.",
                    "Restart Revit or reload the ZG MCP add-in."));
            }

            TimeSpan effectiveTimeout = timeout ?? DefaultTimeout;
            return _core.EnqueueAndWaitAsync(
                work,
                effectiveTimeout,
                cancellationToken,
                signalWorker: () => _externalEvent.Raise() != ExternalEventRequest.Denied);
        }

        public void Execute(UIApplication app)
        {
            bool more = _core.Drain(app, (action, uiApp) =>
            {
                var dialogWarnings = new List<string>();
                ToolResult result;
                _activeDialogWarnings = dialogWarnings;
                try
                {
                    result = action(uiApp)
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

                if (dialogWarnings.Count > 0)
                {
                    result = RevitFailureHelper.AttachDialogWarnings(result, dialogWarnings);
                }

                return result;
            });

            // Give Revit's own work (redraw, saves, the user's clicks) a turn before the next calls.
            if (more)
            {
                _externalEvent.Raise();
            }
        }

        /// <summary>Cancels calls that have not started, so nothing runs while Revit closes.</summary>
        public void CancelWaiting() => _core.CancelWaiting();

        public string GetName() => "ZG MCP ExternalEvent Dispatcher";
    }
}
