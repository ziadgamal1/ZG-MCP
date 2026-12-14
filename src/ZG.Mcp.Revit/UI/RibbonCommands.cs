using System;
using System.IO;
using System.Text;
using System.Windows;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace ZG.Mcp.Revit.UI
{
    public sealed class AlwaysAvailable : IExternalCommandAvailability
    {
        public bool IsCommandAvailable(UIApplication applicationData, CategorySet selectedCategories) => true;
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class ToggleServerCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                ZgMcpApplication app = ZgMcpApplication.Instance;
                if (app == null)
                {
                    TaskDialog.Show("ZG MCP", "ZG MCP add-in is not initialized.");
                    return Result.Failed;
                }

                app.ToggleServer(commandData.Application);
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                TaskDialog.Show("ZG MCP — Error", ex.Message);
                return Result.Failed;
            }
        }
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class CopyConfigCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                ZgMcpApplication app = ZgMcpApplication.Instance;
                if (app == null) return Result.Failed;

                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string shimPath = Path.Combine(localAppData, "ZG-MCP", "bin", "zg-mcp.exe");
                string shimJsonPath = shimPath.Replace("\\", "\\\\");

                var sb = new StringBuilder();
                sb.AppendLine("# ZG MCP — Stdio config (recommended; works across Revit restarts)");
                sb.AppendLine("{");
                sb.AppendLine("  \"mcpServers\": {");
                sb.AppendLine("    \"zg-revit\": {");
                sb.AppendLine($"      \"command\": \"{shimJsonPath}\"");
                sb.AppendLine("    }");
                sb.AppendLine("  }");
                sb.AppendLine("}");
                sb.AppendLine();

                if (app.HttpServer.IsRunning)
                {
                    sb.AppendLine("# ZG MCP — Streamable HTTP config (current live Revit session only; token rotates on restart)");
                    sb.AppendLine("{");
                    sb.AppendLine("  \"mcpServers\": {");
                    sb.AppendLine("    \"zg-revit-http\": {");
                    sb.AppendLine($"      \"url\": \"{app.HttpServer.EndpointUrl}\",");
                    sb.AppendLine("      \"headers\": {");
                    sb.AppendLine($"        \"Authorization\": \"Bearer {app.HttpServer.Token}\"");
                    sb.AppendLine("      }");
                    sb.AppendLine("    }");
                    sb.AppendLine("  }");
                    sb.AppendLine("}");
                }
                else
                {
                    sb.AppendLine("# Streamable HTTP server is currently STOPPED.");
                    sb.AppendLine("# Click 'Start Server' on the ZG tab first if you want a live HTTP URL + Bearer token.");
                }

                Clipboard.SetText(sb.ToString());

                string statusNote = app.HttpServer.IsRunning
                    ? $"Copied stdio + live HTTP ({app.HttpServer.EndpointUrl}) config snippets to clipboard."
                    : "Copied stdio config snippet to clipboard (start the server first to include a live HTTP URL + token).";

                TaskDialog.Show("ZG MCP — Client Config Copied", statusNote);
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return Result.Failed;
            }
        }
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class ShowActivityLogCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                ZgMcpApplication.Instance?.ShowActivityLog();
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return Result.Failed;
            }
        }
    }
}
