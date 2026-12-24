using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using AudioRouteMap.Models;
using AudioRouteMap.Native;
using Microsoft.Win32;

namespace AudioRouteMap.Services;

internal sealed class LegacyApiCollector
{
    public LegacyApiSnapshot Collect(List<AudioEndpointInfo> endpoints, List<KernelDeviceInfo> kernelDevices)
    {
        var snapshot = new LegacyApiSnapshot();

        var dsGuidToEndpoint = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ep in endpoints)
        {
            if (!string.IsNullOrWhiteSpace(ep.DirectSoundGuid))
                dsGuidToEndpoint[NormalizeGuid(ep.DirectSoundGuid)] = ep.Id;
        }

        // 1. MME WaveOut
        uint waveOutCount = Win32AudioApis.waveOutGetNumDevs();
        for (uint i = 0; i < waveOutCount; i++)
        {
            if (Win32AudioApis.waveOutGetDevCapsW((UIntPtr)i, out var caps, (uint)Marshal.SizeOf<Win32AudioApis.WaveOutCapsW>()) == 0)
            {
                snapshot.WaveOutDevices.Add(new MmeWaveDeviceInfo
                {
                    DeviceId = (int)i,
                    Direction = "WaveOut",
                    Name = caps.szPname?.Trim() ?? "",
                    ManufacturerId = caps.wMid,
                    ProductId = caps.wPid,
                    DriverVersion = $"{(caps.vDriverVersion >> 8) & 0xFF}.{caps.vDriverVersion & 0xFF}",
                    Channels = caps.wChannels,
                    FormatsMask = caps.dwFormats,
                    FormatsSummary = DecodeWaveFormats(caps.dwFormats),
                    SupportMask = caps.dwSupport,
                    SupportSummary = DecodeWaveOutSupport(caps.dwSupport),
                    MappedEndpointId = QueryWaveOutEndpointId(i)
                });
            }
        }

        // 2. MME WaveIn
        uint waveInCount = Win32AudioApis.waveInGetNumDevs();
        for (uint i = 0; i < waveInCount; i++)
        {
            if (Win32AudioApis.waveInGetDevCapsW((UIntPtr)i, out var caps, (uint)Marshal.SizeOf<Win32AudioApis.WaveInCapsW>()) == 0)
            {
                snapshot.WaveInDevices.Add(new MmeWaveDeviceInfo
                {
                    DeviceId = (int)i,
                    Direction = "WaveIn",
                    Name = caps.szPname?.Trim() ?? "",
                    ManufacturerId = caps.wMid,
                    ProductId = caps.wPid,
                    DriverVersion = $"{(caps.vDriverVersion >> 8) & 0xFF}.{caps.vDriverVersion & 0xFF}",
                    Channels = caps.wChannels,
                    FormatsMask = caps.dwFormats,
                    FormatsSummary = DecodeWaveFormats(caps.dwFormats),
                    MappedEndpointId = QueryWaveInEndpointId(i)
                });
            }
        }

        // 3. MME MidiOut
        uint midiOutCount = Win32AudioApis.midiOutGetNumDevs();
        for (uint i = 0; i < midiOutCount; i++)
        {
            if (Win32AudioApis.midiOutGetDevCapsW((UIntPtr)i, out var caps, (uint)Marshal.SizeOf<Win32AudioApis.MidiOutCapsW>()) == 0)
            {
                snapshot.MidiOutDevices.Add(new MmeMidiDeviceInfo
                {
                    DeviceId = (int)i,
                    Direction = "MidiOut",
                    Name = caps.szPname?.Trim() ?? "",
                    ManufacturerId = caps.wMid,
                    ProductId = caps.wPid,
                    DriverVersion = $"{(caps.vDriverVersion >> 8) & 0xFF}.{caps.vDriverVersion & 0xFF}",
                    Technology = DecodeMidiTech(caps.wTechnology),
                    Voices = caps.wVoices,
                    Notes = caps.wNotes,
                    ChannelMask = caps.wChannelMask,
                    SupportMask = caps.dwSupport
                });
            }
        }

