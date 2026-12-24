using System.Diagnostics;
using System.Runtime.InteropServices;
using AudioRouteMap.Models;
using AudioRouteMap.Native;

namespace AudioRouteMap.Services;

internal sealed unsafe partial class VstAudioEngine
{
    /// <summary>
    /// Lock-free single-producer single-consumer planar float32 ring buffer (up to 8 channels).
    /// Supports adaptive clock-drift fractional resampling between independent WASAPI/ASIO clocks.
    /// </summary>
    private sealed class MultiChannelRing
    {
        public readonly int Channels;
        private readonly float[][] _bufs;
        private int _writePos;
        private int _readPos;
        private double _fracPos;

        public MultiChannelRing(int channels)
        {
            Channels = Math.Clamp(channels, 1, 8);
            _bufs = new float[Channels][];
            for (int c = 0; c < Channels; c++)
                _bufs[c] = new float[RingCapacity];
        }

        public int Available => Volatile.Read(ref _writePos) - Volatile.Read(ref _readPos);

        public void WriteFrame(ReadOnlySpan<float> sample)
        {
            int wp = _writePos & RingMask;
            for (int c = 0; c < Channels; c++)
                _bufs[c][wp] = c < sample.Length ? sample[c] : (sample.Length > 0 ? sample[0] : 0f);
            Volatile.Write(ref _writePos, _writePos + 1);
        }

        public void WritePlanar(float[][] ins, int inCount, int frames, ref double peak)
        {
            int wp = _writePos;
            for (int i = 0; i < frames; i++)
            {
                int slot = (wp + i) & RingMask;
                for (int c = 0; c < Channels; c++)
                {
                    float v = (c < inCount && ins[c] != null) ? ins[c][i] : (inCount > 0 && ins[0] != null ? ins[0][i] : 0f);
                    float a = MathF.Abs(v);
                    if (a > peak) peak = a;
                    _bufs[c][slot] = v;
                }
            }
            Volatile.Write(ref _writePos, wp + frames);
        }

        public void WriteSilence(int frames)
        {
            int wp = _writePos;
            for (int i = 0; i < frames; i++)
            {
                int slot = (wp + i) & RingMask;
                for (int c = 0; c < Channels; c++) _bufs[c][slot] = 0f;
            }
            Volatile.Write(ref _writePos, wp + frames);
        }

        public int PullResampled(float[][] outs, int frames, double baseRatio, int targetFill, ref int xruns)
        {
            int avail = Volatile.Read(ref _writePos) - _readPos;
            int maxQueued = Math.Max(targetFill * 2, 2048);
            if (avail > maxQueued)
            {
                _readPos = Volatile.Read(ref _writePos) - targetFill;
                avail = targetFill;
                Interlocked.Increment(ref xruns);
            }
            double driftRatio = baseRatio * (1.0 + Math.Clamp((avail - targetFill) / (double)Math.Max(256, targetFill * 4.0), -0.0025, 0.0025));
            double fracPos = _fracPos;
            int outCh = Math.Min(Channels, outs.Length);

            for (int i = 0; i < frames; i++)
            {
                int baseIdx = (int)fracPos;
                if (baseIdx + 1 < avail)
                {
                    float t = (float)(fracPos - baseIdx);
                    int r0 = (_readPos + baseIdx) & RingMask;
                    int r1 = (_readPos + baseIdx + 1) & RingMask;
                    for (int c = 0; c < outCh; c++)
                    {
                        float s0 = _bufs[c][r0];
                        outs[c][i] = s0 + (_bufs[c][r1] - s0) * t;
                    }
                    fracPos += driftRatio;
                }
                else if (baseIdx < avail)
                {
                    int r0 = (_readPos + baseIdx) & RingMask;
                    for (int c = 0; c < outCh; c++)
                        outs[c][i] = _bufs[c][r0];
                    fracPos += 1.0;
                }
                else
                {
                    for (int c = 0; c < outCh; c++)
                        outs[c][i] = 0f;
                }
            }

            int consumed = Math.Min(avail, (int)fracPos);
            _fracPos = Math.Clamp(fracPos - consumed, 0.0, 1.0);
            Volatile.Write(ref _readPos, _readPos + consumed);
            return consumed;
        }
    }

