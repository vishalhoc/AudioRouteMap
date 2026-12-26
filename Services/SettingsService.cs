using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AudioRouteMap.Services;

public sealed class PluginNodeConfig
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "Builtin"; // Builtin | VST3 | VST2
    public string PluginPath { get; set; } = "";
    public string ProcessorType { get; set; } = "Gain"; // Gain | EQ | Compressor | Limiter | Gate | StereoWidth | Custom
    public bool Enabled { get; set; } = true;
    public bool Bypassed { get; set; }
    public float GainDb { get; set; }
    public float InputTrimDb { get; set; }
    public float Pan { get; set; } // -1.0 = full Left, 0.0 = center, +1.0 = full Right
    public float WetDry { get; set; } = 1.0f;
    public float ThresholdDb { get; set; } = -12f;
    public float Ratio { get; set; } = 4f;
    public bool SwapInputLR { get; set; }
    public bool SwapOutputLR { get; set; }
    public bool MonoSumInput { get; set; }
    public bool InvertPhaseL { get; set; }
    public bool InvertPhaseR { get; set; }
    public bool DcBlockEnabled { get; set; }
    public float StereoWidth { get; set; } = 1.0f; // 0 = mono, 1 = normal, 2 = ultra-wide
    public bool SoftClipEnabled { get; set; } = true;
    public float ClipCeilingDb { get; set; } = 0f; // -6..0 dBFS configurable ceiling
    public int PreferredBufferFrames { get; set; } // 0 = driver default, else 64..2048
    public string InputSourceId { get; set; } = "";  // e.g. ep:{id} | plugin:{id} | vm:{pid}:{bus} | asio:{name}:in:{ch}
    public string OutputTargetId { get; set; } = ""; // e.g. ep:{id} | plugin:{id} | vm:{pid}:{bus} | asio:{name}:out:{ch}
    public int InputChannelOffset { get; set; }      // 0-based channel offset
    public int OutputChannelOffset { get; set; }     // 0-based channel offset
    public int InputChannels { get; set; } = 2;      // Active input channel count (1..8)
    public int OutputChannels { get; set; } = 2;     // Active output channel count (1..8)
    public List<int> InputChannelMap { get; set; } = new();  // Explicit per-slot source channel indices
    public List<int> OutputChannelMap { get; set; } = new(); // Explicit per-slot output channel indices
    public string ChunkBase64 { get; set; } = "";    // Saved VST2 opaque chunk / param snapshot
    public bool AutoStartEngine { get; set; }
}

public sealed class AppSettings
{
    public bool HideSelf { get; set; } = true;
    public bool HideSystemSounds { get; set; } = true;
    public bool GroupByApp { get; set; } = true;
    public bool GroupDevices { get; set; } = true;
    public bool GroupApps { get; set; }
    public bool AutoAlign { get; set; } = true;
    public bool ShowOffline { get; set; }
    public bool ShowLegacyMap { get; set; } = true;
    public bool ShowAsio { get; set; } = true;
    public bool ShowKs { get; set; } = true;
    public bool ShowLoadedApiLinks { get; set; } = true;
    public bool ShowRouterBridges { get; set; }
    public string FlowFilter { get; set; } = "all";
    public int PollIntervalMs { get; set; } = 1500;
    public List<string> PinnedNodeIds { get; set; } = new();
    public List<string> HiddenNodeIds { get; set; } = new();
    public Dictionary<string, int> NodeOrder { get; set; } = new();
    public bool AutoCheckUpdates { get; set; } = true;

    // General, Appearance & Behavior settings
    public string Theme { get; set; } = "dark"; // dark | light | system
    public bool CloseToTray { get; set; } = true;
    public bool AutoStartTrayOnly { get; set; } = true;
    public bool ConfirmBeforeDelete { get; set; } = true;
    public bool CompactNodeCards { get; set; }
    public bool AutoFitOnFirstLoad { get; set; } = true;
    public bool ShowEdgeAnimations { get; set; } = true;
    public bool SmoothZoom { get; set; } = true;
    public bool ShowTooltips { get; set; } = true;
    public bool DiagnosticLogging { get; set; }

