using System;
using System.Collections.Generic;
using System.Reflection;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using ZG.Mcp.Core;
using ZG.Mcp.Revit.Dispatch;
using ZG.Mcp.Revit.Server;
using ZG.Mcp.Revit.Tools;
using ZG.Mcp.Revit.UI;

namespace ZG.Mcp.Revit
{
    public sealed class ZgMcpApplication : IExternalApplication
    {
        private const string TabName = "ZG";
        private const string PanelName = "MCP";

        public static ZgMcpApplication Instance { get; private set; }

        private RevitDispatcher _dispatcher;
        private AuditJournal _journal;
        private ActivityLogStore _activityLog;
        private McpServer _mcpServer;
        private McpHttpServer _httpServer;

        private volatile PermissionProfile _permissionProfile = PermissionProfile.ReadOnly;
        private PushButton _startStopButton;
        private ComboBox _permissionCombo;
        private ActivityLogWindow _activityWindow;

        public McpHttpServer HttpServer => _httpServer;
        public PermissionProfile PermissionProfile => _permissionProfile;

        public Result OnStartup(UIControlledApplication application)
        {
            Instance = this;

            _dispatcher = new RevitDispatcher();
            _dispatcher.Initialize();

            _journal = new AuditJournal();
            _activityLog = new ActivityLogStore();

            var registry = new ToolRegistry();
            Z0Tools.RegisterAll(
                registry,
                _dispatcher,
                () => _permissionProfile,
                () => _httpServer?.StartedUtc);

            _mcpServer = new McpServer(
                registry,
                () => _permissionProfile,
                _journal,
                entry => _activityLog.Add(entry));

            _httpServer = new McpHttpServer(_mcpServer);

            BuildRibbon(application);

            application.ApplicationClosing += OnApplicationClosing;
            application.ControlledApplication.DocumentOpened += OnDocumentChanged;
            application.ControlledApplication.DocumentClosed += OnDocumentClosed;
            application.ViewActivated += OnViewActivated;

            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            try
            {
                application.ApplicationClosing -= OnApplicationClosing;
                application.ControlledApplication.DocumentOpened -= OnDocumentChanged;
                application.ControlledApplication.DocumentClosed -= OnDocumentClosed;
                application.ViewActivated -= OnViewActivated;
            }
            catch { }

            StopServerAndCleanup();
            return Result.Succeeded;
        }

        public void ToggleServer(UIApplication uiApp)
        {
            if (_httpServer.IsRunning)
            {
                _httpServer.Stop();
                UpdateStartStopButton(false);
                _activityWindow?.UpdateStatusLine(BuildStatusLine());
                return;
            }

            List<string> docs = CollectOpenDocumentTitles(uiApp.Application);
            string revitVersion = uiApp.Application.VersionNumber;

            _httpServer.Start(revitVersion, docs);
            UpdateStartStopButton(true);
            _activityWindow?.UpdateStatusLine(BuildStatusLine());
        }

        public void ShowActivityLog()
        {
            if (_activityWindow != null && _activityWindow.IsVisible)
            {
                _activityWindow.UpdateStatusLine(BuildStatusLine());
                _activityWindow.Activate();
                return;
            }

            _activityWindow = new ActivityLogWindow(_activityLog, BuildStatusLine);
            _activityWindow.Closed += (_, __) => _activityWindow = null;
            _activityWindow.Show();
        }

