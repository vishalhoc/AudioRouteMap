using Microsoft.Win32;

namespace AudioRouteMap.Services;

internal static class StartupService
{
    private const string RunKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "AudioRouteMap";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            string? val = key?.GetValue(ValueName) as string;
            return !string.IsNullOrWhiteSpace(val);
        }
        catch { return false; }
    }

    public static (bool ok, string message) SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key == null) return (false, "Could not open HKCU Run registry key.");
            if (enabled)
            {
                string? exe = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exe)) return (false, "Unable to determine executable path.");
                key.SetValue(ValueName, $"\"{exe}\" --tray", RegistryValueKind.String);
                return (true, "Windows startup enabled (launches quietly in tray).");
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                return (true, "Windows startup disabled.");
            }
        }
        catch (Exception ex)
        {
            return (false, $"Startup toggle failed: {ex.Message}");
        }
    }
}
