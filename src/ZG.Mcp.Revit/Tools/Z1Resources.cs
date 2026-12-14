using System.Threading.Tasks;
using Autodesk.Revit.DB;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ZG.Mcp.Core;
using ZG.Mcp.Revit.Dispatch;

namespace ZG.Mcp.Revit.Tools
{
    public static class Z1Resources
    {
        public static void RegisterAll(ResourceRegistry resources, RevitDispatcher dispatcher)
        {
            resources.Register(new ResourceDefinition(
                uri: "revit://model/summary",
                name: "Active Revit Model Summary",
                description: "Read-only JSON summary of the active Revit document: levels (mm), grids, phases, worksets, links, top 40 category counts, and units.",
                mimeType: "application/json",
                handler: async ctx =>
                {
                    ToolResult res = await dispatcher.ExecuteOnRevitThreadAsync(uiApp =>
                    {
                        Document doc = Z0Tools.ResolveDocument(uiApp, null, out ToolResult err);
                        if (doc == null) return err;
                        JObject data = Z0Tools.BuildModelSummaryData(doc, out string summary);
                        return ToolResult.Ok(summary, data);
                    }, cancellationToken: ctx.CancellationToken).ConfigureAwait(false);

                    JObject payload = ResultSizer.CapPayload(res.ToPayloadObject(), ResultSizer.DefaultMaxBytes);
                    return new ResourceContentResult("revit://model/summary", "application/json", payload.ToString(Formatting.Indented));
                }));

            resources.Register(new ResourceDefinition(
                uri: "revit://view/active",
                name: "Active Revit View",
                description: "Read-only JSON snapshot of the active Revit view: name, type, level, scale, detail level, discipline, visual style, crop box (mm), and plan view range (mm).",
                mimeType: "application/json",
                handler: async ctx =>
                {
                    ToolResult res = await dispatcher.ExecuteOnRevitThreadAsync(uiApp =>
                    {
                        Document doc = uiApp.ActiveUIDocument?.Document;
                        View view = uiApp.ActiveUIDocument?.ActiveView;
                        if (doc == null || view == null)
                        {
                            return ToolResult.Error("NO_ACTIVE_VIEW", "No active view is open in Revit.", "Open a Revit view and retry.");
                        }
                        JObject payload = Z1ViewTools.BuildActiveViewPayload(doc, view);
                        return ToolResult.Ok($"Active view '{view.Name}' ({view.ViewType}).", payload);
                    }, cancellationToken: ctx.CancellationToken).ConfigureAwait(false);

                    return new ResourceContentResult("revit://view/active", "application/json", res.ToPayloadObject().ToString(Formatting.Indented));
                }));

            resources.Register(new ResourceDefinition(
                uri: "revit://standards",
                name: "ISO 19650 BIM Standards",
                description: "ISO 19650-2 (UK National Annex) container naming pattern, field code lists, status/revision codes, and CDE states (loads %LOCALAPPDATA%\\ZG-MCP\\standards\\iso19650.json or built-in default).",
                mimeType: "application/json",
                handler: _ => Task.FromResult(new ResourceContentResult(
                    "revit://standards",
                    "application/json",
                    Iso19650StandardsLoader.LoadJson()))));
        }
    }
}
