using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace ZG.Mcp.Core.Clients
{
    public enum ClientConfigFormat
    {
        JsonMcpServers,
        JsonMcpServersStdioType,
        JsonServersStdioType,
        TomlCodex,
        YamlHermes
    }

    public enum ClientConnectionStatus
    {
        NotInstalled,
        NotConnected,
        Connected,
        NeedsRestart,
        ConfigError
    }

    public sealed class ClientEnvironment
    {
        public string UserProfile { get; set; }
        public string AppData { get; set; }
        public string LocalAppData { get; set; }
        public string ProgramFiles { get; set; }
        public string HermesHome { get; set; }
        public string DefaultHermesHome { get; set; }
        public string PathEnv { get; set; }
        public string ShimExecutablePath { get; set; }
        public Func<string[], string> GetRunningProcessSignature { get; set; }
        public Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

        public static ClientEnvironment Current()
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return new ClientEnvironment
            {
                UserProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                AppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                LocalAppData = localAppData,
                ProgramFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                HermesHome = Environment.GetEnvironmentVariable("HERMES_HOME"),
                DefaultHermesHome = @"D:\Hermes\home",
                PathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty,
                ShimExecutablePath = Path.Combine(localAppData, "ZG-MCP", "bin", "zg-mcp.exe"),
                GetRunningProcessSignature = DefaultProcessSignature
            };
        }

        public bool ExistsOnPath(params string[] executableNames)
        {
            if (string.IsNullOrWhiteSpace(PathEnv) || executableNames == null) return false;
            string[] dirs = PathEnv.Split(new[] { Path.PathSeparator }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string dir in dirs)
            {
                string trimmed = dir.Trim().Trim('"');
                if (string.IsNullOrEmpty(trimmed)) continue;
                foreach (string exe in executableNames)
                {
                    try
                    {
                        if (File.Exists(Path.Combine(trimmed, exe)))
                            return true;
                    }
                    catch { }
                }
            }
            return false;
        }

        private static string DefaultProcessSignature(string[] processNames)
        {
            if (processNames == null || processNames.Length == 0) return null;
            var tokens = new List<string>();
            foreach (string name in processNames)
            {
                try
                {
                    Process[] procs = Process.GetProcessesByName(name);
                    foreach (Process p in procs)
                    {
                        try
                        {
                            tokens.Add($"{p.ProcessName}:{p.Id}");
                        }
                        finally
                        {
                            p.Dispose();
                        }
                    }
                }
                catch { }
            }

            if (tokens.Count == 0) return null;
            tokens.Sort(StringComparer.Ordinal);
            return string.Join(",", tokens);
        }
    }

    public sealed class ClientAppDefinition
    {
        public string Id { get; set; }
        public string DisplayName { get; set; }
        public string Badge { get; set; }
        public ClientConfigFormat Format { get; set; }
        public string[] ProcessNames { get; set; } = Array.Empty<string>();
        public Func<ClientEnvironment, string> ResolveConfigPath { get; set; }
        public Func<ClientEnvironment, bool> DetectInstalled { get; set; }
    }

    public sealed class ClientAppState
    {
        public string Id { get; set; }
        public string DisplayName { get; set; }
        public string Badge { get; set; }
        public string ConfigPath { get; set; }
        public ClientConnectionStatus Status { get; set; }
        public string Message { get; set; }
        public bool IsInstalled => Status != ClientConnectionStatus.NotInstalled;
        public bool IsConnected => Status == ClientConnectionStatus.Connected || Status == ClientConnectionStatus.NeedsRestart;
        public bool HasConfigError => Status == ClientConnectionStatus.ConfigError;

        public string StatusLabel
        {
            get
            {
                switch (Status)
                {
                    case ClientConnectionStatus.Connected: return "Connected";
                    case ClientConnectionStatus.NotConnected: return "Not connected";
                    case ClientConnectionStatus.NotInstalled: return "Not installed";
                    case ClientConnectionStatus.NeedsRestart: return "Needs restart";
                    case ClientConnectionStatus.ConfigError: return "Config file has errors, open it";
                    default: return Status.ToString();
                }
            }
        }
    }

    public sealed class ClientOperationResult
    {
        public bool Ok { get; set; }
        public string AppId { get; set; }
        public string DisplayName { get; set; }
        public ClientConnectionStatus Status { get; set; }
        public string Message { get; set; }
        public string ConfigPath { get; set; }
        public string BackupPath { get; set; }
    }
}
