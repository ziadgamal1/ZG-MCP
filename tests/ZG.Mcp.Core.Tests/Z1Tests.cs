using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;
using ZG.Mcp.Core;

namespace ZG.Mcp.Core.Tests
{
    public class Z1Tests
    {
        private static readonly HashSet<string> ValidJsonSchemaTypes =
            new HashSet<string>(StringComparer.Ordinal) { "string", "integer", "number", "boolean", "array", "object" };

        [Fact]
        public void AllZ1ToolSchemas_AreValidAndFollowAgentFriendlinessRules()
        {
            Assert.Equal(9, Z1ToolSchemas.All.Count);

            var readOnlyNames = new HashSet<string> { "list_views", "open_view", "view_capture" };
            var writeNames = new HashSet<string>
            {
                "create_view", "set_view_range", "crop_view",
                "set_view_properties", "apply_view_template", "isolate_elements"
            };

            foreach (ToolSchemaSpec spec in Z1ToolSchemas.All)
            {
                Assert.False(string.IsNullOrWhiteSpace(spec.Name));
                Assert.Contains("Example:", spec.Description);

                JObject schema = spec.InputSchema;
                Assert.Equal("object", (string)schema["type"]);
                Assert.False((bool)schema["additionalProperties"]);

                var props = schema["properties"] as JObject;
                Assert.NotNull(props);
                Assert.NotEmpty(props.Properties());

                foreach (JProperty p in props.Properties())
                {
                    var propObj = p.Value as JObject;
                    Assert.NotNull(propObj);
                    string pType = (string)propObj["type"];
                    Assert.Contains(pType, ValidJsonSchemaTypes);
                    Assert.False(string.IsNullOrWhiteSpace((string)propObj["description"]),
                        $"Tool '{spec.Name}' property '{p.Name}' must have a description.");
                }

                if (schema["required"] is JArray reqArr)
                {
                    foreach (JToken r in reqArr)
                    {
                        Assert.True(props.ContainsKey((string)r),
                            $"Tool '{spec.Name}' required property '{r}' missing from properties.");
                    }
                }

                if (readOnlyNames.Contains(spec.Name))
                {
                    Assert.Equal(PermissionProfile.ReadOnly, spec.RequiredPermission);
                }
                else
                {
                    Assert.Contains(spec.Name, writeNames);
                    Assert.Equal(PermissionProfile.Document, spec.RequiredPermission);
                    Assert.True(props.ContainsKey("dry_run"), $"Write tool '{spec.Name}' must have a dry_run property.");
                    Assert.Equal("boolean", (string)props["dry_run"]["type"]);
                }
            }
        }

        [Fact]
        public async Task ImageToolResult_ReturnsTextAndImageBlocks_AndCapOnlyTrimsText()
        {
            string fakePngBase64 = Convert.ToBase64String(new byte[30000]); // ~40 KB base64 (> 16 KB text cap)
            var registry = new ToolRegistry();
            registry.Register(new ToolDefinition(
                "view_capture",
                "Capture view. Example: {}",
                Z1ToolSchemas.ViewCapture.InputSchema,
                PermissionProfile.ReadOnly,
                (_, __) => Task.FromResult(ToolResult.OkWithImage(
                    "Captured Level 1",
                    new { viewName = "Level 1", widthPx = 1280, bigList = Enumerable.Range(0, 400).Select(i => new string('a', 60)).ToList() },
                    fakePngBase64,
                    "image/png"))));

            var server = new McpServer(registry, () => PermissionProfile.ReadOnly);
            var resp = JObject.Parse(await server.HandleJsonAsync(
                "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"view_capture\",\"arguments\":{}}}"));

            var result = (JObject)resp["result"];
            Assert.False((bool)result["isError"]);

            var content = (JArray)result["content"];
            Assert.Equal(2, content.Count);

            // Text block is capped at 16 KB
            Assert.Equal("text", (string)content[0]["type"]);
            int textBytes = Encoding.UTF8.GetByteCount((string)content[0]["text"]);
            Assert.True(textBytes <= ResultSizer.DefaultMaxBytes, $"Text payload {textBytes} exceeded 16 KB cap.");

            // Image block is preserved untouched
            Assert.Equal("image", (string)content[1]["type"]);
            Assert.Equal("image/png", (string)content[1]["mimeType"]);
            Assert.Equal(fakePngBase64, (string)content[1]["data"]);
        }

