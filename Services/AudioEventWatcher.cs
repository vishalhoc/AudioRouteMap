using System.Runtime.InteropServices;
using AudioRouteMap.Native;

namespace AudioRouteMap.Services;

[ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMNotificationClient
{
    [PreserveSig]
    int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, uint dwNewState);

    [PreserveSig]
    int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);

    [PreserveSig]
    int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);

    [PreserveSig]
    int OnDefaultDeviceChanged(EDataFlow flow, ERole role, [MarshalAs(UnmanagedType.LPWStr)] string pwstrDefaultDeviceId);

    [PreserveSig]
    int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, PropertyKey key);
}

/// <summary>
/// Event-driven Windows CoreAudio push notification watcher (IMMNotificationClient).
/// Fires instant debounced refresh callbacks when devices connect/disconnect, Bluetooth switches,
/// default endpoints change, or endpoint properties (format/exclusive/SysFx) update.
/// </summary>
internal sealed class AudioEventWatcher : IMMNotificationClient, IDisposable
{
    private readonly Action<bool> _onChanged; // bool needsFull
    private IMMDeviceEnumerator? _enumerator;
    private readonly object _lock = new();
    private System.Threading.Timer? _debounceTimer;
    private bool _pendingFull;
    private bool _disposed;

    public AudioEventWatcher(Action<bool> onChanged)
    {
        _onChanged = onChanged;
    }

    private IntPtr _callbackUnk;

    public bool Start()
    {
        lock (_lock)
        {
            if (_enumerator != null || _disposed) return _enumerator != null;
            try
            {
                _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                _callbackUnk = Marshal.GetComInterfaceForObject(this, typeof(IMMNotificationClient));
                int hr = _enumerator.RegisterEndpointNotificationCallback(_callbackUnk);
                if (hr != 0)
                {
                    CleanupEnumerator();
                    return false;
                }
                return true;
            }
            catch
            {
                CleanupEnumerator();
                return false;
            }
        }
    }

    private void ScheduleNotify(bool full)
    {
        if (_disposed) return;
        lock (_lock)
        {
            _pendingFull |= full;
            if (_debounceTimer == null)
            {
                _debounceTimer = new System.Threading.Timer(_ =>
                {
                    bool sendFull;
                    lock (_lock)
                    {
                        sendFull = _pendingFull;
                        _pendingFull = false;
                    }
                    try { _onChanged(sendFull); } catch (Exception ex) { AppLog.Trace("AudioEventWatcher#1", ex); }
                }, null, 180, Timeout.Infinite);
            }
            else
            {
                _debounceTimer.Change(180, Timeout.Infinite);
            }
        }
    }

    public int OnDeviceStateChanged(string pwstrDeviceId, uint dwNewState)
    {
        ScheduleNotify(full: true);
        return 0;
    }

    public int OnDeviceAdded(string pwstrDeviceId)
    {
        ScheduleNotify(full: true);
        return 0;
    }

    public int OnDeviceRemoved(string pwstrDeviceId)
    {
        ScheduleNotify(full: true);
        return 0;
    }

    public int OnDefaultDeviceChanged(EDataFlow flow, ERole role, string pwstrDefaultDeviceId)
    {
        ScheduleNotify(full: true);
        return 0;
    }

    public int OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
    {
        // Only trigger full refresh on format/policy/SysFx/name changes (ignore noisy meter updates)
        ScheduleNotify(full: false);
        return 0;
    }

    private void CleanupEnumerator()
    {
        if (_enumerator != null)
        {
            if (_callbackUnk != IntPtr.Zero)
            {
                try { _enumerator.UnregisterEndpointNotificationCallback(_callbackUnk); } catch (Exception ex) { AppLog.Trace("AudioEventWatcher#2", ex); }
            }
            try { Marshal.ReleaseComObject(_enumerator); } catch (Exception ex) { AppLog.Trace("AudioEventWatcher#3", ex); }
            _enumerator = null;
        }
        if (_callbackUnk != IntPtr.Zero)
        {
            try { Marshal.Release(_callbackUnk); } catch (Exception ex) { AppLog.Trace("AudioEventWatcher#4", ex); }
            _callbackUnk = IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _debounceTimer?.Dispose();
            _debounceTimer = null;
            CleanupEnumerator();
        }
    }
}
