using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using ZG.Mcp.Core;
using ZG.Mcp.Core.Clients;
using ZG.Mcp.Revit.Server;

namespace ZG.Mcp.Revit.UI
{
    internal sealed class ActivityRow
    {
        public string Time { get; set; }
        public string Client { get; set; }
        public string Tool { get; set; }
        public string Status { get; set; }
        public long DurationMs { get; set; }
        public string Summary { get; set; }

        public static ActivityRow FromAuditEntry(AuditEntry entry)
        {
            string localTime = entry.TimestampUtc;
            if (DateTime.TryParse(entry.TimestampUtc, out DateTime parsed))
                localTime = parsed.ToLocalTime().ToString("HH:mm:ss");

            return new ActivityRow
            {
                Time = localTime,
                Client = entry.Client ?? "unknown",
                Tool = entry.Tool ?? string.Empty,
                Status = entry.Ok ? "ok" : (entry.Code ?? "error"),
                DurationMs = entry.DurationMs,
                Summary = entry.Summary ?? string.Empty
            };
        }
    }

    internal sealed class ZgMcpWindow : Window
    {
        private readonly ZgMcpApplication _app;
        private readonly ActivityLogStore _store;
        private readonly ClientConnector _connector;
        private readonly ObservableCollection<ActivityRow> _rows = new ObservableCollection<ActivityRow>();

        private readonly Ellipse _statusDot;
        private readonly TextBlock _statusText;
        private readonly Button _startStopButton;
        private readonly CheckBox _autoStartCheckBox;
        private readonly CheckBox _shareUsageCheckBox;
        private readonly Border _shareUsageQuestion;
        private readonly ComboBox _permissionCombo;
        private readonly TextBlock _permissionExplanation;
        private readonly StackPanel _appsListPanel;
        private readonly TextBlock _connectFeedback;
        private readonly TextBlock _copyFeedback;
        private readonly TabItem _activityTab;
        private readonly ListBox _familyFoldersList;
        private readonly TextBox _familyFolderInput;
        private readonly TextBlock _familyFoldersFeedback;

        private bool _updatingUi;

