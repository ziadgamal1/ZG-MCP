using System;
using System.Collections.Generic;
using System.Reflection;
using System.Windows;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using ZG.Mcp.Core;
using ZG.Mcp.Core.Clients;
using ZG.Mcp.Revit.Dispatch;
using ZG.Mcp.Revit.Server;
using ZG.Mcp.Revit.Settings;
using ZG.Mcp.Revit.Tools;
using ZG.Mcp.Revit.UI;

namespace ZG.Mcp.Revit
{
    public sealed class ZgMcpApplication : IExternalApplication
    {
        private const string PanelName = "ZG MCP";

        public static ZgMcpApplication Instance { get; private set; }

        private RevitDispatcher _dispatcher;
        private AuditJournal _journal;
        private ActivityLogStore _activityLog;
        private McpServer _mcpServer;
        private McpHttpServer _httpServer;
        private UserSettings _settings;
        private UsageTelemetry _telemetry;
        private ClientConnector _clientConnector;
        private string _revitVersion = "unknown";
        private List<string> _lastKnownDocuments = new List<string>();

        private volatile PermissionProfile _permissionProfile = PermissionProfile.ReadOnly;
        private PushButton _ribbonButton;
        private ZgMcpWindow _window;

        public McpHttpServer HttpServer => _httpServer;
        public PermissionProfile PermissionProfile => _permissionProfile;
        public bool AutoStartEnabled => _settings?.AutoStart ?? false;
        public bool? ShareUsage => _settings?.ShareUsage;
        public ClientConnector ClientConnector => _clientConnector;

        public Result OnStartup(UIControlledApplication application)
        {
            Instance = this;
            _revitVersion = application.ControlledApplication.VersionNumber ?? "unknown";
            _settings = UserSettings.Load();
            _clientConnector = new ClientConnector();

            _dispatcher = new RevitDispatcher();
            _dispatcher.Initialize();

            _journal = new AuditJournal();
            _activityLog = new ActivityLogStore();
            _telemetry = new UsageTelemetry(_revitVersion);
            _telemetry.Configure(_settings.ShareUsage == true ? _settings.UsageId : null);

            var registry = new ToolRegistry();
            Z0Tools.RegisterAll(
                registry,
                _dispatcher,
                () => _permissionProfile,
                () => _httpServer?.StartedUtc);
            Z1ViewTools.RegisterAll(registry, _dispatcher);
            Z2CreateTools.RegisterAll(registry, _dispatcher);
            Z2ModifyTools.RegisterAll(registry, _dispatcher);
            Z3MepCreateTools.RegisterAll(registry, _dispatcher);
            Z3MepEditTools.RegisterAll(registry, _dispatcher);
            Z4SheetTools.RegisterAll(registry, _dispatcher);
            Z4AnnotationTools.RegisterAll(registry, _dispatcher);
            Z4ScheduleExportTools.RegisterAll(registry, _dispatcher);
            Z6aFamilyTools.RegisterAll(registry, _dispatcher, GetFamilyFolders);

            var resources = new ResourceRegistry();
            Z1Resources.RegisterAll(resources, _dispatcher);
            Z3MepAnalysisTools.RegisterAll(registry, resources, _dispatcher);

            _mcpServer = new McpServer(
                registry,
                () => _permissionProfile,
                _journal,
                entry =>
                {
                    _telemetry?.Record(entry);
                    _activityLog.Add(entry);
                },
                resources: resources);

            _httpServer = new McpHttpServer(_mcpServer);

            BuildRibbon(application);

            application.ApplicationClosing += OnApplicationClosing;
            application.ControlledApplication.DocumentOpened += OnDocumentOpened;
            application.ControlledApplication.DocumentClosed += OnDocumentClosed;
            application.ViewActivated += OnViewActivated;
            application.DialogBoxShowing += _dispatcher.OnDialogBoxShowing;

            if (_settings.AutoStart)
            {
                try
                {
                    StartServer();
                }
                catch
                {
                    // Never block Revit startup if local port bind fails.
                }
            }

            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            try
            {
                application.ApplicationClosing -= OnApplicationClosing;
                application.ControlledApplication.DocumentOpened -= OnDocumentOpened;
                application.ControlledApplication.DocumentClosed -= OnDocumentClosed;
                application.ViewActivated -= OnViewActivated;
                application.DialogBoxShowing -= _dispatcher.OnDialogBoxShowing;
            }
            catch { }

            StopServerAndCleanup();
            return Result.Succeeded;
        }

        public void OpenOrFocusWindow(UIApplication uiApp)
        {
            if (uiApp?.Application != null)
            {
                _revitVersion = uiApp.Application.VersionNumber ?? _revitVersion;
                _lastKnownDocuments = CollectOpenDocumentTitles(uiApp.Application);
                if (_httpServer != null && _httpServer.IsRunning)
                {
                    _httpServer.UpdateDocuments(_lastKnownDocuments);
                }
            }

            if (_window != null && _window.IsLoaded)
            {
                if (_window.WindowState == WindowState.Minimized)
                    _window.WindowState = WindowState.Normal;
                _window.RefreshState();
                _window.Activate();
                return;
            }

            _window = new ZgMcpWindow(this, _activityLog);
            _window.Closed += (_, __) => _window = null; // Closing window never stops the server.
            _window.Show();
        }

