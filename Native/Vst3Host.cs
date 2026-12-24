using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using AudioRouteMap.Services;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace AudioRouteMap.Native;

/// <summary>
/// Pure managed x64 VST3 native plugin host (zero external C++ SDK dependencies).
/// Uses Windows COM_COMPATIBLE=1 VST3 binary ABI directly:
/// LoadLibraryExW -> InitDll -> GetPluginFactory -> IPluginFactory -> IComponent + IAudioProcessor + IEditController + IPlugView.
/// </summary>
internal sealed unsafe class Vst3Host : IDisposable
{
    private const uint LOAD_WITH_ALTERED_SEARCH_PATH = 0x00000008;

    // Official Steinberg VST3 COM_COMPATIBLE GUIDs (Windows x64)
    private static readonly Guid IID_FUnknown = new("00000000-0000-0000-C000-000000000046");
    private static readonly Guid IID_IPluginFactory = new("7A4D811C-5211-4A1F-AED9-D2EE0B43BF9F");
    private static readonly Guid IID_IComponent = new("E831FF31-F2D5-4301-928E-BBEE25697802");
    private static readonly Guid IID_IAudioProcessor = new("42043F99-B7DA-453C-A569-E79D9AAEC33D");
    private static readonly Guid IID_IEditController = new("DCD7BBE3-7742-448D-A874-AACC979C759E");
    private static readonly Guid IID_IHostApplication = new("58E595CC-DB2D-4969-8B6A-AF8C36A664E5");
    private static readonly Guid IID_IConnectionPoint = new("70A4156F-6E6E-4026-9891-48BFAA60D8D1");
    private static readonly Guid IID_IPlugFrame = new("367FAF01-AFA9-4693-8D4D-A2A0ED0882A3");

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate bool InitDllDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate bool ExitDllDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr GetPluginFactoryDelegate();

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int QueryInterfaceFn(IntPtr self, byte* iid, out IntPtr obj);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint AddRefFn(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ReleaseFn(IntPtr self);

    // IPluginFactory
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CountClassesFn(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetClassInfoFn(IntPtr self, int index, PClassInfo* info);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateInstanceFn(IntPtr self, byte* cid, byte* iid, out IntPtr obj);

    // IPluginBase / IComponent
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int InitializeFn(IntPtr self, IntPtr context);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int TerminateFn(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetControllerClassIdFn(IntPtr self, byte* cid);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetBusCountFn(IntPtr self, int type, int dir);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ActivateBusFn(IntPtr self, int type, int dir, int index, byte state);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetActiveFn(IntPtr self, byte state);

    // IAudioProcessor
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetBusArrangementsFn(IntPtr self, ulong* inputs, int numIns, ulong* outputs, int numOuts);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetBusArrangementFn(IntPtr self, int dir, int busIndex, out ulong arr);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetupProcessingFn(IntPtr self, ProcessSetup* setup);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetProcessingFn(IntPtr self, byte state);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ProcessFn(IntPtr self, ProcessData* data);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint GetLatencySamplesFn(IntPtr self);

    // IComponent::getState / setState (slots 12 and 13 after IUnknown 0..2, IPluginBase 3..4, IComponent 5..11)
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetSetStateFn(IntPtr self, IntPtr stateStream);

    // IBStream callbacks (pure C# managed COM vtable for zero-SDK VST3 preset save/restore)
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int StreamReadFn(IntPtr self, byte* buffer, int numBytes, int* numBytesRead);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int StreamWriteFn(IntPtr self, byte* buffer, int numBytes, int* numBytesWritten);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int StreamSeekFn(IntPtr self, long pos, int mode, long* result);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int StreamTellFn(IntPtr self, long* pos);

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    private struct ProcessContext
    {
        public uint State;            // kPlaying=1<<1, kTempoValid=1<<10, kProjectTimeMusicValid=1<<9
        public double SampleRate;
        public long ProjectTimeSamples;
        public long SystemTime;
        public long ContinousTimeSamples;
        public double ProjectTimeMusic;
        public double BarPositionMusic;
        public double CycleStartMusic;
        public double CycleEndMusic;
        public double Tempo;
        public int TimeSigNumerator;
        public int TimeSigDenominator;
        public int SmpteOffsetSubframes;
        public int FrameRateFramesPerSecond;
        public int FrameRateFlags;
        public int SamplesToNextClock;
    }

    // IEditController / IPlugView / IConnectionPoint
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ConnectFn(IntPtr self, IntPtr other);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetComponentHandlerFn(IntPtr self, IntPtr handler);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate IntPtr CreateViewFn(IntPtr self, byte* name);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int IsPlatformTypeSupportedFn(IntPtr self, byte* type);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int AttachedFn(IntPtr self, IntPtr parent, byte* type);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int RemovedFn(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetSizeFn(IntPtr self, ViewRect* size);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int OnSizeFn(IntPtr self, ViewRect* newSize);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetFrameFn(IntPtr self, IntPtr frame);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CanResizeFn(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CheckSizeConstraintFn(IntPtr self, ViewRect* rect);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int FrameResizeViewFn(IntPtr self, IntPtr view, ViewRect* newSize);

    // Minimal IHostApplication callback delegates (kept rooted!)
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int HostGetNameFn(IntPtr self, char* name);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int HostCreateInstanceFn(IntPtr self, byte* cid, byte* iid, out IntPtr obj);

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct PClassInfo
    {
        public fixed byte Cid[16];
        public int Cardinality;
        public fixed byte Category[32];
        public fixed byte Name[64];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessSetup
    {
        public int ProcessMode;        // 0 = kRealtime
        public int SymbolicSampleSize; // 0 = kSample32
        public int MaxSamplesPerBlock;
        public double SampleRate;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioBusBuffers
    {
        public int NumChannels;
        public ulong SilenceFlags;
        public float** ChannelBuffers32;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessData
    {
        public int ProcessMode;        // 0 = kRealtime
        public int SymbolicSampleSize; // 0 = kSample32
        public int NumSamples;
        public int NumInputs;
        public int NumOutputs;
        public AudioBusBuffers* Inputs;
        public AudioBusBuffers* Outputs;
        public IntPtr InputParameterChanges;
        public IntPtr OutputParameterChanges;
        public IntPtr InputEvents;
        public IntPtr OutputEvents;
        public IntPtr ProcessContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ViewRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryExW(string lpLibFileName, IntPtr hFile, uint dwFlags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FreeLibrary(IntPtr hModule);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

    private readonly object _lock = new();
    private IntPtr _hModule;
    private ExitDllDelegate? _exitDll;
    private IntPtr _factory;
    private IntPtr _component;
    private IntPtr _processor;
    private IntPtr _controller;
    private bool _controllerIsSeparate;
    private IntPtr _view;
    public string LastEditorError { get; private set; } = "";
    public int LastAttachHr { get; private set; } = -1;
    public IntPtr EditorHandle => _editorForm != null && !_editorForm.IsDisposed ? _editorForm.Handle : IntPtr.Zero;
    private int _hrCtrlInit = -1;
    private int _hrConn = -1;
    public string ControllerDebugInfo => $"ctrl=0x{_controller:X} sep={_controllerIsSeparate} initHr=0x{_hrCtrlInit:X8} connHr=0x{_hrConn:X8} params={GetParamCountSafe()}";
    private int GetParamCountSafe()
    {
        if (_controller == IntPtr.Zero) return -1;
        try { return GetVtbl<CountClassesFn>(_controller, 8)(_controller); } catch { return -2; }
    }
    private Forms.Form? _editorForm;
    private ManagedPlugFrame? _plugFrame;
    private bool _resizingFromPlugin;

    // Minimal COM IHostApplication object allocated unmanaged + rooted delegates
    private IntPtr _hostObj;
    private IntPtr _hostVtbl;
    private QueryInterfaceFn? _hQi;
    private AddRefFn? _hAddRef;
    private ReleaseFn? _hRelease;
    private HostGetNameFn? _hGetName;
    private HostCreateInstanceFn? _hCreate;

    // Pre-allocated audio buffer descriptors (multi-channel up to 8ch)
    private IntPtr _inChPtrs;
    private IntPtr _outChPtrs;
    private IntPtr _inBusBuf;
    private IntPtr _outBusBuf;
    private float[][]? _extraInBufs;
    private float[][]? _extraOutBufs;
    private GCHandle[]? _extraInHandles;
    private GCHandle[]? _extraOutHandles;
    private int _busInChannels = 2;
    private int _busOutChannels = 2;
    private ProcessFn? _processFn;

    private volatile bool _isDisposed;
    private volatile bool _isProcessing;

    public string PluginPath { get; }
    public string EffectName { get; private set; } = "";
    public string VendorName { get; private set; } = "";
    public int NumInputs { get; private set; } = 2;
    public int NumOutputs { get; private set; } = 2;
    public int InitialDelaySamples { get; private set; }
    public bool HasEditor => _controller != IntPtr.Zero;
    public int SampleRate { get; private set; } = 48000;
    public int BlockSize { get; private set; } = 512;

    public Vst3Host(string vst3Path)
    {
        PluginPath = ResolveBinaryPath(vst3Path);
    }

    public static string ResolveBinaryPath(string path)
    {
        if (Directory.Exists(path))
        {
            string winDir = Path.Combine(path, "Contents", "x86_64-win");
            if (Directory.Exists(winDir))
                return Directory.EnumerateFiles(winDir, "*.vst3").FirstOrDefault() ?? path;
        }
        return path;
    }

    private static T GetVtbl<T>(IntPtr obj, int slot) where T : Delegate
    {
        IntPtr vtbl = *(IntPtr*)obj;
        IntPtr fn = *((IntPtr*)vtbl + slot);
        return Marshal.GetDelegateForFunctionPointer<T>(fn);
    }

    private void CreateHostApplication()
    {
        _hQi = (IntPtr self, byte* iidPtr, out IntPtr outPtr) =>
        {
            Guid iid = new(new ReadOnlySpan<byte>(iidPtr, 16));
            if (iid == IID_FUnknown || iid == IID_IHostApplication)
            {
                outPtr = self;
                return 0;
            }
            outPtr = IntPtr.Zero;
            return unchecked((int)0x80004002); // E_NOINTERFACE
        };
        _hAddRef = _ => 1u;
        _hRelease = _ => 1u;
        _hGetName = (_, nameBuf) =>
        {
            string n = "AudioRouteMap VST3 Host";
            int len = Math.Min(n.Length, 126);
            for (int i = 0; i < len; i++) nameBuf[i] = n[i];
            nameBuf[len] = '\0';
            return 0;
        };
        _hCreate = (IntPtr _, byte* _, byte* _, out IntPtr obj) => { obj = IntPtr.Zero; return unchecked((int)0x80004001); }; // E_NOTIMPL

        _hostVtbl = Marshal.AllocHGlobal(5 * IntPtr.Size);
        IntPtr* vt = (IntPtr*)_hostVtbl;
        vt[0] = Marshal.GetFunctionPointerForDelegate(_hQi);
        vt[1] = Marshal.GetFunctionPointerForDelegate(_hAddRef);
        vt[2] = Marshal.GetFunctionPointerForDelegate(_hRelease);
        vt[3] = Marshal.GetFunctionPointerForDelegate(_hGetName);
        vt[4] = Marshal.GetFunctionPointerForDelegate(_hCreate);

        _hostObj = Marshal.AllocHGlobal(IntPtr.Size);
        *(IntPtr*)_hostObj = _hostVtbl;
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
            error = $"VST3 binary not found: {PluginPath}";
            return false;
        }

        try
        {
            SampleRate = Math.Clamp(sampleRate, 8000, 384000);
            BlockSize = Math.Clamp(blockSize, 32, 8192);
            CreateHostApplication();

            _hModule = LoadLibraryExW(PluginPath, IntPtr.Zero, LOAD_WITH_ALTERED_SEARCH_PATH);
            if (_hModule == IntPtr.Zero)
            {
                error = $"LoadLibrary failed (Win32 error {Marshal.GetLastWin32Error()}) for {Path.GetFileName(PluginPath)}.";
                Dispose();
                return false;
            }

            IntPtr initPtr = GetProcAddress(_hModule, "InitDll");
            if (initPtr != IntPtr.Zero)
            {
                var initDll = Marshal.GetDelegateForFunctionPointer<InitDllDelegate>(initPtr);
                initDll();
            }
            IntPtr exitPtr = GetProcAddress(_hModule, "ExitDll");
            if (exitPtr != IntPtr.Zero)
                _exitDll = Marshal.GetDelegateForFunctionPointer<ExitDllDelegate>(exitPtr);

            IntPtr factoryFnPtr = GetProcAddress(_hModule, "GetPluginFactory");
            if (factoryFnPtr == IntPtr.Zero)
            {
                error = $"Binary does not export GetPluginFactory: {Path.GetFileName(PluginPath)}.";
                Dispose();
                return false;
            }

            var getFactory = Marshal.GetDelegateForFunctionPointer<GetPluginFactoryDelegate>(factoryFnPtr);
            _factory = getFactory();
            if (_factory == IntPtr.Zero)
            {
                error = "GetPluginFactory returned null.";
                Dispose();
                return false;
            }

            // IPluginFactory vtable: 3=getFactoryInfo, 4=countClasses, 5=getClassInfo, 6=createInstance
            int count = GetVtbl<CountClassesFn>(_factory, 4)(_factory);
            var getClass = GetVtbl<GetClassInfoFn>(_factory, 5);
            byte[] audioCid = new byte[16];
            bool foundAudio = false;
            for (int i = 0; i < count; i++)
            {
                PClassInfo info;
                if (getClass(_factory, i, &info) != 0) continue;
                string cat = Marshal.PtrToStringAnsi(new IntPtr(info.Category)) ?? "";
                if (cat.Equals("Audio Module Class", StringComparison.OrdinalIgnoreCase))
                {
                    EffectName = (Marshal.PtrToStringAnsi(new IntPtr(info.Name)) ?? "").Trim();
                    Marshal.Copy(new IntPtr(info.Cid), audioCid, 0, 16);
                    foundAudio = true;
                    break;
                }
            }
            if (!foundAudio)
            {
                error = "No VST3 'Audio Module Class' exported by plugin.";
                Dispose();
                return false;
            }

            byte[] iidComp = IID_IComponent.ToByteArray();
            var createInst = GetVtbl<CreateInstanceFn>(_factory, 6);
            fixed (byte* pCid = audioCid, pIid = iidComp)
            {
                if (createInst(_factory, pCid, pIid, out _component) != 0 || _component == IntPtr.Zero)
                {
                    error = "IPluginFactory::createInstance(IComponent) failed.";
                    Dispose();
                    return false;
                }
            }

            int hrInit = GetVtbl<InitializeFn>(_component, 3)(_component, _hostObj);
            if (hrInit != 0)
            {
                error = $"IComponent::initialize failed (0x{hrInit:X8}).";
                Dispose();
                return false;
            }

            // Query IAudioProcessor
            byte[] iidProc = IID_IAudioProcessor.ToByteArray();
            fixed (byte* pIid = iidProc)
            {
                if (GetVtbl<QueryInterfaceFn>(_component, 0)(_component, pIid, out _processor) != 0 || _processor == IntPtr.Zero)
                {
                    error = "Plugin does not implement IAudioProcessor.";
                    Dispose();
                    return false;
                }
            }

            // Query or instantiate IEditController for native GUI
            byte[] iidCtrl = IID_IEditController.ToByteArray();
            fixed (byte* pIid = iidCtrl)
            {
                if (GetVtbl<QueryInterfaceFn>(_component, 0)(_component, pIid, out _controller) != 0 || _controller == IntPtr.Zero)
                {
                    byte[] ctrlCid = new byte[16];
                    fixed (byte* pCtrlCid = ctrlCid)
                    {
                        if (GetVtbl<GetControllerClassIdFn>(_component, 5)(_component, pCtrlCid) == 0)
                        {
                            if (createInst(_factory, pCtrlCid, pIid, out _controller) == 0 && _controller != IntPtr.Zero)
                            {
                                _controllerIsSeparate = true;
                                _hrCtrlInit = GetVtbl<InitializeFn>(_controller, 3)(_controller, _hostObj);
                            }
                        }
                    }
                }
                else
                {
                    _hrCtrlInit = 0; // Same COM object as IComponent (already initialized)
                }
            }

            // Connect IConnectionPoint both ways if separate (standard VST3 handshake required by JUCE / ChowDSP / Denise Audio!)
            if (_controller != IntPtr.Zero && _controllerIsSeparate)
            {
                byte[] iidCp = IID_IConnectionPoint.ToByteArray();
                IntPtr cpComp = IntPtr.Zero, cpCtrl = IntPtr.Zero;
                fixed (byte* pCp = iidCp)
                {
                    if (GetVtbl<QueryInterfaceFn>(_component, 0)(_component, pCp, out cpComp) == 0 &&
                        GetVtbl<QueryInterfaceFn>(_controller, 0)(_controller, pCp, out cpCtrl) == 0 &&
                        cpComp != IntPtr.Zero && cpCtrl != IntPtr.Zero)
                    {
                        _hrConn = GetVtbl<ConnectFn>(cpComp, 3)(cpComp, cpCtrl);
                        GetVtbl<ConnectFn>(cpCtrl, 3)(cpCtrl, cpComp);
                    }
                    if (cpComp != IntPtr.Zero) try { GetVtbl<ReleaseFn>(cpComp, 2)(cpComp); } catch (Exception ex) { AppLog.Trace("Vst3.RelCpComp", ex); }
                    if (cpCtrl != IntPtr.Zero) try { GetVtbl<ReleaseFn>(cpCtrl, 2)(cpCtrl); } catch (Exception ex) { AppLog.Trace("Vst3.RelCpCtrl", ex); }
                }
            }

            // Activate main audio input & output buses and inspect real multi-channel arrangement (up to 8ch)
            int inBuses = GetVtbl<GetBusCountFn>(_component, 7)(_component, 0, 0);
            int outBuses = GetVtbl<GetBusCountFn>(_component, 7)(_component, 0, 1);
            var activateBus = GetVtbl<ActivateBusFn>(_component, 10);
            if (inBuses > 0) activateBus(_component, 0, 0, 0, 1);
            if (outBuses > 0) activateBus(_component, 0, 1, 0, 1);

            ulong detectedInArr = 0x3UL;
            ulong detectedOutArr = 0x3UL;
            var getArr = GetVtbl<GetBusArrangementFn>(_processor, 4);
            if (inBuses > 0 && getArr(_processor, 0, 0, out ulong rawIn) == 0 && rawIn != 0) detectedInArr = rawIn;
            if (outBuses > 0 && getArr(_processor, 1, 0, out ulong rawOut) == 0 && rawOut != 0) detectedOutArr = rawOut;

            int inCount = inBuses > 0 ? Math.Clamp(BitOperations.PopCount(detectedInArr), 1, 8) : 0;
            int outCount = outBuses > 0 ? Math.Clamp(BitOperations.PopCount(detectedOutArr), 1, 8) : 2;
            // Honor native multi-channel arrangements (Mono, Stereo, Quad, 5.1, 7.1); fall back to stereo if rejected
            ulong reqInArr = detectedInArr != 0 ? detectedInArr : 0x3UL;
            ulong reqOutArr = detectedOutArr != 0 ? detectedOutArr : 0x3UL;
            ulong* pReqIn = &reqInArr;
            ulong* pReqOut = &reqOutArr;
            int hrArr = GetVtbl<SetBusArrangementsFn>(_processor, 3)(
                _processor,
                inBuses > 0 ? pReqIn : null, inBuses > 0 ? 1 : 0,
                outBuses > 0 ? pReqOut : null, outBuses > 0 ? 1 : 0);
            if (hrArr != 0)
            {
                ulong stereo = 0x3UL;
                ulong* inArr = &stereo;
                ulong* outArr = &stereo;
                int hrFallback = GetVtbl<SetBusArrangementsFn>(_processor, 3)(_processor, inBuses > 0 ? inArr : null, inBuses > 0 ? 1 : 0, outBuses > 0 ? outArr : null, outBuses > 0 ? 1 : 0);
                if (hrFallback == 0)
                {
                    inCount = inBuses > 0 ? 2 : 0;
                    outCount = 2;
                }
            }
            NumInputs = Math.Max(0, inCount);
            NumOutputs = Math.Max(1, outCount);
            _busInChannels = Math.Max(2, NumInputs);
            _busOutChannels = Math.Max(2, NumOutputs);

            var setup = new ProcessSetup
            {
                ProcessMode = 0,        // kRealtime
                SymbolicSampleSize = 0, // kSample32
                MaxSamplesPerBlock = BlockSize,
                SampleRate = SampleRate
            };
            int hrSetup = GetVtbl<SetupProcessingFn>(_processor, 7)(_processor, &setup);
            if (hrSetup != 0)
            {
                error = $"IAudioProcessor::setupProcessing failed (0x{hrSetup:X8}).";
                Dispose();
                return false;
            }

            InitialDelaySamples = (int)Math.Min(int.MaxValue, GetVtbl<GetLatencySamplesFn>(_processor, 6)(_processor));
            GetVtbl<SetActiveFn>(_component, 11)(_component, 1);
            GetVtbl<SetProcessingFn>(_processor, 8)(_processor, 1);

            _processFn = GetVtbl<ProcessFn>(_processor, 9);
            _ctxBuf = Marshal.AllocHGlobal(Marshal.SizeOf<ProcessContext>());
            _inChPtrs = Marshal.AllocHGlobal(_busInChannels * IntPtr.Size);
            _outChPtrs = Marshal.AllocHGlobal(_busOutChannels * IntPtr.Size);
            _inBusBuf = Marshal.AllocHGlobal(Marshal.SizeOf<AudioBusBuffers>());
            _outBusBuf = Marshal.AllocHGlobal(Marshal.SizeOf<AudioBusBuffers>());
            AllocateExtraMultiBuffers();

            if (string.IsNullOrWhiteSpace(EffectName))
                EffectName = Path.GetFileNameWithoutExtension(PluginPath);

            _isProcessing = true;
            return true;
        }
        catch (Exception ex)
        {
            error = $"VST3 load exception: {ex.Message}";
            Dispose();
            return false;
        }
    }

    private long _samplePos;
    private IntPtr _ctxBuf;

    private void AllocateExtraMultiBuffers()
    {
        if (_busInChannels > 2)
        {
            _extraInBufs = new float[_busInChannels - 2][];
            _extraInHandles = new GCHandle[_busInChannels - 2];
            for (int i = 0; i < _busInChannels - 2; i++)
            {
                _extraInBufs[i] = new float[BlockSize];
                _extraInHandles[i] = GCHandle.Alloc(_extraInBufs[i], GCHandleType.Pinned);
            }
        }
        if (_busOutChannels > 2)
        {
            _extraOutBufs = new float[_busOutChannels - 2][];
            _extraOutHandles = new GCHandle[_busOutChannels - 2];
            for (int i = 0; i < _busOutChannels - 2; i++)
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
    /// True multi-channel VST3 processing (mono, stereo, quad, 5.1, 7.1 up to 8ch).
    /// Binds real caller planar float32 buffers directly for all supplied channels with zero heap allocations.
    /// </summary>
    public void ProcessMulti(float** inChs, int inCount, float** outChs, int outCount, int frames)
    {
        if (!_isProcessing || _isDisposed || _processFn == null || _processor == IntPtr.Zero || frames <= 0 || inChs == null || outChs == null || inCount <= 0 || outCount <= 0)
            return;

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

        if (_ctxBuf == IntPtr.Zero) return;

        var ctx = (ProcessContext*)_ctxBuf;
        ctx->State = (1u << 1) | (1u << 9) | (1u << 10); // kPlaying | kProjectTimeMusicValid | kTempoValid
        ctx->SampleRate = SampleRate > 0 ? SampleRate : 48000.0;
        ctx->ProjectTimeSamples = _samplePos;
        ctx->ContinousTimeSamples = _samplePos;
        ctx->Tempo = 120.0;
        ctx->TimeSigNumerator = 4;
        ctx->TimeSigDenominator = 4;
        ctx->ProjectTimeMusic = (_samplePos / ctx->SampleRate) * 2.0;

        float** inp = (float**)_inChPtrs;
        float** outp = (float**)_outChPtrs;

        for (int i = 0; i < _busInChannels; i++)
        {
            if (i < inCount && inChs[i] != null)
                inp[i] = inChs[i];
            else if (i >= 2 && _extraInHandles != null && (i - 2) < _extraInHandles.Length)
            {
                float* p = (float*)_extraInHandles[i - 2].AddrOfPinnedObject();
                int clr = Math.Min(frames, BlockSize);
                for (int s = 0; s < clr; s++) p[s] = 0f;
                inp[i] = p;
            }
            else
                inp[i] = inChs[0];
        }

        for (int i = 0; i < _busOutChannels; i++)
        {
            if (i < outCount && outChs[i] != null)
                outp[i] = outChs[i];
            else if (i >= 2 && _extraOutHandles != null && (i - 2) < _extraOutHandles.Length)
                outp[i] = (float*)_extraOutHandles[i - 2].AddrOfPinnedObject();
            else
                outp[i] = outChs[0];
        }

        var inBus = (AudioBusBuffers*)_inBusBuf;
        inBus->NumChannels = NumInputs > 0 ? _busInChannels : 0;
        inBus->SilenceFlags = 0;
        inBus->ChannelBuffers32 = inp;

        var outBus = (AudioBusBuffers*)_outBusBuf;
        outBus->NumChannels = _busOutChannels;
        outBus->SilenceFlags = 0;
        outBus->ChannelBuffers32 = outp;

        ProcessData data = new()
        {
            ProcessMode = 0,
            SymbolicSampleSize = 0,
            NumSamples = frames,
            NumInputs = NumInputs > 0 ? 1 : 0,
            NumOutputs = 1,
            Inputs = NumInputs > 0 ? inBus : null,
            Outputs = outBus,
            ProcessContext = _ctxBuf
        };
        _processFn(_processor, &data);

        if (NumOutputs == 1 && outCount > 1 && outChs[1] != null)
        {
            float* l = outChs[0];
            float* r = outChs[1];
            for (int s = 0; s < frames; s++) r[s] = l[s];
        }

        _samplePos += frames;
    }

    // Zero-SDK managed COM IBStream backed by a MemoryStream for VST3 preset persistence
    private sealed class ManagedBStream : IDisposable
    {
        private readonly MemoryStream _ms;
        public IntPtr ComPtr { get; private set; }
        private IntPtr _vtbl;
        private readonly QueryInterfaceFn _qi;
        private readonly AddRefFn _addRef;
        private readonly ReleaseFn _release;
        private readonly StreamReadFn _read;
        private readonly StreamWriteFn _write;
        private readonly StreamSeekFn _seek;
        private readonly StreamTellFn _tell;

        public ManagedBStream(byte[]? initial = null)
        {
            _ms = initial != null ? new MemoryStream(initial, writable: true) : new MemoryStream();
            _qi = (IntPtr _, byte* _, out IntPtr outObj) => { outObj = IntPtr.Zero; return unchecked((int)0x80004002); };
            _addRef = _ => 1;
            _release = _ => 1;
            _read = (IntPtr _, byte* buf, int n, int* nRead) =>
            {
                if (n <= 0 || buf == null) { if (nRead != null) *nRead = 0; return 0; }
                var span = new Span<byte>(buf, n);
                int r = _ms.Read(span);
                if (nRead != null) *nRead = r;
                return 0;
            };
            _write = (IntPtr _, byte* buf, int n, int* nWritten) =>
            {
                if (n <= 0 || buf == null) { if (nWritten != null) *nWritten = 0; return 0; }
                _ms.Write(new ReadOnlySpan<byte>(buf, n));
                if (nWritten != null) *nWritten = n;
                return 0;
            };
            _seek = (IntPtr _, long pos, int mode, long* result) =>
            {
                var orig = mode switch { 1 => SeekOrigin.Current, 2 => SeekOrigin.End, _ => SeekOrigin.Begin };
                long np = _ms.Seek(pos, orig);
                if (result != null) *result = np;
                return 0;
            };
            _tell = (IntPtr _, long* pos) => { if (pos != null) *pos = _ms.Position; return 0; };

            _vtbl = Marshal.AllocHGlobal(7 * IntPtr.Size);
            IntPtr* v = (IntPtr*)_vtbl;
            v[0] = Marshal.GetFunctionPointerForDelegate(_qi);
            v[1] = Marshal.GetFunctionPointerForDelegate(_addRef);
            v[2] = Marshal.GetFunctionPointerForDelegate(_release);
            v[3] = Marshal.GetFunctionPointerForDelegate(_read);
            v[4] = Marshal.GetFunctionPointerForDelegate(_write);
            v[5] = Marshal.GetFunctionPointerForDelegate(_seek);
            v[6] = Marshal.GetFunctionPointerForDelegate(_tell);

            ComPtr = Marshal.AllocHGlobal(IntPtr.Size);
            *(IntPtr*)ComPtr = _vtbl;
        }

        public byte[] ToArray() => _ms.ToArray();

        public void Dispose()
        {
            if (ComPtr != IntPtr.Zero) { Marshal.FreeHGlobal(ComPtr); ComPtr = IntPtr.Zero; }
            if (_vtbl != IntPtr.Zero) { Marshal.FreeHGlobal(_vtbl); _vtbl = IntPtr.Zero; }
            _ms.Dispose();
        }
    }

    public string? GetStateBase64()
    {
        if (_isDisposed || _component == IntPtr.Zero) return null;
        lock (_lock)
        {
            try
            {
                using var bs = new ManagedBStream();
                int hr = GetVtbl<GetSetStateFn>(_component, 12)(_component, bs.ComPtr);
                if (hr == 0)
                {
                    byte[] bytes = bs.ToArray();
                    if (bytes.Length > 0 && bytes.Length < 4 * 1024 * 1024)
                        return "V3:" + Convert.ToBase64String(bytes);
                }
            }
            catch (Exception ex) { AppLog.Trace("Vst3.GetState", ex); }
        }
        return null;
    }

    public void SetStateBase64(string? state)
    {
        if (string.IsNullOrWhiteSpace(state) || !state.StartsWith("V3:", StringComparison.Ordinal) ||
            _isDisposed || _component == IntPtr.Zero) return;
        lock (_lock)
        {
            try
            {
                byte[] bytes = Convert.FromBase64String(state[3..]);
                using var bs = new ManagedBStream(bytes);
                GetVtbl<GetSetStateFn>(_component, 13)(_component, bs.ComPtr);
                if (_controller != IntPtr.Zero && _controllerIsSeparate)
                {
                    using var bs2 = new ManagedBStream(bytes);
                    try { GetVtbl<GetSetStateFn>(_controller, 6)(_controller, bs2.ComPtr); } catch (Exception ceEx) { AppLog.Trace("Vst3.CtrlSetState", ceEx); }
                }
            }
            catch (Exception ex) { AppLog.Trace("Vst3.SetState", ex); }
        }
    }

    // Zero-SDK managed COM IPlugFrame supporting IPlugFrame::resizeView for resizable VST3 editors
    private sealed class ManagedPlugFrame : IDisposable
    {
        public IntPtr ComPtr { get; private set; }
        private IntPtr _vtbl;
        private readonly QueryInterfaceFn _qi;
        private readonly AddRefFn _addRef;
        private readonly ReleaseFn _release;
        private readonly FrameResizeViewFn _resizeView;

        public ManagedPlugFrame(Func<int, int, bool> onResize)
        {
            _qi = (IntPtr self, byte* iidPtr, out IntPtr outObj) =>
            {
                Guid iid = new(new ReadOnlySpan<byte>(iidPtr, 16));
                if (iid == IID_FUnknown || iid == IID_IPlugFrame)
                {
                    outObj = self;
                    return 0;
                }
                outObj = IntPtr.Zero;
                return unchecked((int)0x80004002);
            };
            _addRef = _ => 1;
            _release = _ => 1;
            _resizeView = (IntPtr _, IntPtr _, ViewRect* newSize) =>
            {
                if (newSize == null) return unchecked((int)0x80070057); // E_INVALIDARG
                int rw = newSize->Right - newSize->Left;
                int rh = newSize->Bottom - newSize->Top;
                if (rw < 120 || rw > 3840 || rh < 80 || rh > 2160) return 1; // kResultFalse
                return onResize(rw, rh) ? 0 : 1;
            };

            _vtbl = Marshal.AllocHGlobal(4 * IntPtr.Size);
            IntPtr* v = (IntPtr*)_vtbl;
            v[0] = Marshal.GetFunctionPointerForDelegate(_qi);
            v[1] = Marshal.GetFunctionPointerForDelegate(_addRef);
            v[2] = Marshal.GetFunctionPointerForDelegate(_release);
            v[3] = Marshal.GetFunctionPointerForDelegate(_resizeView);

            ComPtr = Marshal.AllocHGlobal(IntPtr.Size);
            *(IntPtr*)ComPtr = _vtbl;
        }

        public void Dispose()
        {
            if (ComPtr != IntPtr.Zero) { Marshal.FreeHGlobal(ComPtr); ComPtr = IntPtr.Zero; }
            if (_vtbl != IntPtr.Zero) { Marshal.FreeHGlobal(_vtbl); _vtbl = IntPtr.Zero; }
        }
    }

    public (bool ok, string message) OpenEditor(string title)
    {
        if (_isDisposed || _controller == IntPtr.Zero)
            return (false, "VST3 plugin does not expose an IEditController GUI.");

        try
        {
            return VstUiThread.Invoke<(bool ok, string message)>(() =>
            {
                if (_isDisposed || _controller == IntPtr.Zero)
                    return (false, "VST3 plugin is not loaded.");

                var existing = _editorForm;
                if (existing != null && !existing.IsDisposed)
                {
                    existing.WindowState = Forms.FormWindowState.Normal;
                    existing.Activate();
                    existing.BringToFront();
                    return (true, $"Brought {EffectName} VST3 editor to front.");
                }

                byte[] viewName = Encoding.ASCII.GetBytes("editor\0");
                IntPtr createdView = IntPtr.Zero;
                fixed (byte* pName = viewName)
                {
                    createdView = GetVtbl<CreateViewFn>(_controller, 17)(_controller, pName);
                }
                if (createdView == IntPtr.Zero)
                    return (false, $"{EffectName} returned null IPlugView.");
                _view = createdView;

                bool canResize = false;
                try { canResize = GetVtbl<CanResizeFn>(_view, 13)(_view) == 0; } catch (Exception crEx) { AppLog.Trace("Vst3.CanResize", crEx); }

                int w = 780, h = 480;
                ViewRect rect = new();
                if (GetVtbl<GetSizeFn>(_view, 9)(_view, &rect) == 0)
                {
                    int rw = rect.Right - rect.Left;
                    int rh = rect.Bottom - rect.Top;
                    if (rw >= 120 && rw <= 3840) w = rw;
                    if (rh >= 80 && rh <= 2160) h = rh;
                }

                var form = new Forms.Form
                {
                    Text = $"{title} — AudioRouteMap VST3 Live",
                    AutoScaleMode = Forms.AutoScaleMode.None,
                    FormBorderStyle = canResize ? Forms.FormBorderStyle.Sizable : Forms.FormBorderStyle.FixedDialog,
                    MaximizeBox = canResize,
                    MinimumSize = new Drawing.Size(160, 120),
                    StartPosition = Forms.FormStartPosition.CenterScreen,
                    ClientSize = new Drawing.Size(w, h),
                    BackColor = Drawing.Color.FromArgb(14, 18, 28)
                };
                _editorForm = form;

                // Attach IPlugFrame BEFORE attached() so plugins can query/resize cleanly
                _plugFrame = new ManagedPlugFrame((rw, rh) =>
                {
                    if (form.IsDisposed || _view == IntPtr.Zero) return false;
                    void ApplyResize()
                    {
                        if (form.IsDisposed || _view == IntPtr.Zero) return;
                        _resizingFromPlugin = true;
                        try
                        {
                            form.ClientSize = new Drawing.Size(rw, rh);
                            var nr = new ViewRect { Left = 0, Top = 0, Right = rw, Bottom = rh };
                            GetVtbl<OnSizeFn>(_view, 10)(_view, &nr);
                        }
                        catch (Exception rzEx) { AppLog.Trace("Vst3.ResizeView", rzEx); }
                        finally { _resizingFromPlugin = false; }
                    }
                    if (form.InvokeRequired) form.BeginInvoke(ApplyResize);
                    else ApplyResize();
                    return true;
                });
                try { GetVtbl<SetFrameFn>(_view, 12)(_view, _plugFrame.ComPtr); } catch (Exception sfEx) { AppLog.Trace("Vst3.SetFrame", sfEx); }

                form.Show();

                byte[] hType = Encoding.ASCII.GetBytes("HWND\0");
                fixed (byte* ph = hType)
                {
                    if (_view != IntPtr.Zero && !form.IsDisposed)
                        LastAttachHr = GetVtbl<AttachedFn>(_view, 4)(_view, form.Handle, ph);
                }

                if (canResize)
                {
                    form.ClientSizeChanged += (_, _) =>
                    {
                        if (_resizingFromPlugin || form.IsDisposed || _view == IntPtr.Zero || form.WindowState == Forms.FormWindowState.Minimized) return;
                        try
                        {
                            var vr = new ViewRect { Left = 0, Top = 0, Right = Math.Max(120, form.ClientSize.Width), Bottom = Math.Max(80, form.ClientSize.Height) };
                            try { GetVtbl<CheckSizeConstraintFn>(_view, 14)(_view, &vr); } catch (Exception csEx) { AppLog.Trace("Vst3.CheckSizeConstraint", csEx); }
                            GetVtbl<OnSizeFn>(_view, 10)(_view, &vr);
                        }
                        catch (Exception osEx) { AppLog.Trace("Vst3.OnSize", osEx); }
                    };
                }

                form.Activate();
                form.BringToFront();
                form.FormClosing += (_, _) => CloseEditorInternal();
                return (true, $"Opened native VST3 editor for {EffectName}{(canResize ? " (resizable)" : "")}.");
            });
        }
        catch (Exception ex)
        {
            LastEditorError = ex.ToString();
            try { VstUiThread.Invoke(CloseEditorInternal); } catch (Exception ceEx) { AppLog.Trace("Vst3.CloseAfterOpenFail", ceEx); }
            return (false, $"Failed to open VST3 editor: {ex.Message}");
        }
    }

    private void CloseEditorInternal()
    {
        try
        {
            if (_view != IntPtr.Zero)
            {
                try { GetVtbl<SetFrameFn>(_view, 12)(_view, IntPtr.Zero); } catch (Exception sfEx) { AppLog.Trace("Vst3.ClearFrame", sfEx); }
                GetVtbl<RemovedFn>(_view, 5)(_view);
                GetVtbl<ReleaseFn>(_view, 2)(_view);
                _view = IntPtr.Zero;
            }
        }
        catch (Exception ex) { AppLog.Trace("Vst3.CloseEditorInternal", ex); }
        _plugFrame?.Dispose();
        _plugFrame = null;
        _editorForm = null;
    }

    public void StopProcessing() => _isProcessing = false;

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
                    try { form.Close(); } catch (Exception ex) { AppLog.Trace("Vst3.FormClose", ex); }
                    try { form.Dispose(); } catch (Exception ex) { AppLog.Trace("Vst3.FormDispose", ex); }
                }
                CloseEditorInternal();

                lock (_lock)
                {
                    try { if (_processor != IntPtr.Zero) GetVtbl<SetProcessingFn>(_processor, 8)(_processor, 0); } catch (Exception ex) { AppLog.Trace("Vst3.SetProcessingOff", ex); }
                    try { if (_component != IntPtr.Zero) GetVtbl<SetActiveFn>(_component, 11)(_component, 0); } catch (Exception ex) { AppLog.Trace("Vst3.SetActiveOff", ex); }
                    try
                    {
                        if (_controller != IntPtr.Zero)
                        {
                            if (_controllerIsSeparate) GetVtbl<TerminateFn>(_controller, 4)(_controller);
                            GetVtbl<ReleaseFn>(_controller, 2)(_controller);
                            _controller = IntPtr.Zero;
                        }
                    }
                    catch (Exception ex) { AppLog.Trace("Vst3.DisposeCtrl", ex); }
                    try { if (_processor != IntPtr.Zero) { GetVtbl<ReleaseFn>(_processor, 2)(_processor); _processor = IntPtr.Zero; } } catch (Exception ex) { AppLog.Trace("Vst3.DisposeProc", ex); }
                    try { if (_component != IntPtr.Zero) { GetVtbl<TerminateFn>(_component, 4)(_component); GetVtbl<ReleaseFn>(_component, 2)(_component); _component = IntPtr.Zero; } } catch (Exception ex) { AppLog.Trace("Vst3.DisposeComp", ex); }
                    try { if (_factory != IntPtr.Zero) { GetVtbl<ReleaseFn>(_factory, 2)(_factory); _factory = IntPtr.Zero; } } catch (Exception ex) { AppLog.Trace("Vst3.DisposeFactory", ex); }
                }
                // Keep VST3 DLLs mapped for process lifetime (avoids 0xc0000409 __fastfail in ntdll from plugin background threads)
                _hModule = IntPtr.Zero;
            });
        }
        catch (Exception ex) { AppLog.Trace("Vst3.Dispose", ex); }

        if (_extraInHandles != null) { foreach (var h in _extraInHandles) if (h.IsAllocated) h.Free(); _extraInHandles = null; }
        if (_extraOutHandles != null) { foreach (var h in _extraOutHandles) if (h.IsAllocated) h.Free(); _extraOutHandles = null; }
        if (_ctxBuf != IntPtr.Zero) { Marshal.FreeHGlobal(_ctxBuf); _ctxBuf = IntPtr.Zero; }
        if (_inChPtrs != IntPtr.Zero) { Marshal.FreeHGlobal(_inChPtrs); _inChPtrs = IntPtr.Zero; }
        if (_outChPtrs != IntPtr.Zero) { Marshal.FreeHGlobal(_outChPtrs); _outChPtrs = IntPtr.Zero; }
        if (_inBusBuf != IntPtr.Zero) { Marshal.FreeHGlobal(_inBusBuf); _inBusBuf = IntPtr.Zero; }
        if (_outBusBuf != IntPtr.Zero) { Marshal.FreeHGlobal(_outBusBuf); _outBusBuf = IntPtr.Zero; }
        if (_hostObj != IntPtr.Zero) { Marshal.FreeHGlobal(_hostObj); _hostObj = IntPtr.Zero; }
        if (_hostVtbl != IntPtr.Zero) { Marshal.FreeHGlobal(_hostVtbl); _hostVtbl = IntPtr.Zero; }
        _processFn = null;
    }
}
