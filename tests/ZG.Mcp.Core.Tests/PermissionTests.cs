using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;
using ZG.Mcp.Core;

namespace ZG.Mcp.Core.Tests
{
    public class PermissionTests
    {
        [Theory]
        [InlineData(PermissionProfile.ReadOnly, PermissionProfile.ReadOnly, true)]
        [InlineData(PermissionProfile.ReadOnly, PermissionProfile.Document, false)]
        [InlineData(PermissionProfile.ReadOnly, PermissionProfile.Model, false)]
        [InlineData(PermissionProfile.ReadOnly, PermissionProfile.Full, false)]
        [InlineData(PermissionProfile.Document, PermissionProfile.ReadOnly, true)]
        [InlineData(PermissionProfile.Document, PermissionProfile.Document, true)]
        [InlineData(PermissionProfile.Document, PermissionProfile.Model, false)]
        [InlineData(PermissionProfile.Model, PermissionProfile.Model, true)]
        [InlineData(PermissionProfile.Model, PermissionProfile.Full, false)]
        [InlineData(PermissionProfile.Full, PermissionProfile.Full, true)]
        public void PermissionHierarchy_Enforced(PermissionProfile active, PermissionProfile required, bool expected)
        {
            Assert.Equal(expected, PermissionProfiles.IsAllowed(active, required));
        }

        [Fact]
        public async Task Server_BlocksToolAboveActivePermission()
        {
            PermissionProfile current = PermissionProfile.ReadOnly;
            var registry = new ToolRegistry();
            registry.Register(new ToolDefinition(
                "create_walls",
                "Create walls. Example: {}",
                new JObject { ["type"] = "object", ["properties"] = new JObject() },
                PermissionProfile.Model,
                (_, __) => Task.FromResult(ToolResult.Ok("Created"))));

            var server = new McpServer(registry, () => current);

            // Denied at ReadOnly
            var denied = JObject.Parse(await server.HandleJsonAsync(
                "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"create_walls\",\"arguments\":{}}}"));
            Assert.True((bool)denied["result"]["isError"]);
            Assert.Equal("PERMISSION_DENIED", (string)denied["result"]["structuredContent"]["code"]);

            // Allowed after human switches profile to Model
            current = PermissionProfile.Model;
            var allowed = JObject.Parse(await server.HandleJsonAsync(
                "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"create_walls\",\"arguments\":{}}}"));
            Assert.False((bool)allowed["result"]["isError"]);
            Assert.True((bool)allowed["result"]["structuredContent"]["ok"]);
        }
    }
}
