using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

using AudioRouteMap.Services;

namespace AudioRouteMap.Native;

/// <summary>
/// Pure managed x64 VST 2.4 native plugin host (zero external dependencies).
/// Loads real VST2 .dll plugins, runs processReplacing on float32 planar buffers,
/// saves/restores opaque chunk state, and hosts native plugin GUI windows (effEditOpen).
/// </summary>
internal sealed unsafe class Vst2Host : IDisposable
{
    private const int K_EFFECT_MAGIC = 0x56737450; // 'VstP'

    // LoadLibraryEx flags
    private const uint LOAD_WITH_ALTERED_SEARCH_PATH = 0x00000008;

    // AEffect flags
    private const int EffFlagsHasEditor = 1 << 0;
    private const int EffFlagsCanReplacing = 1 << 4;
    private const int EffFlagsProgramChunks = 1 << 5;
    private const int EffFlagsIsSynth = 1 << 8;

    // Host -> Plugin dispatcher opcodes
    private const int EffOpen = 0;
    private const int EffClose = 1;
    private const int EffSetProgram = 2;
    private const int EffGetProgram = 3;
    private const int EffGetProgramName = 5;
    private const int EffGetParamLabel = 6;
    private const int EffGetParamDisplay = 7;
    private const int EffGetParamName = 8;
    private const int EffSetSampleRate = 10;
    private const int EffSetBlockSize = 11;
    private const int EffMainsChanged = 12;
    private const int EffEditGetRect = 13;
    private const int EffEditOpen = 14;
    private const int EffEditClose = 15;
    private const int EffEditIdle = 19;
    private const int EffGetChunk = 23;
    private const int EffSetChunk = 24;
    private const int EffGetEffectName = 45;
    private const int EffGetVendorString = 47;
    private const int EffGetProductString = 48;
    private const int EffGetVendorVersion = 49;
    private const int EffCanDo = 51;
    private const int EffGetTailSize = 52;
    private const int EffGetVstVersion = 58;
    private const int EffStartProcess = 71;
    private const int EffStopProcess = 72;

