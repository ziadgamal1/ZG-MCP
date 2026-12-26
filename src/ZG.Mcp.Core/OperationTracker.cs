using System;
using System.Collections.Generic;
using System.Threading;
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

            return ToolResult.Ok(
                $"Operation '{trimmed}' finished.",
                new JObject
                {
                    ["operationId"] = trimmed,
                    ["status"] = "done",
                    ["startedUtc"] = snapshot.StartedUtc.ToString("o"),
                    ["completedUtc"] = snapshot.CompletedUtc.Value.ToString("o"),
                    ["result"] = snapshot.Result.ToPayloadObject()
                });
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
}
