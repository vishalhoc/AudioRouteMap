using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using AudioRouteMap.Models;
using AudioRouteMap.Native;
using Microsoft.Win32;

namespace AudioRouteMap.Services;

internal sealed class KernelDeviceCollector
{
    private const uint DN_STARTED = 0x00000008;
    private const uint DN_HAS_PROBLEM = 0x00000400;
    private const uint CM_LOCATE_DEVNODE_PHANTOM = 0x00000001;
    private const uint CM_LOCATE_DEVNODE_NORMAL = 0x00000000;

    public List<KernelDeviceInfo> CollectAudioKernelDevices(IEnumerable<string> additionalInstanceIds)
    {
        var result = new Dictionary<string, KernelDeviceInfo>(StringComparer.OrdinalIgnoreCase);

        // Scan Enum keys for MEDIA class devices (including non-present/phantom ones so full map is visible)
        using var enumKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum");
        if (enumKey != null)
        {
            foreach (string enumerator in enumKey.GetSubKeyNames())
            {
                using var enumeratorKey = enumKey.OpenSubKey(enumerator);
                if (enumeratorKey == null) continue;

                foreach (string devId in enumeratorKey.GetSubKeyNames())
                {
                    using var devKey = enumeratorKey.OpenSubKey(devId);
                    if (devKey == null) continue;

                    foreach (string inst in devKey.GetSubKeyNames())
                    {
                        using var instKey = devKey.OpenSubKey(inst);
                        if (instKey == null) continue;

                        string? devClass = instKey.GetValue("Class")?.ToString();
                        string instanceId = $@"{enumerator}\{devId}\{inst}";

                        bool isAudioRelevant =
                            string.Equals(devClass, "MEDIA", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(enumerator, "INTELAUDIO", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(enumerator, "HDAUDIO", StringComparison.OrdinalIgnoreCase) ||
                            (string.Equals(enumerator, "BTHENUM", StringComparison.OrdinalIgnoreCase) && IsBluetoothAudioService(devId));

                        if (isAudioRelevant)
                        {
                            var info = ReadKernelDevice(instanceId, instKey);
                            result[instanceId] = info;
                        }
                    }
                }
            }
        }

        // Also ensure every HardwareDeviceId discovered via IDeviceTopology is resolved
        foreach (string id in additionalInstanceIds)
        {
            if (string.IsNullOrWhiteSpace(id)) continue;
            if (result.ContainsKey(id)) continue;

            using var instKey = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{id}");
            if (instKey != null)
            {
                result[id] = ReadKernelDevice(id, instKey);
            }
        }

        return result.Values
            .OrderByDescending(d => d.IsPresent)
            .ThenBy(d => d.BusType)
            .ThenBy(d => d.FriendlyName)
            .ToList();
    }

    private static bool IsBluetoothAudioService(string devId)
    {
        // A2DP (110A, 110B, 110D), HSP (1108), HFP (111E, 111F), AVRCP (110C, 110E), LE Audio (184E, 1850, 1853)
        string u = devId.ToUpperInvariant();
        return u.Contains("0000110B") || u.Contains("0000110A") || u.Contains("0000110D")
            || u.Contains("0000111E") || u.Contains("0000111F") || u.Contains("00001108")
            || u.Contains("0000110C") || u.Contains("0000110E") || u.Contains("0000184E")
            || u.Contains("00001850") || u.Contains("00001853");
    }

    private KernelDeviceInfo ReadKernelDevice(string instanceId, RegistryKey instKey)
    {
        string rawDesc = CleanInfString(instKey.GetValue("DeviceDesc")?.ToString() ?? "");
        string friendly = CleanInfString(instKey.GetValue("FriendlyName")?.ToString() ?? "");
        string mfg = CleanInfString(instKey.GetValue("Mfg")?.ToString() ?? "");
        string service = instKey.GetValue("Service")?.ToString() ?? "";
        string devClass = instKey.GetValue("Class")?.ToString() ?? "";
        string classGuid = instKey.GetValue("ClassGUID")?.ToString() ?? "";
        if (string.IsNullOrWhiteSpace(devClass) && !string.IsNullOrWhiteSpace(classGuid))
        {
            try
            {
                using var clsKey = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Class\{classGuid}");
                devClass = clsKey?.GetValue("Class")?.ToString() ?? "";
            }
            catch (Exception ex) { AppLog.Trace("KernelDeviceCollector.Class", ex); }
        }
        string driverKeyRel = instKey.GetValue("Driver")?.ToString() ?? "";
        string locationInfo = CleanInfString(instKey.GetValue("LocationInformation")?.ToString() ?? "");
        string pdoName = instKey.GetValue("PhysicalDeviceObjectName")?.ToString() ?? "";
        string containerId = instKey.GetValue("ContainerID")?.ToString() ?? "";

        var hwIds = new List<string>();
        if (instKey.GetValue("HardwareID") is string[] hwArr) hwIds.AddRange(hwArr);

        string busType = instanceId.Split('\\').FirstOrDefault()?.ToUpperInvariant() ?? "";
        bool isVirtual = busType == "ROOT" || busType == "SWD" ||
                         instanceId.Contains("UNNAMED_DEVICE", StringComparison.OrdinalIgnoreCase);

        string cleanedFriendly = !string.IsNullOrWhiteSpace(friendly) ? friendly : rawDesc;
        if (busType is "BTHENUM" or "BTHLE" or "BTHLEDEVICE" &&
            cleanedFriendly.StartsWith('(') && cleanedFriendly.EndsWith(')') && cleanedFriendly.Length > 2)
        {
            cleanedFriendly = cleanedFriendly[1..^1].Trim();
        }
        var info = new KernelDeviceInfo
        {
            InstanceId = instanceId,
            FriendlyName = cleanedFriendly,
            DeviceDesc = rawDesc,
            Class = devClass,
            ClassGuid = classGuid,
            Manufacturer = mfg,
            ServiceName = service,
            LocationInfo = locationInfo,
            PhysicalDeviceObjectName = pdoName,
            ContainerId = containerId,
            BusType = busType,
            IsVirtual = isVirtual,
            HardwareIds = hwIds
        };

        // Live CfgMgr32 status & parent chain
        if (Win32AudioApis.CM_Locate_DevNodeW(out uint devInst, instanceId, CM_LOCATE_DEVNODE_NORMAL) == 0)
        {
            info.IsPresent = true;
            if (Win32AudioApis.CM_Get_DevNode_Status(out uint status, out uint problem, devInst, 0) == 0)
            {
                info.ProblemCode = problem;
                if ((status & DN_HAS_PROBLEM) != 0)
                    info.Status = $"Problem (0x{problem:X})";
                else if ((status & DN_STARTED) != 0)
                    info.Status = "Started";
                else
                    info.Status = "Stopped";
            }
            else
            {
                info.Status = "Present";
            }

            info.ParentChain = WalkParentChain(devInst);
        }
        else if (Win32AudioApis.CM_Locate_DevNodeW(out uint phantomInst, instanceId, CM_LOCATE_DEVNODE_PHANTOM) == 0)
        {
            info.IsPresent = false;
            info.Status = "Not Present";
            info.ParentChain = WalkParentChain(phantomInst);
        }
        else
        {
            info.IsPresent = false;
            info.Status = "Not Connected";
        }

        // Driver class registry details + real PowerSettings (idle sleep timeout that causes pops/stutter)
        if (!string.IsNullOrWhiteSpace(driverKeyRel))
        {
            info.DriverClassSubKey = driverKeyRel;
            using var drvKey = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Class\{driverKeyRel}");
            if (drvKey != null)
            {
                info.DriverProvider = drvKey.GetValue("ProviderName")?.ToString() ?? "";
                info.DriverVersion = drvKey.GetValue("DriverVersion")?.ToString() ?? "";
                info.DriverDate = drvKey.GetValue("DriverDate")?.ToString() ?? "";
                info.InfPath = drvKey.GetValue("InfPath")?.ToString() ?? "";
                info.MatchingDeviceId = drvKey.GetValue("MatchingDeviceId")?.ToString() ?? "";

                using var pwrKey = drvKey.OpenSubKey("PowerSettings");
                if (pwrKey != null)
                {
                    if (pwrKey.GetValue("ConservationIdleTime") is byte[] cBytes && cBytes.Length >= 4)
                        info.PowerIdleConservationSec = BitConverter.ToInt32(cBytes, 0);
                    if (pwrKey.GetValue("PerformanceIdleTime") is byte[] pBytes && pBytes.Length >= 4)
                        info.PowerIdlePerformanceSec = BitConverter.ToInt32(pBytes, 0);
                    if (pwrKey.GetValue("IdlePowerState") is byte[] sBytes && sBytes.Length >= 4)
                        info.PowerIdleState = BitConverter.ToInt32(sBytes, 0);
                }
            }
        }

        // Service .sys binary
        if (!string.IsNullOrWhiteSpace(service))
        {
            using var svcKey = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{service}");
            string? imagePath = svcKey?.GetValue("ImagePath")?.ToString();
            if (!string.IsNullOrWhiteSpace(imagePath))
            {
                string resolved = ResolveSystemPath(imagePath);
                info.DriverBinaryPath = resolved;
                info.DriverBinaryExists = File.Exists(resolved);
                if (info.DriverBinaryExists)
                {
                    try
                    {
                        var fvi = FileVersionInfo.GetVersionInfo(resolved);
                        info.DriverBinaryVersion = fvi.FileVersion ?? "";
                    }
                    catch (Exception ex) { AppLog.Trace("KernelDeviceCollector#1", ex); }
                }
            }
        }

        // Bluetooth details if BTHENUM / BTH
        if (busType is "BTHENUM" or "BTHLE" or "BTHLEDEVICE" ||
            instanceId.Contains("BTHENUM", StringComparison.OrdinalIgnoreCase))
        {
            info.Bluetooth = ParseBluetoothInfo(instanceId, info.ParentChain);
        }

        // Full Registry Keys for present Kernel Devices (skip expensive recursive dumps for phantom/unplugged devices)
        if (info.IsPresent)
        {
            foreach (string regPath in new[]
            {
                $@"SYSTEM\CurrentControlSet\Enum\{instanceId}",
                $@"SYSTEM\CurrentControlSet\Enum\{instanceId}\Device Parameters",
                !string.IsNullOrWhiteSpace(driverKeyRel) ? $@"SYSTEM\CurrentControlSet\Control\Class\{driverKeyRel}" : "",
                !string.IsNullOrWhiteSpace(service) ? $@"SYSTEM\CurrentControlSet\Services\{service}" : ""
            })
            {
                if (string.IsNullOrWhiteSpace(regPath)) continue;
                var dump = RegistryDumpHelper.ReadHklmKey(regPath);
                if (dump != null) info.RegistryKeys.Add(dump);
            }
        }

        return info;
    }

    private static List<ParentBusNode> WalkParentChain(uint devInst)
    {
        var chain = new List<ParentBusNode>();
        uint current = devInst;
        var seen = new HashSet<uint> { current };

        for (int depth = 0; depth < 10; depth++)
        {
            if (Win32AudioApis.CM_Get_Parent(out uint parent, current, 0) != 0)
                break;
            if (!seen.Add(parent))
                break;

            char[] buf = new char[512];
            if (Win32AudioApis.CM_Get_Device_IDW(parent, buf, buf.Length, 0) != 0)
                break;

            int nul = Array.IndexOf(buf, '\0');
            string parentId = nul >= 0 ? new string(buf, 0, nul) : new string(buf).TrimEnd('\0');
            if (string.IsNullOrWhiteSpace(parentId) || parentId.StartsWith(@"HTREE\ROOT", StringComparison.OrdinalIgnoreCase))
                break;

            using var pKey = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{parentId}");
            string name = CleanInfString(pKey?.GetValue("FriendlyName")?.ToString() ?? pKey?.GetValue("DeviceDesc")?.ToString() ?? parentId);
            string cls = pKey?.GetValue("Class")?.ToString() ?? "";
            string svc = pKey?.GetValue("Service")?.ToString() ?? "";
            string bus = parentId.Split('\\').FirstOrDefault() ?? "";

            chain.Add(new ParentBusNode
            {
                InstanceId = parentId,
                Name = name,
                Class = cls,
                Service = svc,
                Bus = bus
            });

            current = parent;
        }
        return chain;
    }

    private static BluetoothDeviceDetail ParseBluetoothInfo(string instanceId, List<ParentBusNode> parents)
    {
        var bt = new BluetoothDeviceDetail { TransportType = "Bluetooth" };

        var uuidMatch = Regex.Match(instanceId, @"\{([0-9A-Fa-f\-]{36})\}");
        if (uuidMatch.Success)
        {
            bt.ProfileUuid = "{" + uuidMatch.Groups[1].Value.ToUpperInvariant() + "}";
            bt.ProfileName = AudioConstants.DecodeBluetoothServiceUuid(bt.ProfileUuid);
        }

        // Extract 12-hex MAC address from instanceId or parent BTH node
        var macMatch = Regex.Match(instanceId, @"([0-9A-Fa-f]{12})(?:_|$|\\)");
        if (!macMatch.Success)
        {
            foreach (var p in parents)
            {
                var pm = Regex.Match(p.InstanceId, @"DEV_([0-9A-Fa-f]{12})");
                if (pm.Success) { macMatch = pm; break; }
            }
        }
        if (macMatch.Success)
        {
            string raw = macMatch.Groups[1].Value.ToUpperInvariant();
            bt.MacAddress = string.Join(":", Enumerable.Range(0, 6).Select(i => raw.Substring(i * 2, 2)));
        }

        return bt;
    }

    private static string CleanInfString(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        int semi = raw.LastIndexOf(';');
        string cleaned = (semi >= 0 && raw.StartsWith('@')) ? raw[(semi + 1)..].Trim() : raw.Trim();
        return cleaned;
    }

    private static string ResolveSystemPath(string raw)
    {
        string p = raw.Trim();
        if (p.StartsWith('"'))
        {
            int endQuote = p.IndexOf('"', 1);
            p = endQuote > 1 ? p[1..endQuote] : p.Trim('"');
        }
        else if (p.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            p = p[4..];
        }
        if (p.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
            p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), p[@"\SystemRoot\".Length..]);
        else if (p.StartsWith(@"System32\", StringComparison.OrdinalIgnoreCase))
            p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), p);
        return Environment.ExpandEnvironmentVariables(p);
    }
}
