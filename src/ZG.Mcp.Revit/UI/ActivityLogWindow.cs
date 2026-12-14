using System;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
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

    internal sealed class ActivityLogWindow : Window
    {
        private readonly ActivityLogStore _store;
        private readonly ObservableCollection<ActivityRow> _rows = new ObservableCollection<ActivityRow>();
        private readonly TextBlock _headerStatus;

        public ActivityLogWindow(ActivityLogStore store, Func<string> getStatusLine)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));

            Title = "ZG MCP — Activity Log (last 500 calls)";
            Width = 860;
            Height = 460;
            MinWidth = 600;
            MinHeight = 300;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Brushes.White;

            var root = new DockPanel { Margin = new Thickness(10) };

            // Top status + buttons bar
            var topBar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            _headerStatus = new TextBlock
            {
                Text = getStatusLine?.Invoke() ?? string.Empty,
                VerticalAlignment = VerticalAlignment.Center,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(30, 41, 59))
            };
            DockPanel.SetDock(_headerStatus, Dock.Left);
            topBar.Children.Add(_headerStatus);

            var clearBtn = new Button
            {
                Content = "Clear",
                Padding = new Thickness(12, 4, 12, 4),
                Margin = new Thickness(6, 0, 0, 0)
            };
            clearBtn.Click += (_, __) =>
            {
                _store.Clear();
                _rows.Clear();
            };
            DockPanel.SetDock(clearBtn, Dock.Right);
            topBar.Children.Add(clearBtn);

            DockPanel.SetDock(topBar, Dock.Top);
            root.Children.Add(topBar);

            // DataGrid
            var grid = new DataGrid
            {
                ItemsSource = _rows,
                AutoGenerateColumns = false,
                IsReadOnly = true,
                CanUserAddRows = false,
                CanUserDeleteRows = false,
                HeadersVisibility = DataGridHeadersVisibility.Column,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                AlternatingRowBackground = new SolidColorBrush(Color.FromRgb(248, 250, 252)),
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 12
            };

            grid.Columns.Add(new DataGridTextColumn { Header = "Time", Binding = new Binding("Time"), Width = 75 });
            grid.Columns.Add(new DataGridTextColumn { Header = "Client", Binding = new Binding("Client"), Width = 120 });
            grid.Columns.Add(new DataGridTextColumn { Header = "Tool", Binding = new Binding("Tool"), Width = 140 });
            grid.Columns.Add(new DataGridTextColumn { Header = "Status", Binding = new Binding("Status"), Width = 110 });
            grid.Columns.Add(new DataGridTextColumn { Header = "ms", Binding = new Binding("DurationMs"), Width = 60 });
            grid.Columns.Add(new DataGridTextColumn { Header = "Summary", Binding = new Binding("Summary"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });

            root.Children.Add(grid);
            Content = root;

            foreach (AuditEntry e in _store.Snapshot())
            {
                _rows.Add(ActivityRow.FromAuditEntry(e));
            }

            _store.EntryAdded += OnEntryAdded;
            Closed += (_, __) => _store.EntryAdded -= OnEntryAdded;
        }

        public void UpdateStatusLine(string text)
        {
            Dispatcher.BeginInvoke(new Action(() => _headerStatus.Text = text ?? string.Empty));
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
    }
}
