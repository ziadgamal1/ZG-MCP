using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace ZG.Mcp.Core
{
    public enum WorkItemState
    {
        Queued = 0,
        Running = 1,
        Done = 2,
        Cancelled = 3
    }

    /// <summary>
    /// Lock-free atomic state machine for a queued Revit work item:
    /// Queued -> Running -> Done, or Queued -> Cancelled.
    /// </summary>
    public sealed class WorkItemStateMachine
    {
        private int _state = (int)WorkItemState.Queued;

        public WorkItemState State => (WorkItemState)Volatile.Read(ref _state);

        public bool TryStart()
        {
            return Interlocked.CompareExchange(
                ref _state,
                (int)WorkItemState.Running,
                (int)WorkItemState.Queued) == (int)WorkItemState.Queued;
        }

        public bool TryCancel()
        {
            return Interlocked.CompareExchange(
                ref _state,
                (int)WorkItemState.Cancelled,
                (int)WorkItemState.Queued) == (int)WorkItemState.Queued;
        }

        public bool TryComplete()
        {
            return Interlocked.CompareExchange(
                ref _state,
                (int)WorkItemState.Done,
                (int)WorkItemState.Running) == (int)WorkItemState.Running;
        }
    }

    /// <summary>
    /// Thread-safe registry of timed-out operations that are still running on Revit's API thread
    /// or finished late, retaining up to MaxCompleted (default 20) finished results.
    /// </summary>
    public sealed class OperationTracker
    {
        public const int DefaultMaxCompleted = 20;

        private sealed class Entry
        {
            public string OperationId;
            public DateTime StartedUtc;
            public DateTime? CompletedUtc;
            public ToolResult Result;
        }

        private readonly object _gate = new object();
        private readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        private readonly Queue<string> _completedOrder = new Queue<string>();
        private readonly int _maxCompleted;

        public OperationTracker(int maxCompleted = DefaultMaxCompleted)
        {
            _maxCompleted = maxCompleted > 0 ? maxCompleted : DefaultMaxCompleted;
        }

        public static string NewOperationId() => Guid.NewGuid().ToString("N").Substring(0, 12);

        public string RegisterRunning(string operationId = null)
        {
            string id = string.IsNullOrWhiteSpace(operationId) ? NewOperationId() : operationId.Trim();
            lock (_gate)
            {
                if (!_entries.ContainsKey(id))
                {
                    _entries[id] = new Entry
                    {
                        OperationId = id,
                        StartedUtc = DateTime.UtcNow
                    };
                }
            }
            return id;
        }

        public void Complete(string operationId, ToolResult result)
        {
            if (string.IsNullOrWhiteSpace(operationId)) return;
            ToolResult finalResult = result ?? ToolResult.Error("TOOL_ERROR", "Operation finished with null result.", "Check the Revit Activity Log.");

            lock (_gate)
            {
                if (!_entries.TryGetValue(operationId, out Entry entry))
                {
                    entry = new Entry
                    {
                        OperationId = operationId,
                        StartedUtc = DateTime.UtcNow
                    };
                    _entries[operationId] = entry;
                }

                if (entry.CompletedUtc.HasValue)
                    return;

                entry.CompletedUtc = DateTime.UtcNow;
                entry.Result = finalResult;
                _completedOrder.Enqueue(operationId);

                while (_completedOrder.Count > _maxCompleted)
                {
                    string oldest = _completedOrder.Dequeue();
                    if (_entries.TryGetValue(oldest, out Entry oldEntry) && oldEntry.CompletedUtc.HasValue)
                    {
                        _entries.Remove(oldest);
                    }
                }
            }
        }

        public ToolResult BuildGetOperationResult(string operationId)
        {
            if (string.IsNullOrWhiteSpace(operationId))
            {
                return ToolResult.Error(
                    "INVALID_PARAMS",
                    "Provide 'operationId'.",
                    "Pass the operationId returned in a STILL_RUNNING error.");
            }

            string trimmed = operationId.Trim();
            Entry snapshot;
            lock (_gate)
            {
                if (!_entries.TryGetValue(trimmed, out Entry existing))
                {
                    return ToolResult.Ok(
                        $"Operation '{trimmed}' was not found.",
                        new JObject
                        {
                            ["operationId"] = trimmed,
                            ["status"] = "not_found"
                        });
                }

                snapshot = new Entry
                {
                    OperationId = existing.OperationId,
                    StartedUtc = existing.StartedUtc,
                    CompletedUtc = existing.CompletedUtc,
                    Result = existing.Result
                };
            }

            if (!snapshot.CompletedUtc.HasValue)
            {
                return ToolResult.Ok(
                    $"Operation '{trimmed}' is still running on Revit's API thread.",
                    new JObject
                    {
                        ["operationId"] = trimmed,
                        ["status"] = "running",
                        ["startedUtc"] = snapshot.StartedUtc.ToString("o")
                    });
            }

            var doneData = new JObject
            {
                ["operationId"] = trimmed,
                ["status"] = "done",
                ["startedUtc"] = snapshot.StartedUtc.ToString("o"),
                ["completedUtc"] = snapshot.CompletedUtc.Value.ToString("o"),
                ["result"] = snapshot.Result.ToPayloadObject()
            };

            if (snapshot.Result.IsOk && snapshot.Result.Images != null && snapshot.Result.Images.Count > 0)
            {
                return ToolResult.OkWithImages(
                    $"Operation '{trimmed}' finished.",
                    doneData,
                    snapshot.Result.Images);
            }

            return ToolResult.Ok(
                $"Operation '{trimmed}' finished.",
                doneData);
        }

        public static ToolResult BuildQueuedTimeoutError(int timeoutSeconds)
        {
            return ToolResult.Error(
                "REVIT_BUSY",
                $"Revit did not start the call within {timeoutSeconds} seconds; nothing was executed.",
                "Nothing was executed; safe to retry once Revit finishes its current task or dialog.");
        }

        public static ToolResult BuildStillRunningError(string operationId, int timeoutSeconds)
        {
            return ToolResult.Error(
                "STILL_RUNNING",
                $"Operation '{operationId}' exceeded {timeoutSeconds} seconds, but Revit is still working on it; do NOT retry.",
                $"Do NOT retry this call. Poll get_operation with operationId '{operationId}' for its final result.",
                new JObject { ["operationId"] = operationId });
        }
    }

    /// <summary>
    /// Core single-consumer work queue dispatcher with atomic timeout/cancel arbitration and
    /// late-completion operation tracking. Shared by RevitDispatcher and directly testable without Revit.
    /// </summary>
    public sealed class WorkQueueDispatcher<TContext>
    {
        private sealed class WorkItem
        {
            public string OperationId;
            public Func<TContext, ToolResult> Action;
            public TaskCompletionSource<ToolResult> Completion;
            public WorkItemStateMachine State = new WorkItemStateMachine();
            public readonly object TrackGate = new object();
            public bool Tracked;
            public bool HasFinishedResult;
            public ToolResult FinishedResult;
        }

        public const int MaxWaitingPerAgent = 8;
        public const int MaxWaiting = 32;

        /// <summary>
        /// How long one turn may keep Revit's thread. It is checked between calls, so a single long call is never cut.
        /// </summary>
        public static readonly TimeSpan TurnBudget = TimeSpan.FromMilliseconds(100);

        private readonly AgentQueue<WorkItem> _queue = new AgentQueue<WorkItem>(MaxWaitingPerAgent, MaxWaiting);
        private readonly OperationTracker _operations;

        public WorkQueueDispatcher(int maxCompleted = OperationTracker.DefaultMaxCompleted)
        {
            _operations = new OperationTracker(maxCompleted);
        }

        public ToolResult GetOperationStatus(string operationId)
        {
            return _operations.BuildGetOperationResult(operationId);
        }

        public async Task<ToolResult> EnqueueAndWaitAsync(
            Func<TContext, ToolResult> work,
            TimeSpan timeout,
            CancellationToken cancellationToken,
            Func<bool> signalWorker,
            Action onTimeoutWhileRunningBeforeCheck = null)
        {
            if (work == null) throw new ArgumentNullException(nameof(work));

            var item = new WorkItem
            {
                OperationId = OperationTracker.NewOperationId(),
                Action = work,
                Completion = new TaskCompletionSource<ToolResult>(TaskCreationOptions.RunContinuationsAsynchronously)
            };

            EnqueueOutcome outcome = _queue.TryEnqueue(
                AgentScope.Current, item, waiting => waiting.State.State == WorkItemState.Cancelled);
            if (outcome != EnqueueOutcome.Accepted)
            {
                return ToolResult.Error(
                    "QUEUE_FULL",
                    outcome == EnqueueOutcome.AgentFull
                        ? $"You already have {MaxWaitingPerAgent} calls waiting for Revit; nothing was executed."
                        : $"{MaxWaiting} calls from all agents are already waiting for Revit; nothing was executed.",
                    "Nothing was executed. Wait for your earlier calls to finish, then retry. Send one call at a time.");
            }

            bool accepted;
            Exception signalException = null;
            try
            {
                accepted = signalWorker == null || signalWorker();
            }
            catch (Exception ex)
            {
                accepted = false;
                signalException = ex;
            }

            if (!accepted && item.State.TryCancel())
            {
                if (signalException != null)
                {
                    return ToolResult.Error(
                        "REVIT_BUSY",
                        $"Revit failed to accept the external event request ({signalException.Message}); nothing was executed.",
                        "Nothing was executed; safe to retry once Revit finishes its current task or dialog.");
                }

                return ToolResult.Error(
                    "REVIT_BUSY",
                    "Revit denied the external event request; nothing was executed.",
                    "Nothing was executed; Revit is in a modal dialog or editing mode. Finish it and retry.");
            }

            using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                Task delayTask = Task.Delay(timeout, timeoutCts.Token);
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

                    return OperationTracker.BuildQueuedTimeoutError((int)timeout.TotalSeconds);
                }

                onTimeoutWhileRunningBeforeCheck?.Invoke();

                // Arbitrate atomically with Drain so completion before registration returns directly
                // and completion after registration publishes synchronously into OperationTracker.
                ToolResult finishedResult = null;
                bool finishedBeforeRegistration = false;
                lock (item.TrackGate)
                {
                    if (item.HasFinishedResult)
                    {
                        finishedBeforeRegistration = true;
                        finishedResult = item.FinishedResult;
                    }
                    else
                    {
                        item.Tracked = true;
                        _operations.RegisterRunning(item.OperationId);
                    }
                }

                if (finishedBeforeRegistration)
                {
                    return finishedResult;
                }

                return OperationTracker.BuildStillRunningError(item.OperationId, (int)timeout.TotalSeconds);
            }
        }

        /// <summary>Cancels every call that has not started. Used when the server stops or Revit closes.</summary>
        public int CancelWaiting()
        {
            int cancelled = 0;
            while (_queue.TryDequeue(out WorkItem item))
            {
                if (!item.State.TryCancel())
                    continue;
                cancelled++;
                item.Completion.TrySetResult(ToolResult.Error(
                    "SERVER_STOPPED",
                    "ZG MCP was stopped before Revit started this call; nothing was executed.",
                    "Nothing was executed. Ask the user to start ZG MCP in Revit again."));
            }
            return cancelled;
        }

        /// <summary>
        /// Runs waiting calls, one agent after the other, until the queue is empty or the turn budget is used.
        /// </summary>
        /// <returns>True when calls are still waiting, so the caller must ask Revit for another turn.</returns>
        public bool Drain(TContext context, Func<Func<TContext, ToolResult>, TContext, ToolResult> invoke = null)
        {
            Stopwatch turn = Stopwatch.StartNew();
            while (turn.Elapsed < TurnBudget && _queue.TryDequeue(out WorkItem item))
            {
                if (!item.State.TryStart())
                    continue;

                ToolResult result;
                try
                {
                    result = invoke != null ? invoke(item.Action, context) : item.Action(context);
                    if (result == null)
                        result = ToolResult.Error("TOOL_ERROR", "Tool returned null.", "Check the Revit Activity Log.");
                }
                catch (Exception ex)
                {
                    result = ToolResult.Error("TOOL_ERROR", ex.Message, "Check tool arguments or the Revit Activity Log.");
                }

                bool publishToTracker;
                lock (item.TrackGate)
                {
                    item.FinishedResult = result;
                    item.HasFinishedResult = true;
                    publishToTracker = item.Tracked;
                }

                if (publishToTracker)
                {
                    _operations.Complete(item.OperationId, result);
                }

                item.State.TryComplete();
                item.Completion.TrySetResult(result);
            }
            return _queue.Count > 0;
        }
    }
}
