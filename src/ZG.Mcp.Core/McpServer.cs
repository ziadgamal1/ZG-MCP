using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ZG.Mcp.Core
{
    /// <summary>
    /// Wire-safe JSON parsing with DateParseHandling.None (preserving ISO timestamp strings) and
    /// exact decimal float parsing (avoiding double rounding surprises on large integer-like floats).
    /// </summary>
    public static class SafeJson
    {
        public static JsonSerializerSettings CreateSerializerSettings() => new JsonSerializerSettings
        {
            DateParseHandling = DateParseHandling.None,
            FloatParseHandling = FloatParseHandling.Decimal
        };

        public static JToken ParseToken(string json)
        {
            if (json == null) throw new ArgumentNullException(nameof(json));
            try
            {
                return ParseTokenCore(json, FloatParseHandling.Decimal);
            }
            catch (JsonReaderException ex) when (IsDecimalOverflowError(ex))
            {
                // Preserve DateParseHandling.None even if a float exceeds decimal's ~7.9e28 range.
                return ParseTokenCore(json, FloatParseHandling.Double);
            }
        }

        public static JObject ParseObject(string json)
        {
            JToken token = ParseToken(json);
            if (token is JObject obj)
                return obj;
            throw new JsonReaderException($"Error reading JObject from JsonReader. Current JsonReader item is not an object: {token.Type}.");
        }

        public static T DeserializeObject<T>(string json)
        {
            return JsonConvert.DeserializeObject<T>(json, CreateSerializerSettings());
        }

        private static JToken ParseTokenCore(string json, FloatParseHandling floatHandling)
        {
            using (var sr = new StringReader(json))
            using (var reader = new JsonTextReader(sr)
            {
                DateParseHandling = DateParseHandling.None,
                FloatParseHandling = floatHandling
            })
            {
                JToken token = JToken.ReadFrom(reader);
                while (reader.Read())
                {
                    if (reader.TokenType != JsonToken.Comment)
                    {
                        throw new JsonReaderException($"Additional text encountered after finished reading JSON content: {reader.Value}.");
                    }
                }
                return token;
            }
        }

        private static bool IsDecimalOverflowError(JsonReaderException ex)
        {
            return ex != null &&
                   !string.IsNullOrEmpty(ex.Message) &&
                   ex.Message.IndexOf("valid decimal", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }

    public sealed class McpServerOptions
    {
        public string ServerName { get; set; } = "zg-mcp";
        public string ServerVersion { get; set; } = ZgMcpVersionInfo.Current;
        public int MaxResultBytes { get; set; } = ResultSizer.DefaultMaxBytes;
    }

    public sealed class McpServer
    {
        public static readonly string[] SupportedProtocolVersions =
        {
            "2025-06-18",
            "2025-03-26"
        };

        private readonly ToolRegistry _registry;
        private readonly ResourceRegistry _resources;
        private readonly Func<PermissionProfile> _getPermissionProfile;
        private readonly AuditJournal _journal;
        private readonly Action<AuditEntry> _onCallCompleted;
        private readonly McpServerOptions _options;

        private readonly ElementLeases _leases = new ElementLeases();
        private string _lastClientName = "unknown";

        public McpServer(
            ToolRegistry registry,
            Func<PermissionProfile> getPermissionProfile,
            AuditJournal journal = null,
            Action<AuditEntry> onCallCompleted = null,
            McpServerOptions options = null,
            ResourceRegistry resources = null)
        {
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
            _resources = resources ?? new ResourceRegistry();
            _getPermissionProfile = getPermissionProfile ?? (() => PermissionProfile.ReadOnly);
            _journal = journal;
            _onCallCompleted = onCallCompleted;
            _options = options ?? new McpServerOptions();
        }

        /// <summary>
        /// Handles one JSON-RPC 2.0 message. Returns serialized JSON response, or null for notifications.
        /// </summary>
        public async Task<string> HandleJsonAsync(
            string rawJson,
            string clientHint = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(rawJson))
            {
                return SerializeError(null, -32700, "Parse error: empty message.");
            }

            JToken parsed;
            try
            {
                parsed = SafeJson.ParseToken(rawJson);
            }
            catch (JsonException ex)
            {
                return SerializeError(null, -32700, "Parse error: " + ex.Message);
            }

            if (!(parsed is JObject req))
            {
                return SerializeError(null, -32600, "Invalid Request: expected a JSON object.");
            }

            JObject response = await HandleRequestObjectAsync(req, clientHint, cancellationToken).ConfigureAwait(false);
            return response?.ToString(Formatting.None);
        }

        public async Task<JObject> HandleRequestObjectAsync(
            JObject req,
            string clientHint = null,
            CancellationToken cancellationToken = default)
        {
            bool hasId = req.TryGetValue("id", out JToken idToken);
            string jsonrpc = req["jsonrpc"]?.Type == JTokenType.String ? (string)req["jsonrpc"] : null;
            string method = req["method"]?.Type == JTokenType.String ? (string)req["method"] : null;

            if (jsonrpc != "2.0" || string.IsNullOrWhiteSpace(method))
            {
                return CreateErrorObject(hasId ? idToken : null, -32600, "Invalid Request: missing jsonrpc '2.0' or method.");
            }

            bool isNotification = !hasId || method.StartsWith("notifications/", StringComparison.Ordinal);

            switch (method)
            {
                case "notifications/initialized":
                case "notifications/cancelled":
                    return null;

                case "initialize":
                {
                    JObject p = req["params"] as JObject;
                    if (req["params"] != null && p == null)
                        return isNotification ? null : CreateErrorObject(idToken, -32602, "Invalid params: expected object.");

                    string requestedVersion = p?["protocolVersion"]?.Type == JTokenType.String
                        ? (string)p["protocolVersion"]
                        : null;

                    string negotiated = SupportedProtocolVersions.Contains(requestedVersion, StringComparer.Ordinal)
                        ? requestedVersion
                        : SupportedProtocolVersions[0];

                    string clientInfoName = p?["clientInfo"]?["name"]?.Type == JTokenType.String
                        ? (string)p["clientInfo"]["name"]
                        : null;
                    if (!string.IsNullOrWhiteSpace(clientInfoName))
                        _lastClientName = clientInfoName;

                    var result = new JObject
                    {
                        ["protocolVersion"] = negotiated,
                        ["capabilities"] = new JObject
                        {
                            ["tools"] = new JObject { ["listChanged"] = false },
                            ["resources"] = new JObject(),
                            ["prompts"] = new JObject()
                        },
                        ["serverInfo"] = new JObject
                        {
                            ["name"] = _options.ServerName,
                            ["version"] = _options.ServerVersion
                        }
                    };
                    return isNotification ? null : CreateResultObject(idToken, result);
                }

                case "ping":
                    return isNotification ? null : CreateResultObject(idToken, new JObject());

                case "tools/list":
                    return isNotification ? null : CreateResultObject(idToken, new JObject
                    {
                        ["tools"] = _registry.ToMcpToolList()
                    });

                case "resources/list":
                    return isNotification ? null : CreateResultObject(idToken, new JObject
                    {
                        ["resources"] = _resources.ToMcpResourceList()
                    });

                case "resources/read":
                    return await HandleResourceReadAsync(idToken, isNotification, req["params"], clientHint, cancellationToken)
                        .ConfigureAwait(false);

                case "prompts/list":
                    return isNotification ? null : CreateResultObject(idToken, new JObject
                    {
                        ["prompts"] = new JArray()
                    });

                case "tools/call":
                    return await HandleToolCallAsync(idToken, isNotification, req["params"], clientHint, cancellationToken)
                        .ConfigureAwait(false);

                default:
                    if (isNotification)
                        return null;
                    return CreateErrorObject(idToken, -32601, $"Method not found: '{method}'.");
            }
        }

        private async Task<JObject> HandleToolCallAsync(
            JToken idToken,
            bool isNotification,
            JToken paramsToken,
            string clientHint,
            CancellationToken cancellationToken)
        {
            string effectiveClient = !string.IsNullOrWhiteSpace(clientHint) ? clientHint : _lastClientName;

            // A tools/call without a request id is a notification: never execute it; journal it as rejected.
            if (isNotification)
            {
                string notifTool = (paramsToken as JObject)?["name"]?.Type == JTokenType.String
                    ? (string)((JObject)paramsToken)["name"]
                    : "(unknown)";
                var rejected = new AuditEntry
                {
                    TimestampUtc = DateTime.UtcNow.ToString("O"),
                    Client = effectiveClient,
                    Tool = string.IsNullOrWhiteSpace(notifTool) ? "(unknown)" : notifTool,
                    Ok = false,
                    Code = "NOTIFICATION_REJECTED",
                    DurationMs = 0,
                    Summary = "Rejected id-less tools/call notification; tools/call requires a request id."
                };
                _journal?.Write(rejected);
                try { _onCallCompleted?.Invoke(rejected); } catch { /* never break on UI listener error */ }
                return null;
            }

            if (!(paramsToken is JObject paramsObj))
                return CreateErrorObject(idToken, -32602, "Invalid params: tools/call requires an object.");

            if (paramsObj["name"]?.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)paramsObj["name"]))
                return CreateErrorObject(idToken, -32602, "Invalid params: 'name' must be a non-empty string.");

            string toolName = (string)paramsObj["name"];
            JObject arguments;
            if (paramsObj["arguments"] == null || paramsObj["arguments"].Type == JTokenType.Null)
            {
                arguments = new JObject();
            }
            else if (paramsObj["arguments"] is JObject argObj)
            {
                arguments = argObj;
            }
            else
            {
                return CreateErrorObject(idToken, -32602, "Invalid params: 'arguments' must be a JSON object.");
            }

            var sw = Stopwatch.StartNew();
            ToolResult result;

            if (!_registry.TryGet(toolName, out ToolDefinition tool))
            {
                string available = string.Join(", ", _registry.GetAll().Select(t => t.Name));
                result = ToolResult.Error(
                    "UNKNOWN_TOOL",
                    $"Unknown tool '{toolName}'.",
                    $"Call tools/list or use one of: {available}.");
            }
            else
            {
                PermissionProfile activeProfile = _getPermissionProfile();
                if (!PermissionProfiles.IsAllowed(activeProfile, tool.RequiredPermission))
                {
                    result = ToolResult.Error(
                        "PERMISSION_DENIED",
                        $"Tool '{tool.Name}' requires '{PermissionProfiles.ToDisplayName(tool.RequiredPermission)}' permission, but Revit is set to '{PermissionProfiles.ToDisplayName(activeProfile)}'.",
                        $"In Revit, open Add-Ins tab -> ZG MCP -> Permission Profile and switch to '{PermissionProfiles.ToDisplayName(tool.RequiredPermission)}' or higher, then retry.");
                }
                else
                {
                    bool validArgs;
                    JObject normalizedArgs = null;
                    ToolResult validationErr = null;
                    try
                    {
                        validArgs = ToolArgumentValidator.ValidateAndNormalize(arguments, tool.InputSchema, out normalizedArgs, out validationErr);
                    }
                    catch (Exception ex)
                    {
                        validArgs = false;
                        validationErr = ToolResult.Error("INVALID_PARAMS", $"Argument validation failed: {ex.Message}", "Check tool arguments against the tool schema.");
                    }

                    if (!validArgs)
                    {
                        result = validationErr ?? ToolResult.Error("INVALID_PARAMS", "Invalid tool arguments.", "Check tool arguments against the tool schema.");
                    }
                    else
                    {
                        var ctx = new ToolExecutionContext
                        {
                            ClientName = effectiveClient,
                            ActivePermission = activeProfile,
                            CancellationToken = cancellationToken
                        };

                        AgentScope.Current = effectiveClient;
                        var editedIds = ElementLeases.EditedIds(tool, normalizedArgs);
                        result = _leases.TryClaim(effectiveClient, editedIds, out var newlyReserved);
                        if (result == null)
                        {
                            try
                            {
                                result = await tool.Handler(normalizedArgs, ctx).ConfigureAwait(false)
                                    ?? ToolResult.Error("TOOL_ERROR", "Tool returned null result.", "Check the Revit Activity Log.");
                            }
                            catch (Exception ex)
                            {
                                result = ToolResult.Error("TOOL_ERROR", ex.Message, "Check tool arguments or the Revit Activity Log.");
                            }
                            // A timed-out call is still editing in Revit, so it keeps its elements.
                            _leases.Finish(effectiveClient, editedIds, newlyReserved,
                                result.IsOk || result.Code == "STILL_RUNNING");
                        }
                    }
                }
            }

            sw.Stop();
            var entry = new AuditEntry
            {
                TimestampUtc = DateTime.UtcNow.ToString("O"),
                Client = effectiveClient,
                Tool = toolName,
                Ok = result.IsOk,
                Code = result.IsOk ? null : result.Code,
                DurationMs = sw.ElapsedMilliseconds,
                Summary = result.IsOk ? result.Summary : result.Message
            };

            _journal?.Write(entry);
            try { _onCallCompleted?.Invoke(entry); } catch { /* never break response on UI listener error */ }

            return CreateResultObject(idToken, result.ToMcpCallResult(_options.MaxResultBytes));
        }

        private async Task<JObject> HandleResourceReadAsync(
            JToken idToken,
            bool isNotification,
            JToken paramsToken,
            string clientHint,
            CancellationToken cancellationToken)
        {
            if (!(paramsToken is JObject paramsObj) ||
                paramsObj["uri"]?.Type != JTokenType.String ||
                string.IsNullOrWhiteSpace((string)paramsObj["uri"]))
            {
                return isNotification ? null : CreateErrorObject(idToken, -32602, "Invalid params: resources/read requires a non-empty 'uri' string.");
            }

            string uri = (string)paramsObj["uri"];
            if (!_resources.TryGet(uri, out ResourceDefinition def))
            {
                return isNotification ? null : CreateErrorObject(idToken, -32002, $"Resource not found: '{uri}'.");
            }

            string effectiveClient = !string.IsNullOrWhiteSpace(clientHint) ? clientHint : _lastClientName;
            var ctx = new ToolExecutionContext
            {
                ClientName = effectiveClient,
                ActivePermission = _getPermissionProfile(),
                CancellationToken = cancellationToken
            };

            AgentScope.Current = effectiveClient;
            try
            {
                ResourceContentResult content = await def.Handler(ctx).ConfigureAwait(false);
                if (isNotification) return null;

                return CreateResultObject(idToken, new JObject
                {
                    ["contents"] = new JArray { content.ToMcpContentItem() }
                });
            }
            catch (Exception ex)
            {
                return isNotification ? null : CreateErrorObject(idToken, -32603, "Resource read failed: " + ex.Message);
            }
        }

        private static JObject CreateResultObject(JToken idToken, JObject result)
        {
            return new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = idToken?.DeepClone() ?? JValue.CreateNull(),
                ["result"] = result
            };
        }

        private static JObject CreateErrorObject(JToken idToken, int code, string message)
        {
            return new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = idToken?.DeepClone() ?? JValue.CreateNull(),
                ["error"] = new JObject
                {
                    ["code"] = code,
                    ["message"] = message
                }
            };
        }

        private static string SerializeError(JToken idToken, int code, string message)
        {
            return CreateErrorObject(idToken, code, message).ToString(Formatting.None);
        }
    }
}
