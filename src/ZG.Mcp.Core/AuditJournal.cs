using System;
using System.IO;
using System.Text;
using Newtonsoft.Json;

namespace ZG.Mcp.Core
{
    public sealed class AuditEntry
    {
        [JsonProperty("ts")]
        public string TimestampUtc { get; set; }

        [JsonProperty("client")]
        public string Client { get; set; }

        [JsonProperty("tool")]
        public string Tool { get; set; }

        [JsonProperty("ok")]
        public bool Ok { get; set; }

        [JsonProperty("code", NullValueHandling = NullValueHandling.Ignore)]
        public string Code { get; set; }

        [JsonProperty("durationMs")]
        public long DurationMs { get; set; }

        [JsonProperty("summary", NullValueHandling = NullValueHandling.Ignore)]
        public string Summary { get; set; }
    }

    public sealed class AuditJournal
    {
        private readonly object _sync = new object();
        private readonly string _filePath;

        public string FilePath => _filePath;

        public AuditJournal(string filePath = null)
        {
            _filePath = string.IsNullOrWhiteSpace(filePath)
                ? GetDefaultJournalPath()
                : filePath;
        }

        public static string GetDefaultJournalPath()
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, "ZG-MCP", "logs", "journal.jsonl");
        }

        public void Write(AuditEntry entry)
        {
            if (entry == null) return;
            if (string.IsNullOrEmpty(entry.TimestampUtc))
                entry.TimestampUtc = DateTime.UtcNow.ToString("O");

            string line = JsonConvert.SerializeObject(entry, Formatting.None);
            try
            {
                lock (_sync)
                {
                    string dir = Path.GetDirectoryName(_filePath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                        Directory.CreateDirectory(dir);

                    File.AppendAllText(_filePath, line + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch
            {
                // Best-effort audit logging: never fail a tool call on disk error.
            }
        }
    }
}
