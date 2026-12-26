using System.Diagnostics;
using System.Runtime.InteropServices;
using AudioRouteMap.Models;
using AudioRouteMap.Native;

namespace AudioRouteMap.Services;

internal sealed class CoreAudioCollector
{
    private const uint STGM_READ = 0x00000000;
    private const uint CLSCTX_ALL = 0x17;
    private const int AUDCLNT_E_DEVICE_IN_USE = WasapiConstants.AUDCLNT_E_DEVICE_IN_USE; // 0x8889000A (NOT 0x88890008!)
    private static readonly Guid SpatialSonicGuid = new("BAB5F473-B423-477B-85F5-B5A332A04153"); // ISpatialAudioObjectRenderStream

    private readonly ApoRegistryCollector _apoCollector;
    private readonly Dictionary<string, (EndpointLatencyInfo latency, List<SupportedAudioFormat> formats, bool? spatial)> _staticClientCache =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<uint, (long tickMs, string procName, string friendlyName, string windowTitle, string exePath, List<string> apis, List<string> mods)> _procScanCache = new();
    private const long ProcScanTtlMs = 15_000;

    public CoreAudioCollector(ApoRegistryCollector apoCollector)
    {
        _apoCollector = apoCollector;
    }

    public void ClearStaticCache() => _staticClientCache.Clear();

    public (List<AudioEndpointInfo> endpoints, List<AudioSessionInfo> sessions) Collect()
    {
        var endpoints = new List<AudioEndpointInfo>();
        var sessions = new List<AudioSessionInfo>();

        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        try
        {
            var defaults = new Dictionary<(EDataFlow, ERole), string>();
            foreach (var flow in new[] { EDataFlow.eRender, EDataFlow.eCapture })
            {
                foreach (var role in new[] { ERole.eConsole, ERole.eMultimedia, ERole.eCommunications })
                {
                    if (enumerator.GetDefaultAudioEndpoint(flow, role, out var defDev) == 0 && defDev != null)
                    {
                        try
                        {
                            if (defDev.GetId(out string id) == 0 && !string.IsNullOrEmpty(id))
                                defaults[(flow, role)] = id;
                        }
                        finally { Marshal.ReleaseComObject(defDev); }
                    }
                }
            }

            foreach (var flow in new[] { EDataFlow.eRender, EDataFlow.eCapture })
            {
                if (enumerator.EnumAudioEndpoints(flow, (uint)DeviceState.All, out var collection) != 0 || collection == null)
                    continue;

                try
                {
                    collection.GetCount(out uint count);
                    for (uint i = 0; i < count; i++)
                    {
                        if (collection.Item(i, out var dev) != 0 || dev == null) continue;
                        try
                        {
                            var ep = InspectEndpoint(dev, flow, defaults, sessions);
                            endpoints.Add(ep);
                        }
                        finally { Marshal.ReleaseComObject(dev); }
                    }
                }
                finally { Marshal.ReleaseComObject(collection); }
            }
        }
        finally
        {
            Marshal.ReleaseComObject(enumerator);
        }

        return (endpoints, sessions);
    }

    public (bool topologyChanged, List<AudioSessionInfo> sessions) CollectFastUpdate(List<AudioEndpointInfo> existingEndpoints)
    {
        var sessions = new List<AudioSessionInfo>();
        var byId = existingEndpoints.ToDictionary(e => e.Id, StringComparer.OrdinalIgnoreCase);
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        try
        {
            var defaults = new Dictionary<(EDataFlow, ERole), string>();
            foreach (var flow in new[] { EDataFlow.eRender, EDataFlow.eCapture })
            {
                foreach (var role in new[] { ERole.eConsole, ERole.eMultimedia, ERole.eCommunications })
                {
                    if (enumerator.GetDefaultAudioEndpoint(flow, role, out var defDev) == 0 && defDev != null)
                    {
                        try
                        {
                            if (defDev.GetId(out string id) == 0 && !string.IsNullOrEmpty(id))
                                defaults[(flow, role)] = id;
                        }
                        finally { Marshal.ReleaseComObject(defDev); }
                    }
                }
            }

            int activeSeen = 0;
            foreach (var flow in new[] { EDataFlow.eRender, EDataFlow.eCapture })
            {
                if (enumerator.EnumAudioEndpoints(flow, (uint)DeviceState.Active, out var collection) != 0 || collection == null)
                    continue;
                try
                {
                    collection.GetCount(out uint count);
                    for (uint i = 0; i < count; i++)
                    {
                        if (collection.Item(i, out var dev) != 0 || dev == null) continue;
                        try
                        {
                            dev.GetId(out string id);
                            if (!byId.TryGetValue(id, out var ep) || ep.State != "Active")
                                return (true, sessions);

                            activeSeen++;
                            ep.IsDefaultConsole = defaults.TryGetValue((flow, ERole.eConsole), out var dc) && dc == id;
                            ep.IsDefaultMultimedia = defaults.TryGetValue((flow, ERole.eMultimedia), out var dm) && dm == id;
                            ep.IsDefaultCommunications = defaults.TryGetValue((flow, ERole.eCommunications), out var dcm) && dcm == id;

                            // Refresh DeviceFormat in case user applied a new format
                            if (dev.OpenPropertyStore(STGM_READ, out var props) == 0 && props != null)
                            {
                                try
                                {
                                    ep.DeviceFormat = ReadWaveFormatProp(props, AudioConstants.PKEY_AudioEngine_DeviceFormat);
                                }
                                finally { Marshal.ReleaseComObject(props); }
                            }

                            bool isBtHfp = IsBluetoothHandsFree(ep);
                            ep.IsExclusiveInUse = false;
                            ep.ExclusiveInUseBy = "";
                            InspectPolicyFormatAndPeriods(ep);
                            ep.ApoPipeline.BypassedByDisableSysFx = ep.DisableSysFx;
                            InspectEndpointVolume(dev, ep);
                            InspectSessions(dev, ep, sessions);
                            ep.PeakMeter = null;
                            if (!isBtHfp)
                            {
                                bool hasActiveSession = sessions.Any(s => s.EndpointId == ep.Id && s.State == "Active");
                                if (ep.DataFlow == "Render" || hasActiveSession)
                                    InspectEndpointMeter(dev, ep);
                            }
                        }
                        finally { Marshal.ReleaseComObject(dev); }
                    }
                }
                finally { Marshal.ReleaseComObject(collection); }
            }

            if (activeSeen != existingEndpoints.Count(e => e.State == "Active"))
                return (true, sessions);
        }
        finally
        {
            Marshal.ReleaseComObject(enumerator);
        }

        return (false, sessions);
    }

    /// <summary>
    /// Ultra-lightweight collection for System Tray Quick Mixer: zero registry dumps, zero DLL scans,
    /// zero full format probing — minimal RAM & CPU footprint.
    /// </summary>
    public (List<AudioEndpointInfo> endpoints, List<AudioSessionInfo> sessions) CollectTrayLightweight(bool includeDeviceDetails = false)
    {
        var endpoints = new List<AudioEndpointInfo>();
        var sessions = new List<AudioSessionInfo>();
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        try
        {
            var defaults = new Dictionary<(EDataFlow, ERole), string>();
            foreach (var f in new[] { EDataFlow.eRender, EDataFlow.eCapture })
            {
                foreach (var role in new[] { ERole.eConsole, ERole.eMultimedia, ERole.eCommunications })
                {
                    if (enumerator.GetDefaultAudioEndpoint(f, role, out var defDev) == 0 && defDev != null)
                    {
                        try
                        {
                            if (defDev.GetId(out string defId) == 0 && !string.IsNullOrEmpty(defId))
                                defaults[(f, role)] = defId;
                        }
                        finally { Marshal.ReleaseComObject(defDev); }
                    }
                }
            }
            uint stateMask = includeDeviceDetails
                ? (uint)(DeviceState.Active | DeviceState.Disabled)
                : (uint)DeviceState.Active;
            foreach (var flow in new[] { EDataFlow.eRender, EDataFlow.eCapture })
            {
                if (enumerator.EnumAudioEndpoints(flow, stateMask, out var col) != 0 || col == null)
                    continue;
                try
                {
                    col.GetCount(out uint count);
                    for (uint i = 0; i < count; i++)
                    {
                        if (col.Item(i, out var dev) != 0 || dev == null) continue;
                        try
                        {
                            dev.GetId(out string id);
                            dev.GetState(out uint rawState);
                            string epState = (DeviceState)rawState switch
                            {
                                DeviceState.Active => "Active",
                                DeviceState.Disabled => "Disabled",
                                DeviceState.NotPresent => "NotPresent",
                                DeviceState.Unplugged => "Unplugged",
                                _ => rawState.ToString()
                            };
                            int braceIdx = id.LastIndexOf('{');
                            string shortGuid = braceIdx >= 0 ? id[braceIdx..] : id;
                            string friendly = id;
                            string ifaceName = "";
                            string enumName = "";
                            WaveFormatInfo? devFmtQuick = null;
                            if (dev.OpenPropertyStore(STGM_READ, out var props) == 0 && props != null)
                            {
                                try
                                {
                                    string fn = ReadStringProp(props, AudioConstants.PKEY_Device_FriendlyName);
                                    if (!string.IsNullOrWhiteSpace(fn)) friendly = fn;
                                    if (includeDeviceDetails)
                                    {
                                        ifaceName = ReadStringProp(props, AudioConstants.PKEY_DeviceInterface_FriendlyName);
                                        enumName = ReadStringProp(props, AudioConstants.PKEY_Device_EnumeratorName);
                                        devFmtQuick = ReadWaveFormatProp(props, AudioConstants.PKEY_AudioEngine_DeviceFormat);
                                    }
                                }
                                finally { Marshal.ReleaseComObject(props); }
                            }

                            var ep = new AudioEndpointInfo
                            {
                                Id = id,
                                ShortGuid = shortGuid,
                                DataFlow = flow == EDataFlow.eRender ? "Render" : "Capture",
                                State = epState,
                                FriendlyName = friendly,
                                InterfaceName = ifaceName,
                                EnumeratorName = enumName,
                                DeviceFormat = devFmtQuick,
                                IsDefaultConsole = defaults.TryGetValue((flow, ERole.eConsole), out var dc) && dc == id,
                                IsDefaultMultimedia = defaults.TryGetValue((flow, ERole.eMultimedia), out var dm) && dm == id,
                                IsDefaultCommunications = defaults.TryGetValue((flow, ERole.eCommunications), out var dcm) && dcm == id
                            };

                            InspectPolicyFormatAndPeriods(ep);
                            ReadFxModesAndVoiceClarity(ep.DataFlow, shortGuid, ep);
                            if (ep.DataFlow == "Capture" && epState == "Active")
                                InspectMicTogglesQuick(dev, ep);

                            if (epState == "Active")
                            {
                                InspectEndpointVolume(dev, ep);
                                if (includeDeviceDetails)
                                    InspectAudioClientCached(dev, ep);
                                InspectSessionsLightweight(dev, ep, sessions);
                                if (!IsBluetoothHandsFree(ep))
                                {
                                    bool hasActive = sessions.Any(s => s.EndpointId == ep.Id && s.State == "Active");
                                    if (ep.DataFlow == "Render" || hasActive)
                                        InspectEndpointMeter(dev, ep);
                                }
                            }
                            endpoints.Add(ep);
                        }
                        finally { Marshal.ReleaseComObject(dev); }
                    }
                }
                finally { Marshal.ReleaseComObject(col); }
            }
        }
        finally { Marshal.ReleaseComObject(enumerator); }
        return (endpoints, sessions);
    }

