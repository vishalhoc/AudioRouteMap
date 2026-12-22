using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

using AudioRouteMap.Services;

namespace AudioRouteMap.Native;

/// <summary>
/// Pure C# x64 Steinberg IASIO real-time host engine (zero external SDKs).
/// Supports native exclusive ASIOCreateBuffers + ASIOStart + bufferSwitch streaming
/// for Voicemeeter Insert Virtual ASIO (22ch), Potato Insert Virtual ASIO (34ch),
/// Virtual/AUX/VAIO3 ASIO, and hardware x64 ASIO drivers — just like Cantabile.
/// </summary>
internal sealed unsafe class AsioHostEngine : IDisposable
{
    private const uint CLSCTX_INPROC_SERVER = 0x1;
    private const int ASE_OK = 0;
    private const int ASE_SUCCESS = 0x3f4847a0;

    // ASIO sample types (Steinberg ASIO SDK)
    private const int ASIOSTInt16LSB = 16;
    private const int ASIOSTInt24LSB = 17;
    private const int ASIOSTInt32LSB = 18;
    private const int ASIOSTFloat32LSB = 19;
    private const int ASIOSTFloat64LSB = 20;
    private const int ASIOSTInt32LSB16 = 24;
    private const int ASIOSTInt32LSB18 = 25;
    private const int ASIOSTInt32LSB20 = 26;
    private const int ASIOSTInt32LSB24 = 27;

    // ASIO message selectors
    private const int kAsioSelectorSupported = 1;
    private const int kAsioEngineVersion = 2;
    private const int kAsioResetRequest = 3;
    private const int kAsioBufferSizeChange = 4;
    private const int kAsioResyncRequest = 5;
    private const int kAsioLatenciesChanged = 6;
    private const int kAsioSupportsTimeInfo = 7;

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(ref Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, ref Guid riid, out IntPtr ppv);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDesktopWindow();

