using System.Runtime.InteropServices;
using System.Text;

using AudioRouteMap.Services;

namespace AudioRouteMap.Native;

internal sealed class AsioChannelDescriptor
{
    public int Index { get; set; }
    public bool IsInput { get; set; }
    public bool IsActive { get; set; }
    public int Group { get; set; }
    public int SampleType { get; set; }
    public string Name { get; set; } = "";
}

internal sealed class AsioDriverProbeResult
{
    public bool Ok { get; set; }
    public int InputChannels { get; set; }
    public int OutputChannels { get; set; }
    public double SampleRate { get; set; }
    public int MinBuffer { get; set; }
    public int MaxBuffer { get; set; }
    public int PreferredBuffer { get; set; }
    public int InputLatencyFrames { get; set; }
    public int OutputLatencyFrames { get; set; }
    public string SampleTypeName { get; set; } = "";
    public string Error { get; set; } = "";
    public List<AsioChannelDescriptor> Channels { get; set; } = new();
}

/// <summary>
/// Read-only pure C# x64 Steinberg IASIO COM vtable probe (zero external SDKs).
/// Queries real input/output channel counts, names, sample rate, and buffer sizes,
/// then releases the COM instance immediately without calling ASIOStart().
/// </summary>
internal static unsafe class AsioChannelProbe
{
    private const uint CLSCTX_INPROC_SERVER = 0x1;

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(ref Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, ref Guid riid, out IntPtr ppv);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDesktopWindow();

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

    // IASIO vtable slots (after IUnknown 0=QI, 1=AddRef, 2=Release)
    // 3=init, 4=getDriverName, 5=getDriverVersion, 6=getErrorMessage, 7=start, 8=stop,
    // 9=getChannels, 10=getLatencies, 11=getBufferSize, 12=canSampleRate, 13=getSampleRate,
    // 14=setSampleRate, 15=getClockSources, 16=setClockSource, 17=getSamplePosition, 18=getChannelInfo
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ReleaseFn(IntPtr self);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int InitFn(IntPtr self, IntPtr sysHandle);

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

    private static T GetVtbl<T>(IntPtr obj, int slot) where T : Delegate
    {
        IntPtr* vtbl = *(IntPtr**)obj;
        return Marshal.GetDelegateForFunctionPointer<T>(vtbl[slot]);
    }

    private static readonly Dictionary<string, AsioDriverProbeResult> _cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object _cacheLock = new();

    public static void ClearCache()
    {
        lock (_cacheLock) _cache.Clear();
    }

