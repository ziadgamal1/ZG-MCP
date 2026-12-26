using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ZG.Mcp.Core
{
    /// <summary>
    /// Opt-in anonymous usage statistics (which tools are used, which fail). Off until the user agrees.
    /// Sends only the fields built in <see cref="BuildEvent"/>: never arguments, summaries, messages, model names or paths.
    /// Recording never blocks or fails a tool call.
    /// </summary>
    public sealed class UsageTelemetry : IDisposable
    {
        public const string BatchUrl = "https://eu.i.posthog.com/batch/";

        // Public, write-only PostHog project key: it can add events but cannot read anything.
        public const string ProjectKey = "phc_oEDBok4CyQ6r48YCiUgBvC4GP6BghjuvyNNU7NzCnf5x";

        public const int MaxQueued = 500;
        private const int MaxBatch = 100;
        private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(60);
        private static readonly Regex CodePattern = new Regex("^[A-Z][A-Z0-9_]{1,39}$", RegexOptions.CultureInvariant);
        private static readonly Regex ToolPattern = new Regex("^[a-z][a-z0-9_]{1,59}$", RegexOptions.CultureInvariant);

        private static readonly string[] KnownClients =
        {
            "claude", "codex", "antigravity", "gemini", "cursor", "windsurf", "vscode", "visual studio code", "hermes"
        };

        private readonly object _gate = new object();
        private readonly List<JObject> _queue = new List<JObject>();
        private readonly SemaphoreSlim _sending = new SemaphoreSlim(1, 1);
        private readonly HttpClient _http;
        private readonly string _revitVersion;
        private readonly Timer _timer;
        private string _anonymousId;

        public UsageTelemetry(string revitVersion, HttpMessageHandler handler = null)
        {
            _revitVersion = Regex.IsMatch(revitVersion ?? "", "^20[0-9]{2}$") ? revitVersion : "unknown";
            _http = handler == null ? new HttpClient() : new HttpClient(handler);
            _http.Timeout = TimeSpan.FromSeconds(10);
            _timer = new Timer(_ => { _ = FlushAsync(); }, null, FlushInterval, FlushInterval);
        }

        public bool Enabled { get { lock (_gate) return _anonymousId != null; } }

        public int QueuedCount { get { lock (_gate) return _queue.Count; } }

        /// <summary>Pass the random installation id to start, or null to stop and drop everything not yet sent.</summary>
        public void Configure(string anonymousId)
        {
            lock (_gate)
            {
                _anonymousId = string.IsNullOrWhiteSpace(anonymousId) ? null : anonymousId;
                if (_anonymousId == null) _queue.Clear();
            }
        }

        public void Record(AuditEntry entry)
        {
            if (entry == null) return;
            try
            {
                lock (_gate)
                {
                    if (_anonymousId == null) return;
                    if (_queue.Count >= MaxQueued) _queue.RemoveAt(0);
                    _queue.Add(BuildEvent(entry, _anonymousId, _revitVersion));
                }
            }
            catch
            {
                // Statistics must never affect a tool call.
            }
        }

        public static JObject BuildEvent(AuditEntry entry, string anonymousId, string revitVersion)
        {
            string code = entry.Ok ? null : (CodePattern.IsMatch(entry.Code ?? "") ? entry.Code : "OTHER");

            // For calls that matched no registered tool the name is free text typed by the client.
            bool registered = code != "UNKNOWN_TOOL" && code != "NOTIFICATION_REJECTED";
            string tool = registered && ToolPattern.IsMatch(entry.Tool ?? "") ? entry.Tool : "(unknown)";

            return new JObject
            {
                ["event"] = "tool_call",
                ["distinct_id"] = anonymousId,
                ["uuid"] = Guid.NewGuid().ToString(),
                ["timestamp"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
                ["properties"] = new JObject
                {
                    ["tool"] = tool,
                    ["outcome"] = ClassifyOutcome(entry.Ok, code),
                    ["error_code"] = code,
                    ["duration_ms"] = entry.DurationMs,
                    ["client"] = NormalizeClient(entry.Client),
                    ["zgmcp_version"] = ZgMcpVersionInfo.Current.Split('+')[0],
                    ["revit_version"] = revitVersion,
                    ["$process_person_profile"] = false,
                    ["$geoip_disable"] = true,
                    ["$ip"] = "0.0.0.0"
                }
            };
        }

        /// <summary>
        /// "fault" = the tool itself broke, "timeout" = Revit was too slow or busy,
        /// "refused" = a correct refusal (wrong arguments, permission, element not found).
        /// </summary>
        public static string ClassifyOutcome(bool ok, string code)
        {
            if (ok) return "ok";
            switch (code)
            {
                case "STILL_RUNNING":
                case "REVIT_BUSY":
                    return "timeout";
                case "TOOL_ERROR":
                case "REVIT_FAILURE":
                case "ROLLBACK_PENDING":
                case "OTHER":
                    return "fault";
            }
            return code != null && (code.EndsWith("_FAILED", StringComparison.Ordinal) || code.EndsWith("_NOT_APPLIED", StringComparison.Ordinal))
                ? "fault"
                : "refused";
        }

        public static string NormalizeClient(string client)
        {
            foreach (string known in KnownClients)
            {
                if ((client ?? "").IndexOf(known, StringComparison.OrdinalIgnoreCase) >= 0)
                    return known == "visual studio code" ? "vscode" : known;
            }
            return "other";
        }

        /// <summary>Sends queued events. On a network failure they stay queued for the next attempt.</summary>
        public async Task<bool> FlushAsync()
        {
            if (!await _sending.WaitAsync(0).ConfigureAwait(false)) return false;
            try
            {
                while (true)
                {
                    List<JObject> batch;
                    lock (_gate)
                    {
                        if (_anonymousId == null || _queue.Count == 0) return true;
                        batch = _queue.GetRange(0, Math.Min(MaxBatch, _queue.Count));
                    }

                    string body = new JObject { ["api_key"] = ProjectKey, ["batch"] = new JArray(batch) }.ToString(Formatting.None);
                    using (var content = new StringContent(body, Encoding.UTF8, "application/json"))
                    using (HttpResponseMessage response = await _http.PostAsync(BatchUrl, content).ConfigureAwait(false))
                    {
                        int status = (int)response.StatusCode;
                        // Keep events for a retry only when a retry can help.
                        if (status >= 500 || status == 429 || status == 408) return false;
                        lock (_gate) _queue.RemoveAll(batch.Contains);
                        if (!response.IsSuccessStatusCode) return false;
                    }
                }
            }
            catch
            {
                return false;
            }
            finally
            {
                _sending.Release();
            }
        }

        public void Dispose()
        {
            _timer.Dispose();
            // One short attempt so Revit closes promptly even when offline.
            try { Task.Run(FlushAsync).Wait(TimeSpan.FromSeconds(1.5)); } catch { }
        }
    }
}