        // 4. MME MidiIn
        uint midiInCount = Win32AudioApis.midiInGetNumDevs();
        for (uint i = 0; i < midiInCount; i++)
        {
            if (Win32AudioApis.midiInGetDevCapsW((UIntPtr)i, out var caps, (uint)Marshal.SizeOf<Win32AudioApis.MidiInCapsW>()) == 0)
            {
                snapshot.MidiInDevices.Add(new MmeMidiDeviceInfo
                {
                    DeviceId = (int)i,
                    Direction = "MidiIn",
                    Name = caps.szPname?.Trim() ?? "",
                    ManufacturerId = caps.wMid,
                    ProductId = caps.wPid,
                    DriverVersion = $"{(caps.vDriverVersion >> 8) & 0xFF}.{caps.vDriverVersion & 0xFF}",
                    Technology = "Hardware/Virtual Port",
                    SupportMask = caps.dwSupport
                });
            }
        }

        // 5. MME Mixers
        uint mixerCount = Win32AudioApis.mixerGetNumDevs();
        for (uint i = 0; i < mixerCount; i++)
        {
            if (Win32AudioApis.mixerGetDevCapsW((UIntPtr)i, out var caps, (uint)Marshal.SizeOf<Win32AudioApis.MixerCapsW>()) == 0)
            {
                string mixName = caps.szPname?.Trim() ?? "";
                string matchedEp = endpoints.FirstOrDefault(e => e.State == "Active" && e.FriendlyName.StartsWith(mixName, StringComparison.OrdinalIgnoreCase))?.Id ?? "";
                snapshot.MixerDevices.Add(new MmeMixerDeviceInfo
                {
                    DeviceId = (int)i,
                    Name = mixName,
                    ManufacturerId = caps.wMid,
                    ProductId = caps.wPid,
                    DriverVersion = $"{(caps.vDriverVersion >> 8) & 0xFF}.{caps.vDriverVersion & 0xFF}",
                    Destinations = caps.cDestinations,
                    MappedEndpointId = matchedEp
                });
            }
        }

        // 6. DirectSound Render & Capture (+ map Primary Sound Driver / Capture Driver to system default!)
        snapshot.DirectSoundRender = EnumerateDirectSound(isCapture: false, dsGuidToEndpoint);
        snapshot.DirectSoundCapture = EnumerateDirectSound(isCapture: true, dsGuidToEndpoint);
        string defRen = endpoints.FirstOrDefault(e => e.State == "Active" && e.DataFlow == "Render" && e.IsDefaultConsole)?.Id ?? "";
        string defCap = endpoints.FirstOrDefault(e => e.State == "Active" && e.DataFlow == "Capture" && e.IsDefaultConsole)?.Id ?? "";
        foreach (var d in snapshot.DirectSoundRender)
            if (d.MappedEndpointId == "__DEFAULT_RENDER__") d.MappedEndpointId = defRen;
        foreach (var d in snapshot.DirectSoundCapture)
            if (d.MappedEndpointId == "__DEFAULT_CAPTURE__") d.MappedEndpointId = defCap;

        // 7. ASIO Drivers
        snapshot.AsioDrivers = CollectAsioDrivers(endpoints, kernelDevices);

