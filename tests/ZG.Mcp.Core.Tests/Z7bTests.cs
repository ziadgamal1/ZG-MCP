using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;
using ZG.Mcp.Core;

namespace ZG.Mcp.Core.Tests
{
    public class Z7bTests
    {
        // =====================================================================
        // 1. Argument validation, aliases, and notification rejection
        // =====================================================================

        private static McpServer CreateServerWithTestTools(
            Action<string, JObject> onInvoke,
            AuditJournal journal = null,
            Action<AuditEntry> onCallCompleted = null)
        {
            var registry = new ToolRegistry();

            registry.Register(new ToolDefinition(
                Z2ToolSchemas.CreateWalls.Name,
                Z2ToolSchemas.CreateWalls.Description,
                Z2ToolSchemas.CreateWalls.InputSchema,
                Z2ToolSchemas.CreateWalls.RequiredPermission,
                (args, ctx) =>
                {
                    onInvoke("create_walls", args);
                    return Task.FromResult(ToolResult.Ok("built walls", args));
                }));

            registry.Register(new ToolDefinition(
                Z2ToolSchemas.DeleteElements.Name,
                Z2ToolSchemas.DeleteElements.Description,
                Z2ToolSchemas.DeleteElements.InputSchema,
                Z2ToolSchemas.DeleteElements.RequiredPermission,
                (args, ctx) =>
                {
                    onInvoke("delete_elements", args);
                    return Task.FromResult(ToolResult.Ok("deleted", args));
                }));

            registry.Register(new ToolDefinition(
                Z2ToolSchemas.SetParameters.Name,
                Z2ToolSchemas.SetParameters.Description,
                Z2ToolSchemas.SetParameters.InputSchema,
                Z2ToolSchemas.SetParameters.RequiredPermission,
                (args, ctx) =>
                {
                    onInvoke("set_parameters", args);
                    return Task.FromResult(ToolResult.Ok("set", args));
                }));

            registry.Register(new ToolDefinition(
                "revit_status",
                "Status tool without dry_run or elementIds.",
                new JObject
                {
                    ["type"] = "object",
                    ["properties"] = new JObject(),
                    ["additionalProperties"] = false
                },
                PermissionProfile.ReadOnly,
                (args, ctx) =>
                {
                    onInvoke("revit_status", args);
                    return Task.FromResult(ToolResult.Ok("ok"));
                }));

            return new McpServer(
                registry,
                () => PermissionProfile.Full,
                journal: journal,
                onCallCompleted: onCallCompleted);
        }

        [Fact]
        public async Task UnknownTopLevelArgument_ReturnsInvalidParamsWithClosestAndValidList_AndNeverRunsHandler()
        {
            bool ran = false;
            McpServer server = CreateServerWithTestTools((_, __) => ran = true);

            var req = new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 1,
                ["method"] = "tools/call",
                ["params"] = new JObject
                {
                    ["name"] = "create_walls",
                    ["arguments"] = new JObject
                    {
                        ["pointsMm"] = new JArray { new JArray(0, 0, 0), new JArray(5000, 0, 0) },
                        ["hightMm"] = 3000
                    }
                }
            };

            JObject resp = await server.HandleRequestObjectAsync(req);
            Assert.False(ran);
            JObject payload = (JObject)resp["result"]["structuredContent"];
            Assert.False((bool)payload["ok"]);
            Assert.Equal("INVALID_PARAMS", (string)payload["code"]);
            string combined = (string)payload["message"] + " " + (string)payload["fix"];
            Assert.Contains("hightMm", combined);
            Assert.Contains("heightMm", combined);
            Assert.Contains("pointsMm", combined);
        }

        [Fact]
        public async Task MissingRequiredArgument_ReturnsInvalidParams_AndNeverRunsHandler()
        {
            bool ran = false;
            McpServer server = CreateServerWithTestTools((_, __) => ran = true);

            var req = new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 2,
                ["method"] = "tools/call",
                ["params"] = new JObject
                {
                    ["name"] = "create_walls",
                    ["arguments"] = new JObject { ["heightMm"] = 3000 }
                }
            };

