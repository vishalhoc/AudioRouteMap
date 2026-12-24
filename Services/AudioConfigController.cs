using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using AudioRouteMap.Native;

namespace AudioRouteMap.Services;

internal sealed class AudioConfigController
{
    private const uint CLSCTX_ALL = 0x17;

    public (bool ok, string message) SetSessionVolume(string endpointId, int pid, string? sessionInstanceId, float? volumeScalar, bool? mute)
    {
        if (string.IsNullOrWhiteSpace(endpointId))
            return (false, "Invalid endpoint ID.");
        if (volumeScalar.HasValue && !float.IsFinite(volumeScalar.Value))
            return (false, "Invalid session volume value.");

        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        try
        {
            if (enumerator.GetDevice(endpointId, out var dev) != 0 || dev == null)
                return (false, "Endpoint not found.");
            try
            {
                var iid = AudioConstants.IID_IAudioSessionManager2;
                if (dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var obj) != 0 || obj == null)
                    return (false, "Failed to activate IAudioSessionManager2.");
                try
                {
                    var mgr = (IAudioSessionManager2)obj;
                    if (mgr.GetSessionEnumerator(out var sEnum) != 0 || sEnum == null)
                        return (false, "Failed to enumerate sessions.");
                    try
                    {
                        sEnum.GetCount(out int count);
                        for (int i = 0; i < count; i++)
                        {
                            if (sEnum.GetSession(i, out var ctrl) != 0 || ctrl == null) continue;
                            try
                            {
                                var ctrl2 = ctrl as IAudioSessionControl2;
                                uint spid = 0;
                                string sInst = "";
                                if (ctrl2 != null)
                                {
                                    ctrl2.GetProcessId(out spid);
                                    ctrl2.GetSessionInstanceIdentifier(out sInst);
                                }
                                bool match = (!string.IsNullOrEmpty(sessionInstanceId) && string.Equals(sInst, sessionInstanceId, StringComparison.OrdinalIgnoreCase)) ||
                                             (spid == pid && string.IsNullOrEmpty(sessionInstanceId));
                                if (match && ctrl is ISimpleAudioVolume sav)
                                {
                                    Guid ctx = Guid.Empty;
                                    int hr = 0;
                                    if (volumeScalar.HasValue)
                                        hr = sav.SetMasterVolume(Math.Clamp(volumeScalar.Value, 0f, 1f), ref ctx);
                                    if (hr == 0 && mute.HasValue)
                                        hr = sav.SetMute(mute.Value, ref ctx);
                                    return hr == 0
                                        ? (true, "Session audio updated.")
                                        : (false, $"Session audio HRESULT 0x{hr:X8}");
                                }
                            }
                            finally { Marshal.ReleaseComObject(ctrl); }
                        }
                        return (false, "Matching session no longer active.");
                    }
                    finally { Marshal.ReleaseComObject(sEnum); }
                }
                finally { Marshal.ReleaseComObject(obj); }
            }
            finally { Marshal.ReleaseComObject(dev); }
        }
        catch (Exception ex) { return (false, ex.Message); }
        finally { Marshal.ReleaseComObject(enumerator); }
    }

    public (bool ok, string message) SetSessionChannelVolume(string endpointId, int pid, string? sessionInstanceId, int channelIndex, float scalar)
    {
        if (string.IsNullOrWhiteSpace(endpointId) || channelIndex < 0) return (false, "Invalid channel volume arguments.");
        if (!float.IsFinite(scalar)) return (false, "Invalid channel volume value.");

        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            try
            {
                if (enumerator.GetDevice(endpointId, out var dev) != 0 || dev == null)
                    return (false, "Endpoint not found.");
                try
                {
                    var iid = AudioConstants.IID_IAudioSessionManager2;
                    if (dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var obj) != 0 || obj == null)
                        return (false, "Failed to activate IAudioSessionManager2.");
                    try
                    {
                        var mgr = (IAudioSessionManager2)obj;
                        if (mgr.GetSessionEnumerator(out var sEnum) != 0 || sEnum == null)
                            return (false, "Failed to enumerate sessions.");
                        try
                        {
                            sEnum.GetCount(out int count);
                            for (int i = 0; i < count; i++)
                            {
                                if (sEnum.GetSession(i, out var ctrl) != 0 || ctrl == null) continue;
                                try
                                {
                                    var ctrl2 = ctrl as IAudioSessionControl2;
                                    uint spid = 0;
                                    string sInst = "";
                                    if (ctrl2 != null)
                                    {
                                        ctrl2.GetProcessId(out spid);
                                        ctrl2.GetSessionInstanceIdentifier(out sInst);
                                    }
                                    bool match = (!string.IsNullOrEmpty(sessionInstanceId) && string.Equals(sInst, sessionInstanceId, StringComparison.OrdinalIgnoreCase)) ||
                                                 (spid == pid && string.IsNullOrEmpty(sessionInstanceId));
                                    if (match && ctrl is IChannelAudioVolume cav)
                                    {
                                        Guid ctx = Guid.Empty;
                                        cav.GetChannelCount(out uint chCount);
                                        if (channelIndex >= chCount) return (false, $"Channel {channelIndex + 1} out of range ({chCount}ch).");
                                        float[] vols = new float[chCount];
                                        cav.GetAllVolumes(chCount, vols);
                                        vols[channelIndex] = Math.Clamp(scalar, 0f, 1f);
                                        int hr = cav.SetAllVolumes(chCount, vols, ref ctx);
                                        return hr == 0
                                            ? (true, $"Channel {channelIndex + 1} set to {Math.Round(vols[channelIndex] * 100)}%.")
                                            : (false, $"IChannelAudioVolume HRESULT 0x{hr:X8}");
                                    }
                                }
                                finally { Marshal.ReleaseComObject(ctrl); }
                            }
                            return (false, "Matching session no longer active.");
                        }
                        finally { Marshal.ReleaseComObject(sEnum); }
                    }
                    finally { Marshal.ReleaseComObject(obj); }
                }
                finally { Marshal.ReleaseComObject(dev); }
            }
            finally { Marshal.ReleaseComObject(enumerator); }
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public (bool ok, string message) SetSessionChannelBalance(string endpointId, int pid, string? sessionInstanceId, float leftScalar, float rightScalar)
    {
        if (string.IsNullOrWhiteSpace(endpointId)) return (false, "Invalid endpoint ID.");
        if (!float.IsFinite(leftScalar) || !float.IsFinite(rightScalar)) return (false, "Invalid channel balance value.");

        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            try
            {
                if (enumerator.GetDevice(endpointId, out var dev) != 0 || dev == null)
                    return (false, "Endpoint not found.");
                try
                {
                    var iid = AudioConstants.IID_IAudioSessionManager2;
                    if (dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var obj) != 0 || obj == null)
                        return (false, "Failed to activate IAudioSessionManager2.");
                    try
                    {
                        var mgr = (IAudioSessionManager2)obj;
                        if (mgr.GetSessionEnumerator(out var sEnum) != 0 || sEnum == null)
                            return (false, "Failed to enumerate sessions.");
                        try
                        {
                            sEnum.GetCount(out int count);
                            for (int i = 0; i < count; i++)
                            {
                                if (sEnum.GetSession(i, out var ctrl) != 0 || ctrl == null) continue;
                                try
                                {
                                    var ctrl2 = ctrl as IAudioSessionControl2;
                                    uint spid = 0;
                                    string sInst = "";
                                    if (ctrl2 != null)
                                    {
                                        ctrl2.GetProcessId(out spid);
                                        ctrl2.GetSessionInstanceIdentifier(out sInst);
                                    }
                                    bool match = (!string.IsNullOrEmpty(sessionInstanceId) && string.Equals(sInst, sessionInstanceId, StringComparison.OrdinalIgnoreCase)) ||
                                                 (spid == pid && string.IsNullOrEmpty(sessionInstanceId));
                                    if (match && ctrl is IChannelAudioVolume cav)
                                    {
                                        Guid ctx = Guid.Empty;
                                        cav.GetChannelCount(out uint chCount);
                                        if (chCount == 0) return (false, "Session exposes 0 channels.");
                                        float[] vols = new float[chCount];
                                        for (uint ch = 0; ch < chCount; ch++)
                                            vols[ch] = Math.Clamp((ch % 2 == 0) ? leftScalar : rightScalar, 0f, 1f);
                                        int hr = cav.SetAllVolumes(chCount, vols, ref ctx);
                                        return hr == 0
                                            ? (true, $"Session balance updated (L {Math.Round(vols[0] * 100)}% / R {Math.Round((chCount > 1 ? vols[1] : vols[0]) * 100)}%).")
                                            : (false, $"IChannelAudioVolume HRESULT 0x{hr:X8}");
                                    }
                                }
                                finally { Marshal.ReleaseComObject(ctrl); }
                            }
                            return (false, "Matching session no longer active.");
                        }
                        finally { Marshal.ReleaseComObject(sEnum); }
                    }
                    finally { Marshal.ReleaseComObject(obj); }
                }
                finally { Marshal.ReleaseComObject(dev); }
            }
            finally { Marshal.ReleaseComObject(enumerator); }
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public (bool ok, string message) SetSessionDuckingOptOut(string endpointId, int pid, string? sessionInstanceId, bool optOut)
    {
        if (string.IsNullOrWhiteSpace(endpointId)) return (false, "Invalid endpoint ID.");
        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            try
            {
                if (enumerator.GetDevice(endpointId, out var dev) != 0 || dev == null)
                    return (false, "Endpoint not found.");
                try
                {
                    var iid = AudioConstants.IID_IAudioSessionManager2;
                    if (dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var obj) != 0 || obj == null)
                        return (false, "Failed to activate IAudioSessionManager2.");
                    try
                    {
                        var mgr = (IAudioSessionManager2)obj;
                        if (mgr.GetSessionEnumerator(out var sEnum) != 0 || sEnum == null)
                            return (false, "Failed to enumerate sessions.");
                        try
                        {
                            sEnum.GetCount(out int count);
                            for (int i = 0; i < count; i++)
                            {
                                if (sEnum.GetSession(i, out var ctrl) != 0 || ctrl == null) continue;
                                try
                                {
                                    var ctrl2 = ctrl as IAudioSessionControl2;
                                    if (ctrl2 == null) continue;
                                    ctrl2.GetProcessId(out uint spid);
                                    ctrl2.GetSessionInstanceIdentifier(out string sInst);
                                    bool match = (!string.IsNullOrEmpty(sessionInstanceId) && string.Equals(sInst, sessionInstanceId, StringComparison.OrdinalIgnoreCase)) ||
                                                 (spid == pid && string.IsNullOrEmpty(sessionInstanceId));
                                    if (match)
                                    {
                                        int hr = ctrl2.SetDuckingPreference(optOut);
                                        return hr == 0
                                            ? (true, optOut ? "App opted OUT of Windows communications ducking." : "App follows Windows communications ducking.")
                                            : (false, $"SetDuckingPreference HRESULT 0x{hr:X8}");
                                    }
                                }
                                finally { Marshal.ReleaseComObject(ctrl); }
                            }
                            return (false, "Matching session no longer active.");
                        }
                        finally { Marshal.ReleaseComObject(sEnum); }
                    }
                    finally { Marshal.ReleaseComObject(obj); }
                }
                finally { Marshal.ReleaseComObject(dev); }
            }
            finally { Marshal.ReleaseComObject(enumerator); }
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public (bool ok, string message) RestartAudioService(string serviceName)
    {
        if (serviceName is not ("Audiosrv" or "AudioEndpointBuilder"))
            return (false, $"Service '{serviceName}' is not in the safe restart whitelist.");
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -Command \"Restart-Service -Name '{serviceName}' -Force\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            };
            using var proc = Process.Start(psi);
            if (proc == null) return (false, "Failed to start service restart command.");
            string err = proc.StandardError.ReadToEnd();
            proc.WaitForExit(10000);
            if (proc.ExitCode == 0)
                return (true, $"Restarted Windows service '{serviceName}'.");
            return (false, $"Restart failed (Admin required?): {(string.IsNullOrWhiteSpace(err) ? $"exit {proc.ExitCode}" : err.Trim())}");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public (bool ok, string message) SetEndpointVolume(string endpointId, float? volumeScalar, bool? mute)
    {
        if (string.IsNullOrWhiteSpace(endpointId))
            return (false, "Invalid endpoint ID.");
        if (volumeScalar.HasValue && !float.IsFinite(volumeScalar.Value))
            return (false, "Invalid volume value.");

        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        try
        {
            if (enumerator.GetDevice(endpointId, out var dev) != 0 || dev == null)
                return (false, "Endpoint not found.");
            try
            {
                var iid = AudioConstants.IID_IAudioEndpointVolume;
                if (dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var obj) != 0 || obj == null)
                    return (false, "Endpoint volume control unavailable.");
                try
                {
                    var vol = (IAudioEndpointVolume)obj;
                    Guid ctx = Guid.Empty;
                    int hr = 0;
                    if (volumeScalar.HasValue)
                        hr = vol.SetMasterVolumeLevelScalar(Math.Clamp(volumeScalar.Value, 0f, 1f), ref ctx);
                    if (hr == 0 && mute.HasValue)
                        hr = vol.SetMute(mute.Value, ref ctx);
                    return hr == 0 ? (true, "Endpoint volume updated.") : (false, $"SetVolume HRESULT 0x{hr:X8}");
                }
                finally { Marshal.ReleaseComObject(obj); }
            }
            finally { Marshal.ReleaseComObject(dev); }
        }
        finally { Marshal.ReleaseComObject(enumerator); }
    }

    public (bool ok, string message) SetEndpointChannelVolume(string endpointId, uint channelIndex, float volumeScalar)
    {
        if (string.IsNullOrWhiteSpace(endpointId))
            return (false, "Invalid endpoint ID.");
        if (!float.IsFinite(volumeScalar))
            return (false, "Invalid channel volume value.");

        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        try
        {
            if (enumerator.GetDevice(endpointId, out var dev) != 0 || dev == null)
                return (false, "Endpoint not found.");
            try
            {
                var iid = AudioConstants.IID_IAudioEndpointVolume;
                if (dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var obj) != 0 || obj == null)
                    return (false, "Endpoint volume control unavailable.");
                try
                {
                    var vol = (IAudioEndpointVolume)obj;
                    Guid ctx = Guid.Empty;
                    int hr = vol.SetChannelVolumeLevelScalar(channelIndex, Math.Clamp(volumeScalar, 0f, 1f), ref ctx);
                    return hr == 0 ? (true, $"Channel {channelIndex + 1} volume updated.") : (false, $"SetChannelVolume HRESULT 0x{hr:X8}");
                }
                finally { Marshal.ReleaseComObject(obj); }
            }
            finally { Marshal.ReleaseComObject(dev); }
        }
        finally { Marshal.ReleaseComObject(enumerator); }
    }

    public (bool ok, string message) SetExclusiveMode(string endpointId, bool? allowExclusive, bool? exclusivePriority)
    {
        try
        {
            var pc = (IPolicyConfig)new PolicyConfigClientCom();
            try
            {
                int hr = 0;
                // Windows Sound Control Panel (mmsys.cpl) stores AllowExclusiveMode & ExclusiveModePriority as VT_BOOL (11)
                // with VARIANT_TRUE = -1 (0xFFFF) and VARIANT_FALSE = 0.
                if (allowExclusive.HasValue)
                {
                    var k = AudioConstants.PKEY_AudioEndpoint_AllowExclusiveMode;
                    var pv = new PropVariant { vt = 11 /* VT_BOOL */, ptr1 = new IntPtr(allowExclusive.Value ? -1 : 0) };
                    hr = pc.SetPropertyValue(endpointId, 0, ref k, ref pv);
                }
                if (hr == 0 && exclusivePriority.HasValue)
                {
                    var k = AudioConstants.PKEY_AudioEndpoint_ExclusiveModePriority;
                    var pv = new PropVariant { vt = 11 /* VT_BOOL */, ptr1 = new IntPtr(exclusivePriority.Value ? -1 : 0) };
                    hr = pc.SetPropertyValue(endpointId, 0, ref k, ref pv);
                }
                if (hr == 0)
                {
                    string lbl = string.Join(", ", new[]
                    {
                        allowExclusive.HasValue ? $"Ex.A={(allowExclusive.Value ? "ON" : "OFF")}" : null,
                        exclusivePriority.HasValue ? $"Ex.P={(exclusivePriority.Value ? "ON" : "OFF")}" : null
                    }.Where(x => x != null));
                    return (true, $"Exclusive mode updated ({lbl}).");
                }
                return (false, $"SetPropertyValue HRESULT 0x{hr:X8}");
            }
            finally { Marshal.ReleaseComObject(pc); }
        }
        catch (Exception ex) { AppLog.Trace("AudioConfig.SetExclusiveMode", ex); return (false, ex.Message); }
    }

    public (bool ok, string message) SetRawEndpointMode(string endpointId, bool enableRaw, bool isCapture)
    {
        if (string.IsNullOrWhiteSpace(endpointId))
            return (false, "Invalid endpoint ID.");
        if (!enableRaw)
        {
            var rFxOn = SetSysFxEnabled(endpointId, true);
            return rFxOn.ok
                ? (true, "Raw mode OFF — Windows APOs / Audio Enhancements restored (Disable_SysFx=0).")
                : rFxOn;
        }
        if (isCapture)
            return BypassAllMicEffects(endpointId);

        var rFx = SetSysFxEnabled(endpointId, false);
        var rEx = SetExclusiveMode(endpointId, true, true);
        if (rFx.ok && rEx.ok)
            return (true, "Raw mode ON — APOs bypassed (Disable_SysFx=1), Ex.A=ON, Ex.P=ON.");
        return (rFx.ok || rEx.ok, $"Raw mode partial — APO: {rFx.message} · Excl: {rEx.message}");
    }

    public (bool ok, string message) PrepareExclusiveBypass(string endpointId)
    {
        var r = SetExclusiveMode(endpointId, true, true);
        return r.ok
            ? (true, "Exclusive Mode (Ex.A) & Priority enabled. Apps using Exclusive/KS now bypass audiodg.exe mixer & SRC.")
            : r;
    }

    public (bool ok, string message) ResetDeviceFormat(string endpointId)
    {
        try
        {
            var pc = (IPolicyConfig)new PolicyConfigClientCom();
            try
            {
                int hr = pc.ResetDeviceFormat(endpointId);
                return hr == 0
                    ? (true, "Reset endpoint format to hardware OEM default.")
                    : (false, $"ResetDeviceFormat failed (HRESULT 0x{hr:X8}).");
            }
            finally { Marshal.ReleaseComObject(pc); }
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public (bool ok, string message) SetDefaultEndpoint(string endpointId, string roleMode)
    {
        try
        {
            var pc = (IPolicyConfig)new PolicyConfigClientCom();
            try
            {
                int hr = 0;
                if (roleMode.Equals("All", StringComparison.OrdinalIgnoreCase) ||
                    roleMode.Equals("Both", StringComparison.OrdinalIgnoreCase))
                {
                    hr = pc.SetDefaultEndpoint(endpointId, ERole.eConsole);
                    if (hr == 0) hr = pc.SetDefaultEndpoint(endpointId, ERole.eMultimedia);
                    if (hr == 0) hr = pc.SetDefaultEndpoint(endpointId, ERole.eCommunications);
                }
                else if (roleMode.Equals("Console", StringComparison.OrdinalIgnoreCase) ||
                         roleMode.Equals("Device", StringComparison.OrdinalIgnoreCase))
                {
                    // Match Windows Sound Settings "Default Device" (Console + Multimedia)
                    hr = pc.SetDefaultEndpoint(endpointId, ERole.eConsole);
                    if (hr == 0) hr = pc.SetDefaultEndpoint(endpointId, ERole.eMultimedia);
                }
                else
                {
                    var role = roleMode.ToLowerInvariant() switch
                    {
                        "communications" => ERole.eCommunications,
                        "multimedia" => ERole.eMultimedia,
                        _ => ERole.eConsole
                    };
                    hr = pc.SetDefaultEndpoint(endpointId, role);
                }
                return hr == 0 ? (true, $"Default endpoint updated ({roleMode}).") : (false, $"IPolicyConfig HRESULT 0x{hr:X8}");
            }
            finally { Marshal.ReleaseComObject(pc); }
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public (bool ok, string message) SetEndpointFormat(string endpointId, uint sampleRate, ushort bitsPerSample, ushort channels, bool isFloat)
    {
        if (string.IsNullOrWhiteSpace(endpointId))
            return (false, "Invalid endpoint ID.");
        if (sampleRate == 0 || channels == 0 || bitsPerSample == 0 || (bitsPerSample % 8) != 0)
            return (false, "Invalid audio format parameters.");

        try
        {
            var pc = (IPolicyConfig)new PolicyConfigClientCom();
            try
            {
                // Get current device format to preserve channel mask & valid structure
                uint channelMask = channels switch
                {
                    1 => 0x4u,   // Mono
                    2 => 0x3u,   // Stereo
                    3 => 0x7u,   // 2.1 / L R C
                    4 => 0x33u,  // Quad
                    5 => 0x37u,  // 4.1 / 5.0
                    6 => 0x3Fu,  // 5.1
                    7 => 0x13Fu, // 6.1
                    8 => 0x63Fu, // 7.1
                    _ => 0u
                };

                if (pc.GetDeviceFormat(endpointId, 0, out IntPtr curPtr) == 0 && curPtr != IntPtr.Zero)
                {
                    try
                    {
                        var cur = Marshal.PtrToStructure<WaveFormatEx>(curPtr);
                        if (cur.wFormatTag == 0xFFFE && cur.cbSize >= 22 && cur.nChannels == channels)
                        {
                            var extCur = Marshal.PtrToStructure<WaveFormatExtensible>(curPtr);
                            channelMask = extCur.dwChannelMask;
                        }
                    }
                    finally { Marshal.FreeCoTaskMem(curPtr); }
                }

                ushort blockAlign = (ushort)(channels * (bitsPerSample / 8));
                var subFormat = isFloat
                    ? new Guid("00000003-0000-0010-8000-00AA00389B71") // KSDATAFORMAT_SUBTYPE_IEEE_FLOAT
                    : new Guid("00000001-0000-0010-8000-00AA00389B71"); // KSDATAFORMAT_SUBTYPE_PCM

                var wfxExt = new WaveFormatExtensible
                {
                    Format = new WaveFormatEx
                    {
                        wFormatTag = 0xFFFE,
                        nChannels = channels,
                        nSamplesPerSec = sampleRate,
                        nBlockAlign = blockAlign,
                        nAvgBytesPerSec = sampleRate * blockAlign,
                        wBitsPerSample = bitsPerSample,
                        cbSize = 22
                    },
                    wValidBitsPerSample = bitsPerSample,
                    dwChannelMask = channelMask,
                    SubFormat = subFormat
                };

                int size = Marshal.SizeOf<WaveFormatExtensible>();
                IntPtr pNew = Marshal.AllocCoTaskMem(size);
                try
                {
                    Marshal.StructureToPtr(wfxExt, pNew, false);
                    int hr = pc.SetDeviceFormat(endpointId, pNew, IntPtr.Zero);
                    if (hr != 0)
                        return (false, $"SetDeviceFormat failed (HRESULT 0x{hr:X8}). This format may be unsupported or locked by exclusive mode.");
                    return (true, $"Format changed to {sampleRate} Hz · {bitsPerSample}-bit · {channels}ch.");
                }
                finally { Marshal.FreeCoTaskMem(pNew); }
            }
            finally { Marshal.ReleaseComObject(pc); }
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public (bool ok, string message) SetProcessingPeriod(string endpointId, double periodMs)
    {
        if (string.IsNullOrWhiteSpace(endpointId))
            return (false, "Invalid endpoint ID.");
        if (!double.IsFinite(periodMs) || periodMs <= 0 || periodMs > 1000)
            return (false, "Invalid engine period (ms).");

        try
        {
            var pc = (IPolicyConfig)new PolicyConfigClientCom();
            try
            {
                long hns = (long)Math.Round(periodMs * 10000.0);
                int hr = pc.SetProcessingPeriod(endpointId, ref hns);
                return hr == 0
                    ? (true, $"Engine processing period set to {periodMs:0.##} ms.")
                    : (false, $"SetProcessingPeriod failed (HRESULT 0x{hr:X8}). Try running as Administrator if access is denied.");
            }
            finally { Marshal.ReleaseComObject(pc); }
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public (bool ok, string message) SetSpeakerLayout(string endpointId, uint channelMask)
    {
        if (string.IsNullOrWhiteSpace(endpointId)) return (false, "Invalid endpoint ID.");
        try
        {
            var pc = (IPolicyConfig)new PolicyConfigClientCom();
            try
            {
                var k = AudioConstants.PKEY_AudioEndpoint_PhysicalSpeakers;
                var pv = new PropVariant { vt = 19 /* VT_UI4 */, ptr1 = new IntPtr(unchecked((int)channelMask)) };
                int hr = pc.SetPropertyValue(endpointId, 0, ref k, ref pv);
                return hr == 0
                    ? (true, $"Speaker layout updated (mask 0x{channelMask:X}).")
                    : (false, $"SetSpeakerLayout HRESULT 0x{hr:X8}");
            }
            finally { Marshal.ReleaseComObject(pc); }
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public (bool ok, string message) SetEndpointEnabled(string endpointId, bool enabled)
    {
        try
        {
            var pc = (IPolicyConfig)new PolicyConfigClientCom();
            try
            {
                int hr = pc.SetEndpointVisibility(endpointId, enabled ? 1 : 0);
                return hr == 0
                    ? (true, enabled ? "Endpoint enabled." : "Endpoint disabled.")
                    : (false, $"SetEndpointVisibility failed (HRESULT 0x{hr:X8}). Administrator privileges may be required.");
            }
            finally { Marshal.ReleaseComObject(pc); }
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public (bool ok, string message) SetSysFxEnabled(string endpointId, bool enabled)
    {
        try
        {
            var pc = (IPolicyConfig)new PolicyConfigClientCom();
            try
            {
                var key = AudioConstants.PKEY_AudioEndpoint_Disable_SysFx;
                var pv = new PropVariant
                {
                    vt = 19, // VT_UI4
                    ptr1 = new IntPtr(enabled ? 0 : 1)
                };
                int hr = pc.SetPropertyValue(endpointId, 1, ref key, ref pv);
                return hr == 0
                    ? (true, enabled ? "APOs / Audio Enhancements enabled (Disable_SysFx=0)." : "APOs / Audio Enhancements bypassed (Disable_SysFx=1).")
                    : (false, $"SetPropertyValue failed (HRESULT 0x{hr:X8}). Try 'Run as Admin'.");
            }
            finally { Marshal.ReleaseComObject(pc); }
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    public (bool ok, string message) SetVoicemeeterParameter(string paramName, float value)
    {
        if (string.IsNullOrWhiteSpace(paramName))
            return (false, "Invalid Voicemeeter parameter name.");
        if (!float.IsFinite(value))
            return (false, "Invalid Voicemeeter parameter value.");
        return VoicemeeterClient.Instance.SetParameter(paramName, value);
    }

    public (bool ok, string message) SetDriverConfigDword(string subKey, string valueName, long value)
    {
        return DriverConfigService.SetRegistryDword(subKey, valueName, value);
    }

    public (bool ok, string message) SetSystemAudioSetting(string setting, string taskName, string valueName, string value)
    {
        return setting.ToLowerInvariant() switch
        {
            "ducking" when int.TryParse(value, out int d) => SystemAudioConfigService.SetDucking(d),
            "monomix" => SystemAudioConfigService.SetMonoMix(value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1"),
            "responsiveness" when int.TryParse(value, out int r) => SystemAudioConfigService.SetSystemResponsiveness(r),
            "mmcsstask" => SystemAudioConfigService.SetMmcssTaskSetting(taskName, valueName, value),
            _ => (false, $"Unsupported system audio setting '{setting}'.")
        };
    }

    public (bool ok, string message) SetDriverPowerIdle(string classSubKey, int idleSeconds)
    {
        return SystemAudioConfigService.SetDriverPowerIdle(classSubKey, idleSeconds);
    }

    public (bool ok, string message) SetAppAudioEndpoint(uint pid, string flow, string endpointId)
    {
        var dataFlow = flow.Equals("Capture", StringComparison.OrdinalIgnoreCase)
            ? EDataFlow.eCapture
            : EDataFlow.eRender;
        return AudioPolicyConfigClient.SetPersistedEndpoint(pid, dataFlow, endpointId ?? "");
    }

    public (bool ok, string message) SetMicAgcEnabled(string endpointId, bool enabled)
    {
        return SetCaptureTopologyToggle(endpointId, new Guid("85401FD4-6DE4-4B9D-9869-2D6753A82F3C"), "AGC", enabled);
    }

    public (bool ok, string message) SetMicLoudnessEnabled(string endpointId, bool enabled)
    {
        return SetCaptureTopologyToggle(endpointId, new Guid("7D8B1437-DD53-4350-9C1B-1EE2890BD938"), "Loudness", enabled);
    }

    /// <summary>
    /// Configures Windows' built-in Capture "Listen to this device" (Line-In / Sidetone) tab settings
    /// via IPolicyConfig::SetPropertyValue (PKEY {24DBB0FC-9311-4B3D-9CF0-18FF155639D4},0/1/2).
    /// </summary>
    public (bool ok, string message) SetMicListenMode(string endpointId, bool? enabled, string? targetEndpointId, bool? onBattery)
    {
        if (string.IsNullOrWhiteSpace(endpointId))
            return (false, "Invalid capture endpoint ID.");
        try
        {
            var pc = (IPolicyConfig)new PolicyConfigClientCom();
            try
            {
                int hr = 0;
                if (targetEndpointId != null)
                {
                    var kTgt = AudioConstants.PKEY_AudioEndpoint_ListenTarget;
                    if (string.IsNullOrWhiteSpace(targetEndpointId))
                    {
                        var pvEmpty = new PropVariant { vt = 0 /* VT_EMPTY = Default Playback Device */ };
                        hr = pc.SetPropertyValue(endpointId, 0, ref kTgt, ref pvEmpty);
                    }
                    else
                    {
                        IntPtr pStr = Marshal.StringToCoTaskMemUni(targetEndpointId.Trim());
                        try
                        {
                            var pvStr = new PropVariant { vt = 31 /* VT_LPWSTR */, ptr1 = pStr };
                            hr = pc.SetPropertyValue(endpointId, 0, ref kTgt, ref pvStr);
                        }
                        finally { Marshal.FreeCoTaskMem(pStr); }
                    }
                }
                if (hr == 0 && onBattery.HasValue)
                {
                    var kBat = AudioConstants.PKEY_AudioEndpoint_ListenOnBattery;
                    var pvBat = new PropVariant { vt = 11 /* VT_BOOL */, ptr1 = new IntPtr(onBattery.Value ? -1 : 0) };
                    hr = pc.SetPropertyValue(endpointId, 0, ref kBat, ref pvBat);
                }
                if (hr == 0 && enabled.HasValue)
                {
                    var kEn = AudioConstants.PKEY_AudioEndpoint_ListenEnabled;
                    var pvEn = new PropVariant { vt = 11 /* VT_BOOL */, ptr1 = new IntPtr(enabled.Value ? -1 : 0) };
                    hr = pc.SetPropertyValue(endpointId, 0, ref kEn, ref pvEn);
                }
                if (hr == 0)
                {
                    string status = enabled.HasValue
                        ? (enabled.Value ? "Listen to this device ENABLED." : "Listen to this device DISABLED.")
                        : "Listen playback routing updated.";
                    return (true, status);
                }
                return (false, $"SetPropertyValue (Listen) HRESULT 0x{hr:X8}");
            }
            finally { Marshal.ReleaseComObject(pc); }
        }
        catch (Exception ex) { AppLog.Trace("AudioConfig.SetMicListenMode", ex); return (false, ex.Message); }
    }

    public (bool ok, string message) SetEndpointTone(string endpointId, string band, float levelDb)
    {
        if (string.IsNullOrWhiteSpace(endpointId)) return (false, "Invalid endpoint ID.");
        if (!float.IsFinite(levelDb)) return (false, "Invalid tone dB value.");

        Guid targetIid = band.Trim().ToLowerInvariant() switch
        {
            "bass" => AudioConstants.IID_IAudioBass,
            "mid" or "midrange" => AudioConstants.IID_IAudioMidrange,
            "treble" => AudioConstants.IID_IAudioTreble,
            _ => Guid.Empty
        };
        if (targetIid == Guid.Empty) return (false, $"Unsupported tone band '{band}'.");
        string label = targetIid == AudioConstants.IID_IAudioBass ? "Bass"
            : targetIid == AudioConstants.IID_IAudioMidrange ? "Midrange" : "Treble";

        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        try
        {
            if (enumerator.GetDevice(endpointId, out var dev) != 0 || dev == null)
                return (false, "Endpoint not found.");
            try
            {
                var topoIid = AudioConstants.IID_IDeviceTopology;
                if (dev.Activate(ref topoIid, CLSCTX_ALL, IntPtr.Zero, out var topoObj) != 0 || topoObj is not IDeviceTopology epTopo)
                    return (false, $"Hardware {label} topology unavailable.");
                try
                {
                    if (epTopo.GetConnectorCount(out uint cCount) != 0 || cCount == 0)
                        return (false, $"Hardware {label} connector not found.");
                    var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var visitedTopos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    int changed = 0;
                    for (uint ci = 0; ci < cCount; ci++)
                    {
                        if (epTopo.GetConnector(ci, out var epConn) != 0 || epConn == null) continue;
                        try
                        {
                            if (epConn.GetConnectedTo(out var targetConn) != 0 || targetConn is not IPart startPart) continue;
                            try
                            {
                                changed += WalkAndSetTone(startPart, targetIid, levelDb, visited, visitedTopos, 0);
                            }
                            finally { Marshal.ReleaseComObject(targetConn); }
                        }
                        finally { Marshal.ReleaseComObject(epConn); }
                    }
                    return changed > 0
                        ? (true, $"Hardware {label} set to {levelDb:+0.#;-0.#;0} dB.")
                        : (false, $"Hardware {label} control is not exposed by this driver.");
                }
                finally { Marshal.ReleaseComObject(topoObj); }
            }
            finally { Marshal.ReleaseComObject(dev); }
        }
        finally { Marshal.ReleaseComObject(enumerator); }
    }

    private static int WalkAndSetTone(IPart part, Guid targetIid, float levelDb, HashSet<string> visited, HashSet<string> visitedTopos, int depth)
    {
        if (depth > 24 || visited.Count > 64) return 0;
        part.GetGlobalId(out string gid);
        if (string.IsNullOrWhiteSpace(gid) || !visited.Add(gid)) return 0;

        int changed = 0;
        var iidCopy = targetIid;
        if (part.Activate(CLSCTX_ALL, ref iidCopy, out var obj) == 0 && obj != null)
        {
            try
            {
                Guid ctx = Guid.Empty;
                if (obj is IAudioBass bass && bass.GetLevelRange(0, out float minB, out float maxB, out _) == 0)
                {
                    if (bass.SetLevelUniform(Math.Clamp(levelDb, minB, maxB), ref ctx) == 0) changed++;
                }
                else if (obj is IAudioMidrange mid && mid.GetLevelRange(0, out float minM, out float maxM, out _) == 0)
                {
                    if (mid.SetLevelUniform(Math.Clamp(levelDb, minM, maxM), ref ctx) == 0) changed++;
                }
                else if (obj is IAudioTreble treb && treb.GetLevelRange(0, out float minT, out float maxT, out _) == 0)
                {
                    if (treb.SetLevelUniform(Math.Clamp(levelDb, minT, maxT), ref ctx) == 0) changed++;
                }
            }
            finally { Marshal.ReleaseComObject(obj); }
        }

        int WalkList(int hr, IPartsList? list)
        {
            if (hr != 0 || list == null) return 0;
            int sum = 0;
            try
            {
                list.GetCount(out uint c);
                for (uint i = 0; i < c; i++)
                {
                    if (list.GetPart(i, out var child) == 0 && child != null)
                    {
                        try { sum += WalkAndSetTone(child, targetIid, levelDb, visited, visitedTopos, depth + 1); }
                        finally { Marshal.ReleaseComObject(child); }
                    }
                }
            }
            finally { Marshal.ReleaseComObject(list); }
            return sum;
        }

        changed += WalkList(part.EnumPartsIncoming(out var inL), inL);
        changed += WalkList(part.EnumPartsOutgoing(out var outL), outL);

        if (part is IConnector conn && conn.GetType(out var ct) == 0 && ct == ConnectorType.SoftwareIo &&
            conn.IsConnected(out bool isC) == 0 && isC &&
            conn.GetDeviceIdConnectedTo(out string cDev) == 0 &&
            !string.IsNullOrWhiteSpace(cDev) &&
            !cDev.StartsWith(@"SWD\MMDEVAPI", StringComparison.OrdinalIgnoreCase) &&
            !cDev.StartsWith("{0.", StringComparison.OrdinalIgnoreCase) &&
            visitedTopos.Add(cDev) &&
            conn.GetConnectedTo(out var nextConn) == 0 && nextConn is IPart nextPart)
        {
            try { changed += WalkAndSetTone(nextPart, targetIid, levelDb, visited, visitedTopos, depth + 1); }
            finally { Marshal.ReleaseComObject(nextConn); }
        }
        return changed;
    }

    public (bool ok, string message) BypassAllMicEffects(string endpointId)
    {
        if (string.IsNullOrWhiteSpace(endpointId))
            return (false, "Invalid microphone endpoint ID.");

        var steps = new List<string>();
        bool anyOk = false;

        // 1. Disable Windows SysFx / Voice Clarity (VocaEffectPack) / APOs
        var rFx = SetSysFxEnabled(endpointId, false);
        steps.Add(rFx.ok ? "SysFx/Voice Clarity: OFF" : $"SysFx: failed ({rFx.message})");
        if (rFx.ok) anyOk = true;

        // 2. Enable Exclusive Mode + Priority (allows apps to bypass audiodg.exe capture mixer & SRC)
        var rEx = SetExclusiveMode(endpointId, true, true);
        steps.Add(rEx.ok ? "Excl Bypass: Ready" : $"Excl: failed ({rEx.message})");
        if (rEx.ok) anyOk = true;

        // 3. Hardware KS Auto-Gain Control (AGC) if exposed by mic topology (global ducking kept separate for per-mic calls!)
        var rAgc = SetMicAgcEnabled(endpointId, false);
        if (rAgc.ok)
        {
            steps.Add("HW AGC: OFF");
            anyOk = true;
        }
        else if (rAgc.message.Contains("not exposed", StringComparison.OrdinalIgnoreCase))
        {
            steps.Add("HW AGC: N/A");
        }
        else
        {
            steps.Add($"HW AGC: {rAgc.message}");
        }

        // 4. Disable Hardware KS Loudness if exposed
        var rLoud = SetMicLoudnessEnabled(endpointId, false);
        if (rLoud.ok)
        {
            steps.Add("HW Loudness: OFF");
            anyOk = true;
        }
        else if (rLoud.message.Contains("not exposed", StringComparison.OrdinalIgnoreCase))
        {
            steps.Add("HW Loudness: N/A");
        }

        return (anyOk, "Raw Mic Mode applied — " + string.Join(" · ", steps));
    }

    public (bool ok, string message) BypassAllActiveMics()
    {
        var micIds = new List<string>();
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        try
        {
            if (enumerator.EnumAudioEndpoints(EDataFlow.eCapture, 1 /* ACTIVE */, out var col) == 0 && col != null)
            {
                try
                {
                    col.GetCount(out uint count);
                    for (uint i = 0; i < count; i++)
                    {
                        if (col.Item(i, out var dev) == 0 && dev != null)
                        {
                            try
                            {
                                if (dev.GetId(out string id) == 0 && !string.IsNullOrWhiteSpace(id))
                                    micIds.Add(id);
                            }
                            finally { Marshal.ReleaseComObject(dev); }
                        }
                    }
                }
                finally { Marshal.ReleaseComObject(col); }
            }
        }
        finally { Marshal.ReleaseComObject(enumerator); }

        if (micIds.Count == 0)
            return (false, "No active capture (microphone) endpoints found.");

        int okCount = 0;
        foreach (var id in micIds)
        {
            if (BypassAllMicEffects(id).ok) okCount++;
        }
        return (okCount > 0, $"Raw Mic Mode (Bypass FX/AGC/Ducking/Excl) applied to {okCount}/{micIds.Count} active microphone(s).");
    }

    private static (bool ok, string message) SetCaptureTopologyToggle(string endpointId, Guid targetIid, string label, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(endpointId))
            return (false, "Invalid endpoint ID.");

        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        try
        {
            if (enumerator.GetDevice(endpointId, out var dev) != 0 || dev == null)
                return (false, "Endpoint not found.");
            try
            {
                var topoIid = AudioConstants.IID_IDeviceTopology;
                if (dev.Activate(ref topoIid, CLSCTX_ALL, IntPtr.Zero, out var topoObj) != 0 || topoObj is not IDeviceTopology epTopo)
                    return (false, $"{label} topology unavailable.");
                try
                {
                    if (epTopo.GetConnectorCount(out uint cCount) != 0 || cCount == 0)
                        return (false, $"{label} connector not found.");
                    var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var visitedTopos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    int changed = 0;
                    for (uint ci = 0; ci < cCount; ci++)
                    {
                        if (epTopo.GetConnector(ci, out var epConn) != 0 || epConn == null) continue;
                        try
                        {
                            if (epConn.GetConnectedTo(out var targetConn) != 0 || targetConn is not IPart startPart) continue;
                            try
                            {
                                changed += WalkAndSetToggle(startPart, targetIid, enabled, visited, visitedTopos, 0);
                            }
                            finally { Marshal.ReleaseComObject(targetConn); }
                        }
                        finally { Marshal.ReleaseComObject(epConn); }
                    }
                    if (changed > 0)
                        return (true, $"Hardware {label} set to {(enabled ? "ON" : "OFF")} ({changed} subunit{(changed == 1 ? "" : "s")}).");
                    return (false, $"{label} control is not exposed by this driver.");
                }
                finally { Marshal.ReleaseComObject(topoObj); }
            }
            finally { Marshal.ReleaseComObject(dev); }
        }
        finally { Marshal.ReleaseComObject(enumerator); }
    }

    private static int WalkAndSetToggle(IPart part, Guid targetIid, bool enabled, HashSet<string> visited, HashSet<string> visitedTopos, int depth)
    {
        if (depth > 24 || visited.Count > 64) return 0;
        part.GetGlobalId(out string gid);
        if (string.IsNullOrWhiteSpace(gid) || !visited.Add(gid)) return 0;

        int countChanged = 0;
        var iidCopy = targetIid;
        if (part.Activate(CLSCTX_ALL, ref iidCopy, out var obj) == 0 && obj != null)
        {
            try
            {
                Guid ctx = Guid.Empty;
                if (obj is IAudioAutoGainControl agc && agc.SetEnabled(enabled, ref ctx) == 0)
                    countChanged++;
                else if (obj is IAudioLoudness loud && loud.SetEnabled(enabled, ref ctx) == 0)
                    countChanged++;
            }
            finally { Marshal.ReleaseComObject(obj); }
        }

        // Traverse both incoming & outgoing parts
        int WalkList(int hr, IPartsList? list)
        {
            if (hr != 0 || list == null) return 0;
            int sum = 0;
            try
            {
                list.GetCount(out uint c);
                for (uint i = 0; i < c; i++)
                {
                    if (list.GetPart(i, out var child) == 0 && child != null)
                    {
                        try { sum += WalkAndSetToggle(child, targetIid, enabled, visited, visitedTopos, depth + 1); }
                        finally { Marshal.ReleaseComObject(child); }
                    }
                }
            }
            finally { Marshal.ReleaseComObject(list); }
            return sum;
        }

        countChanged += WalkList(part.EnumPartsIncoming(out var inL), inL);
        countChanged += WalkList(part.EnumPartsOutgoing(out var outL), outL);

        if (part is IConnector conn && conn.GetType(out var ct) == 0 && ct == ConnectorType.SoftwareIo &&
            conn.IsConnected(out bool isC) == 0 && isC &&
            conn.GetDeviceIdConnectedTo(out string cDev) == 0 &&
            !string.IsNullOrWhiteSpace(cDev) &&
            !cDev.StartsWith(@"SWD\MMDEVAPI", StringComparison.OrdinalIgnoreCase) &&
            !cDev.StartsWith("{0.", StringComparison.OrdinalIgnoreCase) &&
            visitedTopos.Add(cDev) &&
            conn.GetConnectedTo(out var nextConn) == 0 && nextConn is IPart nextPart)
        {
            try { countChanged += WalkAndSetToggle(nextPart, targetIid, enabled, visited, visitedTopos, depth + 1); }
            finally { Marshal.ReleaseComObject(nextConn); }
        }

        return countChanged;
    }

    public (bool ok, string message) SetKsSubunitVolume(string endpointId, uint localId, float levelDb)
    {
        if (string.IsNullOrWhiteSpace(endpointId) || !float.IsFinite(levelDb))
            return (false, "Invalid KS subunit volume request.");
        return MutateKsSubunit(endpointId, localId, part =>
        {
            var iid = new Guid("7FB7B48F-531D-44A2-BCB3-5AD5A134B3DC"); // IAudioVolumeLevel
            if (part.Activate(CLSCTX_ALL, ref iid, out var obj) != 0 || obj is not IKsAudioVolumeLevel vol)
                return (false, "Subunit does not expose IAudioVolumeLevel.");
            try
            {
                Guid ctx = Guid.Empty;
                float clamped = levelDb;
                if (vol.GetLevelRange(0, out float minDb, out float maxDb, out _) == 0)
                    clamped = Math.Clamp(levelDb, minDb, maxDb);
                int hr = vol.SetLevelUniform(clamped, ref ctx);
                return hr == 0
                    ? (true, $"KS subunit volume set to {clamped:+0.#;-0.#;0} dB.")
                    : (false, $"SetLevelUniform HRESULT 0x{hr:X8}");
            }
            finally { Marshal.ReleaseComObject(obj); }
        });
    }

    public (bool ok, string message) SetKsSubunitMute(string endpointId, uint localId, bool muted)
    {
        if (string.IsNullOrWhiteSpace(endpointId))
            return (false, "Invalid KS subunit mute request.");
        return MutateKsSubunit(endpointId, localId, part =>
        {
            var iid = new Guid("DF45AEEA-B74A-4B6B-AFAD-2366B6AA012E"); // IAudioMute
            if (part.Activate(CLSCTX_ALL, ref iid, out var obj) != 0 || obj is not IKsAudioMute mute)
                return (false, "Subunit does not expose IAudioMute.");
            try
            {
                Guid ctx = Guid.Empty;
                int hr = mute.SetMute(muted, ref ctx);
                return hr == 0
                    ? (true, $"KS subunit {(muted ? "MUTED" : "UNMUTED")}.")
                    : (false, $"SetMute HRESULT 0x{hr:X8}");
            }
            finally { Marshal.ReleaseComObject(obj); }
        });
    }

    private static (bool ok, string message) MutateKsSubunit(string endpointId, uint localId, Func<IPart, (bool ok, string msg)> action)
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        try
        {
            if (enumerator.GetDevice(endpointId, out var dev) != 0 || dev == null)
                return (false, "Endpoint not found.");
            try
            {
                var topoIid = AudioConstants.IID_IDeviceTopology;
                if (dev.Activate(ref topoIid, CLSCTX_ALL, IntPtr.Zero, out var topoObj) != 0 || topoObj is not IDeviceTopology epTopo)
                    return (false, "IDeviceTopology unavailable.");
                try
                {
                    if (epTopo.GetConnectorCount(out uint cCount) != 0 || cCount == 0)
                        return (false, "No topology connector found.");
                    var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var visitedTopos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    (bool found, bool ok, string msg) Find(IPart part, int depth)
                    {
                        if (depth > 28 || visited.Count > 80) return (false, false, "");
                        part.GetGlobalId(out string gid);
                        if (string.IsNullOrWhiteSpace(gid) || !visited.Add(gid)) return (false, false, "");
                        part.GetLocalId(out uint lid);
                        if (lid == localId)
                        {
                            var r = action(part);
                            return (true, r.ok, r.msg);
                        }
                        (bool, bool, string) WalkList(int hr, IPartsList? list)
                        {
                            if (hr != 0 || list == null) return (false, false, "");
                            try
                            {
                                list.GetCount(out uint cnt);
                                for (uint i = 0; i < cnt; i++)
                                {
                                    if (list.GetPart(i, out var ch) != 0 || ch == null) continue;
                                    try
                                    {
                                        var res = Find(ch, depth + 1);
                                        if (res.found) return res;
                                    }
                                    finally { Marshal.ReleaseComObject(ch); }
                                }
                            }
                            finally { Marshal.ReleaseComObject(list); }
                            return (false, false, "");
                        }
                        var ri = WalkList(part.EnumPartsIncoming(out var inL), inL);
                        if (ri.Item1) return ri;
                        var ro = WalkList(part.EnumPartsOutgoing(out var outL), outL);
                        if (ro.Item1) return ro;
                        if (part is IConnector cn && cn.GetType(out var ct) == 0 && ct == ConnectorType.SoftwareIo &&
                            cn.IsConnected(out bool isC) == 0 && isC &&
                            cn.GetDeviceIdConnectedTo(out string cDev) == 0 &&
                            !string.IsNullOrWhiteSpace(cDev) &&
                            !cDev.StartsWith(@"SWD\MMDEVAPI", StringComparison.OrdinalIgnoreCase) &&
                            !cDev.StartsWith("{0.", StringComparison.OrdinalIgnoreCase) &&
                            visitedTopos.Add(cDev) &&
                            cn.GetConnectedTo(out var nextC) == 0 && nextC is IPart nextP)
                        {
                            try { return Find(nextP, depth + 1); }
                            finally { Marshal.ReleaseComObject(nextC); }
                        }
                        return (false, false, "");
                    }
                    for (uint ci = 0; ci < cCount; ci++)
                    {
                        if (epTopo.GetConnector(ci, out var epConn) != 0 || epConn == null) continue;
                        try
                        {
                            if (epConn.GetConnectedTo(out var tgt) != 0 || tgt is not IPart startP) continue;
                            try
                            {
                                var res = Find(startP, 0);
                                if (res.found) return (res.ok, res.msg);
                            }
                            finally { Marshal.ReleaseComObject(tgt); }
                        }
                        finally { Marshal.ReleaseComObject(epConn); }
                    }
                    return (false, $"KS subunit (localId {localId}) not found.");
                }
                finally { Marshal.ReleaseComObject(topoObj); }
            }
            finally { Marshal.ReleaseComObject(dev); }
        }
        finally { Marshal.ReleaseComObject(enumerator); }
    }

    public (bool ok, string message) BulkConfigureEndpoints(
        List<string> endpointIds,
        uint? sampleRate,
        ushort? bitsPerSample,
        ushort? channels,
        bool? isFloat,
        double? periodMs,
        bool? allowExclusive,
        bool? exclusivePriority,
        bool? sysFxEnabled,
        bool? mute,
        bool resetFormat)
    {
        var ids = endpointIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (ids.Count == 0)
            return (false, "No endpoints selected for bulk configuration.");

        int okCount = 0;
        int failCount = 0;
        var failures = new List<string>();

        foreach (var epId in ids)
        {
            var epErrors = new List<string>();

            if (resetFormat)
            {
                var r = ResetDeviceFormat(epId);
                if (!r.ok) epErrors.Add($"Reset: {r.message}");
            }
            else if (sampleRate.HasValue && sampleRate.Value > 0 && bitsPerSample.HasValue && bitsPerSample.Value > 0)
            {
                ushort targetCh = channels.HasValue && channels.Value > 0
                    ? channels.Value
                    : GetCurrentEndpointChannels(epId);
                bool targetFloat = isFloat ?? (bitsPerSample.Value == 32);
                var r = SetEndpointFormat(epId, sampleRate.Value, bitsPerSample.Value, targetCh, targetFloat);
                if (!r.ok) epErrors.Add($"Format: {r.message}");
            }

            if (periodMs.HasValue && periodMs.Value > 0)
            {
                var r = SetProcessingPeriod(epId, periodMs.Value);
                if (!r.ok) epErrors.Add($"Period: {r.message}");
            }

            if (allowExclusive.HasValue || exclusivePriority.HasValue)
            {
                var r = SetExclusiveMode(epId, allowExclusive, exclusivePriority);
                if (!r.ok) epErrors.Add($"Exclusive: {r.message}");
            }

            if (sysFxEnabled.HasValue)
            {
                var r = SetSysFxEnabled(epId, sysFxEnabled.Value);
                if (!r.ok) epErrors.Add($"SysFx: {r.message}");
            }

            if (mute.HasValue)
            {
                var r = SetEndpointVolume(epId, null, mute.Value);
                if (!r.ok) epErrors.Add($"Mute: {r.message}");
            }

            if (epErrors.Count == 0)
                okCount++;
            else
            {
                failCount++;
                string shortId = epId.Length > 10 ? epId[^9..] : epId;
                failures.Add($"{shortId}: {string.Join("; ", epErrors)}");
            }
        }

        if (failCount == 0)
            return (true, $"Bulk config applied to {okCount}/{ids.Count} endpoint(s).");

        string detail = string.Join(" | ", failures.Take(3));
        if (failures.Count > 3) detail += $" (+{failures.Count - 3} more)";
        return (okCount > 0, $"Bulk config: {okCount} succeeded, {failCount} failed. {detail}");
    }

    private static ushort GetCurrentEndpointChannels(string endpointId)
    {
        try
        {
            var pc = (IPolicyConfig)new PolicyConfigClientCom();
            try
            {
                if (pc.GetDeviceFormat(endpointId, 0, out IntPtr ptr) == 0 && ptr != IntPtr.Zero)
                {
                    try
                    {
                        var wfx = Marshal.PtrToStructure<WaveFormatEx>(ptr);
                        if (wfx.nChannels > 0) return wfx.nChannels;
                    }
                    finally { Marshal.FreeCoTaskMem(ptr); }
                }
            }
            finally { Marshal.ReleaseComObject(pc); }
        }
        catch (Exception ex) { AppLog.Trace("AudioConfigController#1", ex); }
        return 2;
    }
}
