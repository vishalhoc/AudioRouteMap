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
                result[node.Id] = pipe.GetSnapshot();
            }
            else if (_lastStates.TryGetValue(node.Id, out var last))
            {
                result[node.Id] = new PluginRuntimeState
                {
                    IsRunning = false,
                    Status = last.Status,
                    Error = last.Error,
                    HasEditor = node.Kind.Equals("VST2", StringComparison.OrdinalIgnoreCase),
                    EffectName = last.EffectName,
                    VendorName = last.VendorName,
                    NumInputs = last.NumInputs,
                    NumOutputs = last.NumOutputs,
                    NumParams = last.NumParams
                };
            }
            else
            {
                bool isVst3 = node.Kind.Equals("VST3", StringComparison.OrdinalIgnoreCase);
                result[node.Id] = new PluginRuntimeState
                {
                    IsRunning = false,
                    Status = isVst3 ? "VST3_UNSUPPORTED" : "STOPPED",
                    Error = isVst3 ? "VST3 hosting requires a separate Steinberg C++ SDK bridge. Load the VST2 (.dll) version for live processing." : "",
                    HasEditor = node.Kind.Equals("VST2", StringComparison.OrdinalIgnoreCase)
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

            if (node.Kind.Equals("VST3", StringComparison.OrdinalIgnoreCase))
            {
                const string msg = "VST3 binaries are discovery-only in v1.5.0. Please add the VST2 (.dll) build (e.g. Bass XXL.dll) for live real-time DSP.";
                _lastStates[pluginId] = new PluginRuntimeState { Status = "VST3_UNSUPPORTED", Error = msg };
                return (false, msg);
            }

            // Stop existing instance for this plugin (or overlapping chain)
            StopPipelineInternal(pluginId);

            // Resolve endpoints (including Voicemeeter bus hints & helpful diagnostics)
            var (inOk, inEpId, inName, inIsLoopback, inErr) = ResolveInputEndpoint(node.InputSourceId);
            if (!inOk)
            {
                _lastStates[pluginId] = new PluginRuntimeState { Status = "ERROR", Error = inErr };
                return (false, inErr);
            }

            var (outOk, outEpId, outName, outErr) = ResolveOutputEndpoint(node.OutputTargetId);
            if (!outOk)
            {
                _lastStates[pluginId] = new PluginRuntimeState { Status = "ERROR", Error = outErr };
                return (false, outErr);
            }

            if (inIsLoopback && string.Equals(inEpId, outEpId, StringComparison.OrdinalIgnoreCase))
            {
                const string msg = "Feedback loop blocked: Input and Output cannot be the same Render endpoint when using WASAPI Loopback.";
                _lastStates[pluginId] = new PluginRuntimeState { Status = "ERROR", Error = msg };
                return (false, msg);
            }

            var pipe = new PluginPipeline(node, inEpId, inName, inIsLoopback, outEpId, outName);
            var (ok, err) = pipe.Start();
            if (!ok)
            {
                pipe.Dispose();
                _lastStates[pluginId] = new PluginRuntimeState { Status = "ERROR", Error = err, ResolvedInputName = inName, ResolvedOutputName = outName };
                return (false, err);
            }

            _pipelines[pluginId] = pipe;
            _lastStates[pluginId] = pipe.GetSnapshot();
            return (true, $"LIVE DSP started: {node.Name} ({inName} → {outName})");
        }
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

        var snap = pipe.GetSnapshot();
        pipe.Dispose();
        _lastStates[pluginId] = new PluginRuntimeState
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
            .Where(n => n.Enabled && !n.Kind.Equals("VST3", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (nodes.Count == 0)
            return (false, "No startable VST2 or Built-in DSP plugin nodes configured.");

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
            pipe.UpdateLiveParams(updated);
        }
    }

    public (bool ok, string message) OpenPluginEditor(string pluginId)
    {
        // Auto-start pipeline if not already running? Only if validly wired, otherwise open standalone preview host?
        // Better: start pipeline if stopped so tweaks in GUI are heard immediately!
        if (!_pipelines.TryGetValue(pluginId, out var pipe))
        {
            var node = SettingsService.Current.PluginNodes.FirstOrDefault(n => n.Id == pluginId);
            if (node == null) return (false, "Plugin node not found.");
            if (!node.Kind.Equals("VST2", StringComparison.OrdinalIgnoreCase))
                return (false, "Native GUI editor is only available for VST2 (.dll) plugins.");

            var startRes = StartPipeline(pluginId);
            if (!startRes.ok)
                return (false, $"Start the engine first (needs valid Input & Output Render endpoints). {startRes.message}");

            if (!_pipelines.TryGetValue(pluginId, out pipe))
                return (false, "Engine failed to initialize.");
        }

        return pipe.OpenEditor();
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
            return (false, "", "", false, "Serial plugin-to-plugin chaining from another plugin input requires wiring this node's Input directly to a Windows endpoint in v1.5.0.");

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
            return (false, "", "", "Route the final plugin node's Output directly to a Windows Render endpoint (e.g. CABLE Input or Voicemeeter In 1).");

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
    // Per-plugin isolated real-time WASAPI + DSP pipeline
    // -------------------------------------------------------------------------
    private sealed class PluginPipeline : IDisposable
    {
        private readonly string _nodeId;
        private readonly string _nodeName;
        private readonly string _kind;
        private readonly string _pluginPath;
        private readonly string _processorType;
        private readonly string _initialChunk;
        private readonly string _inEpId;
        private readonly string _inName;
        private readonly bool _inIsLoopback;
        private readonly string _outEpId;
        private readonly string _outName;

        // Live mutable DSP params (atomically read on audio thread)
        private volatile bool _bypassed;
        private float _gainLin = 1f;
        private float _wetDry = 1f;
        private float _thresholdDb = -12f;
        private float _ratio = 4f;

        // Telemetry (atomically written on audio thread)
        private volatile bool _isRunning;
        private float _inPeak;
        private float _outPeak;
        private int _sampleRate = DefaultSampleRate;
        private int _bufferFrames = DefaultBlockFrames;
        private double _latencyMs;
        private double _cpuPct;
        private int _xruns;
        private string _lastError = "";

        private Thread? _thread;
        private readonly ManualResetEventSlim _stopEvent = new(false);
        private Vst2Host? _vstHost;
        private volatile bool _isDisposed;

        // Lock-free SPSC ring buffer (stereo planar float32)
        private readonly float[] _ringL = new float[RingCapacity];
        private readonly float[] _ringR = new float[RingCapacity];
        private int _writePos;
        private int _readPos;

        // Built-in DSP state & cached EQ coefficients (recomputed only when sample rate changes)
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

        private float _envFollower;
        private int _eqCachedSr;
        private double _lb0, _lb1, _lb2, _la1, _la2;
        private double _hb0, _hb1, _hb2, _ha1, _ha2;
        private double _eqLowX1, _eqLowX2, _eqLowY1, _eqLowY2;
        private double _eqLowRx1, _eqLowRx2, _eqLowRy1, _eqLowRy2;
        private double _eqHighX1, _eqHighX2, _eqHighY1, _eqHighY2;
        private double _eqHighRx1, _eqHighRx2, _eqHighRy1, _eqHighRy2;

        public bool IsRunning => _isRunning;

        public PluginPipeline(PluginNodeConfig cfg, string inEpId, string inName, bool inIsLoopback, string outEpId, string outName)
        {
            _nodeId = cfg.Id;
            _nodeName = cfg.Name;
            _kind = cfg.Kind;
            _pluginPath = cfg.PluginPath;
            _processorType = cfg.ProcessorType;
            _initialChunk = cfg.ChunkBase64;
            _inEpId = inEpId;
            _inName = inName;
            _inIsLoopback = inIsLoopback;
            _outEpId = outEpId;
            _outName = outName;
            UpdateLiveParams(cfg);
        }

        public void UpdateLiveParams(PluginNodeConfig cfg)
        {
            _bypassed = cfg.Bypassed || !cfg.Enabled;
            _gainLin = MathF.Pow(10f, Math.Clamp(cfg.GainDb, -60f, 24f) / 20f);
            _wetDry = Math.Clamp(cfg.WetDry, 0f, 1f);
            _thresholdDb = Math.Clamp(cfg.ThresholdDb, -60f, 0f);
            _ratio = Math.Clamp(cfg.Ratio, 1f, 20f);
        }

        public (bool ok, string error) Start()
        {
            // Pre-probe output endpoint sample rate BEFORE loading VST2 DLL to eliminate double-loading!
            int probedSr = ProbeEndpointMixSampleRate(_outEpId);
            if (probedSr >= 44100 && probedSr <= 192000)
                _sampleRate = probedSr;

            // Load VST2 plugin synchronously first so immediate load errors are returned cleanly to UI
            if (_kind.Equals("VST2", StringComparison.OrdinalIgnoreCase))
            {
                _vstHost = new Vst2Host(_pluginPath);
                if (!_vstHost.Load(_sampleRate, DefaultBlockFrames, out string loadErr))
                {
                    _vstHost.Dispose();
                    _vstHost = null;
                    return (false, loadErr);
                }
                if (!string.IsNullOrWhiteSpace(_initialChunk))
                    _vstHost.SetStateBase64(_initialChunk);
            }

            // Probe and initialize WASAPI capture & render synchronously on an MTA worker thread
            using var initDone = new ManualResetEventSlim(false);
            string initErr = "";

            _thread = new Thread(() => RunAudioLoop(initDone, err => initErr = err))
            {
                Name = $"AudioRouteMap DSP [{_nodeName}]",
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

        public (bool ok, string message) OpenEditor()
        {
            if (_vstHost == null)
                return (false, "No VST2 plugin host loaded.");
            return _vstHost.OpenEditor(_nodeName, SaveChunkState);
        }

        private void SaveChunkState(string? state)
        {
            if (string.IsNullOrEmpty(state)) return;
            SettingsService.Update(s =>
            {
                var n = s.PluginNodes.FirstOrDefault(x => x.Id == _nodeId);
                if (n != null) n.ChunkBase64 = state;
            });
        }

        public PluginRuntimeState GetSnapshot()
        {
            return new PluginRuntimeState
            {
                IsRunning = _isRunning,
                Status = !_isRunning
                    ? (string.IsNullOrEmpty(_lastError) ? "STOPPED" : "ERROR")
                    : (_bypassed ? "BYPASSED" : "RUNNING"),
                Error = _lastError,
                InputPeak = Volatile.Read(ref _inPeak),
                OutputPeak = Volatile.Read(ref _outPeak),
                SampleRate = _sampleRate,
                BufferFrames = _bufferFrames,
                LatencyMs = Math.Round(_latencyMs, 1),
                CpuPct = Math.Round(_cpuPct, 2),
                Xruns = Volatile.Read(ref _xruns),
                HasEditor = _vstHost?.HasEditor ?? false,
                NumInputs = _vstHost?.NumInputs ?? 2,
                NumOutputs = _vstHost?.NumOutputs ?? 2,
                NumParams = _vstHost?.NumParams ?? 0,
                EffectName = _vstHost?.EffectName ?? _processorType,
                VendorName = _vstHost?.VendorName ?? "AudioRouteMap DSP",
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

                // Re-prepare VST2 if output sample rate differed from default 48000 Hz
                if (_vstHost != null && _vstHost.SampleRate != targetSr)
                {
                    _vstHost.Dispose();
                    _vstHost = new Vst2Host(_pluginPath);
                    if (!_vstHost.Load(targetSr, DefaultBlockFrames, out string reloadErr))
                        throw new InvalidOperationException(reloadErr);
                    if (!string.IsNullOrWhiteSpace(_initialChunk))
                        _vstHost.SetStateBase64(_initialChunk);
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
                double extraVstMs = _vstHost != null ? (_vstHost.InitialDelaySamples * 1000.0 / targetSr) : 0.0;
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
                double smoothedOutPeak = 0;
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

                    // Keep ring buffer from drifting into huge latency (> ~2560 frames)
                    int available = _writePos - _readPos;
                    int maxQueued = Math.Max((int)renBufFrames * 2, 2048);
                    if (available > maxQueued)
                    {
                        _readPos = _writePos - (int)renBufFrames;
                        Interlocked.Increment(ref _xruns);
                    }

                    // 2. Render frames through VST2 / Built-in DSP
                    if (renClient.GetCurrentPadding(out uint padding) == 0)
                    {
                        int needed = (int)renBufFrames - (int)padding;
                        while (needed > 0)
                        {
                            int chunk = Math.Min(needed, DefaultBlockFrames);
                            available = _writePos - _readPos;

                            // Pull input chunk (zero-pad gracefully if underrun during silence)
                            for (int i = 0; i < chunk; i++)
                            {
                                if (i < available)
                                {
                                    int rp = _readPos & RingMask;
                                    inL[i] = _ringL[rp];
                                    inR[i] = _ringR[rp];
                                    _readPos++;
                                }
                                else
                                {
                                    inL[i] = 0f;
                                    inR[i] = 0f;
                                }
                            }

                            // Process audio chunk
                            bool bypassed = _bypassed;
                            if (bypassed)
                            {
                                Array.Copy(inL, procL, chunk);
                                Array.Copy(inR, procR, chunk);
                            }
                            else if (_vstHost != null)
                            {
                                fixed (float* pInL = inL, pInR = inR, pOutL = procL, pOutR = procR)
                                {
                                    _vstHost.ProcessStereo(pInL, pInR, pOutL, pOutR, chunk);
                                }
                            }
                            else
                            {
                                ProcessBuiltinDsp(inL, inR, procL, procR, chunk);
                            }

                            // Mix Wet/Dry + Output Gain + Safety limiter -> WASAPI Render buffer
                            if (render.GetBuffer((uint)chunk, out IntPtr outPtr) != 0)
                                break;
                            try
                            {
                                float* dst = (float*)outPtr;
                                float wet = (bypassed || _processorType == "StereoWidth") ? (bypassed ? 0f : 1f) : _wetDry;
                                float dry = 1f - wet;
                                float gain = bypassed ? 1f : _gainLin;

                                for (int i = 0; i < chunk; i++)
                                {
                                    float ol = (inL[i] * dry + procL[i] * wet) * gain;
                                    float orr = (inR[i] * dry + procR[i] * wet) * gain;

                                    // Gentle NaN/Inf/runaway protection (zero coloration below 0 dBFS)
                                    if (!float.IsFinite(ol)) ol = 0f;
                                    if (!float.IsFinite(orr)) orr = 0f;
                                    if (ol > 1.0f) ol = MathF.Tanh(ol);
                                    else if (ol < -1.0f) ol = MathF.Tanh(ol);
                                    if (orr > 1.0f) orr = MathF.Tanh(orr);
                                    else if (orr < -1.0f) orr = MathF.Tanh(orr);

                                    float abs = MathF.Max(MathF.Abs(ol), MathF.Abs(orr));
                                    if (abs > smoothedOutPeak) smoothedOutPeak = abs;

                                    dst[i * 2] = ol;
                                    dst[i * 2 + 1] = orr;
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
                        Volatile.Write(ref _inPeak, (float)smoothedInPeak);
                        Volatile.Write(ref _outPeak, (float)smoothedOutPeak);
                        smoothedInPeak *= 0.65;
                        smoothedOutPeak *= 0.65;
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
                Volatile.Write(ref _inPeak, 0f);
                Volatile.Write(ref _outPeak, 0f);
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

        private void ProcessBuiltinDsp(float[] inL, float[] inR, float[] outL, float[] outR, int frames)
        {
            switch (_processorType)
            {
                case "Gain":
                    Array.Copy(inL, outL, frames);
                    Array.Copy(inR, outR, frames);
                    return;

                case "StereoWidth":
                    {
                        float width = Math.Clamp(1f + ((_wetDry - 0.5f) * 2f), 0f, 2f);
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
                        float thresh = MathF.Pow(10f, _thresholdDb / 20f);
                        for (int i = 0; i < frames; i++)
                        {
                            float abs = MathF.Max(MathF.Abs(inL[i]), MathF.Abs(inR[i]));
                            float coef = abs > _envFollower ? 0.08f : 0.002f;
                            _envFollower += (abs - _envFollower) * coef;
                            float g = _envFollower >= thresh ? 1f : Math.Clamp(_envFollower / Math.Max(thresh, 1e-6f), 0f, 1f);
                            outL[i] = inL[i] * g;
                            outR[i] = inR[i] * g;
                        }
                        return;
                    }

                case "Limiter":
                    {
                        float ceiling = MathF.Pow(10f, Math.Clamp(_thresholdDb, -24f, 0f) / 20f);
                        for (int i = 0; i < frames; i++)
                        {
                            float abs = MathF.Max(MathF.Abs(inL[i]), MathF.Abs(inR[i]));
                            float target = abs > ceiling ? (ceiling / abs) : 1f;
                            float coef = target < _envFollower ? 0.5f : 0.005f;
                            _envFollower = _envFollower == 0f ? target : _envFollower + (target - _envFollower) * coef;
                            outL[i] = inL[i] * _envFollower;
                            outR[i] = inR[i] * _envFollower;
                        }
                        return;
                    }

                case "Compressor":
                    {
                        float threshDb = _thresholdDb;
                        float ratio = Math.Max(1f, _ratio);
                        for (int i = 0; i < frames; i++)
                        {
                            float abs = MathF.Max(MathF.Abs(inL[i]), MathF.Abs(inR[i]));
                            float coef = abs > _envFollower ? 0.05f : 0.003f;
                            _envFollower += (abs - _envFollower) * coef;
                            float envDb = 20f * MathF.Log10(MathF.Max(_envFollower, 1e-6f));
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
                        if (_eqCachedSr != srInt)
                        {
                            ComputeLowShelf(120.0, 3.0, srInt, out _lb0, out _lb1, out _lb2, out _la1, out _la2);
                            ComputeHighShelf(6000.0, 1.5, srInt, out _hb0, out _hb1, out _hb2, out _ha1, out _ha2);
                            _eqCachedSr = srInt;
                        }
                        double lb0 = _lb0, lb1 = _lb1, lb2 = _lb2, la1 = _la1, la2 = _la2;
                        double hb0 = _hb0, hb1 = _hb1, hb2 = _hb2, ha1 = _ha1, ha2 = _ha2;
                        for (int i = 0; i < frames; i++)
                        {
                            double xl = inL[i], xr = inR[i];
                            double yl = lb0 * xl + lb1 * _eqLowX1 + lb2 * _eqLowX2 - la1 * _eqLowY1 - la2 * _eqLowY2;
                            _eqLowX2 = _eqLowX1; _eqLowX1 = xl; _eqLowY2 = _eqLowY1; _eqLowY1 = yl;
                            double yr = lb0 * xr + lb1 * _eqLowRx1 + lb2 * _eqLowRx2 - la1 * _eqLowRy1 - la2 * _eqLowRy2;
                            _eqLowRx2 = _eqLowRx1; _eqLowRx1 = xr; _eqLowRy2 = _eqLowRy1; _eqLowRy1 = yr;

                            double ol = hb0 * yl + hb1 * _eqHighX1 + hb2 * _eqHighX2 - ha1 * _eqHighY1 - ha2 * _eqHighY2;
                            _eqHighX2 = _eqHighX1; _eqHighX1 = yl; _eqHighY2 = _eqHighY1; _eqHighY1 = ol;
                            double orr = hb0 * yr + hb1 * _eqHighRx1 + hb2 * _eqHighRx2 - ha1 * _eqHighRy1 - ha2 * _eqHighRy2;
                            _eqHighRx2 = _eqHighRx1; _eqHighRx1 = yr; _eqHighRy2 = _eqHighRy1; _eqHighRy1 = orr;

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
            _vstHost?.StopProcessing();

            // Wait for audio thread to exit cleanly BEFORE saving state or disposing native VST2 host!
            bool joined = _thread == null || _thread.Join(2500);

            if (_vstHost != null)
            {
                try
                {
                    _vstHost.CloseEditorFromAnyThread();
                    if (joined)
                    {
                        string? state = _vstHost.GetStateBase64();
                        SaveChunkState(state);
                    }
                }
                catch { }
            }

            if (joined)
            {
                _vstHost?.Dispose();
                _vstHost = null;
                _stopEvent.Dispose();
            }
        }
    }
}