        [Fact]
        public async Task Resources_ListAndRead_WorkAndReturnErrorsOnBadOrMissingUri()
        {
            var registry = new ToolRegistry();
            var resources = new ResourceRegistry();
            resources.Register(new ResourceDefinition(
                "revit://model/summary",
                "Model Summary",
                "Active model summary JSON.",
                "application/json",
                _ => Task.FromResult(new ResourceContentResult("revit://model/summary", "application/json", "{\"ok\":true}"))));
            resources.Register(new ResourceDefinition(
                "revit://view/active",
                "Active View",
                "Active view snapshot.",
                "application/json",
                _ => Task.FromResult(new ResourceContentResult("revit://view/active", "application/json", "{\"name\":\"Level 1\"}"))));
            resources.Register(new ResourceDefinition(
                "revit://standards",
                "Standards",
                "Office BIM standards.",
                "text/plain",
                _ => Task.FromResult(new ResourceContentResult("revit://standards", "text/plain", "ISO 19650 standard file arrives in Z5"))));

            var server = new McpServer(registry, () => PermissionProfile.ReadOnly, resources: resources);

            // resources/list
            var listResp = JObject.Parse(await server.HandleJsonAsync("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"resources/list\"}"));
            var listed = (JArray)listResp["result"]["resources"];
            Assert.Equal(3, listed.Count);
            Assert.Equal("revit://model/summary", (string)listed[0]["uri"]);
            Assert.Equal("revit://view/active", (string)listed[1]["uri"]);
            Assert.Equal("revit://standards", (string)listed[2]["uri"]);

            // resources/read valid
            var readStd = JObject.Parse(await server.HandleJsonAsync(
                "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"resources/read\",\"params\":{\"uri\":\"revit://standards\"}}"));
            var contents = (JArray)readStd["result"]["contents"];
            Assert.Single(contents);
            Assert.Equal("revit://standards", (string)contents[0]["uri"]);
            Assert.Equal("text/plain", (string)contents[0]["mimeType"]);
            Assert.Equal("ISO 19650 standard file arrives in Z5", (string)contents[0]["text"]);

            // resources/read unknown -> -32002
            var readUnknown = JObject.Parse(await server.HandleJsonAsync(
                "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"resources/read\",\"params\":{\"uri\":\"revit://nope\"}}"));
            Assert.Equal(-32002, (int)readUnknown["error"]["code"]);

            // resources/read missing uri -> -32602
            var readBad = JObject.Parse(await server.HandleJsonAsync(
                "{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"resources/read\",\"params\":{}}"));
            Assert.Equal(-32602, (int)readBad["error"]["code"]);
        }

        [Fact]
        public void ViewMath_SectionBoxFromTwoPoints_ProducesRightHandedOrthonormalBasis()
        {
            // East-west cut line from (0,0,0) to (10000,0,0)
            bool ok = ViewMath.TryComputeSectionBoxFromTwoPoints(
                new Vec3Mm(0, 0, 0),
                new Vec3Mm(10000, 0, 0),
                depthMm: 2500,
                heightMm: 4000,
                bottomOffsetMm: -500,
                horizontalPaddingMm: 500,
                out SectionBoxSpecMm spec,
                out string err);

            Assert.True(ok, err);
            Assert.Equal(5000, spec.OriginMm.X, 6);
            Assert.Equal(0, spec.OriginMm.Y, 6);
            Assert.Equal(0, spec.OriginMm.Z, 6);

            // BasisX = (1,0,0), BasisY = (0,0,1), BasisZ = BasisX x BasisY = (0,-1,0)
            Assert.Equal(1.0, spec.BasisX.X, 6);
            Assert.Equal(0.0, spec.BasisX.Y, 6);
            Assert.Equal(1.0, spec.BasisY.Z, 6);
            Assert.Equal(0.0, spec.BasisZ.X, 6);
            Assert.Equal(-1.0, spec.BasisZ.Y, 6);

            // Half-width = 5000 + 500 = 5500; Y = [-500, 3500]; Z = [-2500, 0]
            Assert.Equal(-5500, spec.LocalMinMm.X, 6);
            Assert.Equal(5500, spec.LocalMaxMm.X, 6);
            Assert.Equal(-500, spec.LocalMinMm.Y, 6);
            Assert.Equal(3500, spec.LocalMaxMm.Y, 6);
            Assert.Equal(-2500, spec.LocalMinMm.Z, 6);
            Assert.Equal(0, spec.LocalMaxMm.Z, 6);
        }

