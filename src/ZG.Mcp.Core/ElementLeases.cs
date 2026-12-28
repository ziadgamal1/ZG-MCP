using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace ZG.Mcp.Core
{
    /// <summary>
    /// Keeps two agents from editing the same elements at the same time. An edit reserves its elements for the agent
    /// for a short while; another agent's edit of them is refused before it reaches Revit.
    /// </summary>
    public sealed class ElementLeases
    {
        public static readonly TimeSpan Duration = TimeSpan.FromSeconds(30);

        /// <summary>Arguments that name elements a model edit changes. Types, levels, views and hosts are shared.</summary>
        private static readonly HashSet<string> EditedIdKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "id", "ids", "elementId", "elementIds", "firstId", "secondId", "headerId", "branchId",
            "fromId", "toId", "startId", "connectToId"
        };

        private sealed class Lease
        {
            public string Agent;
            public DateTime UntilUtc;
        }

        private readonly object _gate = new object();
        private readonly Dictionary<long, Lease> _leases = new Dictionary<long, Lease>();
        private readonly Func<DateTime> _utcNow;

        public ElementLeases(Func<DateTime> utcNow = null)
        {
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
        }

        /// <summary>Element ids this call would edit; empty for reads, view and sheet work, and dry runs.</summary>
        public static HashSet<long> EditedIds(ToolDefinition tool, JObject args)
        {
            var ids = new HashSet<long>();
            if (tool.RequiredPermission < PermissionProfile.Model || IsDryRun(tool, args))
                return ids;
            Collect(args, ids);
            return ids;
        }

        /// <returns>Null when all elements are reserved for the agent, otherwise the error to send back.</returns>
        public ToolResult TryClaim(string agent, ICollection<long> ids, out List<long> added)
        {
            added = new List<long>();
            if (ids.Count == 0) return null;

            lock (_gate)
            {
                DateTime now = _utcNow();
                foreach (long expired in _leases.Where(p => p.Value.UntilUtc <= now).Select(p => p.Key).ToList())
                    _leases.Remove(expired);

                List<long> taken = ids.Where(id => _leases.TryGetValue(id, out Lease l) && l.Agent != agent).ToList();
                if (taken.Count > 0)
                {
                    string owner = _leases[taken[0]].Agent;
                    int seconds = (int)Math.Ceiling(taken.Max(id => (_leases[id].UntilUtc - now).TotalSeconds));
                    return ToolResult.Error(
                        "ELEMENT_IN_USE",
                        $"{taken.Count} element(s) were just edited by another agent ({owner}); nothing was executed.",
                        $"Work on other elements, or read these again and retry in {seconds} seconds.",
                        new JObject
                        {
                            ["elementIds"] = new JArray(taken.Take(50)),
                            ["agent"] = owner,
                            ["retryAfterSeconds"] = seconds
                        });
                }

                foreach (long id in ids)
                {
                    if (!_leases.ContainsKey(id)) added.Add(id);
                    _leases[id] = new Lease { Agent = agent, UntilUtc = now + Duration };
                }
                return null;
            }
        }

        /// <summary>Restarts the time after the edit finished, or frees what a failed edit had newly reserved.</summary>
        public void Finish(string agent, IEnumerable<long> ids, IEnumerable<long> added, bool changedModel)
        {
            lock (_gate)
            {
                foreach (long id in changedModel ? ids : added)
                {
                    if (!_leases.TryGetValue(id, out Lease lease) || lease.Agent != agent) continue;
                    if (changedModel) lease.UntilUtc = _utcNow() + Duration;
                    else _leases.Remove(id);
                }
            }
        }

        private static bool IsDryRun(ToolDefinition tool, JObject args)
        {
            JToken value = args["dry_run"] ?? tool.InputSchema?["properties"]?["dry_run"]?["default"];
            if (value?.Type == JTokenType.Boolean) return (bool)value;
            return tool.Name == "delete_elements" || tool.Name == "purge_unused_family_types";
        }

        private static void Collect(JToken token, HashSet<long> ids)
        {
            if (token is JObject obj)
            {
                foreach (JProperty p in obj.Properties())
                {
                    if (EditedIdKeys.Contains(p.Name))
                    {
                        if (p.Value is JArray list) foreach (JToken v in list) Add(v, ids);
                        else Add(p.Value, ids);
                    }
                    if (p.Value is JContainer) Collect(p.Value, ids);
                }
            }
            else if (token is JArray array)
            {
                foreach (JToken item in array) if (item is JContainer) Collect(item, ids);
            }
        }

        private static void Add(JToken value, HashSet<long> ids)
        {
            if ((value.Type == JTokenType.Integer || value.Type == JTokenType.String) &&
                long.TryParse(value.ToString(), out long id) && id > 0)
                ids.Add(id);
        }
    }
}
