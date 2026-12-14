using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;
using ZG.Mcp.Core;

namespace ZG.Mcp.Core.Tests
{
    public class ProtocolTests
    {
        private static McpServer CreateServer(PermissionProfile profile = PermissionProfile.ReadOnly)
        {
            var registry = new ToolRegistry();
            registry.Register(new ToolDefinition(
                name: "echo_ok",
                description: "Echo input text. Example: {\"text\":\"hi\"}",
                inputSchema: new JObject
                {
                    ["type"] = "object",
                    ["properties"] = new JObject { ["text"] = new JObject { ["type"] = "string" } },
                    ["additionalProperties"] = false
                },
                requiredPermission: PermissionProfile.ReadOnly,
                handler: (args, ctx) => Task.FromResult(
                    ToolResult.Ok("Echoed", new { echoed = args["text"]?.Value<string>() ?? "", client = ctx.ClientName }, new[] { "sample warning" }))));

            registry.Register(new ToolDefinition(
                name: "always_fail",
                description: "Return structured tool error. Example: {}",
                inputSchema: new JObject { ["type"] = "object", ["properties"] = new JObject() },
                requiredPermission: PermissionProfile.ReadOnly,
                handler: (_, __) => Task.FromResult(
                    ToolResult.Error("ELEMENT_NOT_FOUND", "Element 999 not found.", "Run find_elements first."))));

            return new McpServer(registry, () => profile);
        }

        [Theory]
        [InlineData("2025-06-18", "2025-06-18")]
        [InlineData("2025-03-26", "2025-03-26")]
        [InlineData("2024-11-05", "2025-06-18")]
        public async Task Initialize_NegotiatesProtocolVersion(string requested, string expected)
        {
            McpServer server = CreateServer();
            string req = new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 1,
                ["method"] = "initialize",
                ["params"] = new JObject
                {
                    ["protocolVersion"] = requested,
                    ["clientInfo"] = new JObject { ["name"] = "test-client", ["version"] = "1.0" }
                }
            }.ToString();

            string respText = await server.HandleJsonAsync(req);
            var resp = JObject.Parse(respText);

            Assert.Equal("2.0", (string)resp["jsonrpc"]);
            Assert.Equal(1, (int)resp["id"]);
            Assert.Equal(expected, (string)resp["result"]["protocolVersion"]);
            Assert.Equal("zg-mcp", (string)resp["result"]["serverInfo"]["name"]);
            Assert.False(string.IsNullOrWhiteSpace(ZgMcpVersionInfo.Current));
            Assert.Equal(ZgMcpVersionInfo.Current, (string)resp["result"]["serverInfo"]["version"]);
            Assert.NotNull(resp["result"]["capabilities"]["tools"]);
        }

        [Fact]
        public async Task Notifications_ReturnNoResponse()
        {
            McpServer server = CreateServer();
            string resp = await server.HandleJsonAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
            Assert.Null(resp);

            string cancelled = await server.HandleJsonAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/cancelled\",\"params\":{\"requestId\":1}}");
            Assert.Null(cancelled);
        }

        [Fact]
        public async Task Ping_ResourcesList_PromptsList_ReturnValidEmptyResponses()
        {
            McpServer server = CreateServer();

            var ping = JObject.Parse(await server.HandleJsonAsync("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"ping\"}"));
            Assert.NotNull(ping["result"]);

            var res = JObject.Parse(await server.HandleJsonAsync("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"resources/list\"}"));
            Assert.Empty((JArray)res["result"]["resources"]);

            var prompts = JObject.Parse(await server.HandleJsonAsync("{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"prompts/list\"}"));
            Assert.Empty((JArray)prompts["result"]["prompts"]);
        }

        [Fact]
        public async Task ToolsList_ReturnsRegisteredSchemas()
        {
            McpServer server = CreateServer();
            var resp = JObject.Parse(await server.HandleJsonAsync("{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"tools/list\"}"));
            var tools = (JArray)resp["result"]["tools"];

            Assert.Equal(2, tools.Count);
            Assert.Equal("echo_ok", (string)tools[0]["name"]);
            Assert.NotNull(tools[0]["inputSchema"]);
        }

        [Fact]
        public async Task ToolsCall_Ok_ReturnsTextContentAndStructuredContent()
        {
            McpServer server = CreateServer();
            var resp = JObject.Parse(await server.HandleJsonAsync(
                "{\"jsonrpc\":\"2.0\",\"id\":6,\"method\":\"tools/call\",\"params\":{\"name\":\"echo_ok\",\"arguments\":{\"text\":\"hello\"}}}",
                clientHint: "unit-test"));

            var result = (JObject)resp["result"];
            Assert.False((bool)result["isError"]);

            var structured = (JObject)result["structuredContent"];
            Assert.True((bool)structured["ok"]);
            Assert.Equal("Echoed", (string)structured["summary"]);
            Assert.Equal("hello", (string)structured["data"]["echoed"]);
            Assert.Equal("unit-test", (string)structured["data"]["client"]);
            Assert.Single((JArray)structured["warnings"]);

            var content = (JArray)result["content"];
            Assert.Single(content);
            Assert.Equal("text", (string)content[0]["type"]);
            var parsedText = JObject.Parse((string)content[0]["text"]);
            Assert.True((bool)parsedText["ok"]);
        }

        [Fact]
        public async Task ToolsCall_Error_ReturnsIsErrorTrueWithFix()
        {
            McpServer server = CreateServer();
            var resp = JObject.Parse(await server.HandleJsonAsync(
                "{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"tools/call\",\"params\":{\"name\":\"always_fail\",\"arguments\":{}}}"));

            var result = (JObject)resp["result"];
            Assert.True((bool)result["isError"]);

            var structured = (JObject)result["structuredContent"];
            Assert.False((bool)structured["ok"]);
            Assert.Equal("ELEMENT_NOT_FOUND", (string)structured["code"]);
            Assert.Contains("999", (string)structured["message"]);
            Assert.Contains("find_elements", (string)structured["fix"]);
        }

        [Fact]
        public async Task UnknownMethod_ReturnsMinus32601()
        {
            McpServer server = CreateServer();
            var resp = JObject.Parse(await server.HandleJsonAsync("{\"jsonrpc\":\"2.0\",\"id\":8,\"method\":\"bogus/method\"}"));
            Assert.Equal(-32601, (int)resp["error"]["code"]);
        }

        [Theory]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":9,\"method\":\"tools/call\"}")]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":10,\"method\":\"tools/call\",\"params\":{}}")]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":11,\"method\":\"tools/call\",\"params\":{\"name\":\"echo_ok\",\"arguments\":\"not-an-object\"}}")]
        public async Task BadParams_ReturnsMinus32602(string json)
        {
            McpServer server = CreateServer();
            var resp = JObject.Parse(await server.HandleJsonAsync(json));
            Assert.Equal(-32602, (int)resp["error"]["code"]);
        }

        [Fact]
        public async Task MalformedJson_ReturnsMinus32700()
        {
            McpServer server = CreateServer();
            var resp = JObject.Parse(await server.HandleJsonAsync("{not json"));
            Assert.Equal(-32700, (int)resp["error"]["code"]);
        }
    }
}
