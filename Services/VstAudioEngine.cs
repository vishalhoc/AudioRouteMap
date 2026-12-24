using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using AudioRouteMap.Models;
using AudioRouteMap.Native;

namespace AudioRouteMap.Services;

/// <summary>
/// Real-time WASAPI Capture/Loopback -> VST2 x64 / Built-in DSP -> WASAPI Render audio engine.
/// Zero GC allocations in the audio loop; zero threads or loaded DLLs when idle/disabled.
/// </summary>
internal sealed unsafe partial class VstAudioEngine : IDisposable
{
    public static VstAudioEngine Instance { get; } = new();

    private const int DefaultSampleRate = 48000;
    private const int DefaultBlockFrames = 512;
    private const int RingCapacity = 32768; // power of 2
    private const int RingMask = RingCapacity - 1;
    private const long HnsPerMs = 10_000;

    [DllImport("avrt.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr AvSetMmThreadCharacteristicsW(string taskName, out uint taskIndex);

    [DllImport("avrt.dll")]
    private static extern bool AvRevertMmThreadCharacteristics(IntPtr avrtHandle);

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint uPeriod);

    private static readonly ConcurrentDictionary<string, string> _loopbackBusyMap = new(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyCollection<string> GetKnownBusyEndpoints() => _loopbackBusyMap.Keys.ToArray();
    public static void ReportEndpointBusy(string epId, string reason)
    {
        if (!string.IsNullOrWhiteSpace(epId)) _loopbackBusyMap[epId] = reason;
    }
    public static void ClearEndpointBusy(string epId)
    {
        if (!string.IsNullOrWhiteSpace(epId)) _loopbackBusyMap.TryRemove(epId, out _);
    }

    private readonly ConcurrentDictionary<string, IPluginPipeline> _pipelines = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, PluginRuntimeState> _lastStates = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _ctlLock = new();
    private volatile AudioSnapshot? _latestSnapshot;
    private Func<AudioSnapshot>? _snapshotProvider;

    public void UpdateSnapshot(AudioSnapshot? snapshot) => _latestSnapshot = snapshot;
    public void SetSnapshotProvider(Func<AudioSnapshot> provider) => _snapshotProvider = provider;

    private AudioSnapshot? GetSnapshotSafe()
    {
        var s = _latestSnapshot;
        if (s != null) return s;
        try
        {
            s = _snapshotProvider?.Invoke();
            if (s != null) _latestSnapshot = s;
        }
        catch (Exception ex) { AppLog.Trace("VstEngine.GetSnapshot", ex); }
        return s;
    }

    private VstAudioEngine() { }

    public int RunningCount => _pipelines.Values.Count(p => p.IsRunning);

    public Dictionary<string, PluginRuntimeState> GetAllRuntimeStates(IEnumerable<PluginNodeConfig> nodes)
    {
        var result = new Dictionary<string, PluginRuntimeState>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in nodes)
        {
            if (_pipelines.TryGetValue(node.Id, out var pipe))
            {
                result[node.Id] = pipe.GetStageSnapshot(node.Id);
            }
            else if (_lastStates.TryGetValue(node.Id, out var last))
            {
                result[node.Id] = new PluginRuntimeState
                {
                    IsRunning = false,
                    Status = last.Status,
                    Error = last.Error,
                    HasEditor = node.Kind.Equals("VST2", StringComparison.OrdinalIgnoreCase) ||
                                node.Kind.Equals("VST3", StringComparison.OrdinalIgnoreCase),
                    EffectName = last.EffectName,
                    VendorName = last.VendorName,
                    NumInputs = last.NumInputs,
                    NumOutputs = last.NumOutputs,
                    NumParams = last.NumParams
                };
            }
            else
            {
                bool hasGui = node.Kind.Equals("VST2", StringComparison.OrdinalIgnoreCase) ||
                              node.Kind.Equals("VST3", StringComparison.OrdinalIgnoreCase);
                result[node.Id] = new PluginRuntimeState
                {
                    IsRunning = false,
                    Status = "STOPPED",
                    Error = "",
                    HasEditor = hasGui
                };
            }
        }
        return result;
    }

    public (bool ok, string message) StartPipeline(string pluginId)
    {
        lock (_ctlLock)
        {
            if (!SettingsService.Current.PluginSupportEnabled)
                return (false, "Enable Plugin & VST Playground first.");

            var node = SettingsService.Current.PluginNodes.FirstOrDefault(n => n.Id == pluginId);
            if (node == null)
                return (false, "Plugin node not found.");

            // Stop existing instance for this plugin (VST2, VST3, and Built-in DSP all run live natively!)
            StopPipelineInternal(pluginId);

            // Resolve full serial plugin chain: ep:In -> [P1 -> P2 -> ... -> Pn] -> ep:Out
            var (chainOk, chain, rootInputId, finalOutputId, chainErr) = ResolveChain(pluginId);
            if (!chainOk)
            {
                _lastStates[pluginId] = new PluginRuntimeState { Status = "ERROR", Error = chainErr };
                return (false, chainErr);
            }

            // Stop any existing pipeline holding any node in this chain
            foreach (var cn in chain)
                StopPipelineInternal(cn.Id);

            // Check for parallel 1-to-many fan-out branches (e.g. A -> B and A -> C both having InputSourceId = plugin:A)
            var parallelChildren = SettingsService.Current.PluginNodes
                .Where(n => n.Enabled && string.Equals(n.InputSourceId, $"plugin:{chain[0].Id}", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (chain.Count == 1 && parallelChildren.Count > 1 && string.IsNullOrWhiteSpace(chain[0].OutputTargetId))
            {
                var branchPipes = new List<IPluginPipeline>();
                var branchErrs = new List<string>();
                foreach (var child in parallelChildren)
                {
                    var sub = new List<PluginNodeConfig> { chain[0], child };
                    var p = BuildSinglePipeline(sub, rootInputId, child.OutputTargetId, out string bErr);
                    if (p != null) branchPipes.Add(p);
                    else branchErrs.Add($"{child.Name}: {bErr}");
                }
                if (branchPipes.Count > 0)
                {
                    var fanOut = new ParallelFanOutPipeline(branchPipes);
                    var (fOk, fErr) = fanOut.Start();
                    if (!fOk)
                    {
                        fanOut.Dispose();
                        string msg = string.IsNullOrEmpty(fErr) ? string.Join(" | ", branchErrs) : fErr;
                        _lastStates[pluginId] = new PluginRuntimeState { Status = "ERROR", Error = msg };
                        return (false, msg);
                    }
                    foreach (var nid in fanOut.NodeIds)
                    {
                        _pipelines[nid] = fanOut;
                        _lastStates[nid] = fanOut.GetStageSnapshot(nid);
                    }
                    return (true, $"LIVE parallel 1-to-{branchPipes.Count} fan-out started from '{chain[0].Name}'.");
                }
            }

            // Build single (serial/multi-ch/native-ASIO/cross-driver-bridge) pipeline
            var builtPipe = BuildSinglePipeline(chain, rootInputId, finalOutputId, out string buildErr);
            if (builtPipe == null)
            {
                foreach (var cn in chain)
                    _lastStates[cn.Id] = new PluginRuntimeState { Status = "ERROR", Error = buildErr };
                return (false, buildErr);
            }

            var (ok, err) = builtPipe.Start();
            if (!ok)
            {
                builtPipe.Dispose();
                foreach (var cn in chain)
                    _lastStates[cn.Id] = new PluginRuntimeState { Status = "ERROR", Error = err };
                return (false, err);
            }

            foreach (var cn in chain)
            {
                _pipelines[cn.Id] = builtPipe;
                _lastStates[cn.Id] = builtPipe.GetStageSnapshot(cn.Id);
            }
            string chainLabel = string.Join(" → ", chain.Select(c => c.Name));
            string modeLabel = builtPipe switch
            {
                AsioHostPipeline ap => $"LIVE Native ASIO ({ap.SampleRate}Hz · {ap.BufferFrames}f)",
                CrossBridgePipeline => "LIVE Cross-Driver Bridge (drift-compensated)",
                _ => chain.Count > 1 ? $"LIVE serial DSP chain ({chain.Count} plugins)" : "LIVE DSP started"
            };
            return (true, $"{modeLabel}: {chainLabel}");
        }
    }

    private IPluginPipeline? BuildSinglePipeline(List<PluginNodeConfig> chain, string rootInputId, string finalOutputId, out string error)
    {
        error = "";
        var inAsio = ParseAsioRef(rootInputId);
        var outAsio = ParseAsioRef(finalOutputId);
        var snap = GetSnapshotSafe();

        // 1. Native Exclusive IASIO Send/Return Host (same ASIO driver on both sides)
        if (inAsio.isAsio && outAsio.isAsio &&
            string.Equals(inAsio.driverName, outAsio.driverName, StringComparison.OrdinalIgnoreCase))
        {
            var drv = snap?.LegacyApis?.AsioDrivers?.FirstOrDefault(a =>
                string.Equals(a.Name, inAsio.driverName, StringComparison.OrdinalIgnoreCase));
            if (drv == null || string.IsNullOrWhiteSpace(drv.Clsid))
            {
                error = $"ASIO driver '{inAsio.driverName}' CLSID not found in registry.";
                return null;
            }
            var (inChs, outChs, inDesc, outDesc, prefBuf) = ResolveAsioChannels(drv, chain, inAsio.chOffset, outAsio.chOffset);
            return new AsioHostPipeline(chain, drv.Clsid, inChs, outChs, inDesc, outDesc, prefBuf);
        }

        // 2. Direct Cross-Driver ASIO A -> ASIO B Bridge
        if (inAsio.isAsio && outAsio.isAsio)
        {
            var inDrv = snap?.LegacyApis?.AsioDrivers?.FirstOrDefault(a => string.Equals(a.Name, inAsio.driverName, StringComparison.OrdinalIgnoreCase));
            var outDrv = snap?.LegacyApis?.AsioDrivers?.FirstOrDefault(a => string.Equals(a.Name, outAsio.driverName, StringComparison.OrdinalIgnoreCase));
            if (inDrv == null || string.IsNullOrWhiteSpace(inDrv.Clsid)) { error = $"Input ASIO driver '{inAsio.driverName}' not found."; return null; }
            if (outDrv == null || string.IsNullOrWhiteSpace(outDrv.Clsid)) { error = $"Output ASIO driver '{outAsio.driverName}' not found."; return null; }
            var (inChs, _, inDesc, _, prefBuf) = ResolveAsioChannels(inDrv, chain, inAsio.chOffset, null);
            var (_, outChs, _, outDesc, _) = ResolveAsioChannels(outDrv, chain, null, outAsio.chOffset);
            int ch = Math.Clamp(Math.Max(inChs.Length, outChs.Length), 1, 8);
            return new CrossBridgePipeline(chain, CrossBridgePipeline.BridgeMode.AsioToAsio, ch, inDesc, outDesc,
                inAsioClsid: inDrv.Clsid, inAsioChs: inChs, outAsioClsid: outDrv.Clsid, outAsioChs: outChs, prefBuf: prefBuf);
        }

        // 3. Direct Cross-Driver WASAPI -> ASIO Output Bridge
        if (!inAsio.isAsio && outAsio.isAsio)
        {
            var (inOk, inEpId, inName, inIsLoopback, inErr) = ResolveInputEndpoint(rootInputId);
            if (!inOk) { error = inErr; return null; }
            var outDrv = snap?.LegacyApis?.AsioDrivers?.FirstOrDefault(a => string.Equals(a.Name, outAsio.driverName, StringComparison.OrdinalIgnoreCase));
            if (outDrv == null || string.IsNullOrWhiteSpace(outDrv.Clsid)) { error = $"Output ASIO driver '{outAsio.driverName}' not found."; return null; }
            var (_, outChs, _, outDesc, prefBuf) = ResolveAsioChannels(outDrv, chain, null, outAsio.chOffset);
            int ch = Math.Clamp(Math.Max(chain[0].InputChannels > 0 ? chain[0].InputChannels : 2, outChs.Length), 1, 8);
            return new CrossBridgePipeline(chain, CrossBridgePipeline.BridgeMode.WasapiToAsio, ch, inName, outDesc,
                inEpId: inEpId, inIsLoopback: inIsLoopback, outAsioClsid: outDrv.Clsid, outAsioChs: outChs, prefBuf: prefBuf);
        }

        // 4. Direct Cross-Driver ASIO Input -> WASAPI Render Bridge
        if (inAsio.isAsio && !outAsio.isAsio)
        {
            var inDrv = snap?.LegacyApis?.AsioDrivers?.FirstOrDefault(a => string.Equals(a.Name, inAsio.driverName, StringComparison.OrdinalIgnoreCase));
            if (inDrv == null || string.IsNullOrWhiteSpace(inDrv.Clsid)) { error = $"Input ASIO driver '{inAsio.driverName}' not found."; return null; }
            var (outOk, outEpId, outName, outErr) = ResolveOutputEndpoint(finalOutputId);
            if (!outOk) { error = outErr; return null; }
            var (inChs, _, inDesc, _, prefBuf) = ResolveAsioChannels(inDrv, chain, inAsio.chOffset, null);
            int ch = Math.Clamp(Math.Max(inChs.Length, chain[^1].OutputChannels > 0 ? chain[^1].OutputChannels : 2), 1, 8);
            return new CrossBridgePipeline(chain, CrossBridgePipeline.BridgeMode.AsioToWasapi, ch, inDesc, outName,
                outEpId: outEpId, inAsioClsid: inDrv.Clsid, inAsioChs: inChs, prefBuf: prefBuf);
        }

        // 5. Standard WASAPI -> Plugins -> WASAPI pipeline
        {
            var (inOk, inEpId, inName, inIsLoopback, inErr) = ResolveInputEndpoint(rootInputId);
            if (!inOk) { error = inErr; return null; }
            var (outOk, outEpId, outName, outErr) = ResolveOutputEndpoint(finalOutputId);
            if (!outOk) { error = outErr; return null; }
            if (inIsLoopback && string.Equals(inEpId, outEpId, StringComparison.OrdinalIgnoreCase))
            {
                error = "Feedback loop blocked: Input and Output cannot be the same Render endpoint when using WASAPI Loopback.";
                return null;
            }
            return new PluginPipeline(chain, inEpId, inName, inIsLoopback, outEpId, outName);
        }
    }

    private static (int[] inChs, int[] outChs, string inDesc, string outDesc, int prefBuf) ResolveAsioChannels(
        AsioDriverInfo drv, List<PluginNodeConfig> chain, int? parsedInOff, int? parsedOutOff)
    {
        int inCount = Math.Clamp(chain[0].InputChannels > 0 ? chain[0].InputChannels : 2, 1, 8);
        int outCount = Math.Clamp(chain[^1].OutputChannels > 0 ? chain[^1].OutputChannels : 2, 1, 8);
        int inOff = Math.Clamp(chain[0].InputChannelOffset, 0, 126);
        if (inOff == 0 && parsedInOff.HasValue) inOff = Math.Clamp(parsedInOff.Value, 0, 126);
        int outOff = Math.Clamp(chain[^1].OutputChannelOffset, 0, 126);
        if (outOff == 0 && parsedOutOff.HasValue) outOff = Math.Clamp(parsedOutOff.Value, 0, 126);

        int drvMaxIn = Math.Max(1, drv.InputChannelNames.Count > 0 ? drv.InputChannelNames.Count : Math.Max(2, drv.InputChannels));
        int drvMaxOut = Math.Max(1, drv.OutputChannelNames.Count > 0 ? drv.OutputChannelNames.Count : Math.Max(2, drv.OutputChannels));
        int[] inChs = BuildEffectiveChannelMap(chain[0].InputChannelMap, inCount, inOff, drvMaxIn);
        int[] outChs = BuildEffectiveChannelMap(chain[^1].OutputChannelMap, outCount, outOff, drvMaxOut);
        int prefBuf = chain[0].PreferredBufferFrames > 0 ? chain[0].PreferredBufferFrames : 0;

        string inChName = FormatAsioMapLabel(drv, true, inChs);
        string outChName = FormatAsioMapLabel(drv, false, outChs);
        return (inChs, outChs, $"ASIO {drv.Name} IN [{inChName}]", $"ASIO {drv.Name} OUT [{outChName}]", prefBuf);
    }

    private static (bool ok, List<PluginNodeConfig> chain, string rootInput, string finalOutput, string error) ResolveChain(string startId)
    {
        var allNodes = SettingsService.Current.PluginNodes;
        var byId = new Dictionary<string, PluginNodeConfig>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in allNodes)
            if (!string.IsNullOrWhiteSpace(n.Id)) byId[n.Id] = n;
        if (!byId.TryGetValue(startId, out var start))
            return (false, new(), "", "", "Plugin node not found.");

        // Walk backward to the head of the serial chain (with cycle detection)
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { start.Id };
        var head = start;
        while (true)
        {
            PluginNodeConfig? prev = null;
            if (head.InputSourceId.StartsWith("plugin:", StringComparison.OrdinalIgnoreCase))
            {
                string prevId = head.InputSourceId[7..];
                byId.TryGetValue(prevId, out prev);
            }
            else if (string.IsNullOrWhiteSpace(head.InputSourceId))
            {
                prev = allNodes.FirstOrDefault(n =>
                    string.Equals(n.OutputTargetId, $"plugin:{head.Id}", StringComparison.OrdinalIgnoreCase));
            }
            if (prev == null) break;
            if (!visited.Add(prev.Id))
                return (false, new(), "", "", $"Feedback cycle detected involving '{prev.Name}'. Break the loop before starting.");
            head = prev;
        }

        // Walk forward from head to collect ordered serial stages
        var chain = new List<PluginNodeConfig> { head };
        var fwdVisited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { head.Id };
        var tail = head;
        while (true)
        {
            PluginNodeConfig? next = null;
            if (tail.OutputTargetId.StartsWith("plugin:", StringComparison.OrdinalIgnoreCase))
            {
                string nextId = tail.OutputTargetId[7..];
                byId.TryGetValue(nextId, out next);
            }
            else if (string.IsNullOrWhiteSpace(tail.OutputTargetId))
            {
                next = allNodes.FirstOrDefault(n =>
                    string.Equals(n.InputSourceId, $"plugin:{tail.Id}", StringComparison.OrdinalIgnoreCase));
            }
            if (next == null) break;
            if (!fwdVisited.Add(next.Id))
                return (false, new(), "", "", $"Feedback cycle detected involving '{next.Name}'. Break the loop before starting.");
            chain.Add(next);
            tail = next;
        }

        return (true, chain, head.InputSourceId, tail.OutputTargetId, "");
    }

    public (bool ok, string message) StopPipeline(string pluginId)
    {
        lock (_ctlLock)
        {
            bool stopped = StopPipelineInternal(pluginId);
            return stopped
                ? (true, "Plugin audio engine stopped and state saved.")
                : (true, "Plugin audio engine was already stopped.");
        }
    }

    private bool StopPipelineInternal(string pluginId)
    {
        if (!_pipelines.TryRemove(pluginId, out var pipe))
            return false;

        // Remove all sibling stage keys sharing this serial chain pipeline
        var memberIds = pipe.NodeIds;
        foreach (var mid in memberIds)
        {
            _pipelines.TryRemove(mid, out _);
            var snap = pipe.GetStageSnapshot(mid);
            _lastStates[mid] = new PluginRuntimeState
            {
                IsRunning = false,
                Status = "STOPPED",
                HasEditor = snap.HasEditor,
                EffectName = snap.EffectName,
                VendorName = snap.VendorName,
                NumInputs = snap.NumInputs,
                NumOutputs = snap.NumOutputs,
                NumParams = snap.NumParams
            };
        }
        pipe.Dispose();
        return true;
    }

    public (bool ok, string message) StopAll()
    {
        lock (_ctlLock)
        {
            int count = _pipelines.Count;
            foreach (var id in _pipelines.Keys.ToList())
                StopPipelineInternal(id);
            return (true, count > 0 ? $"Stopped {count} live DSP pipeline(s)." : "No live DSP pipelines running.");
        }
    }

    public (bool ok, string message) StartAll()
    {
        var nodes = SettingsService.Current.PluginNodes
            .Where(n => n.Enabled)
            .ToList();
        if (nodes.Count == 0)
            return (false, "No startable VST2, VST3, or Built-in DSP plugin nodes configured.");

        int started = 0;
        var errors = new List<string>();
        foreach (var n in nodes)
        {
            if (_pipelines.ContainsKey(n.Id)) { started++; continue; }
            var (ok, msg) = StartPipeline(n.Id);
            if (ok) started++;
            else errors.Add($"{n.Name}: {msg}");
        }

        if (started > 0 && errors.Count == 0)
            return (true, $"Started {started} live DSP pipeline(s).");
        if (started > 0)
            return (true, $"Started {started} pipeline(s). Warnings: {string.Join(" | ", errors)}");
        return (false, string.Join(" | ", errors));
    }

    public void NotifyNodeUpdated(PluginNodeConfig updated)
    {
        if (_pipelines.TryGetValue(updated.Id, out var pipe))
        {
            pipe.UpdateStageParams(updated);
        }
    }

    public (bool ok, string message) OpenPluginEditor(string pluginId)
    {
        // Auto-start pipeline if not already running so tweaks in GUI are heard immediately!
        if (!_pipelines.TryGetValue(pluginId, out var pipe))
        {
            var node = SettingsService.Current.PluginNodes.FirstOrDefault(n => n.Id == pluginId);
            if (node == null) return (false, "Plugin node not found.");
            if (!node.Kind.Equals("VST2", StringComparison.OrdinalIgnoreCase) &&
                !node.Kind.Equals("VST3", StringComparison.OrdinalIgnoreCase))
                return (false, "Native GUI editor is only available for VST2 (.dll) and VST3 (.vst3) plugins.");

            var startRes = StartPipeline(pluginId);
            if (!startRes.ok)
                return (false, $"Start the engine first (needs valid Input & Output Render endpoints). {startRes.message}");

            if (!_pipelines.TryGetValue(pluginId, out pipe))
                return (false, "Engine failed to initialize.");
        }

        return pipe.OpenStageEditor(pluginId);
    }

    private (bool ok, string epId, string name, bool isLoopback, string error) ResolveInputEndpoint(string rawId)
    {
        if (string.IsNullOrWhiteSpace(rawId))
            return (false, "", "", false, "No Input source wired. Connect a WASAPI, MME, DirectSound, KS, or ASIO Virtual source to the plugin's Input port.");

        if (rawId.StartsWith("ep:", StringComparison.OrdinalIgnoreCase))
        {
            string epId = rawId[3..];
            bool isRender = epId.StartsWith("{0.0.0", StringComparison.OrdinalIgnoreCase);
            return (true, epId, GetEndpointFriendlyName(epId), isRender, "");
        }

        if (rawId.StartsWith("ks:", StringComparison.OrdinalIgnoreCase))
        {
            string epId = rawId[3..];
            bool isRender = epId.StartsWith("{0.0.0", StringComparison.OrdinalIgnoreCase);
            return (true, epId, $"KS → {GetEndpointFriendlyName(epId)}", isRender, "");
        }

        var snapNow = GetSnapshotSafe();

        if (rawId.StartsWith("mme:out:", StringComparison.OrdinalIgnoreCase) && int.TryParse(rawId[8..], out int mOutId))
        {
            var m = snapNow?.LegacyApis?.WaveOutDevices?.FirstOrDefault(w => w.DeviceId == mOutId);
            if (m != null && !string.IsNullOrEmpty(m.MappedEndpointId))
                return (true, m.MappedEndpointId, $"MME waveOut[{mOutId}] → {GetEndpointFriendlyName(m.MappedEndpointId)}", true, "");
            return (false, "", "", false, $"MME waveOut[{mOutId}] is not mapped to an active Windows endpoint.");
        }

        if (rawId.StartsWith("mme:in:", StringComparison.OrdinalIgnoreCase) && int.TryParse(rawId[7..], out int mInId))
        {
            var m = snapNow?.LegacyApis?.WaveInDevices?.FirstOrDefault(w => w.DeviceId == mInId);
            if (m != null && !string.IsNullOrEmpty(m.MappedEndpointId))
                return (true, m.MappedEndpointId, $"MME waveIn[{mInId}] → {GetEndpointFriendlyName(m.MappedEndpointId)}", false, "");
            return (false, "", "", false, $"MME waveIn[{mInId}] is not mapped to an active Windows endpoint.");
        }

        if (rawId.StartsWith("ds:out:", StringComparison.OrdinalIgnoreCase))
        {
            string guid = rawId[7..];
            var d = snapNow?.LegacyApis?.DirectSoundRender?.FirstOrDefault(x => string.Equals(x.Guid, guid, StringComparison.OrdinalIgnoreCase));
            if (d != null && !string.IsNullOrEmpty(d.MappedEndpointId))
                return (true, d.MappedEndpointId, $"DSound → {GetEndpointFriendlyName(d.MappedEndpointId)}", true, "");
            return (false, "", "", false, $"DirectSound Render '{guid}' is not mapped to an active Windows endpoint.");
        }

        if (rawId.StartsWith("ds:in:", StringComparison.OrdinalIgnoreCase))
        {
            string guid = rawId[6..];
            var d = snapNow?.LegacyApis?.DirectSoundCapture?.FirstOrDefault(x => string.Equals(x.Guid, guid, StringComparison.OrdinalIgnoreCase));
            if (d != null && !string.IsNullOrEmpty(d.MappedEndpointId))
                return (true, d.MappedEndpointId, $"DSound → {GetEndpointFriendlyName(d.MappedEndpointId)}", false, "");
            return (false, "", "", false, $"DirectSound Capture '{guid}' is not mapped to an active Windows endpoint.");
        }

        if (rawId.StartsWith("asio:", StringComparison.OrdinalIgnoreCase))
        {
            string rest = rawId[5..];
            // Support channel-scoped IDs: asio:<name>:in:<ch> or asio:<name>:out:<ch>
            bool wantIn = false;
            string name = rest;
            int inIdx = rest.LastIndexOf(":in:", StringComparison.OrdinalIgnoreCase);
            int outIdx = rest.LastIndexOf(":out:", StringComparison.OrdinalIgnoreCase);
            if (inIdx > 0) { name = rest[..inIdx]; wantIn = true; }
            else if (outIdx > 0) { name = rest[..outIdx]; }

            var a = snapNow?.LegacyApis?.AsioDrivers?.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (a != null)
            {
                if (wantIn && !string.IsNullOrEmpty(a.MappedCaptureEndpointId))
                    return (true, a.MappedCaptureEndpointId, $"ASIO {a.Name} In → {GetEndpointFriendlyName(a.MappedCaptureEndpointId)}", false, "");
                if (!wantIn && !string.IsNullOrEmpty(a.MappedEndpointId))
                    return (true, a.MappedEndpointId, $"ASIO {a.Name} Out → {GetEndpointFriendlyName(a.MappedEndpointId)}", true, "");
                if (!string.IsNullOrEmpty(a.MappedCaptureEndpointId))
                    return (true, a.MappedCaptureEndpointId, $"ASIO {a.Name} In → {GetEndpointFriendlyName(a.MappedCaptureEndpointId)}", false, "");
            }
            return (false, "", "", false, $"ASIO driver '{name}' does not expose a mapped Windows {(wantIn ? "Capture" : "endpoint")} (Insert buses require exclusive ASIO host mode).");
        }

        if (rawId.StartsWith("vm:", StringComparison.OrdinalIgnoreCase))
        {
            string[] parts = rawId.Split(':');
            string busId = parts.Length >= 3 ? parts[2] : rawId;
            if (int.TryParse(parts.Length >= 2 ? parts[1] : "", out int vmPid))
            {
                var bus = _latestSnapshot?.VirtualRouters?.FirstOrDefault(r => r.ProcessId == vmPid)?.Buses?.FirstOrDefault(b => string.Equals(b.BusId, busId, StringComparison.OrdinalIgnoreCase));
                if (bus != null && !string.IsNullOrEmpty(bus.TargetEndpointId))
                {
                    bool isRender = bus.TargetEndpointId.StartsWith("{0.0.0", StringComparison.OrdinalIgnoreCase);
                    return (true, bus.TargetEndpointId, $"VM Bus {busId} → {GetEndpointFriendlyName(bus.TargetEndpointId)}", isRender, "");
                }
            }
            return (false, "", "", false, $"Voicemeeter Bus '{busId}' has no direct Windows endpoint. Wire from its endpoint (e.g. 'Voicemeeter Out {busId}' or 'Voicemeeter Input').");
        }

        if (rawId.StartsWith("plugin:", StringComparison.OrdinalIgnoreCase))
            return (false, "", "", false, "Chain head must connect to a Windows Render (loopback), Capture, MME, DSound, KS, or mapped ASIO source.");

        return (false, "", "", false, $"Unsupported Input source '{rawId}'. Connect a WASAPI, MME, DirectSound, KS, or mapped ASIO node.");
    }

    private (bool ok, string epId, string name, string error) ResolveOutputEndpoint(string rawId)
    {
        if (string.IsNullOrWhiteSpace(rawId))
            return (false, "", "", "No Output target wired. Connect a Render endpoint via WASAPI, MME waveOut, DirectSound Render, KS, or mapped ASIO.");

        if (rawId.StartsWith("ep:", StringComparison.OrdinalIgnoreCase))
        {
            string epId = rawId[3..];
            string friendly = GetEndpointFriendlyName(epId);
            if (!epId.StartsWith("{0.0.0", StringComparison.OrdinalIgnoreCase))
                return (false, "", friendly, $"'{friendly}' is a Capture (recording) endpoint. Windows audio can only render into a Render (playback) endpoint (e.g. CABLE Input, Voicemeeter In 1, or Headphones).");
            return (true, epId, friendly, "");
        }

        if (rawId.StartsWith("ks:", StringComparison.OrdinalIgnoreCase))
        {
            string epId = rawId[3..];
            string friendly = GetEndpointFriendlyName(epId);
            if (!epId.StartsWith("{0.0.0", StringComparison.OrdinalIgnoreCase))
                return (false, "", friendly, $"KS '{friendly}' is a Capture device — choose a Render KS/Endpoint target for Output.");
            return (true, epId, $"KS → {friendly}", "");
        }

        var snapOut = GetSnapshotSafe();

        if (rawId.StartsWith("mme:out:", StringComparison.OrdinalIgnoreCase) && int.TryParse(rawId[8..], out int mOutId))
        {
            var m = snapOut?.LegacyApis?.WaveOutDevices?.FirstOrDefault(w => w.DeviceId == mOutId);
            if (m != null && !string.IsNullOrEmpty(m.MappedEndpointId) && m.MappedEndpointId.StartsWith("{0.0.0", StringComparison.OrdinalIgnoreCase))
                return (true, m.MappedEndpointId, $"MME waveOut[{mOutId}] → {GetEndpointFriendlyName(m.MappedEndpointId)}", "");
            return (false, "", "", $"MME waveOut[{mOutId}] is not mapped to an active Render endpoint.");
        }

        if (rawId.StartsWith("ds:out:", StringComparison.OrdinalIgnoreCase))
        {
            string guid = rawId[7..];
            var d = snapOut?.LegacyApis?.DirectSoundRender?.FirstOrDefault(x => string.Equals(x.Guid, guid, StringComparison.OrdinalIgnoreCase));
            if (d != null && !string.IsNullOrEmpty(d.MappedEndpointId) && d.MappedEndpointId.StartsWith("{0.0.0", StringComparison.OrdinalIgnoreCase))
                return (true, d.MappedEndpointId, $"DSound → {GetEndpointFriendlyName(d.MappedEndpointId)}", "");
            return (false, "", "", $"DirectSound Render '{guid}' is not mapped to an active Render endpoint.");
        }

        if (rawId.StartsWith("asio:", StringComparison.OrdinalIgnoreCase))
        {
            string rest = rawId[5..];
            int outIdx = rest.LastIndexOf(":out:", StringComparison.OrdinalIgnoreCase);
            int inIdx = rest.LastIndexOf(":in:", StringComparison.OrdinalIgnoreCase);
            if (inIdx > 0)
                return (false, "", "", $"ASIO Input channels ({rest[..inIdx]}) are Capture buses — route Plugin Output to an ASIO Output channel (Render strip) instead.");
            string name = outIdx > 0 ? rest[..outIdx] : rest;
            var a = snapOut?.LegacyApis?.AsioDrivers?.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (a != null && !string.IsNullOrEmpty(a.MappedEndpointId) && a.MappedEndpointId.StartsWith("{0.0.0", StringComparison.OrdinalIgnoreCase))
                return (true, a.MappedEndpointId, $"ASIO {a.Name} Out → {GetEndpointFriendlyName(a.MappedEndpointId)}", "");
            return (false, "", "", $"ASIO driver '{name}' does not expose a mapped Render endpoint.");
        }

        if (rawId.StartsWith("vm:", StringComparison.OrdinalIgnoreCase))
        {
            string[] parts = rawId.Split(':');
            string busId = parts.Length >= 3 ? parts[2] : rawId;
            if (int.TryParse(parts.Length >= 2 ? parts[1] : "", out int vmPid))
            {
                var bus = _latestSnapshot?.VirtualRouters?.FirstOrDefault(r => r.ProcessId == vmPid)?.Buses?.FirstOrDefault(b => string.Equals(b.BusId, busId, StringComparison.OrdinalIgnoreCase));
                if (bus != null && !string.IsNullOrEmpty(bus.TargetEndpointId) && bus.TargetEndpointId.StartsWith("{0.0.0", StringComparison.OrdinalIgnoreCase))
                    return (true, bus.TargetEndpointId, $"VM Bus {busId} → {GetEndpointFriendlyName(bus.TargetEndpointId)}", "");
            }
            if (busId.StartsWith("B", StringComparison.OrdinalIgnoreCase))
                return (false, "", "", $"Voicemeeter Bus '{busId}' is a virtual Capture output — route Output to a Render endpoint (e.g. 'CABLE Input' or 'Voicemeeter In 1').");
            return (false, "", "", $"Voicemeeter Bus '{busId}' is an internal DSP bus — route Output to its Render endpoint instead.");
        }

        if (rawId.StartsWith("mme:in:", StringComparison.OrdinalIgnoreCase) || rawId.StartsWith("ds:in:", StringComparison.OrdinalIgnoreCase))
            return (false, "", "", "Capture (recording) devices cannot be used as a Plugin Output target. Choose a Render device.");

        if (rawId.StartsWith("plugin:", StringComparison.OrdinalIgnoreCase))
            return (false, "", "", "Chain tail must connect to a Render endpoint (WASAPI, MME waveOut, DirectSound Render, KS, or mapped ASIO).");

        return (false, "", "", $"Unsupported Output target '{rawId}'. Connect a Render endpoint via WASAPI, MME, DirectSound, KS, or mapped ASIO.");
    }

    private static string GetEndpointFriendlyName(string epId)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? dev = null;
        IPropertyStore? store = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            int hr = enumerator.GetDevice(epId, out dev);
            if (hr == 0 && dev != null)
            {
                hr = dev.OpenPropertyStore(0 /* STGM_READ */, out store);
                if (hr == 0 && store != null)
                {
                    var pkey = new PropertyKey(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14); // PKEY_Device_FriendlyName
                    if (store.GetValue(ref pkey, out var pv) == 0)
                    {
                        using (pv)
                        {
                            if (pv.vt == 31 /* VT_LPWSTR */ && pv.ptr1 != IntPtr.Zero)
                            {
                                string? name = Marshal.PtrToStringUni(pv.ptr1);
                                if (!string.IsNullOrWhiteSpace(name)) return name;
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex) { AppLog.Trace("VstEngine.GetEndpointName", ex); }
        finally
        {
            if (store != null) Marshal.ReleaseComObject(store);
            if (dev != null) Marshal.ReleaseComObject(dev);
            if (enumerator != null) Marshal.ReleaseComObject(enumerator);
        }
        return epId.Length > 24 ? epId[..24] + "..." : epId;
    }

    public void Dispose()
    {
        StopAll();
    }

    // -------------------------------------------------------------------------
    // Per-chain isolated real-time WASAPI + serial multi-plugin DSP pipeline
    // -------------------------------------------------------------------------
    private sealed class DspStage : IDisposable
    {
        public string NodeId;
        public string NodeName;
        public string Kind;
        public string PluginPath;
        public string ProcessorType;
        public string InitialChunk;

        public volatile bool Bypassed;
        public float GainLin = 1f;
        public float WetDry = 1f;
        public float ThresholdDb = -12f;
        public float Ratio = 4f;

        public float InPeak;
        public float OutPeak;
        public double SmoothedIn;
        public double SmoothedOut;

        public Vst2Host? Vst2;
        public Vst3Host? Vst3;

        public volatile float InputTrimLin = 1f;
        public volatile float Pan;
        public volatile bool SwapInputLR;
        public volatile bool SwapOutputLR;
        public volatile bool MonoSumInput;
        public volatile bool InvertPhaseL;
        public volatile bool InvertPhaseR;
        public volatile bool DcBlockEnabled;
        public volatile float StereoWidth = 1f;
        public volatile bool SoftClipEnabled = true;
        public volatile float ClipCeilingLin = 1f;
        public int PreferredBufferFrames;

        // 1-pole DC blocker state (~10 Hz high-pass)
        public float DcInL, DcOutL, DcInR, DcOutR;

        public float EnvFollower;
        public int EqCachedSr;
        public double Lb0, Lb1, Lb2, La1, La2;
        public double Hb0, Hb1, Hb2, Ha1, Ha2;
        public double EqLowX1, EqLowX2, EqLowY1, EqLowY2;
        public double EqLowRx1, EqLowRx2, EqLowRy1, EqLowRy2;
        public double EqHighX1, EqHighX2, EqHighY1, EqHighY2;
        public double EqHighRx1, EqHighRx2, EqHighRy1, EqHighRy2;

        public DspStage(PluginNodeConfig cfg)
        {
            NodeId = cfg.Id;
            NodeName = cfg.Name;
            Kind = cfg.Kind;
            PluginPath = cfg.PluginPath;
            ProcessorType = cfg.ProcessorType;
            InitialChunk = cfg.ChunkBase64;
            UpdateParams(cfg);
        }

        public void UpdateParams(PluginNodeConfig cfg)
        {
            Bypassed = cfg.Bypassed || !cfg.Enabled;
            GainLin = MathF.Pow(10f, Math.Clamp(cfg.GainDb, -60f, 24f) / 20f);
            InputTrimLin = MathF.Pow(10f, Math.Clamp(cfg.InputTrimDb, -24f, 24f) / 20f);
            Pan = Math.Clamp(cfg.Pan, -1f, 1f);
            WetDry = Math.Clamp(cfg.WetDry, 0f, 1f);
            ThresholdDb = Math.Clamp(cfg.ThresholdDb, -60f, 0f);
            Ratio = Math.Clamp(cfg.Ratio, 1f, 20f);
            SwapInputLR = cfg.SwapInputLR;
            SwapOutputLR = cfg.SwapOutputLR;
            MonoSumInput = cfg.MonoSumInput;
            InvertPhaseL = cfg.InvertPhaseL;
            InvertPhaseR = cfg.InvertPhaseR;
            DcBlockEnabled = cfg.DcBlockEnabled;
            StereoWidth = Math.Clamp(cfg.StereoWidth >= 0f ? cfg.StereoWidth : 1f, 0f, 2f);
            SoftClipEnabled = cfg.SoftClipEnabled;
            ClipCeilingLin = MathF.Pow(10f, Math.Clamp(cfg.ClipCeilingDb, -12f, 0f) / 20f);
            PreferredBufferFrames = cfg.PreferredBufferFrames > 0 ? Math.Clamp(cfg.PreferredBufferFrames, 32, 4096) : 0;
        }

        public void SaveChunk()
        {
            try
            {
                string? state = Vst2 != null ? Vst2.GetStateBase64() : (Vst3 != null ? Vst3.GetStateBase64() : null);
                if (!string.IsNullOrEmpty(state))
                {
                    SettingsService.Update(s =>
                    {
                        var n = s.PluginNodes.FirstOrDefault(x => x.Id == NodeId);
                        if (n != null) n.ChunkBase64 = state;
                    });
                }
            }
            catch (Exception ex) { AppLog.Trace("DspStage.SaveChunk", ex); }
        }

        public void Dispose()
        {
            Vst2?.Dispose();
            Vst2 = null;
            Vst3?.Dispose();
            Vst3 = null;
        }
    }

    private static (bool isAsio, string driverName, bool isIn, int? chOffset) ParseAsioRef(string rawId)
    {
        if (string.IsNullOrWhiteSpace(rawId) || !rawId.StartsWith("asio:", StringComparison.OrdinalIgnoreCase))
            return (false, "", false, null);
        string rest = rawId[5..];
        if (rest.EndsWith("::IN", StringComparison.OrdinalIgnoreCase))
            return (true, rest[..^4], true, 0);
        if (rest.EndsWith("::OUT", StringComparison.OrdinalIgnoreCase))
            return (true, rest[..^5], false, 0);
        int inIdx = rest.LastIndexOf(":in:", StringComparison.OrdinalIgnoreCase);
        if (inIdx > 0 && int.TryParse(rest[(inIdx + 4)..], out int inCh))
            return (true, rest[..inIdx], true, inCh);
        int outIdx = rest.LastIndexOf(":out:", StringComparison.OrdinalIgnoreCase);
        if (outIdx > 0 && int.TryParse(rest[(outIdx + 5)..], out int outCh))
            return (true, rest[..outIdx], false, outCh);
        return (true, rest, false, null);
    }

    private static int[] BuildEffectiveChannelMap(List<int>? map, int count, int fallbackOffset, int maxAvail)
    {
        int n = Math.Clamp(count, 1, 8);
        int cap = Math.Max(1, maxAvail);
        var res = new int[n];
        for (int i = 0; i < n; i++)
        {
            int raw = (map != null && i < map.Count && map[i] >= 0) ? map[i] : (fallbackOffset + i);
            res[i] = Math.Clamp(raw, 0, cap - 1);
        }
        return res;
    }

    private static string FormatAsioMapLabel(AsioDriverInfo drv, bool isIn, int[] chs)
    {
        var list = isIn ? drv.InputChannelNames : drv.OutputChannelNames;
        if (chs.Length == 0) return "None";
        if (chs.Length <= 2)
        {
            return string.Join(" / ", chs.Select(c =>
                c >= 0 && c < list.Count ? $"#{c + 1} {list[c]}" : $"Ch {c + 1}"));
        }
        return $"{chs.Length}ch ({string.Join(",", chs.Select(c => $"#{c + 1}"))})";
    }

    private static string GetAsioChannelLabel(AsioDriverInfo drv, bool isIn, int chIdx)
    {
        var list = isIn ? drv.InputChannelNames : drv.OutputChannelNames;
        if (chIdx >= 0 && chIdx < list.Count)
        {
            string n1 = list[chIdx];
            string n2 = (chIdx + 1 < list.Count) ? $" / {list[chIdx + 1]}" : "";
            return $"#{chIdx + 1}{((chIdx + 1 < list.Count) ? $"-{chIdx + 2}" : "")} {n1}{n2}";
        }
        return $"Ch {chIdx + 1}-{chIdx + 2}";
    }

    private interface IPluginPipeline : IDisposable
    {
        IReadOnlyList<string> NodeIds { get; }
        bool IsRunning { get; }
        (bool ok, string error) Start();
        void UpdateStageParams(PluginNodeConfig cfg);
        (bool ok, string message) OpenStageEditor(string nodeId);
        PluginRuntimeState GetStageSnapshot(string nodeId);
    }

    /// <summary>
    /// Native exclusive IASIO Send/Return pipeline powered by AsioHostEngine (zero Windows mixer!).
    /// Handles Voicemeeter Insert Virtual ASIO (22ch), Potato Insert Virtual ASIO (34ch),
    /// Virtual/AUX/VAIO3 ASIO, and real x64 hardware ASIO drivers directly via bufferSwitch.
    /// </summary>
    private sealed class AsioHostPipeline : IPluginPipeline
    {
        private readonly DspStage[] _stages;
        private readonly string _clsid;
        private readonly int[] _inChs;
        private readonly int[] _outChs;
        private readonly int _prefBuf;
        private readonly string _inName, _outName;
        private AsioHostEngine? _asio;
        private float[][] _workBufs = Array.Empty<float[]>();
        private float[][] _procBufs = Array.Empty<float[]>();
        private GCHandle[] _workHandles = Array.Empty<GCHandle>();
        private GCHandle[] _procHandles = Array.Empty<GCHandle>();
        private IntPtr[] _workPtrs = Array.Empty<IntPtr>();
        private IntPtr[] _procPtrs = Array.Empty<IntPtr>();
        private int _multiCh = 2;
        private volatile bool _isRunning;
        private string _lastError = "";

        public IReadOnlyList<string> NodeIds => _stages.Select(s => s.NodeId).ToList();
        public bool IsRunning => _isRunning && (_asio?.IsRunning ?? false);
        public int SampleRate => _asio?.SampleRate ?? 44100;
        public int BufferFrames => _asio?.BufferFrames ?? 512;

        public AsioHostPipeline(List<PluginNodeConfig> chain, string clsid, int[] inChs, int[] outChs, string inName, string outName, int prefBuf = 0)
        {
            _stages = chain.Select(c => new DspStage(c)).ToArray();
            _clsid = clsid;
            _inChs = inChs.Length > 0 ? inChs : new[] { 0, 1 };
            _outChs = outChs.Length > 0 ? outChs : new[] { 0, 1 };
            _inName = inName;
            _outName = outName;
            _prefBuf = prefBuf;
        }

        public (bool ok, string error) Start()
        {
            _asio = new AsioHostEngine(_clsid, _inChs, _outChs, ProcessAsioMultiBlock, _prefBuf);
            var (_, probedSr, probedBuf, probeErr) = _asio.ProbeInfoOnly();
            int sr = probedSr >= 8000 ? probedSr : 44100;
            int buf = _prefBuf >= 64 ? _prefBuf : (probedBuf >= 32 ? probedBuf : 512);
            if (!string.IsNullOrEmpty(probeErr))
            {
                _lastError = probeErr;
                return (false, probeErr);
            }

            _multiCh = Math.Clamp(Math.Max(_inChs.Length, _outChs.Length), 1, 8);
            int bufAlloc = Math.Max(buf, 4096);
            _workBufs = new float[_multiCh][];
            _procBufs = new float[_multiCh][];
            _workHandles = new GCHandle[_multiCh];
            _procHandles = new GCHandle[_multiCh];
            _workPtrs = new IntPtr[_multiCh];
            _procPtrs = new IntPtr[_multiCh];
            for (int c = 0; c < _multiCh; c++)
            {
                _workBufs[c] = new float[bufAlloc];
                _procBufs[c] = new float[bufAlloc];
                _workHandles[c] = GCHandle.Alloc(_workBufs[c], GCHandleType.Pinned);
                _procHandles[c] = GCHandle.Alloc(_procBufs[c], GCHandleType.Pinned);
                _workPtrs[c] = _workHandles[c].AddrOfPinnedObject();
                _procPtrs[c] = _procHandles[c].AddrOfPinnedObject();
            }

            foreach (var st in _stages)
            {
                if (st.Kind.Equals("VST2", StringComparison.OrdinalIgnoreCase))
                {
                    st.Vst2 = new Vst2Host(st.PluginPath);
                    if (!st.Vst2.Load(sr, buf, out string loadErr))
                    {
                        DisposeStages();
                        return (false, $"{st.NodeName}: {loadErr}");
                    }
                    if (!string.IsNullOrWhiteSpace(st.InitialChunk))
                        st.Vst2.SetStateBase64(st.InitialChunk);
                }
                else if (st.Kind.Equals("VST3", StringComparison.OrdinalIgnoreCase))
                {
                    st.Vst3 = new Vst3Host(st.PluginPath);
                    if (!st.Vst3.Load(sr, buf, out string loadErr))
                    {
                        DisposeStages();
                        return (false, $"{st.NodeName}: {loadErr}");
                    }
                    if (!string.IsNullOrWhiteSpace(st.InitialChunk))
                        st.Vst3.SetStateBase64(st.InitialChunk);
                }
            }

            bool needRestart = false;
            void TriggerRestart()
            {
                if (needRestart) return;
                needRestart = true;
                string firstId = _stages[0].NodeId;
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { Thread.Sleep(150); Instance.StartPipeline(firstId); } catch (Exception ex) { AppLog.Trace("AsioPipe.Restart", ex); }
                });
            }
            _asio.SampleRateChanged += _ => TriggerRestart();
            _asio.ResetRequested += TriggerRestart;

            var (ok, err) = _asio.Start();
            if (!ok)
            {
                _lastError = err;
                DisposeStages();
                return (false, err);
            }
            _isRunning = true;
            return (true, "");
        }

        private void ProcessAsioMultiBlock(float[][] ins, float[][] outs, int frames)
        {
            if (frames <= 0 || _workBufs.Length == 0 || frames > _workBufs[0].Length || ins.Length == 0 || outs.Length == 0)
                return;

            // Load ALL active channels (1..8ch) into planar work buffers for true multi-channel VST2/VST3 & Built-in DSP
            for (int c = 0; c < _multiCh; c++)
            {
                if (c < ins.Length && ins[c] != null) Array.Copy(ins[c], _workBufs[c], frames);
                else if (c == 1 && ins.Length == 1) Array.Copy(ins[0], _workBufs[1], frames);
                else Array.Clear(_workBufs[c], 0, frames);
            }

            for (int si = 0; si < _stages.Length; si++)
            {
                ProcessStageMulti(_stages[si], _workBufs, _multiCh, _procBufs, _multiCh, frames, SampleRate, si == _stages.Length - 1, _workPtrs, _procPtrs);
            }

            for (int c = 0; c < outs.Length; c++)
            {
                if (c < _multiCh) Array.Copy(_workBufs[c], outs[c], frames);
                else if (c < ins.Length) Array.Copy(ins[c], outs[c], frames);
                else Array.Clear(outs[c], 0, frames);
            }
        }

        public void UpdateStageParams(PluginNodeConfig cfg)
        {
            var st = _stages.FirstOrDefault(s => string.Equals(s.NodeId, cfg.Id, StringComparison.OrdinalIgnoreCase));
            st?.UpdateParams(cfg);
        }

        public (bool ok, string message) OpenStageEditor(string nodeId)
        {
            var st = _stages.FirstOrDefault(s => string.Equals(s.NodeId, nodeId, StringComparison.OrdinalIgnoreCase));
            if (st == null) return (false, "Plugin stage not found in running ASIO chain.");
            if (st.Vst2 != null)
            {
                return st.Vst2.OpenEditor(st.NodeName, state =>
                {
                    if (string.IsNullOrEmpty(state)) return;
                    SettingsService.Update(s =>
                    {
                        var n = s.PluginNodes.FirstOrDefault(x => x.Id == st.NodeId);
                        if (n != null) n.ChunkBase64 = state;
                    });
                });
            }
            if (st.Vst3 != null)
                return st.Vst3.OpenEditor(st.NodeName);
            return (false, "No VST2/VST3 plugin host loaded for this stage.");
        }

        public PluginRuntimeState GetStageSnapshot(string nodeId)
        {
            var st = _stages.FirstOrDefault(s => string.Equals(s.NodeId, nodeId, StringComparison.OrdinalIgnoreCase)) ?? _stages[0];
            bool live = IsRunning;
            double extraPlugMs = _stages.Sum(s =>
                ((s.Vst2?.InitialDelaySamples ?? 0) + (s.Vst3?.InitialDelaySamples ?? 0)) * 1000.0 / Math.Max(8000, _asio?.SampleRate ?? 48000));
            return new PluginRuntimeState
            {
                IsRunning = live,
                Status = !live
                    ? (string.IsNullOrEmpty(_lastError) ? "STOPPED" : "ERROR")
                    : (st.Bypassed ? "BYPASSED" : "RUNNING"),
                Error = _lastError,
                InputPeak = Volatile.Read(ref st.InPeak),
                OutputPeak = Volatile.Read(ref st.OutPeak),
                SampleRate = _asio?.SampleRate ?? 44100,
                BufferFrames = _asio?.BufferFrames ?? 512,
                LatencyMs = Math.Round((_asio?.LatencyMs ?? 0) + extraPlugMs, 1),
                CpuPct = Math.Round(_asio?.CpuPct ?? 0, 2),
                Xruns = 0,
                HasEditor = (st.Vst2?.HasEditor ?? false) || (st.Vst3?.HasEditor ?? false),
                NumInputs = st.Vst2?.NumInputs ?? st.Vst3?.NumInputs ?? 2,
                NumOutputs = st.Vst2?.NumOutputs ?? st.Vst3?.NumOutputs ?? 2,
                NumParams = st.Vst2?.NumParams ?? 0,
                EffectName = st.Vst2?.EffectName ?? st.Vst3?.EffectName ?? st.ProcessorType,
                VendorName = st.Vst2?.VendorName ?? st.Vst3?.VendorName ?? "AudioRouteMap DSP",
                ResolvedInputName = _inName,
                ResolvedOutputName = _outName
            };
        }

        private void DisposeStages()
        {
            foreach (var st in _stages)
            {
                st.Vst2?.StopProcessing();
                st.Vst3?.StopProcessing();
                if (st.Vst2 != null || st.Vst3 != null)
                {
                    try { st.Vst2?.CloseEditorFromAnyThread(); st.SaveChunk(); } catch (Exception ex) { AppLog.Trace("AsioPipe.SaveChunk", ex); }
                }
                st.Dispose();
            }
        }

        public void Dispose()
        {
            _isRunning = false;
            _asio?.Dispose();
            _asio = null;
            DisposeStages();
            foreach (var h in _workHandles) if (h.IsAllocated) h.Free();
            foreach (var h in _procHandles) if (h.IsAllocated) h.Free();
            _workHandles = Array.Empty<GCHandle>();
            _procHandles = Array.Empty<GCHandle>();
            _workPtrs = Array.Empty<IntPtr>();
            _procPtrs = Array.Empty<IntPtr>();
        }
    }

    private sealed class PluginPipeline : IPluginPipeline
    {
        private readonly DspStage[] _stages;
        private readonly string _chainName;
        private readonly string _inEpId;
        private readonly string _inName;
        private readonly bool _inIsLoopback;
        private readonly string _outEpId;
        private readonly string _outName;
        private readonly int _inChOffset;
        private readonly int _outChOffset;
        private readonly int _inChR;
        private readonly int _outChR;

        // Telemetry (atomically written on audio thread)
        private volatile bool _isRunning;
        private int _sampleRate = DefaultSampleRate;
        private int _bufferFrames = DefaultBlockFrames;
        private double _latencyMs;
        private double _cpuPct;
        private int _xruns;
        private string _lastError = "";

        private Thread? _thread;
        private readonly ManualResetEventSlim _stopEvent = new(false);
        private volatile bool _isDisposed;

        // Lock-free SPSC ring buffer (stereo planar float32)
        private readonly float[] _ringL = new float[RingCapacity];
        private readonly float[] _ringR = new float[RingCapacity];
        private int _writePos;
        private int _readPos;

        public IReadOnlyList<string> NodeIds => _stages.Select(s => s.NodeId).ToList();
        public bool IsRunning => _isRunning;

        private static int ProbeEndpointMixSampleRate(string epId)
        {
            IMMDeviceEnumerator? en = null;
            IMMDevice? dev = null;
            IAudioClient? ac = null;
            IntPtr pMix = IntPtr.Zero;
            try
            {
                en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                if (en.GetDevice(epId, out dev) != 0 || dev == null) return 0;
                var iid = typeof(IAudioClient).GUID;
                if (dev.Activate(ref iid, 23, IntPtr.Zero, out var obj) != 0) return 0;
                ac = (IAudioClient)obj;
                if (ac.GetMixFormat(out pMix) == 0 && pMix != IntPtr.Zero)
                    return Marshal.ReadInt32(pMix, 4);
            }
            catch (Exception ex) { AppLog.Trace("PluginPipe.ProbeSr", ex); }
            finally
            {
                if (pMix != IntPtr.Zero) Marshal.FreeCoTaskMem(pMix);
                if (ac != null) try { Marshal.ReleaseComObject(ac); } catch (Exception ex) { AppLog.Trace("PluginPipe.ProbeRelAc", ex); }
                if (dev != null) try { Marshal.ReleaseComObject(dev); } catch (Exception ex) { AppLog.Trace("PluginPipe.ProbeRelDev", ex); }
                if (en != null) try { Marshal.ReleaseComObject(en); } catch (Exception ex) { AppLog.Trace("PluginPipe.ProbeRelEn", ex); }
            }
            return 0;
        }

        public PluginPipeline(List<PluginNodeConfig> chain, string inEpId, string inName, bool inIsLoopback, string outEpId, string outName)
        {
            _stages = chain.Select(c => new DspStage(c)).ToArray();
            _chainName = string.Join(" → ", _stages.Select(s => s.NodeName));
            _inEpId = inEpId;
            _inName = inName;
            _inIsLoopback = inIsLoopback;
            _outEpId = outEpId;
            _outName = outName;
            _inChOffset = Math.Clamp(chain[0].InputChannelMap?.Count > 0 && chain[0].InputChannelMap[0] >= 0 ? chain[0].InputChannelMap[0] : chain[0].InputChannelOffset, 0, 30);
            _outChOffset = Math.Clamp(chain[^1].OutputChannelMap?.Count > 0 && chain[^1].OutputChannelMap[0] >= 0 ? chain[^1].OutputChannelMap[0] : chain[^1].OutputChannelOffset, 0, 30);
            if (_inChOffset == 0 && (chain[0].InputChannelMap?.Count ?? 0) == 0 && chain[0].InputSourceId.Contains(":in:", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(chain[0].InputSourceId.Split(':').Last(), out int parsedInCh))
                _inChOffset = Math.Clamp(parsedInCh, 0, 30);
            if (_outChOffset == 0 && (chain[^1].OutputChannelMap?.Count ?? 0) == 0 && chain[^1].OutputTargetId.Contains(":out:", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(chain[^1].OutputTargetId.Split(':').Last(), out int parsedOutCh))
                _outChOffset = Math.Clamp(parsedOutCh, 0, 30);
            _inChR = Math.Clamp(chain[0].InputChannelMap?.Count > 1 && chain[0].InputChannelMap[1] >= 0 ? chain[0].InputChannelMap[1] : _inChOffset + 1, 0, 31);
            _outChR = Math.Clamp(chain[^1].OutputChannelMap?.Count > 1 && chain[^1].OutputChannelMap[1] >= 0 ? chain[^1].OutputChannelMap[1] : _outChOffset + 1, 0, 31);
        }

        public void UpdateStageParams(PluginNodeConfig cfg)
        {
            var st = _stages.FirstOrDefault(s => string.Equals(s.NodeId, cfg.Id, StringComparison.OrdinalIgnoreCase));
            st?.UpdateParams(cfg);
        }

        public (bool ok, string error) Start()
        {
            // Pre-probe output endpoint sample rate BEFORE loading VST2/VST3 DLLs to eliminate double-loading!
            int probedSr = ProbeEndpointMixSampleRate(_outEpId);
            if (probedSr >= 44100 && probedSr <= 192000)
                _sampleRate = probedSr;

            // Load every VST2 / VST3 stage in serial order synchronously first
            foreach (var st in _stages)
            {
                if (st.Kind.Equals("VST2", StringComparison.OrdinalIgnoreCase))
                {
                    st.Vst2 = new Vst2Host(st.PluginPath);
                    if (!st.Vst2.Load(_sampleRate, DefaultBlockFrames, out string loadErr))
                    {
                        DisposeStages();
                        return (false, $"{st.NodeName}: {loadErr}");
                    }
                    if (!string.IsNullOrWhiteSpace(st.InitialChunk))
                        st.Vst2.SetStateBase64(st.InitialChunk);
                }
                else if (st.Kind.Equals("VST3", StringComparison.OrdinalIgnoreCase))
                {
                    st.Vst3 = new Vst3Host(st.PluginPath);
                    if (!st.Vst3.Load(_sampleRate, DefaultBlockFrames, out string loadErr))
                    {
                        DisposeStages();
                        return (false, $"{st.NodeName}: {loadErr}");
                    }
                    if (!string.IsNullOrWhiteSpace(st.InitialChunk))
                        st.Vst3.SetStateBase64(st.InitialChunk);
                }
            }

            // Probe and initialize WASAPI capture & render synchronously on an MTA worker thread
            using var initDone = new ManualResetEventSlim(false);
            string initErr = "";

            _thread = new Thread(() => RunAudioLoop(initDone, err => initErr = err))
            {
                Name = $"AudioRouteMap DSP [{_chainName}]",
                IsBackground = true,
                Priority = ThreadPriority.Highest
            };
            _thread.SetApartmentState(ApartmentState.MTA);
            _thread.Start();

            initDone.Wait(5000);
            if (!string.IsNullOrEmpty(initErr) || !_isRunning)
            {
                _stopEvent.Set();
                _thread?.Join(2000);
                return (false, string.IsNullOrEmpty(initErr) ? "Timed out initializing WASAPI streams." : initErr);
            }

            return (true, "");
        }

        private void DisposeStages()
        {
            foreach (var st in _stages)
                st.Dispose();
        }

        public (bool ok, string message) OpenStageEditor(string nodeId)
        {
            var st = _stages.FirstOrDefault(s => string.Equals(s.NodeId, nodeId, StringComparison.OrdinalIgnoreCase));
            if (st == null) return (false, "Plugin stage not found in running chain.");
            if (st.Vst2 != null)
            {
                return st.Vst2.OpenEditor(st.NodeName, state =>
                {
                    if (string.IsNullOrEmpty(state)) return;
                    SettingsService.Update(s =>
                    {
                        var n = s.PluginNodes.FirstOrDefault(x => x.Id == st.NodeId);
                        if (n != null) n.ChunkBase64 = state;
                    });
                });
            }
            if (st.Vst3 != null)
                return st.Vst3.OpenEditor(st.NodeName);
            return (false, "No VST2/VST3 plugin host loaded for this stage.");
        }

        public PluginRuntimeState GetStageSnapshot(string nodeId)
        {
            var st = _stages.FirstOrDefault(s => string.Equals(s.NodeId, nodeId, StringComparison.OrdinalIgnoreCase)) ?? _stages[0];
            return new PluginRuntimeState
            {
                IsRunning = _isRunning,
                Status = !_isRunning
                    ? (string.IsNullOrEmpty(_lastError) ? "STOPPED" : "ERROR")
                    : (st.Bypassed ? "BYPASSED" : "RUNNING"),
                Error = _lastError,
                InputPeak = Volatile.Read(ref st.InPeak),
                OutputPeak = Volatile.Read(ref st.OutPeak),
                SampleRate = _sampleRate,
                BufferFrames = _bufferFrames,
                LatencyMs = Math.Round(_latencyMs, 1),
                CpuPct = Math.Round(_cpuPct, 2),
                Xruns = Volatile.Read(ref _xruns),
                HasEditor = (st.Vst2?.HasEditor ?? false) || (st.Vst3?.HasEditor ?? false),
                NumInputs = st.Vst2?.NumInputs ?? st.Vst3?.NumInputs ?? 2,
                NumOutputs = st.Vst2?.NumOutputs ?? st.Vst3?.NumOutputs ?? 2,
                NumParams = st.Vst2?.NumParams ?? 0,
                EffectName = st.Vst2?.EffectName ?? st.Vst3?.EffectName ?? st.ProcessorType,
                VendorName = st.Vst2?.VendorName ?? st.Vst3?.VendorName ?? "AudioRouteMap DSP",
                ResolvedInputName = _inName,
                ResolvedOutputName = _outName
            };
        }

        private void RunAudioLoop(ManualResetEventSlim initDone, Action<string> onInitError)
        {
            IntPtr avrtHandle = IntPtr.Zero;
            bool timerBoosted = false;
            IMMDeviceEnumerator? enumerator = null;
            IMMDevice? inDev = null;
            IMMDevice? outDev = null;
            IAudioClient? capClient = null;
            IAudioClient? renClient = null;
            IAudioCaptureClient? capture = null;
            IAudioRenderClient? render = null;
            IntPtr capNativeFmtPtr = IntPtr.Zero;
            IntPtr renMixFmtPtr = IntPtr.Zero;

            try
            {
                timerBoosted = timeBeginPeriod(1) == 0;
                uint mmcssIdx = 0;
                avrtHandle = AvSetMmThreadCharacteristicsW("Pro Audio", out mmcssIdx);

                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                if (enumerator.GetDevice(_inEpId, out inDev) != 0 || inDev == null)
                    throw new InvalidOperationException($"Input endpoint not found: {_inName}");
                if (enumerator.GetDevice(_outEpId, out outDev) != 0 || outDev == null)
                    throw new InvalidOperationException($"Output endpoint not found: {_outName}");

                var iidAudioClient = typeof(IAudioClient).GUID;
                if (inDev.Activate(ref iidAudioClient, 23 /* CLSCTX_ALL */, IntPtr.Zero, out var inObj) != 0)
                    throw new InvalidOperationException($"Failed to activate IAudioClient on Input '{_inName}'.");
                capClient = (IAudioClient)inObj;

                if (outDev.Activate(ref iidAudioClient, 23 /* CLSCTX_ALL */, IntPtr.Zero, out var outObj) != 0)
                    throw new InvalidOperationException($"Failed to activate IAudioClient on Output '{_outName}'.");
                renClient = (IAudioClient)outObj;

                // Match Output mix sample rate so Render never hits unnecessary SRC overhead
                int targetSr = DefaultSampleRate;
                if (renClient.GetMixFormat(out renMixFmtPtr) == 0 && renMixFmtPtr != IntPtr.Zero)
                {
                    int mixSr = Marshal.ReadInt32(renMixFmtPtr, 4);
                    if (mixSr >= 44100 && mixSr <= 192000) targetSr = mixSr;
                }
                _sampleRate = targetSr;

                // Re-prepare any VST2/VST3 stages if output sample rate differed from pre-probed rate
                foreach (var st in _stages)
                {
                    if (st.Vst2 != null && st.Vst2.SampleRate != targetSr)
                    {
                        st.Vst2.Dispose();
                        st.Vst2 = new Vst2Host(st.PluginPath);
                        if (!st.Vst2.Load(targetSr, DefaultBlockFrames, out string reloadErr))
                            throw new InvalidOperationException($"{st.NodeName}: {reloadErr}");
                        if (!string.IsNullOrWhiteSpace(st.InitialChunk))
                            st.Vst2.SetStateBase64(st.InitialChunk);
                    }
                    else if (st.Vst3 != null && st.Vst3.SampleRate != targetSr)
                    {
                        st.Vst3.Dispose();
                        st.Vst3 = new Vst3Host(st.PluginPath);
                        if (!st.Vst3.Load(targetSr, DefaultBlockFrames, out string reloadErr))
                            throw new InvalidOperationException($"{st.NodeName}: {reloadErr}");
                        if (!string.IsNullOrWhiteSpace(st.InitialChunk))
                            st.Vst3.SetStateBase64(st.InitialChunk);
                    }
                }

                // Allocate stereo float32 WAVEFORMATEX (18 bytes) for Render (and non-loopback Capture attempt)
                byte[] floatFmtBytes = BuildFloat32StereoFormat(targetSr);
                IntPtr floatFmtPtr = Marshal.AllocHGlobal(floatFmtBytes.Length);
                bool capUsesNativeFmt = false;
                bool renUsesNativeFmt = false;
                NativeFmtInfo capFmtInfo = new() { Channels = 2, BitsPerSample = 32, IsFloat = true, SampleRate = targetSr };
                NativeFmtInfo renFmtInfo = new() { Channels = 2, BitsPerSample = 32, IsFloat = true, SampleRate = targetSr };
                try
                {
                    Marshal.Copy(floatFmtBytes, 0, floatFmtPtr, floatFmtBytes.Length);

                    int prefMs = _stages[0].PreferredBufferFrames > 0
                        ? (int)Math.Clamp(Math.Round(_stages[0].PreferredBufferFrames * 1000.0 / Math.Max(8000, targetSr)), 5, 100)
                        : 25;
                    long bufferHns = prefMs * HnsPerMs;
                    if (_inIsLoopback)
                    {
                        // Microsoft WASAPI rule: AUDCLNT_STREAMFLAGS_LOOPBACK MUST use the endpoint's native mix format
                        // without AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM! (Mixing them fails or returns E_INVALIDARG/DEVICE_IN_USE.)
                        if (capClient.GetMixFormat(out capNativeFmtPtr) != 0 || capNativeFmtPtr == IntPtr.Zero)
                            throw new InvalidOperationException($"Failed to read native mix format for loopback on '{_inName}'.");
                        capFmtInfo = ParseWaveFormat(capNativeFmtPtr);
                        int hrCap = capClient.Initialize(AudioClientShareMode.Shared, WasapiConstants.AUDCLNT_STREAMFLAGS_LOOPBACK, bufferHns, 0, capNativeFmtPtr, IntPtr.Zero);
                        if (hrCap != 0)
                        {
                            if (hrCap == WasapiConstants.AUDCLNT_E_DEVICE_IN_USE)
                                ReportEndpointBusy(_inEpId, "WASAPI Loopback busy (0x8889000A)");
                            throw new InvalidOperationException(ExplainWasapiError("Loopback Capture", _inName, hrCap));
                        }
                        ClearEndpointBusy(_inEpId);
                        capUsesNativeFmt = true;
                    }
                    else
                    {
                        bool needNativeCap = _inChOffset > 0;
                        if (!needNativeCap)
                        {
                            uint capFlags = WasapiConstants.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM |
                                            WasapiConstants.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
                            int hrCap = capClient.Initialize(AudioClientShareMode.Shared, capFlags, bufferHns, 0, floatFmtPtr, IntPtr.Zero);
                            if (hrCap != 0)
                            {
                                Marshal.ReleaseComObject(capClient);
                                capClient = null;
                                if (inDev.Activate(ref iidAudioClient, 23, IntPtr.Zero, out var inObjRetry) != 0)
                                    throw new InvalidOperationException($"Failed to re-activate IAudioClient on '{_inName}'.");
                                capClient = (IAudioClient)inObjRetry;
                                needNativeCap = true;
                            }
                        }
                        if (needNativeCap)
                        {
                            if (capClient.GetMixFormat(out capNativeFmtPtr) != 0 || capNativeFmtPtr == IntPtr.Zero)
                                throw new InvalidOperationException($"WASAPI Capture GetMixFormat failed on '{_inName}'.");
                            capFmtInfo = ParseWaveFormat(capNativeFmtPtr);
                            int hrCap = capClient.Initialize(AudioClientShareMode.Shared, 0u, bufferHns, 0, capNativeFmtPtr, IntPtr.Zero);
                            if (hrCap != 0)
                                throw new InvalidOperationException(ExplainWasapiError("Capture", _inName, hrCap));
                            capUsesNativeFmt = true;
                        }
                    }

                    // If targeting a non-default channel pair (e.g. Ch 3-4 / 5-6 / 7-8 on 8ch/16ch devices), open native multi-channel mix format!
                    if (_outChOffset > 0 && renMixFmtPtr != IntPtr.Zero)
                    {
                        renFmtInfo = ParseWaveFormat(renMixFmtPtr);
                        if (renFmtInfo.Channels > _outChOffset && renFmtInfo.IsFloat && renFmtInfo.BitsPerSample == 32)
                        {
                            int hrRenNat = renClient.Initialize(AudioClientShareMode.Shared, 0u, bufferHns, 0, renMixFmtPtr, IntPtr.Zero);
                            if (hrRenNat != 0)
                                throw new InvalidOperationException(ExplainWasapiError("Render (multichannel)", _outName, hrRenNat));
                            renUsesNativeFmt = true;
                        }
                    }
                    if (!renUsesNativeFmt)
                    {
                        uint renFlags = WasapiConstants.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM |
                                        WasapiConstants.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
                        int hrRen = renClient.Initialize(AudioClientShareMode.Shared, renFlags, bufferHns, 0, floatFmtPtr, IntPtr.Zero);
                        if (hrRen != 0)
                            throw new InvalidOperationException(ExplainWasapiError("Render", _outName, hrRen));
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(floatFmtPtr);
                }
                double baseResampleRatio = (capFmtInfo.SampleRate >= 8000 && targetSr >= 8000)
                    ? (double)capFmtInfo.SampleRate / targetSr
                    : 1.0;

                var capGuid = WasapiConstants.IID_IAudioCaptureClient;
                var renGuid = WasapiConstants.IID_IAudioRenderClient;
                if (capClient.GetService(ref capGuid, out var capSvc) != 0)
                    throw new InvalidOperationException("Failed to acquire IAudioCaptureClient.");
                capture = (IAudioCaptureClient)capSvc;

                if (renClient.GetService(ref renGuid, out var renSvc) != 0)
                    throw new InvalidOperationException("Failed to acquire IAudioRenderClient.");
                render = (IAudioRenderClient)renSvc;

                renClient.GetBufferSize(out uint renBufFrames);
                _bufferFrames = (int)renBufFrames;
                double extraVstMs = _stages.Sum(s =>
                    ((s.Vst2?.InitialDelaySamples ?? 0) + (s.Vst3?.InitialDelaySamples ?? 0)) * 1000.0 / targetSr);
                _latencyMs = (renBufFrames * 1000.0 / targetSr) + extraVstMs;

                // Pre-allocated DSP scratch arrays (ZERO allocations inside loop!)
                float[] inL = new float[DefaultBlockFrames];
                float[] inR = new float[DefaultBlockFrames];
                float[] procL = new float[DefaultBlockFrames];
                float[] procR = new float[DefaultBlockFrames];

                int hrStartCap = capClient.Start();
                int hrStartRen = renClient.Start();
                if (hrStartCap != 0 || hrStartRen != 0)
                    throw new InvalidOperationException($"Failed to start WASAPI streams (cap=0x{hrStartCap:X8}, ren=0x{hrStartRen:X8}).");

                _isRunning = true;
                initDone.Set();

                var cpuSw = new Stopwatch();
                double smoothedInPeak = 0;
                double cpuWindowMs = 0;
                long windowFrames = 0;
                double fracPos = 0.0;

                // Main lock-free real-time loop
                while (!_stopEvent.IsSet && !_isDisposed)
                {
                    cpuSw.Restart();

                    // 1. Drain all available capture packets into ring buffer
                    while (capture.GetNextPacketSize(out uint pktFrames) == 0 && pktFrames > 0)
                    {
                        if (capture.GetBuffer(out IntPtr dataPtr, out uint numFrames, out uint flags, out _, out _) != 0)
                            break;
                        try
                        {
                            bool isSilent = (flags & WasapiConstants.AUDCLNT_BUFFERFLAGS_SILENT) != 0 || dataPtr == IntPtr.Zero;
                            int frames = (int)numFrames;
                            if (isSilent)
                            {
                                for (int i = 0; i < frames; i++)
                                {
                                    int wp = _writePos & RingMask;
                                    _ringL[wp] = 0f;
                                    _ringR[wp] = 0f;
                                    _writePos++;
                                }
                            }
                            else if (!capUsesNativeFmt)
                            {
                                float* src = (float*)dataPtr;
                                for (int i = 0; i < frames; i++)
                                {
                                    float l = src[i * 2];
                                    float r = src[i * 2 + 1];
                                    float abs = MathF.Max(MathF.Abs(l), MathF.Abs(r));
                                    if (abs > smoothedInPeak) smoothedInPeak = abs;
                                    int wp = _writePos & RingMask;
                                    _ringL[wp] = l;
                                    _ringR[wp] = r;
                                    _writePos++;
                                }
                            }
                            else
                            {
                                UnpackNativeToRing(dataPtr, frames, capFmtInfo, ref smoothedInPeak);
                            }
                        }
                        finally
                        {
                            capture.ReleaseBuffer(numFrames);
                        }
                    }

                    // Adaptive clock-drift resampling (smoothly nudges read ratio ±0.15% instead of abrupt drops!)
                    int available = _writePos - _readPos;
                    int targetFill = Math.Max((int)renBufFrames, 1024);
                    int maxQueued = Math.Max((int)renBufFrames * 2, 2048);
                    if (available > maxQueued)
                    {
                        _readPos = _writePos - targetFill;
                        Interlocked.Increment(ref _xruns);
                    }
                    double driftRatio = baseResampleRatio * (1.0 + Math.Clamp((available - targetFill) / (double)(targetFill * 4.0), -0.0015, 0.0015));

                    // 2. Render frames through VST2 / VST3 / Built-in DSP
                    if (renClient.GetCurrentPadding(out uint padding) == 0)
                    {
                        int needed = (int)renBufFrames - (int)padding;
                        while (needed > 0)
                        {
                            int chunk = Math.Min(needed, DefaultBlockFrames);
                            available = _writePos - _readPos;

                            // Pull input chunk with fractional linear interpolation for clock-drift matching
                            for (int i = 0; i < chunk; i++)
                            {
                                int baseIdx = (int)fracPos;
                                if (baseIdx + 1 < available)
                                {
                                    float t = (float)(fracPos - baseIdx);
                                    int r0 = (_readPos + baseIdx) & RingMask;
                                    int r1 = (_readPos + baseIdx + 1) & RingMask;
                                    inL[i] = _ringL[r0] + (_ringL[r1] - _ringL[r0]) * t;
                                    inR[i] = _ringR[r0] + (_ringR[r1] - _ringR[r0]) * t;
                                    fracPos += driftRatio;
                                }
                                else if (baseIdx < available)
                                {
                                    int r0 = (_readPos + baseIdx) & RingMask;
                                    inL[i] = _ringL[r0];
                                    inR[i] = _ringR[r0];
                                    fracPos += 1.0;
                                }
                                else
                                {
                                    inL[i] = 0f;
                                    inR[i] = 0f;
                                }
                            }
                            int consumed = Math.Min(available, (int)fracPos);
                            _readPos += consumed;
                            fracPos = Math.Clamp(fracPos - consumed, 0.0, 1.0);

                            // Process serial plugin chain: stage[0] -> stage[1] -> ... -> stage[N-1]
                            for (int si = 0; si < _stages.Length; si++)
                            {
                                var st = _stages[si];
                                bool bypassed = st.Bypassed;
                                float inTrim = bypassed ? 1f : st.InputTrimLin;
                                bool swapIn = !bypassed && st.SwapInputLR;
                                bool monoIn = !bypassed && st.MonoSumInput;
                                float phL = (!bypassed && st.InvertPhaseL) ? -1f : 1f;
                                float phR = (!bypassed && st.InvertPhaseR) ? -1f : 1f;
                                double sInPk = 0;
                                for (int i = 0; i < chunk; i++)
                                {
                                    float l = inL[i] * inTrim;
                                    float r = inR[i] * inTrim;
                                    if (swapIn) { float t = l; l = r; r = t; }
                                    if (monoIn) { float m = 0.5f * (l + r); l = m; r = m; }
                                    l *= phL; r *= phR;
                                    inL[i] = l; inR[i] = r;
                                    float a = MathF.Max(MathF.Abs(l), MathF.Abs(r));
                                    if (a > sInPk) sInPk = a;
                                }
                                if (sInPk > st.SmoothedIn) st.SmoothedIn = sInPk;

                                if (bypassed)
                                {
                                    Array.Copy(inL, procL, chunk);
                                    Array.Copy(inR, procR, chunk);
                                }
                                else if (st.Vst2 != null)
                                {
                                    fixed (float* pInL = inL, pInR = inR, pOutL = procL, pOutR = procR)
                                    {
                                        st.Vst2.ProcessStereo(pInL, pInR, pOutL, pOutR, chunk);
                                    }
                                }
                                else if (st.Vst3 != null)
                                {
                                    fixed (float* pInL = inL, pInR = inR, pOutL = procL, pOutR = procR)
                                    {
                                        st.Vst3.ProcessStereo(pInL, pInR, pOutL, pOutR, chunk);
                                    }
                                }
                                else
                                {
                                    ProcessBuiltinDspShared(st, inL, inR, procL, procR, chunk, targetSr);
                                }

                                // Per-stage Wet/Dry + Output Gain + Pan + Swap + Optional Soft-Clip + NaN guard
                                float wet = (bypassed || st.ProcessorType == "StereoWidth") ? (bypassed ? 0f : 1f) : st.WetDry;
                                float dry = 1f - wet;
                                float gain = bypassed ? 1f : st.GainLin;
                                float pan = bypassed ? 0f : st.Pan;
                                float panL = pan > 0f ? (1f - pan) : 1f;
                                float panR = pan < 0f ? (1f + pan) : 1f;
                                float width = bypassed ? 1f : st.StereoWidth;
                                bool dcOn = !bypassed && st.DcBlockEnabled;
                                bool swapOut = !bypassed && st.SwapOutputLR;
                                bool softClip = st.SoftClipEnabled;
                                float ceil = Math.Clamp(st.ClipCeilingLin, 0.25f, 1f);
                                bool isFinal = si == _stages.Length - 1;
                                double sOutPk = 0;

                                for (int i = 0; i < chunk; i++)
                                {
                                    float ol = (inL[i] * dry + procL[i] * wet) * gain;
                                    float orr = (inR[i] * dry + procR[i] * wet) * gain;
                                    if (width != 1f)
                                    {
                                        float mid = 0.5f * (ol + orr);
                                        float side = 0.5f * (ol - orr) * width;
                                        ol = mid + side;
                                        orr = mid - side;
                                    }
                                    if (dcOn)
                                    {
                                        float yL = ol - st.DcInL + 0.9985f * st.DcOutL;
                                        st.DcInL = ol; st.DcOutL = yL; ol = yL;
                                        float yR = orr - st.DcInR + 0.9985f * st.DcOutR;
                                        st.DcInR = orr; st.DcOutR = yR; orr = yR;
                                    }
                                    ol *= panL; orr *= panR;
                                    if (swapOut) { float t = ol; ol = orr; orr = t; }

                                    if (!float.IsFinite(ol)) ol = 0f;
                                    if (!float.IsFinite(orr)) orr = 0f;
                                    if (isFinal && softClip)
                                    {
                                        float invC = 1f / ceil;
                                        if (ol > ceil || ol < -ceil) ol = MathF.Tanh(ol * invC) * ceil;
                                        if (orr > ceil || orr < -ceil) orr = MathF.Tanh(orr * invC) * ceil;
                                    }

                                    float a = MathF.Max(MathF.Abs(ol), MathF.Abs(orr));
                                    if (a > sOutPk) sOutPk = a;

                                    inL[i] = ol;
                                    inR[i] = orr;
                                }
                                if (sOutPk > st.SmoothedOut) st.SmoothedOut = sOutPk;
                            }

                            // Write final chain output to WASAPI Render buffer
                            if (render.GetBuffer((uint)chunk, out IntPtr outPtr) != 0)
                                break;
                            try
                            {
                                float* dst = (float*)outPtr;
                                if (renUsesNativeFmt)
                                {
                                    int outCh = Math.Max(2, renFmtInfo.Channels);
                                    int cL = Math.Clamp(_outChOffset, 0, outCh - 1);
                                    int cR = Math.Clamp(_outChR, 0, outCh - 1);
                                    for (int i = 0; i < chunk; i++)
                                    {
                                        int baseIdx = i * outCh;
                                        for (int c = 0; c < outCh; c++) dst[baseIdx + c] = 0f;
                                        dst[baseIdx + cL] = inL[i];
                                        if (cR != cL) dst[baseIdx + cR] = inR[i];
                                    }
                                }
                                else
                                {
                                    for (int i = 0; i < chunk; i++)
                                    {
                                        dst[i * 2] = inL[i];
                                        dst[i * 2 + 1] = inR[i];
                                    }
                                }
                            }
                            finally
                            {
                                render.ReleaseBuffer((uint)chunk, 0);
                            }

                            needed -= chunk;
                            windowFrames += chunk;
                        }
                    }

                    cpuSw.Stop();
                    cpuWindowMs += cpuSw.Elapsed.TotalMilliseconds;

                    // Update atomic telemetry roughly every ~40ms
                    if (windowFrames >= targetSr / 25)
                    {
                        double realMs = windowFrames * 1000.0 / targetSr;
                        _cpuPct = Math.Clamp((cpuWindowMs / realMs) * 100.0, 0.0, 100.0);
                        for (int si = 0; si < _stages.Length; si++)
                        {
                            var st = _stages[si];
                            Volatile.Write(ref st.InPeak, (float)(si == 0 ? Math.Max(smoothedInPeak, st.SmoothedIn) : st.SmoothedIn));
                            Volatile.Write(ref st.OutPeak, (float)st.SmoothedOut);
                            st.SmoothedIn *= 0.65;
                            st.SmoothedOut *= 0.65;
                        }
                        smoothedInPeak *= 0.65;
                        cpuWindowMs = 0;
                        windowFrames = 0;
                    }

                    Thread.Sleep(2);
                }
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                _isRunning = false;
                onInitError(ex.Message);
                initDone.Set();
            }
            finally
            {
                _isRunning = false;
                foreach (var st in _stages)
                {
                    Volatile.Write(ref st.InPeak, 0f);
                    Volatile.Write(ref st.OutPeak, 0f);
                }
                _cpuPct = 0;

                try { capClient?.Stop(); } catch (Exception ex) { AppLog.Trace("PluginPipe.CapStop", ex); }
                try { renClient?.Stop(); } catch (Exception ex) { AppLog.Trace("PluginPipe.RenStop", ex); }
                if (capture != null) try { Marshal.ReleaseComObject(capture); } catch (Exception ex) { AppLog.Trace("PluginPipe.RelCap", ex); }
                if (render != null) try { Marshal.ReleaseComObject(render); } catch (Exception ex) { AppLog.Trace("PluginPipe.RelRen", ex); }
                if (capClient != null) try { Marshal.ReleaseComObject(capClient); } catch (Exception ex) { AppLog.Trace("PluginPipe.RelCapClient", ex); }
                if (renClient != null) try { Marshal.ReleaseComObject(renClient); } catch (Exception ex) { AppLog.Trace("PluginPipe.RelRenClient", ex); }
                if (inDev != null) try { Marshal.ReleaseComObject(inDev); } catch (Exception ex) { AppLog.Trace("PluginPipe.RelInDev", ex); }
                if (outDev != null) try { Marshal.ReleaseComObject(outDev); } catch (Exception ex) { AppLog.Trace("PluginPipe.RelOutDev", ex); }
                if (enumerator != null) try { Marshal.ReleaseComObject(enumerator); } catch (Exception ex) { AppLog.Trace("PluginPipe.RelEnum", ex); }
                if (capNativeFmtPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(capNativeFmtPtr);
                if (renMixFmtPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(renMixFmtPtr);
                if (avrtHandle != IntPtr.Zero) AvRevertMmThreadCharacteristics(avrtHandle);
                if (timerBoosted) timeEndPeriod(1);
            }
        }

        private void UnpackNativeToRing(IntPtr dataPtr, int frames, NativeFmtInfo fmt, ref double peak)
        {
            int ch = Math.Max(1, fmt.Channels);
            int bytesPerSample = Math.Max(1, fmt.BitsPerSample / 8);
            int cL = Math.Clamp(_inChOffset, 0, ch - 1);
            int cR = Math.Clamp(_inChR < ch ? _inChR : cL, 0, ch - 1);
            byte* basePtr = (byte*)dataPtr;
            int blockAlign = fmt.BlockAlign > 0 ? fmt.BlockAlign : ch * bytesPerSample;

            for (int i = 0; i < frames; i++)
            {
                byte* fPtr = basePtr + i * blockAlign;
                float l = ReadSample(fPtr + cL * bytesPerSample, fmt.BitsPerSample, fmt.IsFloat);
                float r = cR != cL ? ReadSample(fPtr + cR * bytesPerSample, fmt.BitsPerSample, fmt.IsFloat) : l;
                float abs = MathF.Max(MathF.Abs(l), MathF.Abs(r));
                if (abs > peak) peak = abs;
                int wp = _writePos & RingMask;
                _ringL[wp] = l;
                _ringR[wp] = r;
                _writePos++;
            }
        }

        private static float ReadSample(byte* ptr, int bits, bool isFloat)
        {
            if (isFloat && bits == 32) return *(float*)ptr;
            if (bits == 16) return *(short*)ptr / 32768f;
            if (bits == 24)
            {
                int val = ptr[0] | (ptr[1] << 8) | (ptr[2] << 16);
                if ((val & 0x800000) != 0) val |= unchecked((int)0xFF000000);
                return val / 8388608f;
            }
            if (bits == 32) return *(int*)ptr / 2147483648f;
            return 0f;
        }

        internal static void ProcessBuiltinDspShared(DspStage st, float[] inL, float[] inR, float[] outL, float[] outR, int frames, int sr)
        {
            switch (st.ProcessorType)
            {
                case "Gain":
                    Array.Copy(inL, outL, frames);
                    Array.Copy(inR, outR, frames);
                    return;

                case "StereoWidth":
                    {
                        // Dedicated StereoWidth slider controls width in the post-stage pass without double-applying here
                        Array.Copy(inL, outL, frames);
                        Array.Copy(inR, outR, frames);
                        return;
                    }

                case "Gate":
                    {
                        float thresh = MathF.Pow(10f, st.ThresholdDb / 20f);
                        for (int i = 0; i < frames; i++)
                        {
                            float abs = MathF.Max(MathF.Abs(inL[i]), MathF.Abs(inR[i]));
                            float coef = abs > st.EnvFollower ? 0.08f : 0.002f;
                            st.EnvFollower += (abs - st.EnvFollower) * coef;
                            float g = st.EnvFollower >= thresh ? 1f : Math.Clamp(st.EnvFollower / Math.Max(thresh, 1e-6f), 0f, 1f);
                            outL[i] = inL[i] * g;
                            outR[i] = inR[i] * g;
                        }
                        return;
                    }

                case "Limiter":
                    {
                        float ceiling = MathF.Pow(10f, Math.Clamp(st.ThresholdDb, -24f, 0f) / 20f);
                        for (int i = 0; i < frames; i++)
                        {
                            float abs = MathF.Max(MathF.Abs(inL[i]), MathF.Abs(inR[i]));
                            float target = abs > ceiling ? (ceiling / abs) : 1f;
                            float coef = target < st.EnvFollower ? 0.5f : 0.005f;
                            st.EnvFollower = st.EnvFollower == 0f ? target : st.EnvFollower + (target - st.EnvFollower) * coef;
                            outL[i] = inL[i] * st.EnvFollower;
                            outR[i] = inR[i] * st.EnvFollower;
                        }
                        return;
                    }

                case "Compressor":
                    {
                        float threshDb = st.ThresholdDb;
                        float ratio = Math.Max(1f, st.Ratio);
                        for (int i = 0; i < frames; i++)
                        {
                            float abs = MathF.Max(MathF.Abs(inL[i]), MathF.Abs(inR[i]));
                            float coef = abs > st.EnvFollower ? 0.05f : 0.003f;
                            st.EnvFollower += (abs - st.EnvFollower) * coef;
                            float envDb = 20f * MathF.Log10(MathF.Max(st.EnvFollower, 1e-6f));
                            float grDb = envDb > threshDb ? -(envDb - threshDb) * (1f - 1f / ratio) : 0f;
                            float g = MathF.Pow(10f, grDb / 20f);
                            outL[i] = inL[i] * g;
                            outR[i] = inR[i] * g;
                        }
                        return;
                    }

                case "EQ":
                    {
                        // Cache low-shelf (+3 dB @ 120 Hz) + high-shelf (+1.5 dB @ 6 kHz) coefficients per sample rate
                        int srInt = Math.Max(8000, sr);
                        if (st.EqCachedSr != srInt)
                        {
                            ComputeLowShelf(120.0, 3.0, srInt, out st.Lb0, out st.Lb1, out st.Lb2, out st.La1, out st.La2);
                            ComputeHighShelf(6000.0, 1.5, srInt, out st.Hb0, out st.Hb1, out st.Hb2, out st.Ha1, out st.Ha2);
                            st.EqCachedSr = srInt;
                        }
                        double lb0 = st.Lb0, lb1 = st.Lb1, lb2 = st.Lb2, la1 = st.La1, la2 = st.La2;
                        double hb0 = st.Hb0, hb1 = st.Hb1, hb2 = st.Hb2, ha1 = st.Ha1, ha2 = st.Ha2;
                        for (int i = 0; i < frames; i++)
                        {
                            double xl = inL[i], xr = inR[i];
                            double yl = lb0 * xl + lb1 * st.EqLowX1 + lb2 * st.EqLowX2 - la1 * st.EqLowY1 - la2 * st.EqLowY2;
                            st.EqLowX2 = st.EqLowX1; st.EqLowX1 = xl; st.EqLowY2 = st.EqLowY1; st.EqLowY1 = yl;
                            double yr = lb0 * xr + lb1 * st.EqLowRx1 + lb2 * st.EqLowRx2 - la1 * st.EqLowRy1 - la2 * st.EqLowRy2;
                            st.EqLowRx2 = st.EqLowRx1; st.EqLowRx1 = xr; st.EqLowRy2 = st.EqLowRy1; st.EqLowRy1 = yr;

                            double ol = hb0 * yl + hb1 * st.EqHighX1 + hb2 * st.EqHighX2 - ha1 * st.EqHighY1 - ha2 * st.EqHighY2;
                            st.EqHighX2 = st.EqHighX1; st.EqHighX1 = yl; st.EqHighY2 = st.EqHighY1; st.EqHighY1 = ol;
                            double orr = hb0 * yr + hb1 * st.EqHighRx1 + hb2 * st.EqHighRx2 - ha1 * st.EqHighRy1 - ha2 * st.EqHighRy2;
                            st.EqHighRx2 = st.EqHighRx1; st.EqHighRx1 = yr; st.EqHighRy2 = st.EqHighRy1; st.EqHighRy1 = orr;

                            outL[i] = (float)ol;
                            outR[i] = (float)orr;
                        }
                        return;
                    }

                default:
                    Array.Copy(inL, outL, frames);
                    Array.Copy(inR, outR, frames);
                    return;
            }
        }

        private static void ComputeLowShelf(double fc, double gainDb, double sr, out double b0, out double b1, out double b2, out double a1, out double a2)
        {
            double A = Math.Pow(10.0, gainDb / 40.0);
            double w0 = 2.0 * Math.PI * fc / sr;
            double cos = Math.Cos(w0);
            double sin = Math.Sin(w0);
            double alpha = sin / 2.0 * Math.Sqrt(2.0);
            double twoSqrtAAlpha = 2.0 * Math.Sqrt(A) * alpha;

            double a0 = (A + 1) + (A - 1) * cos + twoSqrtAAlpha;
            b0 = (A * ((A + 1) - (A - 1) * cos + twoSqrtAAlpha)) / a0;
            b1 = (2 * A * ((A - 1) - (A + 1) * cos)) / a0;
            b2 = (A * ((A + 1) - (A - 1) * cos - twoSqrtAAlpha)) / a0;
            a1 = (-2 * ((A - 1) + (A + 1) * cos)) / a0;
            a2 = ((A + 1) + (A - 1) * cos - twoSqrtAAlpha) / a0;
        }

        private static void ComputeHighShelf(double fc, double gainDb, double sr, out double b0, out double b1, out double b2, out double a1, out double a2)
        {
            double A = Math.Pow(10.0, gainDb / 40.0);
            double w0 = 2.0 * Math.PI * fc / sr;
            double cos = Math.Cos(w0);
            double sin = Math.Sin(w0);
            double alpha = sin / 2.0 * Math.Sqrt(2.0);
            double twoSqrtAAlpha = 2.0 * Math.Sqrt(A) * alpha;

            double a0 = (A + 1) - (A - 1) * cos + twoSqrtAAlpha;
            b0 = (A * ((A + 1) + (A - 1) * cos + twoSqrtAAlpha)) / a0;
            b1 = (-2 * A * ((A - 1) + (A + 1) * cos)) / a0;
            b2 = (A * ((A + 1) + (A - 1) * cos - twoSqrtAAlpha)) / a0;
            a1 = (2 * ((A - 1) - (A + 1) * cos)) / a0;
            a2 = ((A + 1) - (A - 1) * cos - twoSqrtAAlpha) / a0;
        }

        private static byte[] BuildFloat32StereoFormat(int sampleRate)
        {
            byte[] b = new byte[18];
            ushort tag = WasapiConstants.WAVE_FORMAT_IEEE_FLOAT;
            ushort ch = 2;
            uint sr = (uint)sampleRate;
            uint avg = sr * 8;
            ushort align = 8;
            ushort bits = 32;
            BitConverter.TryWriteBytes(b.AsSpan(0, 2), tag);
            BitConverter.TryWriteBytes(b.AsSpan(2, 2), ch);
            BitConverter.TryWriteBytes(b.AsSpan(4, 4), sr);
            BitConverter.TryWriteBytes(b.AsSpan(8, 4), avg);
            BitConverter.TryWriteBytes(b.AsSpan(12, 2), align);
            BitConverter.TryWriteBytes(b.AsSpan(14, 2), bits);
            BitConverter.TryWriteBytes(b.AsSpan(16, 2), (ushort)0);
            return b;
        }

        private struct NativeFmtInfo
        {
            public int Channels;
            public int SampleRate;
            public int BlockAlign;
            public int BitsPerSample;
            public bool IsFloat;
        }

        private static NativeFmtInfo ParseWaveFormat(IntPtr ptr)
        {
            ushort tag = (ushort)Marshal.ReadInt16(ptr, 0);
            ushort ch = (ushort)Marshal.ReadInt16(ptr, 2);
            int sr = Marshal.ReadInt32(ptr, 4);
            ushort align = (ushort)Marshal.ReadInt16(ptr, 12);
            ushort bits = (ushort)Marshal.ReadInt16(ptr, 14);
            bool isFloat = tag == WasapiConstants.WAVE_FORMAT_IEEE_FLOAT;
            if (tag == WasapiConstants.WAVE_FORMAT_EXTENSIBLE)
            {
                byte[] guidBytes = new byte[16];
                Marshal.Copy(ptr + 24, guidBytes, 0, 16);
                var sub = new Guid(guidBytes);
                isFloat = sub == WasapiConstants.KSDATAFORMAT_SUBTYPE_IEEE_FLOAT;
            }
            return new NativeFmtInfo { Channels = ch, SampleRate = sr, BlockAlign = align, BitsPerSample = bits, IsFloat = isFloat };
        }

        private static string ExplainWasapiError(string role, string devName, int hr)
        {
            return hr switch
            {
                WasapiConstants.AUDCLNT_E_DEVICE_IN_USE =>
                    $"{role} device '{devName}' is locked in Exclusive / KS mode (e.g. by Voicemeeter). Switch that bus to WDM/MME or route to a free device like 'CABLE Input' / 'Voicemeeter In 1'.",
                WasapiConstants.AUDCLNT_E_WRONG_ENDPOINT_TYPE =>
                    $"{role} direction mismatch on '{devName}'. Use a Render endpoint for Output.",
                WasapiConstants.AUDCLNT_E_UNSUPPORTED_FORMAT =>
                    $"{role} format rejected by '{devName}' (0x{hr:X8}).",
                _ => $"WASAPI {role} Initialize failed on '{devName}' (0x{hr:X8})."
            };
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;
            _stopEvent.Set();
            foreach (var st in _stages)
            {
                st.Vst2?.StopProcessing();
                st.Vst3?.StopProcessing();
            }

            // Wait for audio thread to exit cleanly BEFORE saving state or disposing native VST2/VST3 hosts!
            bool joined = _thread == null || _thread.Join(2500);

            foreach (var st in _stages)
            {
                if (st.Vst2 != null)
                {
                    try
                    {
                        st.Vst2.CloseEditorFromAnyThread();
                        if (joined) st.SaveChunk();
                    }
                    catch (Exception ex) { AppLog.Trace("PluginPipe.SaveVst2Chunk", ex); }
                }
                else if (st.Vst3 != null && joined)
                {
                    try { st.SaveChunk(); } catch (Exception ex) { AppLog.Trace("PluginPipe.SaveVst3Chunk", ex); }
                }
            }

            if (joined)
            {
                DisposeStages();
                _stopEvent.Dispose();
            }
        }
    }
}
