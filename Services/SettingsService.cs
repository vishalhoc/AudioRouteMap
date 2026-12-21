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
    public float WetDry { get; set; } = 1.0f;
    public float ThresholdDb { get; set; } = -12f;
    public float Ratio { get; set; } = 4f;
    public string InputSourceId { get; set; } = "";  // e.g. ep:{id} | plugin:{id} | vm:{pid}:{bus}
    public string OutputTargetId { get; set; } = ""; // e.g. ep:{id} | plugin:{id} | vm:{pid}:{bus}
    public string ChunkBase64 { get; set; } = "";    // Saved VST2 opaque chunk / param snapshot
    public bool AutoStartEngine { get; set; }
    public Dictionary<string, float> Parameters { get; set; } = new();
}

public sealed class AppSettings
{
    public bool HideSelf { get; set; } = true;
    public bool HideSystemSounds { get; set; } = true;
    public bool GroupByApp { get; set; } = true;
    public bool GroupDevices { get; set; } = true;
    public bool GroupApps { get; set; }
    public bool ShowOffline { get; set; }
    public bool ShowLegacyMap { get; set; } = true;
    public bool ShowAsio { get; set; } = true;
    public bool ShowKs { get; set; } = true;
    public bool ShowLoadedApiLinks { get; set; } = true;
    public bool ShowRouterBridges { get; set; }
    public string FlowFilter { get; set; } = "all";
    public int PollIntervalMs { get; set; } = 1500;

    // Tray Mixer preferences
    public bool TrayActiveOnly { get; set; } = true;
    public bool TrayHideSelf { get; set; } = true;
    public bool TrayHideSystemSounds { get; set; } = true;
    public bool TrayOutCollapsed { get; set; }
    public bool TrayInCollapsed { get; set; }
    public bool TrayDevOutCollapsed { get; set; }
    public bool TrayDevInCollapsed { get; set; }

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
                        Current = loaded;
                        return Current;
                    }
                }
            }
            catch (IOException)
            {
                // Transient lock (e.g. OneDrive sync): NEVER overwrite existing settings.json!
                return Current ?? new AppSettings();
            }
            catch
            {
                // Preserve corrupt file for recovery instead of silently wiping it
                try
                {
                    if (File.Exists(SettingsFilePath))
                        File.Copy(SettingsFilePath, SettingsFilePath + ".bak", overwrite: true);
                }
                catch { }
                Current = new AppSettings();
                return Current;
            }

            Current = new AppSettings();
            Save(Current);
            return Current;
        }
    }

    public static (bool ok, string path) Save(AppSettings? settings = null)
    {
        lock (_lock)
        {
            try
            {
                var target = settings ?? Current;
                Current = target;
                Directory.CreateDirectory(SettingsDirectory);
                string json = JsonSerializer.Serialize(target, _jsonOpts);
                File.WriteAllText(SettingsFilePath, json);
                return (true, SettingsFilePath);
            }
            catch
            {
                return (false, SettingsFilePath);
            }
        }
    }

    public static void Update(Action<AppSettings> mutate)
    {
        lock (_lock)
        {
            mutate(Current);
            Save(Current);
        }
    }
}
