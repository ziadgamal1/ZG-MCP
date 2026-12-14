using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using ZG.Mcp.Core;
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
        private readonly ObservableCollection<ActivityRow> _rows = new ObservableCollection<ActivityRow>();

        private readonly Ellipse _statusDot;
        private readonly TextBlock _statusText;
        private readonly Button _startStopButton;
        private readonly CheckBox _autoStartCheckBox;
        private readonly ComboBox _permissionCombo;
        private readonly TextBlock _permissionExplanation;
        private readonly TextBlock _copyFeedback;

        private bool _updatingUi;

        public ZgMcpWindow(ZgMcpApplication app, ActivityLogStore store)
        {
            _app = app ?? throw new ArgumentNullException(nameof(app));
            _store = store ?? throw new ArgumentNullException(nameof(store));

            Title = $"ZG MCP v{ZgMcpVersionInfo.Current}";
            Width = 860;
            Height = 620;
            MinWidth = 680;
            MinHeight = 460;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = new SolidColorBrush(Color.FromRgb(248, 250, 252));
            FontFamily = new FontFamily("Segoe UI");

            var root = new DockPanel { Margin = new Thickness(14) };

            // Top controls stack (Server + Permission + Copy Config)
            var controlsStack = new StackPanel();
            DockPanel.SetDock(controlsStack, Dock.Top);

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

            controlsStack.Children.Add(CreateCard("Server", serverPanel));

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

            controlsStack.Children.Add(CreateCard("Permission Profile", permPanel));

            // --- 3. Copy client config section ---
            var copyPanel = new StackPanel();
            var copyButtons = new WrapPanel { Orientation = Orientation.Horizontal };

            var claudeCodeBtn = CreateActionButton("Copy Claude Code command", OnCopyClaudeCodeClick);
            var stdioJsonBtn = CreateActionButton("Copy Claude Desktop / agy / generic JSON", OnCopyStdioJsonClick);
            var httpBtn = CreateActionButton("Copy HTTP endpoint (+token)", OnCopyHttpClick);

            copyButtons.Children.Add(claudeCodeBtn);
            copyButtons.Children.Add(stdioJsonBtn);
            copyButtons.Children.Add(httpBtn);
            copyPanel.Children.Add(copyButtons);

            _copyFeedback = new TextBlock
            {
                Margin = new Thickness(0, 6, 0, 0),
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.FromRgb(22, 101, 52)),
                Text = "Stdio clients connect via %LOCALAPPDATA%\\ZG-MCP\\bin\\zg-mcp.exe; HTTP port and Bearer token rotate every restart."
            };
            copyPanel.Children.Add(_copyFeedback);

            controlsStack.Children.Add(CreateCard("Copy Client Config", copyPanel));
            root.Children.Add(controlsStack);

            // --- 4. Activity log section (fills remaining height) ---
            var logHeader = new DockPanel { Margin = new Thickness(0, 4, 0, 6) };
            var logTitle = new TextBlock
            {
                Text = "Activity Log (last 500 calls)",
                FontWeight = FontWeights.SemiBold,
                FontSize = 12.5,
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
            };
            DockPanel.SetDock(clearBtn, Dock.Right);
            logHeader.Children.Add(clearBtn);

            var logContainer = new DockPanel();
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
            root.Children.Add(logContainer);

            Content = root;

            foreach (AuditEntry e in _store.Snapshot())
            {
                _rows.Add(ActivityRow.FromAuditEntry(e));
            }

            _store.EntryAdded += OnEntryAdded;
            Closed += (_, __) => _store.EntryAdded -= OnEntryAdded;

            RefreshState();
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
            }));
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

        private static Border CreateCard(string heading, UIElement body)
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
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 10),
                Child = stack
            };
        }

        private static Button CreateActionButton(string label, RoutedEventHandler onClick)
        {
            var btn = new Button
            {
                Content = label,
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(0, 0, 8, 4)
            };
            btn.Click += onClick;
            return btn;
        }
    }
}
