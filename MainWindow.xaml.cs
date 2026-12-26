using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using AudioRouteMap.Models;
using AudioRouteMap.Native;
using AudioRouteMap.Services;
using Microsoft.Web.WebView2.Core;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using MessageBox = System.Windows.MessageBox;
using Application = System.Windows.Application;

namespace AudioRouteMap;

public partial class MainWindow : Window
{
    private readonly AudioSnapshotCoordinator _coordinator;
    private readonly AudioConfigController _config;
    private readonly Action _toggleTrayMixer;
    private readonly DispatcherTimer _pollTimer;
    private AudioEventWatcher? _eventWatcher;
    private readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private string? _latestSnapshotJson;
    private bool _isCollecting;
    private bool _refreshPending;
    private bool _pendingFull;
    private bool _pendingClearCaches;
    private bool _autoRefresh = true;
    private bool _webReady;
    private int _pollCounter;

    internal MainWindow(AudioSnapshotCoordinator coordinator, AudioConfigController config, Action toggleTrayMixer)
    {
        InitializeComponent();
        _coordinator = coordinator;
        _config = config;
        VstAudioEngine.Instance.SetSnapshotProvider(() => _coordinator.CollectFullSnapshot());
        _toggleTrayMixer = toggleTrayMixer;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closing += OnClosing;
        Closed += OnClosed;

        _pollTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(1500)
        };
        _pollTimer.Tick += async (_, _) =>
        {
            if (_autoRefresh && _webReady && IsVisible && WindowState != WindowState.Minimized)
            {
                _pollCounter++;
                await RefreshAndPushAsync(full: (_pollCounter % 20 == 0));
            }
        };
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        RestoreWindowBounds();
        ApplyWindowTheme();
    }

    private void RestoreWindowBounds()
    {
        try
        {
            var s = SettingsService.Current;
            double vLeft = SystemParameters.VirtualScreenLeft;
            double vTop = SystemParameters.VirtualScreenTop;
            double vWidth = SystemParameters.VirtualScreenWidth;
            double vHeight = SystemParameters.VirtualScreenHeight;

            if (s.WindowWidth.HasValue && s.WindowHeight.HasValue &&
                double.IsFinite(s.WindowWidth.Value) && double.IsFinite(s.WindowHeight.Value))
            {
                Width = Math.Clamp(s.WindowWidth.Value, MinWidth, Math.Max(MinWidth, vWidth));
                Height = Math.Clamp(s.WindowHeight.Value, MinHeight, Math.Max(MinHeight, vHeight));
            }
            if (s.WindowLeft.HasValue && s.WindowTop.HasValue &&
                double.IsFinite(s.WindowLeft.Value) && double.IsFinite(s.WindowTop.Value))
            {
                bool onScreen =
                    s.WindowLeft.Value + Width > vLeft + 80 &&
                    s.WindowLeft.Value < vLeft + vWidth - 80 &&
                    s.WindowTop.Value >= vTop - 20 &&
                    s.WindowTop.Value < vTop + vHeight - 60;
                if (onScreen)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual;
                    Left = s.WindowLeft.Value;
                    Top = s.WindowTop.Value;
                }
            }
            if (s.WindowMaximized)
                WindowState = WindowState.Maximized;
        }
        catch (Exception ex) { AppLog.Trace("MainWindow.RestoreBounds", ex); }
    }

    private void SaveWindowBounds()
    {
        try
        {
            bool isMax = WindowState == WindowState.Maximized;
            var rect = (isMax || WindowState == WindowState.Minimized) ? RestoreBounds : new Rect(Left, Top, Width, Height);
            if (!rect.IsEmpty && rect.Width >= MinWidth && rect.Height >= MinHeight &&
                double.IsFinite(rect.Left) && double.IsFinite(rect.Top))
            {
                SettingsService.Update(s =>
                {
                    s.WindowWidth = Math.Round(rect.Width);
                    s.WindowHeight = Math.Round(rect.Height);
                    s.WindowLeft = Math.Round(rect.Left);
                    s.WindowTop = Math.Round(rect.Top);
                    s.WindowMaximized = isMax;
                });
            }
        }
        catch (Exception ex) { AppLog.Trace("MainWindow.SaveBounds", ex); }
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        SaveWindowBounds();
    }

    internal void ApplyWindowTheme()
    {
        try
        {
            bool useLight = IsEffectiveLightTheme();
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                int dark = useLight ? 0 : 1;
                Win32AudioApis.DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
                // Match Windows 11 native titlebar caption/text colors seamlessly to app theme (COLORREF 0x00BBGGRR)
                int captionColor = useLight ? 0x00FAF6F4 : 0x00120B08;
                int textColor = useLight ? 0x00281810 : 0x00F8F0EA;
                Win32AudioApis.DwmSetWindowAttribute(hwnd, 35, ref captionColor, sizeof(int));
                Win32AudioApis.DwmSetWindowAttribute(hwnd, 36, ref textColor, sizeof(int));
            }
            var bgColor = useLight
                ? System.Windows.Media.Color.FromRgb(0xF4, 0xF6, 0xFA)
                : System.Windows.Media.Color.FromRgb(0x08, 0x0B, 0x12);
            var bgBrush = new System.Windows.Media.SolidColorBrush(bgColor);
            Background = bgBrush;
            LoadingOverlay.Background = bgBrush;
            if (WebView != null)
            {
                WebView.DefaultBackgroundColor = useLight
                    ? System.Drawing.Color.FromArgb(0xF4, 0xF6, 0xFA)
                    : System.Drawing.Color.FromArgb(0x08, 0x0B, 0x12);
            }
        }
        catch (Exception ex) { AppLog.Trace("MainWindow.ApplyTheme", ex); }
    }

    internal static bool IsEffectiveLightTheme()
    {
        string mode = (SettingsService.Current.Theme ?? "dark").ToLowerInvariant();
        if (mode == "light") return true;
        if (mode == "dark") return false;
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize", false);
            var v = k?.GetValue("AppsUseLightTheme");
            return v is int i && i == 1;
        }
        catch (Exception ex) { AppLog.Trace("Theme.ReadSystem", ex); return false; }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            string userDataFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AudioRouteMap",
                "WebView2");

            var envOpts = new CoreWebView2EnvironmentOptions(
                "--enable-gpu-rasterization --enable-zero-copy --ignore-gpu-blocklist --enable-accelerated-2d-canvas --enable-gpu-compositing --enable-features=CanvasOopRasterization");
            var env = await CoreWebView2Environment.CreateAsync(null, userDataFolder, envOpts);
            await WebView.EnsureCoreWebView2Async(env);

            WebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
            WebView.CoreWebView2.Settings.IsStatusBarEnabled = false;
            WebView.CoreWebView2.Settings.AreDevToolsEnabled = true;

            string webUiDir = Path.Combine(AppContext.BaseDirectory, "WebUI");
            WebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                "audiomap.local",
                webUiDir,
                CoreWebView2HostResourceAccessKind.Allow);

            WebView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
            WebView.NavigationCompleted += async (_, args) =>
            {
                if (args.IsSuccess)
                {
                    _webReady = true;
                    LoadingOverlay.Visibility = Visibility.Collapsed;
                    PushSettingsToWeb();
                    await RefreshAndPushAsync();
                    if (!_pollTimer.IsEnabled) _pollTimer.Start();
                    // Start event-driven CoreAudio push watcher (instant refresh on device add/remove/default/BT change)
                    if (_eventWatcher == null)
                    {
                        _eventWatcher = new AudioEventWatcher(needsFull =>
                        {
                            Dispatcher.BeginInvoke(async () =>
                            {
                                if (_webReady && IsVisible && WindowState != WindowState.Minimized)
                                    await RefreshAndPushAsync(full: needsFull, clearCaches: needsFull);
                            });
                        });
                        _eventWatcher.Start();
                    }
                    // Optional quiet GitHub update check on startup
                    if (SettingsService.Current.AutoCheckUpdates)
                    {
                        _ = Task.Run(async () =>
                        {
                            await Task.Delay(3500);
                            var uRes = await UpdateService.CheckForUpdateAsync();
                            if (uRes.Ok && uRes.UpdateAvailable)
                            {
                                _ = Dispatcher.BeginInvoke(() =>
                                {
                                    if (_webReady && WebView.CoreWebView2 != null)
                                    {
                                        string uJson = JsonSerializer.Serialize(new { type = "updateInfo", data = uRes }, _jsonOptions);
                                        WebView.CoreWebView2.PostWebMessageAsJson(uJson);
                                    }
                                });
                            }
                        });
                    }
                }
            };

            WebView.CoreWebView2.Navigate("https://audiomap.local/index.html");
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Failed to initialize WebView2 UI:\n{ex.Message}",
                "AudioRouteMap",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            string? cmd = root.TryGetProperty("command", out var c) ? c.GetString() : null;
            (bool ok, string msg)? actionRes = null;

            switch (cmd)
            {
                case "refresh":
                    await RefreshAndPushAsync(full: true, clearCaches: true);
                    return;
                case "reprobeAsio":
                    AsioChannelProbe.ClearCache();
                    await RefreshAndPushAsync(full: true, clearCaches: true);
                    actionRes = (true, "ASIO drivers re-probed.");
                    break;
                case "setAutoRefresh":
                    {
                        var enVal = GetOptBool(root, "enabled");
                        if (enVal.HasValue) _autoRefresh = enVal.Value;
                        if (root.TryGetProperty("intervalMs", out var ms) && ms.TryGetInt32(out int interval))
                            _pollTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(interval, 500, 10000));
                        return;
                    }
                case "exportJson":
                    ExportSnapshotJson();
                    return;
                case "restartAsAdmin":
                    try
                    {
                        string? exe = Environment.ProcessPath;
                        if (!string.IsNullOrEmpty(exe))
                        {
                            // Release single-instance mutex BEFORE launching elevated copy so it doesn't self-exit!
                            if (Application.Current is App app) app.ReleaseSingleInstanceMutex();
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                            {
                                FileName = exe,
                                UseShellExecute = true,
                                Verb = "runas"
                            });
                            Application.Current.Shutdown();
                        }
                    }
                    catch (Exception ex)
                    {
                        actionRes = (false, $"Elevation cancelled: {ex.Message}");
                    }
                    break;
                case "setSessionAudio":
                    {
                        string epId = GetStr(root, "endpointId");
                        int pid = GetInt(root, "pid");
                        string? sInst = root.TryGetProperty("sessionInstanceId", out var si) && si.ValueKind == JsonValueKind.String ? si.GetString() : null;
                        float? vol = GetOptFiniteFloat(root, "volume");
                        bool? mute = GetOptBool(root, "mute");
                        actionRes = await Task.Run(() => _config.SetSessionVolume(epId, pid, sInst, vol, mute));
                        break;
                    }
                case "setEndpointVolume":
                    {
                        string epId = GetStr(root, "endpointId");
                        float? vol = GetOptFiniteFloat(root, "volume");
                        bool? mute = GetOptBool(root, "mute");
                        actionRes = await Task.Run(() => _config.SetEndpointVolume(epId, vol, mute));
                        break;
                    }
                case "setEndpointChannelVolume":
                    {
                        string epId = GetStr(root, "endpointId");
                        uint ch = GetUInt(root, "channel");
                        float vol = GetOptFiniteFloat(root, "volume") ?? float.NaN;
                        actionRes = await Task.Run(() => _config.SetEndpointChannelVolume(epId, ch, vol));
                        break;
                    }
                case "setExclusiveMode":
                    {
                        string epId = GetStr(root, "endpointId");
                        bool? allow = GetOptBool(root, "allow");
                        bool? prio = GetOptBool(root, "priority");
                        actionRes = await Task.Run(() => _config.SetExclusiveMode(epId, allow, prio));
                        break;
                    }
                case "prepareExclusiveBypass":
                    {
                        string epId = GetStr(root, "endpointId");
                        actionRes = await Task.Run(() => _config.PrepareExclusiveBypass(epId));
                        break;
                    }
                case "resetEndpointFormat":
                    {
                        string epId = GetStr(root, "endpointId");
                        actionRes = await Task.Run(() => _config.ResetDeviceFormat(epId));
                        break;
                    }
                case "setDefaultEndpoint":
                    {
                        string epId = GetStr(root, "endpointId");
                        string role = GetStr(root, "role", "All");
                        actionRes = await Task.Run(() => _config.SetDefaultEndpoint(epId, role));
                        break;
                    }
                case "setEndpointFormat":
                    {
                        string epId = GetStr(root, "endpointId");
                        uint sr = GetUInt(root, "sampleRate");
                        ushort bits = (ushort)Math.Clamp(GetUInt(root, "bitsPerSample"), 0, ushort.MaxValue);
                        ushort ch = (ushort)Math.Clamp(GetUInt(root, "channels"), 0, ushort.MaxValue);
                        bool isFloat = GetOptBool(root, "isFloat") ?? false;
                        actionRes = await Task.Run(() => _config.SetEndpointFormat(epId, sr, bits, ch, isFloat));
                        break;
                    }
                case "setProcessingPeriod":
                    {
                        string epId = GetStr(root, "endpointId");
                        double periodMs = root.TryGetProperty("periodMs", out var pm) && pm.ValueKind == JsonValueKind.Number ? pm.GetDouble() : double.NaN;
                        actionRes = await Task.Run(() => _config.SetProcessingPeriod(epId, periodMs));
                        break;
                    }
                case "setEndpointEnabled":
                    {
                        string epId = GetStr(root, "endpointId");
                        bool enabled = GetOptBool(root, "enabled") ?? true;
                        actionRes = await Task.Run(() => _config.SetEndpointEnabled(epId, enabled));
                        break;
                    }
                case "setSysFxEnabled":
                    {
                        string epId = GetStr(root, "endpointId");
                        bool enabled = GetOptBool(root, "enabled") ?? true;
                        actionRes = await Task.Run(() => _config.SetSysFxEnabled(epId, enabled));
                        break;
                    }
                case "setRawEndpointMode":
                    {
                        string epId = GetStr(root, "endpointId");
                        bool enableRaw = GetOptBool(root, "enableRaw") ?? true;
                        bool isCapture = GetOptBool(root, "isCapture") ?? false;
                        actionRes = await Task.Run(() => _config.SetRawEndpointMode(epId, enableRaw, isCapture));
                        break;
                    }
                case "setVmParam":
                    {
                        string paramName = GetStr(root, "paramName");
                        float val = GetOptFiniteFloat(root, "value") ?? float.NaN;
                        actionRes = await Task.Run(() => _config.SetVoicemeeterParameter(paramName, val));
                        break;
                    }
                case "setDriverConfig":
                    {
                        string subKey = GetStr(root, "subKey");
                        string valueName = GetStr(root, "valueName");
                        long val = root.TryGetProperty("value", out var dv) && dv.ValueKind == JsonValueKind.Number && dv.TryGetInt64(out long lv) ? lv : -1;
                        actionRes = await Task.Run(() => _config.SetDriverConfigDword(subKey, valueName, val));
                        break;
                    }
                case "setSystemAudio":
                    {
                        string setting = GetStr(root, "setting");
                        string taskName = GetStr(root, "taskName");
                        string valueName = GetStr(root, "valueName");
                        string val = root.TryGetProperty("value", out var sv)
                            ? (sv.ValueKind == JsonValueKind.String ? (sv.GetString() ?? "") : sv.GetRawText())
                            : "";
                        actionRes = await Task.Run(() => _config.SetSystemAudioSetting(setting, taskName, valueName, val));
                        break;
                    }
                case "setDriverPowerIdle":
                    {
                        string classSubKey = GetStr(root, "classSubKey");
                        int idleSec = GetInt(root, "idleSeconds");
                        actionRes = await Task.Run(() => _config.SetDriverPowerIdle(classSubKey, idleSec));
                        break;
                    }
                    case "bulkConfigureEndpoints":
                    {
                        var ids = new List<string>();
                        if (root.TryGetProperty("endpointIds", out var arr) && arr.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var item in arr.EnumerateArray())
                                if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                                    ids.Add(item.GetString()!);
                        }
                        uint? sr = GetOptUInt(root, "sampleRate");
                        ushort? bits = GetOptUInt(root, "bitsPerSample") is uint b ? (ushort)Math.Clamp(b, 0, ushort.MaxValue) : null;
                        ushort? ch = GetOptUInt(root, "channels") is uint chv ? (ushort)Math.Clamp(chv, 0, ushort.MaxValue) : null;
                        bool? isFloat = GetOptBool(root, "isFloat");
                        double? periodMs = root.TryGetProperty("periodMs", out var pm) && pm.ValueKind == JsonValueKind.Number && double.IsFinite(pm.GetDouble()) ? pm.GetDouble() : null;
                        bool? allowEx = GetOptBool(root, "allowExclusive");
                        bool? prioEx = GetOptBool(root, "exclusivePriority");
                        bool? sysFx = GetOptBool(root, "sysFxEnabled");
                        bool? mute = GetOptBool(root, "mute");
                        bool resetFmt = GetOptBool(root, "resetFormat") ?? false;
                        actionRes = await Task.Run(() => _config.BulkConfigureEndpoints(ids, sr, bits, ch, isFloat, periodMs, allowEx, prioEx, sysFx, mute, resetFmt));
                        break;
                    }
                case "setAppEndpoint":
                    {
                        uint pid = GetUInt(root, "pid");
                        string flow = GetStr(root, "flow", "Render");
                        string epId = GetStr(root, "endpointId", "");
                        actionRes = await Task.Run(() => _config.SetAppAudioEndpoint(pid, flow, epId));
                        break;
                    }
                case "bypassAllMicEffects":
                    {
                        string epId = GetStr(root, "endpointId");
                        actionRes = await Task.Run(() => _config.BypassAllMicEffects(epId));
                        break;
                    }
                case "bypassAllActiveMics":
                    {
                        actionRes = await Task.Run(() => _config.BypassAllActiveMics());
                        break;
                    }
                case "setMicAgc":
                    {
                        string epId = GetStr(root, "endpointId");
                        bool enabled = GetOptBool(root, "enabled") ?? false;
                        actionRes = await Task.Run(() => _config.SetMicAgcEnabled(epId, enabled));
                        break;
                    }
                case "setMicLoudness":
                    {
                        string epId = GetStr(root, "endpointId");
                        bool enabled = GetOptBool(root, "enabled") ?? false;
                        actionRes = await Task.Run(() => _config.SetMicLoudnessEnabled(epId, enabled));
                        break;
                    }
                case "setMicListen":
                    {
                        string epId = GetStr(root, "endpointId");
                        bool? enabled = GetOptBool(root, "enabled");
                        string? tgtId = root.TryGetProperty("targetEndpointId", out var tg) && tg.ValueKind == JsonValueKind.String ? tg.GetString() : null;
                        bool? onBat = GetOptBool(root, "onBattery");
                        actionRes = await Task.Run(() => _config.SetMicListenMode(epId, enabled, tgtId, onBat));
                        break;
                    }
                case "setKsSubunitVolume":
                    {
                        string epId = GetStr(root, "endpointId");
                        uint lid = GetUInt(root, "localId");
                        float levelDb = GetOptFiniteFloat(root, "levelDb") ?? float.NaN;
                        actionRes = await Task.Run(() => _config.SetKsSubunitVolume(epId, lid, levelDb));
                        break;
                    }
                case "setKsSubunitMute":
                    {
                        string epId = GetStr(root, "endpointId");
                        uint lid = GetUInt(root, "localId");
                        bool muted = GetOptBool(root, "muted") ?? false;
                        actionRes = await Task.Run(() => _config.SetKsSubunitMute(epId, lid, muted));
                        break;
                    }
                case "openTrayMixer":
                    Dispatcher.Invoke(_toggleTrayMixer);
                    return;
                case "setPluginSupport":
                    {
                        bool enabled = GetOptBool(root, "enabled") ?? false;
                        actionRes = await Task.Run(() => VstPluginService.SetEnabled(enabled));
                        break;
                    }
                case "scanVstPlugins":
                    {
                        var found = await Task.Run(() => VstPluginService.ScanPlugins(force: true));
                        actionRes = (true, $"Scanned VST folders: found {found.Count} plugin(s).");
                        break;
                    }
                case "addVstSearchPath":
                    {
                        string path = GetStr(root, "path");
                        actionRes = await Task.Run(() => VstPluginService.AddSearchPath(path));
                        break;
                    }
                case "removeVstSearchPath":
                    {
                        string path = GetStr(root, "path");
                        actionRes = await Task.Run(() => VstPluginService.RemoveSearchPath(path));
                        break;
                    }
                case "addPluginNode":
                    {
                        string kind = GetStr(root, "kind", "Builtin");
                        string name = GetStr(root, "name", "");
                        string pluginPath = GetStr(root, "pluginPath", "");
                        string procType = GetStr(root, "processorType", "Gain");
                        string inId = GetStr(root, "inputSourceId", "");
                        string outId = GetStr(root, "outputTargetId", "");
                        var r = await Task.Run(() => VstPluginService.AddNode(kind, name, pluginPath, procType, inId, outId));
                        actionRes = (r.ok, r.message);
                        break;
                    }
                case "updatePluginNode":
                    {
                        var inMap = new List<int>();
                        if (root.TryGetProperty("inputChannelMap", out var imEl) && imEl.ValueKind == JsonValueKind.Array)
                            foreach (var item in imEl.EnumerateArray())
                                if (item.TryGetInt32(out int v)) inMap.Add(v);
                        var outMap = new List<int>();
                        if (root.TryGetProperty("outputChannelMap", out var omEl) && omEl.ValueKind == JsonValueKind.Array)
                            foreach (var item in omEl.EnumerateArray())
                                if (item.TryGetInt32(out int v)) outMap.Add(v);

                        var patch = new PluginNodeConfig
                        {
                            Id = GetStr(root, "id"),
                            Name = GetStr(root, "name"),
                            Enabled = GetOptBool(root, "enabled") ?? true,
                            Bypassed = GetOptBool(root, "bypassed") ?? false,
                            InputTrimDb = GetOptFiniteFloat(root, "inputTrimDb") ?? 0f,
                            GainDb = GetOptFiniteFloat(root, "gainDb") ?? 0f,
                            Pan = GetOptFiniteFloat(root, "pan") ?? 0f,
                            StereoWidth = GetOptFiniteFloat(root, "stereoWidth") ?? 1f,
                            WetDry = GetOptFiniteFloat(root, "wetDry") ?? 1f,
                            ThresholdDb = GetOptFiniteFloat(root, "thresholdDb") ?? -12f,
                            Ratio = GetOptFiniteFloat(root, "ratio") ?? 4f,
                            SwapInputLR = GetOptBool(root, "swapInputLR") ?? false,
                            SwapOutputLR = GetOptBool(root, "swapOutputLR") ?? false,
                            MonoSumInput = GetOptBool(root, "monoSumInput") ?? false,
                            InvertPhaseL = GetOptBool(root, "invertPhaseL") ?? false,
                            InvertPhaseR = GetOptBool(root, "invertPhaseR") ?? false,
                            DcBlockEnabled = GetOptBool(root, "dcBlockEnabled") ?? false,
                            SoftClipEnabled = GetOptBool(root, "softClipEnabled") ?? true,
                            ClipCeilingDb = GetOptFiniteFloat(root, "clipCeilingDb") ?? 0f,
                            AutoStartEngine = GetOptBool(root, "autoStartEngine") ?? false,
                            PreferredBufferFrames = Math.Max(0, GetInt(root, "preferredBufferFrames")),
                            InputSourceId = GetStr(root, "inputSourceId"),
                            OutputTargetId = GetStr(root, "outputTargetId"),
                            InputChannelOffset = Math.Max(0, GetInt(root, "inputChannelOffset")),
                            OutputChannelOffset = Math.Max(0, GetInt(root, "outputChannelOffset")),
                            InputChannels = Math.Clamp(GetInt(root, "inputChannels") > 0 ? GetInt(root, "inputChannels") : 2, 1, 8),
                            OutputChannels = Math.Clamp(GetInt(root, "outputChannels") > 0 ? GetInt(root, "outputChannels") : 2, 1, 8),
                            InputChannelMap = inMap,
                            OutputChannelMap = outMap
                        };
                        actionRes = await Task.Run(() => VstPluginService.UpdateNode(patch));
                        break;
                    }
                case "removePluginNode":
                    {
                        string id = GetStr(root, "id");
                        actionRes = await Task.Run(() => VstPluginService.RemoveNode(id));
                        break;
                    }
                case "startPluginEngine":
                    {
                        string id = GetStr(root, "id");
                        actionRes = await Task.Run(() => VstAudioEngine.Instance.StartPipeline(id));
                        break;
                    }
                case "stopPluginEngine":
                    {
                        string id = GetStr(root, "id");
                        actionRes = await Task.Run(() => VstAudioEngine.Instance.StopPipeline(id));
                        break;
                    }
                case "startAllPluginEngines":
                    actionRes = await Task.Run(() => VstAudioEngine.Instance.StartAll());
                    break;
                case "stopAllPluginEngines":
                    actionRes = await Task.Run(() => VstAudioEngine.Instance.StopAll());
                    break;
                case "openPluginEditor":
                    {
                        string id = GetStr(root, "id");
                        // Start/load VST2 engine off the UI thread first, then only open the native HWND on STA UI thread!
                        var startChk = await Task.Run<(bool ok, string message)>(() =>
                        {
                            var node = SettingsService.Current.PluginNodes.FirstOrDefault(n => n.Id == id);
                            if (node == null) return (false, "Plugin node not found.");
                            if (!node.Kind.Equals("VST2", StringComparison.OrdinalIgnoreCase) &&
                                !node.Kind.Equals("VST3", StringComparison.OrdinalIgnoreCase))
                                return (false, "Native GUI editor is only available for VST2 (.dll) and VST3 (.vst3) plugins.");
                            var rtMap = VstAudioEngine.Instance.GetAllRuntimeStates(new[] { node });
                            if (rtMap.TryGetValue(id, out var rt) && rt.IsRunning)
                                return (true, "");
                            return VstAudioEngine.Instance.StartPipeline(id);
                        });
                        if (!startChk.ok)
                            actionRes = startChk;
                        else
                            actionRes = await Task.Run(() => VstAudioEngine.Instance.OpenPluginEditor(id));
                        break;
                    }
                case "setSessionChannelVolume":
                    {
                        string epId = GetStr(root, "endpointId");
                        int pid = GetInt(root, "pid");
                        string? sInst = root.TryGetProperty("sessionInstanceId", out var si) && si.ValueKind == JsonValueKind.String ? si.GetString() : null;
                        int chIdx = GetInt(root, "channelIndex");
                        float scalar = GetOptFiniteFloat(root, "volume") ?? 1f;
                        actionRes = await Task.Run(() => _config.SetSessionChannelVolume(epId, pid, sInst, chIdx, scalar));
                        break;
                    }
                case "setSessionChannelBalance":
                    {
                        string epId = GetStr(root, "endpointId");
                        int pid = GetInt(root, "pid");
                        string? sInst = root.TryGetProperty("sessionInstanceId", out var si) && si.ValueKind == JsonValueKind.String ? si.GetString() : null;
                        float left = GetOptFiniteFloat(root, "left") ?? 1f;
                        float right = GetOptFiniteFloat(root, "right") ?? 1f;
                        actionRes = await Task.Run(() => _config.SetSessionChannelBalance(epId, pid, sInst, left, right));
                        break;
                    }
                case "setSessionDuckingOptOut":
                    {
                        string epId = GetStr(root, "endpointId");
                        int pid = GetInt(root, "pid");
                        string? sInst = root.TryGetProperty("sessionInstanceId", out var si) && si.ValueKind == JsonValueKind.String ? si.GetString() : null;
                        bool optOut = GetOptBool(root, "optOut") ?? false;
                        actionRes = await Task.Run(() => _config.SetSessionDuckingOptOut(epId, pid, sInst, optOut));
                        break;
                    }
                case "setSpeakerLayout":
                    {
                        string epId = GetStr(root, "endpointId");
                        uint mask = GetUInt(root, "channelMask");
                        actionRes = await Task.Run(() => _config.SetSpeakerLayout(epId, mask));
                        break;
                    }
                case "setEndpointTone":
                    {
                        string epId = GetStr(root, "endpointId");
                        string band = GetStr(root, "band");
                        float levelDb = GetOptFiniteFloat(root, "levelDb") ?? 0f;
                        actionRes = await Task.Run(() => _config.SetEndpointTone(epId, band, levelDb));
                        break;
                    }
                case "setStartupEnabled":
                    {
                        bool enabled = GetOptBool(root, "enabled") ?? false;
                        bool? trayOnly = GetOptBool(root, "trayOnly");
                        actionRes = await Task.Run(() => StartupService.SetEnabled(enabled, trayOnly));
                        PushSettingsToWeb();
                        break;
                    }
                case "openSettingsFolder":
                    {
                        try
                        {
                            Directory.CreateDirectory(SettingsService.SettingsDirectory);
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                            {
                                FileName = SettingsService.SettingsDirectory,
                                UseShellExecute = true
                            });
                            actionRes = (true, "Opened settings folder.");
                        }
                        catch (Exception ex) { actionRes = (false, ex.Message); }
                        break;
                    }
                case "openFileLocation":
                    {
                        try
                        {
                            string path = GetStr(root, "path");
                            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                            {
                                actionRes = (false, "Executable path not found on disk.");
                            }
                            else
                            {
                                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                                {
                                    FileName = "explorer.exe",
                                    Arguments = $"/select,\"{path}\"",
                                    UseShellExecute = true
                                });
                                actionRes = (true, "Opened file location.");
                            }
                        }
                        catch (Exception ex) { actionRes = (false, ex.Message); }
                        break;
                    }
                case "openDiagLog":
                    {
                        try
                        {
                            if (!File.Exists(AppLog.LogFilePath))
                            {
                                actionRes = (false, "No diagnostic log file yet (enable Diagnostic Logging and wait for events).");
                            }
                            else
                            {
                                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                                {
                                    FileName = AppLog.LogFilePath,
                                    UseShellExecute = true
                                });
                                actionRes = (true, "Opened diagnostic log.");
                            }
                        }
                        catch (Exception ex) { actionRes = (false, ex.Message); }
                        break;
                    }
                case "resetSettings":
                    {
                        bool keepPlugins = GetOptBool(root, "keepPlugins") ?? true;
                        SettingsService.Update(s =>
                        {
                            var savedNodes = keepPlugins ? s.PluginNodes.ToList() : new List<PluginNodeConfig>();
                            var savedPaths = keepPlugins ? s.VstSearchPaths.ToList() : new List<string>
                            {
                                @"C:\Program Files\Common Files\VST3",
                                @"C:\Program Files\VSTPlugins",
                                @"C:\Program Files\Steinberg\VSTPlugins"
                            };
                            bool savedPlugEn = keepPlugins && s.PluginSupportEnabled;
                            var def = new AppSettings();
                            s.HideSelf = def.HideSelf; s.HideSystemSounds = def.HideSystemSounds;
                            s.GroupByApp = def.GroupByApp; s.GroupDevices = def.GroupDevices; s.GroupApps = def.GroupApps;
                            s.AutoAlign = def.AutoAlign;
                            s.ShowOffline = def.ShowOffline; s.ShowLegacyMap = def.ShowLegacyMap;
                            s.ShowAsio = def.ShowAsio; s.ShowKs = def.ShowKs;
                            s.ShowLoadedApiLinks = def.ShowLoadedApiLinks; s.ShowRouterBridges = def.ShowRouterBridges;
                            s.FlowFilter = def.FlowFilter; s.PollIntervalMs = def.PollIntervalMs;
                            s.ActiveTab = def.ActiveTab; s.InspectorWidth = def.InspectorWidth;
                            s.MapZoom = null; s.MapPanX = null; s.MapPanY = null;
                            s.AppFilter = def.AppFilter; s.ApiFilter = def.ApiFilter; s.EpFilter = def.EpFilter;
                            s.Stage3Filter = def.Stage3Filter; s.Stage4Filter = def.Stage4Filter;
                            s.Stage5Filter = def.Stage5Filter; s.Stage6Filter = def.Stage6Filter;
                            s.LegacyHideUnmapped = def.LegacyHideUnmapped;
                            s.ExpandedAsioIds.Clear();
                            s.AutoCheckUpdates = def.AutoCheckUpdates; s.Theme = def.Theme;
                            s.CloseToTray = def.CloseToTray; s.AutoStartTrayOnly = def.AutoStartTrayOnly;
                            s.ConfirmBeforeDelete = def.ConfirmBeforeDelete; s.CompactNodeCards = def.CompactNodeCards;
                            s.AutoFitOnFirstLoad = def.AutoFitOnFirstLoad; s.ShowEdgeAnimations = def.ShowEdgeAnimations;
                            s.SmoothZoom = def.SmoothZoom; s.ShowTooltips = def.ShowTooltips;
                            s.DiagnosticLogging = def.DiagnosticLogging;
                            s.PinnedNodeIds.Clear(); s.HiddenNodeIds.Clear(); s.NodeOrder.Clear();
                            s.PluginNodes = savedNodes; s.VstSearchPaths = savedPaths; s.PluginSupportEnabled = savedPlugEn;
                        });
                        ApplyWindowTheme();
                        PushSettingsToWeb();
                        actionRes = (true, keepPlugins ? "UI settings reset to defaults (VST plugins preserved)." : "All settings reset to defaults.");
                        break;
                    }
                case "playTestTone":
                    {
                        string epId = GetStr(root, "endpointId");
                        string ch = GetStr(root, "channel", "stereo");
                        float freq = GetOptFiniteFloat(root, "freqHz") ?? 440f;
                        int dur = GetInt(root, "durationMs");
                        if (dur <= 0) dur = 1500;
                        actionRes = await Task.Run(() => TestToneService.PlayTone(epId, ch, freq, dur));
                        break;
                    }
                case "restartAudioService":
                    {
                        string svc = GetStr(root, "serviceName");
                        actionRes = await Task.Run(() => _config.RestartAudioService(svc));
                        break;
                    }
                case "browseVstFolder":
                    {
                        string? picked = Dispatcher.Invoke(() =>
                        {
                            using var dlg = new System.Windows.Forms.FolderBrowserDialog
                            {
                                Description = "Select VST2 / VST3 Plugins Folder",
                                UseDescriptionForTitle = true
                            };
                            return dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK ? dlg.SelectedPath : null;
                        });
                        if (!string.IsNullOrWhiteSpace(picked))
                            actionRes = await Task.Run(() => VstPluginService.AddSearchPath(picked));
                        else
                            return;
                        break;
                    }
                case "openUrl":
                    {
                        string url = GetStr(root, "url");
                        if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                        {
                            try
                            {
                                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                                {
                                    FileName = url,
                                    UseShellExecute = true
                                });
                            }
                            catch (Exception ex) { AppLog.Trace("MainWindow.OpenUrl", ex); }
                        }
                        return;
                    }
                case "checkForUpdate":
                    {
                        var uRes = await UpdateService.CheckForUpdateAsync();
                        string uJson = JsonSerializer.Serialize(new { type = "updateInfo", data = uRes }, _jsonOptions);
                        if (_webReady && WebView.CoreWebView2 != null)
                            WebView.CoreWebView2.PostWebMessageAsJson(uJson);
                        return;
                    }
                case "installUpdate":
                    {
                        string assetUrl = GetStr(root, "assetUrl");
                        var inst = await UpdateService.DownloadAndLaunchUpdaterAsync(assetUrl);
                        string iJson = JsonSerializer.Serialize(new { type = "actionResult", ok = inst.ok, message = inst.message }, _jsonOptions);
                        if (_webReady && WebView.CoreWebView2 != null)
                            WebView.CoreWebView2.PostWebMessageAsJson(iJson);
                        if (inst.ok)
                        {
                            await Task.Delay(500);
                            Dispatcher.Invoke(() =>
                            {
                                VstAudioEngine.Instance.StopAll();
                                VoicemeeterClient.Instance.Dispose();
                                Application.Current.Shutdown(0);
                            });
                        }
                        return;
                    }
                case "exportSettings":
                    {
                        string? dest = Dispatcher.Invoke(() =>
                        {
                            var dlg = new SaveFileDialog
                            {
                                Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*",
                                FileName = $"audioroutemap-settings-{DateTime.Now:yyyyMMdd-HHmmss}.json"
                            };
                            return dlg.ShowDialog() == true ? dlg.FileName : null;
                        });
                        if (!string.IsNullOrWhiteSpace(dest))
                            actionRes = SettingsService.ExportToFile(dest);
                        else
                            return;
                        break;
                    }
                case "importSettings":
                    {
                        string? src = Dispatcher.Invoke(() =>
                        {
                            var dlg = new Microsoft.Win32.OpenFileDialog
                            {
                                Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*"
                            };
                            return dlg.ShowDialog() == true ? dlg.FileName : null;
                        });
                        if (!string.IsNullOrWhiteSpace(src))
                        {
                            var impRes = SettingsService.ImportFromFile(src);
                            actionRes = impRes;
                            if (impRes.ok)
                            {
                                ApplyWindowTheme();
                                if (Application.Current is App curAppImp) curAppImp.ApplyThemeToTrayMixer();
                                PushSettingsToWeb();
                            }
                        }
                        else return;
                        break;
                    }
                case "openSoundSettings":
                    {
                        try
                        {
                            string uri = GetStr(root, "uri", "ms-settings:sound");
                            if (!uri.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase)) uri = "ms-settings:sound";
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                            {
                                FileName = uri,
                                UseShellExecute = true
                            });
                            return;
                        }
                        catch (Exception ex) { actionRes = (false, ex.Message); }
                        break;
                    }
                case "saveSettings":
                    if (root.TryGetProperty("data", out var sd))
                    {
                        var saveRes = SettingsService.Update(s =>
                        {
                            if (GetOptBool(sd, "hideSelf") is bool b1) s.HideSelf = b1;
                            if (GetOptBool(sd, "hideSystemSounds") is bool b2) s.HideSystemSounds = b2;
                            if (GetOptBool(sd, "groupByApp") is bool b3) s.GroupByApp = b3;
                            if (GetOptBool(sd, "groupDevices") is bool b4) s.GroupDevices = b4;
                            if (GetOptBool(sd, "groupApps") is bool b5) s.GroupApps = b5;
                            if (GetOptBool(sd, "autoAlign") is bool bAa) s.AutoAlign = bAa;
                            if (GetOptBool(sd, "showOffline") is bool b6) s.ShowOffline = b6;
                            if (GetOptBool(sd, "showLegacyMap") is bool b7) s.ShowLegacyMap = b7;
                            if (GetOptBool(sd, "showAsio") is bool b8) s.ShowAsio = b8;
                            if (GetOptBool(sd, "showKs") is bool b9) s.ShowKs = b9;
                            if (GetOptBool(sd, "showLoadedApiLinks") is bool b10) s.ShowLoadedApiLinks = b10;
                            if (GetOptBool(sd, "showRouterBridges") is bool b11) s.ShowRouterBridges = b11;
                            if (GetOptBool(sd, "autoCheckUpdates") is bool b12) s.AutoCheckUpdates = b12;
                            if (GetOptBool(sd, "closeToTray") is bool b13) s.CloseToTray = b13;
                            if (GetOptBool(sd, "autoStartTrayOnly") is bool b14) s.AutoStartTrayOnly = b14;
                            if (GetOptBool(sd, "confirmBeforeDelete") is bool b15) s.ConfirmBeforeDelete = b15;
                            if (GetOptBool(sd, "compactNodeCards") is bool b16) s.CompactNodeCards = b16;
                            if (GetOptBool(sd, "autoFitOnFirstLoad") is bool b17) s.AutoFitOnFirstLoad = b17;
                            if (GetOptBool(sd, "showEdgeAnimations") is bool b18) s.ShowEdgeAnimations = b18;
                            if (GetOptBool(sd, "smoothZoom") is bool b19) s.SmoothZoom = b19;
                            if (GetOptBool(sd, "showTooltips") is bool b20) s.ShowTooltips = b20;
                            if (GetOptBool(sd, "diagnosticLogging") is bool b21) { s.DiagnosticLogging = b21; AppLog.Enabled = b21; }
                            if (sd.TryGetProperty("theme", out var thEl) && thEl.ValueKind == JsonValueKind.String)
                            {
                                string th = (thEl.GetString() ?? "dark").ToLowerInvariant();
                                if (th is "dark" or "light" or "system") s.Theme = th;
                            }
                            if (sd.TryGetProperty("activeTab", out var tabEl) && tabEl.ValueKind == JsonValueKind.String)
                            {
                                string tab = (tabEl.GetString() ?? "map").ToLowerInvariant();
                                if (tab is "map" or "endpoints" or "apos" or "legacy" or "drivers") s.ActiveTab = tab;
                            }
                            if (sd.TryGetProperty("inspectorWidth", out var iwEl) && iwEl.TryGetInt32(out int iw))
                                s.InspectorWidth = Math.Clamp(iw, 320, 640);
                            if (sd.TryGetProperty("mapZoom", out var mzEl) && mzEl.ValueKind == JsonValueKind.Number && double.IsFinite(mzEl.GetDouble()))
                                s.MapZoom = Math.Clamp(mzEl.GetDouble(), 0.2, 2.5);
                            if (sd.TryGetProperty("mapPanX", out var mxEl) && mxEl.ValueKind == JsonValueKind.Number && double.IsFinite(mxEl.GetDouble()))
                                s.MapPanX = Math.Round(mxEl.GetDouble());
                            if (sd.TryGetProperty("mapPanY", out var myEl) && myEl.ValueKind == JsonValueKind.Number && double.IsFinite(myEl.GetDouble()))
                                s.MapPanY = Math.Round(myEl.GetDouble());
                            if (sd.TryGetProperty("flowFilter", out var v) && v.ValueKind == JsonValueKind.String) s.FlowFilter = v.GetString() ?? "all";
                            if (sd.TryGetProperty("pollIntervalMs", out v) && v.TryGetInt32(out int ms))
                            {
                                s.PollIntervalMs = Math.Clamp(ms, 500, 10000);
                                _pollTimer.Interval = TimeSpan.FromMilliseconds(s.PollIntervalMs);
                            }
                            if (sd.TryGetProperty("pinnedNodeIds", out var pnArr) && pnArr.ValueKind == JsonValueKind.Array)
                                s.PinnedNodeIds = pnArr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? "").Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(300).ToList();
                            if (sd.TryGetProperty("hiddenNodeIds", out var hnArr) && hnArr.ValueKind == JsonValueKind.Array)
                                s.HiddenNodeIds = hnArr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? "").Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(300).ToList();
                            if (sd.TryGetProperty("expandedAsioIds", out var eaArr) && eaArr.ValueKind == JsonValueKind.Array)
                                s.ExpandedAsioIds = eaArr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? "").Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(200).ToList();
                            if (sd.TryGetProperty("appFilter", out var afEl) && afEl.ValueKind == JsonValueKind.String) s.AppFilter = afEl.GetString() ?? "all";
                            if (sd.TryGetProperty("apiFilter", out var apfEl) && apfEl.ValueKind == JsonValueKind.String) s.ApiFilter = apfEl.GetString() ?? "all";
                            if (sd.TryGetProperty("epFilter", out var epfEl) && epfEl.ValueKind == JsonValueKind.String) s.EpFilter = epfEl.GetString() ?? "all";
                            if (sd.TryGetProperty("stage3Filter", out var s3El) && s3El.ValueKind == JsonValueKind.String) s.Stage3Filter = s3El.GetString() ?? "all";
                            if (sd.TryGetProperty("stage4Filter", out var s4El) && s4El.ValueKind == JsonValueKind.String) s.Stage4Filter = s4El.GetString() ?? "all";
                            if (sd.TryGetProperty("stage5Filter", out var s5El) && s5El.ValueKind == JsonValueKind.String) s.Stage5Filter = s5El.GetString() ?? "all";
                            if (sd.TryGetProperty("stage6Filter", out var s6El) && s6El.ValueKind == JsonValueKind.String) s.Stage6Filter = s6El.GetString() ?? "all";
                            if (GetOptBool(sd, "legacyHideUnmapped") is bool bLhu) s.LegacyHideUnmapped = bLhu;
                            if (sd.TryGetProperty("nodeOrder", out var noObj) && noObj.ValueKind == JsonValueKind.Object)
                            {
                                var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                                foreach (var prop in noObj.EnumerateObject())
                                {
                                    if (prop.Value.TryGetInt32(out int ord) && map.Count < 500)
                                        map[prop.Name] = ord;
                                }
                                s.NodeOrder = map;
                            }
                        });
                        ApplyWindowTheme();
                        if (Application.Current is App curApp) curApp.ApplyThemeToTrayMixer();
                        if (!saveRes.ok && _webReady && WebView.CoreWebView2 != null)
                        {
                            string failJson = JsonSerializer.Serialize(new { type = "actionResult", ok = false, message = $"Could not save settings: {saveRes.error}" }, _jsonOptions);
                            WebView.CoreWebView2.PostWebMessageAsJson(failJson);
                        }
                    }
                    return;
            }

            if (actionRes.HasValue)
            {
                string resJson = JsonSerializer.Serialize(new
                {
                    type = "actionResult",
                    ok = actionRes.Value.ok,
                    message = actionRes.Value.msg
                }, _jsonOptions);
                if (_webReady && WebView.CoreWebView2 != null)
                    WebView.CoreWebView2.PostWebMessageAsJson(resJson);
                if (cmd != "restartAsAdmin" && (actionRes.Value.ok || cmd is "startPluginEngine" or "stopPluginEngine" or "startAllPluginEngines" or "stopAllPluginEngines" or "openPluginEditor"))
                {
                    bool needsFull = cmd is "setEndpointFormat" or "resetEndpointFormat" or "setExclusiveMode" or "prepareExclusiveBypass" or "setSysFxEnabled" or "setRawEndpointMode" or "setDefaultEndpoint" or "setProcessingPeriod" or "setEndpointEnabled" or "setDriverConfig" or "setSystemAudio" or "setDriverPowerIdle" or "bulkConfigureEndpoints" or "bypassAllMicEffects" or "bypassAllActiveMics" or "setMicAgc" or "setMicLoudness" or "setMicListen" or "setKsSubunitVolume" or "setKsSubunitMute" or "setPluginSupport" or "scanVstPlugins" or "addVstSearchPath" or "removeVstSearchPath" or "addPluginNode" or "updatePluginNode" or "removePluginNode" or "startPluginEngine" or "stopPluginEngine" or "startAllPluginEngines" or "stopAllPluginEngines" or "openPluginEditor" or "setStartupEnabled" or "restartAudioService" or "browseVstFolder";
                    bool clearCache = cmd is "reprobeAsio" or "setEndpointFormat" or "resetEndpointFormat" or "setExclusiveMode" or "prepareExclusiveBypass" or "setSysFxEnabled" or "setRawEndpointMode" or "bulkConfigureEndpoints" or "bypassAllMicEffects" or "bypassAllActiveMics" or "setMicAgc" or "setMicLoudness" or "setMicListen";
                    await RefreshAndPushAsync(full: needsFull, clearCaches: clearCache);
                }
            }
        }
        catch (Exception ex)
        {
            string errJson = JsonSerializer.Serialize(new { type = "actionResult", ok = false, message = ex.Message }, _jsonOptions);
            WebView.CoreWebView2?.PostWebMessageAsJson(errJson);
        }
    }

    private async Task RefreshAndPushAsync(bool full = true, bool clearCaches = false)
    {
        if (!_webReady) return;
        if (_isCollecting)
        {
            _refreshPending = true;
            _pendingFull |= full;
            _pendingClearCaches |= clearCaches;
            return;
        }

        _isCollecting = true;
        bool nextFull = full;
        bool nextClear = clearCaches;
        try
        {
            while (_webReady)
            {
                bool runFull = nextFull;
                bool runClear = nextClear;
                _refreshPending = false;
                _pendingFull = false;
                _pendingClearCaches = false;

                var msgJson = await Task.Run(() =>
                {
                    if (runClear && !runFull)
                        _coordinator.ClearCaches();
                    var snap = runFull
                        ? _coordinator.CollectFullSnapshot(clearCaches: runClear)
                        : _coordinator.CollectFastSnapshot();
                    return JsonSerializer.Serialize(new { type = "snapshot", data = snap }, _jsonOptions);
                });

                if (!_webReady) break;
                _latestSnapshotJson = msgJson;
                WebView.CoreWebView2?.PostWebMessageAsJson(msgJson);

                if (!_refreshPending) break;
                nextFull = _pendingFull;
                nextClear = _pendingClearCaches;
            }
        }
        catch (Exception ex)
        {
            if (_webReady && WebView.CoreWebView2 != null)
            {
                string errJson = JsonSerializer.Serialize(new { type = "error", message = ex.Message }, _jsonOptions);
                WebView.CoreWebView2.PostWebMessageAsJson(errJson);
            }
        }
        finally
        {
            _isCollecting = false;
        }
    }

    private async void ExportSnapshotJson()
    {
        string? rawJson = _latestSnapshotJson;
        if (string.IsNullOrEmpty(rawJson)) return;
        var dlg = new SaveFileDialog
        {
            Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*",
            FileName = $"audio-route-snapshot-{DateTime.Now:yyyyMMdd-HHmmss}.json"
        };
        if (dlg.ShowDialog() == true)
        {
            string targetPath = dlg.FileName;
            await Task.Run(() =>
            {
                using var doc = JsonDocument.Parse(rawJson);
                var dataEl = doc.RootElement.TryGetProperty("data", out var d) ? d : doc.RootElement;
                string pretty = JsonSerializer.Serialize(dataEl, new JsonSerializerOptions
                {
                    WriteIndented = true
                });
                File.WriteAllText(targetPath, pretty);
            });
        }
    }

    private static string GetStr(JsonElement root, string prop, string fallback = "") =>
        root.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.String ? (p.GetString() ?? fallback) : fallback;

    private static int GetInt(JsonElement root, string prop) =>
        root.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out int v) ? v : 0;

    private static uint GetUInt(JsonElement root, string prop) =>
        root.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetUInt32(out uint v) ? v : 0;

    private static uint? GetOptUInt(JsonElement root, string prop) =>
        root.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetUInt32(out uint v) ? v : null;

    private static float? GetOptFiniteFloat(JsonElement root, string prop)
    {
        if (!root.TryGetProperty(prop, out var p) || p.ValueKind != JsonValueKind.Number) return null;
        double d = p.GetDouble();
        return double.IsFinite(d) ? (float)d : null;
    }

    private static bool? GetOptBool(JsonElement root, string prop)
    {
        if (!root.TryGetProperty(prop, out var p)) return null;
        return p.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null
        };
    }

    internal void PushSettingsToWeb()
    {
        if (!_webReady || WebView.CoreWebView2 == null) return;
        var st = StartupService.GetStartupState();
        string json = JsonSerializer.Serialize(new
        {
            type = "settings",
            data = SettingsService.Current,
            path = SettingsService.SettingsFilePath,
            logPath = AppLog.LogFilePath,
            startupEnabled = st.enabled,
            startupTrayOnly = st.trayOnly,
            appVersion = UpdateService.GetCurrentVersionString(),
            appFlavor = UpdateService.IsSelfContained() ? "Self-Contained" : "Framework-Dependent"
        }, _jsonOptions);
        WebView.CoreWebView2.PostWebMessageAsJson(json);
    }

    internal void RequestRefresh()
    {
        if (_webReady)
            _ = RefreshAndPushAsync(full: true, clearCaches: true);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _webReady = false;
        _pollTimer.Stop();
        _eventWatcher?.Dispose();
        _eventWatcher = null;
        _latestSnapshotJson = null;
        try
        {
            if (WebView?.CoreWebView2 != null)
                WebView.CoreWebView2.WebMessageReceived -= OnWebMessageReceived;
            WebView?.Dispose();
        }
        catch (Exception ex) { AppLog.Trace("MainWindow.OnClosed", ex); }
    }
}
