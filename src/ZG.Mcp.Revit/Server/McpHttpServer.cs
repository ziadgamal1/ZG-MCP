using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ZG.Mcp.Core;

namespace ZG.Mcp.Revit.Server
{
    /// <summary>
    /// Streamable HTTP MCP server hosted inside Revit on http://127.0.0.1:&lt;free port&gt;/mcp.
    /// Enforces localhost-only binding, Origin validation, and per-session Bearer token auth.
    /// </summary>
    public sealed class McpHttpServer : IDisposable
    {
        private readonly McpServer _mcpServer;
        private readonly object _stateLock = new object();

        private HttpListener _listener;
        private CancellationTokenSource _cts;
        private Task _acceptTask;
        private SessionInfo _session;

        public bool IsRunning
        {
            get
            {
                lock (_stateLock) return _listener != null && _listener.IsListening;
            }
        }

        public int Port
        {
            get
            {
                lock (_stateLock) return _session?.Port ?? 0;
            }
        }

        public string Token
        {
            get
            {
                lock (_stateLock) return _session?.Token;
            }
        }

        public DateTime? StartedUtc { get; private set; }

        public string EndpointUrl => Port > 0 ? $"http://127.0.0.1:{Port}/mcp" : null;

        public McpHttpServer(McpServer mcpServer)
        {
            _mcpServer = mcpServer ?? throw new ArgumentNullException(nameof(mcpServer));
        }

        public SessionInfo Start(string revitVersion, IReadOnlyList<string> openDocuments)
        {
            lock (_stateLock)
            {
                if (_listener != null && _listener.IsListening)
                    return _session;

                CleanupStaleSessions();

                HttpListener listener = null;
                int port = 0;
                Exception lastError = null;

                for (int attempt = 0; attempt < 10; attempt++)
                {
                    port = AllocateFreeLoopbackPort();
                    var candidate = new HttpListener();
                    candidate.Prefixes.Add($"http://127.0.0.1:{port}/");
                    try
                    {
                        candidate.Start();
                        listener = candidate;
                        break;
                    }
                    catch (Exception ex)
                    {
                        lastError = ex;
                        try { candidate.Close(); } catch { }
                    }
                }

                if (listener == null)
                    throw new InvalidOperationException("Failed to bind HttpListener on 127.0.0.1.", lastError);

                string token = GenerateToken();
                DateTime nowUtc = DateTime.UtcNow;
                int pid = Process.GetCurrentProcess().Id;

                var session = new SessionInfo
                {
                    Pid = pid,
                    RevitVersion = revitVersion ?? "unknown",
                    Port = port,
                    Token = token,
                    Documents = openDocuments != null ? new List<string>(openDocuments) : new List<string>(),
                    StartedUtc = nowUtc.ToString("O")
                };

                SessionStore.WriteSession(session);

                _listener = listener;
                _session = session;
                StartedUtc = nowUtc;
                _cts = new CancellationTokenSource();
                _acceptTask = Task.Run(() => AcceptLoopAsync(listener, _cts.Token));

                return session;
            }
        }

        public void UpdateDocuments(IReadOnlyList<string> openDocuments)
        {
            lock (_stateLock)
            {
                if (_session == null || _listener == null || !_listener.IsListening)
                    return;

                _session.Documents = openDocuments != null
                    ? new List<string>(openDocuments)
                    : new List<string>();

                try
                {
                    SessionStore.WriteSession(_session);
                }
                catch
                {
                    // Best effort
                }
            }
        }

        public void Stop()
        {
            HttpListener listener;
            CancellationTokenSource cts;
            int pid = Process.GetCurrentProcess().Id;

            lock (_stateLock)
            {
                listener = _listener;
                cts = _cts;
                _listener = null;
                _cts = null;
                _session = null;
                StartedUtc = null;
            }

            SessionStore.DeleteSession(pid);

            try { cts?.Cancel(); } catch { }
            try { listener?.Stop(); } catch { }
            try { listener?.Close(); } catch { }
            try { cts?.Dispose(); } catch { }
        }

        public void Dispose()
        {
            Stop();
        }

        private async Task AcceptLoopAsync(HttpListener listener, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await listener.GetContextAsync().ConfigureAwait(false);
                }
                catch (HttpListenerException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch
                {
                    if (ct.IsCancellationRequested) break;
                    continue;
                }

                _ = Task.Run(() => HandleContextAsync(context, ct), ct);
            }
        }