        public void StartServer()
        {
            if (_httpServer.IsRunning) return;
            _httpServer.Start(_revitVersion, _lastKnownDocuments);
            UpdateRibbonButton();
            _window?.RefreshState();
        }

        public void StopServer()
        {
            if (!_httpServer.IsRunning) return;
            _httpServer.Stop();
            _dispatcher.CancelWaiting();
            UpdateRibbonButton();
            _window?.RefreshState();
        }

        public void SetPermissionProfile(PermissionProfile profile)
        {
            _permissionProfile = profile;
            UpdateRibbonButton();
        }

        public void SetAutoStart(bool enabled)
        {
            if (_settings == null) _settings = new UserSettings();
            _settings.AutoStart = enabled;
            _settings.Save();
        }

        public void SetShareUsage(bool enabled)
        {
            if (_settings == null) _settings = new UserSettings();
            _settings.ShareUsage = enabled;
            _settings.UsageId = enabled ? (_settings.UsageId ?? Guid.NewGuid().ToString()) : null;
            _settings.Save();
            _telemetry?.Configure(_settings.UsageId);
        }

        public List<string> GetFamilyFolders()
        {
            if (_settings == null) _settings = UserSettings.Load();
            return new List<string>(_settings.FamilyFolders ?? new List<string>());
        }

        public bool AddFamilyFolder(string folderPath, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(folderPath))
            {
                error = "Folder path cannot be empty.";
                return false;
            }
            string trimmed = folderPath.Trim();
            if (FamilyLogic.IsWholeDriveRoot(trimmed))
            {
                error = "Whole drive roots cannot be added as family folders. Choose a subfolder.";
                return false;
            }
            if (!System.IO.Directory.Exists(trimmed))
            {
                error = $"Folder does not exist: '{trimmed}'.";
                return false;
            }

            if (_settings == null) _settings = UserSettings.Load();
            if (!_settings.FamilyFolders.Exists(f => string.Equals(f, trimmed, StringComparison.OrdinalIgnoreCase)))
            {
                _settings.FamilyFolders.Add(trimmed);
                _settings.Save();
            }
            return true;
        }

        public void RemoveFamilyFolder(string folderPath)
        {
            if (_settings == null || string.IsNullOrWhiteSpace(folderPath)) return;
            _settings.FamilyFolders.RemoveAll(f => string.Equals(f, folderPath, StringComparison.OrdinalIgnoreCase));
            _settings.Save();
        }

        private void BuildRibbon(UIControlledApplication app)
        {
            // Place panel directly on Revit's built-in Add-Ins tab (no custom tab).
            RibbonPanel panel = app.CreateRibbonPanel(PanelName);

            string assemblyPath = Assembly.GetExecutingAssembly().Location;
            var btnData = new PushButtonData(
                "ZG_MCP_OpenWindow",
                "ZG MCP",
                assemblyPath,
                typeof(OpenZgMcpWindowCommand).FullName)
            {
                AvailabilityClassName = typeof(AlwaysAvailable).FullName,
                Image = RibbonIcons.CreateZgMcpIcon(false, 16),
                LargeImage = RibbonIcons.CreateZgMcpIcon(false, 32)
            };

            _ribbonButton = panel.AddItem(btnData) as PushButton;
            UpdateRibbonButton();
        }

        private void UpdateRibbonButton()
        {
            if (_ribbonButton == null) return;
            bool running = _httpServer != null && _httpServer.IsRunning;
            string perm = PermissionProfiles.ToDisplayName(_permissionProfile);

            _ribbonButton.Image = RibbonIcons.CreateZgMcpIcon(running, 16);
            _ribbonButton.LargeImage = RibbonIcons.CreateZgMcpIcon(running, 32);
            _ribbonButton.ToolTip = running
                ? $"ZG MCP v{ZgMcpVersionInfo.Current} — Running on 127.0.0.1:{_httpServer.Port} | Permission: {perm}"
                : $"ZG MCP v{ZgMcpVersionInfo.Current} — Stopped | Permission: {perm}";
        }

        private void OnApplicationClosing(object sender, ApplicationClosingEventArgs e)
        {
            StopServerAndCleanup();
        }

        private void OnDocumentOpened(object sender, DocumentOpenedEventArgs e)
        {
            if (e?.Document?.Application != null)
            {
                _lastKnownDocuments = CollectOpenDocumentTitles(e.Document.Application);
                if (_httpServer != null && _httpServer.IsRunning)
                    _httpServer.UpdateDocuments(_lastKnownDocuments);
            }
        }

        private void OnDocumentClosed(object sender, DocumentClosedEventArgs e)
        {
            _ = sender;
            _ = e;
        }

        private void OnViewActivated(object sender, ViewActivatedEventArgs e)
        {
            if (e?.Document?.Application != null)
            {
                _lastKnownDocuments = CollectOpenDocumentTitles(e.Document.Application);
                if (_httpServer != null && _httpServer.IsRunning)
                    _httpServer.UpdateDocuments(_lastKnownDocuments);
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
            try { _window?.Close(); } catch { }
            try { _httpServer?.Stop(); } catch { }
            try { _dispatcher?.CancelWaiting(); } catch { }
            try { _telemetry?.Dispose(); } catch { }
            _telemetry = null;
        }
    }
}
