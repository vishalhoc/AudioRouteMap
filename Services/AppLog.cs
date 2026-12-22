using System.IO;

namespace AudioRouteMap.Services;

/// <summary>
/// Lightweight opt-in diagnostic logger for non-fatal / swallowed exceptions.
/// When <see cref="AppSettings.DiagnosticLogging"/> is false (default), Trace is a single
/// volatile bool check with zero allocation and zero disk I/O.
/// </summary>
internal static class AppLog
{
    private static readonly object _lock = new();
    private const long MaxBytes = 512 * 1024;
    private static volatile bool _enabled;

    public static string LogFilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AudioRouteMap",
        "diag.log");

    public static bool Enabled
    {
        get => _enabled;
        set => _enabled = value;
    }

    public static void Trace(string scope, Exception ex)
    {
        if (!_enabled) return;
        WriteRaw(scope, $"{ex.GetType().Name}: {ex.Message}");
    }

    public static void Info(string scope, string message)
    {
        if (!_enabled) return;
        WriteRaw(scope, message);
    }

    private static void WriteRaw(string scope, string line)
    {
        try
        {
            lock (_lock)
            {
                string? dir = Path.GetDirectoryName(LogFilePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                if (File.Exists(LogFilePath))
                {
                    var fi = new FileInfo(LogFilePath);
                    if (fi.Length > MaxBytes)
                    {
                        string bak = LogFilePath + ".old";
                        File.Copy(LogFilePath, bak, overwrite: true);
                        File.WriteAllText(LogFilePath, "");
                    }
                }
                File.AppendAllText(LogFilePath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{scope}] {line}{Environment.NewLine}");
            }
        }
        catch
        {
            // Never throw from logger itself
        }
    }
}