    /// <summary>
    /// True multi-channel stage processor (1..8ch).
    /// Runs native ProcessMulti for >2ch VST2/VST3 plugins; applies Built-in DSP & gain/phase/clip
    /// across ALL active channels (not just L/R).
    /// </summary>
    private static void ProcessStageMulti(
        DspStage st,
        float[][] inBufs, int inCount,
        float[][] procBufs, int outCount,
        int frames, int sampleRate, bool isFinal,
        IntPtr[]? inPtrs = null, IntPtr[]? outPtrs = null)
    {
        if (frames <= 0 || inCount <= 0 || outCount <= 0) return;
        int ch = Math.Min(Math.Max(inCount, outCount), 8);
        bool bypassed = st.Bypassed;
        float inTrim = bypassed ? 1f : st.InputTrimLin;
        bool swapIn = !bypassed && st.SwapInputLR && inCount >= 2;
        bool monoIn = !bypassed && st.MonoSumInput && inCount >= 2;
        float phL = (!bypassed && st.InvertPhaseL) ? -1f : 1f;
        float phR = (!bypassed && st.InvertPhaseR) ? -1f : 1f;

        float sInPk = 0f;
        for (int i = 0; i < frames; i++)
        {
            float l = inBufs[0][i] * inTrim;
            float r = inCount > 1 ? inBufs[1][i] * inTrim : l;
            if (swapIn) { float t = l; l = r; r = t; }
            if (monoIn) { float m = 0.5f * (l + r); l = m; r = m; }
            l *= phL; r *= phR;
            inBufs[0][i] = l;
            if (inCount > 1) inBufs[1][i] = r;
            float a = MathF.Max(MathF.Abs(l), MathF.Abs(r));
            if (a > sInPk) sInPk = a;

            for (int c = 2; c < inCount; c++)
            {
                float v = inBufs[c][i] * inTrim;
                inBufs[c][i] = v;
                float av = MathF.Abs(v);
                if (av > sInPk) sInPk = av;
            }
        }
        float prevIn = Volatile.Read(ref st.InPeak);
        Volatile.Write(ref st.InPeak, sInPk > prevIn ? sInPk : prevIn * 0.85f);

        bool vstHandledExtra = false;
        if (bypassed)
        {
            for (int c = 0; c < outCount; c++)
                Array.Copy(c < inCount ? inBufs[c] : inBufs[0], procBufs[c], frames);
            vstHandledExtra = true;
        }
        else if (st.Vst2 != null)
        {
            if (st.Vst2.NumInputs > 2 || st.Vst2.NumOutputs > 2)
            {
                RunVst2MultiPinned(st.Vst2, inPtrs, inCount, outPtrs, outCount, frames);
                vstHandledExtra = true;
            }
            else
            {
                fixed (float* pInL = inBufs[0], pInR = (inCount > 1 ? inBufs[1] : inBufs[0]), pOutL = procBufs[0], pOutR = (outCount > 1 ? procBufs[1] : procBufs[0]))
                    st.Vst2.ProcessStereo(pInL, pInR, pOutL, pOutR, frames);
            }
        }
        else if (st.Vst3 != null)
        {
            if (st.Vst3.NumInputs > 2 || st.Vst3.NumOutputs > 2)
            {
                RunVst3MultiPinned(st.Vst3, inPtrs, inCount, outPtrs, outCount, frames);
                vstHandledExtra = true;
            }
            else
            {
                fixed (float* pInL = inBufs[0], pInR = (inCount > 1 ? inBufs[1] : inBufs[0]), pOutL = procBufs[0], pOutR = (outCount > 1 ? procBufs[1] : procBufs[0]))
                    st.Vst3.ProcessStereo(pInL, pInR, pOutL, pOutR, frames);
            }
        }
        else
        {
            PluginPipeline.ProcessBuiltinDspShared(st, inBufs[0], inCount > 1 ? inBufs[1] : inBufs[0], procBufs[0], outCount > 1 ? procBufs[1] : procBufs[0], frames, sampleRate);
            // Apply simple per-channel dynamics/gain on extra channels 2..N for Built-in DSP
            if (ch > 2)
            {
                if (st.ProcessorType == "Limiter")
                {
                    float ceilLim = MathF.Pow(10f, Math.Clamp(st.ThresholdDb, -24f, 0f) / 20f);
                    for (int c = 2; c < outCount; c++)
                    {
                        float[] src = c < inCount ? inBufs[c] : inBufs[0];
                        float[] dst = procBufs[c];
                        for (int i = 0; i < frames; i++)
                        {
                            float v = src[i];
                            float av = MathF.Abs(v);
                            dst[i] = av > ceilLim ? v * (ceilLim / av) : v;
                        }
                    }
                    vstHandledExtra = true;
                }
                else if (st.ProcessorType == "Gate")
                {
                    float thresh = MathF.Pow(10f, st.ThresholdDb / 20f);
                    for (int c = 2; c < outCount; c++)
                    {
                        float[] src = c < inCount ? inBufs[c] : inBufs[0];
                        float[] dst = procBufs[c];
                        for (int i = 0; i < frames; i++)
                        {
                            float v = src[i];
                            float av = MathF.Abs(v);
                            dst[i] = av >= thresh ? v : v * (av / Math.Max(thresh, 1e-6f));
                        }
                    }
                    vstHandledExtra = true;
                }
                else if (st.ProcessorType == "Compressor")
                {
                    float threshDb = st.ThresholdDb;
                    float ratio = Math.Max(1f, st.Ratio);
                    for (int c = 2; c < outCount; c++)
                    {
                        float[] src = c < inCount ? inBufs[c] : inBufs[0];
                        float[] dst = procBufs[c];
                        for (int i = 0; i < frames; i++)
                        {
                            float v = src[i];
                            float envDb = 20f * MathF.Log10(MathF.Max(MathF.Abs(v), 1e-6f));
                            float grDb = envDb > threshDb ? -(envDb - threshDb) * (1f - 1f / ratio) : 0f;
                            dst[i] = v * MathF.Pow(10f, grDb / 20f);
                        }
                    }
                    vstHandledExtra = true;
                }
            }
        }

        if (!vstHandledExtra)
        {
            for (int c = 2; c < outCount; c++)
            {
                if (c < inCount) Array.Copy(inBufs[c], procBufs[c], frames);
                else Array.Clear(procBufs[c], 0, frames);
            }
        }

        float wet = (bypassed || st.ProcessorType == "StereoWidth") ? (bypassed ? 0f : 1f) : st.WetDry;
        float dry = 1f - wet;
        float gain = bypassed ? 1f : st.GainLin;
        float pan = bypassed ? 0f : st.Pan;
        float panL = pan > 0f ? (1f - pan) : 1f;
        float panR = pan < 0f ? (1f + pan) : 1f;
        float width = bypassed ? 1f : st.StereoWidth;
        bool dcOn = !bypassed && st.DcBlockEnabled;
        bool swapOut = !bypassed && st.SwapOutputLR && outCount >= 2;
        bool softClip = st.SoftClipEnabled;
        float ceil = Math.Clamp(st.ClipCeilingLin, 0.25f, 1f);
        float invC = 1f / ceil;
        float sOutPk = 0f;

        for (int i = 0; i < frames; i++)
        {
            float ol = (inBufs[0][i] * dry + procBufs[0][i] * wet) * gain;
            float orr = outCount > 1
                ? (((inCount > 1 ? inBufs[1][i] : inBufs[0][i]) * dry + procBufs[1][i] * wet) * gain)
                : ol;
            if (width != 1f && outCount > 1)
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
                if (ol > ceil || ol < -ceil) ol = MathF.Tanh(ol * invC) * ceil;
                if (orr > ceil || orr < -ceil) orr = MathF.Tanh(orr * invC) * ceil;
            }
            inBufs[0][i] = ol;
            if (outCount > 1) inBufs[1][i] = orr;
            float a = MathF.Max(MathF.Abs(ol), MathF.Abs(orr));
            if (a > sOutPk) sOutPk = a;
        }

