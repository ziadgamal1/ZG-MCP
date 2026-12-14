using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace ZG.Mcp.Core
{
    public sealed class ResourceContentResult
    {
        public string Uri { get; }
        public string MimeType { get; }
        public string Text { get; }

        public ResourceContentResult(string uri, string mimeType, string text)
        {
            Uri = uri ?? throw new ArgumentNullException(nameof(uri));
            MimeType = string.IsNullOrWhiteSpace(mimeType) ? "text/plain" : mimeType;
            Text = text ?? string.Empty;
        }

        public JObject ToMcpContentItem()
        {
            return new JObject
            {
                ["uri"] = Uri,
                ["mimeType"] = MimeType,
                ["text"] = Text
            };
        }
    }

    public sealed class ResourceDefinition
    {
        public string Uri { get; }
        public string Name { get; }
        public string Description { get; }
        public string MimeType { get; }
        public Func<ToolExecutionContext, Task<ResourceContentResult>> Handler { get; }

        public ResourceDefinition(
            string uri,
            string name,
            string description,
            string mimeType,
            Func<ToolExecutionContext, Task<ResourceContentResult>> handler)
        {
            if (string.IsNullOrWhiteSpace(uri)) throw new ArgumentException("Resource URI is required.", nameof(uri));
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Resource name is required.", nameof(name));
            Uri = uri;
            Name = name;
            Description = description ?? string.Empty;
            MimeType = string.IsNullOrWhiteSpace(mimeType) ? "text/plain" : mimeType;
            Handler = handler ?? throw new ArgumentNullException(nameof(handler));
        }

        public JObject ToMcpResourceObject()
        {
            return new JObject
            {
                ["uri"] = Uri,
                ["name"] = Name,
                ["description"] = Description,
                ["mimeType"] = MimeType
            };
        }
    }

    public sealed class ResourceRegistry
    {
        private readonly List<ResourceDefinition> _ordered = new List<ResourceDefinition>();
        private readonly Dictionary<string, ResourceDefinition> _byUri =
            new Dictionary<string, ResourceDefinition>(StringComparer.Ordinal);

        public void Register(ResourceDefinition definition)
        {
            if (definition == null) throw new ArgumentNullException(nameof(definition));
            if (_byUri.ContainsKey(definition.Uri))
                throw new InvalidOperationException($"Resource '{definition.Uri}' is already registered.");

            _byUri[definition.Uri] = definition;
            _ordered.Add(definition);
        }

        public bool TryGet(string uri, out ResourceDefinition definition)
        {
            definition = null;
            if (string.IsNullOrEmpty(uri)) return false;
            return _byUri.TryGetValue(uri, out definition);
        }

        public IReadOnlyList<ResourceDefinition> GetAll() => _ordered;

        public JArray ToMcpResourceList()
        {
            var array = new JArray();
            foreach (ResourceDefinition def in _ordered)
            {
                array.Add(def.ToMcpResourceObject());
            }
            return array;
        }
    }
}
