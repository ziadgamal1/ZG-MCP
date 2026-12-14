using System;
using System.Collections.Generic;
using ZG.Mcp.Core;

namespace ZG.Mcp.Revit.Server
{
    public sealed class ActivityLogStore
    {
        public const int MaxEntries = 500;

        private readonly object _sync = new object();
        private readonly LinkedList<AuditEntry> _entries = new LinkedList<AuditEntry>();

        public event Action<AuditEntry> EntryAdded;

        public void Add(AuditEntry entry)
        {
            if (entry == null) return;
            lock (_sync)
            {
                _entries.AddFirst(entry);
                while (_entries.Count > MaxEntries)
                {
                    _entries.RemoveLast();
                }
            }

            try
            {
                EntryAdded?.Invoke(entry);
            }
            catch
            {
                // Ignore UI subscriber errors.
            }
        }

        public List<AuditEntry> Snapshot()
        {
            lock (_sync)
            {
                return new List<AuditEntry>(_entries);
            }
        }

        public void Clear()
        {
            lock (_sync)
            {
                _entries.Clear();
            }
        }
    }
}
