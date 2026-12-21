using AudioRouteMap.Models;

namespace AudioRouteMap.Services;

internal sealed class VirtualRouterCollector
{
    public List<VirtualRouterInfo> Collect(List<AudioEndpointInfo> endpoints, List<KernelDeviceInfo> kernelDevices)
    {
        var routers = new List<VirtualRouterInfo>();
        var vm = VoicemeeterClient.Instance;

        var (ready, pid, exePath) = vm.EnsureConnected();
        if (!ready) return routers;

        if (!vm.TryGetState(out int vmType, out var outDescs, out var inDescs))
            return routers;

        (string edition, int physIn, int virtIn, int physBus, int virtBus) = vmType switch
        {
            1 => ("Voicemeeter Standard", 2, 1, 1, 1),
            2 => ("Voicemeeter Banana", 3, 2, 3, 2),
            3 => ("Voicemeeter Potato", 5, 3, 5, 3),
            _ => ($"Voicemeeter (Type {vmType})", 0, 0, 0, 0)
        };

        if (physIn + virtIn == 0) return routers;

        var router = new VirtualRouterInfo
        {
            Name = "Voicemeeter DSP Router",
            Edition = edition,
            ProcessId = pid,
            ExePath = exePath
        };

        if (vm.GetFloat("Patch.PostFxInsert", out float postFxVal))
            router.PostFxInsert = postFxVal >= 0.5f;
        int maxInsCh = vmType >= 3 ? 34 : (vmType == 2 ? 22 : 0);
        for (int k = 0; k < maxInsCh; k++)
        {
            if (vm.GetFloat($"Patch.insert[{k}]", out float insVal))
                router.InsertChannels.Add(insVal >= 0.5f);
            else
                router.InsertChannels.Add(false);
        }

        int totalStrips = physIn + virtIn;
        for (int s = 0; s < totalStrips; s++)
        {
            bool isVirt = s >= physIn;
            int virtIdx = s - physIn;

            vm.GetString($"Strip[{s}].Label", out string customLabel);
            string stripName = isVirt
                ? virtIdx switch
                {
                    0 => "Voicemeeter Input",
                    1 => "Voicemeeter AUX Input",
                    2 => "Voicemeeter VAIO3 Input",
                    _ => $"Virtual Strip {virtIdx + 1}"
                }
                : (!string.IsNullOrEmpty(customLabel) ? $"In {s + 1} ({customLabel})" : $"Hardware Input {s + 1}");

            vm.GetFloat($"Strip[{s}].Gain", out float gain);
            vm.GetFloat($"Strip[{s}].Mute", out float mute);

            float peak = 0;
            int chStart = isVirt ? (physIn * 2 + virtIdx * 8) : (s * 2);
            int chCount = isVirt ? 8 : 2;
            for (int c = 0; c < chCount; c++)
            {
                if (vm.GetLevel(1, chStart + c, out float lv) && lv > peak)
                    peak = lv;
            }

            var routed = new List<string>();
            for (int b = 0; b < physBus; b++)
            {
                if (vm.GetFloat($"Strip[{s}].A{b + 1}", out float r) && r >= 0.5f)
                    routed.Add($"A{b + 1}");
            }
            for (int b = 0; b < virtBus; b++)
            {
                if (vm.GetFloat($"Strip[{s}].B{b + 1}", out float r) && r >= 0.5f)
                    routed.Add($"B{b + 1}");
            }

            string srcEpId = "";
            string srcDevName = "";
            string srcMode = "";

            if (isVirt)
            {
                string epMatchName = virtIdx switch
                {
                    0 => "Voicemeeter Input",
                    1 => "Voicemeeter AUX Input",
                    2 => "Voicemeeter VAIO3 Input",
                    _ => ""
                };
                var ep = !string.IsNullOrEmpty(epMatchName)
                    ? endpoints.FirstOrDefault(e =>
                        e.DataFlow == "Render" &&
                        e.State == "Active" &&
                        (e.FriendlyName.Equals(epMatchName, StringComparison.OrdinalIgnoreCase) ||
                         e.FriendlyName.StartsWith(epMatchName + " (", StringComparison.OrdinalIgnoreCase)))
                    : null;
                if (ep != null)
                {
                    srcEpId = ep.Id;
                    srcDevName = ep.FriendlyName;
                    srcMode = "Virtual Driver";
                }
            }
            else if (vm.GetString($"Strip[{s}].device.name", out string devName) && !string.IsNullOrEmpty(devName))
            {
                srcDevName = devName;
                var matchDesc = inDescs.FirstOrDefault(d => d.name.Equals(srcDevName, StringComparison.OrdinalIgnoreCase));
                srcMode = matchDesc.mode ?? "";
                var ep = FindMatchingEndpoint(srcDevName, matchDesc.hw ?? "", "Capture", endpoints);
                if (ep != null) srcEpId = ep.Id;
            }

            router.Strips.Add(new RouterStripInfo
            {
                Index = s,
                Name = stripName,
                Kind = isVirt ? "Virtual" : "Hardware",
                SourceEndpointId = srcEpId,
                SourceDeviceName = srcDevName,
                SourceDriverMode = srcMode,
                GainDb = (float)Math.Round(gain, 1),
                IsMuted = mute >= 0.5f,
                PeakLevel = peak,
                RoutedBuses = routed
            });
        }

        for (int b = 0; b < physBus; b++)
        {
            vm.GetString($"Bus[{b}].device.name", out string devName);
            vm.GetFloat($"Bus[{b}].device.sr", out float sr);
            vm.GetFloat($"Bus[{b}].Gain", out float gain);
            vm.GetFloat($"Bus[{b}].Mute", out float mute);

            float peak = 0;
            for (int c = 0; c < 8; c++)
            {
                if (vm.GetLevel(3, b * 8 + c, out float lv) && lv > peak)
                    peak = lv;
            }

            var matchDesc = outDescs.FirstOrDefault(d => d.name.Equals(devName, StringComparison.OrdinalIgnoreCase));
            string matchHw = matchDesc.hw ?? "";
            var targetEp = !string.IsNullOrEmpty(devName)
                ? FindMatchingEndpoint(devName, matchHw, "Render", endpoints)
                : null;
            var targetKd = !string.IsNullOrEmpty(matchHw) || targetEp != null
                ? FindMatchingKernelDevice(matchHw, targetEp, kernelDevices)
                : null;

            router.Buses.Add(new RouterBusInfo
            {
                Index = b,
                BusId = $"A{b + 1}",
                Kind = "Physical",
                DeviceName = devName,
                DriverMode = matchDesc.mode ?? "",
                HardwareId = matchHw,
                SampleRate = (int)sr,
                GainDb = (float)Math.Round(gain, 1),
                IsMuted = mute >= 0.5f,
                PeakLevel = peak,
                TargetEndpointId = targetEp?.Id ?? "",
                TargetKernelDeviceId = targetKd?.InstanceId ?? ""
            });
        }

        for (int vb = 0; vb < virtBus; vb++)
        {
            int bIdx = physBus + vb;
            vm.GetFloat($"Bus[{bIdx}].Gain", out float gain);
            vm.GetFloat($"Bus[{bIdx}].Mute", out float mute);

            float peak = 0;
            for (int c = 0; c < 8; c++)
            {
                if (vm.GetLevel(3, bIdx * 8 + c, out float lv) && lv > peak)
                    peak = lv;
            }

            string busLabel = $"B{vb + 1}";
            string epPrefix = $"Voicemeeter Out {busLabel}";
            var ep = endpoints.FirstOrDefault(e =>
                e.DataFlow == "Capture" &&
                e.State == "Active" &&
                (e.FriendlyName.Equals(epPrefix, StringComparison.OrdinalIgnoreCase) ||
                 e.FriendlyName.StartsWith(epPrefix + " (", StringComparison.OrdinalIgnoreCase)));

            router.Buses.Add(new RouterBusInfo
            {
                Index = bIdx,
                BusId = busLabel,
                Kind = "Virtual",
                DeviceName = ep?.FriendlyName ?? epPrefix,
                DriverMode = "Virtual Driver",
                HardwareId = ep?.Topology.HardwareDeviceId ?? "",
                SampleRate = (int)(ep?.MixFormat?.SampleRate ?? 0),
                GainDb = (float)Math.Round(gain, 1),
                IsMuted = mute >= 0.5f,
                PeakLevel = peak,
                TargetEndpointId = ep?.Id ?? "",
                TargetKernelDeviceId = ep?.Topology.HardwareDeviceId ?? ""
            });
        }

        routers.Add(router);
        return routers;
    }

