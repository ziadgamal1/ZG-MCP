using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using ZG.Mcp.Core.Clients;

namespace ZG.Mcp.Shim
{
    /// <summary>
    /// Handles utility subcommands (connect / disconnect / list-apps) for the installer and IT scripts.
    /// Never reads stdin and never answers any MCP JSON-RPC method.
    /// </summary>
    public static class ClientCliCommands
    {
        public static bool IsSubcommand(string[] args)
        {
            if (args == null || args.Length == 0) return false;
            string cmd = args[0];
            return cmd.Equals("connect", StringComparison.OrdinalIgnoreCase) ||
                   cmd.Equals("disconnect", StringComparison.OrdinalIgnoreCase) ||
                   cmd.Equals("list-apps", StringComparison.OrdinalIgnoreCase);
        }

        public static int Execute(string[] args, TextWriter stdout, TextWriter stderr, ClientEnvironment env = null)
        {
            string cmd = args[0].ToLowerInvariant();
            var connector = new ClientConnector(env ?? ClientEnvironment.Current());

            if (cmd == "list-apps")
            {
                bool asJson = HasFlag(args, "--json");
                bool detectedOnly = HasFlag(args, "--detected");
                List<ClientAppState> states = connector.GetAllStates();
                if (detectedOnly)
                    states = states.FindAll(s => s.IsInstalled);

                if (asJson)
                {
                    stdout.WriteLine(JsonConvert.SerializeObject(states, Formatting.Indented));
                }
                else
                {
                    foreach (ClientAppState s in states)
                    {
                        stdout.WriteLine($"{s.Id,-16}  {s.DisplayName,-20}  {s.StatusLabel,-16}  {s.ConfigPath}");
                    }
                }
                return 0;
            }

            if (cmd == "connect" || cmd == "disconnect")
            {
                bool connect = cmd == "connect";
                bool all = HasFlag(args, "--all");
                string appId = GetOptionValue(args, "--app");

                if (!all && string.IsNullOrWhiteSpace(appId))
                {
                    stderr.WriteLine($"Usage: zg-mcp.exe {cmd} --app <id> | --all");
                    return 1;
                }

                if (all)
                {
                    List<ClientOperationResult> results;
                    if (connect)
                    {
                        results = connector.ConnectAllDetected();
                    }
                    else
                    {
                        results = new List<ClientOperationResult>();
                        foreach (ClientAppState s in connector.GetAllStates())
                        {
                            if (s.IsConnected)
                                results.Add(connector.Disconnect(s.Id));
                        }
                    }

                    bool anyFailed = false;
                    foreach (ClientOperationResult r in results)
                    {
                        stdout.WriteLine($"{r.AppId}: {(r.Ok ? "OK" : "ERROR")} — {r.Message}");
                        if (!r.Ok) anyFailed = true;
                    }
                    if (results.Count == 0)
                    {
                        stdout.WriteLine(connect ? "No supported AI apps detected." : "No connected AI apps found.");
                    }
                    return anyFailed ? 1 : 0;
                }

                ClientOperationResult single = connect
                    ? connector.Connect(appId)
                    : connector.Disconnect(appId);

                if (single.Ok)
                {
                    stdout.WriteLine($"{single.AppId}: OK — {single.Message}");
                    return 0;
                }

                stderr.WriteLine($"{single.AppId}: ERROR — {single.Message}");
                return 1;
            }

            stderr.WriteLine($"Unknown subcommand '{cmd}'.");
            return 1;
        }

        private static bool HasFlag(string[] args, string flag)
        {
            for (int i = 1; i < args.Length; i++)
            {
                if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static string GetOptionValue(string[] args, string option)
        {
            for (int i = 1; i < args.Length - 1; i++)
            {
                if (args[i].Equals(option, StringComparison.OrdinalIgnoreCase))
                    return args[i + 1];
            }
            return null;
        }
    }
}
