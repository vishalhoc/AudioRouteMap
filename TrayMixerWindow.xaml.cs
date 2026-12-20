using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AudioRouteMap.Models;
using AudioRouteMap.Services;
using Orientation = System.Windows.Controls.Orientation;
using FontFamily = System.Windows.Media.FontFamily;
using Brush = System.Windows.Media.Brush;

namespace AudioRouteMap;

public sealed class TrayEndpointItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public override string ToString() => Name;
}

public partial class TrayMixerWindow : Window
{
    private readonly AudioSnapshotCoordinator _coordinator;
    private readonly AudioConfigController _config;
    private readonly Action _openMainWindow;
    private readonly DispatcherTimer _timer;

    private bool _isRefreshing;
    private bool _suppressEvents;
    private bool _isDraggingMasterOut;
    private bool _isDraggingMasterIn;
    private readonly HashSet<int> _draggingPids = new();
    private string _lastAppsSig = "";
    private string _lastEpSig = "";
    private string _defaultOutId = "";
    private string _defaultInId = "";
    private bool _defaultOutMuted;
    private bool _defaultInMuted;

    private readonly Dictionary<string, AppRowWidgets> _appWidgets = new();

    private sealed class AppRowWidgets
    {
        public required TextBlock PctText { get; init; }
        public required Slider VolSlider { get; init; }
        public required Border MeterBar { get; init; }
        public required System.Windows.Controls.Button MuteBtn { get; init; }
        public required System.Windows.Controls.ComboBox OutCombo { get; init; }
        public required System.Windows.Controls.ComboBox InCombo { get; init; }
        public required TextBlock StateText { get; init; }
        public bool IsMuted { get; set; }
    }

    internal TrayMixerWindow(AudioSnapshotCoordinator coordinator, AudioConfigController config, Action openMainWindow)
    {
        InitializeComponent();
        _coordinator = coordinator;
        _config = config;
        _openMainWindow = openMainWindow;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _timer.Tick += async (_, _) => await RefreshLiveAsync();

        CloseBtn.Click += (_, _) => Hide();
        OpenMapBtn.Click += (_, _) =>
        {
            Hide();
            _openMainWindow();
        };
        RawMicAllBtn.Click += async (_, _) =>
        {
            SetStatus("Applying Raw Mic Mode to all active microphones...");
            var res = await Task.Run(() => _config.BypassAllActiveMics());
            SetStatus(res.message, !res.ok);
            await RefreshLiveAsync();
        };

        ActiveOnlyChk.Checked += async (_, _) => { _lastAppsSig = ""; await RefreshLiveAsync(); };
        ActiveOnlyChk.Unchecked += async (_, _) => { _lastAppsSig = ""; await RefreshLiveAsync(); };
        HideSelfChk.Checked += async (_, _) => { _lastAppsSig = ""; await RefreshLiveAsync(); };
        HideSelfChk.Unchecked += async (_, _) => { _lastAppsSig = ""; await RefreshLiveAsync(); };

        MasterOutCombo.SelectionChanged += async (_, _) =>
        {
            if (_suppressEvents || MasterOutCombo.SelectedValue is not string id || string.IsNullOrEmpty(id)) return;
            var res = await Task.Run(() => _config.SetDefaultEndpoint(id, "Console"));
            SetStatus(res.message, !res.ok);
            await RefreshLiveAsync();
        };
        MasterInCombo.SelectionChanged += async (_, _) =>
        {
            if (_suppressEvents || MasterInCombo.SelectedValue is not string id || string.IsNullOrEmpty(id)) return;
            var res = await Task.Run(() => _config.SetDefaultEndpoint(id, "All"));
            SetStatus(res.message, !res.ok);
            await RefreshLiveAsync();
        };

        MasterOutMuteBtn.Click += async (_, _) =>
        {
            if (string.IsNullOrEmpty(_defaultOutId)) return;
            var res = await Task.Run(() => _config.SetEndpointVolume(_defaultOutId, null, !_defaultOutMuted));
            SetStatus(res.message, !res.ok);
            await RefreshLiveAsync();
        };
        MasterInMuteBtn.Click += async (_, _) =>
        {
            if (string.IsNullOrEmpty(_defaultInId)) return;
            var res = await Task.Run(() => _config.SetEndpointVolume(_defaultInId, null, !_defaultInMuted));
            SetStatus(res.message, !res.ok);
            await RefreshLiveAsync();
        };

        MasterOutSlider.PreviewMouseLeftButtonDown += (_, _) => _isDraggingMasterOut = true;
        MasterOutSlider.PreviewMouseLeftButtonUp += async (_, _) =>
        {
            _isDraggingMasterOut = false;
            if (!string.IsNullOrEmpty(_defaultOutId))
            {
                float vol = (float)(MasterOutSlider.Value / 100.0);
                var res = await Task.Run(() => _config.SetEndpointVolume(_defaultOutId, vol, null));
                if (!res.ok) SetStatus(res.message, true);
            }
        };
        MasterOutSlider.ValueChanged += (_, _) =>
        {
            MasterOutPct.Text = $"{Math.Round(MasterOutSlider.Value)}%";
        };

        MasterInSlider.PreviewMouseLeftButtonDown += (_, _) => _isDraggingMasterIn = true;
        MasterInSlider.PreviewMouseLeftButtonUp += async (_, _) =>
        {
            _isDraggingMasterIn = false;
            if (!string.IsNullOrEmpty(_defaultInId))
            {
                float vol = (float)(MasterInSlider.Value / 100.0);
                var res = await Task.Run(() => _config.SetEndpointVolume(_defaultInId, vol, null));
                if (!res.ok) SetStatus(res.message, true);
            }
        };
        MasterInSlider.ValueChanged += (_, _) =>
        {
            MasterInPct.Text = $"{Math.Round(MasterInSlider.Value)}%";
        };

        Deactivated += (_, _) =>
        {
            if (!IsAnyDropdownOpen())
                Hide();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Hide();
        };
        IsVisibleChanged += async (_, _) =>
        {
            if (IsVisible)
            {
                PositionNearTray();
                _lastAppsSig = "";
                _lastEpSig = "";
                await RefreshLiveAsync();
                _timer.Start();
            }
            else
            {
                _timer.Stop();
            }
        };
    }