    [DllImport("user32.dll")]
    private static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref MSG lpMsg);

    [DllImport("avrt.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr AvSetMmThreadCharacteristicsW(string taskName, out uint taskIndex);

    [DllImport("avrt.dll")]
    private static extern bool AvRevertMmThreadCharacteristics(IntPtr avrtHandle);

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AsioChannelInfo
    {
        public int Channel;
        public int IsInput;
        public int IsActive;
        public int ChannelGroup;
        public int SampleType;
        public fixed byte Name[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AsioBufferInfo
    {
        public int IsInput;
        public int ChannelNum;
        public IntPtr Buffer0;
        public IntPtr Buffer1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AsioCallbacks
    {
        public IntPtr BufferSwitch;
        public IntPtr SampleRateDidChange;
        public IntPtr AsioMessage;
        public IntPtr BufferSwitchTimeInfo;
    }

    // IASIO x64 COM vtable delegates (after IUnknown 0=QI, 1=AddRef, 2=Release)
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ReleaseFn(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int InitFn(IntPtr self, IntPtr sysHandle);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void GetErrorMessageFn(IntPtr self, IntPtr msgBuf);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int StartFn(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int StopFn(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetChannelsFn(IntPtr self, out int numInputChannels, out int numOutputChannels);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetLatenciesFn(IntPtr self, out int inputLatency, out int outputLatency);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetBufferSizeFn(IntPtr self, out int minSize, out int maxSize, out int preferredSize, out int granularity);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetSampleRateFn(IntPtr self, out double sampleRate);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetChannelInfoFn(IntPtr self, ref AsioChannelInfo info);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateBuffersFn(IntPtr self, AsioBufferInfo* bufferInfos, int numChannels, int bufferSize, ref AsioCallbacks callbacks);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DisposeBuffersFn(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int OutputReadyFn(IntPtr self);

    // Host callback delegates (must remain GC-rooted while driver is active)
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void BufferSwitchCb(int doubleBufferIndex, int directProcess);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SampleRateDidChangeCb(double sRate);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int AsioMessageCb(int selector, int value, IntPtr message, IntPtr opt);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr BufferSwitchTimeInfoCb(IntPtr timeInfo, int doubleBufferIndex, int directProcess);

    private static T GetVtbl<T>(IntPtr obj, int slot) where T : Delegate
    {
        IntPtr* vtbl = *(IntPtr**)obj;
        return Marshal.GetDelegateForFunctionPointer<T>(vtbl[slot]);
    }

    private readonly string _clsidStr;
    private readonly int[] _inChIndices;
    private readonly int[] _outChIndices;
    private readonly int _preferredBufOverride;
    private readonly Action<float[][], float[][], int> _processMulti;

    private BufferSwitchCb? _cbBufferSwitch;
    private SampleRateDidChangeCb? _cbSampleRate;
    private AsioMessageCb? _cbMessage;
    private BufferSwitchTimeInfoCb? _cbTimeInfo;

    private Thread? _staThread;
    private readonly ManualResetEventSlim _stopEvt = new(false);
    private volatile bool _isRunning;
    private volatile bool _disposed;
    private IntPtr _pAsio;
    private OutputReadyFn? _outputReadyFn;
    private AsioBufferInfo[] _bufInfos = Array.Empty<AsioBufferInfo>();
    private int[] _bufSampleTypes = Array.Empty<int>();
    private int[] _inBufSlots = Array.Empty<int>();
    private int[] _outBufSlots = Array.Empty<int>();
    private float[][] _inBuffers = Array.Empty<float[]>();
    private float[][] _outBuffers = Array.Empty<float[]>();

    private volatile bool _resetRequested;
    public event Action<int>? SampleRateChanged;
    public event Action? ResetRequested;

    public int SampleRate { get; private set; } = 44100;
    public int BufferFrames { get; private set; } = 512;
    public int InputLatencyFrames { get; private set; }
    public int OutputLatencyFrames { get; private set; }
    public double LatencyMs { get; private set; }
    public bool IsRunning => _isRunning;
    public long CallbackCount => Interlocked.Read(ref _callbackCount);
    public float InputPeak => Volatile.Read(ref _inPeak);
    public float OutputPeak => Volatile.Read(ref _outPeak);
    public double CpuPct => Volatile.Read(ref _cpuPct);
    public string LastError { get; private set; } = "";
    public string SampleTypeInfo { get; private set; } = "";

    private long _callbackCount;
    private long _callbackErrors;
    public long CallbackErrorCount => Interlocked.Read(ref _callbackErrors);
    private float _inPeak;
    private float _outPeak;
    private double _cpuPct;
    private readonly Stopwatch _cpuSw = new();

    public AsioHostEngine(
        string clsidStr,
        int inChL, int inChR,
        int outChL, int outChR,
        Action<float[], float[], float[], float[], int> processBlock)
        : this(
            clsidStr,
            new[] { Math.Max(0, inChL), Math.Max(0, inChR) },
            new[] { Math.Max(0, outChL), Math.Max(0, outChR) },
            (ins, outs, n) => processBlock(ins[0], ins.Length > 1 ? ins[1] : ins[0], outs[0], outs.Length > 1 ? outs[1] : outs[0], n),
            0)
    {
    }

    public AsioHostEngine(
        string clsidStr,
        int[] inChIndices,
        int[] outChIndices,
        Action<float[][], float[][], int> processMulti,
        int preferredBufOverride = 0)
    {
        _clsidStr = clsidStr;
        _inChIndices = (inChIndices != null && inChIndices.Length > 0)
            ? inChIndices.Select(c => Math.Max(0, c)).ToArray()
            : new[] { 0, 1 };
        _outChIndices = (outChIndices != null && outChIndices.Length > 0)
            ? outChIndices.Select(c => Math.Max(0, c)).ToArray()
            : new[] { 0, 1 };
        _processMulti = processMulti;
        _preferredBufOverride = preferredBufOverride > 0 ? preferredBufOverride : 0;
    }

    public (bool ok, int sampleRate, int bufferFrames, string error) ProbeInfoOnly()
    {
        var probe = AsioChannelProbe.ProbeCached(_clsidStr);
        if (!probe.Ok)
            return (false, 0, 0, probe.Error);
        int sr = probe.SampleRate >= 8000 ? (int)Math.Round(probe.SampleRate) : 44100;
        int buf = probe.PreferredBuffer >= 32 ? probe.PreferredBuffer : 512;
        return (true, sr, buf, "");
    }

    public (bool ok, string error) Start()
    {
        if (!Guid.TryParse(_clsidStr.Trim(), out Guid clsid))
            return (false, $"Invalid ASIO CLSID '{_clsidStr}'.");

        using var ready = new ManualResetEventSlim(false);
        string initErr = "";

        _cbBufferSwitch = OnBufferSwitch;
        _cbSampleRate = OnSampleRateDidChange;
        _cbMessage = OnAsioMessage;
        _cbTimeInfo = OnBufferSwitchTimeInfo;

        _staThread = new Thread(() =>
        {
            IntPtr avrtHandle = IntPtr.Zero;
            IntPtr pAsio = IntPtr.Zero;
            bool buffersCreated = false;
            bool started = false;
            try
            {
                Guid iid = clsid;
                int hr = CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_INPROC_SERVER, ref iid, out pAsio);
                if (hr != 0 || pAsio == IntPtr.Zero)
                {
                    initErr = $"ASIO CoCreateInstance failed (0x{hr:X8}).";
                    return;
                }
                _pAsio = pAsio;

                if (GetVtbl<InitFn>(pAsio, 3)(pAsio, GetDesktopWindow()) == 0)
                {
                    initErr = ReadDriverError(pAsio, "ASIO init() failed — driver may be in use by another ASIO host (e.g. Cantabile/DAW).");
                    return;
                }

                if (GetVtbl<GetChannelsFn>(pAsio, 9)(pAsio, out int inCount, out int outCount) != ASE_OK)
                {
                    initErr = ReadDriverError(pAsio, "ASIO getChannels() failed.");
                    return;
                }

                for (int i = 0; i < _inChIndices.Length; i++)
                {
                    if (_inChIndices[i] >= inCount)
                        _inChIndices[i] = Math.Clamp(_inChIndices[i], 0, Math.Max(0, inCount - 1));
                }
                for (int i = 0; i < _outChIndices.Length; i++)
                {
                    if (_outChIndices[i] >= outCount)
                        _outChIndices[i] = Math.Clamp(_outChIndices[i], 0, Math.Max(0, outCount - 1));
                }

                if (GetVtbl<GetSampleRateFn>(pAsio, 13)(pAsio, out double sr) == ASE_OK && double.IsFinite(sr) && sr >= 8000)
                    SampleRate = (int)Math.Round(sr);

                if (GetVtbl<GetBufferSizeFn>(pAsio, 11)(pAsio, out int minB, out int maxB, out int prefB, out _) == ASE_OK)
                {
                    int targetBuf = _preferredBufOverride > 0 ? _preferredBufOverride : (prefB > 0 ? prefB : 512);
                    BufferFrames = Math.Clamp(targetBuf, Math.Max(32, minB), Math.Max(64, maxB));
                }

                // Deduplicate physical ASIO buffer slots so each requested hardware/virtual channel opens exactly once!
                var reqList = new List<(bool isIn, int ch)>();
                var slotMap = new Dictionary<(bool, int), int>();
                int EnsureSlot(bool isIn, int ch)
                {
                    if (slotMap.TryGetValue((isIn, ch), out int ex)) return ex;
                    int idx = reqList.Count;
                    reqList.Add((isIn, ch));
                    slotMap[(isIn, ch)] = idx;
                    return idx;
                }

                _inBufSlots = new int[_inChIndices.Length];
                for (int i = 0; i < _inChIndices.Length; i++)
                    _inBufSlots[i] = EnsureSlot(true, _inChIndices[i]);

                _outBufSlots = new int[_outChIndices.Length];
                for (int i = 0; i < _outChIndices.Length; i++)
                    _outBufSlots[i] = EnsureSlot(false, _outChIndices[i]);

                _bufInfos = new AsioBufferInfo[reqList.Count];
                _bufSampleTypes = new int[reqList.Count];
                var getInfo = GetVtbl<GetChannelInfoFn>(pAsio, 18);

                for (int i = 0; i < reqList.Count; i++)
                {
                    _bufInfos[i] = new AsioBufferInfo
                    {
                        IsInput = reqList[i].isIn ? 1 : 0,
                        ChannelNum = reqList[i].ch
                    };
                    var info = new AsioChannelInfo { Channel = reqList[i].ch, IsInput = reqList[i].isIn ? 1 : 0 };
                    _bufSampleTypes[i] = (getInfo(pAsio, ref info) == ASE_OK) ? info.SampleType : ASIOSTInt32LSB;
                }

                SampleTypeInfo = $"inType={_bufSampleTypes[_inBufSlots[0]]} outType={_bufSampleTypes[_outBufSlots[0]]} ({_inChIndices.Length}in/{_outChIndices.Length}out)";

                // Pre-allocate zero-GC DSP block buffers for ALL active channels
                _inBuffers = new float[_inChIndices.Length][];
                for (int i = 0; i < _inChIndices.Length; i++) _inBuffers[i] = new float[BufferFrames];
                _outBuffers = new float[_outChIndices.Length][];
                for (int i = 0; i < _outChIndices.Length; i++) _outBuffers[i] = new float[BufferFrames];

                var cbs = new AsioCallbacks
                {
                    BufferSwitch = Marshal.GetFunctionPointerForDelegate(_cbBufferSwitch),
                    SampleRateDidChange = Marshal.GetFunctionPointerForDelegate(_cbSampleRate),
                    AsioMessage = Marshal.GetFunctionPointerForDelegate(_cbMessage),
                    BufferSwitchTimeInfo = Marshal.GetFunctionPointerForDelegate(_cbTimeInfo)
                };

                fixed (AsioBufferInfo* pBuf = _bufInfos)
                {
                    int cbRes = GetVtbl<CreateBuffersFn>(pAsio, 19)(pAsio, pBuf, _bufInfos.Length, BufferFrames, ref cbs);
                    if (cbRes != ASE_OK)
                    {
                        initErr = ReadDriverError(pAsio, $"ASIO createBuffers() failed (err={cbRes}). Driver may be busy.");
                        return;
                    }
                    buffersCreated = true;
                }

                try
                {
                    if (GetVtbl<GetLatenciesFn>(pAsio, 10)(pAsio, out int inLat, out int outLat) == ASE_OK)
                    {
                        InputLatencyFrames = inLat;
                        OutputLatencyFrames = outLat;
                        LatencyMs = (inLat + outLat) * 1000.0 / Math.Max(8000, SampleRate);
                    }
                    else
                    {
                        LatencyMs = (BufferFrames * 2000.0) / Math.Max(8000, SampleRate);
                    }
                }
                catch
                {
                    LatencyMs = (BufferFrames * 2000.0) / Math.Max(8000, SampleRate);
                }

                try { _outputReadyFn = GetVtbl<OutputReadyFn>(pAsio, 23); } catch (Exception ex) { AppLog.Trace("AsioHostEngine#1", ex); }
                try { uint mmIdx = 0; avrtHandle = AvSetMmThreadCharacteristicsW("Pro Audio", out mmIdx); } catch (Exception ex) { AppLog.Trace("AsioHostEngine#2", ex); }

                int stRes = GetVtbl<StartFn>(pAsio, 7)(pAsio);
                if (stRes != ASE_OK)
                {
                    initErr = ReadDriverError(pAsio, $"ASIO start() failed (err={stRes}).");
                    return;
                }
                started = true;
                _isRunning = true;
                ready.Set();

                // Pump Windows messages on the ASIO STA thread until stopped
                while (!_stopEvt.IsSet)
                {
                    while (PeekMessage(out MSG msg, IntPtr.Zero, 0, 0, 1))
                    {
                        TranslateMessage(ref msg);
                        DispatchMessage(ref msg);
                    }
                    if (_resetRequested)
                    {
                        _resetRequested = false;
                        try { ResetRequested?.Invoke(); } catch (Exception ex) { AppLog.Trace("AsioHostEngine#3", ex); }
                    }
                    _stopEvt.Wait(50);
                }
            }
            catch (Exception ex)
            {
                initErr = ex.Message;
                LastError = ex.Message;
            }
            finally
            {
                _isRunning = false;
                if (!ready.IsSet) ready.Set();
                if (pAsio != IntPtr.Zero)
                {
                    if (started) try { GetVtbl<StopFn>(pAsio, 8)(pAsio); } catch (Exception ex) { AppLog.Trace("AsioHostEngine#4", ex); }
                    if (buffersCreated) try { GetVtbl<DisposeBuffersFn>(pAsio, 20)(pAsio); } catch (Exception ex) { AppLog.Trace("AsioHostEngine#5", ex); }
                    try { GetVtbl<ReleaseFn>(pAsio, 2)(pAsio); } catch (Exception ex) { AppLog.Trace("AsioHostEngine#6", ex); }
                }
                _pAsio = IntPtr.Zero;
                _outputReadyFn = null;
                if (avrtHandle != IntPtr.Zero) try { AvRevertMmThreadCharacteristics(avrtHandle); } catch (Exception ex) { AppLog.Trace("AsioHostEngine#7", ex); }
            }
        })
        {
            IsBackground = true,
            Name = "AudioRouteMap Native ASIO Host",
            Priority = ThreadPriority.Highest
        };
        _staThread.SetApartmentState(ApartmentState.STA);
        _staThread.Start();

        ready.Wait(4000);
        if (!string.IsNullOrEmpty(initErr) || !_isRunning)
        {
            LastError = string.IsNullOrEmpty(initErr) ? "ASIO host timed out during startup." : initErr;
            _stopEvt.Set();
            _staThread?.Join(1500);
            return (false, LastError);
        }
        return (true, "");
    }

    private void OnBufferSwitch(int doubleBufferIndex, int directProcess)
    {
        if (_disposed || !_isRunning) return;
        Interlocked.Increment(ref _callbackCount);
        int idx = doubleBufferIndex & 1;
        int n = BufferFrames;
        if (n <= 0 || _bufInfos.Length == 0) return;

        _cpuSw.Restart();
        try
        {
            float inPk = 0f;
            for (int c = 0; c < _inBufSlots.Length; c++)
            {
                int slot = _inBufSlots[c];
                IntPtr pIn = idx == 0 ? _bufInfos[slot].Buffer0 : _bufInfos[slot].Buffer1;
                float[] dst = _inBuffers[c];
                UnpackChannel(pIn, _bufSampleTypes[slot], dst, n);
                for (int i = 0; i < n; i++)
                {
                    float a = MathF.Abs(dst[i]);
                    if (a > inPk) inPk = a;
                }
            }
            float prevIn = Volatile.Read(ref _inPeak);
            Volatile.Write(ref _inPeak, inPk > prevIn ? inPk : prevIn * 0.88f);

            _processMulti(_inBuffers, _outBuffers, n);

            float outPk = 0f;
            for (int c = 0; c < _outBufSlots.Length; c++)
            {
                int slot = _outBufSlots[c];
                float[] src = _outBuffers[c];
                for (int i = 0; i < n; i++)
                {
                    float a = MathF.Abs(src[i]);
                    if (a > outPk) outPk = a;
                }
                IntPtr pOut = idx == 0 ? _bufInfos[slot].Buffer0 : _bufInfos[slot].Buffer1;
                // Only write once per unique physical output slot
                bool alreadyWrote = false;
                for (int p = 0; p < c; p++)
                    if (_outBufSlots[p] == slot) { alreadyWrote = true; break; }
                if (!alreadyWrote)
                    PackChannel(src, pOut, _bufSampleTypes[slot], n);
            }
            float prevOut = Volatile.Read(ref _outPeak);
            Volatile.Write(ref _outPeak, outPk > prevOut ? outPk : prevOut * 0.88f);

            IntPtr pAsio = _pAsio;
            var outReady = _outputReadyFn;
            if (pAsio != IntPtr.Zero && outReady != null)
            {
                try { outReady(pAsio); } catch { Interlocked.Increment(ref _callbackErrors); }
            }
        }
        catch { Interlocked.Increment(ref _callbackErrors); }
        finally
        {
            _cpuSw.Stop();
            double blockMs = n * 1000.0 / Math.Max(8000, SampleRate);
            double pct = blockMs > 0 ? (_cpuSw.Elapsed.TotalMilliseconds / blockMs) * 100.0 : 0.0;
            double oldCpu = Volatile.Read(ref _cpuPct);
            Volatile.Write(ref _cpuPct, oldCpu * 0.85 + Math.Clamp(pct, 0.0, 100.0) * 0.15);
        }
    }

    private IntPtr OnBufferSwitchTimeInfo(IntPtr timeInfo, int doubleBufferIndex, int directProcess)
    {
        OnBufferSwitch(doubleBufferIndex, directProcess);
        return IntPtr.Zero;
    }

    private void OnSampleRateDidChange(double sRate)
    {
        if (double.IsFinite(sRate) && sRate >= 8000)
        {
            int nextSr = (int)Math.Round(sRate);
            if (nextSr != SampleRate)
            {
                SampleRate = nextSr;
                try { SampleRateChanged?.Invoke(nextSr); } catch (Exception ex) { AppLog.Trace("AsioHostEngine#10", ex); }
            }
        }
    }

    private int OnAsioMessage(int selector, int value, IntPtr message, IntPtr opt)
    {
        switch (selector)
        {
            case kAsioSelectorSupported:
                return (value == kAsioSelectorSupported || value == kAsioEngineVersion || value == kAsioResetRequest || value == kAsioBufferSizeChange || value == kAsioResyncRequest || value == kAsioLatenciesChanged) ? 1 : 0;
            case kAsioEngineVersion:
                return 2;
            case kAsioResetRequest:
            case kAsioResyncRequest:
                _resetRequested = true;
                return 1;
            case kAsioBufferSizeChange:
                _resetRequested = true;
                return 1;
            case kAsioLatenciesChanged:
                return 1;
            case kAsioSupportsTimeInfo:
                return 0;
            default:
                return 0;
        }
    }

    private static void UnpackChannel(IntPtr src, int sampleType, float[] dst, int frames)
    {
        if (src == IntPtr.Zero)
        {
            Array.Clear(dst, 0, frames);
            return;
        }
        switch (sampleType)
        {
            case ASIOSTFloat32LSB:
            {
                float* p = (float*)src;
                for (int i = 0; i < frames; i++) dst[i] = p[i];
                break;
            }
            case ASIOSTFloat64LSB:
            {
                double* p = (double*)src;
                for (int i = 0; i < frames; i++) dst[i] = (float)p[i];
                break;
            }
            case ASIOSTInt16LSB:
            {
                short* p = (short*)src;
                const float inv = 1f / 32768f;
                for (int i = 0; i < frames; i++) dst[i] = p[i] * inv;
                break;
            }
            case ASIOSTInt24LSB:
            {
                byte* p = (byte*)src;
                const float inv = 1f / 8388608f;
                for (int i = 0; i < frames; i++)
                {
                    int v = p[i * 3] | (p[i * 3 + 1] << 8) | ((sbyte)p[i * 3 + 2] << 16);
                    dst[i] = v * inv;
                }
                break;
            }
            case ASIOSTInt32LSB16:
            {
                int* p = (int*)src;
                const float inv = 1f / 32768f;
                for (int i = 0; i < frames; i++) dst[i] = p[i] * inv;
                break;
            }
            case ASIOSTInt32LSB18:
            {
                int* p = (int*)src;
                const float inv = 1f / 131072f;
                for (int i = 0; i < frames; i++) dst[i] = p[i] * inv;
                break;
            }
            case ASIOSTInt32LSB20:
            {
                int* p = (int*)src;
                const float inv = 1f / 524288f;
                for (int i = 0; i < frames; i++) dst[i] = p[i] * inv;
                break;
            }
            case ASIOSTInt32LSB24:
            {
                int* p = (int*)src;
                const float inv = 1f / 8388608f;
                for (int i = 0; i < frames; i++) dst[i] = p[i] * inv;
                break;
            }
            case ASIOSTInt32LSB:
            default:
            {
                int* p = (int*)src;
                const float inv = 1f / 2147483648f;
                for (int i = 0; i < frames; i++) dst[i] = p[i] * inv;
                break;
            }
        }
    }

    private static void PackChannel(float[] src, IntPtr dst, int sampleType, int frames)
    {
        if (dst == IntPtr.Zero) return;
        switch (sampleType)
        {
            case ASIOSTFloat32LSB:
            {
                float* p = (float*)dst;
                for (int i = 0; i < frames; i++) p[i] = Math.Clamp(src[i], -1f, 1f);
                break;
            }
            case ASIOSTFloat64LSB:
            {
                double* p = (double*)dst;
                for (int i = 0; i < frames; i++) p[i] = Math.Clamp(src[i], -1f, 1f);
                break;
            }
            case ASIOSTInt16LSB:
            {
                short* p = (short*)dst;
                for (int i = 0; i < frames; i++) p[i] = (short)Math.Clamp(src[i] * 32767f, -32768f, 32767f);
                break;
            }
            case ASIOSTInt24LSB:
            {
                byte* p = (byte*)dst;
                for (int i = 0; i < frames; i++)
                {
                    int v = (int)Math.Clamp(src[i] * 8388607f, -8388608f, 8388607f);
                    p[i * 3] = (byte)(v & 0xFF);
                    p[i * 3 + 1] = (byte)((v >> 8) & 0xFF);
                    p[i * 3 + 2] = (byte)((v >> 16) & 0xFF);
                }
                break;
            }
            case ASIOSTInt32LSB16:
            {
                int* p = (int*)dst;
                for (int i = 0; i < frames; i++) p[i] = (int)Math.Clamp(src[i] * 32767f, -32768f, 32767f);
                break;
            }
            case ASIOSTInt32LSB18:
            {
                int* p = (int*)dst;
                for (int i = 0; i < frames; i++) p[i] = (int)Math.Clamp(src[i] * 131071f, -131072f, 131071f);
                break;
            }
            case ASIOSTInt32LSB20:
            {
                int* p = (int*)dst;
                for (int i = 0; i < frames; i++) p[i] = (int)Math.Clamp(src[i] * 524287f, -524288f, 524287f);
                break;
            }
            case ASIOSTInt32LSB24:
            {
                int* p = (int*)dst;
                for (int i = 0; i < frames; i++) p[i] = (int)Math.Clamp(src[i] * 8388607f, -8388608f, 8388607f);
                break;
            }
            case ASIOSTInt32LSB:
            default:
            {
                int* p = (int*)dst;
                for (int i = 0; i < frames; i++) p[i] = (int)Math.Clamp((double)src[i] * 2147483647.0, -2147483648.0, 2147483647.0);
                break;
            }
        }
    }

    private static string ReadDriverError(IntPtr pAsio, string fallback)
    {
        IntPtr mem = Marshal.AllocHGlobal(128);
        try
        {
            Marshal.WriteByte(mem, 0, 0);
            GetVtbl<GetErrorMessageFn>(pAsio, 6)(pAsio, mem);
            string? msg = Marshal.PtrToStringAnsi(mem)?.Trim();
            return string.IsNullOrEmpty(msg) ? fallback : $"{fallback} ({msg})";
        }
        catch { return fallback; }
        finally { Marshal.FreeHGlobal(mem); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stopEvt.Set();
        try { _staThread?.Join(2000); } catch (Exception ex) { AppLog.Trace("AsioHostEngine#11", ex); }
        _stopEvt.Dispose();
    }
}
