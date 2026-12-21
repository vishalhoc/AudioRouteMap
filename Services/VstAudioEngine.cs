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
internal sealed unsafe class VstAudioEngine : IDisposable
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

    private readonly ConcurrentDictionary<string, PluginPipeline> _pipelines = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, PluginRuntimeState> _lastStates = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _ctlLock = new();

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

            // Resolve endpoints (including Voicemeeter bus hints & helpful diagnostics)
            var (inOk, inEpId, inName, inIsLoopback, inErr) = ResolveInputEndpoint(rootInputId);
            if (!inOk)
            {
                foreach (var cn in chain)
                    _lastStates[cn.Id] = new PluginRuntimeState { Status = "ERROR", Error = inErr };
                return (false, inErr);
            }

            var (outOk, outEpId, outName, outErr) = ResolveOutputEndpoint(finalOutputId);
            if (!outOk)
            {
                foreach (var cn in chain)
                    _lastStates[cn.Id] = new PluginRuntimeState { Status = "ERROR", Error = outErr };
                return (false, outErr);
            }

            if (inIsLoopback && string.Equals(inEpId, outEpId, StringComparison.OrdinalIgnoreCase))
            {
                const string msg = "Feedback loop blocked: Input and Output cannot be the same Render endpoint when using WASAPI Loopback.";
                foreach (var cn in chain)
                    _lastStates[cn.Id] = new PluginRuntimeState { Status = "ERROR", Error = msg };
                return (false, msg);
            }

            var pipe = new PluginPipeline(chain, inEpId, inName, inIsLoopback, outEpId, outName);
            var (ok, err) = pipe.Start();
            if (!ok)
            {
                pipe.Dispose();
                foreach (var cn in chain)
                    _lastStates[cn.Id] = new PluginRuntimeState { Status = "ERROR", Error = err, ResolvedInputName = inName, ResolvedOutputName = outName };
                return (false, err);
            }

            foreach (var cn in chain)
            {
                _pipelines[cn.Id] = pipe;
                _lastStates[cn.Id] = pipe.GetStageSnapshot(cn.Id);
            }
            string chainLabel = string.Join(" → ", chain.Select(c => c.Name));
            return (true, chain.Count > 1
                ? $"LIVE serial DSP chain ({chain.Count} plugins): {inName} → {chainLabel} → {outName}"
                : $"LIVE DSP started: {node.Name} ({inName} → {outName})");
        }
    }

    private static (bool ok, List<PluginNodeConfig> chain, string rootInput, string finalOutput, string error) ResolveChain(string startId)
    {
        var allNodes = SettingsService.Current.PluginNodes;
        var byId = allNodes.ToDictionary(n => n.Id, StringComparer.OrdinalIgnoreCase);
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

    private static (bool ok, string epId, string name, bool isLoopback, string error) ResolveInputEndpoint(string rawId)
    {
        if (string.IsNullOrWhiteSpace(rawId))
            return (false, "", "", false, "No Input source wired. Connect a Render endpoint (for loopback) or a Capture mic to the plugin's Input port.");

        if (rawId.StartsWith("ep:", StringComparison.OrdinalIgnoreCase))
        {
            string epId = rawId[3..];
            bool isRender = epId.StartsWith("{0.0.0", StringComparison.OrdinalIgnoreCase);
            string friendly = GetEndpointFriendlyName(epId);
            return (true, epId, friendly, isRender, "");
        }

        if (rawId.StartsWith("vm:", StringComparison.OrdinalIgnoreCase))
        {
            string[] parts = rawId.Split(':');
            string busId = parts.Length >= 3 ? parts[2] : rawId;
            return (false, "", "", false, $"Voicemeeter Bus '{busId}' is an internal DSP bus node. Wire the plugin Input from its Windows endpoint (e.g. 'Voicemeeter Out {busId}' Capture or 'Voicemeeter Input' Render).");
        }

        if (rawId.StartsWith("plugin:", StringComparison.OrdinalIgnoreCase))
            return (false, "", "", false, "Chain head must connect to a Windows Render (loopback) or Capture endpoint (ep:...).");

        return (false, "", "", false, $"Unsupported Input source '{rawId}'. Connect a Windows Render or Capture endpoint (ep:...).");
    }

    private static (bool ok, string epId, string name, string error) ResolveOutputEndpoint(string rawId)
    {
        if (string.IsNullOrWhiteSpace(rawId))
            return (false, "", "", "No Output target wired. Connect a free Windows Render endpoint (e.g. CABLE Input, Hi-Fi Cable Input, or Voicemeeter In 1).");

        if (rawId.StartsWith("ep:", StringComparison.OrdinalIgnoreCase))
        {
            string epId = rawId[3..];
            string friendly = GetEndpointFriendlyName(epId);
            if (!epId.StartsWith("{0.0.0", StringComparison.OrdinalIgnoreCase))
                return (false, "", friendly, $"'{friendly}' is a Capture (recording) endpoint. Windows WASAPI can only render into a Render (playback) endpoint (e.g. CABLE Input, Voicemeeter In 1, or Headphones).");
            return (true, epId, friendly, "");
        }

        if (rawId.StartsWith("vm:", StringComparison.OrdinalIgnoreCase))
        {
            string[] parts = rawId.Split(':');
            string busId = parts.Length >= 3 ? parts[2] : rawId;
            if (busId.StartsWith("B", StringComparison.OrdinalIgnoreCase))
            {
                return (false, "", "", $"Voicemeeter Bus '{busId}' is a virtual Capture output — Windows cannot render directly into it. Route Output to a Render endpoint (e.g. 'CABLE Input' or 'Voicemeeter In 1'), then enable {busId} on that strip in Voicemeeter.");
            }
            return (false, "", "", $"Voicemeeter Bus '{busId}' is an internal DSP bus. Route Output to its underlying Render endpoint (or 'CABLE Input' / 'Voicemeeter In 1') instead.");
        }

        if (rawId.StartsWith("plugin:", StringComparison.OrdinalIgnoreCase))
            return (false, "", "", "Chain tail must connect to a Windows Render endpoint (e.g. CABLE Input or Voicemeeter In 1).");

        return (false, "", "", $"Unsupported Output target '{rawId}'. Connect a Windows Render endpoint (ep:...).");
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
        catch { }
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
            WetDry = Math.Clamp(cfg.WetDry, 0f, 1f);
            ThresholdDb = Math.Clamp(cfg.ThresholdDb, -60f, 0f);
            Ratio = Math.Clamp(cfg.Ratio, 1f, 20f);
        }

        public void SaveChunk()
        {
            if (Vst2 == null) return;
            try
            {
                string? state = Vst2.GetStateBase64();
                if (!string.IsNullOrEmpty(state))
                {
                    SettingsService.Update(s =>
                    {
                        var n = s.PluginNodes.FirstOrDefault(x => x.Id == NodeId);
                        if (n != null) n.ChunkBase64 = state;
                    });
                }
            }
            catch { }
        }

        public void Dispose()
        {
            Vst2?.Dispose();
            Vst2 = null;
            Vst3?.Dispose();
            Vst3 = null;
        }
    }

    private sealed class PluginPipeline : IDisposable
    {
        private readonly DspStage[] _stages;
        private readonly string _chainName;
        private readonly string _inEpId;
        private readonly string _inName;
        private readonly bool _inIsLoopback;
        private readonly string _outEpId;
        private readonly string _outName;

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
            catch { }
            finally
            {
                if (pMix != IntPtr.Zero) Marshal.FreeCoTaskMem(pMix);
                if (ac != null) try { Marshal.ReleaseComObject(ac); } catch { }
                if (dev != null) try { Marshal.ReleaseComObject(dev); } catch { }
                if (en != null) try { Marshal.ReleaseComObject(en); } catch { }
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

                // Re-prepare any VST2 stages if output sample rate differed from pre-probed rate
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
                }

                // Allocate stereo float32 WAVEFORMATEX (18 bytes)
                byte[] floatFmtBytes = BuildFloat32StereoFormat(targetSr);
                IntPtr floatFmtPtr = Marshal.AllocHGlobal(floatFmtBytes.Length);
                bool capUsesNativeFmt = false;
                NativeFmtInfo capFmtInfo = new() { Channels = 2, BitsPerSample = 32, IsFloat = true };
                try
                {
                    Marshal.Copy(floatFmtBytes, 0, floatFmtPtr, floatFmtBytes.Length);

                    long bufferHns = 25 * HnsPerMs; // 25ms shared buffer — stable & responsive
                    uint capFlags = WasapiConstants.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM |
                                    WasapiConstants.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY |
                                    (_inIsLoopback ? WasapiConstants.AUDCLNT_STREAMFLAGS_LOOPBACK : 0u);

                    int hrCap = capClient.Initialize(AudioClientShareMode.Shared, capFlags, bufferHns, 0, floatFmtPtr, IntPtr.Zero);
                    if (hrCap != 0)
                    {
                        // Fallback: native mix format + managed unpacker
                        if (capClient.GetMixFormat(out capNativeFmtPtr) != 0 || capNativeFmtPtr == IntPtr.Zero)
                            throw new InvalidOperationException($"WASAPI Capture Initialize failed on '{_inName}' (0x{hrCap:X8}).");
                        capFmtInfo = ParseWaveFormat(capNativeFmtPtr);
                        uint fbFlags = _inIsLoopback ? WasapiConstants.AUDCLNT_STREAMFLAGS_LOOPBACK : 0u;
                        hrCap = capClient.Initialize(AudioClientShareMode.Shared, fbFlags, bufferHns, 0, capNativeFmtPtr, IntPtr.Zero);
                        if (hrCap != 0)
                            throw new InvalidOperationException(ExplainWasapiError("Capture", _inName, hrCap));
                        capUsesNativeFmt = true;
                    }

                    uint renFlags = WasapiConstants.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM |
                                    WasapiConstants.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
                    int hrRen = renClient.Initialize(AudioClientShareMode.Shared, renFlags, bufferHns, 0, floatFmtPtr, IntPtr.Zero);
                    if (hrRen != 0)
                        throw new InvalidOperationException(ExplainWasapiError("Render", _outName, hrRen));
                }
                finally
                {
                    Marshal.FreeHGlobal(floatFmtPtr);
                }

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
                double extraVstMs = _stages.Sum(s => s.Vst2 != null ? (s.Vst2.InitialDelaySamples * 1000.0 / targetSr) : 0.0);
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
                    double driftRatio = 1.0 + Math.Clamp((available - targetFill) / (double)(targetFill * 4.0), -0.0015, 0.0015);

                    // 2. Render frames through VST2 / VST3 / Built-in DSP
                    if (renClient.GetCurrentPadding(out uint padding) == 0)
                    {
                        int needed = (int)renBufFrames - (int)padding;
                        double fracPos = 0.0;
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
                            fracPos -= consumed;

                            // Process serial plugin chain: stage[0] -> stage[1] -> ... -> stage[N-1]
                            for (int si = 0; si < _stages.Length; si++)
                            {
                                var st = _stages[si];
                                double sInPk = 0;
                                for (int i = 0; i < chunk; i++)
                                {
                                    float a = MathF.Max(MathF.Abs(inL[i]), MathF.Abs(inR[i]));
                                    if (a > sInPk) sInPk = a;
                                }
                                if (sInPk > st.SmoothedIn) st.SmoothedIn = sInPk;

                                bool bypassed = st.Bypassed;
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
                                    ProcessBuiltinDsp(st, inL, inR, procL, procR, chunk);
                                }

                                // Per-stage Wet/Dry + Output Gain + NaN guard (feeds straight into next stage!)
                                float wet = (bypassed || st.ProcessorType == "StereoWidth") ? (bypassed ? 0f : 1f) : st.WetDry;
                                float dry = 1f - wet;
                                float gain = bypassed ? 1f : st.GainLin;
                                bool isFinal = si == _stages.Length - 1;
                                double sOutPk = 0;

                                for (int i = 0; i < chunk; i++)
                                {
                                    float ol = (inL[i] * dry + procL[i] * wet) * gain;
                                    float orr = (inR[i] * dry + procR[i] * wet) * gain;

                                    if (!float.IsFinite(ol)) ol = 0f;
                                    if (!float.IsFinite(orr)) orr = 0f;
                                    if (isFinal)
                                    {
                                        if (ol > 1.0f || ol < -1.0f) ol = MathF.Tanh(ol);
                                        if (orr > 1.0f || orr < -1.0f) orr = MathF.Tanh(orr);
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
                                for (int i = 0; i < chunk; i++)
                                {
                                    dst[i * 2] = inL[i];
                                    dst[i * 2 + 1] = inR[i];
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

                try { capClient?.Stop(); } catch { }
                try { renClient?.Stop(); } catch { }
                if (capture != null) try { Marshal.ReleaseComObject(capture); } catch { }
                if (render != null) try { Marshal.ReleaseComObject(render); } catch { }
                if (capClient != null) try { Marshal.ReleaseComObject(capClient); } catch { }
                if (renClient != null) try { Marshal.ReleaseComObject(renClient); } catch { }
                if (inDev != null) try { Marshal.ReleaseComObject(inDev); } catch { }
                if (outDev != null) try { Marshal.ReleaseComObject(outDev); } catch { }
                if (enumerator != null) try { Marshal.ReleaseComObject(enumerator); } catch { }
                if (capNativeFmtPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(capNativeFmtPtr);
                if (renMixFmtPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(renMixFmtPtr);
                if (avrtHandle != IntPtr.Zero) AvRevertMmThreadCharacteristics(avrtHandle);
                if (timerBoosted) timeEndPeriod(1);
            }
        }

        private void UnpackNativeToRing(IntPtr dataPtr, int frames, NativeFmtInfo fmt, ref double peak)
        {
            int ch = Math.Max(1, fmt.Channels);
            byte* basePtr = (byte*)dataPtr;
            int blockAlign = fmt.BlockAlign > 0 ? fmt.BlockAlign : ch * (fmt.BitsPerSample / 8);

            for (int i = 0; i < frames; i++)
            {
                byte* fPtr = basePtr + i * blockAlign;
                float l = ReadSample(fPtr, fmt.BitsPerSample, fmt.IsFloat);
                float r = ch >= 2 ? ReadSample(fPtr + (fmt.BitsPerSample / 8), fmt.BitsPerSample, fmt.IsFloat) : l;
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

        private void ProcessBuiltinDsp(DspStage st, float[] inL, float[] inR, float[] outL, float[] outR, int frames)
        {
            switch (st.ProcessorType)
            {
                case "Gain":
                    Array.Copy(inL, outL, frames);
                    Array.Copy(inR, outR, frames);
                    return;

                case "StereoWidth":
                    {
                        float width = Math.Clamp(1f + ((st.WetDry - 0.5f) * 2f), 0f, 2f);
                        for (int i = 0; i < frames; i++)
                        {
                            float mid = 0.5f * (inL[i] + inR[i]);
                            float side = 0.5f * (inL[i] - inR[i]) * width;
                            outL[i] = mid + side;
                            outR[i] = mid - side;
                        }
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
                        int srInt = Math.Max(8000, _sampleRate);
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
            public int BlockAlign;
            public int BitsPerSample;
            public bool IsFloat;
        }

        private static NativeFmtInfo ParseWaveFormat(IntPtr ptr)
        {
            ushort tag = (ushort)Marshal.ReadInt16(ptr, 0);
            ushort ch = (ushort)Marshal.ReadInt16(ptr, 2);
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
            return new NativeFmtInfo { Channels = ch, BlockAlign = align, BitsPerSample = bits, IsFloat = isFloat };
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
                    catch { }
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
