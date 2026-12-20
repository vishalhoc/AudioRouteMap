using System.Diagnostics;
using System.IO;
using AudioRouteMap.Models;

namespace AudioRouteMap.Services;

internal static class VstPluginService
{
    private static readonly object _cacheLock = new();
    private static List<VstPluginInfo>? _cachedPlugins;
    private static string _cachedPathsSig = "";

    public static readonly VstPluginInfo[] BuiltinProcessors =
    {
        new() { Id = "builtin:Gain", Name = "Gain / Trim", Format = "Builtin", Category = "Utility", Vendor = "AudioRouteMap DSP", Version = "1.0" },
        new() { Id = "builtin:EQ", Name = "3-Band EQ", Format = "Builtin", Category = "EQ", Vendor = "AudioRouteMap DSP", Version = "1.0" },
        new() { Id = "builtin:Compressor", Name = "Compressor", Format = "Builtin", Category = "Dynamics", Vendor = "AudioRouteMap DSP", Version = "1.0" },
        new() { Id = "builtin:Limiter", Name = "Brickwall Limiter", Format = "Builtin", Category = "Dynamics", Vendor = "AudioRouteMap DSP", Version = "1.0" },
        new() { Id = "builtin:Gate", Name = "Noise Gate", Format = "Builtin", Category = "Dynamics", Vendor = "AudioRouteMap DSP", Version = "1.0" },
        new() { Id = "builtin:StereoWidth", Name = "Stereo Width", Format = "Builtin", Category = "Spatial", Vendor = "AudioRouteMap DSP", Version = "1.0" }
    };

    public static PluginSnapshotInfo BuildSnapshot(bool forceScan = false)
    {
        var s = SettingsService.Current;
        if (!s.PluginSupportEnabled)
        {
            return new PluginSnapshotInfo
            {
                Enabled = false,
                SearchPaths = s.VstSearchPaths.ToList(),
                DiscoveredPlugins = new List<VstPluginInfo>(),
                Nodes = new List<PluginNodeConfig>()
            };
        }

        var discovered = ScanPlugins(forceScan);
        var nodes = s.PluginNodes.ToList();
        var runtimeStates = VstAudioEngine.Instance.GetAllRuntimeStates(nodes);
        return new PluginSnapshotInfo
        {
            Enabled = true,
            RunningEngineCount = runtimeStates.Values.Count(r => r.IsRunning),
            SearchPaths = s.VstSearchPaths.ToList(),
            DiscoveredPlugins = discovered,
            Nodes = nodes,
            RuntimeStates = runtimeStates
        };
    }

