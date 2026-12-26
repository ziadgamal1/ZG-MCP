using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace ZG.Mcp.Core.Clients
{
    /// <summary>
    /// Detects installed AI apps and safely connects/disconnects the 'zg-revit' MCP entry
    /// with timestamped backups and atomic UTF-8 (no BOM) writes. Pure file IO; no Revit API.
    /// </summary>
    public sealed class ClientConnector
    {
        public const string ServerName = "zg-revit";

        private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        private readonly ClientEnvironment _env;
        private readonly List<ClientAppDefinition> _apps;
        private readonly Dictionary<string, string> _restartSignatures =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public ClientConnector(ClientEnvironment environment = null)
        {
            _env = environment ?? ClientEnvironment.Current();
            _apps = BuildDefaultCatalog();
        }

        public IReadOnlyList<ClientAppDefinition> Apps => _apps;

        public bool TryGetApp(string appId, out ClientAppDefinition app)
        {
            app = _apps.FirstOrDefault(a => a.Id.Equals(appId, StringComparison.OrdinalIgnoreCase));
            return app != null;
        }

        public List<ClientAppState> GetAllStates()
        {
            var list = new List<ClientAppState>(_apps.Count);
            foreach (ClientAppDefinition app in _apps)
            {
                list.Add(GetState(app));
            }
            return list;
        }

        public ClientAppState GetState(string appId)
        {
            if (!TryGetApp(appId, out ClientAppDefinition app))
                throw new ArgumentException($"Unknown app id '{appId}'.", nameof(appId));
            return GetState(app);
        }

        public ClientAppState GetState(ClientAppDefinition app)
        {
            string configPath = app.ResolveConfigPath(_env);
            bool installed = app.DetectInstalled(_env);
            if (!installed)
            {
                return new ClientAppState
                {
                    Id = app.Id,
                    DisplayName = app.DisplayName,
                    Badge = app.Badge,
                    ConfigPath = configPath,
                    Status = ClientConnectionStatus.NotInstalled,
                    Message = $"{app.DisplayName} was not detected on this computer."
                };
            }

            if (!File.Exists(configPath))
            {
                _restartSignatures.Remove(app.Id);
                return new ClientAppState
                {
                    Id = app.Id,
                    DisplayName = app.DisplayName,
                    Badge = app.Badge,
                    ConfigPath = configPath,
                    Status = ClientConnectionStatus.NotConnected,
                    Message = "Ready to connect."
                };
            }

            string content;
            try
            {
                content = File.ReadAllText(configPath, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                return new ClientAppState
                {
                    Id = app.Id,
                    DisplayName = app.DisplayName,
                    Badge = app.Badge,
                    ConfigPath = configPath,
                    Status = ClientConnectionStatus.ConfigError,
                    Message = "Could not read config file: " + ex.Message
                };
            }

            if (!TryInspectByFormat(app.Format, content, out bool isConnected, out string parseError))
            {
                return new ClientAppState
                {
                    Id = app.Id,
                    DisplayName = app.DisplayName,
                    Badge = app.Badge,
                    ConfigPath = configPath,
                    Status = ClientConnectionStatus.ConfigError,
                    Message = parseError ?? "Config file has errors, open it."
                };
            }

            if (!isConnected)
            {
                _restartSignatures.Remove(app.Id);
                return new ClientAppState
                {
                    Id = app.Id,
                    DisplayName = app.DisplayName,
                    Badge = app.Badge,
                    ConfigPath = configPath,
                    Status = ClientConnectionStatus.NotConnected,
                    Message = "Ready to connect."
                };
            }

            // Check whether the app process is still the same instance running when we connected.
            if (_restartSignatures.TryGetValue(app.Id, out string savedSig) && !string.IsNullOrEmpty(savedSig))
            {
                string currentSig = _env.GetRunningProcessSignature?.Invoke(app.ProcessNames);
                if (!string.IsNullOrEmpty(currentSig) && string.Equals(savedSig, currentSig, StringComparison.Ordinal))
                {
                    return new ClientAppState
                    {
                        Id = app.Id,
                        DisplayName = app.DisplayName,
                        Badge = app.Badge,
                        ConfigPath = configPath,
                        Status = ClientConnectionStatus.NeedsRestart,
                        Message = $"Restart {app.DisplayName} to load ZG MCP."
                    };
                }

                // Process restarted or closed since connect -> clear pending restart flag.
                _restartSignatures.Remove(app.Id);
            }

            return new ClientAppState
            {
                Id = app.Id,
                DisplayName = app.DisplayName,
                Badge = app.Badge,
                ConfigPath = configPath,
                Status = ClientConnectionStatus.Connected,
                Message = $"Connected ({ServerName})."
            };
        }

        public ClientOperationResult Connect(string appId)
        {
            if (!TryGetApp(appId, out ClientAppDefinition app))
            {
                return new ClientOperationResult
                {
                    Ok = false,
                    AppId = appId,
                    DisplayName = appId,
                    Status = ClientConnectionStatus.NotInstalled,
                    Message = $"Unknown AI app '{appId}'."
                };
            }

            string configPath = app.ResolveConfigPath(_env);
            if (!app.DetectInstalled(_env))
            {
                return new ClientOperationResult
                {
                    Ok = false,
                    AppId = app.Id,
                    DisplayName = app.DisplayName,
                    ConfigPath = configPath,
                    Status = ClientConnectionStatus.NotInstalled,
                    Message = $"{app.DisplayName} is not installed on this computer."
                };
            }

            bool existed = File.Exists(configPath);
            string existingContent = string.Empty;
            if (existed)
            {
                try
                {
                    existingContent = File.ReadAllText(configPath, Encoding.UTF8);
                }
                catch (Exception ex)
                {
                    return new ClientOperationResult
                    {
                        Ok = false,
                        AppId = app.Id,
                        DisplayName = app.DisplayName,
                        ConfigPath = configPath,
                        Status = ClientConnectionStatus.ConfigError,
                        Message = "Could not read config file: " + ex.Message
                    };
                }
            }

            if (!TryMergeByFormat(app.Format, existingContent, _env.ShimExecutablePath, out string updated, out string parseError))
            {
                return new ClientOperationResult
                {
                    Ok = false,
                    AppId = app.Id,
                    DisplayName = app.DisplayName,
                    ConfigPath = configPath,
                    Status = ClientConnectionStatus.ConfigError,
                    Message = $"Config file has errors, open it ({parseError})"
                };
            }

            string backupPath = null;
            try
            {
                if (existed)
                {
                    backupPath = CreateBackup(configPath, _env.UtcNow());
                }
                AtomicWriteUtf8NoBom(configPath, updated);
            }
            catch (Exception ex)
            {
                return new ClientOperationResult
                {
                    Ok = false,
                    AppId = app.Id,
                    DisplayName = app.DisplayName,
                    ConfigPath = configPath,
                    BackupPath = backupPath,
                    Status = ClientConnectionStatus.ConfigError,
                    Message = "Failed to write config file: " + ex.Message
                };
            }

            string runningSig = _env.GetRunningProcessSignature?.Invoke(app.ProcessNames);
            ClientConnectionStatus finalStatus;
            if (!string.IsNullOrEmpty(runningSig))
            {
                _restartSignatures[app.Id] = runningSig;
                finalStatus = ClientConnectionStatus.NeedsRestart;
            }
            else
            {
                _restartSignatures.Remove(app.Id);
                finalStatus = ClientConnectionStatus.Connected;
            }

            return new ClientOperationResult
            {
                Ok = true,
                AppId = app.Id,
                DisplayName = app.DisplayName,
                ConfigPath = configPath,
                BackupPath = backupPath,
                Status = finalStatus,
                Message = $"Restart {app.DisplayName} to load ZG MCP."
            };
        }

        public ClientOperationResult Disconnect(string appId)
        {
            if (!TryGetApp(appId, out ClientAppDefinition app))
            {
                return new ClientOperationResult
                {
                    Ok = false,
                    AppId = appId,
                    DisplayName = appId,
                    Status = ClientConnectionStatus.NotInstalled,
                    Message = $"Unknown AI app '{appId}'."
                };
            }

            string configPath = app.ResolveConfigPath(_env);
            if (!File.Exists(configPath))
            {
                _restartSignatures.Remove(app.Id);
                return new ClientOperationResult
                {
                    Ok = true,
                    AppId = app.Id,
                    DisplayName = app.DisplayName,
                    ConfigPath = configPath,
                    Status = app.DetectInstalled(_env) ? ClientConnectionStatus.NotConnected : ClientConnectionStatus.NotInstalled,
                    Message = $"{app.DisplayName} is already disconnected."
                };
            }

            string existingContent;
            try
            {
                existingContent = File.ReadAllText(configPath, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                return new ClientOperationResult
                {
                    Ok = false,
                    AppId = app.Id,
                    DisplayName = app.DisplayName,
                    ConfigPath = configPath,
                    Status = ClientConnectionStatus.ConfigError,
                    Message = "Could not read config file: " + ex.Message
                };
            }

            if (!TryRemoveByFormat(app.Format, existingContent, out string updated, out bool changed, out string parseError))
            {
                return new ClientOperationResult
                {
                    Ok = false,
                    AppId = app.Id,
                    DisplayName = app.DisplayName,
                    ConfigPath = configPath,
                    Status = ClientConnectionStatus.ConfigError,
                    Message = $"Config file has errors, open it ({parseError})"
                };
            }

            string backupPath = null;
            if (changed)
            {
                try
                {
                    backupPath = CreateBackup(configPath, _env.UtcNow());
                    AtomicWriteUtf8NoBom(configPath, updated);
                }
                catch (Exception ex)
                {
                    return new ClientOperationResult
                    {
                        Ok = false,
                        AppId = app.Id,
                        DisplayName = app.DisplayName,
                        ConfigPath = configPath,
                        BackupPath = backupPath,
                        Status = ClientConnectionStatus.ConfigError,
                        Message = "Failed to update config file: " + ex.Message
                    };
                }
            }

            _restartSignatures.Remove(app.Id);
            return new ClientOperationResult
            {
                Ok = true,
                AppId = app.Id,
                DisplayName = app.DisplayName,
                ConfigPath = configPath,
                BackupPath = backupPath,
                Status = ClientConnectionStatus.NotConnected,
                Message = changed
                    ? $"Disconnected ZG MCP from {app.DisplayName}."
                    : $"{app.DisplayName} was already disconnected."
            };
        }

        public List<ClientOperationResult> ConnectAllDetected()
        {
            var results = new List<ClientOperationResult>();
            foreach (ClientAppDefinition app in _apps)
            {
                if (!app.DetectInstalled(_env)) continue;
                results.Add(Connect(app.Id));
            }
            return results;
        }

        private static bool TryInspectByFormat(ClientConfigFormat format, string content, out bool isConnected, out string error)
        {
            switch (format)
            {
                case ClientConfigFormat.JsonMcpServers:
                case ClientConfigFormat.JsonMcpServersStdioType:
                    return JsonConfigEditor.TryInspect(content, "mcpServers", ServerName, out isConnected, out error);
                case ClientConfigFormat.JsonServersStdioType:
                    return JsonConfigEditor.TryInspect(content, "servers", ServerName, out isConnected, out error);
                case ClientConfigFormat.TomlCodex:
                    return TomlConfigEditor.TryInspect(content, ServerName, out isConnected, out error);
                case ClientConfigFormat.YamlHermes:
                    return YamlConfigEditor.TryInspect(content, "mcp_servers", ServerName, out isConnected, out error);
                default:
                    isConnected = false;
                    error = "Unsupported config format.";
                    return false;
            }
        }

        private static bool TryMergeByFormat(ClientConfigFormat format, string content, string shimPath, out string updated, out string error)
        {
            switch (format)
            {
                case ClientConfigFormat.JsonMcpServers:
                    return JsonConfigEditor.TryMerge(content, "mcpServers", ServerName, shimPath, false, out updated, out error);
                case ClientConfigFormat.JsonMcpServersStdioType:
                    return JsonConfigEditor.TryMerge(content, "mcpServers", ServerName, shimPath, true, out updated, out error);
                case ClientConfigFormat.JsonServersStdioType:
                    return JsonConfigEditor.TryMerge(content, "servers", ServerName, shimPath, true, out updated, out error);
                case ClientConfigFormat.TomlCodex:
                    return TomlConfigEditor.TryMerge(content, ServerName, shimPath, out updated, out error);
                case ClientConfigFormat.YamlHermes:
                    return YamlConfigEditor.TryMerge(content, "mcp_servers", ServerName, shimPath, out updated, out error);
                default:
                    updated = null;
                    error = "Unsupported config format.";
                    return false;
            }
        }

        private static bool TryRemoveByFormat(ClientConfigFormat format, string content, out string updated, out bool changed, out string error)
        {
            switch (format)
            {
                case ClientConfigFormat.JsonMcpServers:
                case ClientConfigFormat.JsonMcpServersStdioType:
                    return JsonConfigEditor.TryRemove(content, "mcpServers", ServerName, out updated, out changed, out error);
                case ClientConfigFormat.JsonServersStdioType:
                    return JsonConfigEditor.TryRemove(content, "servers", ServerName, out updated, out changed, out error);
                case ClientConfigFormat.TomlCodex:
                    return TomlConfigEditor.TryRemove(content, ServerName, out updated, out changed, out error);
                case ClientConfigFormat.YamlHermes:
                    return YamlConfigEditor.TryRemove(content, "mcp_servers", ServerName, out updated, out changed, out error);
                default:
                    updated = content;
                    changed = false;
                    error = "Unsupported config format.";
                    return false;
            }
        }

        private static string CreateBackup(string configPath, DateTime utcNow)
        {
            string stamp = utcNow.ToString("yyyyMMdd-HHmmss");
            string backupPath = $"{configPath}.zgbak-{stamp}";
            int suffix = 1;
            while (File.Exists(backupPath))
            {
                backupPath = $"{configPath}.zgbak-{stamp}-{suffix++}";
            }
            File.Copy(configPath, backupPath, overwrite: false);
            return backupPath;
        }

        private static void AtomicWriteUtf8NoBom(string targetPath, string content)
        {
            string dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            string tempPath = targetPath + ".zgtmp." + Guid.NewGuid().ToString("N");
            File.WriteAllText(tempPath, content, Utf8NoBom);

            // Antivirus or the app itself can hold the file open for a moment, so retry briefly.
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    if (File.Exists(targetPath))
                        File.Replace(tempPath, targetPath, destinationBackupFileName: null);
                    else
                        File.Move(tempPath, targetPath);
                    return;
                }
                catch (Exception ex) when (attempt < 6 && (ex is IOException || ex is UnauthorizedAccessException))
                {
                    System.Threading.Thread.Sleep(40 * attempt);
                }
            }
        }

        private static string ResolveClaudeDesktopConfigPath(ClientEnvironment env)
        {
            string msixDir = FindClaudeMsixRoamingDir(env);
            string standardDir = Path.Combine(env.AppData ?? string.Empty, "Claude");
            string standardConfig = Path.Combine(standardDir, "claude_desktop_config.json");

            if (!string.IsNullOrEmpty(msixDir))
            {
                string msixConfig = Path.Combine(msixDir, "claude_desktop_config.json");
                if (File.Exists(msixConfig) || !Directory.Exists(standardDir))
                    return msixConfig;
            }

            return standardConfig;
        }

        private static string FindClaudeMsixRoamingDir(ClientEnvironment env)
        {
            try
            {
                string packagesRoot = Path.Combine(env.LocalAppData ?? string.Empty, "Packages");
                if (!Directory.Exists(packagesRoot)) return null;

                foreach (string pkgDir in Directory.GetDirectories(packagesRoot, "Claude_*"))
                {
                    string candidate = Path.Combine(pkgDir, "LocalCache", "Roaming", "Claude");
                    if (Directory.Exists(candidate))
                        return candidate;
                    return candidate; // Package exists even before first config write
                }
            }
            catch { }
            return null;
        }

        private static string ResolveHermesConfigPath(ClientEnvironment env)
        {
            if (!string.IsNullOrWhiteSpace(env.HermesHome))
            {
                return Path.Combine(env.HermesHome, "config.yaml");
            }

            if (!string.IsNullOrWhiteSpace(env.DefaultHermesHome))
            {
                string defaultPath = Path.Combine(env.DefaultHermesHome, "config.yaml");
                if (File.Exists(defaultPath))
                    return defaultPath;
            }

            return Path.Combine(env.UserProfile ?? string.Empty, ".hermes", "config.yaml");
        }

        private static List<ClientAppDefinition> BuildDefaultCatalog()
        {
            return new List<ClientAppDefinition>
            {
                new ClientAppDefinition
                {
                    Id = "claude-desktop",
                    DisplayName = "Claude Desktop",
                    Badge = "CD",
                    Format = ClientConfigFormat.JsonMcpServers,
                    ProcessNames = new[] { "Claude" },
                    ResolveConfigPath = ResolveClaudeDesktopConfigPath,
                    DetectInstalled = env =>
                        Directory.Exists(Path.Combine(env.AppData ?? string.Empty, "Claude")) ||
                        !string.IsNullOrEmpty(FindClaudeMsixRoamingDir(env)) ||
                        File.Exists(Path.Combine(env.LocalAppData ?? string.Empty, "AnthropicClaude", "claude.exe")) ||
                        File.Exists(Path.Combine(env.LocalAppData ?? string.Empty, "Programs", "claude", "Claude.exe"))
                },
                new ClientAppDefinition
                {
                    Id = "claude-code",
                    DisplayName = "Claude Code",
                    Badge = "CC",
                    Format = ClientConfigFormat.JsonMcpServersStdioType,
                    ProcessNames = new[] { "claude" },
                    ResolveConfigPath = env => Path.Combine(env.UserProfile ?? string.Empty, ".claude.json"),
                    DetectInstalled = env =>
                        File.Exists(Path.Combine(env.UserProfile ?? string.Empty, ".claude.json")) ||
                        Directory.Exists(Path.Combine(env.UserProfile ?? string.Empty, ".claude")) ||
                        File.Exists(Path.Combine(env.UserProfile ?? string.Empty, ".local", "bin", "claude.exe")) ||
                        File.Exists(Path.Combine(env.AppData ?? string.Empty, "npm", "claude.cmd")) ||
                        env.ExistsOnPath("claude.exe", "claude.cmd", "claude")
                },
                new ClientAppDefinition
                {
                    Id = "antigravity",
                    DisplayName = "Antigravity (agy)",
                    Badge = "AG",
                    Format = ClientConfigFormat.JsonMcpServers,
                    ProcessNames = new[] { "agy" },
                    ResolveConfigPath = env => Path.Combine(env.UserProfile ?? string.Empty, ".gemini", "config", "mcp_config.json"),
                    DetectInstalled = env =>
                        File.Exists(Path.Combine(env.UserProfile ?? string.Empty, ".gemini", "config", "mcp_config.json")) ||
                        Directory.Exists(Path.Combine(env.UserProfile ?? string.Empty, ".gemini", "config")) ||
                        File.Exists(Path.Combine(env.LocalAppData ?? string.Empty, "agy", "bin", "agy.exe")) ||
                        env.ExistsOnPath("agy.exe", "agy.cmd", "agy")
                },
                new ClientAppDefinition
                {
                    Id = "antigravity-ide",
                    DisplayName = "Antigravity IDE",
                    Badge = "AI",
                    Format = ClientConfigFormat.JsonMcpServers,
                    ProcessNames = new[] { "Antigravity" },
                    ResolveConfigPath = env => Path.Combine(env.UserProfile ?? string.Empty, ".gemini", "antigravity", "mcp_config.json"),
                    DetectInstalled = env =>
                        File.Exists(Path.Combine(env.UserProfile ?? string.Empty, ".gemini", "antigravity", "mcp_config.json")) ||
                        Directory.Exists(Path.Combine(env.UserProfile ?? string.Empty, ".gemini", "antigravity")) ||
                        File.Exists(Path.Combine(env.LocalAppData ?? string.Empty, "Programs", "antigravity", "Antigravity.exe"))
                },
                new ClientAppDefinition
                {
                    Id = "gemini-cli",
                    DisplayName = "Gemini CLI",
                    Badge = "GM",
                    Format = ClientConfigFormat.JsonMcpServers,
                    ProcessNames = new[] { "gemini" },
                    ResolveConfigPath = env => Path.Combine(env.UserProfile ?? string.Empty, ".gemini", "settings.json"),
                    DetectInstalled = env =>
                        File.Exists(Path.Combine(env.UserProfile ?? string.Empty, ".gemini", "settings.json")) ||
                        File.Exists(Path.Combine(env.AppData ?? string.Empty, "npm", "gemini.cmd")) ||
                        env.ExistsOnPath("gemini.exe", "gemini.cmd", "gemini")
                },
                new ClientAppDefinition
                {
                    Id = "cursor",
                    DisplayName = "Cursor",
                    Badge = "CU",
                    Format = ClientConfigFormat.JsonMcpServers,
                    ProcessNames = new[] { "Cursor" },
                    ResolveConfigPath = env => Path.Combine(env.UserProfile ?? string.Empty, ".cursor", "mcp.json"),
                    DetectInstalled = env =>
                        Directory.Exists(Path.Combine(env.UserProfile ?? string.Empty, ".cursor")) ||
                        File.Exists(Path.Combine(env.LocalAppData ?? string.Empty, "Programs", "cursor", "Cursor.exe")) ||
                        env.ExistsOnPath("cursor.exe", "cursor.cmd")
                },
                new ClientAppDefinition
                {
                    Id = "windsurf",
                    DisplayName = "Windsurf",
                    Badge = "WS",
                    Format = ClientConfigFormat.JsonMcpServers,
                    ProcessNames = new[] { "Windsurf" },
                    ResolveConfigPath = env => Path.Combine(env.UserProfile ?? string.Empty, ".codeium", "windsurf", "mcp_config.json"),
                    DetectInstalled = env =>
                        Directory.Exists(Path.Combine(env.UserProfile ?? string.Empty, ".codeium", "windsurf")) ||
                        File.Exists(Path.Combine(env.LocalAppData ?? string.Empty, "Programs", "windsurf", "Windsurf.exe")) ||
                        env.ExistsOnPath("windsurf.exe", "windsurf.cmd")
                },
                new ClientAppDefinition
                {
                    Id = "vscode",
                    DisplayName = "VS Code (Copilot)",
                    Badge = "VS",
                    Format = ClientConfigFormat.JsonServersStdioType,
                    ProcessNames = new[] { "Code" },
                    ResolveConfigPath = env => Path.Combine(env.AppData ?? string.Empty, "Code", "User", "mcp.json"),
                    DetectInstalled = env =>
                        Directory.Exists(Path.Combine(env.AppData ?? string.Empty, "Code", "User")) ||
                        File.Exists(Path.Combine(env.LocalAppData ?? string.Empty, "Programs", "Microsoft VS Code", "Code.exe")) ||
                        File.Exists(Path.Combine(env.ProgramFiles ?? string.Empty, "Microsoft VS Code", "Code.exe")) ||
                        env.ExistsOnPath("code.cmd", "code.exe")
                },
                new ClientAppDefinition
                {
                    Id = "codex",
                    DisplayName = "OpenAI Codex",
                    Badge = "CX",
                    Format = ClientConfigFormat.TomlCodex,
                    ProcessNames = new[] { "codex" },
                    ResolveConfigPath = env => Path.Combine(env.UserProfile ?? string.Empty, ".codex", "config.toml"),
                    DetectInstalled = env =>
                        Directory.Exists(Path.Combine(env.UserProfile ?? string.Empty, ".codex")) ||
                        File.Exists(Path.Combine(env.AppData ?? string.Empty, "npm", "codex.cmd")) ||
                        env.ExistsOnPath("codex.exe", "codex.cmd", "codex")
                },
                new ClientAppDefinition
                {
                    Id = "hermes",
                    DisplayName = "Hermes",
                    Badge = "HM",
                    Format = ClientConfigFormat.YamlHermes,
                    ProcessNames = new[] { "hermes" },
                    ResolveConfigPath = ResolveHermesConfigPath,
                    DetectInstalled = env =>
                        (!string.IsNullOrWhiteSpace(env.HermesHome) && Directory.Exists(env.HermesHome)) ||
                        (!string.IsNullOrWhiteSpace(env.DefaultHermesHome) && File.Exists(Path.Combine(env.DefaultHermesHome, "config.yaml"))) ||
                        Directory.Exists(Path.Combine(env.UserProfile ?? string.Empty, ".hermes")) ||
                        env.ExistsOnPath("hermes.exe", "hermes.cmd", "hermes")
                }
            };
        }
    }
}