        // Extra channels 2..N-1 wet/dry + gain + clip + metering
        for (int c = 2; c < outCount; c++)
        {
            float[] dst = inBufs[c];
            float[] prc = procBufs[c];
            float[] drySrc = c < inCount ? inBufs[c] : prc;
            for (int i = 0; i < frames; i++)
            {
                float v = (drySrc[i] * dry + prc[i] * wet) * gain;
                if (!float.IsFinite(v)) v = 0f;
                if (isFinal && softClip && (v > ceil || v < -ceil)) v = MathF.Tanh(v * invC) * ceil;
                dst[i] = v;
                float av = MathF.Abs(v);
                if (av > sOutPk) sOutPk = av;
            }
        }

        float prevOut = Volatile.Read(ref st.OutPeak);
        Volatile.Write(ref st.OutPeak, sOutPk > prevOut ? sOutPk : prevOut * 0.85f);
    }

    private static void RunVst2MultiPinned(Vst2Host host, IntPtr[]? preIn, int inCount, IntPtr[]? preOut, int outCount, int frames)
    {
        if (preIn == null || preOut == null) return;
        int ic = Math.Clamp(inCount, 1, Math.Min(8, preIn.Length));
        int oc = Math.Clamp(outCount, 1, Math.Min(8, preOut.Length));
        float** inPtrs = stackalloc float*[ic];
        float** outPtrs = stackalloc float*[oc];
        for (int c = 0; c < ic; c++) inPtrs[c] = (float*)preIn[c];
        for (int c = 0; c < oc; c++) outPtrs[c] = (float*)preOut[c];
        host.ProcessMulti(inPtrs, ic, outPtrs, oc, frames);
    }

    private static void RunVst3MultiPinned(Vst3Host host, IntPtr[]? preIn, int inCount, IntPtr[]? preOut, int outCount, int frames)
    {
        if (preIn == null || preOut == null) return;
        int ic = Math.Clamp(inCount, 1, Math.Min(8, preIn.Length));
        int oc = Math.Clamp(outCount, 1, Math.Min(8, preOut.Length));
        float** inPtrs = stackalloc float*[ic];
        float** outPtrs = stackalloc float*[oc];
        for (int c = 0; c < ic; c++) inPtrs[c] = (float*)preIn[c];
        for (int c = 0; c < oc; c++) outPtrs[c] = (float*)preOut[c];
        host.ProcessMulti(inPtrs, ic, outPtrs, oc, frames);
    }

    /// <summary>
    /// Direct cross-driver audio bridge:
    /// - WASAPI (Capture/Loopback/MME/DS/KS) → [Plugins] → ASIO Output
    /// - ASIO Input → [Plugins] → WASAPI (Render/MME/DS/KS)
    /// - ASIO Driver A Input → [Plugins] → ASIO Driver B Output
    /// Uses lock-free MultiChannelRing + adaptive clock-drift fractional resampling (±0.25%).
    /// </summary>
    private sealed class CrossBridgePipeline : IPluginPipeline
    {
        public enum BridgeMode { WasapiToAsio, AsioToWasapi, AsioToAsio }

        private readonly DspStage[] _stages;
        private readonly BridgeMode _mode;
        private readonly int _channels;
        private readonly string _inDesc, _outDesc;
        private readonly string _inEpId, _outEpId;
        private readonly bool _inIsLoopback;
        private readonly string _inAsioClsid, _outAsioClsid;
        private readonly int[] _inAsioChs, _outAsioChs;
        private readonly int _prefBuf;

        private readonly MultiChannelRing _ring;
        private AsioHostEngine? _asioIn;
        private AsioHostEngine? _asioOut;
        private Thread? _wasapiThread;
        private readonly ManualResetEventSlim _stopEvt = new(false);

        private float[][] _workBufs = Array.Empty<float[]>();
        private float[][] _procBufs = Array.Empty<float[]>();
        private GCHandle[] _workHandles = Array.Empty<GCHandle>();
        private GCHandle[] _procHandles = Array.Empty<GCHandle>();
        private IntPtr[] _workPtrs = Array.Empty<IntPtr>();
        private IntPtr[] _procPtrs = Array.Empty<IntPtr>();
        private volatile bool _isRunning;
        private volatile bool _disposed;
        private int _sampleRate = DefaultSampleRate;
        private int _inSampleRate = DefaultSampleRate;
        private int _bufferFrames = DefaultBlockFrames;
        private double _latencyMs;
        private double _cpuPct;
        private int _xruns;
        private string _lastError = "";

        public IReadOnlyList<string> NodeIds => _stages.Select(s => s.NodeId).ToList();
        public bool IsRunning => _isRunning;

        public CrossBridgePipeline(
            List<PluginNodeConfig> chain,
            BridgeMode mode,
            int channels,
            string inDesc, string outDesc,
            string inEpId = "", bool inIsLoopback = false, string outEpId = "",
            string inAsioClsid = "", int[]? inAsioChs = null,
            string outAsioClsid = "", int[]? outAsioChs = null,
            int prefBuf = 0)
        {
            _stages = chain.Select(c => new DspStage(c)).ToArray();
            _mode = mode;
            _channels = Math.Clamp(channels, 1, 8);
            _inDesc = inDesc;
            _outDesc = outDesc;
            _inEpId = inEpId;
            _inIsLoopback = inIsLoopback;
            _outEpId = outEpId;
            _inAsioClsid = inAsioClsid;
            _inAsioChs = inAsioChs ?? new[] { 0, 1 };
            _outAsioClsid = outAsioClsid;
            _outAsioChs = outAsioChs ?? new[] { 0, 1 };
            _prefBuf = prefBuf;
            _ring = new MultiChannelRing(_channels);
        }

        public (bool ok, string error) Start()
        {
            try
            {
                int targetSr = DefaultSampleRate;
                if (_mode is BridgeMode.WasapiToAsio or BridgeMode.AsioToAsio)
                {
                    var probe = AsioChannelProbe.ProbeCached(_outAsioClsid);
                    if (probe.Ok && probe.SampleRate >= 8000) targetSr = (int)Math.Round(probe.SampleRate);
                    if (probe.Ok && probe.PreferredBuffer >= 32) _bufferFrames = probe.PreferredBuffer;
                }
                else
                {
                    int wSr = ProbeEndpointSampleRate(_outEpId);
                    if (wSr >= 8000) targetSr = wSr;
                }
                _sampleRate = targetSr;
                if (_prefBuf >= 64) _bufferFrames = Math.Clamp(_prefBuf, 64, 4096);

                int bufAlloc = Math.Max(_bufferFrames, 4096);
                _workBufs = new float[_channels][];
                _procBufs = new float[_channels][];
                _workHandles = new GCHandle[_channels];
                _procHandles = new GCHandle[_channels];
                _workPtrs = new IntPtr[_channels];
                _procPtrs = new IntPtr[_channels];
                for (int c = 0; c < _channels; c++)
                {
                    _workBufs[c] = new float[bufAlloc];
                    _procBufs[c] = new float[bufAlloc];
                    _workHandles[c] = GCHandle.Alloc(_workBufs[c], GCHandleType.Pinned);
                    _procHandles[c] = GCHandle.Alloc(_procBufs[c], GCHandleType.Pinned);
                    _workPtrs[c] = _workHandles[c].AddrOfPinnedObject();
                    _procPtrs[c] = _procHandles[c].AddrOfPinnedObject();
                }

                // Load VST2 / VST3 stages at output sample rate
                foreach (var st in _stages)
                {
                    if (st.Kind.Equals("VST2", StringComparison.OrdinalIgnoreCase))
                    {
                        st.Vst2 = new Vst2Host(st.PluginPath);
                        if (!st.Vst2.Load(targetSr, _bufferFrames, out string loadErr))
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
                        if (!st.Vst3.Load(targetSr, _bufferFrames, out string loadErr))
                        {
                            DisposeStages();
                            return (false, $"{st.NodeName}: {loadErr}");
                        }
                        if (!string.IsNullOrWhiteSpace(st.InitialChunk))
                            st.Vst3.SetStateBase64(st.InitialChunk);
                    }
                }

                if (_mode == BridgeMode.WasapiToAsio)
                {
                    // Start WASAPI Capture/Loopback feeder -> ring
                    using var capReady = new ManualResetEventSlim(false);
                    string capErr = "";
                    _wasapiThread = new Thread(() => RunWasapiCaptureFeeder(capReady, e => capErr = e))
                    {
                        Name = "AudioRouteMap Bridge WASAPI-In",
                        IsBackground = true,
                        Priority = ThreadPriority.Highest
                    };
                    _wasapiThread.SetApartmentState(ApartmentState.MTA);
                    _wasapiThread.Start();
                    capReady.Wait(4500);
                    if (!string.IsNullOrEmpty(capErr))
                    {
                        _lastError = capErr;
                        Dispose();
                        return (false, capErr);
                    }

                    // Start ASIO Output consumer <- ring + DSP stages
                    _asioOut = new AsioHostEngine(_outAsioClsid, new[] { 0 }, _outAsioChs, OnAsioConsumerBlock, _prefBuf);
                    var (aOk, aErr) = _asioOut.Start();
                    if (!aOk)
                    {
                        _lastError = aErr;
                        Dispose();
                        return (false, aErr);
                    }
                    _sampleRate = _asioOut.SampleRate;
                    _bufferFrames = _asioOut.BufferFrames;
                    _latencyMs = _asioOut.LatencyMs + (_bufferFrames * 1000.0 / Math.Max(8000, _sampleRate));
                }
                else if (_mode == BridgeMode.AsioToWasapi)
                {
                    // Start ASIO Input feeder -> ring
                    _asioIn = new AsioHostEngine(_inAsioClsid, _inAsioChs, new[] { 0 }, OnAsioFeederBlock, _prefBuf);
                    var (aOk, aErr) = _asioIn.Start();
                    if (!aOk)
                    {
                        _lastError = aErr;
                        Dispose();
                        return (false, aErr);
                    }
                    _inSampleRate = _asioIn.SampleRate;

                    // Start WASAPI Render consumer <- ring + DSP stages
                    using var renReady = new ManualResetEventSlim(false);
                    string renErr = "";
                    _wasapiThread = new Thread(() => RunWasapiRenderConsumer(renReady, e => renErr = e))
                    {
                        Name = "AudioRouteMap Bridge WASAPI-Out",
                        IsBackground = true,
                        Priority = ThreadPriority.Highest
                    };
                    _wasapiThread.SetApartmentState(ApartmentState.MTA);
                    _wasapiThread.Start();
                    renReady.Wait(4500);
                    if (!string.IsNullOrEmpty(renErr))
                    {
                        _lastError = renErr;
                        Dispose();
                        return (false, renErr);
                    }
                }
                else // AsioToAsio
                {
                    _asioIn = new AsioHostEngine(_inAsioClsid, _inAsioChs, new[] { 0 }, OnAsioFeederBlock, _prefBuf);
                    var (inOk, inErr) = _asioIn.Start();
                    if (!inOk) { _lastError = inErr; Dispose(); return (false, inErr); }
                    _inSampleRate = _asioIn.SampleRate;

                    _asioOut = new AsioHostEngine(_outAsioClsid, new[] { 0 }, _outAsioChs, OnAsioConsumerBlock, _prefBuf);
                    var (outOk, outErr) = _asioOut.Start();
                    if (!outOk) { _lastError = outErr; Dispose(); return (false, outErr); }
                    _sampleRate = _asioOut.SampleRate;
                    _bufferFrames = _asioOut.BufferFrames;
                    _latencyMs = _asioIn.LatencyMs + _asioOut.LatencyMs;
                }

                _isRunning = true;
                return (true, "");
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                AppLog.Trace("CrossBridge.Start", ex);
                Dispose();
                return (false, ex.Message);
            }
        }

        private void OnAsioFeederBlock(float[][] ins, float[][] outs, int frames)
        {
            if (_disposed || frames <= 0) return;
            double pk = 0;
            _ring.WritePlanar(ins, ins.Length, frames, ref pk);
            if (_stages.Length > 0)
            {
                float prev = Volatile.Read(ref _stages[0].InPeak);
                Volatile.Write(ref _stages[0].InPeak, pk > prev ? (float)pk : prev * 0.85f);
            }
            for (int c = 0; c < outs.Length; c++)
                Array.Clear(outs[c], 0, frames);
        }

        private void OnAsioConsumerBlock(float[][] ins, float[][] outs, int frames)
        {
            if (_disposed || frames <= 0 || frames > _workBufs[0].Length) return;
            var sw = Stopwatch.StartNew();
            double baseRatio = _inSampleRate >= 8000 && _sampleRate >= 8000 ? (double)_inSampleRate / _sampleRate : 1.0;
            int targetFill = Math.Max(frames * 2, 1024);
            _ring.PullResampled(_workBufs, frames, baseRatio, targetFill, ref _xruns);

            for (int si = 0; si < _stages.Length; si++)
                ProcessStageMulti(_stages[si], _workBufs, _channels, _procBufs, _channels, frames, _sampleRate, si == _stages.Length - 1, _workPtrs, _procPtrs);

            for (int c = 0; c < outs.Length; c++)
            {
                if (c < _channels) Array.Copy(_workBufs[c], outs[c], frames);
                else Array.Copy(_workBufs[0], outs[c], frames);
            }
            sw.Stop();
            double blockMs = frames * 1000.0 / Math.Max(8000, _sampleRate);
            double pct = blockMs > 0 ? (sw.Elapsed.TotalMilliseconds / blockMs) * 100.0 : 0.0;
            _cpuPct = _cpuPct * 0.85 + Math.Clamp(pct, 0, 100) * 0.15;
        }

        private void RunWasapiCaptureFeeder(ManualResetEventSlim ready, Action<string> onErr)
        {
            IMMDeviceEnumerator? en = null;
            IMMDevice? dev = null;
            IAudioClient? ac = null;
            IAudioCaptureClient? cap = null;
            IntPtr pFmt = IntPtr.Zero;
            IntPtr avrt = IntPtr.Zero;
            bool timerBoosted = false;
            try
            {
                timerBoosted = timeBeginPeriod(1) == 0;
                uint mmIdx = 0;
                avrt = AvSetMmThreadCharacteristicsW("Pro Audio", out mmIdx);
                en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                if (en.GetDevice(_inEpId, out dev) != 0 || dev == null)
                    throw new InvalidOperationException($"Bridge Input endpoint not found: {_inDesc}");
                var iidAc = typeof(IAudioClient).GUID;
                if (dev.Activate(ref iidAc, 23, IntPtr.Zero, out var obj) != 0)
                    throw new InvalidOperationException($"Failed to activate IAudioClient on '{_inDesc}'.");
                ac = (IAudioClient)obj;
                if (ac.GetMixFormat(out pFmt) != 0 || pFmt == IntPtr.Zero)
                    throw new InvalidOperationException($"GetMixFormat failed on '{_inDesc}'.");

                var fmt = ParseWaveFormatStatic(pFmt);
                _inSampleRate = fmt.SampleRate >= 8000 ? fmt.SampleRate : DefaultSampleRate;
                uint flags = _inIsLoopback ? WasapiConstants.AUDCLNT_STREAMFLAGS_LOOPBACK : 0u;
                int hr = ac.Initialize(AudioClientShareMode.Shared, flags, 25 * HnsPerMs, 0, pFmt, IntPtr.Zero);
                if (hr != 0)
                {
                    if (_inIsLoopback && hr == WasapiConstants.AUDCLNT_E_DEVICE_IN_USE)
                        ReportEndpointBusy(_inEpId, "WASAPI Loopback busy (0x8889000A)");
                    throw new InvalidOperationException($"Bridge WASAPI Input init failed (0x{hr:X8}) on '{_inDesc}'.");
                }
                if (_inIsLoopback) ClearEndpointBusy(_inEpId);

                var capGuid = WasapiConstants.IID_IAudioCaptureClient;
                if (ac.GetService(ref capGuid, out var capSvc) != 0)
                    throw new InvalidOperationException("Failed to acquire IAudioCaptureClient for bridge.");
                cap = (IAudioCaptureClient)capSvc;
                if (ac.Start() != 0)
                    throw new InvalidOperationException("Failed to start bridge WASAPI Capture stream.");

                ready.Set();
                float[] frameBuf = new float[_channels];
                while (!_stopEvt.IsSet && !_disposed)
                {
                    while (cap.GetNextPacketSize(out uint pkt) == 0 && pkt > 0)
                    {
                        if (cap.GetBuffer(out IntPtr data, out uint nf, out uint bf, out _, out _) != 0) break;
                        try
                        {
                            if ((bf & WasapiConstants.AUDCLNT_BUFFERFLAGS_SILENT) != 0 || data == IntPtr.Zero)
                            {
                                _ring.WriteSilence((int)nf);
                            }
                            else
                            {
                                int bps = Math.Max(1, fmt.BitsPerSample / 8);
                                int blk = fmt.BlockAlign > 0 ? fmt.BlockAlign : fmt.Channels * bps;
                                byte* bp = (byte*)data;
                                for (int i = 0; i < (int)nf; i++)
                                {
                                    byte* fp = bp + i * blk;
                                    for (int c = 0; c < _channels; c++)
                                    {
                                        int sc = c < fmt.Channels ? c : 0;
                                        frameBuf[c] = ReadSampleStatic(fp + sc * bps, fmt.BitsPerSample, fmt.IsFloat);
                                    }
                                    _ring.WriteFrame(frameBuf);
                                }
                            }
                        }
                        finally { cap.ReleaseBuffer(nf); }
                    }
                    Thread.Sleep(2);
                }
            }
            catch (Exception ex)
            {
                AppLog.Trace("CrossBridge.WasapiIn", ex);
                onErr(ex.Message);
                ready.Set();
            }
            finally
            {
                try { ac?.Stop(); } catch (Exception ex) { AppLog.Trace("CrossBridge.CapStop", ex); }
                if (cap != null) try { Marshal.ReleaseComObject(cap); } catch (Exception ex) { AppLog.Trace("CrossBridge.RelCap", ex); }
                if (ac != null) try { Marshal.ReleaseComObject(ac); } catch (Exception ex) { AppLog.Trace("CrossBridge.RelAc", ex); }
                if (dev != null) try { Marshal.ReleaseComObject(dev); } catch (Exception ex) { AppLog.Trace("CrossBridge.RelDev", ex); }
                if (en != null) try { Marshal.ReleaseComObject(en); } catch (Exception ex) { AppLog.Trace("CrossBridge.RelEn", ex); }
                if (pFmt != IntPtr.Zero) Marshal.FreeCoTaskMem(pFmt);
                if (avrt != IntPtr.Zero) AvRevertMmThreadCharacteristics(avrt);
                if (timerBoosted) timeEndPeriod(1);
            }
        }

        private void RunWasapiRenderConsumer(ManualResetEventSlim ready, Action<string> onErr)
        {
            IMMDeviceEnumerator? en = null;
            IMMDevice? dev = null;
            IAudioClient? ac = null;
            IAudioRenderClient? ren = null;
            IntPtr pFmt = IntPtr.Zero;
            IntPtr avrt = IntPtr.Zero;
            bool timerBoosted = false;
            try
            {
                timerBoosted = timeBeginPeriod(1) == 0;
                uint mmIdx = 0;
                avrt = AvSetMmThreadCharacteristicsW("Pro Audio", out mmIdx);
                en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                if (en.GetDevice(_outEpId, out dev) != 0 || dev == null)
                    throw new InvalidOperationException($"Bridge Output endpoint not found: {_outDesc}");
                var iidAc = typeof(IAudioClient).GUID;
                if (dev.Activate(ref iidAc, 23, IntPtr.Zero, out var obj) != 0)
                    throw new InvalidOperationException($"Failed to activate IAudioClient on '{_outDesc}'.");
                ac = (IAudioClient)obj;
                if (ac.GetMixFormat(out pFmt) != 0 || pFmt == IntPtr.Zero)
                    throw new InvalidOperationException($"GetMixFormat failed on '{_outDesc}'.");

                var fmt = ParseWaveFormatStatic(pFmt);
                _sampleRate = fmt.SampleRate >= 8000 ? fmt.SampleRate : DefaultSampleRate;
                int hr = ac.Initialize(AudioClientShareMode.Shared, 0u, 25 * HnsPerMs, 0, pFmt, IntPtr.Zero);
                if (hr != 0)
                    throw new InvalidOperationException($"Bridge WASAPI Output init failed (0x{hr:X8}) on '{_outDesc}'.");

                var renGuid = WasapiConstants.IID_IAudioRenderClient;
                if (ac.GetService(ref renGuid, out var renSvc) != 0)
                    throw new InvalidOperationException("Failed to acquire IAudioRenderClient for bridge.");
                ren = (IAudioRenderClient)renSvc;
                ac.GetBufferSize(out uint bufFrames);
                _bufferFrames = (int)bufFrames;
                _latencyMs = (bufFrames * 1000.0 / Math.Max(8000, _sampleRate)) + (_asioIn?.LatencyMs ?? 0);

                if (ac.Start() != 0)
                    throw new InvalidOperationException("Failed to start bridge WASAPI Render stream.");
                ready.Set();

                var sw = new Stopwatch();
                while (!_stopEvt.IsSet && !_disposed)
                {
                    sw.Restart();
                    int framesProcessed = 0;
                    if (ac.GetCurrentPadding(out uint pad) == 0)
                    {
                        int need = (int)bufFrames - (int)pad;
                        double baseRatio = _inSampleRate >= 8000 && _sampleRate >= 8000 ? (double)_inSampleRate / _sampleRate : 1.0;
                        while (need > 0)
                        {
                            int chunk = Math.Min(need, DefaultBlockFrames);
                            _ring.PullResampled(_workBufs, chunk, baseRatio, Math.Max((int)bufFrames, 1024), ref _xruns);

                            for (int si = 0; si < _stages.Length; si++)
                                ProcessStageMulti(_stages[si], _workBufs, _channels, _procBufs, _channels, chunk, _sampleRate, si == _stages.Length - 1, _workPtrs, _procPtrs);

                            if (ren.GetBuffer((uint)chunk, out IntPtr outPtr) != 0) break;
                            try
                            {
                                float* dst = (float*)outPtr;
                                int outCh = Math.Max(1, fmt.Channels);
                                for (int i = 0; i < chunk; i++)
                                {
                                    int baseIdx = i * outCh;
                                    for (int c = 0; c < outCh; c++)
                                        dst[baseIdx + c] = c < _channels ? _workBufs[c][i] : 0f;
                                }
                            }
                            finally { ren.ReleaseBuffer((uint)chunk, 0); }
                            need -= chunk;
                            framesProcessed += chunk;
                        }
                    }
                    sw.Stop();
                    if (framesProcessed > 0)
                    {
                        double blockMs = framesProcessed * 1000.0 / Math.Max(8000, _sampleRate);
                        double pct = blockMs > 0 ? (sw.Elapsed.TotalMilliseconds / blockMs) * 100.0 : 0.0;
                        _cpuPct = _cpuPct * 0.85 + Math.Clamp(pct, 0, 100) * 0.15;
                    }
                    Thread.Sleep(2);
                }
            }
            catch (Exception ex)
            {
                AppLog.Trace("CrossBridge.WasapiOut", ex);
                onErr(ex.Message);
                ready.Set();
            }
            finally
            {
                try { ac?.Stop(); } catch (Exception ex) { AppLog.Trace("CrossBridge.RenStop", ex); }
                if (ren != null) try { Marshal.ReleaseComObject(ren); } catch (Exception ex) { AppLog.Trace("CrossBridge.RelRen", ex); }
                if (ac != null) try { Marshal.ReleaseComObject(ac); } catch (Exception ex) { AppLog.Trace("CrossBridge.RelAc", ex); }
                if (dev != null) try { Marshal.ReleaseComObject(dev); } catch (Exception ex) { AppLog.Trace("CrossBridge.RelDev", ex); }
                if (en != null) try { Marshal.ReleaseComObject(en); } catch (Exception ex) { AppLog.Trace("CrossBridge.RelEn", ex); }
                if (pFmt != IntPtr.Zero) Marshal.FreeCoTaskMem(pFmt);
                if (avrt != IntPtr.Zero) AvRevertMmThreadCharacteristics(avrt);
                if (timerBoosted) timeEndPeriod(1);
            }
        }

        private static int ProbeEndpointSampleRate(string epId)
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
            catch (Exception ex) { AppLog.Trace("CrossBridge.ProbeSr", ex); }
            finally
            {
                if (pMix != IntPtr.Zero) Marshal.FreeCoTaskMem(pMix);
                if (ac != null) try { Marshal.ReleaseComObject(ac); } catch (Exception ex) { AppLog.Trace("CrossBridge.ProbeRelAc", ex); }
                if (dev != null) try { Marshal.ReleaseComObject(dev); } catch (Exception ex) { AppLog.Trace("CrossBridge.ProbeRelDev", ex); }
                if (en != null) try { Marshal.ReleaseComObject(en); } catch (Exception ex) { AppLog.Trace("CrossBridge.ProbeRelEn", ex); }
            }
            return 0;
        }

        private struct FmtLite { public int Channels, SampleRate, BlockAlign, BitsPerSample; public bool IsFloat; }
        private static FmtLite ParseWaveFormatStatic(IntPtr ptr)
        {
            ushort tag = (ushort)Marshal.ReadInt16(ptr, 0);
            ushort ch = (ushort)Marshal.ReadInt16(ptr, 2);
            int sr = Marshal.ReadInt32(ptr, 4);
            ushort align = (ushort)Marshal.ReadInt16(ptr, 12);
            ushort bits = (ushort)Marshal.ReadInt16(ptr, 14);
            bool isFloat = tag == WasapiConstants.WAVE_FORMAT_IEEE_FLOAT;
            if (tag == WasapiConstants.WAVE_FORMAT_EXTENSIBLE)
            {
                byte[] gb = new byte[16];
                Marshal.Copy(ptr + 24, gb, 0, 16);
                isFloat = new Guid(gb) == WasapiConstants.KSDATAFORMAT_SUBTYPE_IEEE_FLOAT;
            }
            return new FmtLite { Channels = ch, SampleRate = sr, BlockAlign = align, BitsPerSample = bits, IsFloat = isFloat };
        }

        private static float ReadSampleStatic(byte* ptr, int bits, bool isFloat)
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

        public void UpdateStageParams(PluginNodeConfig cfg)
        {
            var st = _stages.FirstOrDefault(s => string.Equals(s.NodeId, cfg.Id, StringComparison.OrdinalIgnoreCase));
            st?.UpdateParams(cfg);
        }

        public (bool ok, string message) OpenStageEditor(string nodeId)
        {
            var st = _stages.FirstOrDefault(s => string.Equals(s.NodeId, nodeId, StringComparison.OrdinalIgnoreCase));
            if (st == null) return (false, "Plugin stage not found in bridge pipeline.");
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
            return new PluginRuntimeState
            {
                IsRunning = live,
                Status = !live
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
                NumInputs = st.Vst2?.NumInputs ?? st.Vst3?.NumInputs ?? _channels,
                NumOutputs = st.Vst2?.NumOutputs ?? st.Vst3?.NumOutputs ?? _channels,
                NumParams = st.Vst2?.NumParams ?? 0,
                EffectName = st.Vst2?.EffectName ?? st.Vst3?.EffectName ?? st.ProcessorType,
                VendorName = st.Vst2?.VendorName ?? st.Vst3?.VendorName ?? "AudioRouteMap Bridge",
                ResolvedInputName = _inDesc,
                ResolvedOutputName = _outDesc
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
                    try { st.Vst2?.CloseEditorFromAnyThread(); st.SaveChunk(); } catch (Exception ex) { AppLog.Trace("CrossBridge.SaveChunk", ex); }
                }
                st.Dispose();
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _isRunning = false;
            _stopEvt.Set();
            _asioOut?.Dispose(); _asioOut = null;
            _asioIn?.Dispose(); _asioIn = null;
            bool joined = true;
            if (_wasapiThread != null)
            {
                try { joined = _wasapiThread.Join(2500); } catch (Exception ex) { joined = false; AppLog.Trace("CrossBridge.Join", ex); }
            }
            if (joined)
            {
                DisposeStages();
                foreach (var h in _workHandles) if (h.IsAllocated) h.Free();
                foreach (var h in _procHandles) if (h.IsAllocated) h.Free();
                _workHandles = Array.Empty<GCHandle>();
                _procHandles = Array.Empty<GCHandle>();
                _workPtrs = Array.Empty<IntPtr>();
                _procPtrs = Array.Empty<IntPtr>();
                _stopEvt.Dispose();
            }
        }
    }

    /// <summary>
    /// Parallel 1-to-many DAG wrapper: runs multiple plugin pipelines sharing a single root source
    /// without reopening exclusive/loopback devices (zero 0x8889000A conflicts).
    /// Supports fan-out like In -> A -> (B -> Out1, C -> Out2) or (In -> A, In -> B).
    /// </summary>
    private sealed class ParallelFanOutPipeline : IPluginPipeline
    {
        private readonly List<IPluginPipeline> _branches;
        private readonly Dictionary<string, IPluginPipeline> _owner = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<string> NodeIds => _owner.Keys.ToList();
        public bool IsRunning => _branches.Any(b => b.IsRunning);

        public ParallelFanOutPipeline(List<IPluginPipeline> branches)
        {
            _branches = branches;
            foreach (var b in branches)
                foreach (var id in b.NodeIds)
                    _owner[id] = b;
        }

        public (bool ok, string error) Start()
        {
            var errs = new List<string>();
            int started = 0;
            foreach (var b in _branches)
            {
                var (ok, err) = b.Start();
                if (ok) started++;
                else errs.Add(err);
            }
            return started > 0 ? (true, string.Join(" | ", errs)) : (false, string.Join(" | ", errs));
        }

        public void UpdateStageParams(PluginNodeConfig cfg)
        {
            if (_owner.TryGetValue(cfg.Id, out var b)) b.UpdateStageParams(cfg);
        }

        public (bool ok, string message) OpenStageEditor(string nodeId)
            => _owner.TryGetValue(nodeId, out var b) ? b.OpenStageEditor(nodeId) : (false, "Stage not found in parallel group.");

        public PluginRuntimeState GetStageSnapshot(string nodeId)
            => _owner.TryGetValue(nodeId, out var b) ? b.GetStageSnapshot(nodeId) : new PluginRuntimeState { Status = "STOPPED" };

        public void Dispose()
        {
            foreach (var b in _branches)
                try { b.Dispose(); } catch (Exception ex) { AppLog.Trace("ParallelFanOut.Dispose", ex); }
        }
    }
}