            JObject resp = await server.HandleRequestObjectAsync(req);
            Assert.False(ran);
            JObject payload = (JObject)resp["result"]["structuredContent"];
            Assert.False((bool)payload["ok"]);
            Assert.Equal("INVALID_PARAMS", (string)payload["code"]);
            Assert.Contains("pointsMm", (string)payload["message"]);
        }

        [Fact]
        public async Task WrongJsonTypeAndInvalidEnum_ReturnsInvalidParams_AndNeverRunsHandler()
        {
            bool ran = false;
            McpServer server = CreateServerWithTestTools((_, __) => ran = true);

            // Wrong type: heightMm as string
            JObject respType = await server.HandleRequestObjectAsync(new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 3,
                ["method"] = "tools/call",
                ["params"] = new JObject
                {
                    ["name"] = "create_walls",
                    ["arguments"] = new JObject
                    {
                        ["pointsMm"] = new JArray { new JArray(0, 0, 0), new JArray(5000, 0, 0) },
                        ["heightMm"] = "tall"
                    }
                }
            });
            Assert.False(ran);
            JObject pType = (JObject)respType["result"]["structuredContent"];
            Assert.Equal("INVALID_PARAMS", (string)pType["code"]);
            Assert.Contains("heightMm", (string)pType["message"]);

            // Invalid enum: locationLine typo
            JObject respEnum = await server.HandleRequestObjectAsync(new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 4,
                ["method"] = "tools/call",
                ["params"] = new JObject
                {
                    ["name"] = "create_walls",
                    ["arguments"] = new JObject
                    {
                        ["pointsMm"] = new JArray { new JArray(0, 0, 0), new JArray(5000, 0, 0) },
                        ["locationLine"] = "wall_center"
                    }
                }
            });
            Assert.False(ran);
            JObject pEnum = (JObject)respEnum["result"]["structuredContent"];
            Assert.Equal("INVALID_PARAMS", (string)pEnum["code"]);
            string enumMsg = (string)pEnum["message"] + " " + (string)pEnum["fix"];
            Assert.Contains("locationLine", enumMsg);
            Assert.Contains("wall_centerline", enumMsg);
            Assert.Contains("finish_exterior", enumMsg);
        }

        [Fact]
        public async Task NestedObjectAndArrayItems_AreValidated()
        {
            bool ran = false;
            McpServer server = CreateServerWithTestTools((_, __) => ran = true);

            // Unknown nested field in set_parameters.updates[0]
            JObject respUnknown = await server.HandleRequestObjectAsync(new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 5,
                ["method"] = "tools/call",
                ["params"] = new JObject
                {
                    ["name"] = "set_parameters",
                    ["arguments"] = new JObject
                    {
                        ["updates"] = new JArray
                        {
                            new JObject { ["id"] = 10, ["name"] = "Comments", ["value"] = "ok", ["val"] = "extra" }
                        }
                    }
                }
            });
            Assert.False(ran);
            Assert.Equal("INVALID_PARAMS", (string)respUnknown["result"]["structuredContent"]["code"]);
            Assert.Contains("val", (string)respUnknown["result"]["structuredContent"]["message"]);

            // Wrong nested array item length (Point3 requires 3 numbers)
            JObject respPoint = await server.HandleRequestObjectAsync(new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 6,
                ["method"] = "tools/call",
                ["params"] = new JObject
                {
                    ["name"] = "create_walls",
                    ["arguments"] = new JObject
                    {
                        ["pointsMm"] = new JArray { new JArray(0, 0), new JArray(5000, 0, 0) }
                    }
                }
            });
            Assert.False(ran);
            Assert.Equal("INVALID_PARAMS", (string)respPoint["result"]["structuredContent"]["code"]);

            // Non-integer float for integer array item
            JObject respFrac = await server.HandleRequestObjectAsync(new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 7,
                ["method"] = "tools/call",
                ["params"] = new JObject
                {
                    ["name"] = "delete_elements",
                    ["arguments"] = new JObject
                    {
                        ["elementIds"] = new JArray(101, 5.5)
                    }
                }
            });
            Assert.False(ran);
            Assert.Equal("INVALID_PARAMS", (string)respFrac["result"]["structuredContent"]["code"]);
        }

        [Fact]
        public async Task Aliases_NormalizedOnlyWhenTargetInSchema_AndConflictingValuesRejected()
        {
            JObject captured = null;
            McpServer server = CreateServerWithTestTools((_, a) => captured = a);

            // dryRun -> dry_run on create_walls
            JObject okDry = await server.HandleRequestObjectAsync(new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 10,
                ["method"] = "tools/call",
                ["params"] = new JObject
                {
                    ["name"] = "create_walls",
                    ["arguments"] = new JObject
                    {
                        ["pointsMm"] = new JArray { new JArray(0, 0, 0), new JArray(5000, 0, 0) },
                        ["dryRun"] = true
                    }
                }
            });
            Assert.True((bool)okDry["result"]["structuredContent"]["ok"]);
            Assert.True((bool)captured["dry_run"]);
            Assert.Null(captured["dryRun"]);

            // ids -> elementIds on delete_elements
            captured = null;
            JObject okIds = await server.HandleRequestObjectAsync(new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 11,
                ["method"] = "tools/call",
                ["params"] = new JObject
                {
                    ["name"] = "delete_elements",
                    ["arguments"] = new JObject { ["ids"] = new JArray(101, 102) }
                }
            });
            Assert.True((bool)okIds["result"]["structuredContent"]["ok"]);
            Assert.Equal(2, ((JArray)captured["elementIds"]).Count);
            Assert.Null(captured["ids"]);

            // Both spellings with SAME value -> OK
            captured = null;
            JObject okSame = await server.HandleRequestObjectAsync(new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 12,
                ["method"] = "tools/call",
                ["params"] = new JObject
                {
                    ["name"] = "create_walls",
                    ["arguments"] = new JObject
                    {
                        ["pointsMm"] = new JArray { new JArray(0, 0, 0), new JArray(5000, 0, 0) },
                        ["dryRun"] = true,
                        ["dry_run"] = true
                    }
                }
            });
            Assert.True((bool)okSame["result"]["structuredContent"]["ok"]);
            Assert.True((bool)captured["dry_run"]);

            // Both spellings with DIFFERENT values -> INVALID_PARAMS
            captured = null;
            JObject errDiff = await server.HandleRequestObjectAsync(new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 13,
                ["method"] = "tools/call",
                ["params"] = new JObject
                {
                    ["name"] = "create_walls",
                    ["arguments"] = new JObject
                    {
                        ["pointsMm"] = new JArray { new JArray(0, 0, 0), new JArray(5000, 0, 0) },
                        ["dryRun"] = true,
                        ["dry_run"] = false
                    }
                }
            });
            Assert.Null(captured);
            Assert.Equal("INVALID_PARAMS", (string)errDiff["result"]["structuredContent"]["code"]);

            // dryRun on revit_status (schema has no dry_run) -> rejected!
            captured = null;
            JObject errNoTarget = await server.HandleRequestObjectAsync(new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 14,
                ["method"] = "tools/call",
                ["params"] = new JObject
                {
                    ["name"] = "revit_status",
                    ["arguments"] = new JObject { ["dryRun"] = true }
                }
            });
            Assert.Null(captured);
            Assert.Equal("INVALID_PARAMS", (string)errNoTarget["result"]["structuredContent"]["code"]);

            // ids on create_walls (schema has no elementIds) -> rejected!
            captured = null;
            JObject errIdsNoTarget = await server.HandleRequestObjectAsync(new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 15,
                ["method"] = "tools/call",
                ["params"] = new JObject
                {
                    ["name"] = "create_walls",
                    ["arguments"] = new JObject
                    {
                        ["pointsMm"] = new JArray { new JArray(0, 0, 0), new JArray(5000, 0, 0) },
                        ["ids"] = new JArray(1)
                    }
                }
            });
            Assert.Null(captured);
            Assert.Equal("INVALID_PARAMS", (string)errIdsNoTarget["result"]["structuredContent"]["code"]);
        }

        [Fact]
        public async Task WholeFloatForInteger_AndNullForOptional_AreAccepted()
        {
            JObject captured = null;
            McpServer server = CreateServerWithTestTools((_, a) => captured = a);

            // 5.0 accepted as integer, null accepted as omitted for optional 'document'
            JObject resp = await server.HandleRequestObjectAsync(new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 20,
                ["method"] = "tools/call",
                ["params"] = new JObject
                {
                    ["name"] = "delete_elements",
                    ["arguments"] = new JObject
                    {
                        ["document"] = JValue.CreateNull(),
                        ["elementIds"] = new JArray(5.0, 102.0)
                    }
                }
            });

            Assert.True((bool)resp["result"]["structuredContent"]["ok"]);
            Assert.Null(captured["document"]);
            Assert.Equal(5L, ((JArray)captured["elementIds"])[0].Value<long>());

            // null for REQUIRED field -> INVALID_PARAMS
            captured = null;
            JObject respReqNull = await server.HandleRequestObjectAsync(new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 21,
                ["method"] = "tools/call",
                ["params"] = new JObject
                {
                    ["name"] = "delete_elements",
                    ["arguments"] = new JObject
                    {
                        ["elementIds"] = JValue.CreateNull()
                    }
                }
            });
            Assert.Null(captured);
            Assert.Equal("INVALID_PARAMS", (string)respReqNull["result"]["structuredContent"]["code"]);
        }

        [Fact]
        public async Task ToolsCallWithoutId_NeverExecutesAndIsJournaledAsRejected()
        {
            bool ran = false;
            var entries = new List<AuditEntry>();
            string tempLog = Path.Combine(Path.GetTempPath(), "zg-mcp-z7b-journal-" + Guid.NewGuid().ToString("N") + ".jsonl");

            try
            {
                var journal = new AuditJournal(tempLog);
                McpServer server = CreateServerWithTestTools(
                    (_, __) => ran = true,
                    journal: journal,
                    onCallCompleted: e => entries.Add(e));

                // Notification (no "id" field)
                JObject resp = await server.HandleRequestObjectAsync(new JObject
                {
                    ["jsonrpc"] = "2.0",
                    ["method"] = "tools/call",
                    ["params"] = new JObject
                    {
                        ["name"] = "delete_elements",
                        ["arguments"] = new JObject { ["elementIds"] = new JArray(101), ["dry_run"] = false }
                    }
                });

                Assert.Null(resp);
                Assert.False(ran);
                Assert.Single(entries);
                Assert.False(entries[0].Ok);
                Assert.Equal("delete_elements", entries[0].Tool);
                Assert.False(string.IsNullOrWhiteSpace(entries[0].Code));
                Assert.True(File.Exists(tempLog));
                string logText = File.ReadAllText(tempLog);
                Assert.Contains("delete_elements", logText);
                Assert.Contains("\"ok\":false", logText);
            }
            finally
            {
                if (File.Exists(tempLog)) File.Delete(tempLog);
            }
        }

        [Fact]
        public void AllRegisteredToolSchemas_DeclareEveryArgumentReadByHandlers()
        {
            // Collect every registered schema: Z1..Z6a shared specs + Z0 inline schemas.
            var schemasByTool = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (ToolSchemaSpec spec in Z1ToolSchemas.All
                .Concat(Z2ToolSchemas.All)
                .Concat(Z3ToolSchemas.All)
                .Concat(Z4ToolSchemas.All)
                .Concat(Z6aToolSchemas.All))
            {
                var props = new HashSet<string>(StringComparer.Ordinal);
                if (spec.InputSchema["properties"] is JObject pObj)
                {
                    foreach (JProperty p in pObj.Properties())
                        props.Add(p.Name);
                }
                schemasByTool[spec.Name] = props;
            }

            // Parse Z0Tools.cs inline schemas + all Z*Tools.cs handler -> tool mappings and args?["..."] reads.
            string toolsDir = Path.Combine(FindRevitSourceDir(), "Tools");
            string z0Path = Path.Combine(toolsDir, "Z0Tools.cs");
            string z0Src = File.ReadAllText(z0Path);

            // Extract Z0 inline tool schemas from Build* methods using balanced brace scanning.
            foreach (var z0Method in ExtractMethods(z0Src))
            {
                Match nameMatch = Regex.Match(z0Method.Body, @"name:\s*""([^""]+)""");
                if (!nameMatch.Success) continue;
                string toolName = nameMatch.Groups[1].Value;
                var props = new HashSet<string>(StringComparer.Ordinal);
                Match propsHeader = Regex.Match(z0Method.Body, @"\[\""properties\""\]\s*=\s*new\s+JObject\s*\{");
                if (propsHeader.Success)
                {
                    int openBrace = propsHeader.Index + propsHeader.Length - 1;
                    string block = ExtractBalancedBraces(z0Method.Body, openBrace);
                    // Walk depth 1 keys inside properties { ["key"] = ... }
                    int depth = 0;
                    for (int i = 0; i < block.Length; i++)
                    {
                        char c = block[i];
                        if (c == '{') { depth++; continue; }
                        if (c == '}') { depth--; continue; }
                        if (depth == 1 && c == '[' && i + 1 < block.Length && block[i + 1] == '"')
                        {
                            int endQuote = block.IndexOf('"', i + 2);
                            if (endQuote > i + 2 && endQuote + 1 < block.Length && block[endQuote + 1] == ']')
                            {
                                props.Add(block.Substring(i + 2, endQuote - i - 2));
                                i = endQuote + 1;
                            }
                        }
                    }
                }
                schemasByTool[toolName] = props;
            }

            // Map schema field name (e.g. Z2ToolSchemas.CreateWalls) -> tool name
            var specFieldToToolName = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (clsName, specs) in new[]
            {
                ("Z1ToolSchemas", Z1ToolSchemas.All),
                ("Z2ToolSchemas", Z2ToolSchemas.All),
                ("Z3ToolSchemas", Z3ToolSchemas.All),
                ("Z4ToolSchemas", Z4ToolSchemas.All),
                ("Z6aToolSchemas", Z6aToolSchemas.All)
            })
            {
                foreach (ToolSchemaSpec s in specs)
                {
                    string pascal = string.Concat(s.Name.Split('_').Select(w => char.ToUpperInvariant(w[0]) + w.Substring(1)));
                    specFieldToToolName[$"{clsName}.{pascal}"] = s.Name;
                }
            }

            // Read MepHelpers.TryResolveSizeArgs separately since multiple MEP tools call it.
            string mepHelpersSrc = File.ReadAllText(Path.Combine(toolsDir, "MepHelpers.cs"));
            var externalHelperArgs = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var m in ExtractMethods(mepHelpersSrc))
            {
                if (m.Signature.Contains("JObject args"))
                {
                    externalHelperArgs["MepHelpers." + m.Name] = ExtractArgKeys(m.Body);
                }
            }

            var missing = new List<string>();
            int checkedTools = 0;

            foreach (string file in Directory.GetFiles(toolsDir, "Z*.cs"))
            {
                string src = File.ReadAllText(file);
                var methods = ExtractMethods(src);
                var methodByName = methods.GroupBy(m => m.Name).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

                // Find tool -> handler method mappings in this file.
                var toolToHandler = new List<(string ToolName, string HandlerMethod)>();

                // Pattern 1: Z0 inline Build* methods
                foreach (var m in methods)
                {
                    if (m.Name.StartsWith("Build", StringComparison.Ordinal))
                    {
                        Match nm = Regex.Match(m.Body, @"name:\s*""([^""]+)""");
                        if (nm.Success)
                            toolToHandler.Add((nm.Groups[1].Value, m.Name));
                    }
                }

                // Pattern 2: Register(..., Z*ToolSchemas.X, HandleY) or FromSpec(Z*ToolSchemas.X, ... HandleY(...)) (may span multiple lines)
                foreach (Match rm in Regex.Matches(src, @"(Z\w+ToolSchemas\.\w+)[^;]*?(Handle\w+)"))
                {
                    string specRef = rm.Groups[1].Value;
                    string handlerName = rm.Groups[2].Value;
                    if (specFieldToToolName.TryGetValue(specRef, out string toolName))
                    {
                        toolToHandler.Add((toolName, handlerName));
                    }
                }

                foreach (var (toolName, handlerName) in toolToHandler.Distinct())
                {
                    Assert.True(schemasByTool.TryGetValue(toolName, out HashSet<string> declared),
                        $"Schema for tool '{toolName}' was not collected.");

                    checkedTools++;
                    var readKeys = CollectTransitiveArgKeys(handlerName, methodByName, externalHelperArgs, new HashSet<string>(StringComparer.Ordinal));

                    // Special case: MepHelpers.TryResolveSizeArgs(args, allowRect: false, ...) does not accept widthMm/heightMm for round-only tools.
                    if (methodByName.TryGetValue(handlerName, out var hm) &&
                        Regex.IsMatch(hm.Body, @"TryResolveSizeArgs\s*\([^)]*allowRect:\s*false"))
                    {
                        readKeys.Remove("widthMm");
                        readKeys.Remove("heightMm");
                    }

                    foreach (string key in readKeys.OrderBy(k => k, StringComparer.Ordinal))
                    {
                        if (!declared.Contains(key))
                        {
                            missing.Add($"{toolName} ({Path.GetFileName(file)}:{handlerName}) reads args[\"{key}\"] not declared in schema");
                        }
                    }
                }
            }

            Assert.Equal(schemasByTool.Count, checkedTools);
            Assert.True(missing.Count == 0, "Missing schema properties:\n" + string.Join("\n", missing));
        }

        // =====================================================================
        // 2. Strict ElementId list parsing & ParseElementIds deletion guard
        // =====================================================================

        [Fact]
        public void ElementIdParser_FailsOnFirstBadEntryWithIndexValueAndRevitRange()
        {
            // Valid 32-bit list including 5.0
            Assert.True(ElementIdParser.TryParse(
                new JArray(101, 202.0, 303), "elementIds", is64BitIds: false,
                out List<long> valid, out bool provided, out ToolResult err));
            Assert.True(provided);
            Assert.Null(err);
            Assert.Equal(new long[] { 101, 202, 303 }, valid);

            // Absent (null) -> not provided
            Assert.True(ElementIdParser.TryParse(
                null, "elementIds", is64BitIds: false,
                out List<long> absent, out bool absentProvided, out ToolResult absentErr));
            Assert.False(absentProvided);
            Assert.Empty(absent);
            Assert.Null(absentErr);

            // Explicit empty array -> provided == true, empty list
            Assert.True(ElementIdParser.TryParse(
                new JArray(), "elementIds", is64BitIds: false,
                out List<long> empty, out bool emptyProvided, out ToolResult emptyErr));
            Assert.True(emptyProvided);
            Assert.Empty(empty);
            Assert.Null(emptyErr);

            // Overflow on R22-23 (32-bit)
            Assert.False(ElementIdParser.TryParse(
                new JArray(101, 3000000000L, 303), "elementIds", is64BitIds: false,
                out _, out _, out ToolResult overflowErr));
            Assert.Equal("INVALID_ID", overflowErr.Code);
            Assert.Contains("index 1", overflowErr.Message);
            Assert.Contains("3000000000", overflowErr.Message);
            Assert.Contains(int.MaxValue.ToString(), overflowErr.Message);

            // Same value succeeds on R24+ (64-bit)
            Assert.True(ElementIdParser.TryParse(
                new JArray(101, 3000000000L), "elementIds", is64BitIds: true,
                out List<long> valid64, out _, out _));
            Assert.Equal(new long[] { 101, 3000000000L }, valid64);

            // Non-positive or non-integer entry
            Assert.False(ElementIdParser.TryParse(
                new JArray(101, -5), "elementIds", is64BitIds: true,
                out _, out _, out ToolResult negErr));
            Assert.Equal("INVALID_ID", negErr.Code);
            Assert.Contains("index 1", negErr.Message);
            Assert.Contains("-5", negErr.Message);

            Assert.False(ElementIdParser.TryParse(
                new JArray(101, "abc"), "elementIds", is64BitIds: true,
                out _, out _, out ToolResult strErr));
            Assert.Equal("INVALID_ID", strErr.Code);
            Assert.Contains("index 1", strErr.Message);
            Assert.Contains("abc", strErr.Message);
        }

        [Fact]
        public void SourceGuard_OldParseElementIdsDeletedEverywhereInRevitProject()
        {
            string revitSrcDir = FindRevitSourceDir();
            var rx = new Regex(@"\bParseElementIds\s*\(", RegexOptions.Compiled);
            var violations = new List<string>();

            foreach (string file in Directory.GetFiles(revitSrcDir, "*.cs", SearchOption.AllDirectories))
            {
                string content = File.ReadAllText(file);
                if (rx.IsMatch(content))
                    violations.Add(Path.GetRelativePath(revitSrcDir, file));
            }

            Assert.Empty(violations);
        }

        // =====================================================================
        // 3. Document resolution (ambiguity, full path, title beats filename)
        // =====================================================================

        [Fact]
        public void DocumentResolver_DetectsAmbiguity_AcceptsFullPath_AndPrefersExactTitleOverFilename()
        {
            var docs = new[]
            {
                new OpenDocumentInfo(0, "Tower", @"C:\Projects\A\Tower.rvt"),
                new OpenDocumentInfo(1, "Tower", @"C:\Projects\B\Tower.rvt"),
                new OpenDocumentInfo(2, "Annex.rvt", @"C:\Projects\C\OtherName.rvt"),
                new OpenDocumentInfo(3, "Main", @"C:\Projects\D\Annex.rvt")
            };

            // Duplicate title -> AMBIGUOUS_DOCUMENT with both full paths
            Assert.False(DocumentResolver.Resolve(docs, activeIndex: 0, requested: "Tower", out _, out ToolResult ambTitle));
            Assert.Equal("AMBIGUOUS_DOCUMENT", ambTitle.Code);
            Assert.Contains(@"C:\Projects\A\Tower.rvt", ambTitle.Message);
            Assert.Contains(@"C:\Projects\B\Tower.rvt", ambTitle.Message);

            // Duplicate filename -> AMBIGUOUS_DOCUMENT with both full paths
            Assert.False(DocumentResolver.Resolve(docs, activeIndex: 0, requested: "Tower.rvt", out _, out ToolResult ambFile));
            Assert.Equal("AMBIGUOUS_DOCUMENT", ambFile.Code);
            Assert.Contains(@"C:\Projects\A\Tower.rvt", ambFile.Message);
            Assert.Contains(@"C:\Projects\B\Tower.rvt", ambFile.Message);

            // Full path resolves unambiguously (even with forward slashes)
            Assert.True(DocumentResolver.Resolve(docs, activeIndex: 0, requested: @"C:/Projects/B/Tower.rvt", out int idxPath, out ToolResult pathErr));
            Assert.Null(pathErr);
            Assert.Equal(1, idxPath);

            // Exact title match ("Annex.rvt" on doc 2) wins over filename match ("Annex.rvt" on doc 3)
            Assert.True(DocumentResolver.Resolve(docs, activeIndex: 0, requested: "Annex.rvt", out int idxTitleWins, out ToolResult titleErr));
            Assert.Null(titleErr);
            Assert.Equal(2, idxTitleWins);

            // Omitted document -> active document
            Assert.True(DocumentResolver.Resolve(docs, activeIndex: 3, requested: null, out int idxActive, out _));
            Assert.Equal(3, idxActive);

            // Omitted document with no active -> NO_ACTIVE_DOCUMENT
            Assert.False(DocumentResolver.Resolve(docs, activeIndex: null, requested: null, out _, out ToolResult noActive));
            Assert.Equal("NO_ACTIVE_DOCUMENT", noActive.Code);
        }

        // =====================================================================
        // 4. set_parameters atomic by default, optional allowPartial
        // =====================================================================

        [Fact]
        public void SetParameters_AtomicByDefaultAndAllowPartialSchema()
        {
            var props = (JObject)Z2ToolSchemas.SetParameters.InputSchema["properties"];
            Assert.Equal("boolean", (string)props["allowPartial"]?["type"]);

            var succeeded = new JArray { new JObject { ["id"] = 1, ["name"] = "Comments", ["value"] = "ok" } };
            var errors = new JArray { new JObject { ["id"] = 2, ["name"] = "Area", ["code"] = "READ_ONLY", ["message"] = "Parameter 'Area' is read-only." } };

            // Atomic default (allowPartial = false): fails without claiming rollback prematurely;
            // TransactionLifecycle appends confirmed rollback text only after RollBack() returns RolledBack.
            ToolResult atomic = ParameterBatchHelper.BuildResult(2, succeeded, errors, allowPartial: false, warnings: new List<string>());
            Assert.False(atomic.IsOk);
            Assert.DoesNotContain("nothing was changed", atomic.Message + " " + atomic.Fix, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("rolled back", atomic.Message + " " + atomic.Fix, StringComparison.OrdinalIgnoreCase);
            Assert.Single((JArray)atomic.Data["errors"]);
            Assert.Equal(0, (int)atomic.Data["updatedCount"]);

            ToolResult confirmedAtomic = RevitFailureHelper.AppendConfirmedRollbackNote(atomic);
            Assert.Contains("nothing was changed", confirmedAtomic.Fix, StringComparison.OrdinalIgnoreCase);

            // allowPartial = true: commits succeeded updates and reports errors in data.errors + warning
            var warnList = new List<string>();
            ToolResult partial = ParameterBatchHelper.BuildResult(2, succeeded, errors, allowPartial: true, warnings: warnList);
            Assert.True(partial.IsOk);
            Assert.Equal(1, (int)partial.Data["updatedCount"]);
            Assert.Equal(1, (int)partial.Data["errorCount"]);
            Assert.NotEmpty(warnList);
        }

        // =====================================================================
        // 5. size_and_slope run ordering and height calculation
        // =====================================================================

        [Fact]
        public void SlopeRunPlanner_TwoSeparatePipes_KeepOwnStartHeights()
        {
            var pipes = new[]
            {
                new PipeSegmentInput(1, new Vec3Mm(0, 0, 0), new Vec3Mm(4000, 0, 0)),
                new PipeSegmentInput(2, new Vec3Mm(0, 5000, 1000), new Vec3Mm(4000, 5000, 1000))
            };

            Assert.True(SlopeRunPlanner.TryPlan(pipes, slopePermille: 10.0, out List<SlopedPipeUpdate> plan, out ToolResult err));
            Assert.Null(err);
            Assert.Equal(2, plan.Count);

            var p1 = plan.Single(x => x.Id == 1);
            var p2 = plan.Single(x => x.Id == 2);
            Assert.Equal(0.0, p1.NewStartMm.Z, 3);
            Assert.Equal(40.0, p1.NewEndMm.Z, 3);
            Assert.Equal(1000.0, p2.NewStartMm.Z, 3);
            Assert.Equal(1040.0, p2.NewEndMm.Z, 3);
        }

        [Fact]
        public void SlopeRunPlanner_ReversedSecondPipe_ChainsContinuouslyRespectingStartEnd()
        {
            // Pipe 1: (0,0,1000) -> (4000,0,1000)
            // Pipe 2 (drawn backwards): (8000,0,1000) -> (4000,0,1000)
            var pipes = new[]
            {
                new PipeSegmentInput(1, new Vec3Mm(0, 0, 1000), new Vec3Mm(4000, 0, 1000)),
                new PipeSegmentInput(2, new Vec3Mm(8000, 0, 1000), new Vec3Mm(4000, 0, 1000))
            };

            Assert.True(SlopeRunPlanner.TryPlan(pipes, slopePermille: -10.0, out List<SlopedPipeUpdate> plan, out ToolResult err));
            Assert.Null(err);

            var p1 = plan.Single(x => x.Id == 1);
            var p2 = plan.Single(x => x.Id == 2);
            // Pipe 1 flows Start -> End: 1000 -> 960
            Assert.Equal(1000.0, p1.NewStartMm.Z, 3);
            Assert.Equal(960.0, p1.NewEndMm.Z, 3);
            // Pipe 2 meets Pipe 1 at its End (4000,0), so End = 960 and Start (8000,0) = 920
            Assert.Equal(960.0, p2.NewEndMm.Z, 3);
            Assert.Equal(920.0, p2.NewStartMm.Z, 3);
        }

        [Fact]
        public void SlopeRunPlanner_ThreePipeRunOutOfOrderAndThroughRealConnection_ChainsFromFirstOpenEnd()
        {
            // Run: 10 --(coincident 0.5mm)--> 20 --(explicit connector across 100mm elbow)--> 30
            // Passed out of order: [20, 10, 30]; first open end in input order is 10.
            var pipes = new[]
            {
                new PipeSegmentInput(20, new Vec3Mm(4000.5, 0, 2000), new Vec3Mm(7900, 0, 2000),
                    connectedAtEndIds: new long[] { 30 }),
                new PipeSegmentInput(10, new Vec3Mm(0, 0, 2000), new Vec3Mm(4000, 0, 2000)),
                new PipeSegmentInput(30, new Vec3Mm(8000, 0, 2000), new Vec3Mm(8000, 3000, 2000),
                    connectedAtStartIds: new long[] { 20 })
            };

            Assert.True(SlopeRunPlanner.TryPlan(pipes, slopePermille: -10.0, out List<SlopedPipeUpdate> plan, out ToolResult err));
            Assert.Null(err);
            Assert.Equal(new long[] { 10, 20, 30 }, plan.Select(p => p.Id).ToArray());

            Assert.Equal(2000.0, plan[0].NewStartMm.Z, 3);
            Assert.Equal(1960.0, plan[0].NewEndMm.Z, 3);
            // Coincident within 1 mm -> starts at 1960.0, length 3899.5 -> drops 38.995
            Assert.Equal(1960.0, plan[1].NewStartMm.Z, 3);
            Assert.Equal(1921.005, plan[1].NewEndMm.Z, 3);
            // 100 mm fitting gap drops 1.0 -> 1920.005, then 3000 mm run drops 30.0 -> 1890.005
            Assert.Equal(1920.005, plan[2].NewStartMm.Z, 3);
            Assert.Equal(1890.005, plan[2].NewEndMm.Z, 3);
        }

        [Fact]
        public void SlopeRunPlanner_BranchInsideSelection_ReturnsAmbiguousRun()
        {
            // T-junction at (4000, 0, 2000)
            var pipes = new[]
            {
                new PipeSegmentInput(1, new Vec3Mm(0, 0, 2000), new Vec3Mm(4000, 0, 2000)),
                new PipeSegmentInput(2, new Vec3Mm(4000, 0, 2000), new Vec3Mm(8000, 0, 2000)),
                new PipeSegmentInput(3, new Vec3Mm(4000, 0, 2000), new Vec3Mm(4000, 3000, 2000))
            };

            Assert.False(SlopeRunPlanner.TryPlan(pipes, slopePermille: -10.0, out _, out ToolResult err));
            Assert.Equal("AMBIGUOUS_RUN", err.Code);
        }

        [Fact]
        public void SlopeRunPlanner_LoopInsideSelection_ReturnsAmbiguousRun()
        {
            // Closed square loop of 4 pipes
            var pipes = new[]
            {
                new PipeSegmentInput(1, new Vec3Mm(0, 0, 2000), new Vec3Mm(4000, 0, 2000)),
                new PipeSegmentInput(2, new Vec3Mm(4000, 0, 2000), new Vec3Mm(4000, 4000, 2000)),
                new PipeSegmentInput(3, new Vec3Mm(4000, 4000, 2000), new Vec3Mm(0, 4000, 2000)),
                new PipeSegmentInput(4, new Vec3Mm(0, 4000, 2000), new Vec3Mm(0, 0, 2000))
            };

            Assert.False(SlopeRunPlanner.TryPlan(pipes, slopePermille: -10.0, out _, out ToolResult err));
            Assert.Equal("AMBIGUOUS_RUN", err.Code);
        }

        // =====================================================================
        // 6. purge_unused_family_types cascade safety
        // =====================================================================

        [Fact]
        public void PurgeSafetyHelper_AllowsPurgedTypeFamilyAndOwnSubElements_FlagsUnexpectedLiveDeletes()
        {
            var safeDeleted = new[]
            {
                new PurgeDeletedElementInfo(10, isTargetType: true, isTargetFamily: false, isAllowedSubElement: false, label: "Chair: Standard"),
                new PurgeDeletedElementInfo(11, isTargetType: false, isTargetFamily: true, isAllowedSubElement: false, label: "Chair"),
                new PurgeDeletedElementInfo(12, isTargetType: false, isTargetFamily: false, isAllowedSubElement: true, label: "(internal)")
            };
            Assert.Empty(PurgeSafetyHelper.FindUnexpectedDeletions(safeDeleted));

            var unsafeDeleted = new[]
            {
                new PurgeDeletedElementInfo(10, isTargetType: true, isTargetFamily: false, isAllowedSubElement: false, label: "Door Tag: Standard"),
                new PurgeDeletedElementInfo(99, isTargetType: false, isTargetFamily: false, isAllowedSubElement: false, label: "Door Tags: Tag 1")
            };
            List<PurgeDeletedElementInfo> unexpected = PurgeSafetyHelper.FindUnexpectedDeletions(unsafeDeleted);
            Assert.Single(unexpected);
            Assert.Equal(99L, unexpected[0].Id);

            ToolResult err = PurgeSafetyHelper.BuildInUseError(unexpected);
            Assert.False(err.IsOk);
            Assert.Equal("IN_USE", err.Code);
            Assert.Contains("99", err.Message);
            Assert.DoesNotContain("rolled back", err.Message + " " + err.Fix, StringComparison.OrdinalIgnoreCase);
            ToolResult confirmed = RevitFailureHelper.AppendConfirmedRollbackNote(err);
            Assert.Contains("nothing was changed", confirmed.Fix, StringComparison.OrdinalIgnoreCase);
        }

        // =====================================================================
        // 7. Dismissed dialogs appended to failed calls
        // =====================================================================

        [Fact]
        public void AttachDialogWarnings_AppendsToWarningsOnOk_AndToMessageOnError()
        {
            var dialogs = new[] { RevitFailureHelper.FormatDialogWarning("TaskDialog_Missing_Ref", "Reference could not be found.") };

            ToolResult ok = RevitFailureHelper.AttachDialogWarnings(
                ToolResult.Ok("Done", new JObject { ["count"] = 1 }),
                dialogs);
            Assert.True(ok.IsOk);
            Assert.Single(ok.Warnings);
            Assert.Contains("TaskDialog_Missing_Ref", ok.Warnings[0]);

            ToolResult err = RevitFailureHelper.AttachDialogWarnings(
                ToolResult.Error("CREATE_FAILED", "Revit failed to create wall.", "Check parameters.", new JObject { ["id"] = 42 }),
                dialogs);
            Assert.False(err.IsOk);
            Assert.Equal("CREATE_FAILED", err.Code);
            Assert.Contains("Revit failed to create wall.", err.Message);
            Assert.Contains("TaskDialog_Missing_Ref", err.Message);
            Assert.Contains("Reference could not be found.", err.Message);
            Assert.Equal("Check parameters.", err.Fix);
            Assert.Equal(42, (int)err.Data["id"]);
        }

        // =====================================================================
        // Walk-test helpers
        // =====================================================================

        private sealed class MethodBlock
        {
            public string Name;
            public string Signature;
            public string Body;
        }

        private static List<MethodBlock> ExtractMethods(string source)
        {
            var result = new List<MethodBlock>();
            var headerRx = new Regex(
                @"(?:public|private|internal)\s+static\s+[^\r\n\(]+?\s+(\w+)\s*\(([^\)]*)\)\s*(?:\r?\n\s*)?\{",
                RegexOptions.Compiled);

            foreach (Match m in headerRx.Matches(source))
            {
                int braceStart = m.Index + m.Length - 1;
                int depth = 0;
                int i = braceStart;
                bool inString = false;
                bool inVerbatim = false;
                for (; i < source.Length; i++)
                {
                    char c = source[i];
                    if (inString)
                    {
                        if (inVerbatim)
                        {
                            if (c == '"')
                            {
                                if (i + 1 < source.Length && source[i + 1] == '"') { i++; continue; }
                                inString = false;
                                inVerbatim = false;
                            }
                        }
                        else
                        {
                            if (c == '\\') { i++; continue; }
                            if (c == '"') inString = false;
                        }
                        continue;
                    }

                    if (c == '@' && i + 1 < source.Length && source[i + 1] == '"')
                    {
                        inString = true;
                        inVerbatim = true;
                        i++;
                        continue;
                    }
                    if (c == '"')
                    {
                        inString = true;
                        inVerbatim = false;
                        continue;
                    }
                    if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
                    {
                        while (i < source.Length && source[i] != '\n') i++;
                        continue;
                    }
                    if (c == '{') depth++;
                    else if (c == '}')
                    {
                        depth--;
                        if (depth == 0) break;
                    }
                }

                if (depth == 0)
                {
                    result.Add(new MethodBlock
                    {
                        Name = m.Groups[1].Value,
                        Signature = m.Value,
                        Body = source.Substring(braceStart, i - braceStart + 1)
                    });
                }
            }

            return result;
        }

        private static HashSet<string> ExtractArgKeys(string body)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match m in Regex.Matches(body, @"\bargs\??\[""([^""]+)""\]"))
                keys.Add(m.Groups[1].Value);
            return keys;
        }

        private static HashSet<string> CollectTransitiveArgKeys(
            string methodName,
            Dictionary<string, MethodBlock> fileMethods,
            Dictionary<string, HashSet<string>> externalHelpers,
            HashSet<string> visited)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            if (!visited.Add(methodName)) return keys;
            if (!fileMethods.TryGetValue(methodName, out MethodBlock block)) return keys;

            foreach (string k in ExtractArgKeys(block.Body))
                keys.Add(k);

            // Follow local helper calls passing args
            foreach (var kv in fileMethods)
            {
                if (kv.Key == methodName) continue;
                if (!kv.Value.Signature.Contains("JObject args")) continue;
                if (Regex.IsMatch(block.Body, $@"\b{Regex.Escape(kv.Key)}\s*\([^;]*\bargs\b"))
                {
                    foreach (string k in CollectTransitiveArgKeys(kv.Key, fileMethods, externalHelpers, visited))
                        keys.Add(k);
                }
            }

            // Follow external helper calls (e.g. MepHelpers.TryResolveSizeArgs(args, ...))
            foreach (var ext in externalHelpers)
            {
                if (block.Body.Contains(ext.Key + "("))
                {
                    foreach (string k in ext.Value)
                        keys.Add(k);
                }
            }

            return keys;
        }

        private static string ExtractBalancedBraces(string source, int openBraceIndex)
        {
            int depth = 0;
            bool inString = false;
            bool inVerbatim = false;
            for (int i = openBraceIndex; i < source.Length; i++)
            {
                char c = source[i];
                if (inString)
                {
                    if (inVerbatim)
                    {
                        if (c == '"')
                        {
                            if (i + 1 < source.Length && source[i + 1] == '"') { i++; continue; }
                            inString = false;
                            inVerbatim = false;
                        }
                    }
                    else
                    {
                        if (c == '\\') { i++; continue; }
                        if (c == '"') inString = false;
                    }
                    continue;
                }
                if (c == '@' && i + 1 < source.Length && source[i + 1] == '"') { inString = true; inVerbatim = true; i++; continue; }
                if (c == '"') { inString = true; inVerbatim = false; continue; }
                if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
                {
                    while (i < source.Length && source[i] != '\n') i++;
                    continue;
                }
                if (c == '{') depth++;
                else if (c == '}')
                {
                    depth--;
                    if (depth == 0)
                        return source.Substring(openBraceIndex, i - openBraceIndex + 1);
                }
            }
            return string.Empty;
        }

        private static string FindRevitSourceDir()
        {
            string dir = AppContext.BaseDirectory;
            for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
            {
                string candidate = Path.Combine(dir, "src", "ZG.Mcp.Revit");
                if (Directory.Exists(candidate))
                    return candidate;
                dir = Path.GetDirectoryName(dir);
            }
            throw new DirectoryNotFoundException("Could not locate src/ZG.Mcp.Revit from " + AppContext.BaseDirectory);
        }
    }
}