    private static AudioEndpointInfo? FindMatchingEndpoint(string vmDevName, string vmHwId, string flow, List<AudioEndpointInfo> endpoints)
    {
        var candidates = endpoints.Where(e => e.DataFlow == flow && e.State == "Active").ToList();
        var exact = candidates.FirstOrDefault(e => e.FriendlyName.Equals(vmDevName, StringComparison.OrdinalIgnoreCase));
        if (exact != null) return exact;

        if (!string.IsNullOrWhiteSpace(vmHwId))
        {
            var byHw = candidates.Where(e =>
                !string.IsNullOrEmpty(e.Topology.HardwareDeviceId) &&
                e.Topology.HardwareDeviceId.Contains(vmHwId, StringComparison.OrdinalIgnoreCase)).ToList();

            if (byHw.Count == 1) return byHw[0];
            if (byHw.Count > 1)
            {
                string baseName = StripBracketSuffix(vmDevName);
                var narrow = byHw.FirstOrDefault(e => e.FriendlyName.StartsWith(baseName, StringComparison.OrdinalIgnoreCase));
                return narrow ?? byHw[0];
            }
        }

        string clean = StripBracketSuffix(vmDevName);
        return !string.IsNullOrEmpty(clean)
            ? candidates.FirstOrDefault(e => e.FriendlyName.StartsWith(clean, StringComparison.OrdinalIgnoreCase))
            : null;
    }

    private static KernelDeviceInfo? FindMatchingKernelDevice(string vmHwId, AudioEndpointInfo? matchedEp, List<KernelDeviceInfo> kernelDevices)
    {
        if (matchedEp != null && !string.IsNullOrEmpty(matchedEp.Topology.HardwareDeviceId))
        {
            var kd = kernelDevices.FirstOrDefault(k =>
                k.InstanceId.Equals(matchedEp.Topology.HardwareDeviceId, StringComparison.OrdinalIgnoreCase));
            if (kd != null) return kd;
        }
        if (string.IsNullOrWhiteSpace(vmHwId)) return null;
        var matches = kernelDevices.Where(k => k.IsPresent && k.InstanceId.StartsWith(vmHwId, StringComparison.OrdinalIgnoreCase)).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    private static string StripBracketSuffix(string name)
    {
        int idx = name.IndexOf(" [", StringComparison.Ordinal);
        return (idx > 0 ? name[..idx] : name).Trim();
    }
}