        private void BuildRibbon(UIControlledApplication app)
        {
            try
            {
                app.CreateRibbonTab(TabName);
            }
            catch (Autodesk.Revit.Exceptions.ArgumentException)
            {
                // Tab "ZG" already exists.
            }

            RibbonPanel panel = null;
            foreach (RibbonPanel existing in app.GetRibbonPanels(TabName))
            {
                if (existing.Name == PanelName)
                {
                    panel = existing;
                    break;
                }
            }
            if (panel == null)
            {
                panel = app.CreateRibbonPanel(TabName, PanelName);
            }

            string assemblyPath = Assembly.GetExecutingAssembly().Location;
            string availType = typeof(AlwaysAvailable).FullName;

            // 1. Start / Stop toggle button
            var toggleData = new PushButtonData(
                "ZG_MCP_ToggleServer",
                "Start\nServer",
                assemblyPath,
                typeof(ToggleServerCommand).FullName)
            {
                ToolTip = "Start or stop the local ZG MCP server for this Revit session.",
                AvailabilityClassName = availType,
                Image = RibbonIcons.CreateStatusIcon(false, 16),
                LargeImage = RibbonIcons.CreateStatusIcon(false, 32)
            };
            _startStopButton = panel.AddItem(toggleData) as PushButton;

            panel.AddSeparator();

            // 2. Permission profile dropdown (default Read Only)
            var comboData = new ComboBoxData("ZG_MCP_PermissionProfile");
            _permissionCombo = panel.AddItem(comboData) as ComboBox;
            if (_permissionCombo != null)
            {
                _permissionCombo.ToolTip = "Permission profile enforced by Revit for all MCP tool calls (default: Read Only).";
                _permissionCombo.AddItem(new ComboBoxMemberData("ReadOnly", "Read Only"));
                _permissionCombo.AddItem(new ComboBoxMemberData("Document", "Document"));
                _permissionCombo.AddItem(new ComboBoxMemberData("Model", "Model"));
                _permissionCombo.AddItem(new ComboBoxMemberData("Full", "Full"));
                _permissionCombo.CurrentChanged += OnPermissionChanged;
            }

            panel.AddSeparator();

            // 3. Copy client config
            var copyData = new PushButtonData(
                "ZG_MCP_CopyConfig",
                "Copy\nConfig",
                assemblyPath,
                typeof(CopyConfigCommand).FullName)
            {
                ToolTip = "Copy stdio and Streamable HTTP client config snippets to the clipboard.",
                AvailabilityClassName = availType,
                Image = RibbonIcons.CreateCopyIcon(16),
                LargeImage = RibbonIcons.CreateCopyIcon(32)
            };
            panel.AddItem(copyData);

            // 4. Activity log
            var logData = new PushButtonData(
                "ZG_MCP_ActivityLog",
                "Activity\nLog",
                assemblyPath,
                typeof(ShowActivityLogCommand).FullName)
            {
                ToolTip = "Open the live ZG MCP Activity Log (last 500 tool calls).",
                AvailabilityClassName = availType,
                Image = RibbonIcons.CreateLogIcon(16),
                LargeImage = RibbonIcons.CreateLogIcon(32)
            };
            panel.AddItem(logData);
        }

        private void OnPermissionChanged(object sender, ComboBoxCurrentChangedEventArgs e)
        {
            string name = e?.NewValue?.Name;
            if (PermissionProfiles.TryParse(name, out PermissionProfile parsed))
            {
                _permissionProfile = parsed;
                _activityWindow?.UpdateStatusLine(BuildStatusLine());
            }
        }

        private void UpdateStartStopButton(bool running)
        {
            if (_startStopButton == null) return;
            _startStopButton.ItemText = running ? "Stop\nServer" : "Start\nServer";
            _startStopButton.Image = RibbonIcons.CreateStatusIcon(running, 16);
            _startStopButton.LargeImage = RibbonIcons.CreateStatusIcon(running, 32);
            _startStopButton.ToolTip = running
                ? $"ZG MCP server RUNNING on {_httpServer.EndpointUrl}. Click to stop."
                : "ZG MCP server STOPPED. Click to start.";
        }

        private string BuildStatusLine()
        {
            string perm = PermissionProfiles.ToDisplayName(_permissionProfile);
            return _httpServer != null && _httpServer.IsRunning
                ? $"Server: RUNNING at {_httpServer.EndpointUrl}  |  Profile: {perm}"
                : $"Server: STOPPED  |  Profile: {perm}";
        }

        private void OnApplicationClosing(object sender, ApplicationClosingEventArgs e)
        {
            StopServerAndCleanup();
        }

        private void OnDocumentChanged(object sender, DocumentOpenedEventArgs e)
        {
            if (e?.Document?.Application != null && _httpServer != null && _httpServer.IsRunning)
            {
                _httpServer.UpdateDocuments(CollectOpenDocumentTitles(e.Document.Application));
            }
        }

        private void OnDocumentClosed(object sender, DocumentClosedEventArgs e)
        {
            _ = sender;
            _ = e;
        }

        private void OnViewActivated(object sender, ViewActivatedEventArgs e)
        {
            if (e?.Document?.Application != null && _httpServer != null && _httpServer.IsRunning)
            {
                _httpServer.UpdateDocuments(CollectOpenDocumentTitles(e.Document.Application));
            }
        }

        private static List<string> CollectOpenDocumentTitles(Autodesk.Revit.ApplicationServices.Application app)
        {
            var list = new List<string>();
            if (app == null) return list;

            foreach (Document d in app.Documents)
            {
                if (d != null && !d.IsLinked)
                    list.Add(d.Title);
            }
            return list;
        }

        private void StopServerAndCleanup()
        {
            try { _activityWindow?.Close(); } catch { }
            try { _httpServer?.Stop(); } catch { }
        }
    }
}
