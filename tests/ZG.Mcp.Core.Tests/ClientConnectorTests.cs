using System;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using Xunit;
using ZG.Mcp.Core.Clients;

namespace ZG.Mcp.Core.Tests
{
    public class ClientConnectorTests
    {
        private sealed class TempEnvScope : IDisposable
        {
            public string Root { get; }
            public ClientEnvironment Env { get; }
            public string RunningSignature { get; set; }

            public TempEnvScope()
            {
                Root = Path.Combine(Path.GetTempPath(), "zg-mcp-clients-" + Guid.NewGuid().ToString("N"));
                string userProfile = Path.Combine(Root, "User");
                string appData = Path.Combine(Root, "Roaming");
                string localAppData = Path.Combine(Root, "Local");
                string progFiles = Path.Combine(Root, "ProgramFiles");

                Directory.CreateDirectory(userProfile);
                Directory.CreateDirectory(appData);
                Directory.CreateDirectory(localAppData);
                Directory.CreateDirectory(progFiles);

                Env = new ClientEnvironment
                {
                    UserProfile = userProfile,
                    AppData = appData,
                    LocalAppData = localAppData,
                    ProgramFiles = progFiles,
                    HermesHome = null,
                    DefaultHermesHome = null,
                    PathEnv = string.Empty,
                    ShimExecutablePath = @"C:\Users\ziad\AppData\Local\ZG-MCP\bin\zg-mcp.exe",
                    GetRunningProcessSignature = _ => RunningSignature,
                    UtcNow = () => new DateTime(2026, 12, 14, 21, 30, 0, DateTimeKind.Utc)
                };
            }

            public void Dispose()
            {
                try
                {
                    if (Directory.Exists(Root))
                        Directory.Delete(Root, true);
                }
                catch { }
            }
        }

        private static void AssertNoUtf8Bom(string path)
        {
            byte[] bytes = File.ReadAllBytes(path);
            bool hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            Assert.False(hasBom, $"File {path} must be UTF-8 without BOM.");
        }

        [Fact]
        public void NotInstalledApps_ReportNotInstalledAndRefuseConnect()
        {
            using var scope = new TempEnvScope();
            var connector = new ClientConnector(scope.Env);

            var states = connector.GetAllStates();
            Assert.Equal(10, states.Count);
            Assert.All(states, s => Assert.Equal(ClientConnectionStatus.NotInstalled, s.Status));

            var res = connector.Connect("cursor");
            Assert.False(res.Ok);
            Assert.Equal(ClientConnectionStatus.NotInstalled, res.Status);
        }

        [Theory]
        [InlineData("claude-desktop", "mcpServers", false)]
        [InlineData("claude-code", "mcpServers", true)]
        [InlineData("antigravity", "mcpServers", false)]
        [InlineData("antigravity-ide", "mcpServers", false)]
        [InlineData("gemini-cli", "mcpServers", false)]
        [InlineData("cursor", "mcpServers", false)]
        [InlineData("windsurf", "mcpServers", false)]
        [InlineData("vscode", "servers", true)]
        public void JsonApps_ConnectPreservesExisting_BackupCreated_Idempotent_AndDisconnect(
            string appId, string rootKey, bool expectStdioType)
        {
            using var scope = new TempEnvScope();
            var connector = new ClientConnector(scope.Env);
            Assert.True(connector.TryGetApp(appId, out var app));

            string configPath = app.ResolveConfigPath(scope.Env);
            Directory.CreateDirectory(Path.GetDirectoryName(configPath));
            if (appId == "claude-code")
                Directory.CreateDirectory(Path.Combine(scope.Env.UserProfile, ".claude"));

            // Seed with existing server + unrelated top-level setting
            string seedJson = $@"{{
  ""theme"": ""dark"",
  ""{rootKey}"": {{
    ""other-tool"": {{
      ""command"": ""C:\\Tools\\other.exe"",
      ""args"": [""--flag""]
    }}
  }}
}}";
            File.WriteAllText(configPath, seedJson, new UTF8Encoding(false));

            Assert.Equal(ClientConnectionStatus.NotConnected, connector.GetState(appId).Status);

