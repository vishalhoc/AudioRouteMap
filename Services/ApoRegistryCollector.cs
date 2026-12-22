using System.Diagnostics;
using System.IO;
using AudioRouteMap.Models;
using Microsoft.Win32;

namespace AudioRouteMap.Services;

internal sealed class ApoRegistryCollector
{
    private const string FxPropGuid = "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d}";
    private static readonly string NullGuid = "{00000000-0000-0000-0000-000000000000}";

    private readonly Dictionary<string, ApoInfo> _apoCache = new(StringComparer.OrdinalIgnoreCase);

    public void ClearCache() => _apoCache.Clear();

    public List<ApoInfo> CollectAllRegisteredApos()
    {
        var list = new List<ApoInfo>();
        using var baseKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Classes\AudioEngine\AudioProcessingObjects");
        if (baseKey == null) return list;

        foreach (string clsid in baseKey.GetSubKeyNames())
        {
            var info = ResolveApo(clsid);
            if (info != null)
            {
                list.Add(info);
            }
        }
        return list.OrderBy(a => a.FriendlyName).ThenBy(a => a.Clsid).ToList();
    }

    public EndpointApoPipeline CollectEndpointApoPipeline(string dataFlow, string shortGuid, bool? disableSysFx)
    {
        var pipeline = new EndpointApoPipeline
        {
            BypassedByDisableSysFx = disableSysFx
        };

        if (string.IsNullOrWhiteSpace(shortGuid)) return pipeline;

        string flowFolder = dataFlow.Equals("Capture", StringComparison.OrdinalIgnoreCase) ? "Capture" : "Render";
        string path = $@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\{flowFolder}\{shortGuid}\FxProperties";

        using var fxKey = Registry.LocalMachine.OpenSubKey(path);
        if (fxKey == null) return pipeline;

        var modeSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // UI CLSID (,3)
        var uiClsids = ExtractGuids(fxKey.GetValue($"{FxPropGuid},3"));
        if (uiClsids.Count > 0)
        {
            pipeline.UiClsid = uiClsids[0];
            pipeline.UiDllPath = ResolveClsidDll(uiClsids[0]);
        }

        // Map of FxProperties PIDs to stage names
        var stagePids = new (int pid, string stage, bool canBeModeOrLegacyApo)[]
        {
            (1, "SFX (Stream)", false),
            (13, "SFX (Stream)", false),
            (2, "MFX (Mode)", false),
            (14, "MFX (Mode)", false),
            (4, "EFX (Endpoint)", false),
            (15, "EFX (Endpoint)", false),
            (11, "Offload SFX", false),
            (19, "Offload SFX", false),
            (12, "Offload MFX", false),
            (20, "Offload MFX", false),
            (8, "Keyword SFX", false),
            (16, "Keyword SFX", false),
            (9, "Keyword MFX", false),
            (17, "Keyword MFX", false),
            (10, "Keyword EFX", false),
            (18, "Keyword EFX", false),
            (5, "LFX / SFX Modes", true),
            (6, "GFX / MFX Modes", true),
            (7, "EFX Modes", true),
        };

        var seenStageClsid = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (pid, stageName, canBeModeOrLegacyApo) in stagePids)
        {
            object? raw = fxKey.GetValue($"{FxPropGuid},{pid}");
            if (raw == null) continue;

            var guids = ExtractGuids(raw);
            int order = 0;
            foreach (string g in guids)
            {
                if (g.Equals(NullGuid, StringComparison.OrdinalIgnoreCase)) continue;

                if (canBeModeOrLegacyApo)
                {
                    // Check if this GUID is actually a registered APO CLSID (e.g. WM audio LFX/GFX) vs a Processing Mode GUID
                    if (IsRegisteredApoOrClsid(g))
                    {
                        string mappedStage = pid == 5 ? "LFX (Legacy Local)" : pid == 6 ? "GFX (Legacy Global)" : "EFX";
                        string dedupKey = $"{mappedStage}|{g}";
                        if (seenStageClsid.Add(dedupKey))
                        {
                            var apo = ResolveApo(g);
                            if (apo != null)
                            {
                                pipeline.Stages.Add(new ApoStageEntry
                                {
                                    Stage = mappedStage,
                                    Order = order++,
                                    Apo = apo
                                });
                            }
                        }
                    }
                    else
                    {
                        modeSet.Add(AudioConstants.DecodeAudioProcessingMode(g));
                    }
                }
                else
                {
                    string dedupKey = $"{stageName}|{g}";
                    if (seenStageClsid.Add(dedupKey))
                    {
                        var apo = ResolveApo(g);
                        if (apo != null)
                        {
                            pipeline.Stages.Add(new ApoStageEntry
                            {
                                Stage = stageName,
                                Order = order++,
                                Apo = apo
                            });
                        }
                    }
                }
            }
        }

