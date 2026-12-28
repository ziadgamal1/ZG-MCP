using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using ZG.Mcp.Core;

namespace ZG.Mcp.Shim
{
    public sealed class ShimOptions
    {
        public string RevitVersion { get; set; }
        public int? Pid { get; set; }
        public string SessionsDir { get; set; }

        public static bool TryParse(string[] args, out ShimOptions options, out string error)
        {
            options = new ShimOptions();
            error = null;
            if (args == null) return true;

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (arg.Equals("--revit", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 >= args.Length) { error = "Missing value for --revit."; return false; }
                    options.RevitVersion = args[++i];
                }
                else if (arg.Equals("--pid", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 >= args.Length || !int.TryParse(args[++i], out int pid) || pid <= 0)
                    {
                        error = "Invalid positive integer for --pid.";
                        return false;
                    }
                    options.Pid = pid;
                }
                else if (arg.Equals("--sessions-dir", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 >= args.Length) { error = "Missing value for --sessions-dir."; return false; }
                    options.SessionsDir = args[++i];
                }
                else
                {
                    error = $"Unknown argument '{arg}'. Supported: --revit <version>, --pid <pid>.";
                    return false;
                }
            }

            return true;
        }
    }

    public sealed class ShimRunner
    {
        public const int ExitOk = 0;
        public const int ExitBadArgs = 1;
        public const int ExitNoRevit = 2;
        public const int ExitRevitExited = 3;

        public const string NoRevitMessage =
            "ZG MCP: Revit is not running (or the ZG MCP server is not started in Revit: Add-Ins tab \u25B8 ZG MCP \u25B8 Start). Nothing to connect to.";

        private readonly HttpClient _http;
        private readonly Func<int, bool> _isProcessAlive;

        public ShimRunner(HttpClient httpClient = null, Func<int, bool> isProcessAlive = null)
        {
            _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(75) };
            _isProcessAlive = isProcessAlive ?? DefaultIsProcessAlive;
        }

        public async Task<int> RunAsync(
            ShimOptions options,
            TextReader stdin,
            TextWriter stdout,
            TextWriter stderr,
            CancellationToken cancellationToken = default)
        {
            if (options == null) options = new ShimOptions();

            // Hard rule: discover and verify live Revit BEFORE reading stdin or answering initialize.
            List<SessionInfo> liveSessions = await DiscoverLiveSessionsAsync(options, cancellationToken).ConfigureAwait(false);
            if (liveSessions.Count == 0)
            {
                await stderr.WriteLineAsync(NoRevitMessage).ConfigureAwait(false);
                await stderr.FlushAsync().ConfigureAwait(false);
                return ExitNoRevit;
            }

            liveSessions.Sort((a, b) => string.Compare(b.StartedUtc, a.StartedUtc, StringComparison.Ordinal));
            SessionInfo chosen = liveSessions[0];

            if (liveSessions.Count > 1 && !options.Pid.HasValue && string.IsNullOrWhiteSpace(options.RevitVersion))
            {
                string others = string.Join(", ", liveSessions.Select(s => $"Revit {s.RevitVersion} (PID {s.Pid})"));
                await stderr.WriteLineAsync(
                    $"ZG MCP: multiple live Revit sessions found ({others}); using most recent Revit {chosen.RevitVersion} (PID {chosen.Pid}). Pass --revit or --pid to select another.")
                    .ConfigureAwait(false);
                await stderr.FlushAsync().ConfigureAwait(false);
            }

            using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            bool revitExitedMidSession = false;

            // Watch Revit process exit in the background if target PID is a separate process.
            int currentPid = Process.GetCurrentProcess().Id;
            Task watchTask = Task.CompletedTask;
            if (chosen.Pid != currentPid)
            {
                watchTask = Task.Run(async () =>
                {
                    try
                    {
                        using Process revitProc = Process.GetProcessById(chosen.Pid);
                        await revitProc.WaitForExitAsync(sessionCts.Token).ConfigureAwait(false);
                        revitExitedMidSession = true;
                        sessionCts.Cancel();
                    }
                    catch (OperationCanceledException)
                    {
                        // Normal shutdown
                    }
                    catch
                    {
                        // Process already gone
                        revitExitedMidSession = true;
                        sessionCts.Cancel();
                    }
                }, CancellationToken.None);
            }

            string mcpUrl = $"http://127.0.0.1:{chosen.Port}/mcp";

            // Every agent starts its own shim, so this tag keeps agents apart in Revit's queue.
            string agentTag = Guid.NewGuid().ToString("N").Substring(0, 4);
            string agentId = AgentScope.BuildId(null, agentTag);

            try
            {
                while (!sessionCts.IsCancellationRequested)
                {
                    string line;
                    try
                    {
                        line = await stdin.ReadLineAsync(sessionCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }

                    if (line == null)
                    {
                        // Client closed stdin cleanly.
                        return revitExitedMidSession ? ExitRevitExited : ExitOk;
                    }

                    if (string.IsNullOrWhiteSpace(line))
                        continue;

                    string clientName = TryReadClientName(line);
                    if (clientName != null)
                        agentId = AgentScope.BuildId(clientName, agentTag);

                    using var req = new HttpRequestMessage(HttpMethod.Post, mcpUrl);
                    req.Headers.TryAddWithoutValidation("X-ZG-Client", agentId);
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", chosen.Token);
                    req.Content = new StringContent(line, Encoding.UTF8, "application/json");

                    HttpResponseMessage resp;
                    try
                    {
                        resp = await _http.SendAsync(req, sessionCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (revitExitedMidSession)
                    {
                        break;
                    }
                    catch (Exception ex) when (ex is HttpRequestException || ex is IOException || ex is TaskCanceledException)
                    {
                        await stderr.WriteLineAsync($"ZG MCP: lost connection to Revit (PID {chosen.Pid}): {ex.Message}").ConfigureAwait(false);
                        await stderr.FlushAsync().ConfigureAwait(false);
                        return ExitRevitExited;
                    }

                    using (resp)
                    {
                        if (resp.StatusCode == HttpStatusCode.Accepted)
                        {
                            // Notification: no JSON-RPC response on stdout.
                            continue;
                        }

                        if (!resp.IsSuccessStatusCode)
                        {
                            await stderr.WriteLineAsync($"ZG MCP: Revit server returned HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}). Exiting.").ConfigureAwait(false);
                            await stderr.FlushAsync().ConfigureAwait(false);
                            return ExitRevitExited;
                        }

                        string body = await resp.Content.ReadAsStringAsync(sessionCts.Token).ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(body))
                        {
                            // Ensure single-line JSON framing for stdio MCP clients.
                            string singleLine = body.Replace("\r", string.Empty).Replace("\n", string.Empty);
                            await stdout.WriteLineAsync(singleLine).ConfigureAwait(false);
                            await stdout.FlushAsync().ConfigureAwait(false);
                        }
                    }
                }
            }
            finally
            {
                sessionCts.Cancel();
                try { await watchTask.ConfigureAwait(false); } catch { }
            }

            if (revitExitedMidSession)
            {
                await stderr.WriteLineAsync($"ZG MCP: Revit (PID {chosen.Pid}) exited. Closing MCP connection.").ConfigureAwait(false);
                await stderr.FlushAsync().ConfigureAwait(false);
                return ExitRevitExited;
            }

            return ExitOk;
        }

        public async Task<List<SessionInfo>> DiscoverLiveSessionsAsync(
            ShimOptions options,
            CancellationToken cancellationToken = default)
        {
            var live = new List<SessionInfo>();
            string dir = SessionStore.GetSessionsDirectory(options?.SessionsDir);
            if (!Directory.Exists(dir))
                return live;

            foreach (string file in Directory.GetFiles(dir, "*.json"))
            {
                SessionInfo session = SessionStore.TryReadSession(file);
                if (session == null)
                    continue;

                if (!_isProcessAlive(session.Pid))
                {
                    try { File.Delete(file); } catch { }
                    continue;
                }

                if (options?.Pid.HasValue == true && session.Pid != options.Pid.Value)
                    continue;

                if (!string.IsNullOrWhiteSpace(options?.RevitVersion) &&
                    !string.Equals(session.RevitVersion, options.RevitVersion.Trim(), StringComparison.OrdinalIgnoreCase))
                    continue;

                if (await CheckHealthAsync(session, cancellationToken).ConfigureAwait(false))
                {
                    live.Add(session);
                }
            }

            return live;
        }

        private async Task<bool> CheckHealthAsync(SessionInfo session, CancellationToken cancellationToken)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromSeconds(2));

                using var req = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{session.Port}/health");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);

                using HttpResponseMessage resp = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                    return false;

                string body = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                var obj = SafeJson.ParseObject(body);
                return obj["ok"]?.Value<bool>() == true && obj["pid"]?.Value<int>() == session.Pid;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>The client's own name from its initialize message, or null for any other message.</summary>
        private static string TryReadClientName(string line)
        {
            if (line.IndexOf("\"initialize\"", StringComparison.Ordinal) < 0)
                return null;
            try
            {
                JObject msg = SafeJson.ParseObject(line);
                if ((string)msg["method"] != "initialize")
                    return null;
                JToken name = (msg["params"] as JObject)?["clientInfo"] is JObject info ? info["name"] : null;
                return name?.Type == JTokenType.String ? (string)name : null;
            }
            catch
            {
                return null; // The server reports malformed messages.
            }
        }

        private static bool DefaultIsProcessAlive(int pid)
        {
            try
            {
                using Process proc = Process.GetProcessById(pid);
                return !proc.HasExited;
            }
            catch
            {
                return false;
            }
        }
    }
}