    // Plugin -> Host audioMaster opcodes
    private const int AudioMasterAutomate = 0;
    private const int AudioMasterVersion = 1;
    private const int AudioMasterCurrentId = 2;
    private const int AudioMasterIdle = 3;
    private const int AudioMasterGetTime = 7;
    private const int AudioMasterProcessEvents = 8;
    private const int AudioMasterIOChanged = 13;
    private const int AudioMasterSizeWindow = 15;
    private const int AudioMasterGetSampleRate = 16;
    private const int AudioMasterGetBlockSize = 17;
    private const int AudioMasterGetInputLatency = 18;
    private const int AudioMasterGetOutputLatency = 19;
    private const int AudioMasterGetCurrentProcessLevel = 23;
    private const int AudioMasterGetAutomationState = 24;
    private const int AudioMasterGetVendorString = 32;
    private const int AudioMasterGetProductString = 33;
    private const int AudioMasterGetVendorVersion = 34;
    private const int AudioMasterCanDo = 37;
    private const int AudioMasterGetLanguage = 38;
    private const int AudioMasterGetDirectory = 41;
    private const int AudioMasterUpdateDisplay = 42;
    private const int AudioMasterBeginEdit = 43;
    private const int AudioMasterEndEdit = 44;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr AudioMasterCallback(IntPtr effect, int opcode, int index, IntPtr value, IntPtr ptr, float opt);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr VstPluginMainDelegate(AudioMasterCallback audioMaster);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr AEffectDispatcherProc(IntPtr effect, int opcode, int index, IntPtr value, IntPtr ptr, float opt);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void AEffectProcessProc(IntPtr effect, float** inputs, float** outputs, int sampleFrames);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void AEffectSetParameterProc(IntPtr effect, int index, float parameter);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate float AEffectGetParameterProc(IntPtr effect, int index);

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct AEffect
    {
        public int Magic;
        public IntPtr Dispatcher;
        public IntPtr Process;
        public IntPtr SetParameter;
        public IntPtr GetParameter;
        public int NumPrograms;
        public int NumParams;
        public int NumInputs;
        public int NumOutputs;
        public int Flags;
        public IntPtr Resvd1;
        public IntPtr Resvd2;
        public int InitialDelay;
        public int RealQualities;
        public int OffQualities;
        public float IoRatio;
        public IntPtr Object;
        public IntPtr User;
        public int UniqueId;
        public int Version;
        public IntPtr ProcessReplacing;
        public IntPtr ProcessDoubleReplacing;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ERect
    {
        public short Top;
        public short Left;
        public short Bottom;
        public short Right;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VstTimeInfo
    {
        public double SamplePos;
        public double SampleRate;
        public double NanoSeconds;
        public double PpqPos;
        public double Tempo;
        public double BarStartPos;
        public double CycleStartPos;
        public double CycleEndPos;
        public int TimeSigNumerator;
        public int TimeSigDenominator;
        public int SmpteOffset;
        public int SmpteFrameRate;
        public int SamplesToNextClock;
        public int Flags;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryExW(string lpLibFileName, IntPtr hFile, uint dwFlags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FreeLibrary(IntPtr hModule);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

    private readonly object _dispatchLock = new();
    private IntPtr _hModule;
    private IntPtr _effectPtr;
    private AEffect* _effect;
    private AEffectDispatcherProc? _dispatcher;
    private AEffectProcessProc? _processReplacing;
    private AEffectSetParameterProc? _setParameter;
    private AEffectGetParameterProc? _getParameter;
    private AudioMasterCallback? _hostCallback; // Kept rooted for entire lifetime

    private IntPtr _timeInfoPtr;
    private IntPtr _pluginDirPtr;
    private long _samplePos;
    private volatile bool _isDisposed;
    private volatile bool _isProcessing;

    public string LastEditorError { get; private set; } = "";
    public IntPtr EditorHandle => _editorForm != null && !_editorForm.IsDisposed ? _editorForm.Handle : IntPtr.Zero;
    public IntPtr EffEditOpenResult { get; private set; }
    public string EditorRectInfo { get; private set; } = "";
    private Forms.Form? _editorForm;
    private Forms.Timer? _editorIdleTimer;
    private Action<string?>? _onStateSaved;

    public string PluginPath { get; }
    public string EffectName { get; private set; } = "";
    public string VendorName { get; private set; } = "";
    public int NumInputs { get; private set; }
    public int NumOutputs { get; private set; }
    public int NumParams { get; private set; }
    public int NumPrograms { get; private set; }
    public int InitialDelaySamples { get; private set; }
    public bool HasEditor { get; private set; }
    public bool CanReplacing { get; private set; }
    public bool UsesChunks { get; private set; }
    public bool IsSynth { get; private set; }
    public int SampleRate { get; private set; } = 48000;
    public int BlockSize { get; private set; } = 512;

    // Pre-allocated plugin-side planar scratch pointers (never allocated on audio thread)
    private float[][]? _extraInBufs;
    private float[][]? _extraOutBufs;
    private GCHandle[]? _extraInHandles;
    private GCHandle[]? _extraOutHandles;
    private IntPtr _inPtrArray;
    private IntPtr _outPtrArray;

    public Vst2Host(string dllPath)
    {
        PluginPath = dllPath;
    }

    public bool Load(int sampleRate, int blockSize, out string error)
    {
        if (!VstUiThread.IsOnHostThread)
        {
            string errOut = "";
            bool okOut = VstUiThread.Invoke(() => Load(sampleRate, blockSize, out errOut));
            error = errOut;
            return okOut;
        }
        error = "";
        if (!File.Exists(PluginPath))
        {
            error = $"VST2 DLL not found: {PluginPath}";
            return false;
        }

        try
        {
            SampleRate = Math.Clamp(sampleRate, 8000, 384000);
            BlockSize = Math.Clamp(blockSize, 32, 8192);

            _timeInfoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<VstTimeInfo>());
            UpdateTimeInfo();

            string dir = Path.GetDirectoryName(PluginPath) ?? "";
            _pluginDirPtr = Marshal.StringToHGlobalAnsi(dir);

            _hostCallback = HandleAudioMaster;

            _hModule = LoadLibraryExW(PluginPath, IntPtr.Zero, LOAD_WITH_ALTERED_SEARCH_PATH);
            if (_hModule == IntPtr.Zero)
            {
                int winErr = Marshal.GetLastWin32Error();
                error = winErr == 193
                    ? "Plugin is 32-bit (x86) or invalid image; AudioRouteMap requires 64-bit (x64) VST2 DLLs."
                    : $"LoadLibrary failed (Win32 error {winErr}) for {Path.GetFileName(PluginPath)}.";
                Dispose();
                return false;
            }

            IntPtr entry = GetProcAddress(_hModule, "VSTPluginMain");
            if (entry == IntPtr.Zero)
                entry = GetProcAddress(_hModule, "main");
            if (entry == IntPtr.Zero)
            {
                error = $"DLL does not export VSTPluginMain or main: {Path.GetFileName(PluginPath)}.";
                Dispose();
                return false;
            }

            var mainFn = Marshal.GetDelegateForFunctionPointer<VstPluginMainDelegate>(entry);
            _effectPtr = mainFn(_hostCallback);
            if (_effectPtr == IntPtr.Zero)
            {
                error = "Plugin entry returned null AEffect pointer.";
                Dispose();
                return false;
            }

            _effect = (AEffect*)_effectPtr;
            if (_effect->Magic != K_EFFECT_MAGIC)
            {
                error = $"Invalid VST2 magic header: 0x{_effect->Magic:X8}.";
                Dispose();
                return false;
            }

            if (_effect->Dispatcher == IntPtr.Zero)
            {
                error = "Plugin has null dispatcher function.";
                Dispose();
                return false;
            }

            _dispatcher = Marshal.GetDelegateForFunctionPointer<AEffectDispatcherProc>(_effect->Dispatcher);
            if (_effect->ProcessReplacing != IntPtr.Zero)
                _processReplacing = Marshal.GetDelegateForFunctionPointer<AEffectProcessProc>(_effect->ProcessReplacing);
            if (_effect->SetParameter != IntPtr.Zero)
                _setParameter = Marshal.GetDelegateForFunctionPointer<AEffectSetParameterProc>(_effect->SetParameter);
            if (_effect->GetParameter != IntPtr.Zero)
                _getParameter = Marshal.GetDelegateForFunctionPointer<AEffectGetParameterProc>(_effect->GetParameter);

            NumInputs = Math.Max(0, _effect->NumInputs);
            NumOutputs = Math.Max(0, _effect->NumOutputs);
            NumParams = Math.Max(0, _effect->NumParams);
            NumPrograms = Math.Max(0, _effect->NumPrograms);
            InitialDelaySamples = Math.Max(0, _effect->InitialDelay);
            HasEditor = (_effect->Flags & EffFlagsHasEditor) != 0;
            CanReplacing = (_effect->Flags & EffFlagsCanReplacing) != 0 && _processReplacing != null;
            UsesChunks = (_effect->Flags & EffFlagsProgramChunks) != 0;
            IsSynth = (_effect->Flags & EffFlagsIsSynth) != 0;

            if (!CanReplacing)
            {
                error = "Plugin does not implement float32 processReplacing.";
                Dispose();
                return false;
            }

            lock (_dispatchLock)
            {
                Dispatch(EffOpen, 0, IntPtr.Zero, IntPtr.Zero, 0f);
                Dispatch(EffSetSampleRate, 0, IntPtr.Zero, IntPtr.Zero, SampleRate);
                Dispatch(EffSetBlockSize, 0, new IntPtr(BlockSize), IntPtr.Zero, 0f);
                Dispatch(EffMainsChanged, 0, new IntPtr(1), IntPtr.Zero, 0f);
                Dispatch(EffStartProcess, 0, IntPtr.Zero, IntPtr.Zero, 0f);

                EffectName = ReadDispatcherString(EffGetEffectName, 64);
                if (string.IsNullOrWhiteSpace(EffectName))
                    EffectName = ReadDispatcherString(EffGetProductString, 64);
                if (string.IsNullOrWhiteSpace(EffectName))
                    EffectName = Path.GetFileNameWithoutExtension(PluginPath);
                VendorName = ReadDispatcherString(EffGetVendorString, 64);
                InitialDelaySamples = Math.Max(0, _effect->InitialDelay);
            }

            AllocateChannelPtrTables();
            _isProcessing = true;
            return true;
        }
        catch (Exception ex)
        {
            error = $"VST2 load exception: {ex.Message}";
            Dispose();
            return false;
        }
    }

    private void AllocateChannelPtrTables()
    {
        int inCh = Math.Max(2, NumInputs);
        int outCh = Math.Max(2, NumOutputs);

        _inPtrArray = Marshal.AllocHGlobal(inCh * IntPtr.Size);
        _outPtrArray = Marshal.AllocHGlobal(outCh * IntPtr.Size);

        if (inCh > 2)
        {
            _extraInBufs = new float[inCh - 2][];
            _extraInHandles = new GCHandle[inCh - 2];
            for (int i = 0; i < inCh - 2; i++)
            {
                _extraInBufs[i] = new float[BlockSize];
                _extraInHandles[i] = GCHandle.Alloc(_extraInBufs[i], GCHandleType.Pinned);
            }
        }
        if (outCh > 2)
        {
            _extraOutBufs = new float[outCh - 2][];
            _extraOutHandles = new GCHandle[outCh - 2];
            for (int i = 0; i < outCh - 2; i++)
            {
                _extraOutBufs[i] = new float[BlockSize];
                _extraOutHandles[i] = GCHandle.Alloc(_extraOutBufs[i], GCHandleType.Pinned);
            }
        }
    }

    public void ProcessStereo(float* inL, float* inR, float* outL, float* outR, int frames)
    {
        float** inArr = stackalloc float*[2];
        float** outArr = stackalloc float*[2];
        inArr[0] = inL; inArr[1] = inR;
        outArr[0] = outL; outArr[1] = outR;
        ProcessMulti(inArr, 2, outArr, 2, frames);
    }

    /// <summary>
    /// True multi-channel VST 2.4 processing (mono, stereo, quad, 5.1, 7.1, up to NumInputs/NumOutputs).
    /// Binds real caller planar float32 buffers directly for all supplied channels with zero heap allocations.
    /// </summary>
    public void ProcessMulti(float** inChs, int inCount, float** outChs, int outCount, int frames)
    {
        if (!_isProcessing || _isDisposed || _processReplacing == null || _effectPtr == IntPtr.Zero)
            return;

        if (frames <= 0 || inChs == null || outChs == null || inCount <= 0 || outCount <= 0) return;

        int inCh = Math.Max(2, NumInputs);
        int outCh = Math.Max(2, NumOutputs);

        // Guard against buffer overrun if a driver delivers a block larger than BlockSize
        if (frames > BlockSize)
        {
            int pos = 0;
            float** subIn = stackalloc float*[inCount];
            float** subOut = stackalloc float*[outCount];
            while (pos < frames)
            {
                int chunk = Math.Min(BlockSize, frames - pos);
                for (int c = 0; c < inCount; c++) subIn[c] = inChs[c] + pos;
                for (int c = 0; c < outCount; c++) subOut[c] = outChs[c] + pos;
                ProcessMulti(subIn, inCount, subOut, outCount, chunk);
                pos += chunk;
            }
            return;
        }

        float** inPtrs = (float**)_inPtrArray;
        float** outPtrs = (float**)_outPtrArray;

        for (int i = 0; i < inCh; i++)
        {
            if (i < inCount && inChs[i] != null)
            {
                inPtrs[i] = inChs[i];
            }
            else if (i >= 2 && _extraInHandles != null && (i - 2) < _extraInHandles.Length)
            {
                float* p = (float*)_extraInHandles[i - 2].AddrOfPinnedObject();
                int clr = Math.Min(frames, BlockSize);
                for (int s = 0; s < clr; s++) p[s] = 0f;
                inPtrs[i] = p;
            }
            else
            {
                inPtrs[i] = inChs[0];
            }
        }

        for (int i = 0; i < outCh; i++)
        {
            if (i < outCount && outChs[i] != null)
            {
                outPtrs[i] = outChs[i];
            }
            else if (i >= 2 && _extraOutHandles != null && (i - 2) < _extraOutHandles.Length)
            {
                outPtrs[i] = (float*)_extraOutHandles[i - 2].AddrOfPinnedObject();
            }
            else
            {
                outPtrs[i] = outChs[0];
            }
        }

        _processReplacing(_effectPtr, inPtrs, outPtrs, frames);

        // If mono output plugin driving stereo+, mirror L to R
        if (NumOutputs == 1 && outCount > 1 && outChs[1] != null)
        {
            float* l = outChs[0];
            float* r = outChs[1];
            for (int s = 0; s < frames; s++) r[s] = l[s];
        }

        _samplePos += frames;
        UpdateTimeInfo();
    }

    public string? GetStateBase64()
    {
        if (_isDisposed || _effectPtr == IntPtr.Zero) return null;
        lock (_dispatchLock)
        {
            try
            {
                if (UsesChunks)
                {
                    IntPtr dataPtr = IntPtr.Zero;
                    int size = (int)Dispatch(EffGetChunk, 0, IntPtr.Zero, new IntPtr(&dataPtr), 0f);
                    if (size > 0 && size < 4 * 1024 * 1024 && dataPtr != IntPtr.Zero)
                    {
                        byte[] bytes = new byte[size];
                        Marshal.Copy(dataPtr, bytes, 0, size);
                        return "C:" + Convert.ToBase64String(bytes);
                    }
                }
                else if (NumParams > 0 && _getParameter != null)
                {
                    int n = Math.Min(NumParams, 512);
                    float[] vals = new float[n];
                    for (int i = 0; i < n; i++) vals[i] = _getParameter(_effectPtr, i);
                    byte[] bytes = new byte[n * sizeof(float)];
                    Buffer.BlockCopy(vals, 0, bytes, 0, bytes.Length);
                    return "P:" + Convert.ToBase64String(bytes);
                }
            }
            catch (Exception ex) { AppLog.Trace("Vst2.GetState", ex); }
        }
        return null;
    }

    public void SetStateBase64(string? state)
    {
        if (string.IsNullOrWhiteSpace(state) || _isDisposed || _effectPtr == IntPtr.Zero) return;
        lock (_dispatchLock)
        {
            try
            {
                if (state.StartsWith("C:", StringComparison.Ordinal))
                {
                    byte[] bytes = Convert.FromBase64String(state[2..]);
                    fixed (byte* p = bytes)
                    {
                        Dispatch(EffSetChunk, 0, new IntPtr(bytes.Length), new IntPtr(p), 0f);
                    }
                }
                else if (state.StartsWith("P:", StringComparison.Ordinal) && _setParameter != null)
                {
                    byte[] bytes = Convert.FromBase64String(state[2..]);
                    int count = Math.Min(bytes.Length / sizeof(float), NumParams);
                    float[] vals = new float[count];
                    Buffer.BlockCopy(bytes, 0, vals, 0, count * sizeof(float));
                    for (int i = 0; i < count; i++)
                        _setParameter(_effectPtr, i, vals[i]);
                }
            }
            catch (Exception ex) { AppLog.Trace("Vst2.SetState", ex); }
        }
    }

    public (bool ok, string message) OpenEditor(string title, Action<string?>? onStateSaved = null)
    {
        if (_isDisposed || _effectPtr == IntPtr.Zero)
            return (false, "Plugin engine is not loaded.");
        if (!HasEditor)
            return (false, $"{EffectName} does not expose a native VST2 GUI editor.");

        _onStateSaved = onStateSaved;

        try
        {
            return VstUiThread.Invoke<(bool ok, string message)>(() =>
            {
                if (_isDisposed || _effectPtr == IntPtr.Zero)
                    return (false, "Plugin engine is not loaded.");

                var existing = _editorForm;
                if (existing != null && !existing.IsDisposed)
                {
                    existing.WindowState = Forms.FormWindowState.Normal;
                    existing.Activate();
                    existing.BringToFront();
                    return (true, $"Brought {EffectName} editor to front.");
                }

                int width = 760;
                int height = 460;
                lock (_dispatchLock)
                {
                    IntPtr rectPtr = IntPtr.Zero;
                    Dispatch(EffEditGetRect, 0, IntPtr.Zero, new IntPtr(&rectPtr), 0f);
                    if (rectPtr != IntPtr.Zero)
                    {
                        var rect = Marshal.PtrToStructure<ERect>(rectPtr);
                        int rw = rect.Right - rect.Left;
                        int rh = rect.Bottom - rect.Top;
                        if (rw >= 120 && rw <= 3840) width = rw;
                        if (rh >= 80 && rh <= 2160) height = rh;
                    }
                }

                var form = new Forms.Form
                {
                    Text = $"{title} — AudioRouteMap VST2 Live",
                    AutoScaleMode = Forms.AutoScaleMode.None,
                    FormBorderStyle = Forms.FormBorderStyle.FixedDialog,
                    MaximizeBox = false,
                    StartPosition = Forms.FormStartPosition.CenterScreen,
                    ClientSize = new Drawing.Size(width, height),
                    BackColor = Drawing.Color.FromArgb(14, 18, 28)
                };

                _editorForm = form;
                form.Show();

                // Now that form.Handle exists on the SAME STA host thread as VSTPluginMain, open native editor!
                lock (_dispatchLock)
                {
                    if (!_isDisposed && _effectPtr != IntPtr.Zero && !form.IsDisposed)
                        EffEditOpenResult = Dispatch(EffEditOpen, 0, IntPtr.Zero, form.Handle, 0f);

                    IntPtr rectPtr = IntPtr.Zero;
                    Dispatch(EffEditGetRect, 0, IntPtr.Zero, new IntPtr(&rectPtr), 0f);
                    if (rectPtr != IntPtr.Zero)
                    {
                        var rect = Marshal.PtrToStructure<ERect>(rectPtr);
                        int rw = rect.Right - rect.Left;
                        int rh = rect.Bottom - rect.Top;
                        EditorRectInfo = $"{rw}x{rh} (L={rect.Left},T={rect.Top},R={rect.Right},B={rect.Bottom})";
                        if (rw >= 120 && rw <= 3840 && rh >= 80 && rh <= 2160 && !form.IsDisposed)
                            form.ClientSize = new Drawing.Size(rw, rh);
                    }
                }

                form.Activate();
                form.BringToFront();

                _editorIdleTimer = new Forms.Timer { Interval = 50 };
                _editorIdleTimer.Tick += (_, _) =>
                {
                    if (_isDisposed || form.IsDisposed || !form.Visible || form.WindowState == Forms.FormWindowState.Minimized) return;
                    if (!Monitor.TryEnter(_dispatchLock)) return;
                    try
                    {
                        if (!_isDisposed && _effectPtr != IntPtr.Zero)
                            Dispatch(EffEditIdle, 0, IntPtr.Zero, IntPtr.Zero, 0f);
                    }
                    catch (Exception ex) { AppLog.Trace("Vst2.EffEditIdle", ex); }
                    finally { Monitor.Exit(_dispatchLock); }
                };
                _editorIdleTimer.Start();

                form.FormClosing += (_, _) => CloseEditorInternal(saveState: true);
                return (true, $"Opened native VST2 editor for {EffectName}.");
            });
        }
        catch (Exception ex)
        {
            LastEditorError = ex.ToString();
            try { VstUiThread.Invoke(() => CloseEditorInternal(saveState: false)); } catch (Exception ceEx) { AppLog.Trace("Vst2.CloseAfterOpenFail", ceEx); }
            return (false, $"Failed to open plugin editor: {ex.Message}");
        }
    }

    public void CloseEditorInternal(bool saveState)
    {
        try
        {
            if (_editorIdleTimer != null)
            {
                _editorIdleTimer.Stop();
                _editorIdleTimer.Dispose();
                _editorIdleTimer = null;
            }

            if (saveState && !_isDisposed && _effectPtr != IntPtr.Zero)
            {
                string? state = GetStateBase64();
                _onStateSaved?.Invoke(state);
            }

            if (!_isDisposed && _effectPtr != IntPtr.Zero && _editorForm != null)
            {
                lock (_dispatchLock)
                {
                    Dispatch(EffEditClose, 0, IntPtr.Zero, IntPtr.Zero, 0f);
                }
            }
        }
        catch (Exception ex) { AppLog.Trace("Vst2.CloseEditorInternal", ex); }
        _editorForm = null;
    }

    public void CloseEditorFromAnyThread()
    {
        try
        {
            VstUiThread.Invoke(() =>
            {
                var form = _editorForm;
                if (form != null && !form.IsDisposed)
                {
                    try { form.Close(); } catch (Exception cEx) { AppLog.Trace("Vst2.FormClose", cEx); }
                    try { form.Dispose(); } catch (Exception dEx) { AppLog.Trace("Vst2.FormDispose", dEx); }
                }
                else
                {
                    CloseEditorInternal(saveState: true);
                }
            });
        }
        catch (Exception ex) { AppLog.Trace("Vst2.CloseEditorFromAnyThread", ex); }
    }

    public void StopProcessing()
    {
        _isProcessing = false;
    }

    private IntPtr HandleAudioMaster(IntPtr effect, int opcode, int index, IntPtr value, IntPtr ptr, float opt)
    {
        try
        {
            switch (opcode)
            {
                case AudioMasterVersion:
                    return new IntPtr(2400); // VST 2.4
                case AudioMasterCurrentId:
                    return IntPtr.Zero;
                case AudioMasterGetSampleRate:
                    return new IntPtr(SampleRate);
                case AudioMasterGetBlockSize:
                    return new IntPtr(BlockSize);
                case AudioMasterGetInputLatency:
                    return new IntPtr(BlockSize);
                case AudioMasterGetOutputLatency:
                    return new IntPtr(BlockSize + InitialDelaySamples);
                case AudioMasterGetCurrentProcessLevel:
                    return new IntPtr(2); // kVstProcessLevelRealtime
                case AudioMasterGetAutomationState:
                    return new IntPtr(1); // kVstAutomationOff
                case AudioMasterGetTime:
                    return _timeInfoPtr;
                case AudioMasterGetVendorString:
                    WriteAnsiToBuffer(ptr, "AudioRouteMap");
                    return new IntPtr(1);
                case AudioMasterGetProductString:
                    WriteAnsiToBuffer(ptr, "AudioRouteMap VST2 Host");
                    return new IntPtr(1);
                case AudioMasterGetVendorVersion:
                    return new IntPtr(1500);
                case AudioMasterGetLanguage:
                    return new IntPtr(1); // kVstLangEnglish
                case AudioMasterGetDirectory:
                    return _pluginDirPtr;
                case AudioMasterCanDo:
                    if (ptr != IntPtr.Zero)
                    {
                        string? feat = Marshal.PtrToStringAnsi(ptr);
                        if (feat is "sizeWindow" or "supplyIdle" or "sendVstEvents" or "receiveVstEvents" or "sendVstTimeInfo")
                            return new IntPtr(1);
                    }
                    return IntPtr.Zero;
                case AudioMasterSizeWindow:
                    ResizeEditorWindow(index, (int)value);
                    return new IntPtr(1);
                case AudioMasterAutomate:
                case AudioMasterBeginEdit:
                case AudioMasterEndEdit:
                case AudioMasterUpdateDisplay:
                case AudioMasterIdle:
                case AudioMasterIOChanged:
                case AudioMasterProcessEvents:
                    return new IntPtr(1);
                default:
                    return IntPtr.Zero;
            }
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    private void ResizeEditorWindow(int width, int height)
    {
        var form = _editorForm;
        if (form == null || form.IsDisposed) return;
        if (width < 120 || width > 3840 || height < 80 || height > 2160) return;
        try
        {
            if (form.InvokeRequired)
                form.BeginInvoke(() => { if (!form.IsDisposed) form.ClientSize = new Drawing.Size(width, height); });
            else
                form.ClientSize = new Drawing.Size(width, height);
        }
        catch (Exception ex) { AppLog.Trace("Vst2.ResizeEditorWindow", ex); }
    }

    private void UpdateTimeInfo()
    {
        if (_timeInfoPtr == IntPtr.Zero) return;
        var ti = (VstTimeInfo*)_timeInfoPtr;
        ti->SamplePos = _samplePos;
        ti->SampleRate = SampleRate;
        ti->NanoSeconds = Environment.TickCount64 * 1_000_000.0;
        ti->Tempo = 120.0;
        ti->TimeSigNumerator = 4;
        ti->TimeSigDenominator = 4;
        ti->PpqPos = (_samplePos / (double)SampleRate) * 2.0;
        ti->Flags = (1 << 1) | (1 << 9) | (1 << 10) | (1 << 13); // NanosValid | TempoValid | TimeSigValid | PpqPosValid
    }

    private IntPtr Dispatch(int opcode, int index, IntPtr value, IntPtr ptr, float opt)
    {
        if (_dispatcher == null || _effectPtr == IntPtr.Zero) return IntPtr.Zero;
        return _dispatcher(_effectPtr, opcode, index, value, ptr, opt);
    }

    private string ReadDispatcherString(int opcode, int maxLen)
    {
        IntPtr buf = Marshal.AllocHGlobal(maxLen + 4);
        try
        {
            for (int i = 0; i < maxLen + 4; i++) Marshal.WriteByte(buf, i, 0);
            Dispatch(opcode, 0, IntPtr.Zero, buf, 0f);
            return (Marshal.PtrToStringAnsi(buf) ?? "").Trim();
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    private static void WriteAnsiToBuffer(IntPtr dst, string text)
    {
        if (dst == IntPtr.Zero) return;
        byte[] bytes = Encoding.ASCII.GetBytes(text);
        int len = Math.Min(bytes.Length, 62);
        Marshal.Copy(bytes, 0, dst, len);
        Marshal.WriteByte(dst, len, 0);
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isProcessing = false;
        _isDisposed = true;

        try
        {
            VstUiThread.Invoke(() =>
            {
                var form = _editorForm;
                if (form != null && !form.IsDisposed)
                {
                    try { form.Close(); } catch (Exception ex) { AppLog.Trace("Vst2Host#1", ex); }
                    try { form.Dispose(); } catch (Exception ex) { AppLog.Trace("Vst2Host#2", ex); }
                }
                CloseEditorInternal(saveState: false);

                lock (_dispatchLock)
                {
                    try
                    {
                        if (_dispatcher != null && _effectPtr != IntPtr.Zero)
                        {
                            Dispatch(EffStopProcess, 0, IntPtr.Zero, IntPtr.Zero, 0f);
                            Dispatch(EffMainsChanged, 0, IntPtr.Zero, IntPtr.Zero, 0f);
                            Dispatch(EffClose, 0, IntPtr.Zero, IntPtr.Zero, 0f);
                        }
                    }
                    catch (Exception ex) { AppLog.Trace("Vst2.DisposeDispatch", ex); }
                    _dispatcher = null;
                    _processReplacing = null;
                    _setParameter = null;
                    _getParameter = null;
                    _effect = null;
                    _effectPtr = IntPtr.Zero;
                }

                // Keep JUCE VST2 DLLs mapped during process lifetime to avoid 0xc0000409 __fastfail in ntdll
                // when background worker threads / timers inside the plugin finish unwinding after EffClose.
                _hModule = IntPtr.Zero;
            });
        }
        catch (Exception ex) { AppLog.Trace("Vst2.Dispose", ex); }

        if (_inPtrArray != IntPtr.Zero) { Marshal.FreeHGlobal(_inPtrArray); _inPtrArray = IntPtr.Zero; }
        if (_outPtrArray != IntPtr.Zero) { Marshal.FreeHGlobal(_outPtrArray); _outPtrArray = IntPtr.Zero; }

        if (_extraInHandles != null)
        {
            foreach (var h in _extraInHandles) if (h.IsAllocated) h.Free();
            _extraInHandles = null;
        }
        if (_extraOutHandles != null)
        {
            foreach (var h in _extraOutHandles) if (h.IsAllocated) h.Free();
            _extraOutHandles = null;
        }

        if (_timeInfoPtr != IntPtr.Zero) { Marshal.FreeHGlobal(_timeInfoPtr); _timeInfoPtr = IntPtr.Zero; }
        if (_pluginDirPtr != IntPtr.Zero) { Marshal.FreeHGlobal(_pluginDirPtr); _pluginDirPtr = IntPtr.Zero; }
        _hostCallback = null;
    }
}