        [Fact]
        public void ViewMath_SectionBoxFromDiagonalAndInvalidInputs()
        {
            // 3-4-5 triangle (length 5000 mm)
            bool ok = ViewMath.TryComputeSectionBoxFromTwoPoints(
                new Vec3Mm(0, 0, 1000),
                new Vec3Mm(3000, 4000, 1000),
                depthMm: 2000,
                heightMm: 3000,
                bottomOffsetMm: 0,
                horizontalPaddingMm: 250,
                out SectionBoxSpecMm spec,
                out _);

            Assert.True(ok);
            // Orthonormality check
            double dotXY = spec.BasisX.X * spec.BasisY.X + spec.BasisX.Y * spec.BasisY.Y + spec.BasisX.Z * spec.BasisY.Z;
            double dotXZ = spec.BasisX.X * spec.BasisZ.X + spec.BasisX.Y * spec.BasisZ.Y + spec.BasisX.Z * spec.BasisZ.Z;
            double lenZ = Math.Sqrt(spec.BasisZ.X * spec.BasisZ.X + spec.BasisZ.Y * spec.BasisZ.Y + spec.BasisZ.Z * spec.BasisZ.Z);
            Assert.Equal(0.0, dotXY, 6);
            Assert.Equal(0.0, dotXZ, 6);
            Assert.Equal(1.0, lenZ, 6);
            Assert.Equal(2750, spec.LocalMaxMm.X, 6);

            // Coincident XY points rejected
            Assert.False(ViewMath.TryComputeSectionBoxFromTwoPoints(
                new Vec3Mm(100, 100, 0), new Vec3Mm(100, 100, 3000), 2000, 3000, 0, 0, out _, out _));

            // Negative depth rejected
            Assert.False(ViewMath.TryComputeSectionBoxFromTwoPoints(
                new Vec3Mm(0, 0, 0), new Vec3Mm(5000, 0, 0), -10, 3000, 0, 0, out _, out _));
        }

        [Theory]
        [InlineData("north")]
        [InlineData("south")]
        [InlineData("east")]
        [InlineData("west")]
        public void ViewMath_SectionBoxFromBbox_AllDirectionsValid(string direction)
        {
            var bbox = new BboxMm(new Vec3Mm(1000, 2000, 0), new Vec3Mm(6000, 5000, 3200));
            bool ok = ViewMath.TryComputeSectionBoxFromBbox(bbox, paddingMm: 500, direction: direction, out SectionBoxSpecMm spec, out string err);

            Assert.True(ok, err);
            Assert.True(spec.LocalMaxMm.X > spec.LocalMinMm.X);
            Assert.True(spec.LocalMaxMm.Y > spec.LocalMinMm.Y);
            Assert.Equal(0.0, spec.LocalMaxMm.Z, 6);
            Assert.True(spec.LocalMinMm.Z < 0);
        }

        [Fact]
        public void ViewMath_CropBboxUnionAndPadding()
        {
            var b1 = new BboxMm(new Vec3Mm(0, 0, 0), new Vec3Mm(2000, 1000, 3000));
            var b2 = new BboxMm(new Vec3Mm(1500, -500, 500), new Vec3Mm(4000, 3000, 3500));

            bool ok = ViewMath.TryUnionBboxes(new[] { b1, b2 }, paddingMm: 500, out BboxMm combined, out string err);
            Assert.True(ok, err);
            Assert.Equal(-500, combined.Min.X, 6);
            Assert.Equal(-1000, combined.Min.Y, 6);
            Assert.Equal(-500, combined.Min.Z, 6);
            Assert.Equal(4500, combined.Max.X, 6);
            Assert.Equal(3500, combined.Max.Y, 6);
            Assert.Equal(4000, combined.Max.Z, 6);

            Assert.False(ViewMath.TryUnionBboxes(Array.Empty<BboxMm>(), 500, out _, out _));
            Assert.False(ViewMath.TryUnionBboxes(new[] { b1 }, -10, out _, out _));
        }

        [Fact]
        public void UniqueNameHelper_HandlesCollisionsAndSuggestions()
        {
            var existing = new[] { "Level 1", "Level 1 (2)", "Section A" };

            // No collision
            var r0 = UniqueNameHelper.Resolve("Level 2", existing, uniqueName: false);
            Assert.True(r0.Ok);
            Assert.False(r0.Collided);
            Assert.Equal("Level 2", r0.ResolvedName);

            // Case-insensitive collision, uniqueName: false -> error + suggested next suffix
            var r1 = UniqueNameHelper.Resolve("level 1", existing, uniqueName: false);
            Assert.False(r1.Ok);
            Assert.True(r1.Collided);
            Assert.Equal("level 1 (3)", r1.SuggestedName);

            // Collision with uniqueName: true -> auto-resolved
            var r2 = UniqueNameHelper.Resolve("Section A", existing, uniqueName: true);
            Assert.True(r2.Ok);
            Assert.True(r2.Collided);
            Assert.Equal("Section A (2)", r2.ResolvedName);
        }
    }
}
