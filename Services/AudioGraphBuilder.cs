using AudioRouteMap.Models;

namespace AudioRouteMap.Services;

internal sealed class AudioGraphBuilder
{
    internal const float LiveSignalThreshold = 0.001f; // -60 dBFS unified silence floor (matches UI meter floor)

    public AudioRoutingGraph Build(AudioSnapshot snap)
    {
        snap.LiveSignalThreshold = LiveSignalThreshold;
        var graph = new AudioRoutingGraph();
        var nodesById = new Dictionary<string, GraphNode>(StringComparer.OrdinalIgnoreCase);
        var edgesById = new Dictionary<string, GraphEdge>(StringComparer.OrdinalIgnoreCase);

        GraphNode AddOrGetNode(GraphNode n)
        {
            if (nodesById.TryGetValue(n.Id, out var existing))
            {
                if (n.IsActiveSignal) existing.IsActiveSignal = true;
                if (n.HasLiveAudio) existing.HasLiveAudio = true;
                if (n.PeakLevel > existing.PeakLevel) existing.PeakLevel = n.PeakLevel;
                return existing;
            }
            nodesById[n.Id] = n;
            graph.Nodes.Add(n);
            return n;
        }

        void ActivateNode(string id, bool liveAudio)
        {
            if (nodesById.TryGetValue(id, out var n))
            {
                n.IsActiveSignal = true;
                if (liveAudio) n.HasLiveAudio = true;
            }
        }

        void AddEdge(string fromId, string toId, string flow, string label, bool active, bool liveAudio, string kind)
        {
            if (!nodesById.ContainsKey(fromId) || !nodesById.ContainsKey(toId)) return;
            string eid = $"{fromId}->{toId}|{kind}|{label}";
            if (edgesById.TryGetValue(eid, out var existing))
            {
                if (active) existing.IsActiveSignal = true;
                if (liveAudio) existing.HasLiveAudio = true;
                return;
            }
            var edge = new GraphEdge
            {
                Id = eid,
                FromId = fromId,
                ToId = toId,
                Flow = flow,
                Label = label,
                IsActiveSignal = active,
                HasLiveAudio = liveAudio,
                Kind = kind
            };
            edgesById[eid] = edge;
            graph.Edges.Add(edge);
        }

        var kernelById = snap.KernelDevices.ToDictionary(k => k.InstanceId, StringComparer.OrdinalIgnoreCase);
        foreach (var kd in snap.KernelDevices) kd.ConnectedEndpointIds.Clear();

        var epById = snap.Endpoints.ToDictionary(e => e.Id, StringComparer.OrdinalIgnoreCase);
        // O(1) active-session endpoint lookup (eliminates repeated O(N²) snap.Sessions.Any scans)
        var activeEpIds = new HashSet<string>(
            snap.Sessions.Where(s => s.State == "Active").Select(s => s.EndpointId),
            StringComparer.OrdinalIgnoreCase);

        // Identify endpoints whose output is actively consumed as input by a live DSP router strip
        // (e.g. Voicemeeter AUX Input feeding Voicemeeter Potato strips routed to A2/B2)
        // so we don't draw a misleading parallel "Direct KS Bridge -> ROOT" bypass split alongside the real DSP bus routes.
        var routerConsumedEpIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var routerVirtualBusTargetEpIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var router in snap.VirtualRouters)
        {
            foreach (var st in router.Strips)
            {
                if (!string.IsNullOrWhiteSpace(st.SourceEndpointId) && st.RoutedBuses.Count > 0)
                    routerConsumedEpIds.Add(st.SourceEndpointId);
            }
            foreach (var bus in router.Buses)
            {
                if (bus.Kind == "Virtual" && !string.IsNullOrWhiteSpace(bus.TargetEndpointId))
                    routerVirtualBusTargetEpIds.Add(bus.TargetEndpointId);
            }
        }

        // Collect all jacks per kernel device so multi-jack codecs (e.g. Realtek) show every jack cleanly
        var jacksByKernelId = new Dictionary<string, List<JackInfo>>(StringComparer.OrdinalIgnoreCase);
        foreach (var ep in snap.Endpoints)
        {
            if (!string.IsNullOrWhiteSpace(ep.Topology.HardwareDeviceId) && ep.Topology.Jacks.Count > 0)
            {
                if (!jacksByKernelId.TryGetValue(ep.Topology.HardwareDeviceId, out var jList))
                {
                    jList = new List<JackInfo>();
                    jacksByKernelId[ep.Topology.HardwareDeviceId] = jList;
                }
                foreach (var j in ep.Topology.Jacks)
                {
                    if (!jList.Any(x => x.ConnectionType == j.ConnectionType && x.GeoLocation == j.GeoLocation && x.ColorHex == j.ColorHex && x.IsConnected == j.IsConnected))
                        jList.Add(j);
                }
            }
        }

        // 1. Layer 5 & 6: Kernel Drivers & Hardware / Bluetooth / Jack / Bus nodes
        foreach (var kd in snap.KernelDevices)
        {
            string drvId = $"drv:{kd.InstanceId}";
            string sysFile = string.IsNullOrEmpty(kd.DriverBinaryPath)
                ? kd.ServiceName
                : System.IO.Path.GetFileName(kd.DriverBinaryPath);

            var vbSrSetting = kd.DriverConfig?.Settings.FirstOrDefault(s => s.Name.EndsWith("_SR", StringComparison.OrdinalIgnoreCase));
            var drvMetrics = new Dictionary<string, string>
            {
                ["Service"] = kd.ServiceName,
                ["Driver"] = sysFile,
                ["Version"] = kd.DriverVersion,
                ["BinVer"] = kd.DriverBinaryVersion,
                ["Class"] = kd.Class,
                ["Provider"] = kd.DriverProvider,
                ["Bus"] = kd.BusType,
                ["Status"] = kd.Status,
                ["DriverMissing"] = (!string.IsNullOrEmpty(kd.DriverBinaryPath) && !kd.DriverBinaryExists) ? "true" : "false",
                ["ConnEps"] = "0"
            };
            if (!string.IsNullOrEmpty(kd.DriverClassSubKey))
                drvMetrics["ClassSubKey"] = kd.DriverClassSubKey;
            if (kd.PowerIdleConservationSec.HasValue)
                drvMetrics["PowerIdleSec"] = kd.PowerIdleConservationSec.Value.ToString();
            if (vbSrSetting != null)
                drvMetrics["InternalSR"] = $"{vbSrSetting.Value} Hz";
            if (kd.Bluetooth?.BatteryPercent.HasValue == true)
                drvMetrics["BtBattery"] = $"{kd.Bluetooth.BatteryPercent.Value}%";
            if (kd.Bluetooth?.IsConnected.HasValue == true)
                drvMetrics["BtConnected"] = kd.Bluetooth.IsConnected.Value ? "true" : "false";

            string drvBaseTitle = string.IsNullOrWhiteSpace(kd.FriendlyName) ? kd.ServiceName : kd.FriendlyName;
            if (kd.Bluetooth != null && !string.IsNullOrWhiteSpace(kd.Bluetooth.ProfileName))
            {
                string btShortProf = kd.Bluetooth.ProfileName.Contains("A2DP", StringComparison.OrdinalIgnoreCase) ? "A2DP"
                    : (kd.Bluetooth.ProfileName.Contains("AVRCP", StringComparison.OrdinalIgnoreCase) ? "AVRCP"
                    : (kd.Bluetooth.ProfileName.Contains("HFP", StringComparison.OrdinalIgnoreCase) ? "HFP"
                    : (kd.Bluetooth.ProfileName.Contains("HSP", StringComparison.OrdinalIgnoreCase) ? "HSP"
                    : kd.Bluetooth.ProfileName.Split(' ')[0])));
                if (!drvBaseTitle.Contains(btShortProf, StringComparison.OrdinalIgnoreCase))
                    drvBaseTitle = $"{drvBaseTitle} · {btShortProf}";
            }
            string drvSub = string.IsNullOrWhiteSpace(sysFile)
                ? $"No driver bound · {kd.Status}"
                : $"{sysFile}{(string.IsNullOrWhiteSpace(kd.DriverVersion) ? "" : $" · v{kd.DriverVersion}")} · {kd.Status}";

            AddOrGetNode(new GraphNode
            {
                Id = drvId,
                Layer = 5,
                LayerName = "Kernel Drivers (.sys)",
                Category = "Driver",
                Flow = "Bidirectional",
                Title = drvBaseTitle,
                Subtitle = drvSub,
                Badge = kd.IsVirtual ? "VIRTUAL" : kd.BusType,
                State = kd.IsPresent ? (kd.IsVirtual ? "Virtual" : "Active") : "NotPresent",
                RefType = "KernelDevice",
                RefId = kd.InstanceId,
                Metrics = drvMetrics
            });

            string hwId = $"hw:{kd.InstanceId}";
            jacksByKernelId.TryGetValue(kd.InstanceId, out var jacks);
            var jack = jacks?.FirstOrDefault();

            string hwTitle = kd.Bluetooth != null
                ? $"{kd.FriendlyName}"
                : (kd.IsVirtual
                    ? $"{(string.IsNullOrWhiteSpace(kd.FriendlyName) ? kd.ServiceName : kd.FriendlyName)}"
                    : (kd.ParentChain.FirstOrDefault()?.Name ?? kd.BusType));
            if (kd.Bluetooth != null && !string.IsNullOrWhiteSpace(kd.Bluetooth.ProfileName))
            {
                string btShortProf = kd.Bluetooth.ProfileName.Contains("A2DP", StringComparison.OrdinalIgnoreCase) ? "A2DP"
                    : (kd.Bluetooth.ProfileName.Contains("AVRCP", StringComparison.OrdinalIgnoreCase) ? "AVRCP"
                    : (kd.Bluetooth.ProfileName.Contains("HFP", StringComparison.OrdinalIgnoreCase) ? "HFP"
                    : (kd.Bluetooth.ProfileName.Contains("HSP", StringComparison.OrdinalIgnoreCase) ? "HSP"
                    : kd.Bluetooth.ProfileName.Split(' ')[0])));
                if (!hwTitle.Contains(btShortProf, StringComparison.OrdinalIgnoreCase))
                    hwTitle = $"{hwTitle} · {btShortProf}";
            }
            else if (!kd.IsVirtual && !string.IsNullOrWhiteSpace(kd.FriendlyName))
            {
                string drvShort = kd.FriendlyName.Replace("Intel® Smart Sound Technology for ", "SST ").Replace("High Definition Audio", "HDA").Trim();
                if (!string.IsNullOrWhiteSpace(drvShort) && !hwTitle.Contains(drvShort, StringComparison.OrdinalIgnoreCase))
                    hwTitle = drvShort;
            }

            string jackBit = jacks != null && jacks.Count > 0
                ? (jacks.Count == 1
                    ? $" · {jacks[0].ConnectionType} ({(jacks[0].IsConnected ? "Plugged" : "Unplugged")})"
                    : $" · {jacks.Count} jacks ({jacks.Count(j => j.IsConnected)} plugged)")
                : "";
            string btConnBit = kd.Bluetooth != null
                ? string.Join(" · ", new[]
                {
                    kd.Bluetooth.IsConnected == true ? "Connected" : (kd.Bluetooth.IsConnected == false ? "Paired" : ""),
                    kd.Bluetooth.BatteryPercent.HasValue ? $"{kd.Bluetooth.BatteryPercent.Value}% Bat" : ""
                }.Where(x => !string.IsNullOrEmpty(x)))
                : "";
            string hwSub = kd.Bluetooth != null
                ? $"{kd.Bluetooth.ProfileName} · {kd.Bluetooth.MacAddress}{(string.IsNullOrEmpty(btConnBit) ? "" : $" · {btConnBit}")}"
                : (kd.IsVirtual ? $"Virtual Bus · {kd.InstanceId}" : $"{kd.ParentChain.FirstOrDefault()?.Name ?? kd.BusType}{jackBit}");

            string hwBadge = kd.Bluetooth != null
                ? (kd.Bluetooth.ProfileName.Contains("A2DP", StringComparison.OrdinalIgnoreCase) ? "BT A2DP"
                   : kd.Bluetooth.ProfileName.Contains("HFP", StringComparison.OrdinalIgnoreCase) ? "BT HFP"
                   : kd.Bluetooth.ProfileName.Contains("HSP", StringComparison.OrdinalIgnoreCase) ? "BT HSP"
                   : "BLUETOOTH")
                : (kd.IsVirtual ? "VIRT BUS" : kd.BusType);

            AddOrGetNode(new GraphNode
            {
                Id = hwId,
                Layer = 6,
                LayerName = "Hardware / Jacks / BT / Bus",
                Category = "Hardware",
                Flow = "Bidirectional",
                Title = hwTitle,
                Subtitle = hwSub,
                Badge = hwBadge,
                State = kd.IsPresent ? (kd.IsVirtual ? "Virtual" : "Active") : "NotPresent",
                RefType = "KernelDevice",
                RefId = kd.InstanceId,
                Metrics = new Dictionary<string, string>
                {
                    ["Bus"] = kd.BusType,
                    ["Parent"] = kd.ParentChain.FirstOrDefault()?.InstanceId ?? "",
                    ["BT MAC"] = kd.Bluetooth?.MacAddress ?? "",
                    ["BT Profile"] = kd.Bluetooth?.ProfileName ?? "",
                    ["BT Connected"] = kd.Bluetooth?.IsConnected.HasValue == true ? (kd.Bluetooth.IsConnected.Value ? "Yes" : "No") : "",
                    ["BT Battery"] = kd.Bluetooth?.BatteryPercent.HasValue == true ? $"{kd.Bluetooth.BatteryPercent.Value}%" : "",
                    ["JackCount"] = jacks?.Count.ToString() ?? "0",
                    ["JackPlugged"] = jacks != null ? jacks.Count(j => j.IsConnected).ToString() : "0",
                    ["Jacks"] = jacks != null && jacks.Count > 0
                        ? string.Join("; ", jacks.Select(j => $"{j.ConnectionType}/{j.GeoLocation}/{(j.IsConnected ? "Plugged" : "Unplugged")}"))
                        : ""
                }
            });

            AddEdge(drvId, hwId, "Bidirectional", kd.Bluetooth != null ? kd.Bluetooth.ProfileName : kd.BusType, false, false, "DriverToHardware");
        }

