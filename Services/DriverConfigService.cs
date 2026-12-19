using AudioRouteMap.Models;
using Microsoft.Win32;

namespace AudioRouteMap.Services;

internal static class DriverConfigService
{
    private static readonly long[] CommonSampleRates = [44100, 48000, 88200, 96000, 176400, 192000];
    private static readonly long[] CommonLatencies = [1024, 2048, 4096, 5120, 7168, 8192, 12288, 16384, 24576, 32768];
    private static readonly long[] CommonMaxLatencies = [4096, 8192, 16384, 32768, 65536];

    private static readonly HashSet<string> AllowedSubKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        @"SOFTWARE\VB-Audio\Cable",
        @"SOFTWARE\VB-Audio\MultiCable"
    };

    public static void PopulateAll(List<AudioEndpointInfo> endpoints, List<KernelDeviceInfo> kernelDevices)
    {
        var kdById = kernelDevices.ToDictionary(k => k.InstanceId, StringComparer.OrdinalIgnoreCase);

        foreach (var kd in kernelDevices)
        {
            kd.DriverConfig = ReadVbAudioConfig(kd);
        }

        foreach (var ep in endpoints)
        {
            if (!string.IsNullOrWhiteSpace(ep.Topology.HardwareDeviceId) &&
                kdById.TryGetValue(ep.Topology.HardwareDeviceId, out var kd))
            {
                ep.DriverConfig = kd.DriverConfig ?? BuildStandardSummary(kd, ep);
            }
        }
    }

    private static DriverConfigInfo? ReadVbAudioConfig(KernelDeviceInfo kd)
    {
        string matchId = kd.MatchingDeviceId ?? "";
        string hwidAll = string.Join(" ", kd.HardwareIds);
        string subKey;
        string prefix;

        if (matchId.Equals("VBVoicemeeterVAIO", StringComparison.OrdinalIgnoreCase) ||
            hwidAll.Contains("VBVoicemeeterVAIO", StringComparison.OrdinalIgnoreCase))
        {
            subKey = @"SOFTWARE\VB-Audio\MultiCable";
            prefix = "VBVoicemeeterVAIO";
        }
        else if (matchId.Equals("VBAudioVACWDM", StringComparison.OrdinalIgnoreCase) ||
                 hwidAll.Contains("VBAudioVACWDM", StringComparison.OrdinalIgnoreCase))
        {
            subKey = @"SOFTWARE\VB-Audio\Cable";
            prefix = "VBAudioCableWDM";
        }
        else if (matchId.Equals("VBAudioHFVAIO", StringComparison.OrdinalIgnoreCase) ||
                 hwidAll.Contains("VBAudioHFVAIO", StringComparison.OrdinalIgnoreCase))
        {
            subKey = @"SOFTWARE\VB-Audio\Cable";
            prefix = "VBAudioHFVAIO";
        }
        else
        {
            return null;
        }

        using var key = Registry.LocalMachine.OpenSubKey(subKey);
        if (key == null) return null;

        var info = new DriverConfigInfo
        {
            ProviderType = "VB-Audio",
            DriverName = kd.FriendlyName,
            DriverVersion = !string.IsNullOrEmpty(kd.DriverVersion) ? kd.DriverVersion : kd.DriverBinaryVersion,
            DriverBinary = System.IO.Path.GetFileName(kd.DriverBinaryPath),
            RegistrySubKey = subKey,
            ValuePrefix = prefix,
            SupportsEdit = true,
            StatsNote = "Internal DMA ring-buffer counters (Buffers, Pull/Push loss, b128–b1024) are private VB-Audio driver IOCTLs not exposed by standard Windows CoreAudio or Registry. Changes to HKLM\\SOFTWARE\\VB-Audio require Administrator rights and a driver/Voicemeeter engine restart to take effect."
        };

        void AddIfExists(string valName, string label, string kind, string unit, long min, long max, long[]? options = null)
        {
            object? raw = key.GetValue(valName);
            if (raw == null) return;
            long v;
            try { v = Convert.ToInt64(raw); } catch { return; }
            info.Settings.Add(new DriverConfigSetting
            {
                Name = valName,
                Label = label,
                Kind = kind,
                Unit = unit,
                Value = v,
                Min = min,
                Max = max,
                Options = options != null ? options.ToList() : new List<long>()
            });
        }

        AddIfExists(prefix, "Max Latency", "select", "smp", 512, 131072, CommonMaxLatencies);
        AddIfExists($"{prefix}_SR", "Internal Sample Rate", "select", "Hz", 8000, 384000, CommonSampleRates);
        AddIfExists($"{prefix}_Latency", "Default Latency", "select", "smp", 256, 65536, CommonLatencies);
        AddIfExists($"{prefix}_LoopBack", "Internal Loopback", "bool", "", 0, 1);

        for (int i = 1; i <= 8; i++)
        {
            AddIfExists($"{prefix}_Latency{i}", $"I/O Slot {i} Latency", "select", "smp", 256, 65536, CommonLatencies);
        }

        return info.Settings.Count > 0 ? info : null;
    }

    private static DriverConfigInfo BuildStandardSummary(KernelDeviceInfo kd, AudioEndpointInfo ep)
    {
        return new DriverConfigInfo
        {
            ProviderType = "Standard",
            DriverName = string.IsNullOrWhiteSpace(kd.FriendlyName) ? kd.ServiceName : kd.FriendlyName,
            DriverVersion = !string.IsNullOrEmpty(kd.DriverVersion) ? kd.DriverVersion : kd.DriverBinaryVersion,
            DriverBinary = System.IO.Path.GetFileName(kd.DriverBinaryPath),
            SupportsEdit = false,
            StatsNote = "Standard Windows audio drivers do not expose proprietary DMA ring-buffer loss counters (Pull/Push loss, b128–b1024). Sample Rate, Bit Depth, Engine Period (ms/frames), Exclusive Mode, and SysFx can be edited above via CoreAudio / IPolicyConfig."
        };
    }

    public static (bool ok, string message) SetRegistryDword(string subKey, string valueName, long value)
    {
        if (string.IsNullOrWhiteSpace(subKey) || !AllowedSubKeys.Contains(subKey))
            return (false, "Unsupported driver registry key.");
        if (string.IsNullOrWhiteSpace(valueName))
            return (false, "Invalid registry value name.");
        if (value < 0 || value > 384000)
            return (false, "Value out of safe range (0 .. 384000).");

        bool isVbName = valueName.StartsWith("VB", StringComparison.OrdinalIgnoreCase);
        if (!isVbName)
            return (false, "Only VB-Audio driver parameters are editable here.");

        try
        {
            int dword = unchecked((int)(uint)value);
            using (var key = Registry.LocalMachine.OpenSubKey(subKey, writable: true))
            {
                if (key == null)
                    return (false, $@"Registry key not found: HKLM\{subKey}");
                key.SetValue(valueName, dword, RegistryValueKind.DWord);
            }

            // Mirror to WOW6432Node if that mirror key exists (VB-Audio stores both 64-bit & 32-bit copies)
            string wowSub = subKey.Replace(@"SOFTWARE\", @"SOFTWARE\WOW6432Node\", StringComparison.OrdinalIgnoreCase);
            using (var wowKey = Registry.LocalMachine.OpenSubKey(wowSub, writable: true))
            {
                if (wowKey != null && wowKey.GetValue(valueName) != null)
                {
                    wowKey.SetValue(valueName, dword, RegistryValueKind.DWord);
                }
            }

            return (true, $"Saved HKLM\\{subKey}\\{valueName} = {value}. Restart Voicemeeter/audio engine or reboot to apply inside driver.");
        }
        catch (UnauthorizedAccessException)
        {
            return (false, $"Administrator privileges required to modify HKLM\\{subKey}. Click 'Run as Admin' in the top bar.");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}