            // Connect
            var r1 = connector.Connect(appId);
            Assert.True(r1.Ok);
            Assert.NotNull(r1.BackupPath);
            Assert.True(File.Exists(r1.BackupPath));
            Assert.Contains(".zgbak-20261214-213000", r1.BackupPath);
            AssertNoUtf8Bom(configPath);

            // Verify merged JSON + Windows path escaping
            string raw = File.ReadAllText(configPath, Encoding.UTF8);
            Assert.Contains(@"C:\\Users\\ziad\\AppData\\Local\\ZG-MCP\\bin\\zg-mcp.exe", raw);
            var parsed = JObject.Parse(raw);
            Assert.Equal("dark", (string)parsed["theme"]);
            Assert.NotNull(parsed[rootKey]["other-tool"]);
            var zg = (JObject)parsed[rootKey]["zg-revit"];
            Assert.NotNull(zg);
            Assert.Equal(scope.Env.ShimExecutablePath, (string)zg["command"]);
            if (expectStdioType)
                Assert.Equal("stdio", (string)zg["type"]);
            else
                Assert.Null(zg["type"]);

            // Idempotent second connect
            var r2 = connector.Connect(appId);
            Assert.True(r2.Ok);
            Assert.Equal(ClientConnectionStatus.Connected, connector.GetState(appId).Status);

            // Disconnect removes ONLY zg-revit
            var d1 = connector.Disconnect(appId);
            Assert.True(d1.Ok);
            Assert.Equal(ClientConnectionStatus.NotConnected, connector.GetState(appId).Status);

            var afterDisconnect = JObject.Parse(File.ReadAllText(configPath, Encoding.UTF8));
            Assert.Null(afterDisconnect[rootKey]["zg-revit"]);
            Assert.NotNull(afterDisconnect[rootKey]["other-tool"]);
            Assert.Equal("dark", (string)afterDisconnect["theme"]);