    public static List<VstPluginInfo> ScanPlugins(bool force = false)
    {
        var paths = SettingsService.Current.VstSearchPaths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        string sig = string.Join("|", paths);

        lock (_cacheLock)
        {
            if (!force && _cachedPlugins != null && _cachedPathsSig == sig)
                return _cachedPlugins;

            var found = new List<VstPluginInfo>();
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var root in paths)
            {
                if (!Directory.Exists(root)) continue;
                try
                {
                    ScanDirectory(root, found, seenPaths, depth: 0);
                }
                catch { }
            }

            _cachedPlugins = found
                .OrderBy(p => p.Format)
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            _cachedPathsSig = sig;
            return _cachedPlugins;
        }
    }

    private static void ScanDirectory(string dir, List<VstPluginInfo> found, HashSet<string> seen, int depth)
    {
        if (depth > 4 || found.Count >= 250) return;

        // Check .vst3 bundle directories (e.g. Plugin.vst3/Contents/x86_64-win/Plugin.vst3)
        IEnumerable<string> subDirs;
        try { subDirs = Directory.EnumerateDirectories(dir); }
        catch { return; }

        foreach (var sub in subDirs)
        {
            string name = Path.GetFileName(sub);
            if (name.EndsWith(".vst3", StringComparison.OrdinalIgnoreCase))
            {
                string binPath = ResolveVst3BundleBinary(sub) ?? sub;
                if (seen.Add(sub))
                    found.Add(CreatePluginEntry(binPath, Path.GetFileNameWithoutExtension(name), "VST3"));
            }
            else
            {
                ScanDirectory(sub, found, seen, depth + 1);
            }
        }

        // Check loose .vst3 and .dll VST2 files
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(dir); }
        catch { return; }

        foreach (var file in files)
        {
            if (found.Count >= 250) break;
            string ext = Path.GetExtension(file);
            if (ext.Equals(".vst3", StringComparison.OrdinalIgnoreCase))
            {
                if (seen.Add(file))
                    found.Add(CreatePluginEntry(file, Path.GetFileNameWithoutExtension(file), "VST3"));
            }
            else if (ext.Equals(".dll", StringComparison.OrdinalIgnoreCase))
            {
                // Keep DLLs inside dedicated VST directories
                if (dir.Contains("VST", StringComparison.OrdinalIgnoreCase) && seen.Add(file))
                    found.Add(CreatePluginEntry(file, Path.GetFileNameWithoutExtension(file), "VST2"));
            }
        }
    }

    private static string? ResolveVst3BundleBinary(string bundleDir)
    {
        try
        {
            string winDir = Path.Combine(bundleDir, "Contents", "x86_64-win");
            if (Directory.Exists(winDir))
                return Directory.EnumerateFiles(winDir, "*.vst3").FirstOrDefault();
        }
        catch { }
        return null;
    }

    private static VstPluginInfo CreatePluginEntry(string path, string fallbackName, string format)
    {
        string vendor = "";
        string version = "";
        string desc = fallbackName;
        long sizeKb = 0;

        try
        {
            if (File.Exists(path))
            {
                sizeKb = new FileInfo(path).Length / 1024;
                var vi = FileVersionInfo.GetVersionInfo(path);
                if (!string.IsNullOrWhiteSpace(vi.CompanyName)) vendor = vi.CompanyName.Trim();
                if (!string.IsNullOrWhiteSpace(vi.FileVersion)) version = vi.FileVersion.Trim();
                if (!string.IsNullOrWhiteSpace(vi.ProductName)) desc = vi.ProductName.Trim();
            }
        }
        catch { }

        return new VstPluginInfo
        {
            Id = $"{format.ToLowerInvariant()}:{path}",
            Name = string.IsNullOrWhiteSpace(desc) ? fallbackName : desc,
            Format = format,
            Path = path,
            Vendor = vendor,
            Version = version,
            SizeKb = sizeKb,
            Category = format == "VST3" ? "VST3 Plugin" : "VST2 Plugin"
        };
    }

    public static (bool ok, string message) SetEnabled(bool enabled)
    {
        SettingsService.Update(s => s.PluginSupportEnabled = enabled);
        if (!enabled)
        {
            VstAudioEngine.Instance.StopAll();
            lock (_cacheLock) { _cachedPlugins = null; _cachedPathsSig = ""; }
            return (true, "Plugin & VST Playground disabled (all engines stopped, zero background overhead).");
        }
        var found = ScanPlugins(force: true);
        return (true, $"Plugin & VST Playground enabled. Found {found.Count} installed VST plugin(s).");
    }

    public static (bool ok, string message) AddSearchPath(string path)
    {
        string clean = (path ?? "").Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(clean))
            return (false, "Enter a valid folder path.");
        if (!Directory.Exists(clean))
            return (false, $"Folder does not exist: {clean}");

        SettingsService.Update(s =>
        {
            if (!s.VstSearchPaths.Contains(clean, StringComparer.OrdinalIgnoreCase))
                s.VstSearchPaths.Add(clean);
        });
        var found = ScanPlugins(force: true);
        return (true, $"Added VST folder. Total discovered: {found.Count} plugin(s).");
    }

    public static (bool ok, string message) RemoveSearchPath(string path)
    {
        SettingsService.Update(s => s.VstSearchPaths.RemoveAll(p => p.Equals(path, StringComparison.OrdinalIgnoreCase)));
        var found = ScanPlugins(force: true);
        return (true, $"Removed VST folder. Total discovered: {found.Count} plugin(s).");
    }

    public static (bool ok, string message, PluginNodeConfig? node) AddNode(string kind, string name, string pluginPath, string processorType, string inputId, string outputId)
    {
        if (!SettingsService.Current.PluginSupportEnabled)
            SettingsService.Update(s => s.PluginSupportEnabled = true);

        var node = new PluginNodeConfig
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Name = string.IsNullOrWhiteSpace(name) ? (string.IsNullOrWhiteSpace(processorType) ? "FX Plugin" : processorType) : name.Trim(),
            Kind = string.IsNullOrWhiteSpace(kind) ? "Builtin" : kind,
            PluginPath = pluginPath ?? "",
            ProcessorType = string.IsNullOrWhiteSpace(processorType) ? "Gain" : processorType,
            Enabled = true,
            Bypassed = false,
            GainDb = 0f,
            WetDry = 1.0f,
            ThresholdDb = -12f,
            Ratio = 4f,
            InputSourceId = inputId ?? "",
            OutputTargetId = outputId ?? ""
        };

        SettingsService.Update(s => s.PluginNodes.Add(node));
        return (true, $"Added plugin node '{node.Name}' to Routing Map.", node);
    }

    public static (bool ok, string message) UpdateNode(PluginNodeConfig patch)
    {
        if (string.IsNullOrWhiteSpace(patch.Id))
            return (false, "Invalid plugin node ID.");

        // Prevent direct self-loop
        string selfGraphId = $"plugin:{patch.Id}";
        if (string.Equals(patch.InputSourceId, selfGraphId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(patch.OutputTargetId, selfGraphId, StringComparison.OrdinalIgnoreCase))
            return (false, "Cannot connect a plugin node directly to itself.");

        bool found = false;
        bool wiringChanged = false;
        PluginNodeConfig? updatedCopy = null;
        SettingsService.Update(s =>
        {
            var existing = s.PluginNodes.FirstOrDefault(n => n.Id == patch.Id);
            if (existing == null) return;
            found = true;
            wiringChanged = !string.Equals(existing.InputSourceId, patch.InputSourceId ?? "", StringComparison.OrdinalIgnoreCase) ||
                            !string.Equals(existing.OutputTargetId, patch.OutputTargetId ?? "", StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(patch.Name)) existing.Name = patch.Name.Trim();
            existing.Enabled = patch.Enabled;
            existing.Bypassed = patch.Bypassed;
            existing.GainDb = Math.Clamp(patch.GainDb, -60f, 24f);
            existing.WetDry = Math.Clamp(patch.WetDry, 0f, 1f);
            existing.ThresholdDb = Math.Clamp(patch.ThresholdDb, -60f, 0f);
            existing.Ratio = Math.Clamp(patch.Ratio, 1f, 20f);
            existing.InputSourceId = patch.InputSourceId ?? "";
            existing.OutputTargetId = patch.OutputTargetId ?? "";
            updatedCopy = existing;
        });

        if (found && updatedCopy != null)
        {
            if (wiringChanged && VstAudioEngine.Instance.GetAllRuntimeStates(new[] { updatedCopy }).TryGetValue(updatedCopy.Id, out var rs) && rs.IsRunning)
            {
                var restart = VstAudioEngine.Instance.StartPipeline(updatedCopy.Id);
                return restart;
            }
            VstAudioEngine.Instance.NotifyNodeUpdated(updatedCopy);
            return (true, "Plugin node updated & saved.");
        }
        return (false, "Plugin node not found.");
    }

    public static (bool ok, string message) RemoveNode(string id)
    {
        VstAudioEngine.Instance.StopPipeline(id);
        bool removed = false;
        string selfGraphId = $"plugin:{id}";
        SettingsService.Update(s =>
        {
            removed = s.PluginNodes.RemoveAll(n => n.Id == id) > 0;
            // Clean up any other plugin nodes wired to the deleted node
            foreach (var other in s.PluginNodes)
            {
                if (string.Equals(other.InputSourceId, selfGraphId, StringComparison.OrdinalIgnoreCase))
                    other.InputSourceId = "";
                if (string.Equals(other.OutputTargetId, selfGraphId, StringComparison.OrdinalIgnoreCase))
                    other.OutputTargetId = "";
            }
        });
        return removed ? (true, "Plugin node removed from Routing Map.") : (false, "Plugin node not found.");
    }
}