    private static void InspectMicTogglesQuick(IMMDevice dev, AudioEndpointInfo ep)
    {
        try
        {
            var topoIid = AudioConstants.IID_IDeviceTopology;
            if (dev.Activate(ref topoIid, CLSCTX_ALL, IntPtr.Zero, out var topoObj) != 0 || topoObj is not IDeviceTopology epTopo)
                return;
            try
            {
                if (epTopo.GetConnector(0, out var epConn) != 0 || epConn == null) return;
                try
                {
                    if (epConn.GetConnectedTo(out var targetConn) != 0 || targetConn is not IPart startPart) return;
                    try
                    {
                        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        WalkQuickMicToggles(startPart, ep, visited, 0);
                    }
                    finally { Marshal.ReleaseComObject(targetConn); }
                }
                finally { Marshal.ReleaseComObject(epConn); }
            }
            finally { Marshal.ReleaseComObject(topoObj); }
        }
        catch (Exception ex) { AppLog.Trace("CoreAudioCollector#2", ex); }
    }

    private static void WalkQuickMicToggles(IPart part, AudioEndpointInfo ep, HashSet<string> visited, int depth)
    {
        if (ep.DataFlow != "Capture") return;
        if (depth > 18 || visited.Count > 48 || (ep.MicAgcEnabled.HasValue && ep.MicLoudnessEnabled.HasValue)) return;
        part.GetGlobalId(out string gid);
        if (string.IsNullOrWhiteSpace(gid) || !visited.Add(gid)) return;

        if (!ep.MicAgcEnabled.HasValue)
        {
            var agcIid = new Guid("85401FD4-6DE4-4B9D-9869-2D6753A82F3C");
            if (part.Activate(CLSCTX_ALL, ref agcIid, out var o) == 0 && o is IAudioAutoGainControl agc)
            {
                try { if (agc.GetEnabled(out bool en) == 0) ep.MicAgcEnabled = en; }
                finally { Marshal.ReleaseComObject(o); }
            }
        }
        if (!ep.MicLoudnessEnabled.HasValue)
        {
            var loudIid = new Guid("7D8B1437-DD53-4350-9C1B-1EE2890BD938");
            if (part.Activate(CLSCTX_ALL, ref loudIid, out var o) == 0 && o is IAudioLoudness loud)
            {
                try { if (loud.GetEnabled(out bool en) == 0) ep.MicLoudnessEnabled = en; }
                finally { Marshal.ReleaseComObject(o); }
            }
        }

        void Walk(int hr, IPartsList? list)
        {
            if (hr != 0 || list == null) return;
            try
            {
                list.GetCount(out uint c);
                for (uint i = 0; i < c; i++)
                {
                    if (list.GetPart(i, out var ch) == 0 && ch != null)
                    {
                        try { WalkQuickMicToggles(ch, ep, visited, depth + 1); }
                        finally { Marshal.ReleaseComObject(ch); }
                    }
                }
            }
            finally { Marshal.ReleaseComObject(list); }
        }
        Walk(part.EnumPartsIncoming(out var inL), inL);
        Walk(part.EnumPartsOutgoing(out var outL), outL);
    }