        // 2. Layer 2, 3, 4: Endpoints -> APOs -> KS Topology -> Kernel Drivers -> Hardware
        foreach (var ep in snap.Endpoints)
        {
            string epNodeId = $"ep:{ep.Id}";
            float epPeak = ep.PeakMeter?.MasterPeak ?? 0f;
            bool epHasAudio = epPeak > LiveSignalThreshold;
            bool epHasOpenStream = epHasAudio || activeEpIds.Contains(ep.Id);

            var roles = new List<string>();
            if (ep.IsDefaultConsole) roles.Add("DEF");
            if (ep.IsDefaultMultimedia && !ep.IsDefaultConsole) roles.Add("MEDIA");
            if (ep.IsDefaultCommunications) roles.Add("COMMS");
            string roleBadge = (ep.IsDefaultConsole && ep.IsDefaultMultimedia && ep.IsDefaultCommunications)
                ? "ALL DEF"
                : (roles.Count > 0 ? string.Join("/", roles) : ep.DataFlow.ToUpperInvariant());

            // Prefer real hardware DeviceFormat (e.g. 24b/16b/1ch) over audiodg's always-32f MixFormat
            var dispFmt = ep.DeviceFormat ?? ep.MixFormat;
            string fmtText = dispFmt != null
                ? $"{dispFmt.SampleRate / 1000.0:0.#}k/{dispFmt.BitsPerSample}b/{dispFmt.Channels}ch"
                : ep.FormFactor;
            string mixNote = (ep.MixFormat != null && ep.DeviceFormat != null &&
                (ep.MixFormat.SampleRate != ep.DeviceFormat.SampleRate || ep.MixFormat.Channels != ep.DeviceFormat.Channels))
                ? $"Mix {ep.MixFormat.SampleRate / 1000.0:0.#}k/{ep.MixFormat.Channels}ch"
                : "";
            string latText = ep.Latency != null
                ? (ep.Latency.CurrentEnginePeriodMs > 0
                    ? $"{ep.Latency.CurrentEnginePeriodMs:0.##}ms ({ep.Latency.CurrentEnginePeriodFrames}f)"
                    : $"{ep.Latency.DefaultDevicePeriodMs:0.##}ms")
                : "";
            string dbFmt = ep.Volume != null
                ? (Math.Abs(ep.Volume.MasterDb) < 0.05f ? "0dB" : $"{ep.Volume.MasterDb:0.#}dB")
                : "";
            string volText = ep.Volume != null
                ? (ep.Volume.IsMuted ? "MUTED" : $"Vol {Math.Round(ep.Volume.MasterScalar * 100)}% ({dbFmt})")
                : "";

            string epSub = string.Join(" · ", new[] { fmtText, latText, mixNote }.Where(x => !string.IsNullOrEmpty(x)));

            var epMetrics = new Dictionary<string, string>
            {
                ["Flow"] = ep.DataFlow,
                ["State"] = ep.State,
                ["MixFormat"] = ep.MixFormat?.Summary ?? "",
                ["DeviceFormat"] = ep.DeviceFormat?.Summary ?? "",
                ["Period"] = latText,
                ["MinPeriod"] = ep.Latency != null ? $"{ep.Latency.MinEnginePeriodMs:0.##} ms" : "",
                ["Volume"] = volText,
                ["VolPct"] = ep.Volume != null ? Math.Round(ep.Volume.MasterScalar * 100).ToString() : "",
                ["VolDb"] = dbFmt,
                ["Muted"] = ep.Volume?.IsMuted == true ? "true" : "false",
                ["HasVolume"] = ep.Volume != null ? "true" : "false",
                ["Peak"] = $"{FormatDbfs(epPeak)}",
                ["SysFx"] = ep.DisableSysFx == true ? "Bypassed" : (ep.DisableSysFx == false ? "Enabled" : "Enabled (Default)"),
                ["Spatial"] = ep.IsSpatialAudioAvailable == true ? "true" : (ep.IsSpatialAudioAvailable == false ? "false" : ""),
                ["AllowExclusive"] = ep.AllowExclusiveMode ? "true" : "false",
                ["ExclusivePriority"] = ep.ExclusiveModePriority ? "true" : "false",
                ["ExclusiveInUse"] = ep.IsExclusiveInUse ? "true" : "false",
                ["ExclusiveInUseBy"] = ep.ExclusiveInUseBy,
                ["IsDefaultDevice"] = (ep.IsDefaultConsole || ep.IsDefaultMultimedia) ? "true" : "false",
                ["IsDefaultComms"] = ep.IsDefaultCommunications ? "true" : "false",
                ["SRC"] = ep.FormatResamplingActive ? "true" : "false"
            };
            if (ep.PeakMeter?.ChannelPeaks != null && ep.PeakMeter.ChannelPeaks.Count >= 2)
            {
                epMetrics["PeakL"] = ep.PeakMeter.ChannelPeaks[0].ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture);
                epMetrics["PeakR"] = ep.PeakMeter.ChannelPeaks[1].ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture);
            }

            AddOrGetNode(new GraphNode
            {
                Id = epNodeId,
                Layer = 2,
                LayerName = "WASAPI Engine (audiodg)",
                Category = ep.DataFlow == "Render" ? "EndpointRender" : "EndpointCapture",
                Flow = ep.DataFlow,
                Title = ep.FriendlyName,
                Subtitle = epSub,
                Badge = roleBadge,
                State = ep.State,
                IsActiveSignal = epHasOpenStream,
                HasLiveAudio = epHasAudio,
                PeakLevel = epPeak,
                RefType = "Endpoint",
                RefId = ep.Id,
                Metrics = epMetrics
            });

            // Layer 3: APO chain per endpoint (exact real endpoint state, never suppressed)
            string prevDownstreamId = epNodeId;
            bool sinkDownstreamActive = epHasOpenStream;
            bool sinkDownstreamAudio = epHasAudio;

            if (ep.ApoPipeline.Stages.Count > 0 || ep.HasVoiceClarityApo)
            {
                var stageTags = ep.ApoPipeline.Stages
                    .Select(s => s.Stage.Split(' ')[0].ToUpperInvariant())
                    .ToList();
                if (ep.HasVoiceClarityApo && !stageTags.Contains("VC")) stageTags.Add("VC");
                var distinctTags = stageTags.Distinct().ToList();
                var apoSummary = ep.ApoPipeline.Stages.Count > 0
                    ? string.Join(" → ", ep.ApoPipeline.Stages.Select(s => $"{s.Stage.Split(' ')[0]}:{s.Apo.FriendlyName}"))
                    : "Windows 11 Voice Clarity APO";
                string apoNodeId = $"apo:{ep.Id}";
                bool apoBypassed = ep.DisableSysFx == true;
                bool epIsActive = ep.State == "Active";
                string epShortApo = ep.FriendlyName;
                int apoParen = epShortApo.IndexOf(" (", StringComparison.Ordinal);
                if (apoParen > 0) epShortApo = epShortApo[..apoParen].Trim();
                int stageCnt = ep.ApoPipeline.Stages.Count + (ep.HasVoiceClarityApo && ep.ApoPipeline.Stages.Count == 0 ? 1 : 0);
                string apoVendors = string.Join(" · ", ep.ApoPipeline.Stages
                    .Select(s => s.Apo.CompanyName)
                    .Where(c => !string.IsNullOrWhiteSpace(c))
                    .Select(c => c.Replace("Corporation", "").Replace("Inc.", "").Replace("Ltd.", "").Replace("Co.,", "").Replace("Corp.", "").Trim(' ', ',', '.'))
                    .Distinct()
                    .Take(2));
                string apoSub = $"{stageCnt} stage{(stageCnt == 1 ? "" : "s")} · {string.Join("/", distinctTags)}{(string.IsNullOrEmpty(apoVendors) ? "" : $" · {apoVendors}")}";
                string apoBadge = !epIsActive ? "OFFLINE" : (apoBypassed ? "BYPASSED" : "ACTIVE FX");
                AddOrGetNode(new GraphNode
                {
                    Id = apoNodeId,
                    Layer = 3,
                    LayerName = "APO / DSP / Plugins",
                    Category = "APO",
                    Flow = ep.DataFlow,
                    Title = epShortApo,
                    Subtitle = apoSub,
                    Badge = apoBadge,
                    State = epIsActive ? (apoBypassed ? "Disabled" : "Active") : ep.State,
                    IsActiveSignal = epIsActive && sinkDownstreamActive && !apoBypassed,
                    HasLiveAudio = epIsActive && sinkDownstreamAudio && !apoBypassed,
                    RefType = "ApoPipeline",
                    RefId = ep.Id,
                    Metrics = new Dictionary<string, string>
                    {
                        ["Endpoint"] = ep.FriendlyName,
                        ["StageCount"] = stageCnt.ToString(),
                        ["StageTypes"] = string.Join("/", distinctTags),
                        ["Stages"] = apoSummary,
                        ["Bypassed"] = apoBypassed ? "true" : "false",
                        ["VoiceClarity"] = ep.HasVoiceClarityApo ? "true" : "false",
                        ["Offload"] = ep.HasOffloadApos ? "true" : "false",
                        ["Modes"] = string.Join(", ", ep.ApoPipeline.ProcessingModes)
                    }
                });

                if (ep.DataFlow == "Render")
                    AddEdge(epNodeId, apoNodeId, "Render", apoBypassed ? "Bypassed" : "SFX→MFX→EFX", sinkDownstreamActive, sinkDownstreamAudio, "EndpointToApo");
                else
                    AddEdge(apoNodeId, epNodeId, "Capture", apoBypassed ? "Bypassed" : "EFX→MFX→SFX", sinkDownstreamActive, sinkDownstreamAudio, "ApoToEndpoint");

                prevDownstreamId = apoNodeId;
            }

            // Layer 4: KS Topology Node (include all hardware volume subunits, jack status, offline honesty, and health diagnostics)
            string ksNodeId = $"ks:{ep.Id}";
            var ksVolNodes = ep.Topology.Nodes.Where(n => n.HardwareVolumeDb.HasValue).ToList();
            var ksMuteNodes = ep.Topology.Nodes.Where(n => n.HardwareMuted.HasValue).ToList();
            bool anyHwMuted = ksMuteNodes.Any(n => n.HardwareMuted == true);
            bool epActive = ep.State == "Active";
            bool isVirtKs = ep.Topology.HardwareDeviceId.StartsWith("ROOT\\", StringComparison.OrdinalIgnoreCase);

            string hwVolSummary = ksVolNodes.Count > 0
                ? string.Join(" · ", ksVolNodes.Select(v =>
                    $"{(string.IsNullOrWhiteSpace(v.Name) || v.Name.Equals("Volume", StringComparison.OrdinalIgnoreCase) ? "HW" : v.Name.Replace("Microphone ", "Mic ").Replace("Mic Volume", "Mic"))} {v.HardwareVolumeDb:+0.#;-0.#;0}dB"))
                : "";
            string ksVolBit = !string.IsNullOrEmpty(hwVolSummary) ? $" · {hwVolSummary}" : "";
            if (anyHwMuted) ksVolBit += " [HW MUTE]";

            string ksBaseLabel = ep.Topology.Nodes.Count == 0
                ? (epActive ? "No KS parts exposed" : $"Unavailable ({ep.State})")
                : (!string.IsNullOrWhiteSpace(ep.Topology.KsNodeSummary) ? ep.Topology.KsNodeSummary : ep.JackSubTypeName);
            string ksLabel = ksBaseLabel + ksVolBit;

            var ksSubunits = ep.Topology.Nodes
                .Where(n => n.PartType == "Subunit")
                .Select(n => n.SubTypeName)
                .Distinct()
                .ToList();

            string ksPinType = string.IsNullOrWhiteSpace(ep.JackSubTypeName) ? "KS Pin" : ep.JackSubTypeName;
            string shortEpName = ep.FriendlyName;
            int parenIdx = shortEpName.IndexOf(" (", StringComparison.Ordinal);
            if (parenIdx > 0) shortEpName = shortEpName[..parenIdx].Trim();
            string ksTitle = string.IsNullOrWhiteSpace(shortEpName)
                ? ksPinType
                : (string.Equals(shortEpName, ksPinType, StringComparison.OrdinalIgnoreCase)
                    ? ep.FriendlyName
                    : $"{shortEpName} · {ksPinType}");

            // If this Render endpoint is actively consumed by a live DSP router (e.g. Voicemeeter AUX -> A2/B2),
            // its real signal leaves through the DSP router buses — don't also light up a parallel "Direct KS Bridge -> ROOT" split.
            bool isRouterConsumed = ep.DataFlow == "Render" && routerConsumedEpIds.Contains(ep.Id);
            bool isVirtualBusCapture = ep.DataFlow == "Capture" && routerVirtualBusTargetEpIds.Contains(ep.Id);
            bool ksActive = isRouterConsumed ? false : sinkDownstreamActive;
            bool ksAudio = isRouterConsumed ? false : sinkDownstreamAudio;

            var firstJack = ep.Topology.Jacks.FirstOrDefault();
            string jackSummary = firstJack != null
                ? $"{firstJack.ConnectionType} · {firstJack.GeoLocation} ({(firstJack.IsConnected ? "Plugged" : "Unplugged")})"
                : "";
            string ksBadge = !epActive ? "OFFLINE"
                : (anyHwMuted ? "HW MUTE"
                : (isVirtKs ? $"VIRT {ep.Topology.Nodes.Count}p" : $"{ep.Topology.Nodes.Count}p"));

            var ksNode = AddOrGetNode(new GraphNode
            {
                Id = ksNodeId,
                Layer = 4,
                LayerName = "Kernel Streaming (KS)",
                Category = "KSTopology",
                Flow = ep.DataFlow,
                Title = ksTitle,
                Subtitle = ksLabel,
                Badge = ksBadge,
                State = ep.State,
                IsActiveSignal = ksActive,
                HasLiveAudio = ksAudio,
                RefType = "KsTopology",
                RefId = ep.Id,
                Metrics = new Dictionary<string, string>
                {
                    ["Endpoint"] = ep.FriendlyName,
                    ["PinType"] = ksPinType,
                    ["KS Chain"] = ksBaseLabel,
                    ["Subunits"] = ksSubunits.Count > 0 ? string.Join(", ", ksSubunits) : "None",
                    ["Parts"] = ep.Topology.Nodes.Count.ToString(),
                    ["HwVol"] = hwVolSummary,
                    ["HwMute"] = anyHwMuted ? "true" : "false",
                    ["HwAgc"] = ep.Topology.Nodes.Any(n => n.HardwareAgcEnabled == true) ? "true" : "false",
                    ["HwLoud"] = ep.Topology.Nodes.Any(n => n.HardwareLoudnessEnabled == true) ? "true" : "false",
                    ["JackCount"] = ep.Topology.Jacks.Count.ToString(),
                    ["JackSummary"] = jackSummary,
                    ["JackColor"] = firstJack?.ColorHex ?? "",
                    ["JackConnected"] = firstJack != null ? (firstJack.IsConnected ? "true" : "false") : "",
                    ["IsVirtual"] = isVirtKs ? "true" : "false",
                    ["ViaVm"] = isRouterConsumed ? "true" : "false",
                    ["Truncated"] = ep.Topology.IsTruncated ? "true" : "false",
                    ["HardwareId"] = ep.Topology.HardwareDeviceId
                }
            });

            if (epActive && anyHwMuted && ep.Volume?.IsMuted != true)
            {
                ksNode.HealthIssues.Add($"Hidden hardware KS mute is ON while WASAPI endpoint '{ep.FriendlyName}' appears unmuted");
                ksNode.HealthLevel = "error";
            }
            if (epActive && ep.Topology.Nodes.Count == 0)
            {
                ksNode.HealthIssues.Add($"Active endpoint '{ep.FriendlyName}' returned 0 KS topology parts");
                if (ksNode.HealthLevel != "error") ksNode.HealthLevel = "warn";
            }
            if (ep.Topology.IsTruncated)
            {
                ksNode.HealthIssues.Add("KS topology graph hit traversal limit (80 parts / depth 28) — some subunits omitted");
                if (ksNode.HealthLevel != "error") ksNode.HealthLevel = "warn";
            }

            if (ep.DataFlow == "Render")
            {
                // Always emit the real endpoint->KS bridge edge; tag it as "RouterInternalBridge" when consumed by a live DSP router
                // so the UI can show/hide it transparently via an explicit toggle without losing real data in the graph.
                AddEdge(prevDownstreamId, ksNodeId, "Render", ep.DeviceFormat?.Summary ?? "DMA Pin",
                    isRouterConsumed ? false : sinkDownstreamActive,
                    isRouterConsumed ? false : sinkDownstreamAudio,
                    isRouterConsumed ? "RouterInternalBridge" : "ToTopology");
            }
            else
            {
                AddEdge(ksNodeId, prevDownstreamId, "Capture", ep.DeviceFormat?.Summary ?? "DMA Pin", ksActive, ksAudio, "FromTopology");
            }

            // Connect KS Topology -> Kernel Driver
            string hwDevId = ep.Topology.HardwareDeviceId;
            if (!string.IsNullOrWhiteSpace(hwDevId) && kernelById.TryGetValue(hwDevId, out var matchedKd))
            {
                matchedKd.ConnectedEndpointIds.Add(ep.Id);
                string drvId = $"drv:{matchedKd.InstanceId}";
                if (ep.DataFlow == "Render")
                {
                    AddEdge(ksNodeId, drvId, "Render", matchedKd.ServiceName,
                        isRouterConsumed ? false : sinkDownstreamActive,
                        isRouterConsumed ? false : sinkDownstreamAudio,
                        isRouterConsumed ? "RouterInternalBridge" : "TopologyToDriver");
                }
                else
                {
                    AddEdge(drvId, ksNodeId, "Capture", matchedKd.ServiceName,
                        isVirtualBusCapture ? false : ksActive,
                        isVirtualBusCapture ? false : ksAudio,
                        isVirtualBusCapture ? "RouterInternalReturn" : "DriverToTopology");
                }

                if (ksActive)
                {
                    ActivateNode(drvId, ksAudio);
                    ActivateNode($"hw:{matchedKd.InstanceId}", ksAudio);
                    foreach (var de in graph.Edges.Where(e => e.FromId == drvId && e.Kind == "DriverToHardware"))
                    {
                        de.IsActiveSignal = true;
                        if (ksAudio) de.HasLiveAudio = true;
                    }
                }
            }
            else if (ep.Topology.Jacks.Count > 0)
            {
                var jack = ep.Topology.Jacks[0];
                string jackNodeId = $"jack:{ep.Id}";
                AddOrGetNode(new GraphNode
                {
                    Id = jackNodeId,
                    Layer = 6,
                    LayerName = "Hardware / Jacks / BT / Bus",
                    Category = "Hardware",
                    Flow = ep.DataFlow,
                    Title = $"{jack.ConnectionType} · {jack.GeoLocation}",
                    Subtitle = $"{ep.FriendlyName} · {(jack.IsConnected ? "Plugged In" : "Not Plugged")}",
                    Badge = jack.PortConnection.ToUpperInvariant(),
                    State = jack.IsConnected ? "Active" : "Unplugged",
                    IsActiveSignal = ksActive,
                    HasLiveAudio = ksAudio,
                    RefType = "Endpoint",
                    RefId = ep.Id
                });
                AddEdge(ksNodeId, jackNodeId, ep.DataFlow, jack.ConnectionType,
                    isRouterConsumed ? false : ksActive,
                    isRouterConsumed ? false : ksAudio,
                    isRouterConsumed ? "RouterInternalBridge" : "ToJack");
            }
        }

        // 3. Layer 1: Legacy Client Audio APIs (MME, DirectSound, ASIO, MIDI)
        string ResolveMappedState(string epId) =>
            !string.IsNullOrEmpty(epId) && epById.TryGetValue(epId, out var mEp) ? mEp.State : "Inactive";
        string ShortEpLabel(string epId, string fallback)
        {
            string raw = !string.IsNullOrEmpty(epId) && epById.TryGetValue(epId, out var mEp) ? mEp.FriendlyName : fallback;
            int idx = raw.IndexOf(" (", StringComparison.Ordinal);
            return idx > 0 ? raw[..idx].Trim() : raw;
        }

        foreach (var wo in snap.LegacyApis.WaveOutDevices)
        {
            string mmeId = $"mme:out:{wo.DeviceId}";
            bool unmapped = string.IsNullOrEmpty(wo.MappedEndpointId);
            bool truncated = wo.Name.Length >= 31;
            string epShort = ShortEpLabel(wo.MappedEndpointId, wo.Name);
            var node = AddOrGetNode(new GraphNode
            {
                Id = mmeId,
                Layer = 1,
                LayerName = "Client Audio APIs",
                Category = "MME",
                Flow = "Render",
                Title = $"waveOut[{wo.DeviceId}] · {epShort}",
                Subtitle = $"{wo.Channels}ch · {wo.FormatsSummary}{(truncated ? " · 31-ch name" : "")}",
                Badge = unmapped ? "UNMAPPED" : "MME",
                State = ResolveMappedState(wo.MappedEndpointId),
                RefType = "WaveOut",
                RefId = wo.DeviceId.ToString(),
                Metrics = new Dictionary<string, string>
                {
                    ["Name"] = wo.Name,
                    ["Truncated"] = truncated ? "true" : "false",
                    ["Channels"] = wo.Channels.ToString(),
                    ["Formats"] = wo.FormatsSummary,
                    ["Support"] = wo.SupportSummary,
                    ["Version"] = wo.DriverVersion,
                    ["MappedEndpointId"] = wo.MappedEndpointId
                }
            });
            if (unmapped)
            {
                node.HealthIssues.Add("MME waveOut device could not be mapped to an active WASAPI endpoint");
                node.HealthLevel = "warn";
            }
            if (!unmapped)
                AddEdge(mmeId, $"ep:{wo.MappedEndpointId}", "Render", "winmm→WASAPI", false, false, "ApiToEndpoint");
        }

        foreach (var wi in snap.LegacyApis.WaveInDevices)
        {
            string mmeId = $"mme:in:{wi.DeviceId}";
            bool unmapped = string.IsNullOrEmpty(wi.MappedEndpointId);
            bool truncated = wi.Name.Length >= 31;
            string epShort = ShortEpLabel(wi.MappedEndpointId, wi.Name);
            var node = AddOrGetNode(new GraphNode
            {
                Id = mmeId,
                Layer = 1,
                LayerName = "Client Audio APIs",
                Category = "MME",
                Flow = "Capture",
                Title = $"waveIn[{wi.DeviceId}] · {epShort}",
                Subtitle = $"{wi.Channels}ch · {wi.FormatsSummary}{(truncated ? " · 31-ch name" : "")}",
                Badge = unmapped ? "UNMAPPED" : "MME",
                State = ResolveMappedState(wi.MappedEndpointId),
                RefType = "WaveIn",
                RefId = wi.DeviceId.ToString(),
                Metrics = new Dictionary<string, string>
                {
                    ["Name"] = wi.Name,
                    ["Truncated"] = truncated ? "true" : "false",
                    ["Channels"] = wi.Channels.ToString(),
                    ["Formats"] = wi.FormatsSummary,
                    ["Support"] = wi.SupportSummary,
                    ["Version"] = wi.DriverVersion,
                    ["MappedEndpointId"] = wi.MappedEndpointId
                }
            });
            if (unmapped)
            {
                node.HealthIssues.Add("MME waveIn device could not be mapped to an active WASAPI endpoint");
                node.HealthLevel = "warn";
            }
            if (!unmapped)
                AddEdge($"ep:{wi.MappedEndpointId}", mmeId, "Capture", "WASAPI→winmm", false, false, "EndpointToApi");
        }

        foreach (var ds in snap.LegacyApis.DirectSoundRender)
        {
            string dsId = $"ds:out:{ds.Guid}";
            bool isPrimary = ds.Guid.Contains("Primary Sound", StringComparison.OrdinalIgnoreCase);
            bool unmapped = string.IsNullOrEmpty(ds.MappedEndpointId);
            string epShort = isPrimary ? "Primary Sound Driver" : ShortEpLabel(ds.MappedEndpointId, ds.Description);
            var node = AddOrGetNode(new GraphNode
            {
                Id = dsId,
                Layer = 1,
                LayerName = "Client Audio APIs",
                Category = "DirectSound",
                Flow = "Render",
                Title = epShort,
                Subtitle = isPrimary ? $"→ {ShortEpLabel(ds.MappedEndpointId, "Default")} · dsound.dll" : $"DirectSound · {ds.Module}",
                Badge = isPrimary ? "DS PRIMARY" : (unmapped ? "UNMAPPED" : "DSOUND"),
                State = unmapped ? "Inactive" : ResolveMappedState(ds.MappedEndpointId),
                RefType = "DirectSound",
                RefId = ds.Guid,
                Metrics = new Dictionary<string, string>
                {
                    ["Primary"] = isPrimary ? "true" : "false",
                    ["GUID"] = ds.Guid,
                    ["Module"] = ds.Module,
                    ["Description"] = ds.Description,
                    ["MappedEndpointId"] = ds.MappedEndpointId
                }
            });
            if (unmapped && !isPrimary)
            {
                node.HealthIssues.Add("DirectSound device is not mapped to an active WASAPI endpoint");
                node.HealthLevel = "warn";
            }
            if (!unmapped)
                AddEdge(dsId, $"ep:{ds.MappedEndpointId}", "Render", "dsound→WASAPI", false, false, "ApiToEndpoint");
        }

        foreach (var ds in snap.LegacyApis.DirectSoundCapture)
        {
            string dsId = $"ds:in:{ds.Guid}";
            bool isPrimary = ds.Guid.Contains("Primary Sound", StringComparison.OrdinalIgnoreCase);
            bool unmapped = string.IsNullOrEmpty(ds.MappedEndpointId);
            string epShort = isPrimary ? "Primary Capture Driver" : ShortEpLabel(ds.MappedEndpointId, ds.Description);
            var node = AddOrGetNode(new GraphNode
            {
                Id = dsId,
                Layer = 1,
                LayerName = "Client Audio APIs",
                Category = "DirectSound",
                Flow = "Capture",
                Title = epShort,
                Subtitle = isPrimary ? $"← {ShortEpLabel(ds.MappedEndpointId, "Default")} · dsound.dll" : $"DirectSound · {ds.Module}",
                Badge = isPrimary ? "DS PRIMARY" : (unmapped ? "UNMAPPED" : "DSOUND"),
                State = unmapped ? "Inactive" : ResolveMappedState(ds.MappedEndpointId),
                RefType = "DirectSound",
                RefId = ds.Guid,
                Metrics = new Dictionary<string, string>
                {
                    ["Primary"] = isPrimary ? "true" : "false",
                    ["GUID"] = ds.Guid,
                    ["Module"] = ds.Module,
                    ["Description"] = ds.Description,
                    ["MappedEndpointId"] = ds.MappedEndpointId
                }
            });
            if (unmapped && !isPrimary)
            {
                node.HealthIssues.Add("DirectSound capture device is not mapped to an active WASAPI endpoint");
                node.HealthLevel = "warn";
            }
            if (!unmapped)
                AddEdge($"ep:{ds.MappedEndpointId}", dsId, "Capture", "WASAPI→dsound", false, false, "EndpointToApi");
        }

        foreach (var asio in snap.LegacyApis.AsioDrivers)
        {
            string asioId = $"asio:{asio.Name}";
            string asioDll = System.IO.Path.GetFileName(asio.DllPath);
            bool exists = asio.DriverExists || (!string.IsNullOrEmpty(asio.DllPath) && System.IO.File.Exists(asio.DllPath));
            const bool activeAsio = false;
            string bitTag = string.IsNullOrEmpty(asio.Bitness) ? "" : $" {asio.Bitness}";
            double bufMs = (asio.SampleRate > 0 && asio.BufferSize > 0) ? (asio.BufferSize * 1000.0 / asio.SampleRate) : 0;
            string chSummary = (asio.InputChannels > 0 || asio.OutputChannels > 0)
                ? $"{asio.InputChannels}in/{asio.OutputChannels}out{(asio.SampleRate > 0 ? $" · {asio.SampleRate / 1000.0:0.#}kHz" : "")}{(asio.BufferSize > 0 ? $" · {asio.BufferSize}f ({bufMs:0.#}ms)" : "")}"
                : (string.IsNullOrEmpty(asio.ProbeError) ? (string.IsNullOrEmpty(asio.FileVersion) ? asioDll : $"{asioDll} · v{asio.FileVersion}") : $"Probe failed: {asio.ProbeError}");
            var aNode = AddOrGetNode(new GraphNode
            {
                Id = asioId,
                Layer = 1,
                LayerName = "Client Audio APIs",
                Category = "ASIO",
                Flow = "Bidirectional",
                Title = asio.Name,
                Subtitle = chSummary,
                Badge = !exists ? "MISSING" : (!string.IsNullOrEmpty(asio.ProbeError) ? "ERR" : $"ASIO{bitTag}"),
                State = exists ? "Active" : "NotPresent",
                IsActiveSignal = activeAsio,
                RefType = "Asio",
                RefId = asio.Name,
                Metrics = new Dictionary<string, string>
                {
                    ["CLSID"] = asio.Clsid,
                    ["DLL"] = asioDll,
                    ["Bitness"] = asio.Bitness,
                    ["Company"] = asio.CompanyName,
                    ["Version"] = asio.FileVersion,
                    ["Channels"] = $"{asio.InputChannels} In / {asio.OutputChannels} Out",
                    ["SampleRate"] = asio.SampleRate > 0 ? $"{asio.SampleRate:0} Hz" : "",
                    ["SampleRateRaw"] = asio.SampleRate > 0 ? $"{asio.SampleRate:0}" : "",
                    ["SampleType"] = asio.SampleTypeName,
                    ["Buffer"] = asio.BufferSize > 0 ? $"{asio.BufferSize} smp" : "",
                    ["BufferRange"] = (asio.MinBuffer > 0 || asio.MaxBuffer > 0) ? $"{asio.MinBuffer}–{asio.MaxBuffer} smp" : "",
                    ["LatencyMs"] = bufMs > 0 ? $"{bufMs:0.0} ms" : "",
                    ["InLatency"] = asio.InputLatencyFrames > 0 ? $"{asio.InputLatencyFrames} f" : "",
                    ["OutLatency"] = asio.OutputLatencyFrames > 0 ? $"{asio.OutputLatencyFrames} f" : "",
                    ["ProbeError"] = asio.ProbeError,
                    ["MappedEndpointId"] = asio.MappedEndpointId,
                    ["MappedCaptureEndpointId"] = asio.MappedCaptureEndpointId,
                    ["InChannels"] = string.Join("|", asio.InputChannelNames),
                    ["OutChannels"] = string.Join("|", asio.OutputChannelNames),
                    ["RelatedEndpoints"] = asio.RelatedEndpointIds.Count.ToString(),
                    ["RelatedDrivers"] = asio.RelatedKernelDeviceIds.Count.ToString()
                }
            });
            if (exists && !string.IsNullOrEmpty(asio.ProbeError))
            {
                aNode.HealthIssues.Add($"ASIO probe failed: {asio.ProbeError}");
                if (aNode.HealthLevel != "error") aNode.HealthLevel = "warn";
            }
            if (asio.SampleRate > 0 && !string.IsNullOrEmpty(asio.MappedEndpointId) && epById.TryGetValue(asio.MappedEndpointId, out var pairedEp))
            {
                var epFmt = pairedEp.DeviceFormat ?? pairedEp.MixFormat;
                if (epFmt != null && Math.Abs(epFmt.SampleRate - asio.SampleRate) > 1.0)
                {
                    aNode.HealthIssues.Add($"ASIO SR mismatch: {asio.SampleRate:0} Hz ≠ '{pairedEp.FriendlyName}' ({epFmt.SampleRate} Hz)");
                    if (aNode.HealthLevel != "error") aNode.HealthLevel = "warn";
                }
            }
            if (!string.IsNullOrEmpty(asio.MappedEndpointId) && nodesById.ContainsKey($"ep:{asio.MappedEndpointId}"))
                AddEdge(asioId, $"ep:{asio.MappedEndpointId}", "Render", "ASIO Out → Virtual Strip", false, false, "ApiToEndpoint");
            if (!string.IsNullOrEmpty(asio.MappedCaptureEndpointId) && nodesById.ContainsKey($"ep:{asio.MappedCaptureEndpointId}"))
                AddEdge($"ep:{asio.MappedCaptureEndpointId}", asioId, "Capture", "Bus → ASIO In", false, false, "EndpointToApi");
            foreach (string kdId in asio.RelatedKernelDeviceIds)
                AddEdge(asioId, $"drv:{kdId}", "Bidirectional", "ASIO Direct", false, false, "AsioToDriver");
        }

        foreach (var midi in snap.LegacyApis.MidiOutDevices.Concat(snap.LegacyApis.MidiInDevices))
        {
            AddOrGetNode(new GraphNode
            {
                Id = $"midi:{midi.Direction}:{midi.DeviceId}",
                Layer = 1,
                LayerName = "Client Audio APIs",
                Category = "MIDI",
                Flow = midi.Direction == "MidiOut" ? "Render" : "Capture",
                Title = midi.Name,
                Subtitle = $"{midi.Direction}[{midi.DeviceId}] · {midi.Technology}",
                Badge = "MIDI",
                State = "Active",
                RefType = "Midi",
                RefId = $"{midi.Direction}:{midi.DeviceId}",
                Metrics = new Dictionary<string, string>
                {
                    ["Direction"] = midi.Direction,
                    ["DeviceId"] = midi.DeviceId.ToString(),
                    ["Technology"] = midi.Technology,
                    ["Voices"] = midi.Voices > 0 ? midi.Voices.ToString() : "",
                    ["Notes"] = midi.Notes > 0 ? midi.Notes.ToString() : "",
                    ["Version"] = midi.DriverVersion,
                    ["MfrProd"] = $"{midi.ManufacturerId} / {midi.ProductId}",
                    ["MappedPnpId"] = midi.MappedPnpId
                }
            });
        }

        // Precompute active unmuted session counts per endpoint so we can truthfully detect
        // when Windows reports ch=0 on a session meter (e.g. Spotify on virtual/MSIX streams)
        // while the endpoint itself carries live audio from that SINGLE active unmuted session.
        var activeUnmutedByEp = snap.Sessions
            .Where(s => s.State == "Active" && !s.IsMuted)
            .GroupBy(s => s.EndpointId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        // 4. Layer 0: ALL real Windows Applications & Audio Sessions (nothing filtered here; UI toggles control visibility)
        foreach (var sess in snap.Sessions)
        {
            bool isSelf = sess.ProcessId == Environment.ProcessId ||
                          string.Equals(sess.ProcessName, "AudioRouteMap", StringComparison.OrdinalIgnoreCase);
            bool isSys = sess.IsSystemSounds || sess.ProcessId == 0;
            epById.TryGetValue(sess.EndpointId, out var targetEp);
            float epPeak = targetEp?.PeakMeter?.MasterPeak ?? 0f;
            bool epHasLive = epPeak > LiveSignalThreshold;

            bool singleUnmeteredSource =
                !sess.HasSessionMeter &&
                sess.State == "Active" &&
                !sess.IsMuted &&
                sess.VolumeScalar > 0.001f &&
                epHasLive &&
                activeUnmutedByEp.TryGetValue(sess.EndpointId, out var activeList) &&
                activeList.Count == 1;

            float effectivePeak = sess.PeakLevel > LiveSignalThreshold
                ? sess.PeakLevel
                : (singleUnmeteredSource ? epPeak : 0f);
            bool liveAudio = !sess.IsMuted && effectivePeak > LiveSignalThreshold;
            bool isActive = liveAudio || sess.State == "Active";

            string appNodeId = $"app:{sess.Key}";
            string activeApi = string.IsNullOrWhiteSpace(sess.ActiveApi) ? "WASAPI" : sess.ActiveApi;
            string legacyList = sess.LoadedLegacyDlls != null && sess.LoadedLegacyDlls.Count > 0
                ? string.Join(", ", sess.LoadedLegacyDlls)
                : "";
            string apiList = string.Join(", ", sess.DetectedAudioApis);
            string volStr = sess.IsMuted ? "MUTED" : $"Vol {Math.Round(sess.VolumeScalar * 100)}%";
            string peakMetric = singleUnmeteredSource
                ? $"{FormatDbfs(effectivePeak)} (via endpoint meter; per-session meter reported 0ch)"
                : FormatDbfs(sess.PeakLevel);

            string shortEp = sess.EndpointName;
            int epParen = shortEp.IndexOf(" (", StringComparison.Ordinal);
            if (epParen > 0) shortEp = shortEp[..epParen].Trim();
            string dirArrow = sess.DataFlow == "Capture" ? "←" : "→";
            string appTitle = !string.IsNullOrWhiteSpace(sess.FriendlyAppName) ? sess.FriendlyAppName : sess.ProcessName;

            string appBadge = isSelf ? "SELF"
                : (sess.IsMuted ? "MUTED"
                : (liveAudio ? "LIVE"
                : (sess.State.Equals("Active", StringComparison.OrdinalIgnoreCase) ? "OPEN"
                : sess.State.ToUpperInvariant())));

            if (string.IsNullOrEmpty(sess.IconDataUrl) && !isSys && !string.IsNullOrEmpty(sess.ExePath))
                sess.IconDataUrl = ProcessInspector.TryGetAppIconDataUrl(sess.ExePath);

            var appMetrics = new Dictionary<string, string>
            {
                ["PID"] = sess.ProcessId.ToString(),
                ["Process"] = sess.ProcessName,
                ["ActiveAPI"] = activeApi,
                ["APIs"] = activeApi,
                ["LoadedDLLs"] = legacyList,
                ["Endpoint"] = sess.EndpointName,
                ["EndpointShort"] = shortEp,
                ["Volume"] = volStr,
                ["VolPct"] = Math.Round(sess.VolumeScalar * 100).ToString(),
                ["Muted"] = sess.IsMuted ? "true" : "false",
                ["Peak"] = peakMetric,
                ["IsSelf"] = isSelf ? "true" : "false",
                ["IsSystemSounds"] = isSys ? "true" : "false",
                ["SingleUnmetered"] = singleUnmeteredSource ? "true" : "false",
                ["RoutePending"] = sess.RoutePendingRestart ? "true" : "false"
            };
            if (sess.ChannelPeaks != null && sess.ChannelPeaks.Count >= 2)
            {
                appMetrics["PeakL"] = sess.ChannelPeaks[0].ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture);
                appMetrics["PeakR"] = sess.ChannelPeaks[1].ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture);
            }
            if (!string.IsNullOrWhiteSpace(sess.WindowTitle) &&
                !sess.WindowTitle.Equals(appTitle, StringComparison.OrdinalIgnoreCase) &&
                !sess.WindowTitle.Equals(sess.ProcessName, StringComparison.OrdinalIgnoreCase))
            {
                appMetrics["WindowTitle"] = sess.WindowTitle;
            }

            var appNode = AddOrGetNode(new GraphNode
            {
                Id = appNodeId,
                Layer = 0,
                LayerName = "Applications",
                Category = "App",
                Flow = sess.DataFlow,
                Title = appTitle,
                Subtitle = $"{dirArrow} {shortEp} · PID {sess.ProcessId} · {activeApi}",
                Badge = appBadge,
                State = sess.State,
                IsActiveSignal = isActive,
                HasLiveAudio = liveAudio,
                PeakLevel = effectivePeak,
                RefType = "Session",
                RefId = sess.Key,
                Metrics = appMetrics
            });

            if (sess.RoutePendingRestart)
            {
                appNode.HealthIssues.Add($"Route change pending — restart '{appTitle}' to move stream from '{shortEp}'");
                if (appNode.HealthLevel != "error") appNode.HealthLevel = "warn";
            }
            if (sess.IsMuted && sess.State == "Active")
            {
                appNode.HealthIssues.Add($"App is MUTED while session is open on '{shortEp}'");
                if (appNode.HealthLevel != "error") appNode.HealthLevel = "warn";
            }
            else if (!sess.IsMuted && sess.VolumeScalar <= 0.001f && sess.State == "Active")
            {
                appNode.HealthIssues.Add($"App volume is 0% while session is open on '{shortEp}'");
                if (appNode.HealthLevel != "error") appNode.HealthLevel = "warn";
            }

            // Connect through ONE primary WASAPI API hub node (avoids false 3-way parallel splits for apps that load winmm/dsound DLLs)
            string wasapiHubId = $"wasapi:{sess.DataFlow}:{sess.EndpointId}";
            bool hubHasLive = liveAudio || (epHasLive && activeUnmutedByEp.TryGetValue(sess.EndpointId, out var hubAct) && hubAct.Count > 0);
            string wasapiModeLbl = targetEp?.IsExclusiveInUse == true ? "Exclusive/KS"
                : (targetEp?.SupportsEventDriven == true ? "Shared/Event"
                : (targetEp?.SupportsEventDriven == false ? "Shared/Timer" : "Shared"));
            string modeShort = targetEp?.IsExclusiveInUse == true ? "EXCL"
                : (targetEp?.SupportsEventDriven == true ? "EVT"
                : (targetEp?.SupportsEventDriven == false ? "TMR" : "SHR"));
            string mixFmtShort = targetEp?.MixFormat != null
                ? $"{targetEp.MixFormat.SampleRate / 1000.0:0.#}k/{targetEp.MixFormat.BitsPerSample}b"
                : "";
            string periodShort = targetEp?.Latency != null
                ? (targetEp.Latency.CurrentEnginePeriodMs > 0 ? $"{targetEp.Latency.CurrentEnginePeriodMs:0.#}ms" : $"{targetEp.Latency.DefaultDevicePeriodMs:0.#}ms")
                : "";
            var hubNode = AddOrGetNode(new GraphNode
            {
                Id = wasapiHubId,
                Layer = 1,
                LayerName = "Client Audio APIs",
                Category = "WASAPI",
                Flow = sess.DataFlow,
                Title = shortEp,
                Subtitle = string.Join(" · ", new[] { $"WASAPI {modeShort}", mixFmtShort, periodShort }.Where(x => !string.IsNullOrEmpty(x))),
                Badge = hubHasLive ? "LIVE" : (targetEp?.IsExclusiveInUse == true ? "EXCL" : (isActive ? "OPEN" : "IDLE")),
                State = "Active",
                IsActiveSignal = isActive,
                HasLiveAudio = hubHasLive,
                PeakLevel = epPeak > LiveSignalThreshold ? epPeak : effectivePeak,
                RefType = "WasapiHub",
                RefId = $"{sess.DataFlow}|{sess.EndpointId}",
                Metrics = new Dictionary<string, string>
                {
                    ["PrimaryAPI"] = "WASAPI (AudioSes.dll)",
                    ["Mode"] = wasapiModeLbl,
                    ["ModeShort"] = modeShort,
                    ["Endpoint"] = sess.EndpointName,
                    ["EndpointId"] = sess.EndpointId,
                    ["MixFmt"] = mixFmtShort,
                    ["Period"] = periodShort,
                    ["AppCount"] = "0",
                    ["LiveCount"] = "0",
                    ["LoadedDLLs"] = "",
                    ["AttachedApps"] = ""
                }
            });
            // Prefer real post-session-volume endpoint meter (matches Stage 2 dBFS exactly) instead of pre-vol session peaks!
            if (epPeak > LiveSignalThreshold)
                hubNode.PeakLevel = epPeak;
            // Accumulate honest per-hub app count, live count, attached app list, and process-wide legacy DLLs separately
            int prevApps = int.TryParse(hubNode.Metrics.GetValueOrDefault("AppCount"), out var pa) ? pa : 0;
            int prevLive = int.TryParse(hubNode.Metrics.GetValueOrDefault("LiveCount"), out var pl) ? pl : 0;
            hubNode.Metrics["AppCount"] = (prevApps + 1).ToString();
            if (liveAudio) hubNode.Metrics["LiveCount"] = (prevLive + 1).ToString();
            if (targetEp?.SupportsEventDriven == false && isActive && targetEp?.IsExclusiveInUse != true)
            {
                string tmrMsg = "WASAPI hub using Timer-driven fallback (higher jitter than Event-driven)";
                if (!hubNode.HealthIssues.Contains(tmrMsg, StringComparer.OrdinalIgnoreCase))
                    hubNode.HealthIssues.Add(tmrMsg);
                if (hubNode.HealthLevel != "error") hubNode.HealthLevel = "warn";
            }
            var appListSet = new List<string>();
            if (!string.IsNullOrWhiteSpace(hubNode.Metrics["AttachedApps"]))
                appListSet.AddRange(hubNode.Metrics["AttachedApps"].Split('|', StringSplitOptions.RemoveEmptyEntries));
            string appEntry = $"{appTitle} (PID {sess.ProcessId}){(sess.IsMuted ? " [M]" : (liveAudio ? " [LIVE]" : ""))}";
            if (!appListSet.Contains(appEntry, StringComparer.OrdinalIgnoreCase)) appListSet.Add(appEntry);
            hubNode.Metrics["AttachedApps"] = string.Join("|", appListSet);

            var legacySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(hubNode.Metrics["LoadedDLLs"]))
                foreach (var d in hubNode.Metrics["LoadedDLLs"].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    legacySet.Add(d);
            if (sess.LoadedLegacyDlls != null)
                foreach (var d in sess.LoadedLegacyDlls) legacySet.Add(d);
            hubNode.Metrics["LoadedDLLs"] = string.Join(", ", legacySet.OrderBy(x => x));

            int totalHubApps = prevApps + 1;
            int totalHubLive = prevLive + (liveAudio ? 1 : 0);
            string appCntBit = totalHubApps == 1 ? "1 app" : $"{totalHubApps} apps";
            if (totalHubLive > 0) appCntBit += $" ({totalHubLive} live)";
            hubNode.Subtitle = string.Join(" · ", new[] { $"WASAPI {modeShort}", mixFmtShort, periodShort, appCntBit }.Where(x => !string.IsNullOrEmpty(x)));
            hubNode.Badge = hubNode.HasLiveAudio ? "LIVE" : (targetEp?.IsExclusiveInUse == true ? "EXCL" : (hubNode.IsActiveSignal ? "OPEN" : "IDLE"));

            if (sess.DataFlow == "Render")
            {
                AddEdge(appNodeId, wasapiHubId, "Render", "WASAPI", isActive, liveAudio, "SessionToApi");
                AddEdge(wasapiHubId, $"ep:{sess.EndpointId}", "Render", wasapiModeLbl, isActive, hubHasLive, "ApiToEndpoint");

                // Also emit transparent Loaded-DLL reference links to matching MME / DirectSound nodes
                // (tagged "LoadedApiRef" so the UI can explicitly toggle them on/off — never silently discarded!)
                if (sess.DetectedAudioApis.Contains("MME", StringComparer.OrdinalIgnoreCase))
                {
                    var mmeOut = snap.LegacyApis.WaveOutDevices.FirstOrDefault(w => w.MappedEndpointId.Equals(sess.EndpointId, StringComparison.OrdinalIgnoreCase));
                    if (mmeOut != null)
                        AddEdge(appNodeId, $"mme:out:{mmeOut.DeviceId}", "Render", "MME DLL loaded", false, false, "LoadedApiRef");
                }
                if (sess.DetectedAudioApis.Contains("DirectSound", StringComparer.OrdinalIgnoreCase))
                {
                    var dsOut = snap.LegacyApis.DirectSoundRender.FirstOrDefault(d => d.MappedEndpointId.Equals(sess.EndpointId, StringComparison.OrdinalIgnoreCase));
                    if (dsOut != null)
                        AddEdge(appNodeId, $"ds:out:{dsOut.Guid}", "Render", "DSound DLL loaded", false, false, "LoadedApiRef");
                }
            }
            else
            {
                AddEdge($"ep:{sess.EndpointId}", wasapiHubId, "Capture", wasapiModeLbl, isActive, hubHasLive, "EndpointToApi");
                AddEdge(wasapiHubId, appNodeId, "Capture", "WASAPI", isActive, liveAudio, "ApiToSession");

                if (sess.DetectedAudioApis.Contains("MME", StringComparer.OrdinalIgnoreCase))
                {
                    var mmeIn = snap.LegacyApis.WaveInDevices.FirstOrDefault(w => w.MappedEndpointId.Equals(sess.EndpointId, StringComparison.OrdinalIgnoreCase));
                    if (mmeIn != null)
                        AddEdge($"mme:in:{mmeIn.DeviceId}", appNodeId, "Capture", "MME DLL loaded", false, false, "LoadedApiRef");
                }
                if (sess.DetectedAudioApis.Contains("DirectSound", StringComparer.OrdinalIgnoreCase))
                {
                    var dsIn = snap.LegacyApis.DirectSoundCapture.FirstOrDefault(d => d.MappedEndpointId.Equals(sess.EndpointId, StringComparison.OrdinalIgnoreCase));
                    if (dsIn != null)
                        AddEdge($"ds:in:{dsIn.Guid}", appNodeId, "Capture", "DSound DLL loaded", false, false, "LoadedApiRef");
                }
            }
        }

        // 5. Virtual DSP Routers (Voicemeeter Potato / Banana / Standard Strip -> Bus -> Output Hardware)
        foreach (var router in snap.VirtualRouters)
        {
            foreach (var bus in router.Buses)
            {
                if (string.IsNullOrWhiteSpace(bus.DeviceName) && string.IsNullOrWhiteSpace(bus.TargetEndpointId))
                    continue;

                var feedingStrips = router.Strips
                    .Where(st => st.RoutedBuses.Contains(bus.BusId, StringComparer.OrdinalIgnoreCase) &&
                                 !string.IsNullOrWhiteSpace(st.SourceEndpointId))
                    .ToList();

                if (feedingStrips.Count == 0 && (bus.Kind == "Virtual" || string.IsNullOrWhiteSpace(bus.TargetEndpointId)))
                    continue;

                string busNodeId = $"vm:{router.ProcessId}:{bus.BusId}";
                // Strictly measured live audio on this bus (no cross-strip guessing!)
                bool busHasAudio = bus.PeakLevel > LiveSignalThreshold;
                bool busActive = busHasAudio || feedingStrips.Any(st =>
                    st.PeakLevel > LiveSignalThreshold ||
                    activeEpIds.Contains(st.SourceEndpointId));

                bool busSignal = !bus.IsMuted && busActive;
                bool busLive = !bus.IsMuted && busHasAudio;
                string busFlow = bus.Kind == "Virtual" ? "Capture" : "Render";

                string stripNames = feedingStrips.Count > 0
                    ? string.Join(", ", feedingStrips.Select(s => s.Name.Replace("Voicemeeter ", "VM ")))
                    : "No Strips Routed";
                string gainTxt = bus.IsMuted ? "MUTED" : $"{bus.GainDb:+0.#;-0.#;0}dB";
                string peakTxt = busLive ? $" · {FormatDbfs(bus.PeakLevel)}" : "";
                string stripCntTxt = feedingStrips.Count == 1 ? "1 strip" : $"{feedingStrips.Count} strips";

                string busTargetShort = bus.DeviceName;
                int btParen = busTargetShort.IndexOf(" (", StringComparison.Ordinal);
                if (btParen > 0) busTargetShort = busTargetShort[..btParen].Trim();
                busTargetShort = busTargetShort.Replace("Voicemeeter ", "").Trim();
                if (string.IsNullOrWhiteSpace(busTargetShort)) busTargetShort = bus.BusId;

                string shortMode = bus.DriverMode switch
                {
                    "Virtual Driver" => "VIRT",
                    "" => "DSP",
                    _ => bus.DriverMode.ToUpperInvariant()
                };
                string srTxt = bus.SampleRate > 0 ? $"{bus.SampleRate / 1000.0:0.#}kHz" : "";

                AddOrGetNode(new GraphNode
                {
                    Id = busNodeId,
                    Layer = 3,
                    LayerName = "APO / DSP / Plugins",
                    Category = "RouterBus",
                    Flow = busFlow,
                    Title = $"{router.Edition.Replace("Voicemeeter ", "VM ")} {bus.BusId} → {busTargetShort}",
                    Subtitle = string.Join(" · ", new[] { srTxt, gainTxt, stripCntTxt }.Where(x => !string.IsNullOrEmpty(x))) + peakTxt,
                    Badge = string.IsNullOrWhiteSpace(bus.DriverMode) ? "DSP" : shortMode,
                    State = bus.IsMuted ? "Disabled" : "Active",
                    IsActiveSignal = busSignal,
                    HasLiveAudio = busLive,
                    PeakLevel = bus.PeakLevel,
                    RefType = "RouterBus",
                    RefId = $"{router.ProcessId}|{bus.BusId}",
                    Metrics = new Dictionary<string, string>
                    {
                        ["Router"] = $"{router.Edition} (PID {router.ProcessId})",
                        ["Bus"] = bus.BusId,
                        ["Kind"] = bus.Kind,
                        ["Target"] = bus.DeviceName,
                        ["DriverMode"] = bus.DriverMode,
                        ["SampleRate"] = bus.SampleRate > 0 ? $"{bus.SampleRate} Hz" : "",
                        ["Gain"] = $"{bus.GainDb:+0.#;-0.#;0} dB",
                        ["GainDb"] = bus.GainDb.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture),
                        ["Muted"] = bus.IsMuted ? "true" : "false",
                        ["Peak"] = FormatDbfs(bus.PeakLevel),
                        ["PeakL"] = bus.PeakL.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture),
                        ["PeakR"] = bus.PeakR.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture),
                        ["StripCount"] = feedingStrips.Count.ToString(),
                        ["Inputs"] = stripNames
                    }
                });

                foreach (var st in feedingStrips)
                {
                    // Strictly measured strip level (VBVMR_GetLevel on this exact strip!)
                    bool stLive = !bus.IsMuted && !st.IsMuted && st.PeakLevel > LiveSignalThreshold;
                    bool stActive = stLive || (!bus.IsMuted && !st.IsMuted &&
                        activeEpIds.Contains(st.SourceEndpointId));

                    string stGain = st.IsMuted ? "MUTED" : $"{st.GainDb:+0.#;-0.#;0}dB";
                    AddEdge($"ep:{st.SourceEndpointId}", busNodeId, "Render", $"{st.Name} ({stGain}) → {bus.BusId}", stActive, stLive, "RouterIn");
                }

                if (!string.IsNullOrEmpty(bus.TargetEndpointId))
                {
                    string targetKs = $"ks:{bus.TargetEndpointId}";
                    string edgeLbl = string.IsNullOrEmpty(bus.DriverMode) ? "Direct Out" : $"{bus.DriverMode} Direct";
                    if (nodesById.ContainsKey(targetKs))
                    {
                        AddEdge(busNodeId, targetKs, "Render", edgeLbl, busSignal, busLive, "RouterOut");
                        // Virtual bus B1..B3 outputs feed Capture endpoints: direction is drv -> ks (NOT ks -> drv!)
                        if (bus.Kind == "Virtual" && !string.IsNullOrEmpty(bus.TargetKernelDeviceId))
                            AddEdge($"drv:{bus.TargetKernelDeviceId}", targetKs, "Capture", bus.BusId, busSignal, busLive, "RouterOut");
                    }
                    else
                        AddEdge(busNodeId, $"ep:{bus.TargetEndpointId}", "Render", edgeLbl, busSignal, busLive, "RouterOut");

                    if (busSignal)
                    {
                        ActivateNode(targetKs, busLive);
                        if (bus.Kind == "Virtual")
                        {
                            string capEpNode = $"ep:{bus.TargetEndpointId}";
                            ActivateNode(capEpNode, busLive);
                            if (busLive && nodesById.TryGetValue(capEpNode, out var capNode) && bus.PeakLevel > capNode.PeakLevel)
                                capNode.PeakLevel = bus.PeakLevel;
                        }
                        foreach (var e in graph.Edges.Where(x => x.FromId == targetKs))
                        {
                            e.IsActiveSignal = true;
                            if (busLive) e.HasLiveAudio = true;
                        }
                        if (!string.IsNullOrEmpty(bus.TargetKernelDeviceId))
                        {
                            string drvId = $"drv:{bus.TargetKernelDeviceId}";
                            string hwId = $"hw:{bus.TargetKernelDeviceId}";
                            ActivateNode(drvId, busLive);
                            ActivateNode(hwId, busLive);
                            foreach (var e in graph.Edges.Where(x => x.FromId == drvId && x.ToId == hwId))
                            {
                                e.IsActiveSignal = true;
                                if (busLive) e.HasLiveAudio = true;
                            }
                        }
                    }
                }
                else if (!string.IsNullOrEmpty(bus.TargetKernelDeviceId))
                {
                    string drvId = $"drv:{bus.TargetKernelDeviceId}";
                    string hwId = $"hw:{bus.TargetKernelDeviceId}";
                    AddEdge(busNodeId, drvId, "Render", bus.DriverMode, busSignal, busLive, "RouterOut");
                    if (busSignal)
                    {
                        ActivateNode(drvId, busLive);
                        ActivateNode(hwId, busLive);
                    }
                }
            }
        }

        // 5b. Windows "Listen to this device" (Capture -> Render loopback sidetone wires)
        var defRenderEp = snap.Endpoints.FirstOrDefault(e => e.State == "Active" && e.DataFlow == "Render" && e.IsDefaultConsole)
            ?? snap.Endpoints.FirstOrDefault(e => e.State == "Active" && e.DataFlow == "Render");
        foreach (var capEp in snap.Endpoints)
        {
            if (capEp.DataFlow != "Capture" || !capEp.ListenEnabled) continue;
            var tgtEp = !string.IsNullOrWhiteSpace(capEp.ListenTargetEndpointId)
                ? (epById.TryGetValue(capEp.ListenTargetEndpointId, out var matched) ? matched : null)
                : defRenderEp;
            if (tgtEp == null) continue;
            float micPeak = capEp.PeakMeter?.MasterPeak ?? 0f;
            bool micLive = capEp.State == "Active" && capEp.Volume?.IsMuted != true && micPeak > LiveSignalThreshold;
            bool micAct = capEp.State == "Active" && capEp.Volume?.IsMuted != true;
            string tgtLabel = string.IsNullOrWhiteSpace(capEp.ListenTargetEndpointId)
                ? $"Listen → Default ({tgtEp.FriendlyName})"
                : $"Listen → {tgtEp.FriendlyName}";
            AddEdge($"ep:{capEp.Id}", $"ep:{tgtEp.Id}", "Bidirectional", tgtLabel, micAct, micLive, "ListenThrough");
            if (nodesById.TryGetValue($"ep:{capEp.Id}", out var cn))
            {
                cn.Metrics["ListenTo"] = tgtEp.FriendlyName;
                cn.Metrics["ListenEnabled"] = "true";
            }
            if (tgtEp.State != "Active")
            {
                if (nodesById.TryGetValue($"ep:{capEp.Id}", out var nd))
                {
                    string msg = $"Listen target '{tgtEp.FriendlyName}' is {tgtEp.State}";
                    if (!nd.HealthIssues.Contains(msg, StringComparer.OrdinalIgnoreCase)) nd.HealthIssues.Add(msg);
                    if (nd.HealthLevel != "error") nd.HealthLevel = "warn";
                }
            }
        }

        // 6. Virtual Cable internal loopback paths (e.g. VB-Audio Virtual Cable, Hi-Fi Cable — NOT Voicemeeter VAIO)
        // Render cable endpoint(s) -> kernel driver DMA ring buffer -> Capture cable endpoint(s)
        var virtualCableLoopEdges = new List<(KernelDeviceInfo Kd, AudioEndpointInfo Ren, AudioEndpointInfo Cap, GraphEdge Edge)>();
        foreach (var kd in snap.KernelDevices)
        {
            if (!kd.IsVirtual) continue;
            string matchId = kd.MatchingDeviceId ?? "";
            string hwidAll = string.Join(" ", kd.HardwareIds);
            bool isVmVaio = matchId.Contains("VBVoicemeeterVAIO", StringComparison.OrdinalIgnoreCase) ||
                            hwidAll.Contains("VBVoicemeeterVAIO", StringComparison.OrdinalIgnoreCase) ||
                            kd.FriendlyName.Contains("Voicemeeter VAIO", StringComparison.OrdinalIgnoreCase);
            if (isVmVaio) continue;

            var connectedEps = kd.ConnectedEndpointIds
                .Select(id => epById.TryGetValue(id, out var e) ? e : null)
                .Where(e => e != null && e.State == "Active")
                .Cast<AudioEndpointInfo>()
                .ToList();
            var renEps = connectedEps.Where(e => e.DataFlow == "Render").ToList();
            var capEps = connectedEps.Where(e => e.DataFlow == "Capture").ToList();
            if (renEps.Count == 0 || capEps.Count == 0) continue;

            string drvId = $"drv:{kd.InstanceId}";
            string hwId = $"hw:{kd.InstanceId}";
            bool anyRenActive = false;
            bool anyRenLive = false;
            float maxRenPeak = 0f;

            foreach (var ren in renEps)
            {
                if (routerConsumedEpIds.Contains(ren.Id)) continue;
                float rPeak = ren.PeakMeter?.MasterPeak ?? 0f;
                bool rMuted = ren.Volume?.IsMuted == true;
                bool rLive = !rMuted && rPeak > LiveSignalThreshold;
                bool rActive = rLive || (!rMuted && activeEpIds.Contains(ren.Id));
                if (rActive) anyRenActive = true;
                if (rLive) anyRenLive = true;
                if (rPeak > maxRenPeak) maxRenPeak = rPeak;
            }

            if (anyRenActive)
            {
                ActivateNode(drvId, anyRenLive);
                ActivateNode(hwId, anyRenLive);
            }

            foreach (var cap in capEps)
            {
                string capKsId = $"ks:{cap.Id}";
                string capEpNodeId = $"ep:{cap.Id}";
                string targetId = nodesById.ContainsKey(capKsId) ? capKsId : capEpNodeId;
                float cPeak = cap.PeakMeter?.MasterPeak ?? 0f;
                bool cMuted = cap.Volume?.IsMuted == true;
                bool loopLive = !cMuted && (anyRenLive || cPeak > LiveSignalThreshold);
                bool loopActive = !cMuted && (anyRenActive || activeEpIds.Contains(cap.Id));

                var capFmt = cap.DeviceFormat ?? cap.MixFormat;
                string srInfo = capFmt != null ? $"{capFmt.SampleRate / 1000.0:0.#}kHz/{capFmt.Channels}ch" : "DMA";
                string lbl = $"Cable Loop ({srInfo})";

                // Mark existing generic DriverToTopology edge as upgraded if present, or emit dedicated VirtualCableLoop edge
                var existingDrvToCap = graph.Edges.FirstOrDefault(e => e.FromId == drvId && e.ToId == targetId && e.Kind == "DriverToTopology");
                if (existingDrvToCap != null)
                {
                    existingDrvToCap.Kind = "VirtualCableLoop";
                    existingDrvToCap.Label = lbl;
                    if (loopActive) existingDrvToCap.IsActiveSignal = true;
                    if (loopLive) existingDrvToCap.HasLiveAudio = true;
                    foreach (var ren in renEps)
                        virtualCableLoopEdges.Add((kd, ren, cap, existingDrvToCap));
                }
                else
                {
                    AddEdge(drvId, targetId, "Capture", lbl, loopActive, loopLive, "VirtualCableLoop");
                    var created = graph.Edges.LastOrDefault(e => e.FromId == drvId && e.ToId == targetId && e.Kind == "VirtualCableLoop");
                    if (created != null)
                    {
                        foreach (var ren in renEps)
                            virtualCableLoopEdges.Add((kd, ren, cap, created));
                    }
                }

                if (loopActive)
                {
                    ActivateNode(capKsId, loopLive);
                    if (nodesById.TryGetValue(capEpNodeId, out var capNode))
                    {
                        capNode.IsActiveSignal = true;
                        if (loopLive)
                        {
                            capNode.HasLiveAudio = true;
                            // Only propagate Render peak when this virtual cable has an unambiguous single active Render source
                            float peakForCap = cPeak > LiveSignalThreshold ? cPeak : (renEps.Count == 1 ? maxRenPeak : cPeak);
                            if (peakForCap > capNode.PeakLevel) capNode.PeakLevel = peakForCap;
                        }
                    }
                }
            }
        }

        // 6b. Opt-in VST & DSP Plugin Playground Nodes (Layer 3: zero nodes emitted when disabled)
        // Strictly honest metering: ONLY show LIVE DSP & output signal when the real audio engine is actively processing!
        if (snap.Plugins?.Enabled == true && snap.Plugins.Nodes.Count > 0)
        {
            var rtMap = snap.Plugins.RuntimeStates ?? new Dictionary<string, PluginRuntimeState>();

            foreach (var p in snap.Plugins.Nodes)
            {
                string pid = $"plugin:{p.Id}";
                bool isBypassed = p.Bypassed || !p.Enabled;
                bool isVst3 = p.Kind.Equals("VST3", StringComparison.OrdinalIgnoreCase);
                rtMap.TryGetValue(p.Id, out var rt);
                bool engineRunning = rt?.IsRunning == true;
                string rtStatus = rt?.Status ?? "STOPPED";
                bool hasError = rtStatus == "ERROR";

                string gainTxt = $"{p.GainDb:+0.#;-0.#;0} dB";
                string wetTxt = $"{Math.Round(p.WetDry * 100)}% wet";
                string kindLbl = isVst3 ? "VST3"
                    : p.Kind.Equals("VST2", StringComparison.OrdinalIgnoreCase) ? "VST2"
                    : "DSP FX";

                string badge = engineRunning
                    ? (isBypassed ? "BYPASS" : "LIVE DSP")
                    : (hasError ? "ERROR" : (isBypassed ? "BYPASSED" : "STOPPED"));

                string subtitle = engineRunning
                    ? $"{kindLbl} · {rt!.SampleRate / 1000.0:0.#}kHz · {rt.LatencyMs:0.#}ms · {rt.CpuPct:0.#}% CPU"
                    : (hasError
                        ? $"{kindLbl} · Engine stopped (click for details)"
                        : $"{kindLbl} · {p.ProcessorType} · {gainTxt} · {wetTxt} · Stopped");

                float outPeak = engineRunning ? rt!.OutputPeak : 0f;
                bool liveOut = engineRunning && !isBypassed && outPeak > LiveSignalThreshold;

                var metrics = new Dictionary<string, string>
                {
                    ["Format"] = kindLbl,
                    ["Type"] = p.ProcessorType,
                    ["Gain"] = gainTxt,
                    ["Wet/Dry"] = wetTxt,
                    ["Bypassed"] = isBypassed ? "true" : "false",
                    ["EngineStatus"] = rtStatus,
                    ["EngineRunning"] = engineRunning ? "true" : "false",
                    ["InputPeak"] = engineRunning ? FormatDbfs(rt!.InputPeak) : "—",
                    ["OutputPeak"] = engineRunning ? FormatDbfs(outPeak) : "—",
                    ["Path"] = p.PluginPath,
                    ["Input"] = p.InputSourceId,
                    ["Output"] = p.OutputTargetId
                };
                if (engineRunning)
                {
                    metrics["SampleRate"] = $"{rt!.SampleRate} Hz";
                    metrics["Latency"] = $"{rt.LatencyMs:0.#} ms ({rt.BufferFrames}f)";
                    metrics["CPU"] = $"{rt.CpuPct:0.##}%";
                    metrics["Xruns"] = rt.Xruns.ToString();
                }
                if (!string.IsNullOrWhiteSpace(rt?.Error))
                    metrics["EngineError"] = rt!.Error;

                var node = AddOrGetNode(new GraphNode
                {
                    Id = pid,
                    Layer = 3,
                    LayerName = "APO / DSP / Plugins",
                    Category = "Plugin",
                    Flow = "Bidirectional",
                    Title = p.Name,
                    Subtitle = subtitle,
                    Badge = badge,
                    State = engineRunning ? (isBypassed ? "Disabled" : "Active") : (hasError ? "Unplugged" : "Inactive"),
                    IsActiveSignal = engineRunning,
                    HasLiveAudio = liveOut,
                    PeakLevel = outPeak,
                    RefType = "PluginNode",
                    RefId = p.Id,
                    HealthLevel = hasError ? "error" : "",
                    Metrics = metrics
                });
                if (hasError && !string.IsNullOrWhiteSpace(rt?.Error))
                    node.HealthIssues.Add(rt.Error);
            }

            // Second pass: connect honest wires (real DSP flow when running; dashed patchbay when stopped!)
            foreach (var p in snap.Plugins.Nodes)
            {
                string pid = $"plugin:{p.Id}";
                bool isBypassed = p.Bypassed || !p.Enabled;
                rtMap.TryGetValue(p.Id, out var rt);
                bool engineRunning = rt?.IsRunning == true;
                bool inLive = engineRunning && rt!.InputPeak > LiveSignalThreshold;
                bool outLive = engineRunning && !isBypassed && rt!.OutputPeak > LiveSignalThreshold;

                static string ResolveGraphNodeId(string rawId, Dictionary<string, GraphNode> map)
                {
                    if (string.IsNullOrWhiteSpace(rawId)) return "";
                    if (map.ContainsKey(rawId)) return rawId;
                    if (rawId.StartsWith("asio:", StringComparison.OrdinalIgnoreCase))
                    {
                        int inIdx = rawId.LastIndexOf(":in:", StringComparison.OrdinalIgnoreCase);
                        int outIdx = rawId.LastIndexOf(":out:", StringComparison.OrdinalIgnoreCase);
                        string baseId = inIdx > 0 ? rawId[..inIdx] : (outIdx > 0 ? rawId[..outIdx] : rawId);
                        if (map.ContainsKey(baseId)) return baseId;
                    }
                    return "";
                }

                static string FormatPluginChTag(int count, int offset, List<int>? map)
                {
                    int n = Math.Clamp(count > 0 ? count : 2, 1, 8);
                    if (map != null && map.Count > 0)
                        return $"Ch {string.Join(",", map.Take(n).Select(c => c + 1))}";
                    return n == 1 ? $"Ch {offset + 1}" : $"Ch {offset + 1}-{offset + n}";
                }
                string inChTag = FormatPluginChTag(p.InputChannels, p.InputChannelOffset, p.InputChannelMap);
                string outChTag = FormatPluginChTag(p.OutputChannels, p.OutputChannelOffset, p.OutputChannelMap);
                string srcGraphId = ResolveGraphNodeId(p.InputSourceId, nodesById);
                if (!string.IsNullOrEmpty(srcGraphId))
                {
                    string inLbl = engineRunning ? (isBypassed ? $"Bypass In ({inChTag})" : $"Live In ({inChTag})") : $"Patched ({inChTag})";
                    AddEdge(srcGraphId, pid, "Bidirectional", inLbl, engineRunning, inLive, "PluginIn");
                }

                string dstGraphId = ResolveGraphNodeId(p.OutputTargetId, nodesById);
                if (!string.IsNullOrEmpty(dstGraphId))
                {
                    string outLbl = engineRunning ? (isBypassed ? $"Bypass Out ({outChTag})" : $"Live DSP Out ({outChTag})") : $"Patched ({outChTag})";
                    AddEdge(pid, dstGraphId, "Bidirectional", outLbl, engineRunning, outLive, "PluginOut");
                }
            }
        }

        // 7. Universal Health & Mismatch Diagnostics pass
        RunHealthDiagnostics(snap, graph, nodesById, epById, kernelById, activeUnmutedByEp, virtualCableLoopEdges);

        // 8. 0 dBFS / Clipping / HOT ceiling checks across ALL live metered nodes (Apps, Endpoints, VM Buses, VST/DSP Plugins)
        const float ClipThreshold = 0.985f; // >= -0.13 dBFS (hits clean digital ceiling)
        const float HotThreshold = 0.89f;   // >= -1.0 dBFS (approaching clean limit)
        foreach (var n in graph.Nodes)
        {
            if (n.Category is not ("App" or "EndpointRender" or "EndpointCapture" or "RouterBus" or "Plugin")) continue;
            if (n.PeakLevel >= ClipThreshold)
            {
                string clipMsg = $"CLIPPING / 0 dBFS limit reached ({FormatDbfs(n.PeakLevel)}) — reduce gain or volume to prevent distortion";
                if (!n.HealthIssues.Contains(clipMsg, StringComparer.OrdinalIgnoreCase))
                    n.HealthIssues.Insert(0, clipMsg);
                n.HealthLevel = "error";
                n.Metrics["ClipState"] = "CLIP";
            }
            else if (n.PeakLevel >= HotThreshold)
            {
                string hotMsg = $"Near 0 dBFS clean limit ({FormatDbfs(n.PeakLevel)}) — leave ~1 dB headroom";
                if (!n.HealthIssues.Contains(hotMsg, StringComparer.OrdinalIgnoreCase))
                    n.HealthIssues.Add(hotMsg);
                if (n.HealthLevel != "error") n.HealthLevel = "warn";
                n.Metrics["ClipState"] = "HOT";
            }
        }

        // Check missing ASIO DLLs & plugin Xruns / high CPU
        foreach (var asio in snap.LegacyApis.AsioDrivers)
        {
            bool exists = asio.DriverExists || (!string.IsNullOrEmpty(asio.DllPath) && System.IO.File.Exists(asio.DllPath));
            if (!exists && nodesById.TryGetValue($"asio:{asio.Name}", out var aNode))
            {
                string msg = $"Missing ASIO DLL: {asio.DllPath} — reinstall or remove stale registry entry";
                if (!aNode.HealthIssues.Contains(msg, StringComparer.OrdinalIgnoreCase)) aNode.HealthIssues.Add(msg);
                aNode.HealthLevel = "error";
            }
        }
        if (snap.Plugins?.Enabled == true && snap.Plugins.RuntimeStates != null)
        {
            foreach (var (pid, rt) in snap.Plugins.RuntimeStates)
            {
                if (!nodesById.TryGetValue($"plugin:{pid}", out var pNode)) continue;
                if (rt.IsRunning && rt.Xruns > 0)
                {
                    string msg = $"DSP buffer underruns/overruns: {rt.Xruns} XRUNs — increase buffer size to stop clicks/glitches";
                    if (!pNode.HealthIssues.Contains(msg, StringComparer.OrdinalIgnoreCase)) pNode.HealthIssues.Add(msg);
                    if (pNode.HealthLevel != "error") pNode.HealthLevel = "warn";
                }
                if (rt.IsRunning && rt.CpuPct >= 75.0)
                {
                    string msg = $"High DSP CPU usage ({rt.CpuPct:0.#}%) — risk of dropouts";
                    if (!pNode.HealthIssues.Contains(msg, StringComparer.OrdinalIgnoreCase)) pNode.HealthIssues.Add(msg);
                    if (pNode.HealthLevel != "error") pNode.HealthLevel = "warn";
                }
            }
        }

        return graph;
    }

    private static void RunHealthDiagnostics(
        AudioSnapshot snap,
        AudioRoutingGraph graph,
        Dictionary<string, GraphNode> nodesById,
        Dictionary<string, AudioEndpointInfo> epById,
        Dictionary<string, KernelDeviceInfo> kernelById,
        Dictionary<string, List<AudioSessionInfo>> activeUnmutedByEp,
        List<(KernelDeviceInfo Kd, AudioEndpointInfo Ren, AudioEndpointInfo Cap, GraphEdge Edge)> cableLoops)
    {
        static void AddIssue(List<string> list, ref string level, string newLevel, string msg)
        {
            if (string.IsNullOrWhiteSpace(msg)) return;
            if (!list.Contains(msg, StringComparer.OrdinalIgnoreCase))
                list.Add(msg);
            if (newLevel == "error" || (newLevel == "warn" && level != "error"))
                level = newLevel;
        }

        void NodeIssue(string nodeId, string level, string msg)
        {
            if (!nodesById.TryGetValue(nodeId, out var n)) return;
            string cur = n.HealthLevel;
            AddIssue(n.HealthIssues, ref cur, level, msg);
            n.HealthLevel = cur;
        }

        static void EdgeIssue(GraphEdge e, string level, string msg)
        {
            string cur = e.HealthLevel;
            AddIssue(e.HealthIssues, ref cur, level, msg);
            e.HealthLevel = cur;
        }

        // A. Per-endpoint checks
        var vbDrvMismatchEps = new Dictionary<string, (long InternalSr, int Count, HashSet<uint> Rates)>(StringComparer.OrdinalIgnoreCase);
        foreach (var ep in snap.Endpoints)
        {
            if (ep.State != "Active") continue;
            string epNodeId = $"ep:{ep.Id}";
            float epPeak = ep.PeakMeter?.MasterPeak ?? 0f;
            bool hasActiveSess = activeUnmutedByEp.TryGetValue(ep.Id, out var actList) && actList.Count > 0;

            // 1. Real Sample Rate Conversion (only when Mix SR actually differs from Device SR;
            //    32-bit float mix -> 24/16-bit PCM device at the same SR is normal Windows mixer behavior)
            bool realSrc = ep.MixFormat != null && ep.DeviceFormat != null && ep.MixFormat.SampleRate != ep.DeviceFormat.SampleRate;
            bool chMismatch = ep.MixFormat != null && ep.DeviceFormat != null && ep.MixFormat.Channels != ep.DeviceFormat.Channels;
            ep.AudiodgBypassStatus = ep.IsExclusiveInUse
                ? $"Bypassed (Exclusive/KS{(string.IsNullOrWhiteSpace(ep.ExclusiveInUseBy) ? "" : $": {ep.ExclusiveInUseBy}")})"
                : (realSrc && chMismatch
                    ? $"Shared Mixer + SRC + Ch Mix ({ep.MixFormat!.Channels}ch→{ep.DeviceFormat!.Channels}ch)"
                    : (realSrc
                        ? $"Shared Mixer + SRC ({ep.MixFormat!.SampleRate / 1000.0:0.#}k→{ep.DeviceFormat!.SampleRate / 1000.0:0.#}k)"
                        : (chMismatch
                            ? $"Shared Mixer + Ch Mix ({ep.MixFormat!.Channels}ch→{ep.DeviceFormat!.Channels}ch)"
                            : "Shared Mixer (Bit-Exact SR)")));

            if (realSrc)
            {
                NodeIssue(epNodeId, "warn",
                    $"SRC active: Mix {ep.MixFormat!.SampleRate} Hz ≠ Device {ep.DeviceFormat!.SampleRate} Hz (software resampling)");
            }
            if (chMismatch)
            {
                NodeIssue(epNodeId, "warn",
                    $"Channel mismatch: Mix {ep.MixFormat!.Channels}ch ≠ Device {ep.DeviceFormat!.Channels}ch (software up/downmix)");
            }

            // 1b. Windows 11 Voice Clarity / Offload / Composite APOs active while Disable_SysFx != 1
            if (ep.DisableSysFx != true && (ep.HasVoiceClarityApo || ep.HasOffloadApos || ep.HasCompositeApos))
            {
                var fxTags = new List<string>();
                if (ep.HasVoiceClarityApo) fxTags.Add("Voice Clarity");
                if (ep.HasOffloadApos) fxTags.Add("Offload APO");
                if (ep.HasCompositeApos) fxTags.Add("Composite APO");
                NodeIssue(epNodeId, "warn",
                    $"Windows 11 effects active ({string.Join(", ", fxTags)}) — Disable_SysFx is not set to 1");
            }

            // 2. Ex.C active while Ex.A is OFF
            if (ep.IsExclusiveInUse && !ep.AllowExclusiveMode)
            {
                string by = string.IsNullOrWhiteSpace(ep.ExclusiveInUseBy) ? "unknown app" : ep.ExclusiveInUseBy;
                NodeIssue(epNodeId, "warn",
                    $"Exclusive stream active ({by}) while Allow Exclusive (Ex.A) is OFF");
            }

            // 3. Muted or 0% volume while audio/sessions are active
            if (ep.Volume?.IsMuted == true && (epPeak > LiveSignalThreshold || hasActiveSess))
            {
                NodeIssue(epNodeId, "error",
                    $"Endpoint is MUTED while {(epPeak > LiveSignalThreshold ? "live audio is present" : "active session(s) are streaming")}");
            }
            else if (ep.Volume != null && !ep.Volume.IsMuted && ep.Volume.MasterScalar <= 0.001f && hasActiveSess)
            {
                NodeIssue(epNodeId, "warn",
                    "Endpoint volume is at 0% while active session(s) are streaming (no audible sound)");
            }

            // 3b. High WASAPI engine latency warning (>= 20 ms)
            if (ep.Latency != null && ep.Latency.DefaultDevicePeriodMs >= 20.0 && hasActiveSess)
            {
                NodeIssue(epNodeId, "warn",
                    $"High latency: default period is {ep.Latency.DefaultDevicePeriodMs:0.#} ms (consider lower engine period or ASIO/Exclusive)");
            }

            // 3c. Bluetooth Hands-Free (HFP/HSP) low-bandwidth mono profile warning
            if (!string.IsNullOrWhiteSpace(ep.Topology.HardwareDeviceId) &&
                kernelById.TryGetValue(ep.Topology.HardwareDeviceId, out var btKd) &&
                btKd.Bluetooth != null &&
                (btKd.Bluetooth.ProfileName.Contains("HFP", StringComparison.OrdinalIgnoreCase) ||
                 btKd.Bluetooth.ProfileName.Contains("HSP", StringComparison.OrdinalIgnoreCase)) &&
                (epPeak > LiveSignalThreshold || hasActiveSess))
            {
                NodeIssue(epNodeId, "warn",
                    $"Bluetooth {btKd.Bluetooth.ProfileName} active (mono low-bitrate call quality) — switch to A2DP Headphones for full stereo");
            }

            // 4. VB-Audio internal SR mismatch vs endpoint DeviceFormat SR
            var vbSr = ep.DriverConfig?.Settings.FirstOrDefault(s => s.Name.EndsWith("_SR", StringComparison.OrdinalIgnoreCase));
            var devFmt = ep.DeviceFormat ?? ep.MixFormat;
            if (vbSr != null && vbSr.Value > 0 && devFmt != null && devFmt.SampleRate != (uint)vbSr.Value)
            {
                NodeIssue(epNodeId, "warn",
                    $"Sample rate mismatch: Endpoint {devFmt.SampleRate} Hz ≠ VB-Audio internal SR {vbSr.Value} Hz");
                if (!string.IsNullOrWhiteSpace(ep.Topology.HardwareDeviceId))
                {
                    if (!vbDrvMismatchEps.TryGetValue(ep.Topology.HardwareDeviceId, out var agg))
                        agg = (vbSr.Value, 0, new HashSet<uint>());
                    agg.Count++;
                    agg.Rates.Add(devFmt.SampleRate);
                    vbDrvMismatchEps[ep.Topology.HardwareDeviceId] = agg;
                }
            }
        }
        foreach (var (hwId, agg) in vbDrvMismatchEps)
        {
            string ratesStr = string.Join("/", agg.Rates.OrderBy(x => x).Select(x => $"{x} Hz"));
            NodeIssue($"drv:{hwId}", "warn",
                $"Internal SR {agg.InternalSr} Hz ≠ {agg.Count} connected endpoint{(agg.Count == 1 ? "" : "s")} ({ratesStr})");
        }

        // B. Kernel driver checks (problem codes, missing .sys, connected endpoint count, active driver idle sleep > 0s)
        foreach (var kd in snap.KernelDevices)
        {
            string drvId = $"drv:{kd.InstanceId}";
            if (nodesById.TryGetValue(drvId, out var dNode))
                dNode.Metrics["ConnEps"] = kd.ConnectedEndpointIds.Count.ToString();

            if (kd.IsPresent && !string.IsNullOrEmpty(kd.DriverBinaryPath) && !kd.DriverBinaryExists)
            {
                NodeIssue(drvId, "error", $"Missing kernel driver binary: {kd.DriverBinaryPath}");
            }
            if (kd.ProblemCode > 0 || kd.Status.StartsWith("Problem", StringComparison.OrdinalIgnoreCase))
            {
                NodeIssue(drvId, "error", $"Driver problem (code {kd.ProblemCode}): {kd.Status}");
            }

            if (!kd.IsVirtual && kd.PowerIdleConservationSec.HasValue && kd.PowerIdleConservationSec.Value > 0)
            {
                bool hasConnectedActive = kd.ConnectedEndpointIds.Any(id =>
                    epById.TryGetValue(id, out var e) &&
                    e.State == "Active" &&
                    ((e.PeakMeter?.MasterPeak ?? 0f) > LiveSignalThreshold ||
                     (activeUnmutedByEp.TryGetValue(id, out var al) && al.Count > 0)));
                if (hasConnectedActive)
                {
                    NodeIssue(drvId, "warn",
                        $"Idle sleep timeout: {kd.PowerIdleConservationSec.Value}s (PowerSettings) — may cause pops, clicks, or wake-up stutter");
                }
            }
        }

        // C. Virtual Cable loopback mismatch checks
        foreach (var (kd, ren, cap, edge) in cableLoops)
        {
            var rFmt = ren.DeviceFormat ?? ren.MixFormat;
            var cFmt = cap.DeviceFormat ?? cap.MixFormat;
            if (rFmt == null || cFmt == null) continue;

            if (rFmt.SampleRate != cFmt.SampleRate)
            {
                string msg = $"Cable SR mismatch: {ren.FriendlyName} ({rFmt.SampleRate} Hz) → {cap.FriendlyName} ({cFmt.SampleRate} Hz)";
                EdgeIssue(edge, "warn", msg);
                NodeIssue($"drv:{kd.InstanceId}", "warn", msg);
                NodeIssue($"ep:{ren.Id}", "warn", msg);
                NodeIssue($"ep:{cap.Id}", "warn", msg);
            }
            if (rFmt.BitsPerSample != cFmt.BitsPerSample && rFmt.BitsPerSample > cFmt.BitsPerSample)
            {
                string msg = $"Bit-depth truncation: {rFmt.BitsPerSample}-bit → {cFmt.BitsPerSample}-bit across cable";
                EdgeIssue(edge, "warn", msg);
                NodeIssue($"ep:{cap.Id}", "warn", msg);
            }
            if (rFmt.Channels > cFmt.Channels && cFmt.Channels <= 2)
            {
                string msg = $"Channel downmix: {ren.FriendlyName} ({rFmt.Channels}ch) → {cap.FriendlyName} ({cFmt.Channels}ch)";
                EdgeIssue(edge, "warn", msg);
            }
        }

        // D. Voicemeeter / Virtual DSP Router cross-path checks
        foreach (var router in snap.VirtualRouters)
        {
            foreach (var bus in router.Buses)
            {
                string busNodeId = $"vm:{router.ProcessId}:{bus.BusId}";
                if (!nodesById.ContainsKey(busNodeId)) continue;

                var feedingStrips = router.Strips
                    .Where(st => st.RoutedBuses.Contains(bus.BusId, StringComparer.OrdinalIgnoreCase) &&
                                 !string.IsNullOrWhiteSpace(st.SourceEndpointId))
                    .ToList();

                bool anyStripLive = feedingStrips.Any(st => st.PeakLevel > LiveSignalThreshold);
                if (bus.IsMuted && anyStripLive)
                {
                    NodeIssue(busNodeId, "error", $"Bus {bus.BusId} is MUTED while routed strip(s) have live audio");
                }
                if (bus.Kind == "Physical" && bus.SampleRate == 0 && !string.IsNullOrWhiteSpace(bus.DeviceName) && feedingStrips.Count > 0)
                {
                    NodeIssue(busNodeId, "error", $"Bus {bus.BusId} has 0 Hz / stopped engine for '{bus.DeviceName}' — restart Voicemeeter Audio Engine");
                }

                epById.TryGetValue(bus.TargetEndpointId, out var targetEp);
                if (targetEp != null && targetEp.State != "Active" && (anyStripLive || feedingStrips.Count > 0))
                {
                    NodeIssue(busNodeId, "error", $"Bus {bus.BusId} targets '{targetEp.FriendlyName}' which is {targetEp.State}");
                }

                var targetFmt = targetEp?.DeviceFormat ?? targetEp?.MixFormat;
                if (bus.SampleRate > 0 && targetFmt != null && targetFmt.SampleRate != (uint)bus.SampleRate)
                {
                    string msg = $"Bus {bus.BusId} ({bus.SampleRate} Hz) ≠ Target '{targetEp!.FriendlyName}' ({targetFmt.SampleRate} Hz) — resampling";
                    NodeIssue(busNodeId, "warn", msg);
                    NodeIssue($"ep:{targetEp.Id}", "warn", msg);
                    foreach (var oe in graph.Edges.Where(e => e.FromId == busNodeId && e.Kind == "RouterOut"))
                        EdgeIssue(oe, "warn", msg);
                }

                foreach (var st in feedingStrips)
                {
                    if (!epById.TryGetValue(st.SourceEndpointId, out var srcEp)) continue;
                    bool srcLive = (srcEp.PeakMeter?.MasterPeak ?? 0f) > LiveSignalThreshold;
                    var inEdge = graph.Edges.FirstOrDefault(e => e.FromId == $"ep:{st.SourceEndpointId}" && e.ToId == busNodeId && e.Kind == "RouterIn");

                    if (st.IsMuted && srcLive)
                    {
                        string msg = $"Strip '{st.Name}' is MUTED while '{srcEp.FriendlyName}' has live audio";
                        NodeIssue(busNodeId, "error", msg);
                        if (inEdge != null) EdgeIssue(inEdge, "error", msg);
                    }

                    var srcFmt = srcEp.DeviceFormat ?? srcEp.MixFormat;
                    if (srcFmt != null && bus.SampleRate > 0 && srcFmt.SampleRate != (uint)bus.SampleRate)
                    {
                        string msg = $"SR mismatch: '{srcEp.FriendlyName}' ({srcFmt.SampleRate} Hz) → Bus {bus.BusId} ({bus.SampleRate} Hz)";
                        NodeIssue(busNodeId, "warn", msg);
                        NodeIssue($"ep:{srcEp.Id}", "warn", msg);
                        if (inEdge != null) EdgeIssue(inEdge, "warn", msg);
                    }

                    if (srcFmt != null && targetFmt != null)
                    {
                        if (srcFmt.Channels > 2 && targetFmt.Channels <= 2 && bus.Kind == "Physical")
                        {
                            string msg = $"Channel downmix: '{srcEp.FriendlyName}' ({srcFmt.Channels}ch) → '{targetEp!.FriendlyName}' ({targetFmt.Channels}ch)";
                            if (inEdge != null) EdgeIssue(inEdge, "warn", msg);
                        }
                        if (srcFmt.BitsPerSample > targetFmt.BitsPerSample && bus.Kind == "Physical")
                        {
                            string msg = $"Bit-depth truncation: {srcFmt.BitsPerSample}-bit → {targetFmt.BitsPerSample}-bit ({targetEp!.FriendlyName})";
                            NodeIssue($"ep:{targetEp.Id}", "warn", msg);
                            if (inEdge != null) EdgeIssue(inEdge, "warn", msg);
                        }
                    }
                }
            }
        }
    }

    private static string FormatDbfs(float peak)
    {
        if (peak <= 1e-3f) return "-∞ dBFS";
        double db = 20.0 * Math.Log10(peak);
        return $"{db:0.0} dBFS";
    }
}
