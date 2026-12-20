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
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using Color = System.Windows.Media.Color;
using Path = System.Windows.Shapes.Path;

namespace AudioRouteMap;

public sealed class TrayEndpointItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public override string ToString() => Name;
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
    private string _lastAppsSig = "";
    private string _lastEpSig = "";
    private string _lastFxSig = "";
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
        public required Button MuteBtn { get; init; }
        public required ComboBox OutCombo { get; init; }
        public required ComboBox InCombo { get; init; }
        public required TextBlock StateText { get; init; }
        public required Ellipse LiveDot { get; init; }
        public bool IsMuted { get; set; }
    }

    internal TrayMixerWindow(AudioSnapshotCoordinator coordinator, AudioConfigController config, Action openMainWindow, Action? onHidden = null)
    {
        InitializeComponent();
        _coordinator = coordinator;
        _config = config;
        _openMainWindow = openMainWindow;
        _onHidden = onHidden;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _timer.Tick += async (_, _) => await RefreshLiveAsync();

        CloseBtn.Click += (_, _) => Hide();
        OpenMapBtn.Click += (_, _) => { Hide(); _openMainWindow(); };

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
            var res = await Task.Run(() => _config.SetDefaultEndpoint(id, "All"));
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
        MasterInSlider.ValueChanged += (_, _) => MasterInPct.Text = $"{Math.Round(MasterInSlider.Value)}%";

        Deactivated += (_, _) => { if (!IsAnyDropdownOpen()) Hide(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Hide(); };
        IsVisibleChanged += async (_, _) =>
        {
            if (IsVisible)
            {
                PositionNearTray();
                _lastAppsSig = "";
                _lastEpSig = "";
                _lastFxSig = "";
                await RefreshLiveAsync();
                _timer.Start();
            }
            else
            {
                _timer.Stop();
                AppsListPanel.Children.Clear();
                _appWidgets.Clear();
                _lastAppsSig = "";
                _onHidden?.Invoke();
            }
        };
    }

    public void ToggleNearTray()
    {
        if (IsVisible) Hide();
        else { PositionNearTray(); Show(); Activate(); }
    }

    private void PositionNearTray()
    {
        var work = SystemParameters.WorkArea;
        Left = Math.Max(work.Left + 4, work.Right - Width - 4);
        Top = Math.Max(work.Top + 4, work.Bottom - Height - 4);
    }

    private bool IsAnyDropdownOpen()
    {
        if (MasterOutCombo.IsDropDownOpen || MasterInCombo.IsDropDownOpen) return true;
        foreach (var w in _appWidgets.Values)
            if (w.OutCombo.IsDropDownOpen || w.InCombo.IsDropDownOpen) return true;
        return false;
    }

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
            muted ? Color.FromRgb(252, 165, 165) : Color.FromRgb(226, 232, 240), 12);
        btn.Background = muted ? Argb(48, 248, 113, 113) : Rgb(22, 34, 54);
        btn.BorderBrush = muted ? Argb(165, 248, 113, 113) : Rgb(41, 58, 85);
        btn.ToolTip = muted ? "Unmute" : "Mute";
    }

    private async Task RunAndRefresh(Func<(bool ok, string message)> work)
    {
        var r = await Task.Run(work);
        SetStatus(r.message, !r.ok);
        _lastFxSig = "";
        await RefreshLiveAsync();
    }

    private void RebuildEffectsBars(AudioEndpointInfo? outEp, AudioEndpointInfo? inEp, SystemAudioConfig? sys)
    {
        var cyan = Color.FromRgb(56, 189, 248);
        var green = Color.FromRgb(52, 211, 153);
        var amber = Color.FromRgb(251, 191, 36);
        var violet = Color.FromRgb(167, 139, 250);

        OutEffectsBar.Children.Clear();
        if (outEp != null)
        {
            bool apoOn = outEp.DisableSysFx != true;
            OutEffectsBar.Children.Add(MakeEffectChip(ICO_SPARK, "APO",
                $"APO / SysFx: {(apoOn ? "ON" : "OFF (Bypassed)")} — click to toggle Disable_SysFx",
                apoOn, amber, () => _ = RunAndRefresh(() => _config.SetSysFxEnabled(outEp.Id, !apoOn))));
            OutEffectsBar.Children.Add(MakeEffectChip(ICO_LOCK, "Ex.A",
                $"Allow Exclusive Mode (Ex.A): {(outEp.AllowExclusiveMode ? "ON" : "OFF")} — lets apps bypass audiodg.exe",
                outEp.AllowExclusiveMode, cyan, () => _ = RunAndRefresh(() => _config.SetExclusiveMode(outEp.Id, !outEp.AllowExclusiveMode, null))));
            OutEffectsBar.Children.Add(MakeEffectChip(ICO_BOLT, "Ex.P",
                $"Exclusive Priority (Ex.P): {(outEp.ExclusiveModePriority ? "ON" : "OFF")} — click to toggle",
                outEp.ExclusiveModePriority, violet, () => _ = RunAndRefresh(() => _config.SetExclusiveMode(outEp.Id, null, !outEp.ExclusiveModePriority))));
            OutEffectsBar.Children.Add(MakeEffectChip(ICO_SHIELD, "All Raw",
                "1-click Output Bypass: Disable APOs/SysFx + Enable Ex.A & Ex.P",
                true, green, () => _ = RunAndRefresh(() =>
                {
                    var r1 = _config.SetSysFxEnabled(outEp.Id, false);
                    var r2 = _config.SetExclusiveMode(outEp.Id, true, true);
                    return (r1.ok || r2.ok, $"Output Raw: APO {(r1.ok ? "OFF" : "err")} · Ex.A/P {(r2.ok ? "ON" : "err")}");
                }), forceAccent: true));
        }

        InEffectsBar.Children.Clear();
        if (inEp != null)
        {
            bool apoOn = inEp.DisableSysFx != true;
            bool hasVc = inEp.HasVoiceClarityApo;
            InEffectsBar.Children.Add(MakeEffectChip(ICO_SPARK, "APO",
                $"Mic APO / SysFx: {(apoOn ? "ON" : "OFF (Bypassed)")} — click to toggle",
                apoOn, amber, () => _ = RunAndRefresh(() => _config.SetSysFxEnabled(inEp.Id, !apoOn))));
            InEffectsBar.Children.Add(MakeEffectChip(ICO_VC, "VC",
                hasVc
                    ? $"Windows 11 Voice Clarity (VocaEffectPack): {(apoOn ? "ON" : "OFF")} — toggled via Disable_SysFx"
                    : "Voice Clarity (VocaEffectPack): Not registered on this mic",
                hasVc ? apoOn : null, amber, () => _ = RunAndRefresh(() => _config.SetSysFxEnabled(inEp.Id, !apoOn))));
            InEffectsBar.Children.Add(MakeEffectChip(ICO_AGC, "AGC",
                inEp.MicAgcEnabled.HasValue
                    ? $"Hardware Auto-Gain Control (AGC): {(inEp.MicAgcEnabled.Value ? "ON" : "OFF")} — click to toggle"
                    : "Hardware AGC: Not exposed by this driver",
                inEp.MicAgcEnabled, amber, () => _ = RunAndRefresh(() => _config.SetMicAgcEnabled(inEp.Id, !inEp.MicAgcEnabled!.Value))));
            InEffectsBar.Children.Add(MakeEffectChip(ICO_LOUD, "Loud",
                inEp.MicLoudnessEnabled.HasValue
                    ? $"Hardware Loudness: {(inEp.MicLoudnessEnabled.Value ? "ON" : "OFF")} — click to toggle"
                    : "Hardware Loudness: Not exposed by this driver",
                inEp.MicLoudnessEnabled, amber, () => _ = RunAndRefresh(() => _config.SetMicLoudnessEnabled(inEp.Id, !inEp.MicLoudnessEnabled!.Value))));
            InEffectsBar.Children.Add(MakeEffectChip(ICO_LOCK, "Ex.A",
                $"Allow Exclusive Mode (Ex.A): {(inEp.AllowExclusiveMode ? "ON" : "OFF")}",
                inEp.AllowExclusiveMode, cyan, () => _ = RunAndRefresh(() => _config.SetExclusiveMode(inEp.Id, !inEp.AllowExclusiveMode, null))));
            InEffectsBar.Children.Add(MakeEffectChip(ICO_SHIELD, "All Raw",
                "1-click Bypass ALL Mic Effects: APO + Voice Clarity + Ducking + Ex.A/P + HW AGC + Loudness",
                true, green, () => _ = RunAndRefresh(() => _config.BypassAllMicEffects(inEp.Id)), forceAccent: true));
        }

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
            var snap = await Task.Run(() => _coordinator.CollectTraySnapshot());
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
                MasterOutMeter.Width = PeakToWidth(defOut?.PeakMeter?.MasterPeak ?? 0f, Math.Max(100, MasterOutSlider.ActualWidth));

                if (defIn?.Volume != null && !_isDraggingMasterIn)
                {
                    MasterInSlider.Value = Math.Round(defIn.Volume.MasterScalar * 100);
                    MasterInPct.Text = $"{Math.Round(defIn.Volume.MasterScalar * 100)}%";
                }
                UpdateMuteIconButton(MasterInMuteBtn, _defaultInMuted);
                MasterInMeter.Width = PeakToWidth(defIn?.PeakMeter?.MasterPeak ?? 0f, Math.Max(100, MasterInSlider.ActualWidth));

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

                AppsHeaderText.Text = $"AUDIO APPS ({sessions.Count})";
                SubtitleText.Text = $"{activeRender.Count} out · {activeCapture.Count} mic · {sessions.Count} app{(sessions.Count == 1 ? "" : "s")}";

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
                        w.MeterBar.Width = PeakToWidth(s.PeakLevel, 340);
                        bool live = s.PeakLevel > 0.00005f;
                        w.LiveDot.Fill = live ? Rgb(52, 211, 153) : (s.State == "Active" ? Rgb(56, 189, 248) : Rgb(71, 85, 105));
                        w.StateText.Text = live ? "LIVE" : s.State.ToUpperInvariant();
                        w.StateText.Foreground = live ? Rgb(52, 211, 153) : Rgb(148, 163, 184);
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
        var cyan = Color.FromRgb(56, 189, 248);
        var green = Color.FromRgb(52, 211, 153);
        var amber = Color.FromRgb(251, 191, 36);
        var violet = Color.FromRgb(167, 139, 250);

        AppsListPanel.Children.Clear();
        _appWidgets.Clear();

        if (sessions.Count == 0)
        {
            AppsListPanel.Children.Add(new TextBlock
            {
                Text = "No active audio apps right now.\nUncheck 'Active only' to see idle sessions.",
                Foreground = Rgb(100, 116, 139),
                FontSize = 11,
                Margin = new Thickness(8, 26, 8, 26),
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
            bool live = s.PeakLevel > 0.00005f;
            var card = new Border
            {
                Background = Rgb(17, 26, 43),
                BorderBrush = Rgb(34, 48, 71),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(10, 8, 10, 9),
                Margin = new Thickness(0, 0, 0, 7)
            };

            var root = new StackPanel();

            // Header row: dot + name + pid + LIVE + reset icon
            var topGrid = new Grid { Margin = new Thickness(0, 0, 0, 5) };
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var titleStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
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
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                MaxWidth = 225,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            titleStack.Children.Add(new TextBlock
            {
                Text = $" · {s.ProcessId}",
                Foreground = Rgb(100, 116, 139),
                FontSize = 10,
                FontFamily = new FontFamily("Consolas"),
                VerticalAlignment = VerticalAlignment.Center
            });
            Grid.SetColumn(titleStack, 0);
            topGrid.Children.Add(titleStack);

            var stateLbl = new TextBlock
            {
                Text = live ? "LIVE" : s.State.ToUpperInvariant(),
                Foreground = live ? Rgb(52, 211, 153) : Rgb(148, 163, 184),
                FontSize = 9,
                FontFamily = new FontFamily("Consolas"),
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 0)
            };
            Grid.SetColumn(stateLbl, 1);
            topGrid.Children.Add(stateLbl);

            var resetBtn = new Button
            {
                Style = (Style)FindResource("DarkBtn"),
                Content = MakeIcon(ICO_RESET, Color.FromRgb(148, 163, 184), 10.5),
                ToolTip = "Reset app Output & Input routing to System Default",
                Padding = new Thickness(5, 3, 5, 3)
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

            // Volume row
            var volGrid = new Grid { Margin = new Thickness(0, 0, 0, 2) };
            volGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            volGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            volGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });

            var slider = new Slider
            {
                Style = (Style)FindResource("DarkSlider"),
                Minimum = 0, Maximum = 100,
                Value = Math.Round(s.VolumeScalar * 100),
                VerticalAlignment = VerticalAlignment.Center
            };
            var pctTxt = new TextBlock
            {
                Text = $"{Math.Round(s.VolumeScalar * 100)}%",
                Foreground = Rgb(226, 232, 240),
                FontSize = 10.5,
                FontFamily = new FontFamily("Consolas"),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                Margin = new Thickness(0, 0, 5, 0)
            };
            var muteBtn = new Button
            {
                Style = (Style)FindResource("DarkBtn"),
                Padding = new Thickness(4, 3, 4, 3)
            };
            UpdateMuteIconButton(muteBtn, s.IsMuted);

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

            // Live gradient peak meter
            var meterTrack = new Border { Height = 3, Background = Rgb(25, 36, 56), CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 0, 7) };
            var meterBar = new Border { Height = 3, Background = (Brush)FindResource("MeterBrush"), CornerRadius = new CornerRadius(2), HorizontalAlignment = System.Windows.HorizontalAlignment.Left, Width = PeakToWidth(s.PeakLevel, 340) };
            meterTrack.Child = meterBar;
            root.Children.Add(meterTrack);

            // Dark Output & Input selectors + per-endpoint bypass icon chips right underneath BOTH!
            var effOut = renderEps.FirstOrDefault(e => e.Id == s.PersistedOutputEndpointId) ?? defOut;
            var effIn = captureEps.FirstOrDefault(e => e.Id == s.PersistedInputEndpointId) ?? defIn;

            var routeStack = new StackPanel();

            var outRow = new Grid { Margin = new Thickness(0, 0, 0, 3) };
            outRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
            outRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var outLbl = new TextBlock { Text = "OUT", Foreground = Rgb(56, 189, 248), FontSize = 9.5, FontFamily = new FontFamily("Consolas"), FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
            var outCombo = new ComboBox
            {
                Style = (Style)FindResource("DarkCombo"),
                ItemsSource = outOptions,
                DisplayMemberPath = "Name",
                SelectedValuePath = "Id",
                SelectedValue = s.PersistedOutputEndpointId ?? "",
                ToolTip = effOut != null ? $"Effective Output: {effOut.FriendlyName}" : "Output device"
            };
            Grid.SetColumn(outLbl, 0);
            Grid.SetColumn(outCombo, 1);
            outRow.Children.Add(outLbl);
            outRow.Children.Add(outCombo);
            routeStack.Children.Add(outRow);

            // Bypass icon chips for this app's effective Output device
            if (effOut != null)
            {
                var oFx = new WrapPanel { Margin = new Thickness(30, 0, 0, 5) };
                bool oApo = effOut.DisableSysFx != true;
                oFx.Children.Add(MakeEffectChip(ICO_SPARK, "APO", $"[{effOut.FriendlyName}] APO/SysFx: {(oApo ? "ON" : "OFF")}", oApo, amber,
                    () => _ = RunAndRefresh(() => _config.SetSysFxEnabled(effOut.Id, !oApo))));
                oFx.Children.Add(MakeEffectChip(ICO_LOCK, "Ex.A", $"[{effOut.FriendlyName}] Exclusive Allowed: {(effOut.AllowExclusiveMode ? "ON" : "OFF")}", effOut.AllowExclusiveMode, cyan,
                    () => _ = RunAndRefresh(() => _config.SetExclusiveMode(effOut.Id, !effOut.AllowExclusiveMode, null))));
                oFx.Children.Add(MakeEffectChip(ICO_BOLT, "Ex.P", $"[{effOut.FriendlyName}] Exclusive Priority: {(effOut.ExclusiveModePriority ? "ON" : "OFF")}", effOut.ExclusiveModePriority, violet,
                    () => _ = RunAndRefresh(() => _config.SetExclusiveMode(effOut.Id, null, !effOut.ExclusiveModePriority))));
                oFx.Children.Add(MakeEffectChip(ICO_SHIELD, "Raw", $"1-click bypass ALL Output FX on '{effOut.FriendlyName}'", true, green,
                    () => _ = RunAndRefresh(() =>
                    {
                        var r1 = _config.SetSysFxEnabled(effOut.Id, false);
                        var r2 = _config.SetExclusiveMode(effOut.Id, true, true);
                        return (r1.ok || r2.ok, $"{effOut.FriendlyName}: APO OFF · Ex.A/P ON");
                    }), forceAccent: true));
                routeStack.Children.Add(oFx);
            }

            var inRow = new Grid { Margin = new Thickness(0, 0, 0, 3) };
            inRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
            inRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var inLbl = new TextBlock { Text = "IN", Foreground = Rgb(52, 211, 153), FontSize = 9.5, FontFamily = new FontFamily("Consolas"), FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
            var inCombo = new ComboBox
            {
                Style = (Style)FindResource("DarkCombo"),
                ItemsSource = inOptions,
                DisplayMemberPath = "Name",
                SelectedValuePath = "Id",
                SelectedValue = s.PersistedInputEndpointId ?? "",
                ToolTip = effIn != null ? $"Effective Input: {effIn.FriendlyName}" : "Input device"
            };
            Grid.SetColumn(inLbl, 0);
            Grid.SetColumn(inCombo, 1);
            inRow.Children.Add(inLbl);
            inRow.Children.Add(inCombo);
            routeStack.Children.Add(inRow);

            // Bypass icon chips for this app's effective Input (Mic) device
            if (effIn != null)
            {
                var iFx = new WrapPanel { Margin = new Thickness(30, 0, 0, 0) };
                bool iApo = effIn.DisableSysFx != true;
                bool hasVc = effIn.HasVoiceClarityApo;
                iFx.Children.Add(MakeEffectChip(ICO_SPARK, "APO", $"[{effIn.FriendlyName}] Mic APO/SysFx: {(iApo ? "ON" : "OFF")}", iApo, amber,
                    () => _ = RunAndRefresh(() => _config.SetSysFxEnabled(effIn.Id, !iApo))));
                iFx.Children.Add(MakeEffectChip(ICO_VC, "VC", hasVc ? $"[{effIn.FriendlyName}] Voice Clarity: {(iApo ? "ON" : "OFF")}" : "Voice Clarity not registered on this mic",
                    hasVc ? iApo : null, amber, () => _ = RunAndRefresh(() => _config.SetSysFxEnabled(effIn.Id, !iApo))));
                iFx.Children.Add(MakeEffectChip(ICO_AGC, "AGC", effIn.MicAgcEnabled.HasValue ? $"[{effIn.FriendlyName}] HW AGC: {(effIn.MicAgcEnabled.Value ? "ON" : "OFF")}" : "HW AGC not exposed by driver",
                    effIn.MicAgcEnabled, amber, () => _ = RunAndRefresh(() => _config.SetMicAgcEnabled(effIn.Id, !effIn.MicAgcEnabled!.Value))));
                iFx.Children.Add(MakeEffectChip(ICO_LOUD, "Loud", effIn.MicLoudnessEnabled.HasValue ? $"[{effIn.FriendlyName}] HW Loudness: {(effIn.MicLoudnessEnabled.Value ? "ON" : "OFF")}" : "HW Loudness not exposed by driver",
                    effIn.MicLoudnessEnabled, amber, () => _ = RunAndRefresh(() => _config.SetMicLoudnessEnabled(effIn.Id, !effIn.MicLoudnessEnabled!.Value))));
                iFx.Children.Add(MakeEffectChip(ICO_LOCK, "Ex.A", $"[{effIn.FriendlyName}] Exclusive Allowed: {(effIn.AllowExclusiveMode ? "ON" : "OFF")}", effIn.AllowExclusiveMode, cyan,
                    () => _ = RunAndRefresh(() => _config.SetExclusiveMode(effIn.Id, !effIn.AllowExclusiveMode, null))));
                iFx.Children.Add(MakeEffectChip(ICO_SHIELD, "Raw", $"1-click bypass ALL Mic FX on '{effIn.FriendlyName}'", true, green,
                    () => _ = RunAndRefresh(() => _config.BypassAllMicEffects(effIn.Id)), forceAccent: true));
                routeStack.Children.Add(iFx);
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
                IsMuted = s.IsMuted
            };
            muteBtn.Click += async (_, _) =>
            {
                var r = await Task.Run(() => _config.SetSessionVolume(s.EndpointId, s.ProcessId, s.SessionInstanceIdentifier, null, !widgets.IsMuted));
                SetStatus(r.message, !r.ok);
                await RefreshLiveAsync();
            };

            root.Children.Add(routeStack);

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
