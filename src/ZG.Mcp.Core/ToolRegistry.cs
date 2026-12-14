using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace ZG.Mcp.Core
{
    public sealed class ToolExecutionContext
    {
        public string ClientName { get; set; } = "unknown";
        public PermissionProfile ActivePermission { get; set; } = PermissionProfile.ReadOnly;
        public CancellationToken CancellationToken { get; set; } = CancellationToken.None;
    }

    public sealed class ToolDefinition
    {
        public string Name { get; }
        public string Description { get; }
        public JObject InputSchema { get; }
        public PermissionProfile RequiredPermission { get; }
        public Func<JObject, ToolExecutionContext, Task<ToolResult>> Handler { get; }

        public ToolDefinition(
            string name,
            string description,
            JObject inputSchema,
            PermissionProfile requiredPermission,
            Func<JObject, ToolExecutionContext, Task<ToolResult>> handler)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Tool name is required.", nameof(name));
            if (string.IsNullOrWhiteSpace(description)) throw new ArgumentException("Tool description is required.", nameof(description));
            Name = name;
            Description = description;
            InputSchema = inputSchema ?? new JObject
            {
                ["type"] = "object",
                ["properties"] = new JObject(),
                ["additionalProperties"] = false
            };
            RequiredPermission = requiredPermission;
            Handler = handler ?? throw new ArgumentNullException(nameof(handler));
        }

        public JObject ToMcpToolObject()
        {
            return new JObject
            {
                ["name"] = Name,
                ["description"] = Description,
                ["inputSchema"] = InputSchema.DeepClone()
            };
        }
    }

    public sealed class ToolRegistry
    {
        private readonly List<ToolDefinition> _ordered = new List<ToolDefinition>();
        private readonly Dictionary<string, ToolDefinition> _byName =
            new Dictionary<string, ToolDefinition>(StringComparer.Ordinal);

        public void Register(ToolDefinition definition)
        {
            if (definition == null) throw new ArgumentNullException(nameof(definition));
            if (_byName.ContainsKey(definition.Name))
                throw new InvalidOperationException($"Tool '{definition.Name}' is already registered.");

            _byName[definition.Name] = definition;
            _ordered.Add(definition);
        }

        public bool TryGet(string name, out ToolDefinition definition)
        {
            definition = null;
            if (string.IsNullOrEmpty(name)) return false;
            return _byName.TryGetValue(name, out definition);
        }

        public IReadOnlyList<ToolDefinition> GetAll() => _ordered;

        public JArray ToMcpToolList()
        {
            var array = new JArray();
            foreach (ToolDefinition def in _ordered)
            {
                array.Add(def.ToMcpToolObject());
            }
            return array;
        }
    }
}
