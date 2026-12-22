using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using AudioRouteMap.Models;

namespace AudioRouteMap.Services;

/// <summary>
/// Real Windows Bluetooth PnP telemetry via CfgMgr32 CM_Get_DevNode_PropertyW.
/// Reads live DEVPKEY_Device_IsConnected and HFP Hands-Free DEVPKEY_Bluetooth_Battery (%) matched by MAC address.
/// </summary>
internal static class BluetoothTelemetryService
{
    private const uint CR_SUCCESS = 0;
    private const uint DEVPROP_TYPE_BOOLEAN = 0x00000011;
    private const uint DEVPROP_TYPE_BYTE = 0x00000003;
    private const uint DEVPROP_TYPE_UINT32 = 0x00000007;

    [StructLayout(LayoutKind.Sequential)]
    private struct DevPropKey
    {
        public Guid fmtid;
        public uint pid;
    }

    // DEVPKEY_Device_IsConnected: {83DA6326-97A6-4088-9453-A1923F573B29}, 15
    private static readonly DevPropKey PKEY_IsConnected = new()
    {
        fmtid = new Guid("83DA6326-97A6-4088-9453-A1923F573B29"),
        pid = 15
    };

    // DEVPKEY_Bluetooth_Battery: {104EA319-6EE2-4701-BD47-8DDBF425BBE5}, 2
    private static readonly DevPropKey PKEY_Battery = new()
    {
        fmtid = new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"),
        pid = 2
    };

    [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

    [DllImport("CfgMgr32.dll")]
    private static extern uint CM_Get_DevNode_PropertyW(
        uint dnDevInst,
        ref DevPropKey PropertyKey,
        out uint PropertyType,
        byte[]? PropertyBuffer,
        ref uint PropertyBufferSize,
        uint ulFlags);

    [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_List_SizeW(out uint pulLen, string? pszFilter, uint ulFlags);

    [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_ListW(string? pszFilter, char[] Buffer, uint BufferLen, uint ulFlags);

    private static readonly Regex MacHexRegex = new(@"([0-9A-Fa-f]{12})(?:_C\d+)?$", RegexOptions.Compiled);

    public static void PopulateAll(List<KernelDeviceInfo> kernelDevices)
    {
        var btDevs = kernelDevices.Where(k => k.Bluetooth != null).ToList();
        if (btDevs.Count == 0) return;

        // Enumerate all BTHENUM devnodes once to grab live Battery % (from HFP AG 0000111E) & IsConnected (from DEV_)
        var connectedByMac = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var batteryByMac = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        try
        {
            const uint CM_GETIDLIST_FILTER_ENUMERATOR = 0x00000001;
            if (CM_Get_Device_ID_List_SizeW(out uint len, "BTHENUM", CM_GETIDLIST_FILTER_ENUMERATOR) == CR_SUCCESS && len > 2 && len < 262144)
            {
                char[] buf = new char[len];
                if (CM_Get_Device_ID_ListW("BTHENUM", buf, len, CM_GETIDLIST_FILTER_ENUMERATOR) == CR_SUCCESS)
                {
                    var ids = new string(buf).Split('\0', StringSplitOptions.RemoveEmptyEntries);
                    foreach (string id in ids)
                    {
                        var m = MacHexRegex.Match(id.Replace("BLUETOOTHDEVICE_", ""));
                        if (!m.Success) continue;
                        string macKey = m.Groups[1].Value.ToUpperInvariant();

                        if (CM_Locate_DevNodeW(out uint dn, id, 0) != CR_SUCCESS) continue;

                        if (id.Contains(@"\DEV_", StringComparison.OrdinalIgnoreCase))
                        {
                            bool? conn = ReadBoolProp(dn, PKEY_IsConnected);
                            if (conn.HasValue) connectedByMac[macKey] = conn.Value;
                        }

                        int? bat = ReadBatteryProp(dn, PKEY_Battery);
                        if (bat.HasValue && bat.Value >= 0 && bat.Value <= 100)
                            batteryByMac[macKey] = bat.Value;
                    }
                }
            }
        }
        catch (Exception ex) { AppLog.Trace("BluetoothTelemetryService#1", ex); }

        foreach (var kd in btDevs)
        {
            string rawMac = (kd.Bluetooth!.MacAddress ?? "").Replace(":", "").Replace("-", "").ToUpperInvariant();
            if (rawMac.Length != 12) continue;

            if (connectedByMac.TryGetValue(rawMac, out bool conn))
                kd.Bluetooth.IsConnected = conn;
            if (batteryByMac.TryGetValue(rawMac, out int bat))
                kd.Bluetooth.BatteryPercent = bat;
        }
    }

    private static bool? ReadBoolProp(uint dn, DevPropKey key)
    {
        byte[] buf = new byte[4];
        uint size = (uint)buf.Length;
        if (CM_Get_DevNode_PropertyW(dn, ref key, out uint pType, buf, ref size, 0) == CR_SUCCESS && pType == DEVPROP_TYPE_BOOLEAN && size >= 1)
            return buf[0] != 0;
        return null;
    }

    private static int? ReadBatteryProp(uint dn, DevPropKey key)
    {
        byte[] buf = new byte[8];
        uint size = (uint)buf.Length;
        if (CM_Get_DevNode_PropertyW(dn, ref key, out uint pType, buf, ref size, 0) == CR_SUCCESS)
        {
            if (pType == DEVPROP_TYPE_BYTE && size >= 1) return buf[0];
            if (pType == DEVPROP_TYPE_UINT32 && size >= 4) return BitConverter.ToInt32(buf, 0);
        }
        return null;
    }
}