        private async Task HandleContextAsync(HttpListenerContext context, CancellationToken ct)
        {
            HttpListenerRequest req = context.Request;
            HttpListenerResponse res = context.Response;

            try
            {
                // 1. Origin check: reject any non-localhost Origin header (DNS rebinding / browser CSRF defense).
                string origin = req.Headers["Origin"];
                if (!string.IsNullOrEmpty(origin) && !IsLocalhostOrigin(origin))
                {
                    await WriteJsonAsync(res, 403, new JObject
                    {
                        ["ok"] = false,
                        ["error"] = "Forbidden: non-localhost Origin rejected."
                    }).ConfigureAwait(false);
                    return;
                }

                // 2. Bearer token authentication.
                string expectedToken = Token;
                string authHeader = req.Headers["Authorization"];
                if (!IsValidBearerToken(authHeader, expectedToken))
                {
                    res.Headers["WWW-Authenticate"] = "Bearer";
                    await WriteJsonAsync(res, 401, new JObject
                    {
                        ["ok"] = false,
                        ["error"] = "Unauthorized: missing or invalid bearer token."
                    }).ConfigureAwait(false);
                    return;
                }

                string path = (req.Url?.AbsolutePath ?? "/").TrimEnd('/');
                if (string.IsNullOrEmpty(path)) path = "/";

                if (path.Equals("/health", StringComparison.OrdinalIgnoreCase))
                {
                    if (!req.HttpMethod.Equals("GET", StringComparison.OrdinalIgnoreCase))
                    {
                        res.StatusCode = 405;
                        res.Close();
                        return;
                    }

                    SessionInfo current;
                    lock (_stateLock) current = _session;

                    await WriteJsonAsync(res, 200, new JObject
                    {
                        ["ok"] = true,
                        ["pid"] = current?.Pid ?? Process.GetCurrentProcess().Id,
                        ["revitVersion"] = current?.RevitVersion ?? "unknown",
                        ["startedUtc"] = current?.StartedUtc ?? string.Empty
                    }).ConfigureAwait(false);
                    return;
                }

                if (path.Equals("/mcp", StringComparison.OrdinalIgnoreCase))
                {
                    if (!req.HttpMethod.Equals("POST", StringComparison.OrdinalIgnoreCase))
                    {
                        res.StatusCode = 405;
                        res.Close();
                        return;
                    }

                    string body;
                    using (var reader = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8))
                    {
                        body = await reader.ReadToEndAsync().ConfigureAwait(false);
                    }

                    string clientHint = req.Headers["X-ZG-Client"];
                    string responseJson = await _mcpServer.HandleJsonAsync(body, clientHint, ct).ConfigureAwait(false);

                    if (responseJson == null)
                    {
                        // MCP Streamable HTTP: notifications return 202 Accepted with empty body.
                        res.StatusCode = 202;
                        res.ContentLength64 = 0;
                        res.Close();
                        return;
                    }

                    await WriteRawJsonAsync(res, 200, responseJson).ConfigureAwait(false);
                    return;
                }

                await WriteJsonAsync(res, 404, new JObject
                {
                    ["ok"] = false,
                    ["error"] = $"Unknown endpoint '{path}'. Use POST /mcp or GET /health."
                }).ConfigureAwait(false);
            }
            catch
            {
                try
                {
                    res.StatusCode = 500;
                    res.Close();
                }
                catch { }
            }
        }

        private static bool IsLocalhostOrigin(string origin)
        {
            if (!Uri.TryCreate(origin, UriKind.Absolute, out Uri uri))
                return false;

            if (!uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) &&
                !uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
                return false;

            string host = uri.Host;
            return host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                   host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                   host.Equals("::1", StringComparison.OrdinalIgnoreCase) ||
                   host.Equals("[::1]", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsValidBearerToken(string authHeader, string expectedToken)
        {
            if (string.IsNullOrEmpty(authHeader) || string.IsNullOrEmpty(expectedToken))
                return false;

            const string prefix = "Bearer ";
            if (!authHeader.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return false;

            string provided = authHeader.Substring(prefix.Length).Trim();
            return FixedTimeEquals(provided, expectedToken);
        }

        private static bool FixedTimeEquals(string a, string b)
        {
            if (a == null || b == null) return false;
            byte[] ba = Encoding.UTF8.GetBytes(a);
            byte[] bb = Encoding.UTF8.GetBytes(b);
            if (ba.Length != bb.Length) return false;

            int diff = 0;
            for (int i = 0; i < ba.Length; i++)
            {
                diff |= ba[i] ^ bb[i];
            }
            return diff == 0;
        }

        private static int AllocateFreeLoopbackPort()
        {
            var tcp = new TcpListener(IPAddress.Loopback, 0);
            try
            {
                tcp.Start();
                return ((IPEndPoint)tcp.LocalEndpoint).Port;
            }
            finally
            {
                tcp.Stop();
            }
        }

        private static string GenerateToken()
        {
            byte[] bytes = new byte[32];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(bytes);
            }
            var sb = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++)
                sb.Append(bytes[i].ToString("x2"));
            return sb.ToString();
        }

        private static void CleanupStaleSessions()
        {
            try
            {
                string dir = SessionStore.GetSessionsDirectory();
                if (!Directory.Exists(dir)) return;

                foreach (string file in Directory.GetFiles(dir, "*.json"))
                {
                    SessionInfo info = SessionStore.TryReadSession(file);
                    if (info == null || !IsProcessAlive(info.Pid))
                    {
                        try { File.Delete(file); } catch { }
                    }
                }
            }
            catch
            {
                // Best effort
            }
        }

        private static bool IsProcessAlive(int pid)
        {
            try
            {
                using (Process p = Process.GetProcessById(pid))
                {
                    return !p.HasExited;
                }
            }
            catch
            {
                return false;
            }
        }

        private static Task WriteJsonAsync(HttpListenerResponse res, int statusCode, JObject obj)
        {
            return WriteRawJsonAsync(res, statusCode, obj.ToString(Formatting.None));
        }

        private static async Task WriteRawJsonAsync(HttpListenerResponse res, int statusCode, string json)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            res.StatusCode = statusCode;
            res.ContentType = "application/json; charset=utf-8";
            res.ContentLength64 = bytes.Length;
            await res.OutputStream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
            res.Close();
        }
    }
}
