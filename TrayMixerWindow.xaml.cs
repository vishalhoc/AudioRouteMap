using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using AudioRouteMap.Models;
using AudioRouteMap.Services;
using Orientation = System.Windows.Controls.Orientation;
using FontFamily = System.Windows.Media.FontFamily;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using Color = System.Windows.Media.Color;
using Path = System.Windows.Shapes.Path;
using Panel = System.Windows.Controls.Panel;

namespace AudioRouteMap;

public sealed class TrayEndpointItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public override string ToString() => Name;
}

public sealed class TrayFormatItem
{
    public uint SampleRate { get; set; }
    public ushort BitsPerSample { get; set; }
    public ushort Channels { get; set; }
    public bool IsFloat { get; set; }
    public string Label { get; set; } = "";
    public string Key => $"{SampleRate}|{BitsPerSample}|{Channels}|{(IsFloat ? 1 : 0)}";
    public override string ToString() => Label;
}

public partial class TrayMixerWindow : Window
{
    // Crisp 16x16 vector icon paths
    private const string ICO_VOL_ON = "M2,6 H5 L9,2.5 V13.5 L5,10 H2 Z M11.5,5.2 Q13.5,8 11.5,10.8 M13.4,3.2 Q16.6,8 13.4,12.8";
    private const string ICO_VOL_OFF = "M2,6 H5 L9,2.5 V13.5 L5,10 H2 Z M11.5,5.5 L15,10.5 M15,5.5 L11.5,10.5";
    private const string ICO_SPARK = "M8,1.5 L9.7,5.7 L14,7.5 L9.7,9.3 L8,13.5 L6.3,9.3 L2,7.5 L6.3,5.7 Z";
    private const string ICO_VC = "M8,2 A2.4,2.4 0 0 1 10.4,4.4 V8 A2.4,2.4 0 0 1 5.6,8 V4.4 A2.4,2.4 0 0 1 8,2 Z M4,8 A4,4 0 0 0 12,8 M8,12 V14.5";
    private const string ICO_AGC = "M2.5,11 A5.8,5.8 0 1 1 13.5,11 M8,10.5 L11.5,6.2";
    private const string ICO_LOUD = "M2,12 V9 M5.5,12 V6.5 M9,12 V4 M12.5,12 V2";
    private const string ICO_LOCK = "M4,7 H12 V13.5 H4 Z M5.5,7 V4.8 A2.5,2.5 0 0 1 10.5,4.8 V7";
    private const string ICO_BOLT = "M9,1.5 L3,9 H7.8 L7,14.5 L13,7 H8.2 Z";
    private const string ICO_SHIELD = "M8,1.5 L13.5,3.8 V7.6 C13.5,11 11.1,13.5 8,14.5 C4.9,13.5 2.5,11 2.5,7.6 V3.8 Z";
    private const string ICO_DUCK = "M3,3.5 L5.2,3 L6.6,6 L5,7.2 A8,8 0 0 0 8.8,11 L10,9.4 L13,10.8 L12.5,13 C12,13.8 11,14 10,13.9 A11,11 0 0 1 2.1,6 C2,5 2.2,4 3,3.5 Z";
    private const string ICO_MONO = "M5.5,8 A3.2,3.2 0 1 1 5.5,7.99 M10.5,8 A3.2,3.2 0 1 1 10.5,7.99";
    private const string ICO_RESET = "M3,8 A5,5 0 1 1 4.5,11.6 M3,8 V4.5 M3,8 H6.5";
    private const string ICO_CHEV_DOWN = "M4,6 L8,10 L12,6";
    private const string ICO_CHEV_RIGHT = "M6,4 L10,8 L6,12";

    private readonly AudioSnapshotCoordinator _coordinator;
    private readonly AudioConfigController _config;
    private readonly Action _openMainWindow;
    private readonly Action? _onHidden;
    private readonly DispatcherTimer _timer;

    private bool _isRefreshing;
    private bool _suppressEvents;
    private bool _isDraggingMasterOut;
    private bool _isDraggingMasterIn;
    private readonly HashSet<int> _draggingPids = new();
    private readonly HashSet<string> _draggingEpIds = new(StringComparer.OrdinalIgnoreCase);

    private string _activeTab = "apps"; // "apps" | "devices"
    private readonly HashSet<string> _collapsedAppKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _expandedDeviceIds = new(StringComparer.OrdinalIgnoreCase);

    private string _lastAppsSig = "";
    private string _lastDevSig = "";
    private string _lastEpSig = "";
    private string _lastFxSig = "";
    private string _defaultOutId = "";
    private string _defaultInId = "";
    private bool _defaultOutMuted;
    private bool _defaultInMuted;

    private readonly Dictionary<string, AppRowWidgets> _appWidgets = new();
    private readonly Dictionary<string, DeviceRowWidgets> _devWidgets = new(StringComparer.OrdinalIgnoreCase);

    private sealed class AppRowWidgets
    {
        public required TextBlock PctText { get; init; }
        public required Slider VolSlider { get; init; }
        public required Border MeterBar { get; init; }
        public required Button MuteBtn { get; init; }
        public required ComboBox OutCombo { get; init; }
        public required ComboBox InCombo { get; init; }
        public required TextBlock StateText { get; init; }
        public required Ellipse LiveDot { get; init; }
        public required FrameworkElement BodyPanel { get; init; }
        public required Button ChevronBtn { get; init; }
        public bool IsMuted { get; set; }
    }

    private sealed class DeviceRowWidgets
    {
        public required TextBlock PctText { get; init; }
        public required TextBlock DbText { get; init; }
        public required Slider VolSlider { get; init; }
        public required Border MeterBar { get; init; }
        public required Button MuteBtn { get; init; }
        public required ComboBox? FormatCombo { get; init; }
        public required FrameworkElement BodyPanel { get; init; }
        public required Button ChevronBtn { get; init; }
        public bool IsMuted { get; set; }
    }

