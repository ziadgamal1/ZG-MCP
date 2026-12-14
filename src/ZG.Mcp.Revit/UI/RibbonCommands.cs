using System;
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
    public sealed class OpenZgMcpWindowCommand : IExternalCommand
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

                app.OpenOrFocusWindow(commandData.Application);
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
}