        // Also check any other CLSIDs referenced in FxProperties value names just in case
        pipeline.ProcessingModes = modeSet.OrderBy(x => x).ToList();
        return pipeline;
    }

    public static void PopulateEffectFlags(AudioEndpointInfo ep)
    {
        ep.HasStandardApos = ep.ApoPipeline.Stages.Any(s =>
            s.Stage.Contains("SFX", StringComparison.OrdinalIgnoreCase) && !s.Stage.StartsWith("Offload", StringComparison.OrdinalIgnoreCase) && !s.Stage.StartsWith("Keyword", StringComparison.OrdinalIgnoreCase) ||
            s.Stage.Contains("MFX", StringComparison.OrdinalIgnoreCase) && !s.Stage.StartsWith("Offload", StringComparison.OrdinalIgnoreCase) && !s.Stage.StartsWith("Keyword", StringComparison.OrdinalIgnoreCase) ||
            s.Stage.Contains("EFX", StringComparison.OrdinalIgnoreCase) && !s.Stage.StartsWith("Keyword", StringComparison.OrdinalIgnoreCase) ||
            s.Stage.Contains("LFX", StringComparison.OrdinalIgnoreCase) ||
            s.Stage.Contains("GFX", StringComparison.OrdinalIgnoreCase));
        ep.HasOffloadApos = ep.ApoPipeline.Stages.Any(s => s.Stage.StartsWith("Offload", StringComparison.OrdinalIgnoreCase));

        try
        {
            string flow = ep.DataFlow.Equals("Capture", StringComparison.OrdinalIgnoreCase) ? "Capture" : "Render";
            string sub = $@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\{flow}\{ep.ShortGuid}\FxProperties";
            using var fxKey = Registry.LocalMachine.OpenSubKey(sub);
            if (fxKey == null) return;

            foreach (string vn in fxKey.GetValueNames())
            {
                if (vn.Contains("9e6136e0-57ab-4949-b57a-3627be142855", StringComparison.OrdinalIgnoreCase))
                    ep.HasVoiceClarityApo = true;
                else if (vn.Equals($"{FxPropGuid},13", StringComparison.OrdinalIgnoreCase) ||
                         vn.Equals($"{FxPropGuid},14", StringComparison.OrdinalIgnoreCase) ||
                         vn.Equals($"{FxPropGuid},15", StringComparison.OrdinalIgnoreCase))
                    ep.HasCompositeApos = true;
                else if (vn.Equals($"{FxPropGuid},19", StringComparison.OrdinalIgnoreCase) ||
                         vn.Equals($"{FxPropGuid},20", StringComparison.OrdinalIgnoreCase) ||
                         vn.Equals($"{FxPropGuid},11", StringComparison.OrdinalIgnoreCase) ||
                         vn.Equals($"{FxPropGuid},12", StringComparison.OrdinalIgnoreCase))
                    ep.HasOffloadApos = true;
            }
        }
        catch (Exception ex) { AppLog.Trace("ApoRegistryCollector#1", ex); }
    }

    private bool IsRegisteredApoOrClsid(string guid)
    {
        using var k1 = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Classes\AudioEngine\AudioProcessingObjects\{guid}");
        if (k1 != null) return true;
        using var k2 = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Classes\CLSID\{guid}\InprocServer32");
        return k2 != null;
    }

    public ApoInfo? ResolveApo(string clsid)
    {
        if (string.IsNullOrWhiteSpace(clsid)) return null;
        string normalized = clsid.Trim();
        if (!normalized.StartsWith('{')) normalized = "{" + normalized + "}";
        normalized = normalized.ToUpperInvariant();

        if (_apoCache.TryGetValue(normalized, out var cached))
            return cached;

        using var apoKey = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Classes\AudioEngine\AudioProcessingObjects\{normalized}");
        using var clsidKey = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Classes\CLSID\{normalized}");

        if (apoKey == null && clsidKey == null)
            return null;

        var info = new ApoInfo
        {
            Clsid = normalized,
            FriendlyName = apoKey?.GetValue("FriendlyName")?.ToString() ?? "",
            Copyright = apoKey?.GetValue("Copyright")?.ToString() ?? "",
            ClsidName = clsidKey?.GetValue(null)?.ToString() ?? "",
            DllPath = ResolveClsidDll(normalized)
        };

        if (string.IsNullOrWhiteSpace(info.FriendlyName))
            info.FriendlyName = !string.IsNullOrWhiteSpace(info.ClsidName) ? info.ClsidName : normalized;

        if (apoKey != null)
        {
            uint maj = ToUInt(apoKey.GetValue("MajorVersion"));
            uint min = ToUInt(apoKey.GetValue("MinorVersion"));
            info.Version = $"{maj}.{min}";
            info.Flags = ToUInt(apoKey.GetValue("Flags"));
            info.FlagsText = AudioConstants.DecodeApoFlags(info.Flags);
            info.MinInputConnections = ToUInt(apoKey.GetValue("MinInputConnections"));
            info.MaxInputConnections = ToUInt(apoKey.GetValue("MaxInputConnections"));
            info.MinOutputConnections = ToUInt(apoKey.GetValue("MinOutputConnections"));
            info.MaxOutputConnections = ToUInt(apoKey.GetValue("MaxOutputConnections"));
            info.MaxInstances = ToUInt(apoKey.GetValue("MaxInstances"));
        }

        if (!string.IsNullOrWhiteSpace(info.DllPath))
        {
            string expanded = Environment.ExpandEnvironmentVariables(info.DllPath);
            info.DllPath = expanded;
            if (File.Exists(expanded))
            {
                try
                {
                    var fvi = FileVersionInfo.GetVersionInfo(expanded);
                    info.FileVersion = fvi.FileVersion ?? "";
                    info.CompanyName = fvi.CompanyName ?? "";
                }
                catch (Exception ex) { AppLog.Trace("ApoRegistryCollector#2", ex); }
            }
        }

        foreach (string regPath in new[]
        {
            $@"SOFTWARE\Classes\AudioEngine\AudioProcessingObjects\{normalized}",
            $@"SOFTWARE\Classes\CLSID\{normalized}",
            $@"SOFTWARE\Classes\CLSID\{normalized}\InprocServer32"
        })
        {
            var dump = RegistryDumpHelper.ReadHklmKey(regPath);
            if (dump != null) info.RegistryKeys.Add(dump);
        }

        _apoCache[normalized] = info;
        return info;
    }

    private static string ResolveClsidDll(string clsid)
    {
        using var inproc = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Classes\CLSID\{clsid}\InprocServer32");
        string? dll = inproc?.GetValue(null)?.ToString();
        if (string.IsNullOrWhiteSpace(dll))
        {
            using var inprocWow = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Classes\WOW6432Node\CLSID\{clsid}\InprocServer32");
            dll = inprocWow?.GetValue(null)?.ToString();
        }
        return string.IsNullOrWhiteSpace(dll) ? "" : Environment.ExpandEnvironmentVariables(dll.Trim('"'));
    }

    private static List<string> ExtractGuids(object? raw)
    {
        var result = new List<string>();
        if (raw is string s)
        {
            foreach (string part in s.Split([' ', ';', ',', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (Guid.TryParse(part.Trim(), out var g))
                    result.Add(g.ToString("B").ToUpperInvariant());
            }
        }
        else if (raw is string[] arr)
        {
            foreach (string item in arr)
            {
                foreach (string part in item.Split([' ', ';', ',', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries))
                {
                    if (Guid.TryParse(part.Trim(), out var g))
                        result.Add(g.ToString("B").ToUpperInvariant());
                }
            }
        }
        return result;
    }

    private static uint ToUInt(object? val)
    {
        if (val == null) return 0;
        try { return Convert.ToUInt32(val); } catch { return 0; }
    }
}