        public ZgMcpWindow(ZgMcpApplication app, ActivityLogStore store)
        {
            _app = app ?? throw new ArgumentNullException(nameof(app));
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _connector = app.ClientConnector ?? new ClientConnector();

            Title = $"ZG MCP v{ZgMcpVersionInfo.Current}";
            Width = 880;
            Height = 680;
            MinWidth = 700;
            MinHeight = 540;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = new SolidColorBrush(Color.FromRgb(248, 250, 252));
            FontFamily = new FontFamily("Segoe UI");

            var root = new DockPanel { Margin = new Thickness(14) };

            // Top always-visible cards: Server + Permission Profile
            var topStack = new StackPanel();
            DockPanel.SetDock(topStack, Dock.Top);

            // --- 1. Server section ---
            var serverPanel = new StackPanel();
            var serverRow = new DockPanel { LastChildFill = true };

            _startStopButton = new Button
            {
                Width = 104,
                Height = 30,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(12, 0, 0, 0)
            };
            _startStopButton.Click += OnStartStopClick;
            DockPanel.SetDock(_startStopButton, Dock.Right);
            serverRow.Children.Add(_startStopButton);

            var statusLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _statusDot = new Ellipse
            {
                Width = 12,
                Height = 12,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            _statusText = new TextBlock
            {
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(15, 23, 42)),
                VerticalAlignment = VerticalAlignment.Center
            };
            statusLeft.Children.Add(_statusDot);
            statusLeft.Children.Add(_statusText);
            serverRow.Children.Add(statusLeft);

            serverPanel.Children.Add(serverRow);

            _autoStartCheckBox = new CheckBox
            {
                Content = "Start automatically when Revit opens",
                Margin = new Thickness(0, 8, 0, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                FontSize = 12
            };
            _autoStartCheckBox.Checked += OnAutoStartChanged;
            _autoStartCheckBox.Unchecked += OnAutoStartChanged;
            serverPanel.Children.Add(_autoStartCheckBox);

            const string usageDetails =
                "Sent: tool name, success or error code, duration, AI app name, ZG MCP and Revit version, and a random id.\n" +
                "Never sent: model or file names, paths, element data, parameter values, prompts or error messages.";

            _shareUsageCheckBox = new CheckBox
            {
                Content = "Share anonymous usage statistics (hover to see what is sent)",
                ToolTip = usageDetails,
                Margin = new Thickness(0, 6, 0, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                FontSize = 12
            };
            _shareUsageCheckBox.Checked += OnShareUsageChanged;
            _shareUsageCheckBox.Unchecked += OnShareUsageChanged;
            serverPanel.Children.Add(_shareUsageCheckBox);

            // Asked once; nothing is sent until the user agrees.
            var question = new StackPanel();
            question.Children.Add(new TextBlock
            {
                Text = "May ZG MCP send anonymous usage statistics, so broken tools get fixed first?\n" + usageDetails,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 8)
            });
            var answers = new WrapPanel();
            answers.Children.Add(CreateActionButton("Yes, share", (_, __) => AnswerShareUsage(true)));
            answers.Children.Add(CreateActionButton("No thanks", (_, __) => AnswerShareUsage(false)));
            question.Children.Add(answers);
            _shareUsageQuestion = CreateCard("Help improve ZG MCP", question);
            topStack.Children.Add(_shareUsageQuestion);

            topStack.Children.Add(CreateCard("Server", serverPanel));

            // --- 2. Permission profile section ---
            var permPanel = new StackPanel();
            var permRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            _permissionCombo = new ComboBox
            {
                Width = 160,
                Height = 28,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            _permissionCombo.Items.Add(new ComboBoxItem { Content = "Read Only", Tag = PermissionProfile.ReadOnly });
            _permissionCombo.Items.Add(new ComboBoxItem { Content = "Document", Tag = PermissionProfile.Document });
            _permissionCombo.Items.Add(new ComboBoxItem { Content = "Model", Tag = PermissionProfile.Model });
            _permissionCombo.Items.Add(new ComboBoxItem { Content = "Full", Tag = PermissionProfile.Full });
            _permissionCombo.SelectionChanged += OnPermissionSelectionChanged;
            permRow.Children.Add(_permissionCombo);

            _permissionExplanation = new TextBlock
            {
                Margin = new Thickness(12, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105)),
                FontSize = 12
            };
            permRow.Children.Add(_permissionExplanation);
            permPanel.Children.Add(permRow);

            topStack.Children.Add(CreateCard("Permission Profile", permPanel));
            root.Children.Add(topStack);

            // Main tabbed area: Tab 1 = Connect your AI app (+ Copy Config), Tab 2 = Activity Log
            var tabs = new TabControl
            {
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(203, 213, 225))
            };

            // === Tab 1: Connect your AI app ===
            var connectTabRoot = new DockPanel { Margin = new Thickness(10) };

            // Header bar with "Connect all detected" + "Refresh"
            var connectHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var connectTitle = new TextBlock
            {
                Text = "One-click setup adds 'zg-revit' to your AI app's config (backup created automatically).",
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105)),
                FontSize = 12
            };
            DockPanel.SetDock(connectTitle, Dock.Left);
            connectHeader.Children.Add(connectTitle);

            var refreshBtn = new Button
            {
                Content = "Refresh",
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(8, 0, 0, 0)
            };
            refreshBtn.Click += (_, __) => RefreshClientApps();
            DockPanel.SetDock(refreshBtn, Dock.Right);
            connectHeader.Children.Add(refreshBtn);

            var connectAllBtn = new Button
            {
                Content = "Connect all detected",
                Padding = new Thickness(12, 4, 12, 4),
                FontWeight = FontWeights.SemiBold
            };
            connectAllBtn.Click += OnConnectAllDetectedClick;
            DockPanel.SetDock(connectAllBtn, Dock.Right);
            connectHeader.Children.Add(connectAllBtn);

            DockPanel.SetDock(connectHeader, Dock.Top);
            connectTabRoot.Children.Add(connectHeader);