    public void ToggleNearTray()
    {
        if (IsVisible)
        {
            Hide();
        }
        else
        {
            PositionNearTray();
            Show();
            Activate();
        }
    }

    private void PositionNearTray()
    {
        var work = SystemParameters.WorkArea;
        Left = Math.Max(work.Left + 8, work.Right - Width - 12);
        Top = Math.Max(work.Top + 8, work.Bottom - Height - 12);
    }

    private bool IsAnyDropdownOpen()
    {
        if (MasterOutCombo.IsDropDownOpen || MasterInCombo.IsDropDownOpen) return true;
        foreach (var w in _appWidgets.Values)
            if (w.OutCombo.IsDropDownOpen || w.InCombo.IsDropDownOpen) return true;
        return false;
    }

    private void SetStatus(string msg, bool isErr = false)
    {
        StatusText.Text = msg;
        StatusText.Foreground = isErr
            ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(252, 165, 165))
            : new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184));
    }

    private static double PeakToWidth(float peak, double maxW)
    {
        if (peak <= 1e-4f) return 0;
        double db = 20.0 * Math.Log10(peak);
        double pct = Math.Clamp((db + 60.0) / 60.0, 0.0, 1.0);
        return pct * maxW;
    }

    private async Task RefreshLiveAsync()
    {
        if (_isRefreshing || !IsVisible) return;
        _isRefreshing = true;
        try
        {
            var snap = await Task.Run(() => _coordinator.CollectFastSnapshot());
            if (!IsVisible) return;

            var activeRender = snap.Endpoints.Where(e => e.State == "Active" && e.dataFlowEquals("Render")).OrderBy(e => e.FriendlyName).ToList();
            var activeCapture = snap.Endpoints.Where(e => e.State == "Active" && e.dataFlowEquals("Capture")).OrderBy(e => e.FriendlyName).ToList();

            var defOut = activeRender.FirstOrDefault(e => e.IsDefaultConsole) ?? activeRender.FirstOrDefault();
            var defIn = activeCapture.FirstOrDefault(e => e.IsDefaultConsole) ?? activeCapture.FirstOrDefault();
            _defaultOutId = defOut?.Id ?? "";
            _defaultInId = defIn?.Id ?? "";
            _defaultOutMuted = defOut?.Volume?.IsMuted ?? false;
            _defaultInMuted = defIn?.Volume?.IsMuted ?? false;

            string epSig = string.Join("|", activeRender.Select(e => e.Id)) + "||" + string.Join("|", activeCapture.Select(e => e.Id));
            bool dropdownOpen = IsAnyDropdownOpen();

            _suppressEvents = true;
            try
            {
                if (!dropdownOpen && epSig != _lastEpSig)
                {
                    _lastEpSig = epSig;
                    MasterOutCombo.ItemsSource = activeRender.Select(e => new TrayEndpointItem { Id = e.Id, Name = e.FriendlyName }).ToList();
                    MasterInCombo.ItemsSource = activeCapture.Select(e => new TrayEndpointItem { Id = e.Id, Name = e.FriendlyName }).ToList();
                }

                if (!dropdownOpen)
                {
                    if (!string.IsNullOrEmpty(_defaultOutId)) MasterOutCombo.SelectedValue = _defaultOutId;
                    if (!string.IsNullOrEmpty(_defaultInId)) MasterInCombo.SelectedValue = _defaultInId;
                }

                if (defOut?.Volume != null && !_isDraggingMasterOut)
                {
                    MasterOutSlider.Value = Math.Round(defOut.Volume.MasterScalar * 100);
                    MasterOutPct.Text = $"{Math.Round(defOut.Volume.MasterScalar * 100)}%";
                }
                MasterOutMuteBtn.Content = _defaultOutMuted ? "Unmute" : "Mute";
                MasterOutMuteBtn.BorderBrush = _defaultOutMuted
                    ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(248, 113, 113))
                    : new SolidColorBrush(System.Windows.Media.Color.FromRgb(46, 63, 92));
                MasterOutMeter.Width = PeakToWidth(defOut?.PeakMeter?.MasterPeak ?? 0f, Math.Max(100, MasterOutSlider.ActualWidth));

                if (defIn?.Volume != null && !_isDraggingMasterIn)
                {
                    MasterInSlider.Value = Math.Round(defIn.Volume.MasterScalar * 100);
                    MasterInPct.Text = $"{Math.Round(defIn.Volume.MasterScalar * 100)}%";
                }
                MasterInMuteBtn.Content = _defaultInMuted ? "Unmute" : "Mute";
                MasterInMuteBtn.BorderBrush = _defaultInMuted
                    ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(248, 113, 113))
                    : new SolidColorBrush(System.Windows.Media.Color.FromRgb(46, 63, 92));
                MasterInMeter.Width = PeakToWidth(defIn?.PeakMeter?.MasterPeak ?? 0f, Math.Max(100, MasterInSlider.ActualWidth));

                bool activeOnly = ActiveOnlyChk.IsChecked == true;
                bool hideSelf = HideSelfChk.IsChecked == true;
                int selfPid = Environment.ProcessId;

                var sessions = snap.Sessions
                    .Where(s => !hideSelf || s.ProcessId != selfPid)
                    .Where(s => !activeOnly || s.State == "Active" || s.PeakLevel > 0.00005f)
                    .GroupBy(s => $"{s.ProcessId}|{s.EndpointId}")
                    .Select(g => g.OrderByDescending(x => x.PeakLevel).First())
                    .OrderByDescending(s => s.PeakLevel > 0.00005f)
                    .ThenByDescending(s => s.State == "Active")
                    .ThenBy(s => s.ProcessName)
                    .ToList();

                AppsHeaderText.Text = $"AUDIO APPS ({sessions.Count})";
                SubtitleText.Text = $"{activeRender.Count} out · {activeCapture.Count} mic · {sessions.Count} app{(sessions.Count == 1 ? "" : "s")}";

                string appsSig = epSig + "::" + string.Join(",", sessions.Select(s => s.Key));
                if (!dropdownOpen && appsSig != _lastAppsSig)
                {
                    _lastAppsSig = appsSig;
                    RebuildAppRows(sessions, activeRender, activeCapture);
                }
                else
                {
                    // Smooth in-place meter/volume/mute/override update without disturbing open dropdowns
                    foreach (var s in sessions)
                    {
                        if (!_appWidgets.TryGetValue(s.Key, out var w)) continue;
                        if (!_draggingPids.Contains(s.ProcessId))
                        {
                            double pct = Math.Round(s.VolumeScalar * 100);
                            w.VolSlider.Value = pct;
                            w.PctText.Text = $"{pct}%";
                        }
                        w.IsMuted = s.IsMuted;
                        w.MuteBtn.Content = s.IsMuted ? "Unmute" : "Mute";
                        w.MuteBtn.BorderBrush = s.IsMuted
                            ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(248, 113, 113))
                            : new SolidColorBrush(System.Windows.Media.Color.FromRgb(46, 63, 92));
                        w.MeterBar.Width = PeakToWidth(s.PeakLevel, 290);
                        w.StateText.Text = s.PeakLevel > 0.00005f ? "LIVE" : s.State.ToUpperInvariant();
                        w.StateText.Foreground = s.PeakLevel > 0.00005f
                            ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(52, 211, 153))
                            : new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184));
                    }
                }
            }
            finally
            {
                _suppressEvents = false;
            }
        }
        catch (Exception ex)
        {
            SetStatus($"Refresh error: {ex.Message}", true);
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    private void RebuildAppRows(List<AudioSessionInfo> sessions, List<AudioEndpointInfo> renderEps, List<AudioEndpointInfo> captureEps)
    {
        AppsListPanel.Children.Clear();
        _appWidgets.Clear();

        if (sessions.Count == 0)
        {
            AppsListPanel.Children.Add(new TextBlock
            {
                Text = "No active audio apps right now. Uncheck 'Active only' to see idle sessions.",
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184)),
                FontSize = 11,
                Margin = new Thickness(6, 18, 6, 18),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        var outOptions = new List<TrayEndpointItem> { new() { Id = "", Name = "System Default Output" } };
        outOptions.AddRange(renderEps.Select(e => new TrayEndpointItem { Id = e.Id, Name = e.FriendlyName }));
        var inOptions = new List<TrayEndpointItem> { new() { Id = "", Name = "System Default Input" } };
        inOptions.AddRange(captureEps.Select(e => new TrayEndpointItem { Id = e.Id, Name = e.FriendlyName }));

        foreach (var s in sessions)
        {
            var card = new Border
            {
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(21, 30, 46)),
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(38, 52, 75)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(9, 7, 9, 8),
                Margin = new Thickness(0, 0, 0, 7)
            };

            var root = new StackPanel();

            // Row 1: App Name + State + PID + Reset
            var topGrid = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleStack = new StackPanel { Orientation = Orientation.Horizontal };
            titleStack.Children.Add(new TextBlock
            {
                Text = s.ProcessName,
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(241, 245, 249)),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                MaxWidth = 225,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            titleStack.Children.Add(new TextBlock
            {
                Text = $" · {s.ProcessId}",
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(100, 116, 139)),
                FontSize = 10,
                FontFamily = new FontFamily("Consolas"),
                VerticalAlignment = VerticalAlignment.Center
            });
            Grid.SetColumn(titleStack, 0);
            topGrid.Children.Add(titleStack);

            var stateLbl = new TextBlock
            {
                Text = s.PeakLevel > 0.00005f ? "LIVE" : s.State.ToUpperInvariant(),
                Foreground = s.PeakLevel > 0.00005f
                    ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(52, 211, 153))
                    : new SolidColorBrush(System.Windows.Media.Color.FromRgb(148, 163, 184)),
                FontSize = 9.5,
                FontFamily = new FontFamily("Consolas"),
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            };
            Grid.SetColumn(stateLbl, 1);
            topGrid.Children.Add(stateLbl);

            var resetBtn = new System.Windows.Controls.Button
            {
                Style = (Style)FindResource("DarkBtn"),
                Content = "↺",
                ToolTip = "Reset app Output & Input routing to System Default",
                Padding = new Thickness(5, 1, 5, 1),
                FontSize = 10.5
            };
            resetBtn.Click += async (_, _) =>
            {
                var r1 = await Task.Run(() => _config.SetAppAudioEndpoint((uint)s.ProcessId, "Render", ""));
                var r2 = await Task.Run(() => _config.SetAppAudioEndpoint((uint)s.ProcessId, "Capture", ""));
                SetStatus(r1.ok || r2.ok ? $"Reset {s.ProcessName} to System Default." : r1.message, !(r1.ok || r2.ok));
                _lastAppsSig = "";
                await RefreshLiveAsync();
            };
            Grid.SetColumn(resetBtn, 2);
            topGrid.Children.Add(resetBtn);
            root.Children.Add(topGrid);

            // Row 2: Volume slider + % + Mute
            var volGrid = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            volGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            volGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            volGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(54) });

            var slider = new Slider { Minimum = 0, Maximum = 100, Value = Math.Round(s.VolumeScalar * 100), VerticalAlignment = VerticalAlignment.Center };
            var pctTxt = new TextBlock
            {
                Text = $"{Math.Round(s.VolumeScalar * 100)}%",
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(226, 232, 240)),
                FontSize = 10.5,
                FontFamily = new FontFamily("Consolas"),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                Margin = new Thickness(0, 0, 6, 0)
            };
            var muteBtn = new System.Windows.Controls.Button
            {
                Style = (Style)FindResource("DarkBtn"),
                Content = s.IsMuted ? "Unmute" : "Mute",
                Padding = new Thickness(4, 2, 4, 2),
                FontSize = 10,
                BorderBrush = s.IsMuted
                    ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(248, 113, 113))
                    : new SolidColorBrush(System.Windows.Media.Color.FromRgb(46, 63, 92))
            };

            slider.PreviewMouseLeftButtonDown += (_, _) => _draggingPids.Add(s.ProcessId);
            slider.PreviewMouseLeftButtonUp += async (_, _) =>
            {
                _draggingPids.Remove(s.ProcessId);
                float v = (float)(slider.Value / 100.0);
                var r = await Task.Run(() => _config.SetSessionVolume(s.EndpointId, s.ProcessId, s.SessionInstanceIdentifier, v, null));
                if (!r.ok) SetStatus(r.message, true);
            };
            slider.ValueChanged += (_, _) => pctTxt.Text = $"{Math.Round(slider.Value)}%";

            Grid.SetColumn(slider, 0);
            Grid.SetColumn(pctTxt, 1);
            Grid.SetColumn(muteBtn, 2);
            volGrid.Children.Add(slider);
            volGrid.Children.Add(pctTxt);
            volGrid.Children.Add(muteBtn);
            root.Children.Add(volGrid);

            // Live peak bar
            var meterTrack = new Border { Height = 3, Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(29, 39, 59)), CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 0, 6) };
            var meterBar = new Border { Height = 3, Background = (Brush)FindResource("MeterBrush"), CornerRadius = new CornerRadius(2), HorizontalAlignment = System.Windows.HorizontalAlignment.Left, Width = PeakToWidth(s.PeakLevel, 290) };
            meterTrack.Child = meterBar;
            root.Children.Add(meterTrack);

            // Row 3: Output & Input device selectors
            var routeGrid = new Grid();
            routeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
            routeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            routeGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            routeGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var outLbl = new TextBlock { Text = "OUT", Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(56, 189, 248)), FontSize = 9.5, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
            var outCombo = new System.Windows.Controls.ComboBox
            {
                Style = (Style)FindResource("DarkCombo"),
                ItemsSource = outOptions,
                DisplayMemberPath = "Name",
                SelectedValuePath = "Id",
                SelectedValue = s.PersistedOutputEndpointId ?? "",
                Margin = new Thickness(0, 0, 0, 4)
            };
            var inLbl = new TextBlock { Text = "IN", Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(52, 211, 153)), FontSize = 9.5, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
            var inCombo = new System.Windows.Controls.ComboBox
            {
                Style = (Style)FindResource("DarkCombo"),
                ItemsSource = inOptions,
                DisplayMemberPath = "Name",
                SelectedValuePath = "Id",
                SelectedValue = s.PersistedInputEndpointId ?? ""
            };

            outCombo.SelectionChanged += async (_, _) =>
            {
                if (_suppressEvents || outCombo.SelectedValue is not string targetId) return;
                var r = await Task.Run(() => _config.SetAppAudioEndpoint((uint)s.ProcessId, "Render", targetId));
                SetStatus(r.message, !r.ok);
            };
            inCombo.SelectionChanged += async (_, _) =>
            {
                if (_suppressEvents || inCombo.SelectedValue is not string targetId) return;
                var r = await Task.Run(() => _config.SetAppAudioEndpoint((uint)s.ProcessId, "Capture", targetId));
                SetStatus(r.message, !r.ok);
            };

            var widgets = new AppRowWidgets
            {
                PctText = pctTxt,
                VolSlider = slider,
                MeterBar = meterBar,
                MuteBtn = muteBtn,
                OutCombo = outCombo,
                InCombo = inCombo,
                StateText = stateLbl,
                IsMuted = s.IsMuted
            };
            muteBtn.Click += async (_, _) =>
            {
                var r = await Task.Run(() => _config.SetSessionVolume(s.EndpointId, s.ProcessId, s.SessionInstanceIdentifier, null, !widgets.IsMuted));
                SetStatus(r.message, !r.ok);
                await RefreshLiveAsync();
            };

            Grid.SetRow(outLbl, 0); Grid.SetColumn(outLbl, 0);
            Grid.SetRow(outCombo, 0); Grid.SetColumn(outCombo, 1);
            Grid.SetRow(inLbl, 1); Grid.SetColumn(inLbl, 0);
            Grid.SetRow(inCombo, 1); Grid.SetColumn(inCombo, 1);
            routeGrid.Children.Add(outLbl);
            routeGrid.Children.Add(outCombo);
            routeGrid.Children.Add(inLbl);
            routeGrid.Children.Add(inCombo);
            root.Children.Add(routeGrid);

            card.Child = root;
            AppsListPanel.Children.Add(card);
            _appWidgets[s.Key] = widgets;
        }
    }
}

internal static class EndpointFlowExt
{
    public static bool dataFlowEquals(this AudioEndpointInfo e, string flow) =>
        string.Equals(e.DataFlow, flow, StringComparison.OrdinalIgnoreCase);
}
