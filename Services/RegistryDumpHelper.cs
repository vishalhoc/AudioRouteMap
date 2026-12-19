using AudioRouteMap.Models;
using Microsoft.Win32;

namespace AudioRouteMap.Services;

internal static class RegistryDumpHelper
{
    public static RegistryKeyDump? ReadHklmKey(string subKeyPath)
    {
        if (string.IsNullOrWhiteSpace(subKeyPath)) return null;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(subKeyPath);
            if (key == null) return null;

            var dump = new RegistryKeyDump { Path = @"HKLM\" + subKeyPath };
            foreach (string name in key.GetValueNames())
            {
                try
                {
                    object? val = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    RegistryValueKind kind = key.GetValueKind(name);
                    dump.Values.Add(new RegistryValueEntry
                    {
                        Name = string.IsNullOrEmpty(name) ? "(Default)" : name,
                        Type = kind.ToString(),
                        Data = FormatValue(val, kind)
                    });
                }
                catch
                {
                    // Skip individual restricted or volatile values without dropping the entire key dump
                }
            }
            return dump.Values.Count > 0 ? dump : null;
        }
        catch
        {
            return null;
        }
    }

    private static string FormatValue(object? val, RegistryValueKind kind)
    {
        if (val == null) return "";
        return kind switch
        {
            RegistryValueKind.MultiString when val is string[] arr => string.Join(" | ", arr),
            RegistryValueKind.Binary when val is byte[] bytes =>
                bytes.Length <= 256
                    ? BitConverter.ToString(bytes).Replace("-", " ")
                    : BitConverter.ToString(bytes, 0, 256).Replace("-", " ") + $" ... ({bytes.Length} bytes total)",
            RegistryValueKind.DWord when val is int i => $"{i} (0x{unchecked((uint)i):X8})",
            RegistryValueKind.QWord when val is long l => $"{l} (0x{unchecked((ulong)l):X16})",
            _ => val.ToString() ?? ""
        };
    }
}
