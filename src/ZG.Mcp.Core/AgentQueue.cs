using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;

namespace ZG.Mcp.Core
{
    /// <summary>The agent whose tool call is being handled, so the Revit queue can tell agents apart.</summary>
    public static class AgentScope
    {
        public const string Unknown = "unknown";
        private static readonly AsyncLocal<string> CurrentAgent = new AsyncLocal<string>();

        public static string Current
        {
            get => string.IsNullOrWhiteSpace(CurrentAgent.Value) ? Unknown : CurrentAgent.Value;
            set => CurrentAgent.Value = value;
        }

        /// <summary>Header-safe agent id: the client's name plus a tag, so two sessions of one client stay separate.</summary>
        public static string BuildId(string clientName, string tag)
        {
            var sb = new StringBuilder();
            foreach (char c in clientName ?? string.Empty)
            {
                if (sb.Length >= 40) break;
                bool safe = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.';
                sb.Append(safe ? c : '-');
            }
            return (sb.Length == 0 ? "agent" : sb.ToString()) + "#" + tag;
        }
    }

    public enum EnqueueOutcome
    {
        Accepted = 0,
        AgentFull = 1,
        QueueFull = 2
    }

    /// <summary>Thread-safe queue that serves agents in turn and limits how much may wait.</summary>
    public sealed class AgentQueue<T>
    {
        private readonly object _gate = new object();
        private readonly Dictionary<string, Queue<T>> _byAgent = new Dictionary<string, Queue<T>>(StringComparer.Ordinal);
        private readonly Queue<string> _turns = new Queue<string>();
        private readonly int _maxPerAgent;
        private readonly int _maxTotal;
        private int _count;

        public AgentQueue(int maxPerAgent, int maxTotal)
        {
            _maxPerAgent = maxPerAgent;
            _maxTotal = maxTotal;
        }

        public int Count
        {
            get { lock (_gate) return _count; }
        }

        /// <param name="isDead">Waiting items that will never run (timed out) and must not use up the limits.</param>
        public EnqueueOutcome TryEnqueue(string agent, T item, Func<T, bool> isDead = null)
        {
            lock (_gate)
            {
                if (isDead != null && (_count >= _maxTotal || CountOf(agent) >= _maxPerAgent))
                    RemoveWhere(isDead);
                if (CountOf(agent) >= _maxPerAgent) return EnqueueOutcome.AgentFull;
                if (_count >= _maxTotal) return EnqueueOutcome.QueueFull;

                if (!_byAgent.TryGetValue(agent, out Queue<T> own))
                {
                    own = new Queue<T>();
                    _byAgent[agent] = own;
                    _turns.Enqueue(agent);
                }
                own.Enqueue(item);
                _count++;
                return EnqueueOutcome.Accepted;
            }
        }

        public bool TryDequeue(out T item)
        {
            lock (_gate)
            {
                if (_turns.Count == 0)
                {
                    item = default(T);
                    return false;
                }
                string agent = _turns.Dequeue();
                Queue<T> own = _byAgent[agent];
                item = own.Dequeue();
                _count--;
                if (own.Count > 0) _turns.Enqueue(agent);
                else _byAgent.Remove(agent);
                return true;
            }
        }

        private int CountOf(string agent) => _byAgent.TryGetValue(agent, out Queue<T> own) ? own.Count : 0;

        private void RemoveWhere(Func<T, bool> isDead)
        {
            string[] order = _turns.ToArray();
            _turns.Clear();
            _count = 0;
            foreach (string agent in order)
            {
                var kept = new Queue<T>();
                foreach (T item in _byAgent[agent])
                {
                    if (!isDead(item)) kept.Enqueue(item);
                }
                if (kept.Count == 0)
                {
                    _byAgent.Remove(agent);
                    continue;
                }
                _byAgent[agent] = kept;
                _turns.Enqueue(agent);
                _count += kept.Count;
            }
        }
    }
}