        return snapshot;
    }

    private static string QueryWaveOutEndpointId(uint deviceId)
    {
        try
        {
            uint size = 0;
            if (Win32AudioApis.waveOutMessage((IntPtr)deviceId, Win32AudioApis.DRV_QUERYFUNCTIONINSTANCEIDSIZE, out size, IntPtr.Zero) != 0 || size == 0 || size > 4096)
                return "";
            IntPtr buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (Win32AudioApis.waveOutMessage((IntPtr)deviceId, Win32AudioApis.DRV_QUERYFUNCTIONINSTANCEID, buf, (IntPtr)size) == 0)
                    return Marshal.PtrToStringUni(buf) ?? "";
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch (Exception ex) { AppLog.Trace("LegacyApiCollector#1", ex); }
        return "";
    }

    private static string QueryWaveInEndpointId(uint deviceId)
    {
        try
        {
            uint size = 0;
            if (Win32AudioApis.waveInMessage((IntPtr)deviceId, Win32AudioApis.DRV_QUERYFUNCTIONINSTANCEIDSIZE, out size, IntPtr.Zero) != 0 || size == 0 || size > 4096)
                return "";
            IntPtr buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (Win32AudioApis.waveInMessage((IntPtr)deviceId, Win32AudioApis.DRV_QUERYFUNCTIONINSTANCEID, buf, (IntPtr)size) == 0)
                    return Marshal.PtrToStringUni(buf) ?? "";
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch (Exception ex) { AppLog.Trace("LegacyApiCollector#2", ex); }
        return "";
    }

    private static List<DirectSoundDeviceInfo> EnumerateDirectSound(bool isCapture, Dictionary<string, string> dsGuidToEndpoint)
    {
        var list = new List<DirectSoundDeviceInfo>();
        Win32AudioApis.DsEnumCallback cb = (lpGuid, lpDesc, lpModule, _) =>
        {
            string guidStr = "";
            if (lpGuid != IntPtr.Zero)
            {
                var g = Marshal.PtrToStructure<Guid>(lpGuid);
                guidStr = NormalizeGuid(g.ToString("B"));
            }
            string desc = Marshal.PtrToStringUni(lpDesc) ?? "";
            string mod = Marshal.PtrToStringUni(lpModule) ?? "";

            string mappedEp = "";
            if (!string.IsNullOrEmpty(guidStr) && dsGuidToEndpoint.TryGetValue(guidStr, out var epId))
                mappedEp = epId;
            else if (string.IsNullOrEmpty(guidStr) && (desc.Contains("Primary Sound", StringComparison.OrdinalIgnoreCase)))
                mappedEp = isCapture ? "__DEFAULT_CAPTURE__" : "__DEFAULT_RENDER__";

            list.Add(new DirectSoundDeviceInfo
            {
                Direction = isCapture ? "Capture" : "Render",
                Guid = string.IsNullOrEmpty(guidStr) ? "{Primary Sound Driver}" : guidStr,
                Description = desc,
                Module = mod,
                MappedEndpointId = mappedEp
            });
            return true;
        };

        try
        {
            if (isCapture)
                Win32AudioApis.DirectSoundCaptureEnumerateW(cb, IntPtr.Zero);
            else
                Win32AudioApis.DirectSoundEnumerateW(cb, IntPtr.Zero);
        }
        catch (Exception ex) { AppLog.Trace("LegacyApiCollector#3", ex); }

        GC.KeepAlive(cb);
        return list;
    }

    private static List<AsioDriverInfo> CollectAsioDrivers(List<AudioEndpointInfo> endpoints, List<KernelDeviceInfo> kernelDevices)
    {
        var list = new List<AsioDriverInfo>();
        var byKey = new Dictionary<string, AsioDriverInfo>(StringComparer.OrdinalIgnoreCase);

        (RegistryKey hive, string subPath, string bitLabel)[] roots =
        [
            (Registry.LocalMachine, @"SOFTWARE\ASIO", "x64"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\ASIO", "x86"),
            (Registry.CurrentUser, @"SOFTWARE\ASIO", "x64")
        ];

        foreach (var (hive, subPath, bitLabel) in roots)
        {
            using var asioRoot = hive.OpenSubKey(subPath);
            if (asioRoot == null) continue;

            foreach (string name in asioRoot.GetSubKeyNames())
            {
                using var drvKey = asioRoot.OpenSubKey(name);
                if (drvKey == null) continue;

                string clsid = NormalizeGuid(drvKey.GetValue("CLSID")?.ToString() ?? "");
                string key = name + "|" + clsid;
                if (byKey.TryGetValue(key, out var existing))
                {
                    // Only append bitness if the DLL for that architecture actually exists on disk
                    string archDll = ResolveAsioDllForArch(clsid, bitLabel == "x86");
                    bool archExists = !string.IsNullOrWhiteSpace(archDll) && File.Exists(archDll);
                    if (archExists && !existing.Bitness.Contains(bitLabel, StringComparison.OrdinalIgnoreCase))
                        existing.Bitness = string.IsNullOrEmpty(existing.Bitness) ? bitLabel : $"{existing.Bitness}+{bitLabel}";
                    if (string.IsNullOrEmpty(existing.DllPath) && !string.IsNullOrEmpty(archDll))
                    {
                        existing.DllPath = archDll;
                        existing.DriverExists = archExists;
                    }
                    continue;
                }

                string desc = drvKey.GetValue("Description")?.ToString() ?? name;
                string dllPath = ResolveAsioDll(clsid);
                bool exists = !string.IsNullOrWhiteSpace(dllPath) && File.Exists(dllPath);
                string fileVer = "";
                string company = "";
                if (exists)
                {
                    try
                    {
                        var fvi = FileVersionInfo.GetVersionInfo(dllPath);
                        fileVer = fvi.FileVersion ?? "";
                        company = fvi.CompanyName ?? "";
                    }
                    catch (Exception ex) { AppLog.Trace("LegacyApiCollector#4", ex); }
                }

                var relatedKernel = new List<string>();
                var relatedEndpoints = new List<string>();
                string mappedEp = "";
                string mappedCapEp = "";
                string lowerName = (name + " " + desc).ToLowerInvariant();
                bool isVmAsio = lowerName.Contains("voicemeeter");

                if (isVmAsio)
                {
                    // Accurate per-driver Voicemeeter ASIO mapping (Render Output strip + Capture Input bus B1/B2/B3!)
                    foreach (var kd in kernelDevices)
                    {
                        if (kd.FriendlyName.Contains("Voicemeeter", StringComparison.OrdinalIgnoreCase) ||
                            kd.DriverBinaryPath.Contains("voicemeeter", StringComparison.OrdinalIgnoreCase))
                            relatedKernel.Add(kd.InstanceId);
                    }

                    var vmEps = endpoints.Where(e => e.State == "Active" &&
                        (e.FriendlyName.Contains("Voicemeeter", StringComparison.OrdinalIgnoreCase) ||
                         e.InterfaceName.Contains("Voicemeeter", StringComparison.OrdinalIgnoreCase))).ToList();

                    if (lowerName.Contains("insert"))
                    {
                        // Insert ASIO taps internal pre/post strip FX inserts — no single Windows endpoint
                        relatedEndpoints.AddRange(vmEps.Select(e => e.Id));
                    }
                    else if (lowerName.Contains("aux"))
                    {
                        var auxEps = vmEps.Where(e => e.FriendlyName.Contains("AUX", StringComparison.OrdinalIgnoreCase) ||
                                                      e.FriendlyName.Contains("Out B2", StringComparison.OrdinalIgnoreCase)).ToList();
                        relatedEndpoints.AddRange(auxEps.Select(e => e.Id));
                        mappedEp = auxEps.FirstOrDefault(e => e.DataFlow == "Render")?.Id ?? "";
                        mappedCapEp = auxEps.FirstOrDefault(e => e.DataFlow == "Capture" && e.FriendlyName.Contains("Out B2", StringComparison.OrdinalIgnoreCase))?.Id ?? "";
                    }
                    else if (lowerName.Contains("vaio3"))
                    {
                        var v3Eps = vmEps.Where(e => e.FriendlyName.Contains("VAIO3", StringComparison.OrdinalIgnoreCase) ||
                                                     e.FriendlyName.Contains("Out B3", StringComparison.OrdinalIgnoreCase)).ToList();
                        relatedEndpoints.AddRange(v3Eps.Select(e => e.Id));
                        mappedEp = v3Eps.FirstOrDefault(e => e.DataFlow == "Render")?.Id ?? "";
                        mappedCapEp = v3Eps.FirstOrDefault(e => e.DataFlow == "Capture" && e.FriendlyName.Contains("Out B3", StringComparison.OrdinalIgnoreCase))?.Id ?? "";
                    }
                    else
                    {
                        var mainEps = vmEps.Where(e =>
                            e.FriendlyName.Contains("Voicemeeter Input", StringComparison.OrdinalIgnoreCase) ||
                            e.FriendlyName.Contains("Voicemeeter Out B1", StringComparison.OrdinalIgnoreCase) ||
                            e.FriendlyName.Contains("Voicemeeter Output", StringComparison.OrdinalIgnoreCase)).ToList();
                        if (mainEps.Count == 0)
                            mainEps = vmEps.Where(e => !e.FriendlyName.Contains("AUX", StringComparison.OrdinalIgnoreCase) && !e.FriendlyName.Contains("VAIO3", StringComparison.OrdinalIgnoreCase)).ToList();
                        relatedEndpoints.AddRange(mainEps.Select(e => e.Id));
                        mappedEp = mainEps.FirstOrDefault(e => e.DataFlow == "Render")?.Id ?? "";
                        mappedCapEp = mainEps.FirstOrDefault(e => e.DataFlow == "Capture")?.Id ?? "";
                    }
                }
                else
                {
                    // Dynamic correlation for hardware & third-party ASIO drivers (Focusrite, Realtek, ASIO4ALL, FlexASIO, etc.)
                    string[] tokens = (name + " " + desc + " " + company).Split([' ', '-', '_', '(', ')', ',', '.'], StringSplitOptions.RemoveEmptyEntries)
                        .Where(t => t.Length >= 4 && !t.Equals("Virtual", StringComparison.OrdinalIgnoreCase) &&
                                    !t.Equals("ASIO", StringComparison.OrdinalIgnoreCase) &&
                                    !t.Equals("Audio", StringComparison.OrdinalIgnoreCase) &&
                                    !t.Equals("Software", StringComparison.OrdinalIgnoreCase) &&
                                    !t.Equals("Driver", StringComparison.OrdinalIgnoreCase))
                        .ToArray();

                    foreach (var kd in kernelDevices)
                    {
                        string hay = $"{kd.FriendlyName} {kd.Manufacturer} {kd.DriverBinaryPath}";
                        if (tokens.Any(t => hay.Contains(t, StringComparison.OrdinalIgnoreCase)))
                            relatedKernel.Add(kd.InstanceId);
                    }

                    foreach (var ep in endpoints.Where(e => e.State == "Active"))
                    {
                        if (tokens.Any(t => ep.FriendlyName.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                                            ep.InterfaceName.Contains(t, StringComparison.OrdinalIgnoreCase)))
                            relatedEndpoints.Add(ep.Id);
                    }
                    mappedEp = endpoints.FirstOrDefault(e => e.State == "Active" && e.DataFlow == "Render" && relatedEndpoints.Contains(e.Id))?.Id
                        ?? relatedEndpoints.FirstOrDefault() ?? "";
                }

                // Probe real IASIO COM interface (cached once per driver — zero audio stream start, zero glitch)
                AsioDriverProbeResult? probe = null;
                if (exists && !string.IsNullOrWhiteSpace(clsid))
                    probe = AsioChannelProbe.ProbeCached(clsid);

                var info = new AsioDriverInfo
                {
                    Name = name,
                    Clsid = clsid,
                    Description = desc,
                    DllPath = dllPath,
                    FileVersion = fileVer,
                    CompanyName = company,
                    Bitness = bitLabel,
                    DriverExists = exists,
                    InputChannels = probe?.InputChannels ?? 0,
                    OutputChannels = probe?.OutputChannels ?? 0,
                    SampleRate = probe?.SampleRate ?? 0,
                    BufferSize = probe?.PreferredBuffer ?? 0,
                    MinBuffer = probe?.MinBuffer ?? 0,
                    MaxBuffer = probe?.MaxBuffer ?? 0,
                    InputLatencyFrames = probe?.InputLatencyFrames ?? 0,
                    OutputLatencyFrames = probe?.OutputLatencyFrames ?? 0,
                    SampleTypeName = probe?.SampleTypeName ?? "",
                    ProbeError = probe != null && !probe.Ok ? probe.Error : "",
                    MappedEndpointId = mappedEp,
                    MappedCaptureEndpointId = mappedCapEp,
                    InputChannelNames = probe?.Channels.Where(c => c.IsInput).Select(c => c.Name).ToList() ?? new(),
                    OutputChannelNames = probe?.Channels.Where(c => !c.IsInput).Select(c => c.Name).ToList() ?? new(),
                    RelatedKernelDeviceIds = relatedKernel.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                    RelatedEndpointIds = relatedEndpoints.Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                };
                byKey[key] = info;
                list.Add(info);
            }
        }
        return list.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string ResolveAsioDllForArch(string clsid, bool isWow64)
    {
        if (string.IsNullOrWhiteSpace(clsid)) return "";
        string path = isWow64
            ? $@"SOFTWARE\Classes\WOW6432Node\CLSID\{clsid}\InprocServer32"
            : $@"SOFTWARE\Classes\CLSID\{clsid}\InprocServer32";
        using var k = Registry.LocalMachine.OpenSubKey(path);
        string? v = k?.GetValue(null)?.ToString();
        return !string.IsNullOrWhiteSpace(v) ? Environment.ExpandEnvironmentVariables(v.Trim('"')) : "";
    }

    private static string ResolveAsioDll(string clsid)
    {
        if (string.IsNullOrWhiteSpace(clsid)) return "";
        foreach (string p in new[] { $@"SOFTWARE\Classes\CLSID\{clsid}\InprocServer32", $@"SOFTWARE\Classes\WOW6432Node\CLSID\{clsid}\InprocServer32" })
        {
            using var k = Registry.LocalMachine.OpenSubKey(p);
            string? v = k?.GetValue(null)?.ToString();
            if (!string.IsNullOrWhiteSpace(v))
                return Environment.ExpandEnvironmentVariables(v.Trim('"'));
        }
        return "";
    }

    private static string NormalizeGuid(string g)
    {
        return Guid.TryParse(g, out var parsed) ? parsed.ToString("B").ToUpperInvariant() : g.Trim().ToUpperInvariant();
    }

    private static string DecodeMidiTech(ushort tech) => tech switch
    {
        1 => "Hardware MIDI Port",
        2 => "Synthesizer",
        3 => "Square Wave Synth",
        4 => "FM Synth",
        5 => "Microsoft MIDI Mapper",
        6 => "Wavetable Synth",
        7 => "Software Synth",
        _ => $"Tech({tech})"
    };

    private static string DecodeWaveOutSupport(uint sup)
    {
        var list = new List<string>();
        if ((sup & 0x01) != 0) list.Add("Pitch");
        if ((sup & 0x02) != 0) list.Add("PlaybackRate");
        if ((sup & 0x04) != 0) list.Add("Volume");
        if ((sup & 0x08) != 0) list.Add("LRVolume");
        if ((sup & 0x10) != 0) list.Add("Sync");
        if ((sup & 0x20) != 0) list.Add("SampleAccurate");
        return list.Count > 0 ? string.Join(", ", list) : "Basic";
    }

    private static string DecodeWaveFormats(uint mask)
    {
        var rates = new List<string>();
        if ((mask & 0x0000000F) != 0) rates.Add("11.025k");
        if ((mask & 0x000000F0) != 0) rates.Add("22.05k");
        if ((mask & 0x00000F00) != 0) rates.Add("44.1k");
        if ((mask & 0x000F0000) != 0) rates.Add("48k");
        if ((mask & 0x00F00000) != 0) rates.Add("96k");
        return rates.Count > 0 ? string.Join("/", rates) + " Hz PCM" : $"0x{mask:X}";
    }
}
