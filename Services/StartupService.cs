using Microsoft.Win32;

namespace AudioRouteMap.Services;

internal static class StartupService
{
    private const string RunKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "AudioRouteMap";

    public static bool IsEnabled() => GetStartupState().enabled;

    public static (bool enabled, bool trayOnly, string commandLine) GetStartupState()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            string? val = key?.GetValue(ValueName) as string;
            if (string.IsNullOrWhiteSpace(val))
                return (false, SettingsService.Current.AutoStartTrayOnly, "");
            bool trayOnly = val.Contains("--tray", StringComparison.OrdinalIgnoreCase);
            return (true, trayOnly, val);
        }
        catch (Exception ex)
        {
            AppLog.Trace("StartupService.GetState", ex);
            return (false, SettingsService.Current.AutoStartTrayOnly, "");
        }
    }

    public static (bool ok, string message) SetEnabled(bool enabled, bool? trayOnlyOverride = null)
    {
        try
        {
            bool trayOnly = trayOnlyOverride ?? SettingsService.Current.AutoStartTrayOnly;
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key == null) return (false, "Could not open HKCU Run registry key.");
            if (enabled)
            {
                string? exe = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exe)) return (false, "Unable to determine executable path.");
                string cmd = trayOnly ? $"\"{exe}\" --tray" : $"\"{exe}\"";
                key.SetValue(ValueName, cmd, RegistryValueKind.String);
                SettingsService.Update(s => s.AutoStartTrayOnly = trayOnly);
                return (true, trayOnly
                    ? "Windows startup enabled (launches minimized in System Tray only)."
                    : "Windows startup enabled (opens main window on sign-in).");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                if (trayOnlyOverride.HasValue)
                    SettingsService.Update(s => s.AutoStartTrayOnly = trayOnlyOverride.Value);
                return (true, "Windows startup disabled.");
            }
        }
        catch (Exception ex)
        {
            AppLog.Trace("StartupService.SetEnabled", ex);
            return (false, $"Startup toggle failed: {ex.Message}");
        }
    }
}