    public static AsioDriverProbeResult ProbeCached(string clsidStr)
    {
        if (string.IsNullOrWhiteSpace(clsidStr))
            return new AsioDriverProbeResult { Error = "Empty CLSID" };

        lock (_cacheLock)
        {
            if (_cache.TryGetValue(clsidStr, out var cached))
                return cached;
        }

        var result = new AsioDriverProbeResult();
        if (!Guid.TryParse(clsidStr.Trim(), out Guid clsid))
        {
            result.Error = "Invalid CLSID";
            return result;
        }

        // Run probe on a short STA thread so ASIO COM init never blocks or pollutes caller apartment
        var t = new Thread(() =>
        {
            IntPtr pAsio = IntPtr.Zero;
            try
            {
                Guid iid = clsid; // IASIO IID equals the driver CLSID per Steinberg spec
                int hr = CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_INPROC_SERVER, ref iid, out pAsio);
                if (hr != 0 || pAsio == IntPtr.Zero)
                {
                    result.Error = $"CoCreateInstance failed (0x{hr:X8})";
                    return;
                }

                // init(sysHandle) — required by VB-Audio/Steinberg drivers before getChannels/getChannelInfo
                int okInit = GetVtbl<InitFn>(pAsio, 3)(pAsio, GetDesktopWindow());
                if (okInit == 0)
                {
                    result.Error = "ASIO init() returned false (driver may be offline or busy).";
                    return;
                }

                if (GetVtbl<GetChannelsFn>(pAsio, 9)(pAsio, out int inCh, out int outCh) != 0)
                {
                    result.Error = "ASIO getChannels() failed.";
                    return;
                }

                result.InputChannels = Math.Clamp(inCh, 0, 128);
                result.OutputChannels = Math.Clamp(outCh, 0, 128);

                try
                {
                    if (GetVtbl<GetSampleRateFn>(pAsio, 13)(pAsio, out double sr) == 0 && double.IsFinite(sr) && sr > 0)
                        result.SampleRate = sr;
                }
                catch (Exception ex) { AppLog.Trace("AsioChannelProbe#1", ex); }

                try
                {
                    if (GetVtbl<GetBufferSizeFn>(pAsio, 11)(pAsio, out int minB, out int maxB, out int prefB, out _) == 0)
                    {
                        result.MinBuffer = minB;
                        result.MaxBuffer = maxB;
                        result.PreferredBuffer = prefB;
                    }
                }
                catch (Exception ex) { AppLog.Trace("AsioChannelProbe#2", ex); }

                try
                {
                    if (GetVtbl<GetLatenciesFn>(pAsio, 10)(pAsio, out int inLat, out int outLat) == 0)
                    {
                        result.InputLatencyFrames = Math.Max(0, inLat);
                        result.OutputLatencyFrames = Math.Max(0, outLat);
                    }
                }
                catch (Exception ex) { AppLog.Trace("AsioChannelProbe#Lat", ex); }

                var getInfo = GetVtbl<GetChannelInfoFn>(pAsio, 18);
                for (int i = 0; i < result.InputChannels; i++)
                {
                    var info = new AsioChannelInfo { Channel = i, IsInput = 1 };
                    if (getInfo(pAsio, ref info) == 0)
                        result.Channels.Add(ToDesc(info, true));
                }
                for (int i = 0; i < result.OutputChannels; i++)
                {
                    var info = new AsioChannelInfo { Channel = i, IsInput = 0 };
                    if (getInfo(pAsio, ref info) == 0)
                        result.Channels.Add(ToDesc(info, false));
                }
                if (result.Channels.Count > 0)
                    result.SampleTypeName = DecodeSampleType(result.Channels[0].SampleType);
                result.Ok = true;
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
            }
            finally
            {
                if (pAsio != IntPtr.Zero)
                {
                    try { GetVtbl<ReleaseFn>(pAsio, 2)(pAsio); } catch (Exception ex) { AppLog.Trace("AsioChannelProbe#3", ex); }
                }
            }
        })
        { IsBackground = true, Name = "ASIO Channel Probe" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        if (!t.Join(2500))
            result.Error = "ASIO probe timed out.";

        // Cache successful probes (and non-transient errors) so polling stays instant & zero-glitch
        if (result.Ok)
        {
            lock (_cacheLock) _cache[clsidStr] = result;
        }
        return result;
    }

    private static string DecodeSampleType(int st) => st switch
    {
        0 => "Int16MSB",
        1 => "Int24MSB",
        2 => "Int32MSB",
        3 => "Float32MSB",
        4 => "Float64MSB",
        16 => "Int16LSB",
        17 => "Int24LSB",
        18 => "Int32LSB",
        19 => "Float32LSB",
        20 => "Float64LSB",
        _ => st > 0 ? $"Type({st})" : ""
    };

    private static AsioChannelDescriptor ToDesc(AsioChannelInfo info, bool isInput)
    {
        int len = 0;
        while (len < 32 && info.Name[len] != 0) len++;
        string name = len > 0 ? Encoding.ASCII.GetString(info.Name, len).Trim() : $"Ch {info.Channel + 1}";
        return new AsioChannelDescriptor
        {
            Index = info.Channel,
            IsInput = isInput,
            IsActive = info.IsActive != 0,
            Group = info.ChannelGroup,
            SampleType = info.SampleType,
            Name = name
        };
    }
}
