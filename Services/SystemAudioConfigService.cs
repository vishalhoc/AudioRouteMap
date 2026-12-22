using AudioRouteMap.Models;
using Microsoft.Win32;

namespace AudioRouteMap.Services;

internal static class SystemAudioConfigService
{
    private const string DuckingKeyPath = @"Software\Microsoft\Multimedia\Audio";
    private const string MmcssBasePath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";

    public static SystemAudioConfig Collect()
    {
        var cfg = new SystemAudioConfig();

        try
        {
            using var hkcu = Registry.CurrentUser.OpenSubKey(DuckingKeyPath);
            if (hkcu != null)
            {
                if (hkcu.GetValue("UserDuckingPreference") is int d) cfg.DuckingPreference = d;
                if (hkcu.GetValue("AccessibilityMonoMixState") is int m) cfg.MonoMixEnabled = m != 0;
            }
        }
        catch (Exception ex) { AppLog.Trace("SystemAudioConfigService#1", ex); }

        try
        {
            using var sysKey = Registry.LocalMachine.OpenSubKey(MmcssBasePath);
            if (sysKey?.GetValue("SystemResponsiveness") is int sr)
                cfg.SystemResponsiveness = sr;
        }
        catch (Exception ex) { AppLog.Trace("SystemAudioConfigService#2", ex); }

        cfg.AudioTask = ReadMmcssTask("Audio");
        cfg.ProAudioTask = ReadMmcssTask("Pro Audio");
        cfg.StartupEnabled = StartupService.IsEnabled();
        return cfg;
    }

    private static MmcssTaskConfig ReadMmcssTask(string taskName)
    {
        var t = new MmcssTaskConfig { TaskName = taskName };
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey($@"{MmcssBasePath}\Tasks\{taskName}");
            if (k == null) return t;
            if (k.GetValue("Priority") is int pr) t.Priority = pr;
            if (k.GetValue("GPU Priority") is int gp) t.GpuPriority = gp;
            if (k.GetValue("Clock Rate") is int cr) t.ClockRate = cr;
            t.SchedulingCategory = k.GetValue("Scheduling Category")?.ToString() ?? "";
            t.SfioPriority = k.GetValue("SFIO Priority")?.ToString() ?? "";
            t.BackgroundOnly = k.GetValue("Background Only")?.ToString() ?? "";
        }
        catch (Exception ex) { AppLog.Trace("SystemAudioConfigService#3", ex); }
        return t;
    }

    public static (bool ok, string msg) SetDucking(int value)
    {
        if (value < 0 || value > 3) return (false, "Ducking preference must be 0..3.");
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(DuckingKeyPath, writable: true);
            k.SetValue("UserDuckingPreference", value, RegistryValueKind.DWord);
            string label = value switch
            {
                0 => "Mute all other sounds",
                1 => "Reduce volume by 80%",
                2 => "Reduce volume by 50%",
                _ => "Do nothing"
            };
            return (true, $"Communications ducking set to: {label}");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public static (bool ok, string msg) SetMonoMix(bool enabled)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(DuckingKeyPath, writable: true);
            k.SetValue("AccessibilityMonoMixState", enabled ? 1 : 0, RegistryValueKind.DWord);
            return (true, enabled ? "Mono Audio Mix enabled." : "Mono Audio Mix disabled (Stereo).");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public static (bool ok, string msg) SetSystemResponsiveness(int value)
    {
        if (value < 0 || value > 100) return (false, "SystemResponsiveness must be 0..100.");
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(MmcssBasePath, writable: true);
            if (k == null) return (false, "MMCSS SystemProfile key not found.");
            k.SetValue("SystemResponsiveness", value, RegistryValueKind.DWord);
            return (true, $"MMCSS SystemResponsiveness set to {value}% (reboot recommended).");
        }
        catch (UnauthorizedAccessException)
        {
            return (false, "Administrator privileges required for MMCSS settings. Click 'Run as Admin'.");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public static (bool ok, string msg) SetMmcssTaskSetting(string taskName, string valueName, string valueStr)
    {
        if (taskName is not ("Audio" or "Pro Audio"))
            return (false, "Unsupported MMCSS task.");

        try
        {
            using var k = Registry.LocalMachine.OpenSubKey($@"{MmcssBasePath}\Tasks\{taskName}", writable: true);
            if (k == null) return (false, $"MMCSS task '{taskName}' not found.");

            switch (valueName)
            {
                case "Priority":
                    if (!int.TryParse(valueStr, out int p) || p < 1 || p > 8)
                        return (false, "Priority must be 1..8.");
                    k.SetValue("Priority", p, RegistryValueKind.DWord);
                    break;
                case "Scheduling Category":
                    if (valueStr is not ("High" or "Medium" or "Low"))
                        return (false, "Scheduling Category must be High, Medium, or Low.");
                    k.SetValue("Scheduling Category", valueStr, RegistryValueKind.String);
                    break;
                case "SFIO Priority":
                    if (valueStr is not ("High" or "Normal" or "Low"))
                        return (false, "SFIO Priority must be High, Normal, or Low.");
                    k.SetValue("SFIO Priority", valueStr, RegistryValueKind.String);
                    break;
                case "Background Only":
                    if (valueStr is not ("True" or "False"))
                        return (false, "Background Only must be True or False.");
                    k.SetValue("Background Only", valueStr, RegistryValueKind.String);
                    break;
                default:
                    return (false, $"Unsupported MMCSS setting '{valueName}'.");
            }
            return (true, $"Saved MMCSS {taskName}\\{valueName} = {valueStr} (restart audio apps or reboot to apply).");
        }
        catch (UnauthorizedAccessException)
        {
            return (false, "Administrator privileges required for MMCSS task settings. Click 'Run as Admin'.");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public static (bool ok, string msg) SetDriverPowerIdle(string driverClassSubKey, int idleSeconds)
    {
        if (string.IsNullOrWhiteSpace(driverClassSubKey) ||
            !driverClassSubKey.StartsWith("{4d36e96c-e325-11ce-bfc1-08002be10318}", StringComparison.OrdinalIgnoreCase))
            return (false, "Invalid MEDIA driver class key.");
        if (idleSeconds < 0 || idleSeconds > 300)
            return (false, "Idle timeout must be 0..300 seconds (0 = never sleep).");

        try
        {
            string fullSub = $@"SYSTEM\CurrentControlSet\Control\Class\{driverClassSubKey}\PowerSettings";
            using var k = Registry.LocalMachine.OpenSubKey(fullSub, writable: true);
            if (k == null) return (false, "Driver does not expose PowerSettings in Registry.");

            byte[] bytes = BitConverter.GetBytes(idleSeconds);
            k.SetValue("ConservationIdleTime", bytes, RegistryValueKind.Binary);
            k.SetValue("PerformanceIdleTime", bytes, RegistryValueKind.Binary);
            return (true, idleSeconds == 0
                ? "Driver idle sleep DISABLED (0s) — helps stop wake-up pops/clicks/stutter. Restart driver or reboot."
                : $"Driver idle sleep set to {idleSeconds}s (restart driver or reboot).");
        }
        catch (UnauthorizedAccessException)
        {
            return (false, "Administrator privileges required for driver PowerSettings. Click 'Run as Admin'.");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }
}
