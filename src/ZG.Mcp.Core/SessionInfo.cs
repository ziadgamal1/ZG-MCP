using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;

namespace ZG.Mcp.Core
{
    public sealed class SessionInfo
    {
        [JsonProperty("pid")]
        public int Pid { get; set; }

        [JsonProperty("revitVersion")]
        public string RevitVersion { get; set; }

        [JsonProperty("port")]
        public int Port { get; set; }

        [JsonProperty("token")]
        public string Token { get; set; }

        [JsonProperty("documents")]
        public List<string> Documents { get; set; } = new List<string>();

        [JsonProperty("startedUtc")]
        public string StartedUtc { get; set; }
    }

    public static class SessionStore
    {
        public const string SessionsDirEnvVar = "ZG_MCP_SESSIONS_DIR";

        public static string GetSessionsDirectory(string overrideDir = null)
        {
            if (!string.IsNullOrWhiteSpace(overrideDir))
                return overrideDir;

            string env = Environment.GetEnvironmentVariable(SessionsDirEnvVar);
            if (!string.IsNullOrWhiteSpace(env))
                return env;

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, "ZG-MCP", "sessions");
        }

        public static string GetSessionFilePath(int pid, string sessionsDir = null)
        {
            return Path.Combine(GetSessionsDirectory(sessionsDir), $"{pid}.json");
        }

        public static string WriteSession(SessionInfo session, string sessionsDir = null)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));

            string dir = GetSessionsDirectory(sessionsDir);
            Directory.CreateDirectory(dir);

            string target = Path.Combine(dir, $"{session.Pid}.json");
            string temp = target + ".tmp." + Guid.NewGuid().ToString("N");
            string json = JsonConvert.SerializeObject(session, Formatting.Indented);

            File.WriteAllText(temp, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            if (File.Exists(target))
                File.Delete(target);
            File.Move(temp, target);

            return target;
        }

        public static void DeleteSession(int pid, string sessionsDir = null)
        {
            try
            {
                string path = GetSessionFilePath(pid, sessionsDir);
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // Best-effort cleanup
            }
        }

        public static SessionInfo TryReadSession(string filePath)
        {
            try
            {
                if (!File.Exists(filePath)) return null;
                string json = File.ReadAllText(filePath, Encoding.UTF8);
                var session = JsonConvert.DeserializeObject<SessionInfo>(json);
                if (session == null || session.Pid <= 0 || session.Port <= 0 || string.IsNullOrEmpty(session.Token))
                    return null;
                return session;
            }
            catch
            {
                return null;
            }
        }
    }
}