    private static void InspectSessionsLightweight(IMMDevice dev, AudioEndpointInfo ep, List<AudioSessionInfo> allSessions)
    {
        var iid = AudioConstants.IID_IAudioSessionManager2;
        if (dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var obj) != 0 || obj == null) return;
        try
        {
            var mgr = (IAudioSessionManager2)obj;
            if (mgr.GetSessionEnumerator(out var enumerator) != 0 || enumerator == null) return;
            var persistedOutCache = new Dictionary<uint, string>();
            var persistedInCache = new Dictionary<uint, string>();
            try
            {
                enumerator.GetCount(out int count);
                for (int i = 0; i < count; i++)
                {
                    if (enumerator.GetSession(i, out var ctrl) != 0 || ctrl == null) continue;
                    try
                    {
                        ctrl.GetState(out var st);
                        if (st == AudioSessionState.Expired) continue;
                        var ctrl2 = ctrl as IAudioSessionControl2;
                        uint pid = 0;
                        string sessInstId = "";
                        bool isSys = false;
                        if (ctrl2 != null)
                        {
                            ctrl2.GetProcessId(out pid);
                            ctrl2.GetSessionInstanceIdentifier(out sessInstId);
                            isSys = ctrl2.IsSystemSoundsSession() == 0;
                        }
                        string procName = isSys ? "System Sounds" : $"PID {pid}";
                        if (pid > 0)
                        {
                            try
                            {
                                using var p = Process.GetProcessById((int)pid);
                                procName = isSys ? $"System Sounds ({p.ProcessName})" : p.ProcessName;
                            }
                            catch (Exception ex) { AppLog.Trace("CoreAudioCollector#3", ex); }
                        }
                        float vol = 1f;
                        bool muted = false;
                        if (ctrl is ISimpleAudioVolume sav)
                        {
                            sav.GetMasterVolume(out vol);
                            sav.GetMute(out muted);
                        }
                        float peak = 0f;
                        if (ctrl is IAudioMeterInformation meter)
                            meter.GetPeakValue(out peak);

                        allSessions.Add(new AudioSessionInfo
                        {
                            Key = $"{ep.Id}|{pid}|{sessInstId}",
                            EndpointId = ep.Id,
                            EndpointName = ep.FriendlyName,
                            DataFlow = ep.DataFlow,
                            ProcessId = (int)pid,
                            ProcessName = procName,
                            SessionInstanceIdentifier = sessInstId ?? "",
                            State = st.ToString(),
                            IsSystemSounds = isSys,
                            VolumeScalar = vol,
                            IsMuted = muted,
                            PeakLevel = peak,
                            PersistedOutputEndpointId = pid > 0 ? AudioPolicyConfigClient.GetPersistedEndpoint(pid, EDataFlow.eRender) : "",
                            PersistedInputEndpointId = pid > 0 ? AudioPolicyConfigClient.GetPersistedEndpoint(pid, EDataFlow.eCapture) : ""
                        });
                    }
                    finally { Marshal.ReleaseComObject(ctrl); }
                }
            }
            finally { Marshal.ReleaseComObject(enumerator); }
        }
        finally { Marshal.ReleaseComObject(obj); }
    }

    private AudioEndpointInfo InspectEndpoint(
        IMMDevice dev,
        EDataFlow flow,
        Dictionary<(EDataFlow, ERole), string> defaults,
        List<AudioSessionInfo> allSessions)
    {
        dev.GetId(out string id);
        dev.GetState(out uint stateVal);

        string flowStr = flow == EDataFlow.eRender ? "Render" : "Capture";
        string stateStr = stateVal switch
        {
            1 => "Active",
            2 => "Disabled",
            4 => "NotPresent",
            8 => "Unplugged",
            _ => $"State(0x{stateVal:X})"
        };

        string shortGuid = "";
        int braceIdx = id.LastIndexOf('{');
        if (braceIdx >= 0) shortGuid = id[braceIdx..];

        var ep = new AudioEndpointInfo
        {
            Id = id,
            ShortGuid = shortGuid,
            DataFlow = flowStr,
            State = stateStr,
            IsDefaultConsole = defaults.TryGetValue((flow, ERole.eConsole), out var dc) && dc == id,
            IsDefaultMultimedia = defaults.TryGetValue((flow, ERole.eMultimedia), out var dm) && dm == id,
            IsDefaultCommunications = defaults.TryGetValue((flow, ERole.eCommunications), out var dcm) && dcm == id
        };

        // 1. Property Store
        if (dev.OpenPropertyStore(STGM_READ, out var props) == 0 && props != null)
        {
            try
            {
                ReadEndpointProperties(props, ep);
            }
            finally { Marshal.ReleaseComObject(props); }
        }

        // 2. APO Pipeline from FxProperties Registry
        ep.ApoPipeline = _apoCollector.CollectEndpointApoPipeline(flowStr, shortGuid, ep.DisableSysFx);
        ApoRegistryCollector.PopulateEffectFlags(ep);
        ReadFxModesAndVoiceClarity(flowStr, shortGuid, ep);

        // 2b. Full Endpoint Registry Keys
        if (!string.IsNullOrEmpty(shortGuid))
        {
            string flowFolder = flowStr == "Capture" ? "Capture" : "Render";
            string epRegBase = $@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\{flowFolder}\{shortGuid}";
            foreach (string sub in new[] { epRegBase, epRegBase + @"\Properties", epRegBase + @"\FxProperties" })
            {
                var dump = RegistryDumpHelper.ReadHklmKey(sub);
                if (dump != null) ep.RegistryKeys.Add(dump);
            }
        }

        // 3. Device Topology first (needed to identify Bluetooth HFP vs A2DP vs USB/HDAudio before touching audio clients)
        InspectTopology(dev, ep);

        // 4. Active WASAPI Engine, Formats, Latency, Volume, Sessions, Meters (strictly non-intrusive on Bluetooth HFP/Headset)
        if (stateStr == "Active")
        {
            bool isBtHfp = IsBluetoothHandsFree(ep);
            InspectPolicyFormatAndPeriods(ep);
            ep.ApoPipeline.BypassedByDisableSysFx = ep.DisableSysFx;
            InspectEndpointVolume(dev, ep);
            InspectSessions(dev, ep, allSessions);

            if (!isBtHfp)
            {
                InspectAudioClientCached(dev, ep);
                bool hasActiveSession = allSessions.Any(s => s.EndpointId == ep.Id && s.State == "Active");
                if (ep.DataFlow == "Render" || hasActiveSession)
                    InspectEndpointMeter(dev, ep);
            }
        }

        return ep;
    }

    private static bool IsBluetoothHandsFree(AudioEndpointInfo ep)
    {
        string hw = ep.Topology.HardwareDeviceId ?? "";
        bool isBtOrIntelBt = hw.Contains("BTHENUM", StringComparison.OrdinalIgnoreCase) ||
                             hw.Contains("BTHHFENUM", StringComparison.OrdinalIgnoreCase) ||
                             hw.Contains("LINKTYPE_03", StringComparison.OrdinalIgnoreCase) ||
                             ep.EnumeratorName.Equals("BTHENUM", StringComparison.OrdinalIgnoreCase) ||
                             ep.EnumeratorName.Equals("BTHHFENUM", StringComparison.OrdinalIgnoreCase);

        bool isHfpForm = ep.FormFactor.Equals("Headset", StringComparison.OrdinalIgnoreCase) ||
                         ep.JackSubTypeName.Equals("Headset", StringComparison.OrdinalIgnoreCase) ||
                         ep.FriendlyName.Contains("Hands-Free", StringComparison.OrdinalIgnoreCase) ||
                         (ep.DataFlow == "Capture" && ep.FriendlyName.StartsWith("Headset", StringComparison.OrdinalIgnoreCase));

        return isBtOrIntelBt && isHfpForm;
    }

    private static void ReadEndpointProperties(IPropertyStore props, AudioEndpointInfo ep)
    {
        ep.FriendlyName = ReadStringProp(props, AudioConstants.PKEY_Device_FriendlyName);
        ep.DeviceDesc = ReadStringProp(props, AudioConstants.PKEY_Device_DeviceDesc);
        ep.InterfaceName = ReadStringProp(props, AudioConstants.PKEY_DeviceInterface_FriendlyName);
        ep.EnumeratorName = ReadStringProp(props, AudioConstants.PKEY_Device_EnumeratorName);
        ep.PnpInstanceId = ReadStringProp(props, AudioConstants.PKEY_Device_InstanceId);
        ep.ContainerId = ReadGuidProp(props, AudioConstants.PKEY_Device_ContainerId);
        ep.DirectSoundGuid = ReadGuidProp(props, AudioConstants.PKEY_AudioEndpoint_GUID);
        ep.JackSubType = ReadGuidProp(props, AudioConstants.PKEY_AudioEndpoint_JackSubType);

        if (Guid.TryParse(ep.JackSubType, out var jackGuid))
            ep.JackSubTypeName = AudioConstants.DecodeKsNodeType(jackGuid);

        if (ReadUIntProp(props, AudioConstants.PKEY_AudioEndpoint_FormFactor) is uint ff)
            ep.FormFactor = AudioConstants.DecodeFormFactor(ff);

        if (ReadUIntProp(props, AudioConstants.PKEY_AudioEndpoint_PhysicalSpeakers) is uint spk)
        {
            ep.PhysicalSpeakersMask = spk;
            ep.PhysicalSpeakersText = AudioConstants.DecodeChannelMask(spk);
        }

        if (ReadUIntProp(props, AudioConstants.PKEY_AudioEndpoint_Disable_SysFx) is uint disFx)
            ep.DisableSysFx = disFx != 0;

        if (ReadUIntProp(props, AudioConstants.PKEY_AudioEndpoint_Supports_EventDriven_Mode) is uint ev)
            ep.SupportsEventDriven = ev != 0;

        ep.DeviceFormat = ReadWaveFormatProp(props, AudioConstants.PKEY_AudioEngine_DeviceFormat);
        ep.OemFormat = ReadWaveFormatProp(props, AudioConstants.PKEY_AudioEngine_OEMFormat);

        if (string.IsNullOrWhiteSpace(ep.FriendlyName))
            ep.FriendlyName = !string.IsNullOrWhiteSpace(ep.DeviceDesc) ? ep.DeviceDesc : ep.Id;

        // Capture all readable properties for Deep Inspector
        props.GetCount(out uint count);
        for (uint i = 0; i < count; i++)
        {
            if (props.GetAt(i, out var key) != 0) continue;
            if (props.GetValue(ref key, out var pv) != 0) continue;
            try
            {
                string? val = FormatPropVariant(pv);
                if (!string.IsNullOrWhiteSpace(val))
                {
                    ep.Properties[$"{key.fmtid:B},{key.pid}"] = val;
                }
            }
            finally { pv.Dispose(); }
        }
    }

    private static void InspectAudioClient(IMMDevice dev, AudioEndpointInfo ep)
    {
        var iid3 = AudioConstants.IID_IAudioClient3;
        object? clientObj = null;
        bool hasClient3 = dev.Activate(ref iid3, CLSCTX_ALL, IntPtr.Zero, out clientObj) == 0 && clientObj != null;

        if (!hasClient3)
        {
            var iid1 = AudioConstants.IID_IAudioClient;
            if (dev.Activate(ref iid1, CLSCTX_ALL, IntPtr.Zero, out clientObj) != 0 || clientObj == null)
                return;
        }

        try
        {
            var client = (IAudioClient)clientObj!;
            var latency = ep.Latency ?? new EndpointLatencyInfo();
            latency.HasAudioClient3 = hasClient3;

            IntPtr pMixSaved = IntPtr.Zero;
            if (client.GetMixFormat(out IntPtr pMix) == 0 && pMix != IntPtr.Zero)
            {
                pMixSaved = pMix;
                ep.MixFormat = ParseWaveFormatPtr(pMix);
                if (ep.MixFormat != null && ep.DeviceFormat != null)
                {
                    // Windows shared mixer ALWAYS runs 32-bit float; real SRC happens only when SR or channel count differ.
                    ep.FormatResamplingActive =
                        ep.MixFormat.SampleRate != ep.DeviceFormat.SampleRate ||
                        ep.MixFormat.Channels != ep.DeviceFormat.Channels;
                }
            }

            try
            {
                if (client.GetDevicePeriod(out long defHns, out long minHns) == 0)
                {
                    latency.DefaultDevicePeriodMs = Math.Round(defHns / 10000.0, 3);
                    latency.MinDevicePeriodMs = Math.Round(minHns / 10000.0, 3);
                }

                if (hasClient3 && clientObj is IAudioClient3 client3 && ep.MixFormat != null)
                {
                    uint sampleRate = ep.MixFormat.SampleRate;
                    if (client3.GetCurrentSharedModeEnginePeriod(out IntPtr pCurFmt, out uint curFrames) == 0)
                    {
                        if (pCurFmt != IntPtr.Zero) Marshal.FreeCoTaskMem(pCurFmt);
                        latency.CurrentEnginePeriodFrames = curFrames;
                        if (sampleRate > 0)
                            latency.CurrentEnginePeriodMs = Math.Round(curFrames * 1000.0 / sampleRate, 3);
                    }

                    // Reuse pMixSaved instead of calling GetMixFormat a second time!
                    if (pMixSaved != IntPtr.Zero &&
                        client3.GetSharedModeEnginePeriod(pMixSaved, out uint defF, out uint fundF, out uint minF, out uint maxF) == 0 && sampleRate > 0)
                    {
                        latency.DefaultEnginePeriodFrames = defF;
                        latency.FundamentalPeriodFrames = fundF;
                        latency.MinEnginePeriodFrames = minF;
                        latency.MaxEnginePeriodFrames = maxF;
                        latency.DefaultEnginePeriodMs = Math.Round(defF * 1000.0 / sampleRate, 3);
                        latency.MinEnginePeriodMs = Math.Round(minF * 1000.0 / sampleRate, 3);
                        latency.MaxEnginePeriodMs = Math.Round(maxF * 1000.0 / sampleRate, 3);
                    }
                }
            }
            finally
            {
                if (pMixSaved != IntPtr.Zero) Marshal.FreeCoTaskMem(pMixSaved);
            }

            ep.Latency = latency;

            if (ep.MixFormat != null)
            {
                ep.SupportedFormats = ProbeSupportedFormats(client, ep);
            }
        }
        finally
        {
            if (clientObj != null)
                Marshal.ReleaseComObject(clientObj);
        }
    }

    private void InspectAudioClientCached(IMMDevice dev, AudioEndpointInfo ep)
    {
        string cacheKey = $"{ep.Id}|{ep.DeviceFormat?.SampleRate}|{ep.DeviceFormat?.BitsPerSample}|{ep.DeviceFormat?.Channels}|{ep.DeviceFormat?.SubFormatName}|{ep.AllowExclusiveMode}";
        if (_staticClientCache.TryGetValue(cacheKey, out var cached))
        {
            ep.Latency ??= new EndpointLatencyInfo();
            ep.Latency.HasAudioClient3 = cached.latency.HasAudioClient3;
            ep.Latency.DefaultDevicePeriodMs = cached.latency.DefaultDevicePeriodMs;
            ep.Latency.MinDevicePeriodMs = cached.latency.MinDevicePeriodMs;
            ep.Latency.CurrentEnginePeriodFrames = cached.latency.CurrentEnginePeriodFrames;
            ep.Latency.CurrentEnginePeriodMs = cached.latency.CurrentEnginePeriodMs;
            ep.Latency.DefaultEnginePeriodFrames = cached.latency.DefaultEnginePeriodFrames;
            ep.Latency.DefaultEnginePeriodMs = cached.latency.DefaultEnginePeriodMs;
            ep.Latency.MinEnginePeriodFrames = cached.latency.MinEnginePeriodFrames;
            ep.Latency.MinEnginePeriodMs = cached.latency.MinEnginePeriodMs;
            ep.Latency.MaxEnginePeriodFrames = cached.latency.MaxEnginePeriodFrames;
            ep.Latency.MaxEnginePeriodMs = cached.latency.MaxEnginePeriodMs;
            ep.Latency.FundamentalPeriodFrames = cached.latency.FundamentalPeriodFrames;
            ep.SupportedFormats = cached.formats;
            ep.IsSpatialAudioAvailable = cached.spatial;
            return;
        }

        InspectAudioClient(dev, ep);
        InspectSpatialAudio(dev, ep);
        if (ep.Latency != null)
        {
            _staticClientCache[cacheKey] = (ep.Latency, ep.SupportedFormats, ep.IsSpatialAudioAvailable);
        }
    }

    private static void InspectPolicyFormatAndPeriods(AudioEndpointInfo ep)
    {
        ep.Latency ??= new EndpointLatencyInfo();
        try
        {
            var pc = (IPolicyConfig)new PolicyConfigClientCom();
            try
            {
                if (pc.GetMixFormat(ep.Id, out IntPtr pMix) == 0 && pMix != IntPtr.Zero)
                {
                    try
                    {
                        ep.MixFormat = ParseWaveFormatPtr(pMix);
                        if (ep.MixFormat != null && ep.DeviceFormat != null)
                        {
                            // Windows shared mixer ALWAYS runs 32-bit float; real SRC happens only when SR or channel count differ.
                            ep.FormatResamplingActive =
                                ep.MixFormat.SampleRate != ep.DeviceFormat.SampleRate ||
                                ep.MixFormat.Channels != ep.DeviceFormat.Channels;
                        }
                        else
                        {
                            ep.FormatResamplingActive = false;
                        }
                    }
                    finally { Marshal.FreeCoTaskMem(pMix); }
                }

                if (pc.GetProcessingPeriod(ep.Id, 0, out long defHns, out long minHns) == 0)
                {
                    ep.Latency.PolicyDefaultPeriodMs = Math.Round(defHns / 10000.0, 3);
                    ep.Latency.PolicyMinPeriodMs = Math.Round(minHns / 10000.0, 3);
                    if (ep.Latency.DefaultDevicePeriodMs == 0)
                        ep.Latency.DefaultDevicePeriodMs = ep.Latency.PolicyDefaultPeriodMs;
                    if (ep.Latency.MinDevicePeriodMs == 0)
                        ep.Latency.MinDevicePeriodMs = ep.Latency.PolicyMinPeriodMs;
                }

                // Read true Disable_SysFx from FxProperties (bFxStore = 1)
                var kSysFx = AudioConstants.PKEY_AudioEndpoint_Disable_SysFx;
                if (pc.GetPropertyValue(ep.Id, 1, ref kSysFx, out var pvFx) == 0)
                {
                    try
                    {
                        if (pvFx.vt == 19 || pvFx.vt == 3)
                            ep.DisableSysFx = (pvFx.ptr1.ToInt64() & 0xFFFFFFFF) != 0;
                        else if (pvFx.vt == 11)
                            ep.DisableSysFx = (short)(pvFx.ptr1.ToInt64() & 0xFFFF) != 0;
                    }
                    finally { pvFx.Dispose(); }
                }

                // Read AllowExclusiveMode & ExclusiveModePriority (bFxStore = 0, VT_EMPTY means default true)
                var kExcl = AudioConstants.PKEY_AudioEndpoint_AllowExclusiveMode;
                if (pc.GetPropertyValue(ep.Id, 0, ref kExcl, out var pvExcl) == 0)
                {
                    try
                    {
                        if (pvExcl.vt == 11)
                            ep.AllowExclusiveMode = (short)(pvExcl.ptr1.ToInt64() & 0xFFFF) != 0;
                        else if (pvExcl.vt == 19 || pvExcl.vt == 3)
                            ep.AllowExclusiveMode = (pvExcl.ptr1.ToInt64() & 0xFFFFFFFF) != 0;
                        else if (pvExcl.vt == 0)
                            ep.AllowExclusiveMode = true;
                    }
                    finally { pvExcl.Dispose(); }
                }

                var kPrio = AudioConstants.PKEY_AudioEndpoint_ExclusiveModePriority;
                if (pc.GetPropertyValue(ep.Id, 0, ref kPrio, out var pvPrio) == 0)
                {
                    try
                    {
                        if (pvPrio.vt == 11)
                            ep.ExclusiveModePriority = (short)(pvPrio.ptr1.ToInt64() & 0xFFFF) != 0;
                        else if (pvPrio.vt == 19 || pvPrio.vt == 3)
                            ep.ExclusiveModePriority = (pvPrio.ptr1.ToInt64() & 0xFFFFFFFF) != 0;
                        else if (pvPrio.vt == 0)
                            ep.ExclusiveModePriority = true;
                    }
                    finally { pvPrio.Dispose(); }
                }

                // Read Windows "Listen to this device" (Line-In / Sidetone) settings for Capture endpoints
                if (ep.DataFlow == "Capture")
                {
                    var kListenEn = AudioConstants.PKEY_AudioEndpoint_ListenEnabled;
                    if (pc.GetPropertyValue(ep.Id, 0, ref kListenEn, out var pvLE) == 0)
                    {
                        try
                        {
                            if (pvLE.vt == 11)
                                ep.ListenEnabled = (short)(pvLE.ptr1.ToInt64() & 0xFFFF) != 0;
                            else if (pvLE.vt == 19 || pvLE.vt == 3)
                                ep.ListenEnabled = (pvLE.ptr1.ToInt64() & 0xFFFFFFFF) != 0;
                        }
                        finally { pvLE.Dispose(); }
                    }

                    var kListenTgt = AudioConstants.PKEY_AudioEndpoint_ListenTarget;
                    if (pc.GetPropertyValue(ep.Id, 0, ref kListenTgt, out var pvLT) == 0)
                    {
                        try
                        {
                            if (pvLT.vt == 31 /* VT_LPWSTR */ && pvLT.ptr1 != IntPtr.Zero)
                                ep.ListenTargetEndpointId = Marshal.PtrToStringUni(pvLT.ptr1) ?? "";
                        }
                        finally { pvLT.Dispose(); }
                    }

                    var kListenBat = AudioConstants.PKEY_AudioEndpoint_ListenOnBattery;
                    if (pc.GetPropertyValue(ep.Id, 0, ref kListenBat, out var pvLB) == 0)
                    {
                        try
                        {
                            if (pvLB.vt == 11)
                                ep.ListenOnBattery = (short)(pvLB.ptr1.ToInt64() & 0xFFFF) != 0;
                            else if (pvLB.vt == 19 || pvLB.vt == 3)
                                ep.ListenOnBattery = (pvLB.ptr1.ToInt64() & 0xFFFFFFFF) != 0;
                        }
                        finally { pvLB.Dispose(); }
                    }
                }
            }
            finally { Marshal.ReleaseComObject(pc); }
        }
        catch (Exception ex) { AppLog.Trace("CoreAudioCollector#4", ex); }
    }

    private static List<SupportedAudioFormat> ProbeSupportedFormats(IAudioClient client, AudioEndpointInfo ep)
    {
        var list = new List<SupportedAudioFormat>();
        var refFmt = ep.DeviceFormat ?? ep.MixFormat;
        if (refFmt == null) return list;

        uint[] rates = [44100, 48000, 88200, 96000, 176400, 192000];
        (ushort bits, bool isFloat)[] bitDepths = [(16, false), (24, false), (32, false), (32, true)];
        ushort ch = refFmt.Channels > 0 ? refFmt.Channels : (ushort)2;
        uint mask = refFmt.ChannelMask != 0 ? refFmt.ChannelMask : (ch == 2 ? 0x3u : 0x4u);

        int size = Marshal.SizeOf<WaveFormatExtensible>();
        IntPtr ptr = Marshal.AllocCoTaskMem(size);
        try
        {
            foreach (uint sr in rates)
            {
                foreach (var (bits, isFloat) in bitDepths)
                {
                    ushort blockAlign = (ushort)(ch * (bits / 8));
                    var ext = new WaveFormatExtensible
                    {
                        Format = new WaveFormatEx
                        {
                            wFormatTag = 0xFFFE,
                            nChannels = ch,
                            nSamplesPerSec = sr,
                            nBlockAlign = blockAlign,
                            nAvgBytesPerSec = sr * blockAlign,
                            wBitsPerSample = bits,
                            cbSize = 22
                        },
                        wValidBitsPerSample = bits,
                        dwChannelMask = mask,
                        SubFormat = isFloat
                            ? new Guid("00000003-0000-0010-8000-00AA00389B71")
                            : new Guid("00000001-0000-0010-8000-00AA00389B71")
                    };
                    Marshal.StructureToPtr(ext, ptr, false);
                    // Probe Exclusive mode to discover formats truly supported by the driver/hardware
                    int hr = client.IsFormatSupported(AudioClientShareMode.Exclusive, ptr, out IntPtr pClosest);
                    if (pClosest != IntPtr.Zero) Marshal.FreeCoTaskMem(pClosest);
                    if (hr == 0)
                    {
                        list.Add(new SupportedAudioFormat
                        {
                            SampleRate = sr,
                            BitsPerSample = bits,
                            Channels = ch,
                            IsFloat = isFloat,
                            Label = $"{sr} Hz · {bits}-bit {(isFloat ? "Float" : "PCM")} · {ch}ch"
                        });
                    }
                }
            }
        }
        finally { Marshal.FreeCoTaskMem(ptr); }

        // Always include the current DeviceFormat if Exclusive mode was disallowed or returned empty
        if (list.Count == 0 && ep.DeviceFormat != null)
        {
            bool curFloat = ep.DeviceFormat.SubFormatName == "IEEE_FLOAT";
            list.Add(new SupportedAudioFormat
            {
                SampleRate = ep.DeviceFormat.SampleRate,
                BitsPerSample = ep.DeviceFormat.BitsPerSample,
                Channels = ep.DeviceFormat.Channels,
                IsFloat = curFloat,
                Label = $"{ep.DeviceFormat.SampleRate} Hz · {ep.DeviceFormat.BitsPerSample}-bit {(curFloat ? "Float" : "PCM")} · {ep.DeviceFormat.Channels}ch"
            });
        }

        return list;
    }

    private static readonly Dictionary<string, string> KnownSignalModeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["{C18E2F7E-933D-4965-B7D1-1EEF228D2AF3}"] = "Default",
        ["{9E90EA20-B493-4FD1-A1A8-7E1361A956CF}"] = "Raw",
        ["{98951333-B9CD-48B1-A0A3-FF40682D73F7}"] = "Communications",
        ["{FC1CFC9B-B9D6-4CFA-B5E0-4BB2166878B2}"] = "Speech",
        ["{4780004E-7133-41D8-8C74-660DADD2C0EE}"] = "Media",
        ["{B26FEB0D-EC94-477C-9494-D1AB8E753F6E}"] = "Movie",
        ["{9CF2A70B-F377-403B-BD6B-360863E0355C}"] = "Notification"
    };

    private static void ReadFxModesAndVoiceClarity(string flowStr, string shortGuid, AudioEndpointInfo ep)
    {
        if (string.IsNullOrEmpty(shortGuid)) return;
        string flowFolder = flowStr == "Capture" ? "Capture" : "Render";
        try
        {
            using var fxKey = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                $@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\{flowFolder}\{shortGuid}\FxProperties");
            if (fxKey == null) return;
            var names = fxKey.GetValueNames();
            if (ep.DataFlow == "Capture")
                ep.HasVoiceClarityApo = names.Any(vn => vn.Contains("9e6136e0-57ab-4949-b57a-3627be142855", StringComparison.OrdinalIgnoreCase));

            var modes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string vn in names)
            {
                if (!vn.StartsWith("{d3993a3f-99c2-4402-b5ec-a92a0367664b},", StringComparison.OrdinalIgnoreCase)) continue;
                var val = fxKey.GetValue(vn);
                IEnumerable<string> guids = val switch
                {
                    string[] arr => arr,
                    string s => new[] { s },
                    _ => Array.Empty<string>()
                };
                foreach (string g in guids)
                {
                    string clean = g.Trim();
                    if (KnownSignalModeNames.TryGetValue(clean, out string? label))
                        modes.Add(label);
                }
            }
            ep.SignalProcessingModes = modes.OrderBy(m => m).ToList();
        }
        catch (Exception ex) { AppLog.Trace("CoreAudioCollector.ReadFxModes", ex); }
    }

    private static void InspectEndpointVolume(IMMDevice dev, AudioEndpointInfo ep)
    {
        var iid = AudioConstants.IID_IAudioEndpointVolume;
        int hr = dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var obj);
        if (hr == AUDCLNT_E_DEVICE_IN_USE)
        {
            ep.IsExclusiveInUse = true;
            if (string.IsNullOrEmpty(ep.ExclusiveInUseBy)) ep.ExclusiveInUseBy = "Exclusive Client (CoreAudio)";
            return;
        }
        if (hr != 0 || obj == null)
            return;

        try
        {
            var vol = (IAudioEndpointVolume)obj;
            var info = new EndpointVolumeInfo();
            if (vol.GetMasterVolumeLevelScalar(out float scalar) == 0) info.MasterScalar = scalar;
            if (vol.GetMasterVolumeLevel(out float db) == 0) info.MasterDb = (float)Math.Round(db, 2);
            if (vol.GetVolumeRange(out float minDb, out float maxDb, out float incDb) == 0)
            {
                info.MinDb = (float)Math.Round(minDb, 2);
                info.MaxDb = (float)Math.Round(maxDb, 2);
                info.IncrementDb = (float)Math.Round(incDb, 2);
            }
            if (vol.GetMute(out bool muted) == 0) info.IsMuted = muted;
            if (vol.GetVolumeStepInfo(out uint curStep, out uint stepCount) == 0)
            {
                info.StepCurrent = curStep;
                info.StepCount = stepCount;
            }
            if (vol.QueryHardwareSupport(out uint hw) == 0)
            {
                info.HardwareSupportMask = hw;
                var flags = new List<string>();
                if ((hw & 1) != 0) flags.Add("HW Volume");
                if ((hw & 2) != 0) flags.Add("HW Mute");
                if ((hw & 4) != 0) flags.Add("HW Meter");
                info.HardwareSupportText = flags.Count > 0 ? string.Join(", ", flags) : "Software";
            }
            if (vol.GetChannelCount(out uint chCount) == 0 && chCount <= 16)
            {
                for (uint c = 0; c < chCount; c++)
                {
                    if (vol.GetChannelVolumeLevel(c, out float chDb) == 0)
                        info.ChannelVolumesDb.Add((float)Math.Round(chDb, 2));
                    if (vol.GetChannelVolumeLevelScalar(c, out float chSc) == 0)
                        info.ChannelVolumesScalar.Add(chSc);
                }
            }
            ep.Volume = info;
        }
        finally { Marshal.ReleaseComObject(obj); }
    }

    private static void InspectEndpointMeter(IMMDevice dev, AudioEndpointInfo ep)
    {
        var iid = AudioConstants.IID_IAudioMeterInformation;
        int hr = dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var obj);
        if (hr == AUDCLNT_E_DEVICE_IN_USE)
        {
            ep.IsExclusiveInUse = true;
            if (string.IsNullOrEmpty(ep.ExclusiveInUseBy)) ep.ExclusiveInUseBy = "Exclusive Client (CoreAudio)";
            return;
        }
        if (hr != 0 || obj == null)
            return;

        try
        {
            var meter = (IAudioMeterInformation)obj;
            var info = new PeakMeterInfo();
            if (meter.GetPeakValue(out float peak) == 0) info.MasterPeak = peak;
            if (meter.GetMeteringChannelCount(out uint ch) == 0 && ch > 0 && ch <= 32)
            {
                info.ChannelCount = (int)ch;
                var vals = new float[ch];
                if (meter.GetChannelsPeakValues(ch, vals) == 0)
                    info.ChannelPeaks.AddRange(vals);
            }
            ep.PeakMeter = info;
        }
        finally { Marshal.ReleaseComObject(obj); }
    }

    private static void InspectSpatialAudio(IMMDevice dev, AudioEndpointInfo ep)
    {
        var iid = AudioConstants.IID_ISpatialAudioClient;
        if (dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var obj) != 0 || obj == null)
            return;

        try
        {
            if (obj is ISpatialAudioClient spatial)
            {
                var g = SpatialSonicGuid;
                int hr = spatial.IsSpatialAudioStreamAvailable(ref g, IntPtr.Zero);
                ep.IsSpatialAudioAvailable = hr == 0;
            }
        }
        catch (Exception ex) { AppLog.Trace("CoreAudioCollector#5", ex); }
        finally { Marshal.ReleaseComObject(obj); }
    }

    private static void InspectSessions(IMMDevice dev, AudioEndpointInfo ep, List<AudioSessionInfo> allSessions)
    {
        var iid = AudioConstants.IID_IAudioSessionManager2;
        if (dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var obj) != 0 || obj == null)
            return;

        try
        {
            var mgr = (IAudioSessionManager2)obj;
            if (mgr.GetSessionEnumerator(out var enumerator) != 0 || enumerator == null)
                return;

            var persistedOutCache = new Dictionary<uint, string>();
            var persistedInCache = new Dictionary<uint, string>();
            try
            {
                enumerator.GetCount(out int count);
                for (int i = 0; i < count; i++)
                {
                    if (enumerator.GetSession(i, out var ctrl) != 0 || ctrl == null)
                        continue;

                    try
                    {
                        var ctrl2 = ctrl as IAudioSessionControl2;
                        ctrl.GetState(out var st);
                        if (st == AudioSessionState.Expired) continue;
                        ctrl.GetDisplayName(out string dispName);
                        uint pid = 0;
                        string sessId = "";
                        string sessInstId = "";
                        bool isSys = false;

                        if (ctrl2 != null)
                        {
                            ctrl2.GetProcessId(out pid);
                            ctrl2.GetSessionIdentifier(out sessId);
                            ctrl2.GetSessionInstanceIdentifier(out sessInstId);
                            isSys = ctrl2.IsSystemSoundsSession() == 0;
                        }

                        string procName = isSys ? "System Sounds" : $"PID {pid}";
                        string friendlyAppName = procName;
                        string winTitle = "";
                        string exePath = "";
                        var detectedApis = new List<string>();
                        var loadedMods = new List<string>();

                        if (pid > 0)
                        {
                            long nowMs = Environment.TickCount64;
                            if (_procScanCache.TryGetValue(pid, out var cachedProc) && (nowMs - cachedProc.tickMs) < ProcScanTtlMs)
                            {
                                procName = isSys ? $"System Sounds ({cachedProc.procName})" : cachedProc.procName;
                                friendlyAppName = isSys ? $"System Sounds ({cachedProc.friendlyName})" : cachedProc.friendlyName;
                                winTitle = isSys ? "" : cachedProc.windowTitle;
                                exePath = cachedProc.exePath;
                                detectedApis = cachedProc.apis;
                                loadedMods = cachedProc.mods;
                            }
                            else
                            {
                                string rawProc = $"PID {pid}";
                                try
                                {
                                    using var p = Process.GetProcessById((int)pid);
                                    rawProc = p.ProcessName;
                                }
                                catch (Exception ex) { AppLog.Trace("CoreAudioCollector#6", ex); }
                                exePath = ProcessInspector.TryGetExePath((int)pid);
                                string rawFriendly = ProcessInspector.TryGetFriendlyAppName(exePath, rawProc);
                                string rawWinTitle = isSys ? "" : ProcessInspector.TryGetMainWindowTitle((int)pid);
                                (detectedApis, loadedMods) = ProcessInspector.InspectAudioModules((int)pid);
                                if (_procScanCache.Count > 256) _procScanCache.Clear();
                                _procScanCache[pid] = (nowMs, rawProc, rawFriendly, rawWinTitle, exePath, detectedApis, loadedMods);
                                procName = isSys ? $"System Sounds ({rawProc})" : rawProc;
                                friendlyAppName = isSys ? $"System Sounds ({rawFriendly})" : rawFriendly;
                                winTitle = rawWinTitle;
                            }
                        }
                        else
                        {
                            detectedApis.Add("WASAPI");
                        }

                        float volScalar = 1f;
                        bool isMuted = false;
                        if (ctrl is ISimpleAudioVolume sav)
                        {
                            sav.GetMasterVolume(out volScalar);
                            sav.GetMute(out isMuted);
                        }

                        var chVols = new List<float>();
                        if (ctrl is IChannelAudioVolume cav && cav.GetChannelCount(out uint chCount) == 0 && chCount <= 16)
                        {
                            var arr = new float[chCount];
                            if (cav.GetAllVolumes(chCount, arr) == 0)
                                chVols.AddRange(arr);
                        }

                        float peak = 0f;
                        var chPeaks = new List<float>();
                        bool hasSessionMeter = false;
                        if (ctrl is IAudioMeterInformation meter)
                        {
                            meter.GetPeakValue(out peak);
                            meter.GetMeteringChannelCount(out uint meterCh);
                            if (meterCh > 0 && meterCh <= 32)
                            {
                                var pVals = new float[meterCh];
                                if (meter.GetChannelsPeakValues(meterCh, pVals) == 0)
                                    chPeaks.AddRange(pVals);
                            }
                            hasSessionMeter = meterCh > 0 || peak > 0f;
                        }

                        string cleanDisp = string.IsNullOrWhiteSpace(dispName) || dispName.StartsWith("@")
                            ? friendlyAppName
                            : dispName;

                        string persistedOut = pid > 0
                            ? (persistedOutCache.TryGetValue(pid, out var po) ? po : (persistedOutCache[pid] = AudioPolicyConfigClient.GetPersistedEndpoint(pid, EDataFlow.eRender)))
                            : "";
                        string persistedIn = pid > 0
                            ? (persistedInCache.TryGetValue(pid, out var pi) ? pi : (persistedInCache[pid] = AudioPolicyConfigClient.GetPersistedEndpoint(pid, EDataFlow.eCapture)))
                            : "";
                        string flowPersisted = ep.DataFlow == "Capture" ? persistedIn : persistedOut;
                        bool routePending = !string.IsNullOrEmpty(flowPersisted) &&
                                            !flowPersisted.Equals(ep.Id, StringComparison.OrdinalIgnoreCase);

                        var loadedLegacy = detectedApis
                            .Where(a => !a.Equals("WASAPI", StringComparison.OrdinalIgnoreCase))
                            .ToList();

                        allSessions.Add(new AudioSessionInfo
                        {
                            Key = $"{ep.Id}|{pid}|{sessInstId}",
                            EndpointId = ep.Id,
                            EndpointName = ep.FriendlyName,
                            DataFlow = ep.DataFlow,
                            ProcessId = (int)pid,
                            ProcessName = procName,
                            FriendlyAppName = friendlyAppName,
                            WindowTitle = winTitle,
                            ExePath = exePath,
                            DisplayName = cleanDisp,
                            SessionIdentifier = sessId ?? "",
                            SessionInstanceIdentifier = sessInstId ?? "",
                            State = st.ToString(),
                            IsSystemSounds = isSys,
                            VolumeScalar = volScalar,
                            IsMuted = isMuted,
                            ChannelVolumes = chVols,
                            PeakLevel = peak,
                            ChannelPeaks = chPeaks,
                            HasSessionMeter = hasSessionMeter,
                            ActiveApi = "WASAPI",
                            PersistedOutputEndpointId = persistedOut,
                            PersistedInputEndpointId = persistedIn,
                            RoutePendingRestart = routePending,
                            DetectedAudioApis = detectedApis,
                            LoadedLegacyDlls = loadedLegacy,
                            LoadedAudioModules = loadedMods
                        });
                    }
                    finally { Marshal.ReleaseComObject(ctrl); }
                }
            }
            finally { Marshal.ReleaseComObject(enumerator); }
        }
        finally { Marshal.ReleaseComObject(obj); }
    }

    private static void InspectTopology(IMMDevice dev, AudioEndpointInfo ep)
    {
        var iid = AudioConstants.IID_IDeviceTopology;
        if (dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var obj) != 0 || obj == null)
            return;

        try
        {
            var epTopo = (IDeviceTopology)obj;
            var info = ep.Topology;
            if (epTopo.GetConnectorCount(out uint cCount) != 0 || cCount == 0)
                return;

            var visitedParts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var visitedTopos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (uint c = 0; c < cCount; c++)
            {
                if (epTopo.GetConnector(c, out var epConn) != 0 || epConn == null)
                    continue;
                try
                {
                    epConn.GetType(out var cType);
                    epConn.GetDataFlow(out var cFlow);
                    info.EndpointConnectorType = cType.ToString();
                    info.EndpointConnectorDataFlow = cFlow == EDataFlow.eRender ? "Render" : "Capture";

                    if (epConn.GetDeviceIdConnectedTo(out string connDevId) == 0)
                        info.ConnectedDeviceId = connDevId ?? "";
                    if (epConn.GetConnectorIdConnectedTo(out string connId) == 0)
                        info.ConnectedConnectorId = connId ?? "";

                    if (epConn.GetConnectedTo(out var targetConn) == 0 && targetConn != null)
                    {
                        try
                        {
                            if (targetConn is IPart startPart)
                            {
                                TraverseTopologyGraph(startPart, ep.DataFlow, info, visitedParts, visitedTopos, depth: 0);
                            }
                        }
                        finally { Marshal.ReleaseComObject(targetConn); }
                    }
                }
                finally { Marshal.ReleaseComObject(epConn); }
            }

            if (string.IsNullOrWhiteSpace(info.HardwareDeviceId) && !string.IsNullOrWhiteSpace(info.ConnectedDeviceId))
                info.HardwareDeviceId = NormalizeTopologyToPnpId(info.ConnectedDeviceId);

            var subunitNames = info.Nodes
                .Where(n => n.PartType == "Subunit")
                .Select(n => n.SubTypeName)
                .Distinct()
                .ToList();
            info.KsNodeSummary = subunitNames.Count > 0 ? string.Join(" -> ", subunitNames) : "Direct KS Bridge";
            if (ep.DataFlow == "Capture")
            {
                var agcNode = info.Nodes.FirstOrDefault(n => n.HardwareAgcEnabled.HasValue);
                if (agcNode != null) ep.MicAgcEnabled = agcNode.HardwareAgcEnabled;
                var loudNode = info.Nodes.FirstOrDefault(n => n.HardwareLoudnessEnabled.HasValue);
                if (loudNode != null) ep.MicLoudnessEnabled = loudNode.HardwareLoudnessEnabled;
            }
            ep.ToneControls = info.Nodes
                .SelectMany(n => n.ToneControls)
                .GroupBy(t => t.Band, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderBy(t => t.Band == "Bass" ? 0 : t.Band == "Midrange" ? 1 : 2)
                .ToList();
        }
        catch (Exception ex) { AppLog.Trace("CoreAudioCollector#7", ex); }
        finally { Marshal.ReleaseComObject(obj); }
    }

    internal static string NormalizeTopologyToPnpId(string rawTopoId)
    {
        if (string.IsNullOrWhiteSpace(rawTopoId)) return "";
        string s = rawTopoId.Trim();
        // Format: {2}.\\?\bthenum#{uuid}_vid...#7&...#{6994ad04-...}\pin
        int uncIdx = s.IndexOf(@"\\?\", StringComparison.Ordinal);
        if (uncIdx >= 0) s = s[(uncIdx + 4)..];
        int guidIdx = s.LastIndexOf("#{", StringComparison.Ordinal);
        if (guidIdx >= 0) s = s[..guidIdx];
        if (s.Contains('#')) s = s.Replace('#', '\\');
        return s.ToUpperInvariant();
    }

    private static void TraverseTopologyGraph(
        IPart part,
        string endpointFlow,
        TopologyPathInfo info,
        HashSet<string> visitedParts,
        HashSet<string> visitedTopos,
        int depth)
    {
        if (depth > 28 || visitedParts.Count > 80)
        {
            info.IsTruncated = true;
            return;
        }

        part.GetGlobalId(out string globalId);
        if (string.IsNullOrWhiteSpace(globalId) || !visitedParts.Add(globalId))
            return;

        part.GetName(out string name);
        part.GetLocalId(out uint localId);
        part.GetPartType(out var pType);
        part.GetSubType(out var subType);

        string topoDevId = "";
        if (part.GetTopologyObject(out var topo) == 0 && topo != null)
        {
            try
            {
                topo.GetDeviceId(out topoDevId);
                if (!string.IsNullOrWhiteSpace(topoDevId) && string.IsNullOrWhiteSpace(info.HardwareDeviceId))
                {
                    if (!topoDevId.StartsWith("{0.", StringComparison.OrdinalIgnoreCase) &&
                        !topoDevId.StartsWith(@"SWD\MMDEVAPI", StringComparison.OrdinalIgnoreCase))
                    {
                        info.HardwareDeviceId = NormalizeTopologyToPnpId(topoDevId);
                    }
                    info.HardwareTopologyId = topoDevId;
                }
            }
            finally { Marshal.ReleaseComObject(topo); }
        }

        var node = new TopologyNodeInfo
        {
            GlobalId = globalId,
            LocalId = localId,
            Name = name ?? "",
            PartType = pType.ToString(),
            SubTypeGuid = subType.ToString("B").ToUpperInvariant(),
            SubTypeName = AudioConstants.DecodeKsNodeType(subType),
            TopologyDeviceId = topoDevId
        };

        // Control interfaces & live KS subunit volume/mute
        if (part.GetControlInterfaceCount(out uint ctrlCount) == 0)
        {
            for (uint i = 0; i < ctrlCount; i++)
            {
                if (part.GetControlInterface(i, out var ci) == 0 && ci != null)
                {
                    try
                    {
                        if (ci.GetIID(out var iid) == 0)
                        {
                            string ifaceName = AudioConstants.DecodeControlInterface(iid);
                            node.ControlInterfaces.Add(ifaceName);

                            if (ifaceName == "IAudioVolumeLevel")
                            {
                                var volIid = iid;
                                if (part.Activate(CLSCTX_ALL, ref volIid, out var vObj) == 0 && vObj is IKsAudioVolumeLevel ksVol)
                                {
                                    try
                                    {
                                        if (ksVol.GetChannelCount(out uint chCnt) == 0 && chCnt > 0)
                                        {
                                            node.HardwareVolumeChannelCount = chCnt;
                                            if (ksVol.GetLevelRange(0, out float minDb, out float maxDb, out float stepDb) == 0)
                                            {
                                                node.HardwareVolumeMinDb = (float)Math.Round(minDb, 2);
                                                node.HardwareVolumeMaxDb = (float)Math.Round(maxDb, 2);
                                                node.HardwareVolumeStepDb = stepDb > 0 ? (float)Math.Round(stepDb, 2) : 0.5f;
                                            }
                                            uint readCh = Math.Min(chCnt, 8u);
                                            for (uint ch = 0; ch < readCh; ch++)
                                            {
                                                if (ksVol.GetLevel(ch, out float cDb) == 0)
                                                    node.HardwareChannelVolumesDb.Add((float)Math.Round(cDb, 2));
                                            }
                                            if (node.HardwareChannelVolumesDb.Count > 0)
                                                node.HardwareVolumeDb = node.HardwareChannelVolumesDb[0];
                                        }
                                        else if (ksVol.GetLevel(0, out float db) == 0)
                                        {
                                            node.HardwareVolumeDb = (float)Math.Round(db, 2);
                                        }
                                    }
                                    finally { Marshal.ReleaseComObject(vObj); }
                                }
                            }
                            else if (ifaceName == "IAudioMute")
                            {
                                var muteIid = iid;
                                if (part.Activate(CLSCTX_ALL, ref muteIid, out var mObj) == 0 && mObj is IKsAudioMute ksMute)
                                {
                                    try
                                    {
                                        if (ksMute.GetMute(out bool muted) == 0)
                                            node.HardwareMuted = muted;
                                    }
                                    finally { Marshal.ReleaseComObject(mObj); }
                                }
                            }
                            else if (ifaceName == "IAudioAutoGainControl")
                            {
                                var agcIid = iid;
                                if (part.Activate(CLSCTX_ALL, ref agcIid, out var agcObj) == 0 && agcObj is IAudioAutoGainControl agc)
                                {
                                    try
                                    {
                                        if (agc.GetEnabled(out bool enabled) == 0)
                                            node.HardwareAgcEnabled = enabled;
                                    }
                                    finally { Marshal.ReleaseComObject(agcObj); }
                                }
                            }
                            else if (ifaceName == "IAudioLoudness")
                            {
                                var loudIid = iid;
                                if (part.Activate(CLSCTX_ALL, ref loudIid, out var loudObj) == 0 && loudObj is IAudioLoudness loud)
                                {
                                    try
                                    {
                                        if (loud.GetEnabled(out bool enabled) == 0)
                                            node.HardwareLoudnessEnabled = enabled;
                                    }
                                    finally { Marshal.ReleaseComObject(loudObj); }
                                }
                            }
                            else if (ifaceName is "IAudioBass" or "IAudioMidrange" or "IAudioTreble")
                            {
                                var tIid = iid;
                                if (part.Activate(CLSCTX_ALL, ref tIid, out var tObj) == 0 && tObj != null)
                                {
                                    try
                                    {
                                        uint ch = 0; float minDb = 0, maxDb = 0, step = 0, lvl = 0;
                                        bool ok = false;
                                        if (tObj is IAudioBass bass &&
                                            bass.GetChannelCount(out ch) == 0 && ch > 0 &&
                                            bass.GetLevelRange(0, out minDb, out maxDb, out step) == 0 &&
                                            bass.GetLevel(0, out lvl) == 0) ok = true;
                                        else if (tObj is IAudioMidrange mid &&
                                            mid.GetChannelCount(out ch) == 0 && ch > 0 &&
                                            mid.GetLevelRange(0, out minDb, out maxDb, out step) == 0 &&
                                            mid.GetLevel(0, out lvl) == 0) ok = true;
                                        else if (tObj is IAudioTreble treb &&
                                            treb.GetChannelCount(out ch) == 0 && ch > 0 &&
                                            treb.GetLevelRange(0, out minDb, out maxDb, out step) == 0 &&
                                            treb.GetLevel(0, out lvl) == 0) ok = true;

                                        if (ok)
                                        {
                                            string band = ifaceName switch
                                            {
                                                "IAudioBass" => "Bass",
                                                "IAudioMidrange" => "Midrange",
                                                _ => "Treble"
                                            };
                                            node.ToneControls.Add(new EndpointToneControl
                                            {
                                                Band = band,
                                                LevelDb = (float)Math.Round(lvl, 2),
                                                MinDb = (float)Math.Round(minDb, 2),
                                                MaxDb = (float)Math.Round(maxDb, 2),
                                                StepDb = step > 0 ? (float)Math.Round(step, 2) : 0.5f,
                                                ChannelCount = ch
                                            });
                                        }
                                    }
                                    finally { Marshal.ReleaseComObject(tObj); }
                                }
                            }
                        }
                    }
                    finally { Marshal.ReleaseComObject(ci); }
                }
            }
        }

        // Physical Jacks via IKsJackDescription / IKsJackDescription2
        ReadJackDescriptions(part, node, info);

        if (part is IConnector conn)
        {
            if (conn.GetType(out var ct) == 0) node.ConnectorType = ct.ToString();
            if (conn.GetDataFlow(out var df) == 0) node.DataFlow = df == EDataFlow.eRender ? "Render" : "Capture";
            if (conn.IsConnected(out bool isConn) == 0) node.IsConnected = isConn;
            if (conn.GetDeviceIdConnectedTo(out string cDev) == 0) node.ConnectedToDeviceId = cDev ?? "";
            if (conn.GetConnectorIdConnectedTo(out string cId) == 0) node.ConnectedToGlobalId = cId ?? "";

            // Follow Software_IO bridge to Wave Filter topology if applicable
            if (ct == ConnectorType.SoftwareIo && isConn &&
                !string.IsNullOrWhiteSpace(cDev) &&
                !cDev.StartsWith(@"SWD\MMDEVAPI", StringComparison.OrdinalIgnoreCase) &&
                visitedTopos.Add(cDev))
            {
                if (conn.GetConnectedTo(out var nextConn) == 0 && nextConn != null)
                {
                    try
                    {
                        if (nextConn is IPart nextPart)
                            TraverseTopologyGraph(nextPart, endpointFlow, info, visitedParts, visitedTopos, depth + 1);
                    }
                    finally { Marshal.ReleaseComObject(nextConn); }
                }
            }
        }

        info.Nodes.Add(node);

        // Traverse BOTH incoming and outgoing parts inside the KS filter (cycle-safe via visitedParts)
        void WalkPartsList(int hrList, IPartsList? list, bool isOutgoing)
        {
            if (hrList != 0 || list == null) return;
            try
            {
                list.GetCount(out uint count);
                for (uint i = 0; i < count; i++)
                {
                    if (list.GetPart(i, out var child) == 0 && child != null)
                    {
                        try
                        {
                            child.GetGlobalId(out string childGlobalId);
                            info.Edges.Add(new TopologyEdgeInfo
                            {
                                FromGlobalId = isOutgoing ? globalId : childGlobalId,
                                ToGlobalId = isOutgoing ? childGlobalId : globalId
                            });
                            TraverseTopologyGraph(child, endpointFlow, info, visitedParts, visitedTopos, depth + 1);
                        }
                        finally { Marshal.ReleaseComObject(child); }
                    }
                }
            }
            finally { Marshal.ReleaseComObject(list); }
        }

        int hrIn = part.EnumPartsIncoming(out var inList);
        WalkPartsList(hrIn, inList, isOutgoing: false);
        int hrOut = part.EnumPartsOutgoing(out var outList);
        WalkPartsList(hrOut, outList, isOutgoing: true);
    }

    private static void ReadJackDescriptions(IPart part, TopologyNodeInfo node, TopologyPathInfo info)
    {
        var iidJack = AudioConstants.IID_IKsJackDescription;
        if (part.Activate(CLSCTX_ALL, ref iidJack, out var jackObj) != 0 || jackObj == null)
            return;

        try
        {
            var jd = (IKsJackDescription)jackObj;
            if (jd.GetJackCount(out uint jCount) != 0 || jCount == 0)
                return;

            object? jackObj2 = null;
            IKsJackDescription2? jd2 = null;
            var iidJack2 = AudioConstants.IID_IKsJackDescription2;
            if (part.Activate(CLSCTX_ALL, ref iidJack2, out jackObj2) == 0 && jackObj2 != null)
                jd2 = jackObj2 as IKsJackDescription2;

            try
            {
                for (uint j = 0; j < jCount; j++)
                {
                    if (jd.GetJackDescription(j, out var desc) != 0) continue;

                    uint? caps = null;
                    string capsText = "";
                    if (jd2 != null && jd2.GetJackDescription2(j, out var d2) == 0)
                    {
                        caps = d2.JackCapabilities;
                        var cList = new List<string>();
                        if ((d2.JackCapabilities & 1) != 0) cList.Add("PresenceDetect");
                        if ((d2.JackCapabilities & 2) != 0) cList.Add("DynamicFormatChange");
                        capsText = cList.Count > 0 ? string.Join(", ", cList) : "None";
                    }

                    // Color is COLORREF (0x00BBGGRR)
                    byte r = (byte)(desc.Color & 0xFF);
                    byte g = (byte)((desc.Color >> 8) & 0xFF);
                    byte b = (byte)((desc.Color >> 16) & 0xFF);
                    string hex = $"#{r:X2}{g:X2}{b:X2}";

                    info.Jacks.Add(new JackInfo
                    {
                        ChannelMapping = desc.ChannelMapping,
                        ColorRaw = desc.Color,
                        ColorHex = desc.Color == 0 ? "" : hex,
                        ConnectionType = AudioConstants.DecodeJackConnectionType(desc.ConnectionType),
                        GeoLocation = AudioConstants.DecodeGeoLocation(desc.GeoLocation),
                        GenLocation = AudioConstants.DecodeGenLocation(desc.GenLocation),
                        PortConnection = AudioConstants.DecodePortConnection(desc.PortConnection),
                        IsConnected = desc.IsConnected,
                        JackCapabilities = caps,
                        JackCapabilitiesText = capsText,
                        PartName = node.Name
                    });
                }
            }
            finally
            {
                if (jackObj2 != null) Marshal.ReleaseComObject(jackObj2);
            }
        }
        finally { Marshal.ReleaseComObject(jackObj); }
    }

    private static string ReadStringProp(IPropertyStore props, PropertyKey key)
    {
        if (props.GetValue(ref key, out var pv) != 0) return "";
        try
        {
            if (pv.vt == 31 && pv.ptr1 != IntPtr.Zero) // VT_LPWSTR
                return Marshal.PtrToStringUni(pv.ptr1) ?? "";
        }
        finally { pv.Dispose(); }
        return "";
    }

    private static string ReadGuidProp(IPropertyStore props, PropertyKey key)
    {
        if (props.GetValue(ref key, out var pv) != 0) return "";
        try
        {
            if (pv.vt == 72 && pv.ptr1 != IntPtr.Zero) // VT_CLSID
                return Marshal.PtrToStructure<Guid>(pv.ptr1).ToString("B").ToUpperInvariant();
            if (pv.vt == 31 && pv.ptr1 != IntPtr.Zero)
                return Marshal.PtrToStringUni(pv.ptr1) ?? "";
        }
        finally { pv.Dispose(); }
        return "";
    }

    private static uint? ReadUIntProp(IPropertyStore props, PropertyKey key)
    {
        if (props.GetValue(ref key, out var pv) != 0) return null;
        try
        {
            if (pv.vt == 19 || pv.vt == 3) // VT_UI4 or VT_I4
                return (uint)(pv.ptr1.ToInt64() & 0xFFFFFFFF);
            if (pv.vt == 11) // VT_BOOL
                return (short)(pv.ptr1.ToInt64() & 0xFFFF) != 0 ? 1u : 0u;
        }
        finally { pv.Dispose(); }
        return null;
    }

    private static WaveFormatInfo? ReadWaveFormatProp(IPropertyStore props, PropertyKey key)
    {
        if (props.GetValue(ref key, out var pv) != 0) return null;
        try
        {
            if (pv.vt == 65 && pv.ptr2 != IntPtr.Zero) // VT_BLOB
            {
                int size = (int)(pv.ptr1.ToInt64() & 0xFFFFFFFF);
                if (size >= Marshal.SizeOf<WaveFormatEx>())
                    return ParseWaveFormatPtr(pv.ptr2, size);
            }
        }
        finally { pv.Dispose(); }
        return null;
    }

    private static WaveFormatInfo? ParseWaveFormatPtr(IntPtr ptr, int maxBytes = int.MaxValue)
    {
        if (ptr == IntPtr.Zero || maxBytes < Marshal.SizeOf<WaveFormatEx>()) return null;
        var wfx = Marshal.PtrToStructure<WaveFormatEx>(ptr);
        var info = new WaveFormatInfo
        {
            FormatTag = wfx.wFormatTag,
            Channels = wfx.nChannels,
            SampleRate = wfx.nSamplesPerSec,
            AvgBytesPerSec = wfx.nAvgBytesPerSec,
            BlockAlign = wfx.nBlockAlign,
            BitsPerSample = wfx.wBitsPerSample,
            ValidBitsPerSample = wfx.wBitsPerSample
        };

        if (wfx.wFormatTag == 0xFFFE && wfx.cbSize >= 22 && maxBytes >= Marshal.SizeOf<WaveFormatExtensible>()) // WAVE_FORMAT_EXTENSIBLE
        {
            var ext = Marshal.PtrToStructure<WaveFormatExtensible>(ptr);
            info.FormatTagName = "WAVE_FORMAT_EXTENSIBLE";
            info.ValidBitsPerSample = ext.wValidBitsPerSample;
            info.ChannelMask = ext.dwChannelMask;
            info.ChannelMaskText = AudioConstants.DecodeChannelMask(ext.dwChannelMask);
            info.SubFormatGuid = ext.SubFormat.ToString("B").ToUpperInvariant();
            info.SubFormatName = AudioConstants.DecodeSubFormat(ext.SubFormat);
        }
        else
        {
            info.FormatTagName = wfx.wFormatTag switch
            {
                1 => "PCM",
                3 => "IEEE_FLOAT",
                _ => $"Tag(0x{wfx.wFormatTag:X})"
            };
            info.SubFormatName = info.FormatTagName;
        }
        return info;
    }

    private static string? FormatPropVariant(PropVariant pv)
    {
        return pv.vt switch
        {
            31 when pv.ptr1 != IntPtr.Zero => Marshal.PtrToStringUni(pv.ptr1),
            19 or 3 => ((uint)(pv.ptr1.ToInt64() & 0xFFFFFFFF)).ToString(),
            18 or 2 => ((ushort)(pv.ptr1.ToInt64() & 0xFFFF)).ToString(),
            21 or 20 => pv.ptr1.ToInt64().ToString(),
            11 => ((short)(pv.ptr1.ToInt64() & 0xFFFF) != 0).ToString(),
            72 when pv.ptr1 != IntPtr.Zero => Marshal.PtrToStructure<Guid>(pv.ptr1).ToString("B").ToUpperInvariant(),
            65 => $"BLOB ({pv.ptr1.ToInt64() & 0xFFFFFFFF} bytes)",
            4127 when pv.ptr2 != IntPtr.Zero => ReadStringVector(pv),
            0 => null,
            _ => $"VT_{pv.vt}"
        };
    }

    private static string ReadStringVector(PropVariant pv)
    {
        int count = (int)(pv.ptr1.ToInt64() & 0xFFFFFFFF);
        if (count <= 0 || count > 64) return $"LPWSTR[{count}]";
        var parts = new List<string>(count);
        for (int i = 0; i < count; i++)
        {
            IntPtr strPtr = Marshal.ReadIntPtr(pv.ptr2, i * IntPtr.Size);
            if (strPtr != IntPtr.Zero)
                parts.Add(Marshal.PtrToStringUni(strPtr) ?? "");
        }
        return string.Join(" | ", parts);
    }
}