    internal TrayMixerWindow(AudioSnapshotCoordinator coordinator, AudioConfigController config, Action openMainWindow, Action? onHidden = null)
    {
        InitializeComponent();
        _coordinator = coordinator;
        _config = config;
        _openMainWindow = openMainWindow;
        _onHidden = onHidden;
        ApplyTheme();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _timer.Tick += async (_, _) =>
        {
            await RefreshLiveAsync();
            UpdateDspStatusBar();
        };

        CloseBtn.Click += (_, _) => Hide();
        OpenMapBtn.Click += (_, _) => { Hide(); _openMainWindow(); };
        DspStopAllBtn.Click += (_, _) =>
        {
            var r = VstAudioEngine.Instance.StopAll();
            SetStatus(r.message, !r.ok);
            UpdateDspStatusBar();
        };

        // Tabs
        TabAppsBtn.Click += async (_, _) => await SwitchTabAsync("apps");
        TabDevicesBtn.Click += async (_, _) => await SwitchTabAsync("devices");

        // Persistent collapse states
        MasterOutCollapseBtn.Click += (_, _) =>
        {
            SettingsService.Update(s => s.TrayOutCollapsed = !s.TrayOutCollapsed);
            ApplyStaticCollapseStates();
        };
        MasterInCollapseBtn.Click += (_, _) =>
        {
            SettingsService.Update(s => s.TrayInCollapsed = !s.TrayInCollapsed);
            ApplyStaticCollapseStates();
        };
        DevOutSectionBtn.Click += (_, _) =>
        {
            SettingsService.Update(s => s.TrayDevOutCollapsed = !s.TrayDevOutCollapsed);
            ApplyStaticCollapseStates();
        };
        DevInSectionBtn.Click += (_, _) =>
        {
            SettingsService.Update(s => s.TrayDevInCollapsed = !s.TrayDevInCollapsed);
            ApplyStaticCollapseStates();
        };

        AppsToggleAllBtn.Click += (_, _) =>
        {
            bool anyExpanded = _appWidgets.Any(kv => kv.Value.BodyPanel.Visibility == Visibility.Visible);
            foreach (var kv in _appWidgets)
            {
                if (anyExpanded) _collapsedAppKeys.Add(kv.Key);
                else _collapsedAppKeys.Remove(kv.Key);
                kv.Value.BodyPanel.Visibility = anyExpanded ? Visibility.Collapsed : Visibility.Visible;
                SetChevron(kv.Value.ChevronBtn, !anyExpanded);
            }
            UpdateAppsToggleAllLabel();
            AnchorToTrayBottom();
        };

        DevToggleAllBtn.Click += (_, _) =>
        {
            bool anyCollapsed = _devWidgets.Any(kv => kv.Value.BodyPanel.Visibility != Visibility.Visible);
            foreach (var kv in _devWidgets)
            {
                if (anyCollapsed) _expandedDeviceIds.Add(kv.Key);
                else _expandedDeviceIds.Remove(kv.Key);
                kv.Value.BodyPanel.Visibility = anyCollapsed ? Visibility.Visible : Visibility.Collapsed;
                SetChevron(kv.Value.ChevronBtn, anyCollapsed);
            }
            UpdateDevToggleAllLabel();
            AnchorToTrayBottom();
        };

        ShowDisabledDevChk.Checked += async (_, _) => { _lastDevSig = ""; await RefreshLiveAsync(); };
        ShowDisabledDevChk.Unchecked += async (_, _) => { _lastDevSig = ""; await RefreshLiveAsync(); };

        ActiveOnlyChk.IsChecked = SettingsService.Current.TrayActiveOnly;
        HideSelfChk.IsChecked = SettingsService.Current.TrayHideSelf;
        HideSysChk.IsChecked = SettingsService.Current.TrayHideSystemSounds;

        ActiveOnlyChk.Checked += async (_, _) => { SettingsService.Update(x => x.TrayActiveOnly = true); _lastAppsSig = ""; await RefreshLiveAsync(); };
        ActiveOnlyChk.Unchecked += async (_, _) => { SettingsService.Update(x => x.TrayActiveOnly = false); _lastAppsSig = ""; await RefreshLiveAsync(); };
        HideSysChk.Checked += async (_, _) => { SettingsService.Update(x => x.TrayHideSystemSounds = true); _lastAppsSig = ""; await RefreshLiveAsync(); };
        HideSysChk.Unchecked += async (_, _) => { SettingsService.Update(x => x.TrayHideSystemSounds = false); _lastAppsSig = ""; await RefreshLiveAsync(); };
        HideSelfChk.Checked += async (_, _) => { SettingsService.Update(x => x.TrayHideSelf = true); _lastAppsSig = ""; await RefreshLiveAsync(); };
        HideSelfChk.Unchecked += async (_, _) => { SettingsService.Update(x => x.TrayHideSelf = false); _lastAppsSig = ""; await RefreshLiveAsync(); };

        MasterOutCombo.SelectionChanged += async (_, _) =>
        {
            if (_suppressEvents || MasterOutCombo.SelectedValue is not string id || string.IsNullOrEmpty(id)) return;
            var res = await Task.Run(() => _config.SetDefaultEndpoint(id, "Console"));
            SetStatus(res.message, !res.ok);
            _lastFxSig = "";
            await RefreshLiveAsync();
        };
        MasterInCombo.SelectionChanged += async (_, _) =>
        {
            if (_suppressEvents || MasterInCombo.SelectedValue is not string id || string.IsNullOrEmpty(id)) return;
            var res = await Task.Run(() => _config.SetDefaultEndpoint(id, "Console"));
            SetStatus(res.message, !res.ok);
            _lastFxSig = "";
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
        MasterOutSlider.LostMouseCapture += (_, _) => _isDraggingMasterOut = false;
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
        MasterOutSlider.ValueChanged += (_, _) => MasterOutPct.Text = $"{Math.Round(MasterOutSlider.Value)}%";
        MasterOutSlider.PreviewMouseWheel += async (_, e) =>
        {
            if (string.IsNullOrEmpty(_defaultOutId)) return;
            MasterOutSlider.Value = Math.Clamp(MasterOutSlider.Value + (e.Delta > 0 ? 2 : -2), 0, 100);
            e.Handled = true;
            float vol = (float)(MasterOutSlider.Value / 100.0);
            await Task.Run(() => _config.SetEndpointVolume(_defaultOutId, vol, null));
        };
        MasterOutSlider.KeyUp += async (_, _) =>
        {
            if (string.IsNullOrEmpty(_defaultOutId)) return;
            float vol = (float)(MasterOutSlider.Value / 100.0);
            await Task.Run(() => _config.SetEndpointVolume(_defaultOutId, vol, null));
        };

        MasterInSlider.PreviewMouseLeftButtonDown += (_, _) => _isDraggingMasterIn = true;
        MasterInSlider.LostMouseCapture += (_, _) => _isDraggingMasterIn = false;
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
        MasterInSlider.ValueChanged += (_, _) => MasterInPct.Text = $"{Math.Round(MasterInSlider.Value)}%";
        MasterInSlider.PreviewMouseWheel += async (_, e) =>
        {
            if (string.IsNullOrEmpty(_defaultInId)) return;
            MasterInSlider.Value = Math.Clamp(MasterInSlider.Value + (e.Delta > 0 ? 2 : -2), 0, 100);
            e.Handled = true;
            float vol = (float)(MasterInSlider.Value / 100.0);
            await Task.Run(() => _config.SetEndpointVolume(_defaultInId, vol, null));
        };
        MasterInSlider.KeyUp += async (_, _) =>
        {
            if (string.IsNullOrEmpty(_defaultInId)) return;
            float vol = (float)(MasterInSlider.Value / 100.0);
            await Task.Run(() => _config.SetEndpointVolume(_defaultInId, vol, null));
        };

        SizeChanged += (_, _) => { if (IsVisible) AnchorToTrayBottom(); };
        Deactivated += (_, _) => { if (!IsAnyDropdownOpen()) Hide(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Hide(); };
        IsVisibleChanged += async (_, _) =>
        {
            if (IsVisible)
            {
                ApplyTabVisuals();
                ApplyStaticCollapseStates();
                PositionNearTray();
                _lastAppsSig = "";
                _lastDevSig = "";
                _lastEpSig = "";
                _lastFxSig = "";
                await RefreshLiveAsync();
                UpdateDspStatusBar();
                _timer.Start();
            }
            else
            {
                _timer.Stop();
                AppsListPanel.Children.Clear();
                DevOutListPanel.Children.Clear();
                DevInListPanel.Children.Clear();
                _appWidgets.Clear();
                _devWidgets.Clear();
                _lastAppsSig = "";
                _lastDevSig = "";
                _onHidden?.Invoke();
            }
        };

        ApplyTabVisuals();
        ApplyStaticCollapseStates();
    }

    private async Task SwitchTabAsync(string tab)
    {
        if (_activeTab == tab) return;
        _activeTab = tab;
        ApplyTabVisuals();
        if (tab == "devices") _lastDevSig = "";
        else _lastAppsSig = "";
        MainScroll.ScrollToTop();
        await RefreshLiveAsync();
        AnchorToTrayBottom();
    }

    private void ApplyTabVisuals()
    {
        bool isApps = _activeTab == "apps";
        AppsTabPanel.Visibility = isApps ? Visibility.Visible : Visibility.Collapsed;
        DevicesTabPanel.Visibility = isApps ? Visibility.Collapsed : Visibility.Visible;

        TabAppsBtn.Background = isApps ? Rgb(22, 42, 68) : Brushes.Transparent;
        TabAppsBtn.BorderBrush = isApps ? Argb(150, 56, 189, 248) : Brushes.Transparent;
        TabAppsBtn.Foreground = isApps ? Rgb(186, 230, 253) : Rgb(148, 163, 184);

        TabDevicesBtn.Background = !isApps ? Rgb(22, 42, 68) : Brushes.Transparent;
        TabDevicesBtn.BorderBrush = !isApps ? Argb(150, 52, 211, 153) : Brushes.Transparent;
        TabDevicesBtn.Foreground = !isApps ? Rgb(167, 243, 208) : Rgb(148, 163, 184);
    }

    private void ApplyStaticCollapseStates()
    {
        var s = SettingsService.Current;
        MasterOutBody.Visibility = s.TrayOutCollapsed ? Visibility.Collapsed : Visibility.Visible;
        SetChevron(MasterOutCollapseBtn, !s.TrayOutCollapsed);

        MasterInBody.Visibility = s.TrayInCollapsed ? Visibility.Collapsed : Visibility.Visible;
        SetChevron(MasterInCollapseBtn, !s.TrayInCollapsed);

        DevOutListPanel.Visibility = s.TrayDevOutCollapsed ? Visibility.Collapsed : Visibility.Visible;
        SetChevron(DevOutSectionBtn, !s.TrayDevOutCollapsed);

        DevInListPanel.Visibility = s.TrayDevInCollapsed ? Visibility.Collapsed : Visibility.Visible;
        SetChevron(DevInSectionBtn, !s.TrayDevInCollapsed);

        AnchorToTrayBottom();
    }

    private static void SetChevron(Button btn, bool expanded)
    {
        btn.Content = MakeIcon(expanded ? ICO_CHEV_DOWN : ICO_CHEV_RIGHT, Color.FromRgb(148, 163, 184), 11);
    }

    private void UpdateAppsToggleAllLabel()
    {
        bool anyExpanded = _appWidgets.Any(kv => kv.Value.BodyPanel.Visibility == Visibility.Visible);
        AppsToggleAllBtn.Content = anyExpanded ? "Collapse all" : "Expand all";
        AppsToggleAllBtn.Visibility = _appWidgets.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateDevToggleAllLabel()
    {
        bool anyCollapsed = _devWidgets.Any(kv => kv.Value.BodyPanel.Visibility != Visibility.Visible);
        DevToggleAllBtn.Content = anyCollapsed ? "Expand all" : "Collapse all";
        DevToggleAllBtn.Visibility = _devWidgets.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ToggleNearTray()
    {
        if (IsVisible) Hide();
        else { PositionNearTray(); Show(); Activate(); }
    }

    private void PositionNearTray()
    {
        var work = SystemParameters.WorkArea;
        Width = 448;
        MaxHeight = Math.Max(320, work.Height - 12);
        Left = Math.Max(work.Left + 4, work.Right - 448 - 4);
        AnchorToTrayBottom();
    }

    private void AnchorToTrayBottom()
    {
        var work = SystemParameters.WorkArea;
        Width = 448;
        MaxHeight = Math.Max(320, work.Height - 12);
        double h = ActualHeight > 0 ? Math.Min(ActualHeight, MaxHeight) : Math.Min(Height, MaxHeight);
        if (double.IsNaN(h) || h <= 0) h = 420;
        Left = Math.Max(work.Left + 4, work.Right - 448 - 4);
        Top = Math.Max(work.Top + 4, work.Bottom - h - 4);
    }

    private bool IsAnyDropdownOpen()
    {
        if (MasterOutCombo.IsDropDownOpen || MasterInCombo.IsDropDownOpen) return true;
        foreach (var w in _appWidgets.Values)
            if (w.OutCombo.IsDropDownOpen || w.InCombo.IsDropDownOpen) return true;
        foreach (var w in _devWidgets.Values)
            if (w.FormatCombo?.IsDropDownOpen == true) return true;
        return false;
    }

    private static readonly SolidColorBrush BrushLive = Freeze(Rgb(52, 211, 153));
    private static readonly SolidColorBrush BrushCyan = Freeze(Rgb(56, 189, 248));
    private static readonly SolidColorBrush BrushDim = Freeze(Rgb(148, 163, 184));
    private static readonly SolidColorBrush BrushIdle = Freeze(Rgb(71, 85, 105));
    private static SolidColorBrush Freeze(SolidColorBrush b) { b.Freeze(); return b; }
    private static SolidColorBrush Rgb(byte r, byte g, byte b) => new(Color.FromRgb(r, g, b));
    private static SolidColorBrush Argb(byte a, byte r, byte g, byte b) => new(Color.FromArgb(a, r, g, b));

    private static UIElement MakeIcon(string pathData, Color stroke, double size = 12) => new Viewbox
    {
        Width = size,
        Height = size,
        Child = new Canvas
        {
            Width = 16,
            Height = 16,
            Children =
            {
                new Path
                {
                    Data = Geometry.Parse(pathData),
                    Stroke = new SolidColorBrush(stroke),
                    StrokeThickness = 1.6,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round
                }
            }
        }
    };

    private Button MakeEffectChip(string iconData, string shortLabel, string tip, bool? activeState, Color onColor, Action onClick, bool forceAccent = false)
    {
        bool known = activeState.HasValue;
        bool isOn = activeState == true;
        Color fg = !known ? Color.FromRgb(100, 116, 139) : (forceAccent ? onColor : (isOn ? onColor : Color.FromRgb(148, 163, 184)));
        var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(MakeIcon(iconData, fg, 10.5));
        if (!string.IsNullOrEmpty(shortLabel))
        {
            sp.Children.Add(new TextBlock
            {
                Text = shortLabel,
                FontSize = 9.5,
                FontFamily = new FontFamily("Consolas"),
                Foreground = new SolidColorBrush(fg),
                Margin = new Thickness(3.5, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        var btn = new Button
        {
            Style = (Style)FindResource("IconChipBtn"),
            Content = sp,
            ToolTip = tip,
            IsEnabled = known,
            Background = forceAccent
                ? Argb(40, onColor.R, onColor.G, onColor.B)
                : (isOn ? Argb(34, onColor.R, onColor.G, onColor.B) : Rgb(13, 20, 34)),
            BorderBrush = forceAccent
                ? Argb(170, onColor.R, onColor.G, onColor.B)
                : (isOn ? Argb(135, onColor.R, onColor.G, onColor.B) : Rgb(34, 48, 71))
        };
        if (known) btn.Click += (_, _) => onClick();
        return btn;
    }

    private void SetStatus(string msg, bool isErr = false)
    {
        StatusText.Text = msg;
        StatusText.Foreground = isErr ? Rgb(252, 165, 165) : Rgb(148, 163, 184);
    }

    private static double PeakToWidth(float peak, double maxW)
    {
        if (peak <= 1e-4f) return 0;
        double db = 20.0 * Math.Log10(peak);
        return Math.Clamp((db + 60.0) / 60.0, 0.0, 1.0) * maxW;
    }

    private void UpdateMuteIconButton(Button btn, bool muted)
    {
        btn.Content = MakeIcon(muted ? ICO_VOL_OFF : ICO_VOL_ON,
            muted ? Color.FromRgb(252, 165, 165) : Color.FromRgb(226, 232, 240), 11.5);
        btn.Background = muted ? Argb(48, 248, 113, 113) : Rgb(22, 34, 54);
        btn.BorderBrush = muted ? Argb(165, 248, 113, 113) : Rgb(41, 58, 85);
        btn.ToolTip = muted ? "Unmute" : "Mute";
    }

    private async Task RunAndRefresh(Func<(bool ok, string message)> work)
    {
        var r = await Task.Run(work);
        SetStatus(r.message, !r.ok);
        _lastFxSig = "";
        _lastDevSig = "";
        _lastAppsSig = "";
        await RefreshLiveAsync();
    }

    private void PopulateEndpointEffectChips(Panel target, AudioEndpointInfo ep, string rawLabel = "All Raw")
    {
        var cyan = Color.FromRgb(56, 189, 248);
        var green = Color.FromRgb(52, 211, 153);
        var amber = Color.FromRgb(251, 191, 36);
        var violet = Color.FromRgb(167, 139, 250);

        target.Children.Clear();
        bool hasAnyApo = ep.HasStandardApos || ep.HasCompositeApos || ep.HasOffloadApos || ep.HasVoiceClarityApo || (ep.ApoPipeline?.Stages?.Count ?? 0) > 0;
        bool apoOn = hasAnyApo && ep.DisableSysFx != true;
        if (ep.dataFlowEquals("Render"))
        {
            target.Children.Add(MakeEffectChip(ICO_SPARK, "APO",
                hasAnyApo
                    ? $"[{ep.FriendlyName}] APO / SysFx: {(apoOn ? "ON" : "OFF (Bypassed)")} — click to toggle Disable_SysFx"
                    : $"[{ep.FriendlyName}] No APOs registered on this endpoint (Disable_SysFx: {(ep.DisableSysFx == true ? "1" : "0")}) — click to toggle",
                hasAnyApo ? apoOn : (bool?)null, amber, () => _ = RunAndRefresh(() => _config.SetSysFxEnabled(ep.Id, !(ep.DisableSysFx != true)))));
            target.Children.Add(MakeEffectChip(ICO_LOCK, "Ex.A",
                $"[{ep.FriendlyName}] Allow Exclusive Mode (Ex.A): {(ep.AllowExclusiveMode ? "ON" : "OFF")} — lets apps bypass audiodg.exe",
                ep.AllowExclusiveMode, cyan, () => _ = RunAndRefresh(() => _config.SetExclusiveMode(ep.Id, !ep.AllowExclusiveMode, null))));
            target.Children.Add(MakeEffectChip(ICO_BOLT, "Ex.P",
                $"[{ep.FriendlyName}] Exclusive Priority (Ex.P): {(ep.ExclusiveModePriority ? "ON" : "OFF")} — click to toggle",
                ep.ExclusiveModePriority, violet, () => _ = RunAndRefresh(() => _config.SetExclusiveMode(ep.Id, null, !ep.ExclusiveModePriority))));
            target.Children.Add(MakeEffectChip(ICO_SHIELD, rawLabel,
                $"1-click bypass ALL Output FX on '{ep.FriendlyName}': APO OFF + Ex.A & Ex.P ON",
                true, green, () => _ = RunAndRefresh(() =>
                {
                    var r1 = _config.SetSysFxEnabled(ep.Id, false);
                    var r2 = _config.SetExclusiveMode(ep.Id, true, true);
                    return (r1.ok || r2.ok, $"{ep.FriendlyName}: APO {(r1.ok ? "OFF" : "err")} · Ex.A/P {(r2.ok ? "ON" : "err")}");
                }), forceAccent: true));
        }
        else
        {
            bool hasVc = ep.HasVoiceClarityApo;
            target.Children.Add(MakeEffectChip(ICO_SPARK, "APO",
                hasAnyApo
                    ? $"[{ep.FriendlyName}] Mic APO / SysFx: {(apoOn ? "ON" : "OFF (Bypassed)")} — click to toggle"
                    : $"[{ep.FriendlyName}] No APOs registered on this mic",
                hasAnyApo ? apoOn : (bool?)null, amber, () => _ = RunAndRefresh(() => _config.SetSysFxEnabled(ep.Id, !(ep.DisableSysFx != true)))));
            target.Children.Add(MakeEffectChip(ICO_VC, "VC",
                hasVc ? $"[{ep.FriendlyName}] Win11 Voice Clarity: {(apoOn ? "ON" : "OFF")} (toggles Disable_SysFx — all APOs on this mic)" : "Voice Clarity not registered on this mic",
                hasVc ? apoOn : null, amber, () => _ = RunAndRefresh(() => _config.SetSysFxEnabled(ep.Id, !apoOn))));
            target.Children.Add(MakeEffectChip(ICO_AGC, "AGC",
                ep.MicAgcEnabled.HasValue ? $"[{ep.FriendlyName}] HW AGC: {(ep.MicAgcEnabled.Value ? "ON" : "OFF")}" : "HW AGC not exposed by driver",
                ep.MicAgcEnabled, amber, () => _ = RunAndRefresh(() => _config.SetMicAgcEnabled(ep.Id, !ep.MicAgcEnabled!.Value))));
            target.Children.Add(MakeEffectChip(ICO_LOUD, "Loud",
                ep.MicLoudnessEnabled.HasValue ? $"[{ep.FriendlyName}] HW Loudness: {(ep.MicLoudnessEnabled.Value ? "ON" : "OFF")}" : "HW Loudness not exposed by driver",
                ep.MicLoudnessEnabled, amber, () => _ = RunAndRefresh(() => _config.SetMicLoudnessEnabled(ep.Id, !ep.MicLoudnessEnabled!.Value))));
            target.Children.Add(MakeEffectChip(ICO_LOCK, "Ex.A",
                $"[{ep.FriendlyName}] Allow Exclusive Mode (Ex.A): {(ep.AllowExclusiveMode ? "ON" : "OFF")}",
                ep.AllowExclusiveMode, cyan, () => _ = RunAndRefresh(() => _config.SetExclusiveMode(ep.Id, !ep.AllowExclusiveMode, null))));
            target.Children.Add(MakeEffectChip(ICO_SHIELD, rawLabel,
                $"1-click Bypass ALL Mic FX on '{ep.FriendlyName}': APO + VC + Ducking + Ex.A/P + HW AGC + Loudness",
                true, green, () => _ = RunAndRefresh(() => _config.BypassAllMicEffects(ep.Id)), forceAccent: true));
        }
    }

    private void RebuildEffectsBars(AudioEndpointInfo? outEp, AudioEndpointInfo? inEp, SystemAudioConfig? sys)
    {
        var amber = Color.FromRgb(251, 191, 36);
        var violet = Color.FromRgb(167, 139, 250);

        OutEffectsBar.Children.Clear();
        if (outEp != null) PopulateEndpointEffectChips(OutEffectsBar, outEp, "All Raw");

        InEffectsBar.Children.Clear();
        if (inEp != null) PopulateEndpointEffectChips(InEffectsBar, inEp, "All Raw");

        GlobalFxBar.Children.Clear();
        if (sys != null)
        {
            bool duckActive = sys.DuckingPreference != 3;
            GlobalFxBar.Children.Add(MakeEffectChip(ICO_DUCK, "Duck",
                $"Communications Ducking: {(duckActive ? $"ON (Mode {sys.DuckingPreference})" : "OFF (Do nothing)")} — click to toggle",
                duckActive, amber, () => _ = RunAndRefresh(() => SystemAudioConfigService.SetDucking(duckActive ? 3 : 2))));
            GlobalFxBar.Children.Add(MakeEffectChip(ICO_MONO, "Mono",
                $"Accessibility Mono Mix: {(sys.MonoMixEnabled ? "MONO" : "STEREO")} — click to toggle",
                sys.MonoMixEnabled, violet, () => _ = RunAndRefresh(() => SystemAudioConfigService.SetMonoMix(!sys.MonoMixEnabled))));
        }
    }

    private async Task RefreshLiveAsync()
    {
        if (_isRefreshing || !IsVisible) return;
        _isRefreshing = true;
        try
        {
            bool isDevicesTab = _activeTab == "devices";
            var snap = await Task.Run(() => _coordinator.CollectTraySnapshot(includeDeviceDetails: isDevicesTab));
            if (!IsVisible) return;

            var activeRender = snap.Endpoints.Where(e => e.State == "Active" && e.dataFlowEquals("Render")).OrderBy(e => e.FriendlyName).ToList();
            var activeCapture = snap.Endpoints.Where(e => e.State == "Active" && e.dataFlowEquals("Capture")).OrderBy(e => e.FriendlyName).ToList();

            var defOut = activeRender.FirstOrDefault(e => e.IsDefaultConsole) ?? activeRender.FirstOrDefault();
            var defIn = activeCapture.FirstOrDefault(e => e.IsDefaultConsole) ?? activeCapture.FirstOrDefault();
            _defaultOutId = defOut?.Id ?? "";
            _defaultInId = defIn?.Id ?? "";
            _defaultOutMuted = defOut?.Volume?.IsMuted ?? false;
            _defaultInMuted = defIn?.Volume?.IsMuted ?? false;

            string epSig = string.Join("|", activeRender.Select(e => $"{e.Id}:{e.FriendlyName}")) + "||" + string.Join("|", activeCapture.Select(e => $"{e.Id}:{e.FriendlyName}"));
            string fxSig = $"{_defaultOutId}:{defOut?.DisableSysFx}:{defOut?.AllowExclusiveMode}:{defOut?.ExclusiveModePriority}|{_defaultInId}:{defIn?.DisableSysFx}:{defIn?.HasVoiceClarityApo}:{defIn?.MicAgcEnabled}:{defIn?.MicLoudnessEnabled}:{defIn?.AllowExclusiveMode}|{snap.SystemConfig?.DuckingPreference}:{snap.SystemConfig?.MonoMixEnabled}";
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

                if (fxSig != _lastFxSig)
                {
                    _lastFxSig = fxSig;
                    RebuildEffectsBars(defOut, defIn, snap.SystemConfig);
                }

                if (defOut?.Volume != null && !_isDraggingMasterOut)
                {
                    MasterOutSlider.Value = Math.Round(defOut.Volume.MasterScalar * 100);
                    MasterOutPct.Text = $"{Math.Round(defOut.Volume.MasterScalar * 100)}%";
                }
                UpdateMuteIconButton(MasterOutMuteBtn, _defaultOutMuted);
                MasterOutMeter.Width = PeakToWidth(defOut?.PeakMeter?.MasterPeak ?? 0f, Math.Max(160, ActualWidth - 52));

                if (defIn?.Volume != null && !_isDraggingMasterIn)
                {
                    MasterInSlider.Value = Math.Round(defIn.Volume.MasterScalar * 100);
                    MasterInPct.Text = $"{Math.Round(defIn.Volume.MasterScalar * 100)}%";
                }
                UpdateMuteIconButton(MasterInMuteBtn, _defaultInMuted);
                MasterInMeter.Width = PeakToWidth(defIn?.PeakMeter?.MasterPeak ?? 0f, Math.Max(160, ActualWidth - 52));

                bool activeOnly = ActiveOnlyChk.IsChecked == true;
                bool hideSelf = HideSelfChk.IsChecked == true;
                bool hideSys = HideSysChk.IsChecked == true;
                int selfPid = Environment.ProcessId;

                var sessions = snap.Sessions
                    .Where(s => !hideSelf || (s.ProcessId != selfPid && !string.Equals(s.ProcessName, "AudioRouteMap", StringComparison.OrdinalIgnoreCase)))
                    .Where(s => !hideSys || (!s.IsSystemSounds && s.ProcessId != 0))
                    .Where(s => !activeOnly || s.State == "Active" || s.PeakLevel > 0.00005f)
                    .GroupBy(s => s.ProcessId > 0 ? s.ProcessId.ToString() : "SYSTEM_SOUNDS")
                    .Select(g => g.OrderByDescending(x => x.PeakLevel).ThenByDescending(x => x.State == "Active").First())
                    .OrderByDescending(s => s.PeakLevel > 0.00005f)
                    .ThenByDescending(s => s.State == "Active")
                    .ThenBy(s => s.ProcessName)
                    .ToList();

                TabAppsBtn.Content = $"Apps ({sessions.Count})";
                TabDevicesBtn.Content = $"Devices ({activeRender.Count + activeCapture.Count})";
                AppsHeaderText.Text = $"AUDIO APPS ({sessions.Count})";
                SubtitleText.Text = $"{activeRender.Count} out · {activeCapture.Count} mic · {sessions.Count} app{(sessions.Count == 1 ? "" : "s")}";

                if (_activeTab == "apps")
                {
                    string appsFxSig = string.Join(";", sessions.Select(s =>
                    {
                        var effOut = activeRender.FirstOrDefault(e => e.Id == s.PersistedOutputEndpointId) ?? defOut;
                        var effIn = activeCapture.FirstOrDefault(e => e.Id == s.PersistedInputEndpointId) ?? defIn;
                        return $"{s.Key}>{effOut?.Id}:{effOut?.DisableSysFx}:{effOut?.AllowExclusiveMode}:{effOut?.ExclusiveModePriority}<{effIn?.Id}:{effIn?.DisableSysFx}:{effIn?.HasVoiceClarityApo}:{effIn?.MicAgcEnabled}:{effIn?.MicLoudnessEnabled}:{effIn?.AllowExclusiveMode}";
                    }));
                    string appsSig = epSig + "::" + appsFxSig;
                    if (!dropdownOpen && appsSig != _lastAppsSig)
                    {
                        _lastAppsSig = appsSig;
                        RebuildAppRows(sessions, activeRender, activeCapture, defOut, defIn);
                    }
                    else
                    {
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
                            UpdateMuteIconButton(w.MuteBtn, s.IsMuted);
                            w.MeterBar.Width = PeakToWidth(s.PeakLevel, Math.Max(160, ActualWidth - 52));
                            bool live = s.PeakLevel > 0.00005f;
                            w.LiveDot.Fill = live ? BrushLive : (s.State == "Active" ? BrushCyan : BrushIdle);
                            w.StateText.Text = live ? "LIVE" : s.State.ToUpperInvariant();
                            w.StateText.Foreground = live ? BrushLive : BrushDim;
                        }
                    }
                }
                else
                {
                    bool showDisabled = ShowDisabledDevChk.IsChecked == true;
                    var devOut = snap.Endpoints
                        .Where(e => e.dataFlowEquals("Render") && (showDisabled || e.State == "Active"))
                        .OrderByDescending(e => e.State == "Active")
                        .ThenByDescending(e => e.IsDefaultConsole || e.IsDefaultCommunications)
                        .ThenBy(e => e.FriendlyName)
                        .ToList();
                    var devIn = snap.Endpoints
                        .Where(e => e.dataFlowEquals("Capture") && (showDisabled || e.State == "Active"))
                        .OrderByDescending(e => e.State == "Active")
                        .ThenByDescending(e => e.IsDefaultConsole || e.IsDefaultCommunications)
                        .ThenBy(e => e.FriendlyName)
                        .ToList();

                    DevOutHeaderText.Text = $"OUTPUT DEVICES ({devOut.Count})";
                    DevInHeaderText.Text = $"INPUT DEVICES ({devIn.Count})";

                    string devSig = string.Join(";", devOut.Concat(devIn).Select(e =>
                        $"{e.Id}:{e.FriendlyName}:{e.State}:{e.IsDefaultConsole}:{e.IsDefaultCommunications}:{e.DisableSysFx}:{e.AllowExclusiveMode}:{e.ExclusiveModePriority}:{e.MicAgcEnabled}:{e.MicLoudnessEnabled}:{e.DeviceFormat?.SampleRate}:{e.DeviceFormat?.BitsPerSample}:{e.DeviceFormat?.Channels}:{e.SupportedFormats.Count}"));

                    if (!dropdownOpen && devSig != _lastDevSig)
                    {
                        _lastDevSig = devSig;
                        RebuildDeviceRows(DevOutListPanel, devOut, isOutput: true);
                        RebuildDeviceRows(DevInListPanel, devIn, isOutput: false);
                        UpdateDevToggleAllLabel();
                    }
                    else
                    {
                        foreach (var ep in devOut.Concat(devIn))
                        {
                            if (!_devWidgets.TryGetValue(ep.Id, out var w)) continue;
                            if (ep.Volume != null && !_draggingEpIds.Contains(ep.Id))
                            {
                                double pct = Math.Round(ep.Volume.MasterScalar * 100);
                                w.VolSlider.Value = pct;
                                w.PctText.Text = $"{pct}%";
                                w.DbText.Text = $"{ep.Volume.MasterDb:+0.0;-0.0;0.0} dB";
                            }
                            bool muted = ep.Volume?.IsMuted ?? false;
                            w.IsMuted = muted;
                            UpdateMuteIconButton(w.MuteBtn, muted);
                            w.MeterBar.Width = PeakToWidth(ep.PeakMeter?.MasterPeak ?? 0f, Math.Max(160, ActualWidth - 52));
                        }
                    }
                }
            }
            finally { _suppressEvents = false; }
        }
        catch (Exception ex)
        {
            SetStatus($"Refresh error: {ex.Message}", true);
        }
        finally { _isRefreshing = false; }
    }

    private void RebuildAppRows(List<AudioSessionInfo> sessions, List<AudioEndpointInfo> renderEps, List<AudioEndpointInfo> captureEps, AudioEndpointInfo? defOut, AudioEndpointInfo? defIn)
    {
        AppsListPanel.Children.Clear();
        _appWidgets.Clear();

        if (sessions.Count == 0)
        {
            AppsListPanel.Children.Add(new TextBlock
            {
                Text = "No active audio apps right now.\nUncheck 'Active' to see idle sessions.",
                Foreground = Rgb(100, 116, 139),
                FontSize = 11,
                Margin = new Thickness(8, 22, 8, 22),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            });
            UpdateAppsToggleAllLabel();
            return;
        }

        var outOptions = new List<TrayEndpointItem> { new() { Id = "", Name = "System Default Output" } };
        outOptions.AddRange(renderEps.Select(e => new TrayEndpointItem { Id = e.Id, Name = e.FriendlyName }));
        var inOptions = new List<TrayEndpointItem> { new() { Id = "", Name = "System Default Input" } };
        inOptions.AddRange(captureEps.Select(e => new TrayEndpointItem { Id = e.Id, Name = e.FriendlyName }));

        foreach (var s in sessions)
        {
            bool live = s.PeakLevel > 0.00005f;
            bool isExpanded = !_collapsedAppKeys.Contains(s.Key);

            var card = new Border
            {
                Background = Rgb(17, 26, 43),
                BorderBrush = Rgb(34, 48, 71),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(8, 6, 8, 7),
                Margin = new Thickness(0, 0, 0, 6)
            };

            var root = new StackPanel();
            var bodyPanel = new StackPanel
            {
                Visibility = isExpanded ? Visibility.Visible : Visibility.Collapsed,
                Margin = new Thickness(0, 6, 0, 0)
            };

            // Always-visible compact header: Chevron + Dot + Name + PID + LIVE + Reset + % + Mute
            var topGrid = new Grid();
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Chevron
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Name
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // State
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Reset
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(33) }); // Pct
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) }); // Mute

            var chevBtn = new Button { Style = (Style)FindResource("ChevronBtn"), Margin = new Thickness(0, 0, 2, 0), ToolTip = "Collapse / Expand app" };
            SetChevron(chevBtn, isExpanded);
            chevBtn.Click += (_, _) =>
            {
                bool nowExp = bodyPanel.Visibility != Visibility.Visible;
                if (nowExp) _collapsedAppKeys.Remove(s.Key);
                else _collapsedAppKeys.Add(s.Key);
                bodyPanel.Visibility = nowExp ? Visibility.Visible : Visibility.Collapsed;
                SetChevron(chevBtn, nowExp);
                UpdateAppsToggleAllLabel();
                AnchorToTrayBottom();
            };
            Grid.SetColumn(chevBtn, 0);
            topGrid.Children.Add(chevBtn);

            var titleStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Cursor = System.Windows.Input.Cursors.Hand };
            var liveDot = new Ellipse
            {
                Width = 7, Height = 7,
                Fill = live ? Rgb(52, 211, 153) : (s.State == "Active" ? Rgb(56, 189, 248) : Rgb(71, 85, 105)),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            titleStack.Children.Add(liveDot);
            titleStack.Children.Add(new TextBlock
            {
                Text = s.ProcessName,
                Foreground = Rgb(241, 245, 249),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                MaxWidth = 155,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            titleStack.Children.Add(new TextBlock
            {
                Text = $" · {s.ProcessId}",
                Foreground = Rgb(100, 116, 139),
                FontSize = 9.5,
                FontFamily = new FontFamily("Consolas"),
                VerticalAlignment = VerticalAlignment.Center
            });
            titleStack.MouseLeftButtonUp += (_, _) => chevBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Grid.SetColumn(titleStack, 1);
            topGrid.Children.Add(titleStack);

            var stateLbl = new TextBlock
            {
                Text = live ? "LIVE" : s.State.ToUpperInvariant(),
                Foreground = live ? Rgb(52, 211, 153) : Rgb(148, 163, 184),
                FontSize = 8.5,
                FontFamily = new FontFamily("Consolas"),
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 5, 0)
            };
            Grid.SetColumn(stateLbl, 2);
            topGrid.Children.Add(stateLbl);

            var resetBtn = new Button
            {
                Style = (Style)FindResource("DarkBtn"),
                Content = MakeIcon(ICO_RESET, Color.FromRgb(148, 163, 184), 10),
                ToolTip = "Reset app Output & Input routing to System Default",
                Padding = new Thickness(4, 3, 4, 3),
                Margin = new Thickness(0, 0, 4, 0)
            };
            resetBtn.Click += async (_, _) =>
            {
                var r1 = await Task.Run(() => _config.SetAppAudioEndpoint((uint)s.ProcessId, "Render", ""));
                var r2 = await Task.Run(() => _config.SetAppAudioEndpoint((uint)s.ProcessId, "Capture", ""));
                SetStatus(r1.ok || r2.ok ? $"Reset {s.ProcessName} to System Default." : r1.message, !(r1.ok || r2.ok));
                _lastAppsSig = "";
                await RefreshLiveAsync();
            };
            Grid.SetColumn(resetBtn, 3);
            topGrid.Children.Add(resetBtn);

            var pctTxt = new TextBlock
            {
                Text = $"{Math.Round(s.VolumeScalar * 100)}%",
                Foreground = Rgb(226, 232, 240),
                FontSize = 10,
                FontFamily = new FontFamily("Consolas"),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                Margin = new Thickness(0, 0, 4, 0)
            };
            Grid.SetColumn(pctTxt, 4);
            topGrid.Children.Add(pctTxt);

            var muteBtn = new Button
            {
                Style = (Style)FindResource("DarkBtn"),
                Padding = new Thickness(4, 3, 4, 3)
            };
            UpdateMuteIconButton(muteBtn, s.IsMuted);
            Grid.SetColumn(muteBtn, 5);
            topGrid.Children.Add(muteBtn);

            root.Children.Add(topGrid);

            // Always-visible live gradient peak meter
            var meterTrack = new Border { Height = 3, Background = Rgb(25, 36, 56), CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 5, 0, 0) };
            var meterBar = new Border { Height = 3, Background = (Brush)FindResource("MeterBrush"), CornerRadius = new CornerRadius(2), HorizontalAlignment = System.Windows.HorizontalAlignment.Left, Width = PeakToWidth(s.PeakLevel, 370) };
            meterTrack.Child = meterBar;
            root.Children.Add(meterTrack);

            // Expanded Body: Volume Slider + OUT/IN Dropdowns + Separate Per-Effect Chips
            var slider = new Slider
            {
                Style = (Style)FindResource("DarkSlider"),
                Minimum = 0, Maximum = 100,
                Value = Math.Round(s.VolumeScalar * 100),
                Margin = new Thickness(0, 0, 0, 6)
            };
            slider.PreviewMouseLeftButtonDown += (_, _) => _draggingPids.Add(s.ProcessId);
            slider.LostMouseCapture += (_, _) => _draggingPids.Remove(s.ProcessId);
            slider.PreviewMouseLeftButtonUp += async (_, _) =>
            {
                _draggingPids.Remove(s.ProcessId);
                float v = (float)(slider.Value / 100.0);
                var r = await Task.Run(() => _config.SetSessionVolume(s.EndpointId, s.ProcessId, s.SessionInstanceIdentifier, v, null));
                if (!r.ok) SetStatus(r.message, true);
            };
            slider.ValueChanged += (_, _) => pctTxt.Text = $"{Math.Round(slider.Value)}%";
            bodyPanel.Children.Add(slider);

            var effOut = renderEps.FirstOrDefault(e => e.Id == s.PersistedOutputEndpointId) ?? defOut;
            var effIn = captureEps.FirstOrDefault(e => e.Id == s.PersistedInputEndpointId) ?? defIn;

            var outRow = new Grid { Margin = new Thickness(0, 0, 0, 3) };
            outRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            outRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            outRow.Children.Add(new TextBlock { Text = "OUT", Foreground = Rgb(56, 189, 248), FontSize = 9.5, FontFamily = new FontFamily("Consolas"), FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
            var outCombo = new ComboBox
            {
                Style = (Style)FindResource("DarkCombo"),
                ItemsSource = outOptions,
                DisplayMemberPath = "Name",
                SelectedValuePath = "Id",
                SelectedValue = s.PersistedOutputEndpointId ?? "",
                ToolTip = effOut != null ? $"Effective Output: {effOut.FriendlyName}" : "Output device"
            };
            Grid.SetColumn(outCombo, 1);
            outRow.Children.Add(outCombo);
            bodyPanel.Children.Add(outRow);

            if (effOut != null)
            {
                var oFx = new WrapPanel { Margin = new Thickness(28, 0, 0, 3) };
                PopulateEndpointEffectChips(oFx, effOut, "Raw");
                bodyPanel.Children.Add(oFx);
            }

            var inRow = new Grid { Margin = new Thickness(0, 0, 0, 3) };
            inRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            inRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            inRow.Children.Add(new TextBlock { Text = "IN", Foreground = Rgb(52, 211, 153), FontSize = 9.5, FontFamily = new FontFamily("Consolas"), FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
            var inCombo = new ComboBox
            {
                Style = (Style)FindResource("DarkCombo"),
                ItemsSource = inOptions,
                DisplayMemberPath = "Name",
                SelectedValuePath = "Id",
                SelectedValue = s.PersistedInputEndpointId ?? "",
                ToolTip = effIn != null ? $"Effective Input: {effIn.FriendlyName}" : "Input device"
            };
            Grid.SetColumn(inCombo, 1);
            inRow.Children.Add(inCombo);
            bodyPanel.Children.Add(inRow);

            if (effIn != null)
            {
                var iFx = new WrapPanel { Margin = new Thickness(28, 0, 0, 0) };
                PopulateEndpointEffectChips(iFx, effIn, "Raw");
                bodyPanel.Children.Add(iFx);
            }

            outCombo.SelectionChanged += async (_, _) =>
            {
                if (_suppressEvents || outCombo.SelectedValue is not string targetId) return;
                var r = await Task.Run(() => _config.SetAppAudioEndpoint((uint)s.ProcessId, "Render", targetId));
                SetStatus(r.message, !r.ok);
                _lastAppsSig = "";
                await RefreshLiveAsync();
            };
            inCombo.SelectionChanged += async (_, _) =>
            {
                if (_suppressEvents || inCombo.SelectedValue is not string targetId) return;
                var r = await Task.Run(() => _config.SetAppAudioEndpoint((uint)s.ProcessId, "Capture", targetId));
                SetStatus(r.message, !r.ok);
                _lastAppsSig = "";
                await RefreshLiveAsync();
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
                LiveDot = liveDot,
                BodyPanel = bodyPanel,
                ChevronBtn = chevBtn,
                IsMuted = s.IsMuted
            };
            muteBtn.Click += async (_, _) =>
            {
                var r = await Task.Run(() => _config.SetSessionVolume(s.EndpointId, s.ProcessId, s.SessionInstanceIdentifier, null, !widgets.IsMuted));
                SetStatus(r.message, !r.ok);
                await RefreshLiveAsync();
            };

            root.Children.Add(bodyPanel);
            card.Child = root;
            AppsListPanel.Children.Add(card);
            _appWidgets[s.Key] = widgets;
        }
        UpdateAppsToggleAllLabel();
    }

    private void RebuildDeviceRows(StackPanel host, List<AudioEndpointInfo> endpoints, bool isOutput)
    {
        // Remove previous widgets for these ids
        foreach (var child in host.Children)
        {
            if (child is FrameworkElement fe && fe.Tag is string oldId)
                _devWidgets.Remove(oldId);
        }
        host.Children.Clear();

        if (endpoints.Count == 0)
        {
            host.Children.Add(new TextBlock
            {
                Text = "No devices found.",
                Foreground = Rgb(100, 116, 139),
                FontSize = 10.5,
                Margin = new Thickness(6, 8, 6, 8)
            });
            return;
        }

        var accent = isOutput ? Color.FromRgb(56, 189, 248) : Color.FromRgb(52, 211, 153);

        foreach (var ep in endpoints)
        {
            bool isActive = ep.State == "Active";
            bool isExpanded = _expandedDeviceIds.Contains(ep.Id);
            bool isMuted = ep.Volume?.IsMuted ?? false;
            double pctVal = ep.Volume != null ? Math.Round(ep.Volume.MasterScalar * 100) : 0;

            var card = new Border
            {
                Tag = ep.Id,
                Background = isActive ? Rgb(17, 26, 43) : Rgb(13, 19, 31),
                BorderBrush = (ep.IsDefaultConsole || ep.IsDefaultCommunications) ? Argb(115, accent.R, accent.G, accent.B) : Rgb(34, 48, 71),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 5, 8, 6),
                Margin = new Thickness(0, 0, 0, 5),
                Opacity = isActive ? 1.0 : 0.72
            };

            var root = new StackPanel();
            var bodyPanel = new StackPanel
            {
                Visibility = isExpanded ? Visibility.Visible : Visibility.Collapsed,
                Margin = new Thickness(0, 6, 0, 0)
            };

            // Header row: Chevron + Dot + Name + Role Pill + Pct + Mute
            var topGrid = new Grid();
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Chevron
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Name
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // Role badge
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) }); // Pct
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) }); // Mute

