using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using AudioRouteMap.Models;
using AudioRouteMap.Native;
using Microsoft.Win32;

namespace AudioRouteMap.Services;

internal sealed class AudioServiceCollector
{
    public List<AudioServiceInfo> CollectAudioServices()
    {
        var result = new List<AudioServiceInfo>();

        IntPtr scm = Win32AudioApis.OpenSCManagerW(null, null, Win32AudioApis.SC_MANAGER_ENUMERATE_SERVICE);
        if (scm != IntPtr.Zero)
        {
            try
            {
                uint bytesNeeded = 0;
                uint servicesReturned = 0;
                uint resumeHandle = 0;
                Win32AudioApis.EnumServicesStatusExW(
                    scm,
                    Win32AudioApis.SC_ENUM_PROCESS_INFO,
                    Win32AudioApis.SERVICE_WIN32,
                    Win32AudioApis.SERVICE_STATE_ALL,
                    IntPtr.Zero,
                    0,
                    out bytesNeeded,
                    out servicesReturned,
                    ref resumeHandle,
                    null);

                if (bytesNeeded > 0)
                {
                    uint bufSize = bytesNeeded + 4096;
                    bool ok = false;
                    IntPtr buf = IntPtr.Zero;
                    for (int attempt = 0; attempt < 3 && !ok; attempt++)
                    {
                        if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
                        buf = Marshal.AllocHGlobal((int)bufSize);
                        resumeHandle = 0;
                        ok = Win32AudioApis.EnumServicesStatusExW(
                            scm,
                            Win32AudioApis.SC_ENUM_PROCESS_INFO,
                            Win32AudioApis.SERVICE_WIN32,
                            Win32AudioApis.SERVICE_STATE_ALL,
                            buf,
                            bufSize,
                            out uint neededRetry,
                            out servicesReturned,
                            ref resumeHandle,
                            null);
                        if (!ok)
                        {
                            int err = Marshal.GetLastWin32Error();
                            if (err == 234 /* ERROR_MORE_DATA */ && neededRetry > 0)
                                bufSize = neededRetry + 4096;
                            else
                                break;
                        }
                    }

                    try
                    {
                        if (ok)
                        {
                            int structSize = Marshal.SizeOf<Win32AudioApis.EnumServiceStatusProcess>();
                            for (int i = 0; i < servicesReturned; i++)
                            {
                                IntPtr ptr = IntPtr.Add(buf, i * structSize);
                                var svc = Marshal.PtrToStructure<Win32AudioApis.EnumServiceStatusProcess>(ptr);
                                string name = svc.lpServiceName ?? "";
                                string display = svc.lpDisplayName ?? "";

                                if (IsAudioService(name, display))
                                {
                                    var info = BuildServiceInfo(name, display, svc.ServiceStatusProcess);
                                    result.Add(info);
                                }
                            }
                        }
                    }
                    finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); }
                }
            }
            finally { Win32AudioApis.CloseServiceHandle(scm); }
        }

        // Always include live audiodg.exe isolation process
        foreach (var proc in Process.GetProcessesByName("audiodg"))
        {
            try
            {
                var modules = ProcessInspector.GetLoadedAudioRelevantModules(proc.Id);
                result.Add(new AudioServiceInfo
                {
                    Name = "audiodg.exe",
                    DisplayName = "Windows Audio Device Graph Isolation (Engine + APO Host)",
                    Status = "Running",
                    ProcessId = proc.Id,
                    ProcessName = proc.ProcessName,
                    BinaryPath = ProcessInspector.TryGetExePath(proc.Id),
                    WorkingSetMb = Math.Round(proc.WorkingSet64 / (1024.0 * 1024.0), 1),
                    ThreadCount = proc.Threads.Count,
                    StartType = "System Process",
                    LoadedAudioDlls = modules
                });
            }
            catch (Exception ex) { AppLog.Trace("AudioServiceCollector#1", ex); }
            finally { proc.Dispose(); }
        }

        return result
            .OrderByDescending(s => s.Name.Equals("Audiosrv", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(s => s.Name.Equals("audiodg.exe", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(s => s.Status == "Running")
            .ThenBy(s => s.Name)
            .ToList();
    }

    private static bool IsAudioService(string name, string display)
    {
        string combined = $"{name} {display}";
        if (name.Equals("Audiosrv", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("AudioEndpointBuilder", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("BthAvctpSvc", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("bthserv", StringComparison.OrdinalIgnoreCase))
            return true;

        string[] keywords = ["Audio", "Sound", "Realtek", "RtkAudio", "DTS", "Dolby", "Waves", "Nahimic", "Midi", "ASIO", "Voicemeeter"];
        return keywords.Any(k => combined.Contains(k, StringComparison.OrdinalIgnoreCase));
    }

    private static AudioServiceInfo BuildServiceInfo(string name, string display, Win32AudioApis.ServiceStatusProcess ssp)
    {
        string status = ssp.dwCurrentState switch
        {
            1 => "Stopped",
            2 => "Starting",
            3 => "Stopping",
            4 => "Running",
            5 => "ContinuePending",
            6 => "PausePending",
            7 => "Paused",
            _ => $"State({ssp.dwCurrentState})"
        };

        string binPath = "";
        string startType = "";
        using (var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{name}"))
        {
            string rawPath = key?.GetValue("ImagePath")?.ToString() ?? "";
            binPath = string.IsNullOrEmpty(rawPath) ? "" : Environment.ExpandEnvironmentVariables(rawPath);
            if (key?.GetValue("Start") is int st)
            {
                startType = st switch
                {
                    0 => "Boot",
                    1 => "System",
                    2 => "Automatic",
                    3 => "Manual",
                    4 => "Disabled",
                    _ => st.ToString()
                };
            }
        }

        double memMb = 0;
        int threads = 0;
        string procName = "";
        if (ssp.dwProcessId > 0)
        {
            try
            {
                using var p = Process.GetProcessById((int)ssp.dwProcessId);
                procName = p.ProcessName;
                memMb = Math.Round(p.WorkingSet64 / (1024.0 * 1024.0), 1);
                threads = p.Threads.Count;
            }
            catch (Exception ex) { AppLog.Trace("AudioServiceCollector#2", ex); }
        }

        return new AudioServiceInfo
        {
            Name = name,
            DisplayName = display,
            Status = status,
            ProcessId = (int)ssp.dwProcessId,
            ProcessName = procName,
            BinaryPath = binPath,
            WorkingSetMb = memMb,
            ThreadCount = threads,
            StartType = startType
        };
    }
}

internal static class ProcessInspector
{
    private static readonly ConcurrentDictionary<string, string> _iconCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, string> _friendlyNameCache = new(StringComparer.OrdinalIgnoreCase);

    public static string TryGetMainWindowTitle(int pid)
    {
        if (pid <= 4) return "";
        try
        {
            using var p = Process.GetProcessById(pid);
            string title = (p.MainWindowTitle ?? "").Trim();
            if (title.Length > 96) title = title[..93].TrimEnd() + "…";
            return title;
        }
        catch { return ""; }
    }

    public static string TryGetFriendlyAppName(string exePath, string fallbackName)
    {
        // Clean known verbose Windows FileDescriptions first
        static string ShortenVerbose(string name, string fb)
        {
            string lower = name.ToLowerInvariant();
            string fbLower = fb.ToLowerInvariant();
            if (fbLower.StartsWith("voicemeeter8", StringComparison.Ordinal)) return "Voicemeeter Potato";
            if (fbLower.StartsWith("voicemeeterpro", StringComparison.Ordinal)) return "Voicemeeter Banana";
            if (fbLower.StartsWith("voicemeeter", StringComparison.Ordinal) || lower.Contains("vb-audio virtual audio device mixing console")) return "Voicemeeter";
            if (fbLower == "audiodg" || lower.Contains("windows audio device graph isolation")) return "Audio Engine (audiodg)";
            if (lower.StartsWith("microsoft® windows®")) return name.Replace("Microsoft® Windows®", "Windows").Trim();
            return name;
        }

        if (string.IsNullOrWhiteSpace(exePath)) return ShortenVerbose(fallbackName, fallbackName);
        if (_friendlyNameCache.TryGetValue(exePath, out var cached))
            return string.IsNullOrWhiteSpace(cached) ? ShortenVerbose(fallbackName, fallbackName) : ShortenVerbose(cached, fallbackName);

        string friendly = "";
        try
        {
            if (File.Exists(exePath))
            {
                var vi = FileVersionInfo.GetVersionInfo(exePath);
                string desc = (vi.FileDescription ?? "").Trim();
                string prod = (vi.ProductName ?? "").Trim();
                string candidate = !string.IsNullOrWhiteSpace(desc) ? desc : prod;
                if (!string.IsNullOrWhiteSpace(candidate))
                {
                    if (candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        candidate = candidate[..^4].Trim();
                    candidate = System.Text.RegularExpressions.Regex.Replace(
                        candidate,
                        @"\s+(Application|Executable|Binary)$",
                        "",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();
                }
                if (candidate.Length >= 2 &&
                    !candidate.Equals("app", StringComparison.OrdinalIgnoreCase) &&
                    !candidate.Equals("host", StringComparison.OrdinalIgnoreCase) &&
                    !candidate.Equals("launcher", StringComparison.OrdinalIgnoreCase))
                {
                    friendly = ShortenVerbose(candidate, fallbackName);
                }
            }
        }
        catch { friendly = ""; }
        _friendlyNameCache[exePath] = friendly;
        return string.IsNullOrWhiteSpace(friendly) ? ShortenVerbose(fallbackName, fallbackName) : friendly;
    }

    public static string TryGetAppIconDataUrl(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return "";
        if (_iconCache.TryGetValue(exePath, out var cached)) return cached;
        string url = "";
        try
        {
            if (File.Exists(exePath))
            {
                using var ico = Icon.ExtractAssociatedIcon(exePath);
                if (ico != null)
                {
                    using var bmp = ico.ToBitmap();
                    using var resized = new Bitmap(20, 20);
                    using (var g = Graphics.FromImage(resized))
                    {
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                        g.DrawImage(bmp, 0, 0, 20, 20);
                    }
                    using var ms = new MemoryStream();
                    resized.Save(ms, ImageFormat.Png);
                    url = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
                }
            }
        }
        catch { url = ""; }
        _iconCache[exePath] = url;
        return url;
    }

    public static string TryGetExePath(int pid)
    {
        if (pid <= 4) return "";
        IntPtr h = Win32AudioApis.OpenProcess(Win32AudioApis.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return "";
        try
        {
            char[] buf = new char[1024];
            int len = buf.Length;
            if (Win32AudioApis.QueryFullProcessImageNameW(h, 0, buf, ref len))
                return new string(buf, 0, len);
        }
        finally { Win32AudioApis.CloseHandle(h); }
        return "";
    }

    public static (List<string> detectedApis, List<string> loadedAudioModules) InspectAudioModules(int pid)
    {
        var apis = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var mods = new List<string>();
        if (pid <= 4) return (apis.ToList(), mods);

        IntPtr h = Win32AudioApis.OpenProcess(Win32AudioApis.PROCESS_QUERY_INFORMATION | Win32AudioApis.PROCESS_VM_READ, false, pid);
        if (h == IntPtr.Zero) return (apis.ToList(), mods);

        try
        {
            IntPtr[] hMods = new IntPtr[512];
            uint needed = 0;
            if (Win32AudioApis.EnumProcessModulesEx(h, hMods, (uint)(hMods.Length * IntPtr.Size), out needed, Win32AudioApis.LIST_MODULES_ALL))
            {
                if (needed > hMods.Length * IntPtr.Size)
                {
                    int resized = Math.Min(4096, (int)(needed / (uint)IntPtr.Size) + 16);
                    hMods = new IntPtr[resized];
                    Win32AudioApis.EnumProcessModulesEx(h, hMods, (uint)(hMods.Length * IntPtr.Size), out needed, Win32AudioApis.LIST_MODULES_ALL);
                }
                int count = Math.Min(hMods.Length, (int)(needed / (uint)IntPtr.Size));
                char[] nameBuf = new char[512];
                for (int i = 0; i < count; i++)
                {
                    uint len = Win32AudioApis.GetModuleFileNameExW(h, hMods[i], nameBuf, nameBuf.Length);
                    if (len == 0) continue;
                    string path = new string(nameBuf, 0, (int)len);
                    string file = System.IO.Path.GetFileName(path);
                    string lower = file.ToLowerInvariant();

                    bool relevant = false;
                    if (lower == "audioses.dll" || lower == "mmdevapi.dll") { apis.Add("WASAPI"); relevant = true; }
                    else if (lower == "dsound.dll") { apis.Add("DirectSound"); relevant = true; }
                    else if (lower == "winmm.dll" || lower == "wdmaud.drv" || lower == "msacm32.dll") { apis.Add("MME"); relevant = true; }
                    else if (lower.StartsWith("xaudio2")) { apis.Add("XAudio2"); relevant = true; }
                    else if (lower.Contains("asio")) { apis.Add("ASIO"); relevant = true; }
                    else if (lower.Contains("openal")) { apis.Add("OpenAL"); relevant = true; }
                    else if (lower.Contains("portaudio") || lower.Contains("fmod") || lower.Contains("wwise") || lower.Contains("bass.dll")) { apis.Add(file); relevant = true; }
                    else if (lower.Contains("apo") || lower.Contains("spatial") || lower.Contains("mfplat")) { relevant = true; }

                    if (relevant) mods.Add(path);
                }
            }
        }
        finally { Win32AudioApis.CloseHandle(h); }

        // Every session in AudioSessionManager2 is inherently routed through WASAPI/Audiosrv
        if (apis.Count == 0) apis.Add("WASAPI");
        return (apis.OrderBy(x => x).ToList(), mods.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList());
    }

    public static List<string> GetLoadedAudioRelevantModules(int pid)
    {
        var mods = new List<string>();
        IntPtr h = Win32AudioApis.OpenProcess(Win32AudioApis.PROCESS_QUERY_INFORMATION | Win32AudioApis.PROCESS_VM_READ, false, pid);
        if (h == IntPtr.Zero) return mods;
        try
        {
            IntPtr[] hMods = new IntPtr[512];
            uint needed = 0;
            if (Win32AudioApis.EnumProcessModulesEx(h, hMods, (uint)(hMods.Length * IntPtr.Size), out needed, Win32AudioApis.LIST_MODULES_ALL))
            {
                if (needed > hMods.Length * IntPtr.Size)
                {
                    int resized = Math.Min(4096, (int)(needed / (uint)IntPtr.Size) + 16);
                    hMods = new IntPtr[resized];
                    Win32AudioApis.EnumProcessModulesEx(h, hMods, (uint)(hMods.Length * IntPtr.Size), out needed, Win32AudioApis.LIST_MODULES_ALL);
                }
                int count = Math.Min(hMods.Length, (int)(needed / (uint)IntPtr.Size));
                char[] nameBuf = new char[512];
                for (int i = 0; i < count; i++)
                {
                    uint len = Win32AudioApis.GetModuleFileNameExW(h, hMods[i], nameBuf, nameBuf.Length);
                    if (len == 0) continue;
                    string path = new string(nameBuf, 0, (int)len);
                    string lower = path.ToLowerInvariant();
                    if (lower.Contains("apo") || lower.Contains("audio") || lower.Contains("dts") || lower.Contains("rtk") || lower.Contains("dolby") || lower.Contains("spatial") || lower.Contains("wma"))
                        mods.Add(path);
                }
            }
        }
        finally { Win32AudioApis.CloseHandle(h); }
        return mods.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