            // Bottom copy-config bar + feedback
            var bottomConnectStack = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            _connectFeedback = new TextBlock
            {
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(22, 101, 52)),
                Margin = new Thickness(0, 0, 0, 8),
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed
            };
            bottomConnectStack.Children.Add(_connectFeedback);

            var manualCopyPanel = new StackPanel();
            var copyButtons = new WrapPanel { Orientation = Orientation.Horizontal };
            copyButtons.Children.Add(CreateActionButton("Copy Claude Code command", OnCopyClaudeCodeClick));
            copyButtons.Children.Add(CreateActionButton("Copy Claude Desktop / agy / generic JSON", OnCopyStdioJsonClick));
            copyButtons.Children.Add(CreateActionButton("Copy HTTP endpoint (+token)", OnCopyHttpClick));
            manualCopyPanel.Children.Add(copyButtons);

            _copyFeedback = new TextBlock
            {
                Margin = new Thickness(0, 4, 0, 0),
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105)),
                Text = "Manual copy: stdio clients use %LOCALAPPDATA%\\ZG-MCP\\bin\\zg-mcp.exe; HTTP port & token rotate every restart."
            };
            manualCopyPanel.Children.Add(_copyFeedback);
            bottomConnectStack.Children.Add(CreateCard("Manual Copy Client Config", manualCopyPanel, bottomMargin: 0));

            DockPanel.SetDock(bottomConnectStack, Dock.Bottom);
            connectTabRoot.Children.Add(bottomConnectStack);

            // Scrollable app rows list
            _appsListPanel = new StackPanel();
            var appsScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = _appsListPanel
            };
            connectTabRoot.Children.Add(appsScroll);

            tabs.Items.Add(new TabItem
            {
                Header = "Connect your AI app",
                Content = connectTabRoot
            });

            // === Tab 2: Activity Log ===
            var logContainer = new DockPanel { Margin = new Thickness(10) };
            var logHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var logTitle = new TextBlock
            {
                Text = "Live MCP tool calls (last 500)",
                FontWeight = FontWeights.SemiBold,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(logTitle, Dock.Left);
            logHeader.Children.Add(logTitle);

            var clearBtn = new Button
            {
                Content = "Clear",
                Padding = new Thickness(12, 3, 12, 3)
            };
            clearBtn.Click += (_, __) =>
            {
                _store.Clear();
                _rows.Clear();
                UpdateActivityTabHeader();
            };
            DockPanel.SetDock(clearBtn, Dock.Right);
            logHeader.Children.Add(clearBtn);

            DockPanel.SetDock(logHeader, Dock.Top);
            logContainer.Children.Add(logHeader);

            var grid = new DataGrid
            {
                ItemsSource = _rows,
                AutoGenerateColumns = false,
                IsReadOnly = true,
                CanUserAddRows = false,
                CanUserDeleteRows = false,
                HeadersVisibility = DataGridHeadersVisibility.Column,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                BorderThickness = new Thickness(1),
                AlternatingRowBackground = new SolidColorBrush(Color.FromRgb(248, 250, 252)),
                FontSize = 12
            };

            grid.Columns.Add(new DataGridTextColumn { Header = "Time", Binding = new Binding("Time"), Width = 72 });
            grid.Columns.Add(new DataGridTextColumn { Header = "Client", Binding = new Binding("Client"), Width = 115 });
            grid.Columns.Add(new DataGridTextColumn { Header = "Tool", Binding = new Binding("Tool"), Width = 135 });
            grid.Columns.Add(new DataGridTextColumn { Header = "Status", Binding = new Binding("Status"), Width = 105 });
            grid.Columns.Add(new DataGridTextColumn { Header = "ms", Binding = new Binding("DurationMs"), Width = 55 });
            grid.Columns.Add(new DataGridTextColumn { Header = "Summary", Binding = new Binding("Summary"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });

            logContainer.Children.Add(grid);

            _activityTab = new TabItem
            {
                Header = "Activity Log",
                Content = logContainer
            };
            tabs.Items.Add(_activityTab);

            // === Tab 3: Family folders ===
            var famRoot = new DockPanel { Margin = new Thickness(10) };

            var famIntro = new TextBlock
            {
                Text = "Extra folders searched by find_family_files / load_family (saved in %LOCALAPPDATA%\\ZG-MCP\\settings.json). Whole drives are never scanned.",
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105)),
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 8)
            };
            DockPanel.SetDock(famIntro, Dock.Top);
            famRoot.Children.Add(famIntro);

            var famInputBar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var removeFolderBtn = new Button
            {
                Content = "Remove",
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(6, 0, 0, 0)
            };
            removeFolderBtn.Click += OnRemoveFamilyFolderClick;
            DockPanel.SetDock(removeFolderBtn, Dock.Right);
            famInputBar.Children.Add(removeFolderBtn);

            var addFolderBtn = new Button
            {
                Content = "Add",
                Padding = new Thickness(12, 4, 12, 4),
                Margin = new Thickness(6, 0, 0, 0),
                FontWeight = FontWeights.SemiBold
            };
            addFolderBtn.Click += OnAddFamilyFolderClick;
            DockPanel.SetDock(addFolderBtn, Dock.Right);
            famInputBar.Children.Add(addFolderBtn);

            var browseFolderBtn = new Button
            {
                Content = "Browse...",
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(6, 0, 0, 0)
            };
            browseFolderBtn.Click += OnBrowseFamilyFolderClick;
            DockPanel.SetDock(browseFolderBtn, Dock.Right);
            famInputBar.Children.Add(browseFolderBtn);

            _familyFolderInput = new TextBox
            {
                Height = 26,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(6, 0, 6, 0),
                ToolTip = "Paste a local or UNC folder path containing .rfa families, or click Browse..."
            };
            famInputBar.Children.Add(_familyFolderInput);
            DockPanel.SetDock(famInputBar, Dock.Top);
            famRoot.Children.Add(famInputBar);

            _familyFoldersFeedback = new TextBlock
            {
                FontSize = 11.5,
                Margin = new Thickness(0, 6, 0, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105))
            };
            DockPanel.SetDock(_familyFoldersFeedback, Dock.Bottom);
            famRoot.Children.Add(_familyFoldersFeedback);

            _familyFoldersList = new ListBox
            {
                BorderBrush = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                BorderThickness = new Thickness(1),
                FontSize = 12
            };
            famRoot.Children.Add(_familyFoldersList);

            tabs.Items.Add(new TabItem
            {
                Header = "Family folders",
                Content = famRoot
            });

            root.Children.Add(tabs);
            Content = root;

            foreach (AuditEntry e in _store.Snapshot())
            {
                _rows.Add(ActivityRow.FromAuditEntry(e));
            }
            UpdateActivityTabHeader();

            _store.EntryAdded += OnEntryAdded;
            Closed += (_, __) => _store.EntryAdded -= OnEntryAdded;

            RefreshState();
            RefreshClientApps();
            RefreshFamilyFolders();
        }

        public void RefreshState()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(RefreshState));
                return;
            }

            _updatingUi = true;
            try
            {
                bool running = _app.HttpServer != null && _app.HttpServer.IsRunning;
                _statusDot.Fill = new SolidColorBrush(running
                    ? Color.FromRgb(34, 197, 94)
                    : Color.FromRgb(148, 163, 184));

                _statusText.Text = running
                    ? $"Running on 127.0.0.1:{_app.HttpServer.Port}"
                    : "Stopped";

                _startStopButton.Content = running ? "Stop" : "Start";
                _autoStartCheckBox.IsChecked = _app.AutoStartEnabled;
                _shareUsageCheckBox.IsChecked = _app.ShareUsage == true;
                _shareUsageQuestion.Visibility = _app.ShareUsage.HasValue ? Visibility.Collapsed : Visibility.Visible;

                PermissionProfile profile = _app.PermissionProfile;
                foreach (ComboBoxItem item in _permissionCombo.Items)
                {
                    if (item.Tag is PermissionProfile p && p == profile)
                    {
                        _permissionCombo.SelectedItem = item;
                        break;
                    }
                }
                _permissionExplanation.Text = GetPermissionExplanation(profile);
            }
            finally
            {
                _updatingUi = false;
            }
        }

        private void RefreshClientApps()
        {
            _appsListPanel.Children.Clear();
            List<ClientAppState> states = _connector.GetAllStates();
            foreach (ClientAppState state in states)
            {
                _appsListPanel.Children.Add(BuildClientAppRow(state));
            }
        }

        private UIElement BuildClientAppRow(ClientAppState state)
        {
            var rowGrid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // Badge icon
            var badge = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(5),
                Background = new SolidColorBrush(state.IsInstalled
                    ? Color.FromRgb(30, 41, 59)
                    : Color.FromRgb(148, 163, 184)),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = state.Badge,
                    Foreground = Brushes.White,
                    FontSize = 10.5,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Grid.SetColumn(badge, 0);
            rowGrid.Children.Add(badge);

            // Name + subtle path subtitle
            var nameStack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 10, 0),
                ToolTip = state.ConfigPath
            };
            nameStack.Children.Add(new TextBlock
            {
                Text = state.DisplayName,
                FontWeight = FontWeights.SemiBold,
                FontSize = 12.5,
                Foreground = new SolidColorBrush(state.IsInstalled
                    ? Color.FromRgb(15, 23, 42)
                    : Color.FromRgb(100, 116, 139))
            });
            nameStack.Children.Add(new TextBlock
            {
                Text = state.ConfigPath ?? string.Empty,
                FontSize = 10.5,
                Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(nameStack, 1);
            rowGrid.Children.Add(nameStack);

            // Status pill
            Color pillBg;
            Color pillFg;
            switch (state.Status)
            {
                case ClientConnectionStatus.Connected:
                    pillBg = Color.FromRgb(220, 252, 231);
                    pillFg = Color.FromRgb(22, 101, 52);
                    break;
                case ClientConnectionStatus.NeedsRestart:
                    pillBg = Color.FromRgb(254, 243, 199);
                    pillFg = Color.FromRgb(146, 64, 14);
                    break;
                case ClientConnectionStatus.ConfigError:
                    pillBg = Color.FromRgb(254, 226, 226);
                    pillFg = Color.FromRgb(153, 27, 27);
                    break;
                case ClientConnectionStatus.NotConnected:
                    pillBg = Color.FromRgb(241, 245, 249);
                    pillFg = Color.FromRgb(51, 65, 85);
                    break;
                default:
                    pillBg = Color.FromRgb(241, 245, 249);
                    pillFg = Color.FromRgb(148, 163, 184);
                    break;
            }

            var pill = new Border
            {
                Background = new SolidColorBrush(pillBg),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(9, 3, 9, 3),
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = state.Message,
                Child = new TextBlock
                {
                    Text = state.StatusLabel,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(pillFg)
                }
            };
            Grid.SetColumn(pill, 2);
            rowGrid.Children.Add(pill);

            // Action button
            Button actionBtn;
            if (state.HasConfigError)
            {
                actionBtn = new Button
                {
                    Content = "Open folder",
                    Width = 96,
                    Height = 26,
                    ToolTip = state.Message
                };
                actionBtn.Click += (_, __) => OpenConfigFolder(state.ConfigPath);
            }
            else if (state.IsConnected)
            {
                actionBtn = new Button
                {
                    Content = "Disconnect",
                    Width = 96,
                    Height = 26
                };
                actionBtn.Click += (_, __) => OnDisconnectAppClick(state.Id);
            }
            else
            {
                actionBtn = new Button
                {
                    Content = "Connect",
                    Width = 96,
                    Height = 26,
                    IsEnabled = state.IsInstalled
                };
                if (!state.IsInstalled)
                {
                    ToolTipService.SetShowOnDisabled(actionBtn, true);
                    actionBtn.ToolTip = $"{state.DisplayName} was not detected on this computer.";
                }
                else
                {
                    actionBtn.Click += (_, __) => OnConnectAppClick(state.Id);
                }
            }
            Grid.SetColumn(actionBtn, 3);
            rowGrid.Children.Add(actionBtn);

            return new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromRgb(241, 245, 249)),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(4, 4, 4, 4),
                Child = rowGrid
            };
        }

        private void OnConnectAppClick(string appId)
        {
            ClientOperationResult res = _connector.Connect(appId);
            ShowConnectFeedback(res.Ok, res.Message);
            RefreshClientApps();
        }

        private void OnDisconnectAppClick(string appId)
        {
            ClientOperationResult res = _connector.Disconnect(appId);
            ShowConnectFeedback(res.Ok, res.Message);
            RefreshClientApps();
        }

        private void OnConnectAllDetectedClick(object sender, RoutedEventArgs e)
        {
            List<ClientOperationResult> results = _connector.ConnectAllDetected();
            if (results.Count == 0)
            {
                ShowConnectFeedback(false, "No supported AI apps were detected on this computer.");
                return;
            }

            int okCount = results.Count(r => r.Ok);
            int errCount = results.Count - okCount;
            string names = string.Join(", ", results.Where(r => r.Ok).Select(r => r.DisplayName));
            string msg = errCount == 0
                ? $"Connected {okCount} app(s) ({names}). Restart those apps to load ZG MCP."
                : $"Connected {okCount} app(s); {errCount} had config errors (see rows highlighted in red).";

            ShowConnectFeedback(errCount == 0, msg);
            RefreshClientApps();
        }

        private void ShowConnectFeedback(bool ok, string message)
        {
            _connectFeedback.Visibility = Visibility.Visible;
            _connectFeedback.Foreground = new SolidColorBrush(ok
                ? Color.FromRgb(22, 101, 52)
                : Color.FromRgb(185, 28, 28));
            _connectFeedback.Text = message ?? string.Empty;
        }

        private void OpenConfigFolder(string configPath)
        {
            try
            {
                if (File.Exists(configPath))
                {
                    Process.Start("explorer.exe", $"/select,\"{configPath}\"");
                    return;
                }
                string dir = System.IO.Path.GetDirectoryName(configPath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    Process.Start("explorer.exe", $"\"{dir}\"");
                }
            }
            catch (Exception ex)
            {
                ShowConnectFeedback(false, "Could not open folder: " + ex.Message);
            }
        }

        private void OnStartStopClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_app.HttpServer.IsRunning)
                    _app.StopServer();
                else
                    _app.StartServer();

                RefreshState();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "ZG MCP — Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void OnAutoStartChanged(object sender, RoutedEventArgs e)
        {
            if (_updatingUi) return;
            _app.SetAutoStart(_autoStartCheckBox.IsChecked == true);
        }

        private void OnShareUsageChanged(object sender, RoutedEventArgs e)
        {
            if (_updatingUi) return;
            AnswerShareUsage(_shareUsageCheckBox.IsChecked == true);
        }

        private void AnswerShareUsage(bool share)
        {
            _app.SetShareUsage(share);
            RefreshState();
        }

        private void OnPermissionSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingUi) return;
            if (_permissionCombo.SelectedItem is ComboBoxItem item && item.Tag is PermissionProfile profile)
            {
                _app.SetPermissionProfile(profile);
                _permissionExplanation.Text = GetPermissionExplanation(profile);
            }
        }

        private void OnCopyClaudeCodeClick(object sender, RoutedEventArgs e)
        {
            string shimPath = GetInstalledShimPath();
            string cmd = $"claude mcp add --transport stdio zg-revit -- \"{shimPath}\"";
            CopyToClipboard(cmd, "Copied Claude Code CLI command to clipboard.");
        }

        private void OnCopyStdioJsonClick(object sender, RoutedEventArgs e)
        {
            string shimJsonPath = GetInstalledShimPath().Replace("\\", "\\\\");
            var sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine("  \"mcpServers\": {");
            sb.AppendLine("    \"zg-revit\": {");
            sb.AppendLine($"      \"command\": \"{shimJsonPath}\"");
            sb.AppendLine("    }");
            sb.AppendLine("  }");
            sb.Append("}");
            CopyToClipboard(sb.ToString(), "Copied Claude Desktop / agy / generic stdio JSON config to clipboard.");
        }

        private void OnCopyHttpClick(object sender, RoutedEventArgs e)
        {
            if (_app.HttpServer != null && _app.HttpServer.IsRunning)
            {
                var sb = new StringBuilder();
                sb.AppendLine("// Note: port and Bearer token are per-session and rotate whenever Revit or the server restarts.");
                sb.AppendLine("{");
                sb.AppendLine("  \"mcpServers\": {");
                sb.AppendLine("    \"zg-revit-http\": {");
                sb.AppendLine($"      \"url\": \"{_app.HttpServer.EndpointUrl}\",");
                sb.AppendLine("      \"headers\": {");
                sb.AppendLine($"        \"Authorization\": \"Bearer {_app.HttpServer.Token}\"");
                sb.AppendLine("      }");
                sb.AppendLine("    }");
                sb.AppendLine("  }");
                sb.Append("}");
                CopyToClipboard(sb.ToString(), $"Copied live HTTP config ({_app.HttpServer.EndpointUrl}) + per-session token note.");
            }
            else
            {
                _copyFeedback.Foreground = new SolidColorBrush(Color.FromRgb(180, 83, 9));
                _copyFeedback.Text = "Server is stopped. Click Start first to generate a live HTTP port and per-session Bearer token.";
            }
        }

        private void CopyToClipboard(string text, string feedback)
        {
            try
            {
                Clipboard.SetText(text);
                _copyFeedback.Foreground = new SolidColorBrush(Color.FromRgb(22, 101, 52));
                _copyFeedback.Text = feedback;
            }
            catch (Exception ex)
            {
                _copyFeedback.Foreground = new SolidColorBrush(Color.FromRgb(185, 28, 28));
                _copyFeedback.Text = "Clipboard error: " + ex.Message;
            }
        }

        private void OnEntryAdded(AuditEntry entry)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _rows.Insert(0, ActivityRow.FromAuditEntry(entry));
                while (_rows.Count > ActivityLogStore.MaxEntries)
                {
                    _rows.RemoveAt(_rows.Count - 1);
                }
                UpdateActivityTabHeader();
            }));
        }

        private void UpdateActivityTabHeader()
        {
            _activityTab.Header = _rows.Count > 0 ? $"Activity Log ({_rows.Count})" : "Activity Log";
        }

        private void RefreshFamilyFolders()
        {
            _familyFoldersList.Items.Clear();
            foreach (string folder in _app.GetFamilyFolders())
            {
                _familyFoldersList.Items.Add(folder);
            }
        }

        private void OnBrowseFamilyFolderClick(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select a folder containing Revit families (.rfa)",
                CheckFileExists = false,
                CheckPathExists = true,
                ValidateNames = false,
                FileName = "Select Folder"
            };

            if (dlg.ShowDialog(this) == true)
            {
                string dir = System.IO.Path.GetDirectoryName(dlg.FileName);
                if (!string.IsNullOrEmpty(dir))
                {
                    _familyFolderInput.Text = dir;
                }
            }
        }

        private void OnAddFamilyFolderClick(object sender, RoutedEventArgs e)
        {
            string path = _familyFolderInput.Text?.Trim();
            if (_app.AddFamilyFolder(path, out string err))
            {
                _familyFolderInput.Text = string.Empty;
                _familyFoldersFeedback.Foreground = new SolidColorBrush(Color.FromRgb(22, 101, 52));
                _familyFoldersFeedback.Text = $"Added '{path}'.";
                RefreshFamilyFolders();
            }
            else
            {
                _familyFoldersFeedback.Foreground = new SolidColorBrush(Color.FromRgb(185, 28, 28));
                _familyFoldersFeedback.Text = err;
            }
        }

        private void OnRemoveFamilyFolderClick(object sender, RoutedEventArgs e)
        {
            if (_familyFoldersList.SelectedItem is string selected)
            {
                _app.RemoveFamilyFolder(selected);
                _familyFoldersFeedback.Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105));
                _familyFoldersFeedback.Text = $"Removed '{selected}'.";
                RefreshFamilyFolders();
            }
        }

        private static string GetInstalledShimPath()
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return System.IO.Path.Combine(localAppData, "ZG-MCP", "bin", "zg-mcp.exe");
        }

        private static string GetPermissionExplanation(PermissionProfile profile)
        {
            switch (profile)
            {
                case PermissionProfile.ReadOnly:
                    return "Read Only: inspect model status, summary, elements, and parameters only. No modifications.";
                case PermissionProfile.Document:
                    return "Document: Read + views, sheets, tags, dimensions, and schedules. No model geometry edits.";
                case PermissionProfile.Model:
                    return "Model: Document + create or modify model elements and parameters. No delete, purge, or sync.";
                case PermissionProfile.Full:
                    return "Full: unrestricted access including delete, purge, worksharing sync, and run_csharp.";
                default:
                    return string.Empty;
            }
        }

        private static Border CreateCard(string heading, UIElement body, double bottomMargin = 10)
        {
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = heading,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
                Margin = new Thickness(0, 0, 0, 6)
            });
            stack.Children.Add(body);

            return new Border
            {
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, bottomMargin),
                Child = stack
            };
        }

        private static Button CreateActionButton(string label, RoutedEventHandler onClick)
        {
            var btn = new Button
            {
                Content = label,
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 0, 8, 4)
            };
            btn.Click += onClick;
            return btn;
        }
    }
}
