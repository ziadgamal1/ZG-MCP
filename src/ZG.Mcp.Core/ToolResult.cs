using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ZG.Mcp.Core
{
    public sealed class ToolResult
    {
        public bool IsOk { get; }
        public string Summary { get; }
        public JToken Data { get; }
        public List<string> Warnings { get; }

        public string Code { get; }
        public string Message { get; }
        public string Fix { get; }

        private ToolResult(bool isOk, string summary, JToken data, List<string> warnings, string code, string message, string fix)
        {
            IsOk = isOk;
            Summary = summary;
            Data = data;
            Warnings = warnings ?? new List<string>();
            Code = code;
            Message = message;
            Fix = fix;
        }

        public static ToolResult Ok(string summary, object data = null, IEnumerable<string> warnings = null)
        {
            JToken token = data == null
                ? new JObject()
                : (data as JToken ?? JToken.FromObject(data));

            var warnList = warnings != null ? new List<string>(warnings) : new List<string>();
            return new ToolResult(true, summary ?? string.Empty, token, warnList, null, null, null);
        }

        public static ToolResult Error(string code, string message, string fix = null)
        {
            return new ToolResult(
                false,
                null,
                null,
                null,
                string.IsNullOrWhiteSpace(code) ? "TOOL_ERROR" : code,
                message ?? "Tool execution failed.",
                fix ?? string.Empty);
        }

        public JObject ToPayloadObject()
        {
            if (IsOk)
            {
                var obj = new JObject
                {
                    ["ok"] = true,
                    ["summary"] = Summary,
                    ["data"] = Data ?? new JObject(),
                    ["warnings"] = new JArray(Warnings)
                };
                return obj;
            }

            return new JObject
            {
                ["ok"] = false,
                ["code"] = Code,
                ["message"] = Message,
                ["fix"] = Fix
            };
        }

        public JObject ToMcpCallResult(int maxResultBytes = ResultSizer.DefaultMaxBytes)
        {
            JObject payload = ToPayloadObject();
            if (IsOk && maxResultBytes > 0)
            {
                payload = ResultSizer.CapPayload(payload, maxResultBytes);
            }

            string jsonText = payload.ToString(Formatting.None);
            return new JObject
            {
                ["content"] = new JArray
                {
                    new JObject
                    {
                        ["type"] = "text",
                        ["text"] = jsonText
                    }
                },
                ["structuredContent"] = payload,
                ["isError"] = !IsOk
            };
        }
    }
}
