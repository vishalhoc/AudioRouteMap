using System.Runtime.InteropServices;

using AudioRouteMap.Services;

namespace AudioRouteMap.Native;

/// <summary>
/// Per-application audio endpoint routing via Windows internal IAudioPolicyConfigFactory
/// (verified S_OK on Windows 11 21H2 – 26H2 Build 26300).
/// </summary>
internal static class AudioPolicyConfigClient
{
    private const string RuntimeClassName = "Windows.Media.Internal.AudioPolicyConfig";
    private const string MmDevApiPrefix = @"\\?\SWD#MMDEVAPI#";
    private const string RenderInterfaceSuffix = "#{e6327cad-dcec-4949-ae8a-991e976a79d2}";
    private const string CaptureInterfaceSuffix = "#{2eef81be-33fa-4800-9670-1cd474972c3f}";

    private static readonly object _lock = new();
    private static IAudioPolicyConfigFactory21H2? _factory;
    private static bool _initAttempted;

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string sourceString, int length, out IntPtr hstring);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll", PreserveSig = true)]
    private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);

    [ComImport, Guid("ab3d4648-e242-459f-b02f-541c70306324"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioPolicyConfigFactory21H2
    {
        // IInspectable vtable padding (.NET 8 requires IUnknown + explicit slots)
        void GetIIdsSlot();
        void GetRuntimeClassNameSlot();
        void GetTrustLevelSlot();

        // 19 internal methods before SetPersistedDefaultAudioEndpoint (slot 25)
        int __m0(); int __m1(); int __m2(); int __m3(); int __m4();
        int __m5(); int __m6(); int __m7(); int __m8(); int __m9();
        int __m10(); int __m11(); int __m12(); int __m13(); int __m14();
        int __m15(); int __m16(); int __m17(); int __m18();

        [PreserveSig]
        int SetPersistedDefaultAudioEndpoint(uint processId, EDataFlow flow, ERole role, IntPtr deviceIdHString);

        [PreserveSig]
        int GetPersistedDefaultAudioEndpoint(uint processId, EDataFlow flow, ERole role, out IntPtr deviceIdHString);

        [PreserveSig]
        int ClearAllPersistedApplicationDefaultEndpoints();
    }

    private static IAudioPolicyConfigFactory21H2? EnsureFactory()
    {
        lock (_lock)
        {
            if (_initAttempted) return _factory;
            _initAttempted = true;
            IntPtr hCls = IntPtr.Zero;
            IntPtr rawPtr = IntPtr.Zero;
            try
            {
                if (WindowsCreateString(RuntimeClassName, RuntimeClassName.Length, out hCls) != 0)
                    return null;
                var iid = new Guid("ab3d4648-e242-459f-b02f-541c70306324");
                if (RoGetActivationFactory(hCls, ref iid, out rawPtr) == 0 && rawPtr != IntPtr.Zero)
                {
                    _factory = (IAudioPolicyConfigFactory21H2)Marshal.GetObjectForIUnknown(rawPtr);
                }
            }
            catch
            {
                _factory = null;
            }
            finally
            {
                if (rawPtr != IntPtr.Zero) Marshal.Release(rawPtr);
                if (hCls != IntPtr.Zero) WindowsDeleteString(hCls);
            }
            return _factory;
        }
    }

    private static string PackDeviceId(string endpointId, EDataFlow flow)
    {
        if (string.IsNullOrWhiteSpace(endpointId)) return "";
        if (endpointId.StartsWith(MmDevApiPrefix, StringComparison.OrdinalIgnoreCase))
            return endpointId;
        string suffix = flow == EDataFlow.eCapture ? CaptureInterfaceSuffix : RenderInterfaceSuffix;
        return $"{MmDevApiPrefix}{endpointId}{suffix}";
    }

    private static string UnpackDeviceId(string packed)
    {
        if (string.IsNullOrWhiteSpace(packed)) return "";
        string s = packed;
        if (s.StartsWith(MmDevApiPrefix, StringComparison.OrdinalIgnoreCase))
            s = s[MmDevApiPrefix.Length..];
        if (s.EndsWith(RenderInterfaceSuffix, StringComparison.OrdinalIgnoreCase))
            s = s[..^RenderInterfaceSuffix.Length];
        else if (s.EndsWith(CaptureInterfaceSuffix, StringComparison.OrdinalIgnoreCase))
            s = s[..^CaptureInterfaceSuffix.Length];
        return s;
    }

    public static string GetPersistedEndpoint(uint processId, EDataFlow flow)
    {
        if (processId == 0) return "";
        var factory = EnsureFactory();
        if (factory == null) return "";

        IntPtr hOut = IntPtr.Zero;
        try
        {
            int hr = factory.GetPersistedDefaultAudioEndpoint(processId, flow, ERole.eMultimedia, out hOut);
            if (hr != 0 || hOut == IntPtr.Zero)
            {
                if (hOut != IntPtr.Zero) { WindowsDeleteString(hOut); hOut = IntPtr.Zero; }
                hr = factory.GetPersistedDefaultAudioEndpoint(processId, flow, ERole.eConsole, out hOut);
            }
            if (hr == 0 && hOut != IntPtr.Zero)
            {
                IntPtr raw = WindowsGetStringRawBuffer(hOut, out uint len);
                if (raw != IntPtr.Zero && len > 0)
                    return UnpackDeviceId(Marshal.PtrToStringUni(raw, (int)len) ?? "");
            }
        }
        catch (Exception ex) { AppLog.Trace("AudioPolicyConfigCom#1", ex); }
        finally
        {
            if (hOut != IntPtr.Zero) WindowsDeleteString(hOut);
        }
        return "";
    }

    public static (bool ok, string message) SetPersistedEndpoint(uint processId, EDataFlow flow, string endpointId)
    {
        if (processId == 0)
            return (false, "Invalid process ID (System Sounds cannot be redirected per-PID).");

        var factory = EnsureFactory();
        if (factory == null)
            return (false, "IAudioPolicyConfigFactory is unavailable on this Windows build.");

        string packed = PackDeviceId(endpointId, flow);
        IntPtr hDev = IntPtr.Zero;
        try
        {
            if (!string.IsNullOrEmpty(packed))
            {
                int hHr = WindowsCreateString(packed, packed.Length, out hDev);
                if (hHr != 0) return (false, $"WindowsCreateString failed (0x{hHr:X8}).");
            }

            // Set Console, Multimedia, and Communications so standard audio & voice calls both move
            int hrC = factory.SetPersistedDefaultAudioEndpoint(processId, flow, ERole.eConsole, hDev);
            int hrM = factory.SetPersistedDefaultAudioEndpoint(processId, flow, ERole.eMultimedia, hDev);
            int hrCm = factory.SetPersistedDefaultAudioEndpoint(processId, flow, ERole.eCommunications, hDev);

            int bestHr = hrC == 0 ? 0 : (hrM == 0 ? 0 : hrCm);
            if (bestHr == 0)
            {
                string dirLabel = flow == EDataFlow.eCapture ? "Input" : "Output";
                return string.IsNullOrEmpty(endpointId)
                    ? (true, $"{dirLabel} device reset to System Default for PID {processId}.")
                    : (true, $"{dirLabel} device routed for PID {processId}. (Some apps apply on next stream restart.)");
            }
            return (false, $"SetPersistedDefaultAudioEndpoint failed (HRESULT 0x{hrC:X8}). Ensure the PID owns an active audio session.");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
        finally
        {
            if (hDev != IntPtr.Zero) WindowsDeleteString(hDev);
        }
    }
}
