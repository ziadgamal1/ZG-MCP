using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Xunit;
using ZG.Mcp.Core;
using ZG.Mcp.Core.Clients;
using ZG.Mcp.Shim;

namespace ZG.Mcp.Core.Tests
{
    public class ShimTests
    {
        private static int AllocateFreePort()
        {
            var tcp = new TcpListener(IPAddress.Loopback, 0);
            tcp.Start();
            int port = ((IPEndPoint)tcp.LocalEndpoint).Port;
            tcp.Stop();
            return port;
        }

        [Fact]
        public async Task LiveSession_ProxiesRequestsWithBearerToken()
        {
            string sessionsDir = Path.Combine(Path.GetTempPath(), "zg-mcp-shim-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(sessionsDir);

            int port = AllocateFreePort();
            string token = "secret-test-token-123";
            int currentPid = Process.GetCurrentProcess().Id;

            var registry = new ToolRegistry();
            registry.Register(new ToolDefinition(
                "revit_status",
                "Status. Example: {}",
                new JObject { ["type"] = "object", ["properties"] = new JObject() },
                PermissionProfile.ReadOnly,
                (_, __) => Task.FromResult(ToolResult.Ok("Revit 2024 mock", new { version = "2024" }))));
            var mcpServer = new McpServer(registry, () => PermissionProfile.ReadOnly);

            using var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            listener.Start();

            bool sawBearer = false;
            using var serverCts = new CancellationTokenSource();
            Task serverTask = Task.Run(async () =>
            {
                while (!serverCts.IsCancellationRequested && listener.IsListening)
                {
                    HttpListenerContext ctx;
                    try { ctx = await listener.GetContextAsync(); }
                    catch { break; }

                    string auth = ctx.Request.Headers["Authorization"];
                    if (auth != "Bearer " + token)
                    {
                        ctx.Response.StatusCode = 401;
                        ctx.Response.Close();
                        continue;
                    }
                    sawBearer = true;

                    if (ctx.Request.Url.AbsolutePath == "/health")
                    {
                        byte[] bytes = Encoding.UTF8.GetBytes($"{{\"ok\":true,\"pid\":{currentPid},\"revitVersion\":\"2024\"}}");
                        ctx.Response.StatusCode = 200;
                        ctx.Response.ContentType = "application/json";
                        await ctx.Response.OutputStream.WriteAsync(bytes, 0, bytes.Length);
                        ctx.Response.Close();
                        continue;
                    }

                    using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                    string reqBody = await reader.ReadToEndAsync();
                    string respBody = await mcpServer.HandleJsonAsync(reqBody);
                    if (respBody == null)
                    {
                        ctx.Response.StatusCode = 202;
                        ctx.Response.Close();
                    }
                    else
                    {
                        byte[] bytes = Encoding.UTF8.GetBytes(respBody);
                        ctx.Response.StatusCode = 200;
                        ctx.Response.ContentType = "application/json";
                        await ctx.Response.OutputStream.WriteAsync(bytes, 0, bytes.Length);
                        ctx.Response.Close();
                    }
                }
            });

            try
            {
                SessionStore.WriteSession(new SessionInfo
                {
                    Pid = currentPid,
                    RevitVersion = "2024",
                    Port = port,
                    Token = token,
                    StartedUtc = DateTime.UtcNow.ToString("O")
                }, sessionsDir);

                string input = string.Join("\n", new[]
                {
                    "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\"}}",
                    "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}",
                    "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}",
                    "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"revit_status\",\"arguments\":{}}}"
                });

                var stdout = new StringWriter();
                var stderr = new StringWriter();
                var runner = new ShimRunner();
                int exitCode = await runner.RunAsync(
                    new ShimOptions { SessionsDir = sessionsDir },
                    new StringReader(input),
                    stdout,
                    stderr);

                Assert.Equal(ShimRunner.ExitOk, exitCode);
                Assert.True(sawBearer);

                string[] outLines = stdout.ToString().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                Assert.Equal(3, outLines.Length); // initialize + tools/list + tools/call (notification produced no stdout line)

                var initResp = JObject.Parse(outLines[0]);
                Assert.Equal("2025-06-18", (string)initResp["result"]["protocolVersion"]);

                var listResp = JObject.Parse(outLines[1]);
                Assert.Single((JArray)listResp["result"]["tools"]);

                var callResp = JObject.Parse(outLines[2]);
                Assert.Equal("2024", (string)callResp["result"]["structuredContent"]["data"]["version"]);
            }
            finally
            {
                serverCts.Cancel();
                listener.Stop();
                await serverTask;
                if (Directory.Exists(sessionsDir)) Directory.Delete(sessionsDir, true);
            }
        }

        [Fact]
        public async Task DeadPidSession_ExitsWithCode2AndCleansStaleFile()
        {
            string sessionsDir = Path.Combine(Path.GetTempPath(), "zg-mcp-shim-dead-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(sessionsDir);

            try
            {
                string filePath = SessionStore.WriteSession(new SessionInfo
                {
                    Pid = 999991,
                    RevitVersion = "2024",
                    Port = 54321,
                    Token = "stale-token",
                    StartedUtc = DateTime.UtcNow.ToString("O")
                }, sessionsDir);

                var stdout = new StringWriter();
                var stderr = new StringWriter();
                var runner = new ShimRunner(isProcessAlive: _ => false);

                // Provide an initialize line on stdin; shim MUST exit 2 before answering it.
                int exitCode = await runner.RunAsync(
                    new ShimOptions { SessionsDir = sessionsDir },
                    new StringReader("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\"}\n"),
                    stdout,
                    stderr);

                Assert.Equal(ShimRunner.ExitNoRevit, exitCode);
                Assert.Equal(string.Empty, stdout.ToString());
                Assert.Contains("Revit is not running", stderr.ToString());
                Assert.False(File.Exists(filePath));
            }
            finally
            {
                if (Directory.Exists(sessionsDir)) Directory.Delete(sessionsDir, true);
            }
        }

        [Fact]
        public async Task ServerStopsMidSession_ExitsWithCode3()
        {
            string sessionsDir = Path.Combine(Path.GetTempPath(), "zg-mcp-shim-drop-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(sessionsDir);

            int port = AllocateFreePort();
            string token = "drop-token";
            int currentPid = Process.GetCurrentProcess().Id;

            using var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            listener.Start();

            // Answer /health cleanly, then abort and stop when /mcp arrives (simulating Revit closing mid-session).
            Task serverTask = Task.Run(async () =>
            {
                var healthCtx = await listener.GetContextAsync();
                byte[] bytes = Encoding.UTF8.GetBytes($"{{\"ok\":true,\"pid\":{currentPid},\"revitVersion\":\"2024\"}}");
                healthCtx.Response.StatusCode = 200;
                healthCtx.Response.ContentType = "application/json";
                healthCtx.Response.ContentLength64 = bytes.Length;
                await healthCtx.Response.OutputStream.WriteAsync(bytes, 0, bytes.Length);
                healthCtx.Response.Close();

                var mcpCtx = await listener.GetContextAsync();
                mcpCtx.Response.Abort();
                listener.Stop();
            });

            try
            {
                SessionStore.WriteSession(new SessionInfo
                {
                    Pid = currentPid,
                    RevitVersion = "2024",
                    Port = port,
                    Token = token,
                    StartedUtc = DateTime.UtcNow.ToString("O")
                }, sessionsDir);

                var stdout = new StringWriter();
                var stderr = new StringWriter();
                var runner = new ShimRunner();

                int exitCode = await runner.RunAsync(
                    new ShimOptions { SessionsDir = sessionsDir },
                    new StringReader("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}\n"),
                    stdout,
                    stderr);

                await serverTask;
                Assert.Equal(ShimRunner.ExitRevitExited, exitCode);
                Assert.Equal(string.Empty, stdout.ToString());
            }
            finally
            {
                if (Directory.Exists(sessionsDir)) Directory.Delete(sessionsDir, true);
            }
        }

        [Fact]
        public void ClientCliSubcommands_ConnectListDisconnect_NeverRunMcp()
        {
            string root = Path.Combine(Path.GetTempPath(), "zg-mcp-cli-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                string userDir = Path.Combine(root, "User");
                string appData = Path.Combine(root, "Roaming");
                string localData = Path.Combine(root, "Local");
                Directory.CreateDirectory(Path.Combine(userDir, ".cursor"));
                Directory.CreateDirectory(appData);
                Directory.CreateDirectory(localData);

                var env = new ClientEnvironment
                {
                    UserProfile = userDir,
                    AppData = appData,
                    LocalAppData = localData,
                    ProgramFiles = root,
                    DefaultHermesHome = null,
                    PathEnv = string.Empty,
                    ShimExecutablePath = @"C:\Users\ziad\AppData\Local\ZG-MCP\bin\zg-mcp.exe",
                    GetRunningProcessSignature = _ => null
                };

                Assert.True(ClientCliCommands.IsSubcommand(new[] { "connect", "--app", "cursor" }));
                Assert.True(ClientCliCommands.IsSubcommand(new[] { "disconnect", "--app", "cursor" }));
                Assert.True(ClientCliCommands.IsSubcommand(new[] { "list-apps" }));
                Assert.False(ClientCliCommands.IsSubcommand(new[] { "--revit", "2024" }));

                var outW = new StringWriter();
                var errW = new StringWriter();
                int rcConnect = ClientCliCommands.Execute(new[] { "connect", "--app", "cursor" }, outW, errW, env);
                Assert.Equal(0, rcConnect);
                Assert.Contains("cursor: OK", outW.ToString());

                outW = new StringWriter();
                int rcList = ClientCliCommands.Execute(new[] { "list-apps", "--detected" }, outW, errW, env);
                Assert.Equal(0, rcList);
                Assert.Contains("cursor", outW.ToString());
                Assert.Contains("Connected", outW.ToString());

                outW = new StringWriter();
                int rcDisc = ClientCliCommands.Execute(new[] { "disconnect", "--app", "cursor" }, outW, errW, env);
                Assert.Equal(0, rcDisc);
                Assert.Contains("cursor: OK", outW.ToString());
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }
    }
}
