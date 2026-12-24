using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace AudioRouteMap.Services;

internal sealed class VoicemeeterClient : IDisposable
{
    public static readonly VoicemeeterClient Instance = new();

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DLogin();

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DLogout();

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DIsParametersDirty();

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DGetVoicemeeterType(out int pType);

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
    private delegate int DGetParameterFloat(string szParamName, out float pValue);

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
    private delegate int DSetParameterFloat(string szParamName, float value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
    private delegate int DSetParameters(string szParamScript);

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    private delegate int DGetParameterStringW([MarshalAs(UnmanagedType.LPStr)] string szParamName, StringBuilder szString);

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
    private delegate int DGetParameterStringA(string szParamName, StringBuilder szString);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DGetDeviceNumber();

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    private delegate int DGetDeviceDescW(int zindex, out int nType, StringBuilder szDeviceName, StringBuilder szHardwareId);

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
    private delegate int DGetDeviceDescA(int zindex, out int nType, StringBuilder szDeviceName, StringBuilder szHardwareId);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DGetLevel(int nType, int nuChannel, out float pValue);

    private readonly object _lock = new();
    private IntPtr _lib;
    private bool _loggedIn;
    private int _connectedPid;
    private DLogin? _login;
    private DLogout? _logout;
    private DIsParametersDirty? _dirty;
    private DGetVoicemeeterType? _getType;
    private DGetParameterFloat? _getFloat;
    private DSetParameterFloat? _setFloat;
    private DSetParameters? _setParams;
    private DGetParameterStringW? _getStrW;
    private DGetParameterStringA? _getStr;
    private DGetDeviceNumber? _outNum;
    private DGetDeviceDescW? _outDescW;
    private DGetDeviceDescA? _outDesc;
    private DGetDeviceNumber? _inNum;
    private DGetDeviceDescW? _inDescW;
    private DGetDeviceDescA? _inDesc;
    private DGetLevel? _getLevel;

    private VoicemeeterClient() { }

    private static readonly string[] VmProcNames = { "voicemeeter8x64", "voicemeeter8", "voicemeeterpro_x64", "voicemeeterpro", "voicemeeter_x64", "voicemeeter" };
    private int _cachedVmPid;

    public (bool ready, int pid, string exePath) EnsureConnected()
    {
        int vmPid = 0;
        if (_cachedVmPid > 0)
        {
            try
            {
                using var existing = Process.GetProcessById(_cachedVmPid);
                if (!existing.HasExited && existing.ProcessName.StartsWith("voicemeeter", StringComparison.OrdinalIgnoreCase))
                    vmPid = _cachedVmPid;
            }
            catch { _cachedVmPid = 0; }
        }
        if (vmPid == 0)
        {
            foreach (var name in VmProcNames)
            {
                var found = Process.GetProcessesByName(name);
                try
                {
                    if (vmPid == 0 && found.Length > 0)
                        vmPid = found[0].Id;
                }
                finally
                {
                    foreach (var p in found) { try { p.Dispose(); } catch (Exception ex) { AppLog.Trace("VoicemeeterClient#1", ex); } }
                }
                if (vmPid > 0) break;
            }
            _cachedVmPid = vmPid;
        }

        try
        {
            if (vmPid == 0)
            {
                DisconnectInternal();
                return (false, 0, "");
            }

            string exePath = ProcessInspector.TryGetExePath(vmPid);
            string? dir = !string.IsNullOrEmpty(exePath) ? Path.GetDirectoryName(exePath) : null;
            if (string.IsNullOrEmpty(dir)) return (false, 0, "");

            string dllPath = Path.Combine(dir, Environment.Is64BitProcess ? "VoicemeeterRemote64.dll" : "VoicemeeterRemote.dll");
            if (!File.Exists(dllPath)) return (false, 0, "");

            lock (_lock)
            {
                if (_connectedPid != 0 && _connectedPid != vmPid)
                {
                    DisconnectInternalUnlocked();
                }

                if (_lib == IntPtr.Zero)
                {
                    if (!NativeLibrary.TryLoad(dllPath, out _lib))
                        return (false, 0, "");

                    _login = GetExport<DLogin>("VBVMR_Login");
                    _logout = GetExport<DLogout>("VBVMR_Logout");
                    _dirty = GetExport<DIsParametersDirty>("VBVMR_IsParametersDirty");
                    _getType = GetExport<DGetVoicemeeterType>("VBVMR_GetVoicemeeterType");
                    _getFloat = GetExport<DGetParameterFloat>("VBVMR_GetParameterFloat");
                    _setFloat = GetExport<DSetParameterFloat>("VBVMR_SetParameterFloat");
                    _setParams = GetExport<DSetParameters>("VBVMR_SetParameters");
                    _getStrW = GetExport<DGetParameterStringW>("VBVMR_GetParameterStringW");
                    _getStr = GetExport<DGetParameterStringA>("VBVMR_GetParameterStringA");
                    _outNum = GetExport<DGetDeviceNumber>("VBVMR_Output_GetDeviceNumber");
                    _outDescW = GetExport<DGetDeviceDescW>("VBVMR_Output_GetDeviceDescW");
                    _outDesc = GetExport<DGetDeviceDescA>("VBVMR_Output_GetDeviceDescA");
                    _inNum = GetExport<DGetDeviceNumber>("VBVMR_Input_GetDeviceNumber");
                    _inDescW = GetExport<DGetDeviceDescW>("VBVMR_Input_GetDeviceDescW");
                    _inDesc = GetExport<DGetDeviceDescA>("VBVMR_Input_GetDeviceDescA");
                    _getLevel = GetExport<DGetLevel>("VBVMR_GetLevel");
                }

                if (!_loggedIn && _login != null)
                {
                    int loginRc = _login();
                    // 0 = logged in & Voicemeeter running; 1 = OK but Voicemeeter not launched yet (we already checked vmPid > 0)
                    if (loginRc == 0)
                    {
                        _loggedIn = true;
                        _connectedPid = vmPid;
                        Thread.Sleep(25);
                    }
                    else if (loginRc == 1)
                    {
                        // Immediately release stray handle if Voicemeeter exited mid-check
                        try { _logout?.Invoke(); } catch (Exception ex) { AppLog.Trace("VoicemeeterClient#2", ex); }
                    }
                }

                return (_loggedIn, vmPid, exePath);
            }
        }
        catch
        {
            return (false, 0, "");
        }
    }

    public bool TryGetState(out int vmType, out List<(string mode, string name, string hw)> outDescs, out List<(string mode, string name, string hw)> inDescs)
    {
        vmType = 0;
        outDescs = new();
        inDescs = new();
        lock (_lock)
        {
            if (!_loggedIn || _dirty == null || _getType == null) return false;
            _dirty();
            if (_getType(out vmType) != 0) return false;
            if (_outNum != null) outDescs = ReadDescs(_outNum, _outDescW, _outDesc);
            if (_inNum != null) inDescs = ReadDescs(_inNum, _inDescW, _inDesc);
            return true;
        }
    }

    public bool GetFloat(string param, out float val)
    {
        val = 0;
        lock (_lock)
        {
            return _loggedIn && _getFloat != null && _getFloat(param, out val) == 0;
        }
    }

    public bool GetString(string param, out string val)
    {
        val = "";
        lock (_lock)
        {
            if (!_loggedIn) return false;
            var sb = new StringBuilder(1024);
            if (_getStrW != null && _getStrW(param, sb) == 0)
            {
                val = sb.ToString().Trim();
                return true;
            }
            sb.Clear();
            if (_getStr != null && _getStr(param, sb) == 0)
            {
                val = sb.ToString().Trim();
                return true;
            }
            return false;
        }
    }

    public bool GetLevel(int type, int ch, out float val)
    {
        val = 0;
        lock (_lock)
        {
            return _loggedIn && _getLevel != null && _getLevel(type, ch, out val) == 0;
        }
    }

    public (bool ok, string msg) SetParameter(string paramName, float value)
    {
        if (string.IsNullOrWhiteSpace(paramName) || !float.IsFinite(value))
            return (false, "Invalid Voicemeeter parameter or value.");

        var (ready, _, _) = EnsureConnected();
        if (!ready) return (false, "Voicemeeter is not running.");

        lock (_lock)
        {
            if (_setParams == null && _setFloat == null)
                return (false, "Missing VoicemeeterRemote set exports.");

            string script = $"{paramName} = {value.ToString(CultureInfo.InvariantCulture)};";
            int rc = _setParams != null ? _setParams(script) : _setFloat!(paramName, value);
            if (rc != 0 && _setFloat != null)
                rc = _setFloat(paramName, value);

            if (rc != 0)
                return (false, $"Voicemeeter returned {rc} for {paramName}");

            _dirty?.Invoke();
            return (true, $"Voicemeeter: {paramName} = {value}");
        }
    }

    private static List<(string mode, string name, string hw)> ReadDescs(DGetDeviceNumber getNum, DGetDeviceDescW? getDescW, DGetDeviceDescA? getDescA)
    {
        var list = new List<(string, string, string)>();
        int count = getNum();
        for (int i = 0; i < count; i++)
        {
            var dn = new StringBuilder(512);
            var hw = new StringBuilder(512);
            int tp = 0;
            int rc = getDescW != null ? getDescW(i, out tp, dn, hw) : (getDescA != null ? getDescA(i, out tp, dn, hw) : -1);
            if (rc == 0)
            {
                string mode = tp switch
                {
                    1 => "MME",
                    3 => "WDM",
                    4 => "KS",
                    5 => "ASIO",
                    _ => $"Type({tp})"
                };
                list.Add((mode, dn.ToString().Trim(), hw.ToString().Trim()));
            }
        }
        return list;
    }

    private T? GetExport<T>(string name) where T : Delegate
    {
        return _lib != IntPtr.Zero && NativeLibrary.TryGetExport(_lib, name, out IntPtr addr)
            ? Marshal.GetDelegateForFunctionPointer<T>(addr)
            : null;
    }

    private void DisconnectInternal()
    {
        lock (_lock)
        {
            DisconnectInternalUnlocked();
        }
    }

    private void DisconnectInternalUnlocked()
    {
        if (_loggedIn && _logout != null)
        {
            try { _logout(); } catch (Exception ex) { AppLog.Trace("VoicemeeterClient#3", ex); }
        }
        _loggedIn = false;
        _connectedPid = 0;
        if (_lib != IntPtr.Zero)
        {
            try { NativeLibrary.Free(_lib); } catch (Exception ex) { AppLog.Trace("VoicemeeterClient#4", ex); }
            _lib = IntPtr.Zero;
        }
    }

    public void Dispose() => DisconnectInternal();
}