            // Idempotent second disconnect
            var d2 = connector.Disconnect(appId);
            Assert.True(d2.Ok);
        }

        [Fact]
        public void ClaudeDesktop_MsixPackagePath_PreferredWhenPresent()
        {
            using var scope = new TempEnvScope();
            string msixClaudeDir = Path.Combine(
                scope.Env.LocalAppData,
                "Packages",
                "Claude_pzs8sxrjxfjjc",
                "LocalCache",
                "Roaming",
                "Claude");
            Directory.CreateDirectory(msixClaudeDir);

            var connector = new ClientConnector(scope.Env);
            var state = connector.GetState("claude-desktop");
            Assert.Equal(ClientConnectionStatus.NotConnected, state.Status);
            Assert.Equal(Path.Combine(msixClaudeDir, "claude_desktop_config.json"), state.ConfigPath);

            var res = connector.Connect("claude-desktop");
            Assert.True(res.Ok);
            Assert.True(File.Exists(state.ConfigPath));
        }

        [Fact]
        public void CodexToml_ConnectPreservesCommentsAndOtherServers_Idempotent_AndDisconnect()
        {
            using var scope = new TempEnvScope();
            string codexDir = Path.Combine(scope.Env.UserProfile, ".codex");
            Directory.CreateDirectory(codexDir);
            string tomlPath = Path.Combine(codexDir, "config.toml");

            string seed =
                "# User Codex config\n" +
                "model = \"gpt-5\"\n\n" +
                "[mcp_servers.filesystem]\n" +
                "command = \"npx\"\n" +
                "args = [\"-y\", \"@modelcontextprotocol/server-filesystem\"]\n";
            File.WriteAllText(tomlPath, seed, new UTF8Encoding(false));

            var connector = new ClientConnector(scope.Env);
            Assert.Equal(ClientConnectionStatus.NotConnected, connector.GetState("codex").Status);

            var c1 = connector.Connect("codex");
            Assert.True(c1.Ok);
            AssertNoUtf8Bom(tomlPath);

            string after1 = File.ReadAllText(tomlPath, Encoding.UTF8);
            Assert.Contains("# User Codex config", after1);
            Assert.Contains("[mcp_servers.filesystem]", after1);
            Assert.Contains("[mcp_servers.zg-revit]", after1);
            Assert.Contains(@"command = ""C:\\Users\\ziad\\AppData\\Local\\ZG-MCP\\bin\\zg-mcp.exe""", after1);
            Assert.Equal(ClientConnectionStatus.Connected, connector.GetState("codex").Status);

            // Idempotent connect does not duplicate [mcp_servers.zg-revit]
            var c2 = connector.Connect("codex");
            Assert.True(c2.Ok);
            string after2 = File.ReadAllText(tomlPath, Encoding.UTF8);
            int occurrences = after2.Split(new[] { "[mcp_servers.zg-revit]" }, StringSplitOptions.None).Length - 1;
            Assert.Equal(1, occurrences);

            // Disconnect removes ONLY zg-revit
            var d = connector.Disconnect("codex");
            Assert.True(d.Ok);
            string afterDisconnect = File.ReadAllText(tomlPath, Encoding.UTF8);
            Assert.DoesNotContain("[mcp_servers.zg-revit]", afterDisconnect);
            Assert.Contains("[mcp_servers.filesystem]", afterDisconnect);
            Assert.Contains("# User Codex config", afterDisconnect);
        }

        [Fact]
        public void HermesYaml_ConnectPreservesCommentsAndOtherServers_Idempotent_AndDisconnect()
        {
            using var scope = new TempEnvScope();
            string hermesDir = Path.Combine(scope.Root, "HermesHome");
            Directory.CreateDirectory(hermesDir);
            scope.Env.HermesHome = hermesDir;

            string yamlPath = Path.Combine(hermesDir, "config.yaml");
            string seed =
                "# Hermes configuration\n" +
                "model:\n" +
                "  default: claude\n\n" +
                "# MCP servers section\n" +
                "mcp_servers:\n" +
                "  # Keep this comment\n" +
                "  claude-mem:\n" +
                "    command: \"D:\\\\Tools\\\\node.exe\"\n" +
                "    enabled: true\n\n" +
                "telemetry:\n" +
                "  enabled: false\n";
            File.WriteAllText(yamlPath, seed, new UTF8Encoding(false));

            var connector = new ClientConnector(scope.Env);
            Assert.Equal(ClientConnectionStatus.NotConnected, connector.GetState("hermes").Status);

            var c1 = connector.Connect("hermes");
            Assert.True(c1.Ok);
            AssertNoUtf8Bom(yamlPath);

            string after1 = File.ReadAllText(yamlPath, Encoding.UTF8);
            Assert.Contains("# Hermes configuration", after1);
            Assert.Contains("# Keep this comment", after1);
            Assert.Contains("claude-mem:", after1);
            Assert.Contains("telemetry:", after1);
            Assert.Contains("  zg-revit:", after1);
            Assert.Contains(@"    command: ""C:\\Users\\ziad\\AppData\\Local\\ZG-MCP\\bin\\zg-mcp.exe""", after1);
            Assert.Contains("    enabled: true", after1);
            Assert.Equal(ClientConnectionStatus.Connected, connector.GetState("hermes").Status);

            // Idempotent connect
            var c2 = connector.Connect("hermes");
            Assert.True(c2.Ok);
            string after2 = File.ReadAllText(yamlPath, Encoding.UTF8);
            int occurrences = after2.Split(new[] { "  zg-revit:" }, StringSplitOptions.None).Length - 1;
            Assert.Equal(1, occurrences);

            // Disconnect removes ONLY zg-revit and keeps comments + other servers + following sections
            var d = connector.Disconnect("hermes");
            Assert.True(d.Ok);
            string afterDisconnect = File.ReadAllText(yamlPath, Encoding.UTF8);
            Assert.DoesNotContain("zg-revit:", afterDisconnect);
            Assert.Contains("claude-mem:", afterDisconnect);
            Assert.Contains("# Keep this comment", afterDisconnect);
            Assert.Contains("telemetry:", afterDisconnect);
            Assert.Equal(ClientConnectionStatus.NotConnected, connector.GetState("hermes").Status);
        }

        [Fact]
        public void BrokenConfigs_AreNeverOverwritten_AndReportConfigError()
        {
            using var scope = new TempEnvScope();
            var connector = new ClientConnector(scope.Env);

            // 1. Broken JSON (Cursor)
            string cursorDir = Path.Combine(scope.Env.UserProfile, ".cursor");
            Directory.CreateDirectory(cursorDir);
            string cursorPath = Path.Combine(cursorDir, "mcp.json");
            const string badJson = "{ \"mcpServers\": { broken json ";
            File.WriteAllText(cursorPath, badJson, new UTF8Encoding(false));

            Assert.Equal(ClientConnectionStatus.ConfigError, connector.GetState("cursor").Status);
            var rJson = connector.Connect("cursor");
            Assert.False(rJson.Ok);
            Assert.Equal(ClientConnectionStatus.ConfigError, rJson.Status);
            Assert.Equal(badJson, File.ReadAllText(cursorPath, Encoding.UTF8));
            Assert.Empty(Directory.GetFiles(cursorDir, "*.zgbak-*"));

            // 2. Broken TOML (Codex)
            string codexDir = Path.Combine(scope.Env.UserProfile, ".codex");
            Directory.CreateDirectory(codexDir);
            string codexPath = Path.Combine(codexDir, "config.toml");
            const string badToml = "[unclosed_header\ncommand = \"oops\"\n";
            File.WriteAllText(codexPath, badToml, new UTF8Encoding(false));

            Assert.Equal(ClientConnectionStatus.ConfigError, connector.GetState("codex").Status);
            var rToml = connector.Connect("codex");
            Assert.False(rToml.Ok);
            Assert.Equal(badToml, File.ReadAllText(codexPath, Encoding.UTF8));

            // 3. Broken YAML with tab indent (Hermes)
            string hermesDir = Path.Combine(scope.Root, "BadHermes");
            Directory.CreateDirectory(hermesDir);
            scope.Env.HermesHome = hermesDir;
            string yamlPath = Path.Combine(hermesDir, "config.yaml");
            const string badYaml = "mcp_servers:\n\tbad: true\n";
            File.WriteAllText(yamlPath, badYaml, new UTF8Encoding(false));

            Assert.Equal(ClientConnectionStatus.ConfigError, connector.GetState("hermes").Status);
            var rYaml = connector.Connect("hermes");
            Assert.False(rYaml.Ok);
            Assert.Equal(badYaml, File.ReadAllText(yamlPath, Encoding.UTF8));
        }

        [Fact]
        public void RunningApp_ShowsNeedsRestartUntilProcessRestarts()
        {
            using var scope = new TempEnvScope();
            Directory.CreateDirectory(Path.Combine(scope.Env.AppData, "Code", "User"));
            scope.RunningSignature = "Code:1001";

            var connector = new ClientConnector(scope.Env);
            var res = connector.Connect("vscode");
            Assert.True(res.Ok);
            Assert.Equal(ClientConnectionStatus.NeedsRestart, res.Status);
            Assert.Contains("Restart VS Code (Copilot) to load ZG MCP", res.Message);

            // Still same PID -> NeedsRestart
            Assert.Equal(ClientConnectionStatus.NeedsRestart, connector.GetState("vscode").Status);

            // App restarts (new PID) -> Connected
            scope.RunningSignature = "Code:2002";
            Assert.Equal(ClientConnectionStatus.Connected, connector.GetState("vscode").Status);
        }

        [Fact]
        public void ConnectAllDetected_OnlyTouchesInstalledApps()
        {
            using var scope = new TempEnvScope();
            Directory.CreateDirectory(Path.Combine(scope.Env.AppData, "Code", "User"));
            Directory.CreateDirectory(Path.Combine(scope.Env.UserProfile, ".cursor"));

            var connector = new ClientConnector(scope.Env);
            var results = connector.ConnectAllDetected();

            Assert.Equal(2, results.Count);
            Assert.All(results, r => Assert.True(r.Ok));
            Assert.Contains(results, r => r.AppId == "vscode");
            Assert.Contains(results, r => r.AppId == "cursor");
        }
    }
}
