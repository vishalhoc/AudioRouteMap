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
            RuntimeStates = runtimeStates,
            BusyEndpointIds = VstAudioEngine.GetKnownBusyEndpoints().ToList()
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
                catch (Exception ex) { AppLog.Trace("VstPluginService#1", ex); }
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
        catch (Exception ex) { AppLog.Trace("VstPluginService#2", ex); }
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
        catch (Exception ex) { AppLog.Trace("VstPluginService#3", ex); }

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
            string oldIn = existing.InputSourceId ?? "";
            string oldOut = existing.OutputTargetId ?? "";
            string newIn = patch.InputSourceId ?? "";
            string newOut = patch.OutputTargetId ?? "";
            static bool SameIntList(List<int>? a, List<int>? b)
            {
                int na = a?.Count ?? 0;
                int nb = b?.Count ?? 0;
                if (na != nb) return false;
                for (int i = 0; i < na; i++)
                    if (a![i] != b![i]) return false;
                return true;
            }
            int newInCh = Math.Clamp(patch.InputChannels > 0 ? patch.InputChannels : 2, 1, 8);
            int newOutCh = Math.Clamp(patch.OutputChannels > 0 ? patch.OutputChannels : 2, 1, 8);
            int newBuf = patch.PreferredBufferFrames > 0 ? Math.Clamp(patch.PreferredBufferFrames, 32, 4096) : 0;
            wiringChanged = !string.Equals(oldIn, newIn, StringComparison.OrdinalIgnoreCase) ||
                            !string.Equals(oldOut, newOut, StringComparison.OrdinalIgnoreCase) ||
                            existing.InputChannelOffset != patch.InputChannelOffset ||
                            existing.OutputChannelOffset != patch.OutputChannelOffset ||
                            existing.InputChannels != newInCh ||
                            existing.OutputChannels != newOutCh ||
                            existing.PreferredBufferFrames != newBuf ||
                            !SameIntList(existing.InputChannelMap, patch.InputChannelMap) ||
                            !SameIntList(existing.OutputChannelMap, patch.OutputChannelMap);
            if (!string.IsNullOrWhiteSpace(patch.Name)) existing.Name = patch.Name.Trim();
            existing.Enabled = patch.Enabled;
            existing.Bypassed = patch.Bypassed;
            existing.GainDb = Math.Clamp(patch.GainDb, -60f, 24f);
            existing.InputTrimDb = Math.Clamp(patch.InputTrimDb, -24f, 24f);
            existing.Pan = Math.Clamp(patch.Pan, -1f, 1f);
            existing.WetDry = Math.Clamp(patch.WetDry, 0f, 1f);
            existing.ThresholdDb = Math.Clamp(patch.ThresholdDb, -60f, 0f);
            existing.Ratio = Math.Clamp(patch.Ratio, 1f, 20f);
            existing.SwapInputLR = patch.SwapInputLR;
            existing.SwapOutputLR = patch.SwapOutputLR;
            existing.MonoSumInput = patch.MonoSumInput;
            existing.InvertPhaseL = patch.InvertPhaseL;
            existing.InvertPhaseR = patch.InvertPhaseR;
            existing.DcBlockEnabled = patch.DcBlockEnabled;
            existing.StereoWidth = Math.Clamp(patch.StereoWidth > 0f || patch.StereoWidth == 0f ? patch.StereoWidth : 1f, 0f, 2f);
            existing.SoftClipEnabled = patch.SoftClipEnabled;
            existing.ClipCeilingDb = Math.Clamp(patch.ClipCeilingDb, -12f, 0f);
            existing.AutoStartEngine = patch.AutoStartEngine;
            existing.PreferredBufferFrames = newBuf;
            existing.InputSourceId = newIn;
            existing.OutputTargetId = newOut;
            existing.InputChannelOffset = Math.Clamp(patch.InputChannelOffset, 0, 126);
            existing.OutputChannelOffset = Math.Clamp(patch.OutputChannelOffset, 0, 126);
            existing.InputChannels = newInCh;
            existing.OutputChannels = newOutCh;
            existing.InputChannelMap = (patch.InputChannelMap ?? new List<int>()).Take(8).Select(c => Math.Clamp(c, 0, 126)).ToList();
            existing.OutputChannelMap = (patch.OutputChannelMap ?? new List<int>()).Take(8).Select(c => Math.Clamp(c, 0, 126)).ToList();

            // Keep serial plugin-to-plugin chain links cleanly synchronized in both directions
            if (wiringChanged)
            {
                if (oldIn.StartsWith("plugin:", StringComparison.OrdinalIgnoreCase) && !string.Equals(oldIn, newIn, StringComparison.OrdinalIgnoreCase))
                {
                    var prevOld = s.PluginNodes.FirstOrDefault(n => string.Equals($"plugin:{n.Id}", oldIn, StringComparison.OrdinalIgnoreCase));
                    if (prevOld != null && string.Equals(prevOld.OutputTargetId, selfGraphId, StringComparison.OrdinalIgnoreCase))
                        prevOld.OutputTargetId = "";
                }
                if (oldOut.StartsWith("plugin:", StringComparison.OrdinalIgnoreCase) && !string.Equals(oldOut, newOut, StringComparison.OrdinalIgnoreCase))
                {
                    var nextOld = s.PluginNodes.FirstOrDefault(n => string.Equals($"plugin:{n.Id}", oldOut, StringComparison.OrdinalIgnoreCase));
                    if (nextOld != null && string.Equals(nextOld.InputSourceId, selfGraphId, StringComparison.OrdinalIgnoreCase))
                        nextOld.InputSourceId = "";
                }
                if (newIn.StartsWith("plugin:", StringComparison.OrdinalIgnoreCase))
                {
                    var prevNew = s.PluginNodes.FirstOrDefault(n => string.Equals($"plugin:{n.Id}", newIn, StringComparison.OrdinalIgnoreCase));
                    if (prevNew != null) prevNew.OutputTargetId = selfGraphId;
                }
                if (newOut.StartsWith("plugin:", StringComparison.OrdinalIgnoreCase))
                {
                    var nextNew = s.PluginNodes.FirstOrDefault(n => string.Equals($"plugin:{n.Id}", newOut, StringComparison.OrdinalIgnoreCase));
                    if (nextNew != null) nextNew.InputSourceId = selfGraphId;
                }
            }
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