    // View, Layout & Window State Persistence
    public string ActiveTab { get; set; } = "map";
    public int InspectorWidth { get; set; } = 410;
    public double? MapZoom { get; set; }
    public double? MapPanX { get; set; }
    public double? MapPanY { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public bool WindowMaximized { get; set; }

    // Tray Mixer preferences
    public bool TrayActiveOnly { get; set; } = true;
    public bool TrayHideSelf { get; set; } = true;
    public bool TrayHideSystemSounds { get; set; } = true;
    public bool TrayOutCollapsed { get; set; }
    public bool TrayInCollapsed { get; set; }
    public bool TrayDevOutCollapsed { get; set; }
    public bool TrayDevInCollapsed { get; set; }
    public string TrayActiveTab { get; set; } = "apps"; // apps | devices
    public bool TrayShowDisabledDevices { get; set; } = true;
    public List<string> TrayCollapsedAppKeys { get; set; } = new();
    public List<string> TrayExpandedDeviceIds { get; set; } = new();

    // Per-stage Map Filters & Expanded Cards
    public string AppFilter { get; set; } = "all";
    public string ApiFilter { get; set; } = "all";
    public string EpFilter { get; set; } = "all";
    public string Stage3Filter { get; set; } = "all";
    public string Stage4Filter { get; set; } = "all";
    public string Stage5Filter { get; set; } = "all";
    public string Stage6Filter { get; set; } = "all";
    public bool LegacyHideUnmapped { get; set; }
    public List<string> ExpandedAsioIds { get; set; } = new();

    // Phase 2: Plugin & VST Playground (opt-in, default OFF for zero overhead)
    public bool PluginSupportEnabled { get; set; }
    public List<string> VstSearchPaths { get; set; } = new()
    {
        @"C:\Program Files\Common Files\VST3",
        @"C:\Program Files\VSTPlugins",
        @"C:\Program Files\Steinberg\VSTPlugins"
    };
    public List<PluginNodeConfig> PluginNodes { get; set; } = new();
}

internal static class SettingsService
{
    private static readonly object _lock = new();
    private static readonly JsonSerializerOptions _jsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string SettingsDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        "AudioRouteMap");

    public static string SettingsFilePath { get; } = Path.Combine(SettingsDirectory, "settings.json");

    public static string SettingsBackupPath { get; } = SettingsFilePath + ".bak";
    public static string SettingsCorruptPath { get; } = SettingsFilePath + ".corrupt";

    public static AppSettings Current { get; private set; } = Load();