            var chevBtn = new Button { Style = (Style)FindResource("ChevronBtn"), Margin = new Thickness(0, 0, 2, 0), ToolTip = "Expand / Collapse device details & controls" };
            SetChevron(chevBtn, isExpanded);
            chevBtn.Click += (_, _) =>
            {
                bool nowExp = bodyPanel.Visibility != Visibility.Visible;
                if (nowExp) _expandedDeviceIds.Add(ep.Id);
                else _expandedDeviceIds.Remove(ep.Id);
                bodyPanel.Visibility = nowExp ? Visibility.Visible : Visibility.Collapsed;
                SetChevron(chevBtn, nowExp);
                UpdateDevToggleAllLabel();
                AnchorToTrayBottom();
            };
            Grid.SetColumn(chevBtn, 0);
            topGrid.Children.Add(chevBtn);

            var titleStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Cursor = System.Windows.Input.Cursors.Hand };
            var liveDot = new Ellipse
            {
                Width = 6.5, Height = 6.5,
                Fill = !isActive ? Rgb(100, 116, 139) : ((ep.PeakMeter?.MasterPeak ?? 0) > 0.00005f ? Rgb(52, 211, 153) : new SolidColorBrush(accent)),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            titleStack.Children.Add(liveDot);
            titleStack.Children.Add(new TextBlock
            {
                Text = ep.FriendlyName,
                Foreground = isActive ? Rgb(241, 245, 249) : Rgb(148, 163, 184),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                MaxWidth = 225,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = ep.FriendlyName
            });
            titleStack.MouseLeftButtonUp += (_, _) => chevBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Grid.SetColumn(titleStack, 1);
            topGrid.Children.Add(titleStack);

            string roleBadge = !isActive ? "OFF"
                : (ep.IsDefaultConsole && ep.IsDefaultCommunications ? "BOTH"
                : (ep.IsDefaultConsole ? "DEFAULT"
                : (ep.IsDefaultCommunications ? "COMMS" : "")));
            if (!string.IsNullOrEmpty(roleBadge))
            {
                var badge = new Border
                {
                    Background = !isActive ? Rgb(30, 41, 59) : Argb(38, accent.R, accent.G, accent.B),
                    BorderBrush = !isActive ? Rgb(71, 85, 105) : Argb(135, accent.R, accent.G, accent.B),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(4, 1, 4, 1),
                    Margin = new Thickness(0, 0, 5, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = roleBadge,
                        FontSize = 8,
                        FontFamily = new FontFamily("Consolas"),
                        FontWeight = FontWeights.Bold,
                        Foreground = !isActive ? Rgb(148, 163, 184) : new SolidColorBrush(accent)
                    }
                };
                Grid.SetColumn(badge, 2);
                topGrid.Children.Add(badge);
            }

            var pctTxt = new TextBlock
            {
                Text = isActive ? $"{pctVal}%" : "—",
                Foreground = Rgb(226, 232, 240),
                FontSize = 10,
                FontFamily = new FontFamily("Consolas"),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                Margin = new Thickness(0, 0, 4, 0)
            };
            Grid.SetColumn(pctTxt, 3);
            topGrid.Children.Add(pctTxt);

            var muteBtn = new Button
            {
                Style = (Style)FindResource("DarkBtn"),
                Padding = new Thickness(4, 3, 4, 3),
                IsEnabled = isActive
            };
            UpdateMuteIconButton(muteBtn, isMuted);
            Grid.SetColumn(muteBtn, 4);
            topGrid.Children.Add(muteBtn);

            root.Children.Add(topGrid);

            // Always-visible compact live meter
            var meterTrack = new Border { Height = 2.5, Background = Rgb(25, 36, 56), CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 4, 0, 0) };
            var meterBar = new Border { Height = 2.5, Background = (Brush)FindResource("MeterBrush"), CornerRadius = new CornerRadius(2), HorizontalAlignment = System.Windows.HorizontalAlignment.Left, Width = PeakToWidth(ep.PeakMeter?.MasterPeak ?? 0f, 370) };
            meterTrack.Child = meterBar;
            root.Children.Add(meterTrack);

            // Expanded Body: Full Routing Map details & controls!
            var fmt = ep.DeviceFormat ?? ep.MixFormat;
            string srLine = fmt != null ? $"{fmt.SampleRate} Hz · {fmt.BitsPerSample}-bit · {fmt.Channels}ch" : "Format unavailable";
            double latMs = ep.Latency?.CurrentEnginePeriodMs ?? ep.Latency?.DefaultDevicePeriodMs ?? 0;
            if (latMs > 0) srLine += $" · {latMs:0.#} ms";
            string subMeta = string.Join(" · ", new[] { ep.InterfaceName, ep.EnumeratorName }.Where(x => !string.IsNullOrWhiteSpace(x)));

            bodyPanel.Children.Add(new TextBlock
            {
                Text = srLine,
                Foreground = Rgb(186, 230, 253),
                FontSize = 9.5,
                FontFamily = new FontFamily("Consolas"),
                Margin = new Thickness(0, 0, 0, string.IsNullOrEmpty(subMeta) ? 5 : 1)
            });
            if (!string.IsNullOrEmpty(subMeta))
            {
                bodyPanel.Children.Add(new TextBlock
                {
                    Text = subMeta,
                    Foreground = Rgb(100, 116, 139),
                    FontSize = 9.5,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 0, 0, 5)
                });
            }

            var slider = new Slider
            {
                Style = (Style)FindResource("DarkSlider"),
                Tag = isOutput ? "#FF38BDF8" : "#FF34D399",
                Minimum = 0, Maximum = 100,
                Value = pctVal,
                IsEnabled = isActive,
                Margin = new Thickness(0, 0, 0, 2)
            };
            var dbTxt = new TextBlock
            {
                Text = ep.Volume != null ? $"{ep.Volume.MasterDb:+0.0;-0.0;0.0} dB" : "—",
                Foreground = Rgb(148, 163, 184),
                FontSize = 9,
                FontFamily = new FontFamily("Consolas"),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                Margin = new Thickness(0, 0, 0, 4)
            };
            slider.PreviewMouseLeftButtonDown += (_, _) => _draggingEpIds.Add(ep.Id);
            slider.LostMouseCapture += (_, _) => _draggingEpIds.Remove(ep.Id);
            slider.PreviewMouseLeftButtonUp += async (_, _) =>
            {
                _draggingEpIds.Remove(ep.Id);
                float v = (float)(slider.Value / 100.0);
                var r = await Task.Run(() => _config.SetEndpointVolume(ep.Id, v, null));
                if (!r.ok) SetStatus(r.message, true);
            };
            slider.ValueChanged += (_, _) => pctTxt.Text = $"{Math.Round(slider.Value)}%";
            bodyPanel.Children.Add(slider);
            bodyPanel.Children.Add(dbTxt);

            // Role buttons + Enable/Disable toggle (matches Routing Map!)
            var roleBar = new WrapPanel { Margin = new Thickness(0, 0, 0, 5) };
            Button MakeRoleBtn(string lbl, string role, bool isOn, string tip)
            {
                var b = new Button
                {
                    Style = (Style)FindResource("DarkBtn"),
                    Content = lbl,
                    FontSize = 9.5,
                    Padding = new Thickness(7, 2.5, 7, 2.5),
                    Margin = new Thickness(0, 0, 4, 2),
                    ToolTip = tip,
                    IsEnabled = isActive,
                    Background = isOn ? Argb(42, accent.R, accent.G, accent.B) : Rgb(13, 20, 34),
                    BorderBrush = isOn ? Argb(165, accent.R, accent.G, accent.B) : Rgb(34, 48, 71),
                    Foreground = isOn ? new SolidColorBrush(accent) : Rgb(203, 213, 225)
                };
                b.Click += (_, _) => _ = RunAndRefresh(() => _config.SetDefaultEndpoint(ep.Id, role));
                return b;
            }
            roleBar.Children.Add(MakeRoleBtn("Device", "Console", ep.IsDefaultConsole, "Set as Default Playback/Recording Device"));
            roleBar.Children.Add(MakeRoleBtn("Comms", "Communications", ep.IsDefaultCommunications, "Set as Default Communications Device"));
            roleBar.Children.Add(MakeRoleBtn("Both", "All", ep.IsDefaultConsole && ep.IsDefaultCommunications, "Set as Default for BOTH Device & Communications"));

            var enBtn = new Button
            {
                Style = (Style)FindResource("DarkBtn"),
                Content = isActive ? "Disable" : "Enable",
                FontSize = 9.5,
                Padding = new Thickness(7, 2.5, 7, 2.5),
                Margin = new Thickness(0, 0, 0, 2),
                ToolTip = isActive ? "Disable Windows audio endpoint" : "Enable Windows audio endpoint",
                Foreground = isActive ? Rgb(252, 165, 165) : Rgb(134, 239, 172),
                BorderBrush = isActive ? Argb(120, 248, 113, 113) : Argb(120, 74, 222, 128)
            };
            enBtn.Click += (_, _) => _ = RunAndRefresh(() => _config.SetEndpointEnabled(ep.Id, !isActive));
            roleBar.Children.Add(enBtn);
            bodyPanel.Children.Add(roleBar);

            // Format dropdown (Sample Rate / Bit Depth / Channels)
            ComboBox? fmtCombo = null;
            if (isActive && ep.SupportedFormats.Count > 0)
            {
                var fmtItems = ep.SupportedFormats
                    .OrderBy(f => f.SampleRate)
                    .ThenBy(f => f.BitsPerSample)
                    .Select(f => new TrayFormatItem
                    {
                        SampleRate = f.SampleRate,
                        BitsPerSample = f.BitsPerSample,
                        Channels = f.Channels,
                        IsFloat = f.IsFloat,
                        Label = string.IsNullOrWhiteSpace(f.Label) ? $"{f.SampleRate} Hz · {f.BitsPerSample}-bit · {f.Channels}ch" : f.Label
                    }).ToList();

                fmtCombo = new ComboBox
                {
                    Style = (Style)FindResource("DarkCombo"),
                    ItemsSource = fmtItems,
                    DisplayMemberPath = "Label",
                    SelectedValuePath = "Key",
                    Margin = new Thickness(0, 0, 0, 5),
                    ToolTip = "Change Windows Shared Mode Sample Rate & Bit Depth"
                };
                if (fmt != null)
                {
                    bool curFloat = fmt.SubFormatName?.Contains("FLOAT", StringComparison.OrdinalIgnoreCase) == true || fmt.FormatTag == 3;
                    string curKey = $"{fmt.SampleRate}|{fmt.BitsPerSample}|{fmt.Channels}|{(curFloat ? 1 : 0)}";
                    var match = fmtItems.FirstOrDefault(x => x.Key == curKey)
                             ?? fmtItems.FirstOrDefault(x => x.SampleRate == fmt.SampleRate && x.BitsPerSample == fmt.BitsPerSample);
                    if (match != null) fmtCombo.SelectedValue = match.Key;
                }
                fmtCombo.SelectionChanged += (_, _) =>
                {
                    if (_suppressEvents || fmtCombo.SelectedItem is not TrayFormatItem fi) return;
                    _ = RunAndRefresh(() => _config.SetEndpointFormat(ep.Id, fi.SampleRate, fi.BitsPerSample, fi.Channels, fi.IsFloat));
                };
                bodyPanel.Children.Add(fmtCombo);
            }

            // Separate per-effect icon chips (matches Routing Map!)
            var fxWrap = new WrapPanel();
            PopulateEndpointEffectChips(fxWrap, ep, "Raw");
            bodyPanel.Children.Add(fxWrap);

            var widgets = new DeviceRowWidgets
            {
                PctText = pctTxt,
                DbText = dbTxt,
                VolSlider = slider,
                MeterBar = meterBar,
                MuteBtn = muteBtn,
                FormatCombo = fmtCombo,
                BodyPanel = bodyPanel,
                ChevronBtn = chevBtn,
                IsMuted = isMuted
            };
            muteBtn.Click += async (_, _) =>
            {
                var r = await Task.Run(() => _config.SetEndpointVolume(ep.Id, null, !widgets.IsMuted));
                SetStatus(r.message, !r.ok);
                await RefreshLiveAsync();
            };

            root.Children.Add(bodyPanel);
            card.Child = root;
            host.Children.Add(card);
            _devWidgets[ep.Id] = widgets;
        }
    }

    internal void ApplyTheme()
    {
        try
        {
            bool light = MainWindow.IsEffectiveLightTheme();
            SolidColorBrush B(byte r, byte g, byte b) => new(Color.FromRgb(r, g, b));
            if (light)
            {
                Resources["PanelBg"] = B(0xF8, 0xFA, 0xFC);
                Resources["CardBg"] = B(0xFF, 0xFF, 0xFF);
                Resources["CardBgHover"] = B(0xF1, 0xF5, 0xF9);
                Resources["BorderClr"] = B(0xCB, 0xD5, 0xE1);
                Resources["BorderBright"] = B(0x94, 0xA3, 0xB8);
                Resources["TextMain"] = B(0x0F, 0x17, 0x2A);
                Resources["TextDim"] = B(0x47, 0x55, 0x69);
                Resources["TextMuted"] = B(0x64, 0x74, 0x8B);
                Resources["AccentCyan"] = B(0x02, 0x84, 0xC7);
                Resources["AccentGreen"] = B(0x05, 0x96, 0x69);
                Resources["DangerClr"] = B(0xDC, 0x26, 0x26);
            }
            else
            {
                Resources["PanelBg"] = B(0x0B, 0x11, 0x1C);
                Resources["CardBg"] = B(0x11, 0x1A, 0x2B);
                Resources["CardBgHover"] = B(0x16, 0x22, 0x38);
                Resources["BorderClr"] = B(0x22, 0x30, 0x47);
                Resources["BorderBright"] = B(0x33, 0x47, 0x66);
                Resources["TextMain"] = B(0xF1, 0xF5, 0xF9);
                Resources["TextDim"] = B(0x94, 0xA3, 0xB8);
                Resources["TextMuted"] = B(0x64, 0x74, 0x8B);
                Resources["AccentCyan"] = B(0x38, 0xBD, 0xF8);
                Resources["AccentGreen"] = B(0x34, 0xD3, 0x99);
                Resources["DangerClr"] = B(0xF8, 0x71, 0x71);
            }
        }
        catch (Exception ex) { AppLog.Trace("TrayMixer.ApplyTheme", ex); }
    }

    private void UpdateDspStatusBar()
    {
        try
        {
            int running = VstAudioEngine.Instance.RunningCount;
            if (running <= 0)
            {
                DspStatusBar.Visibility = Visibility.Collapsed;
                return;
            }
            var states = VstAudioEngine.Instance.GetAllRuntimeStates(SettingsService.Current.PluginNodes);
            var live = states.Values.Where(v => v.IsRunning).ToList();
            double cpu = live.Count > 0 ? live.Max(v => v.CpuPct) : 0;
            int sr = live.FirstOrDefault()?.SampleRate ?? 0;
            DspStatusText.Text = $"● {running} Live DSP · {sr / 1000.0:0.#}kHz · {cpu:0.0}% CPU";
            DspStatusBar.Visibility = Visibility.Visible;
        }
        catch (Exception ex) { AppLog.Trace("TrayMixerWindow.xaml#1", ex); }
    }
}

internal static class EndpointFlowExt
{
    public static bool dataFlowEquals(this AudioEndpointInfo e, string flow) =>
        string.Equals(e.DataFlow, flow, StringComparison.OrdinalIgnoreCase);
}