    public static AppSettings Load()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(SettingsFilePath))
                {
                    string raw = File.ReadAllText(SettingsFilePath);
                    var loaded = JsonSerializer.Deserialize<AppSettings>(raw, _jsonOpts);
                    if (loaded != null)
                    {
                        Current = Normalize(loaded);
                        AppLog.Enabled = Current.DiagnosticLogging;
                        return Current;
                    }
                }
            }
            catch (IOException)
            {
                // Transient lock (e.g. OneDrive sync): NEVER overwrite existing settings.json!
                return Current ?? new AppSettings();
            }
            catch (Exception ex)
            {
                // Preserve corrupt file for recovery and try last-known-good .bak
                try
                {
                    if (File.Exists(SettingsFilePath))
                        File.Copy(SettingsFilePath, SettingsCorruptPath, overwrite: true);
                }
                catch (Exception bakEx) { AppLog.Trace("Settings.BackupCorrupt", bakEx); }
                AppLog.Trace("Settings.Load", ex);

                try
                {
                    if (File.Exists(SettingsBackupPath))
                    {
                        string bakRaw = File.ReadAllText(SettingsBackupPath);
                        var recovered = JsonSerializer.Deserialize<AppSettings>(bakRaw, _jsonOpts);
                        if (recovered != null)
                        {
                            Current = Normalize(recovered);
                            AppLog.Enabled = Current.DiagnosticLogging;
                            return Current;
                        }
                    }
                }
                catch (Exception recEx) { AppLog.Trace("Settings.RecoverBak", recEx); }

                Current = new AppSettings();
                return Current;
            }

            Current = new AppSettings();
            Save(Current);
            return Current;
        }
    }

    private static AppSettings Normalize(AppSettings s)
    {
        s.PinnedNodeIds ??= new();
        s.HiddenNodeIds ??= new();
        s.NodeOrder ??= new();
        s.VstSearchPaths ??= new();
        s.PluginNodes ??= new();
        s.TrayCollapsedAppKeys ??= new();
        s.TrayExpandedDeviceIds ??= new();
        s.ExpandedAsioIds ??= new();
        s.TrayActiveTab = (s.TrayActiveTab ?? "apps").ToLowerInvariant() == "devices" ? "devices" : "apps";
        s.AppFilter = string.IsNullOrWhiteSpace(s.AppFilter) ? "all" : s.AppFilter;
        s.ApiFilter = string.IsNullOrWhiteSpace(s.ApiFilter) ? "all" : s.ApiFilter;
        s.EpFilter = string.IsNullOrWhiteSpace(s.EpFilter) ? "all" : s.EpFilter;
        s.Stage3Filter = string.IsNullOrWhiteSpace(s.Stage3Filter) ? "all" : s.Stage3Filter;
        s.Stage4Filter = string.IsNullOrWhiteSpace(s.Stage4Filter) ? "all" : s.Stage4Filter;
        s.Stage5Filter = string.IsNullOrWhiteSpace(s.Stage5Filter) ? "all" : s.Stage5Filter;
        s.Stage6Filter = string.IsNullOrWhiteSpace(s.Stage6Filter) ? "all" : s.Stage6Filter;
        string th = (s.Theme ?? "dark").ToLowerInvariant();
        s.Theme = th is "light" or "system" ? th : "dark";
        string tab = (s.ActiveTab ?? "map").ToLowerInvariant();
        s.ActiveTab = tab is "map" or "endpoints" or "apos" or "legacy" or "drivers" ? tab : "map";
        s.FlowFilter = string.IsNullOrWhiteSpace(s.FlowFilter) ? "all" : s.FlowFilter;
        s.PollIntervalMs = Math.Clamp(s.PollIntervalMs <= 0 ? 1500 : s.PollIntervalMs, 500, 10000);
        s.InspectorWidth = Math.Clamp(s.InspectorWidth <= 0 ? 410 : s.InspectorWidth, 320, 640);
        if (s.MapZoom.HasValue && (!double.IsFinite(s.MapZoom.Value) || s.MapZoom.Value < 0.15 || s.MapZoom.Value > 3.0))
            s.MapZoom = null;
        if (s.MapPanX.HasValue && !double.IsFinite(s.MapPanX.Value)) s.MapPanX = null;
        if (s.MapPanY.HasValue && !double.IsFinite(s.MapPanY.Value)) s.MapPanY = null;
        return s;
    }

    public static (bool ok, string path, string? error) Save(AppSettings? settings = null)
    {
        lock (_lock)
        {
            string tmpPath = SettingsFilePath + ".tmp";
            try
            {
                var target = Normalize(settings ?? Current);
                Current = target;
                AppLog.Enabled = target.DiagnosticLogging;
                Directory.CreateDirectory(SettingsDirectory);
                string json = JsonSerializer.Serialize(target, _jsonOpts);
                byte[] bytes = System.Text.Encoding.UTF8.GetBytes(json);

                // Write completely to temp file and flush to disk before replacing target
                using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(flushToDisk: true);
                }

                if (File.Exists(SettingsFilePath))
                {
                    try
                    {
                        File.Replace(tmpPath, SettingsFilePath, SettingsBackupPath, ignoreMetadataErrors: true);
                    }
                    catch (IOException)
                    {
                        // OneDrive / cloud sync folders occasionally reject File.Replace; fall back safely
                        File.Copy(SettingsFilePath, SettingsBackupPath, overwrite: true);
                        File.Move(tmpPath, SettingsFilePath, overwrite: true);
                    }
                }
                else
                {
                    File.Move(tmpPath, SettingsFilePath, overwrite: true);
                }
                return (true, SettingsFilePath, null);
            }
            catch (Exception ex)
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                AppLog.Trace("Settings.Save", ex);
                return (false, SettingsFilePath, ex.Message);
            }
        }
    }

    public static (bool ok, string message) ExportToFile(string destPath)
    {
        lock (_lock)
        {
            try
            {
                string json = JsonSerializer.Serialize(Current, _jsonOpts);
                File.WriteAllText(destPath, json);
                return (true, $"Exported settings to {Path.GetFileName(destPath)}.");
            }
            catch (Exception ex)
            {
                AppLog.Trace("Settings.Export", ex);
                return (false, $"Export failed: {ex.Message}");
            }
        }
    }

    public static (bool ok, string message) ImportFromFile(string srcPath)
    {
        lock (_lock)
        {
            try
            {
                string raw = File.ReadAllText(srcPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(raw, _jsonOpts);
                if (loaded == null) return (false, "Settings file is empty or invalid.");
                var res = Save(loaded);
                return res.ok
                    ? (true, $"Imported settings from {Path.GetFileName(srcPath)}.")
                    : (false, $"Import could not be saved: {res.error}");
            }
            catch (Exception ex)
            {
                AppLog.Trace("Settings.Import", ex);
                return (false, $"Import failed: {ex.Message}");
            }
        }
    }

    public static (bool ok, string? error) Update(Action<AppSettings> mutate)
    {
        lock (_lock)
        {
            mutate(Current);
            var res = Save(Current);
            return (res.ok, res.error);
        }
    }
}
