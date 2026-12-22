using Forms = System.Windows.Forms;

using AudioRouteMap.Services;

namespace AudioRouteMap.Native;

/// <summary>
/// Dedicated permanent STA WinForms message-pump thread shared by all VST2 and VST3 plugin hosts.
/// Ensures VSTPluginMain / effOpen / effEditOpen / effEditIdle / IComponent::initialize / IPlugView::attached
/// all run on the SAME pumping STA thread (required by JUCE, Denise Audio, iZotope, ChowDSP, Xfer, etc.),
/// while keeping the main AudioRouteMap WPF UI thread 100% isolated and responsive.
/// </summary>
internal static class VstUiThread
{
    private static readonly object _initLock = new();
    private static Thread? _thread;
    private static Forms.Form? _pumpForm;
    private static readonly ManualResetEventSlim _ready = new(false);

    private static void EnsureStarted()
    {
        if (_pumpForm != null && !_pumpForm.IsDisposed && _thread?.IsAlive == true)
            return;

        lock (_initLock)
        {
            if (_pumpForm != null && !_pumpForm.IsDisposed && _thread?.IsAlive == true)
                return;

            _ready.Reset();
            _thread = new Thread(() =>
            {
                try
                {
                    Forms.Application.SetHighDpiMode(Forms.HighDpiMode.PerMonitorV2);
                }
                catch (Exception ex) { AppLog.Trace("VstUiThread#1", ex); }
                try
                {
                    Forms.Application.EnableVisualStyles();
                    Forms.Application.SetCompatibleTextRenderingDefault(false);
                }
                catch (Exception ex) { AppLog.Trace("VstUiThread#2", ex); }

                var hidden = new Forms.Form
                {
                    ShowInTaskbar = false,
                    FormBorderStyle = Forms.FormBorderStyle.None,
                    Opacity = 0,
                    StartPosition = Forms.FormStartPosition.Manual,
                    Location = new System.Drawing.Point(-32000, -32000),
                    Size = new System.Drawing.Size(1, 1)
                };
                hidden.Load += (_, _) =>
                {
                    // Force handle creation and signal caller immediately
                    _ = hidden.Handle;
                    _pumpForm = hidden;
                    _ready.Set();
                };
                Forms.Application.Run(hidden);
            })
            {
                Name = "AudioRouteMap VST STA Host Thread",
                IsBackground = true
            };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            _ready.Wait(5000);
        }
    }

    public static bool IsOnHostThread => Thread.CurrentThread == _thread;

    public static void Invoke(Action action)
    {
        EnsureStarted();
        var form = _pumpForm;
        if (form == null || form.IsDisposed) { action(); return; }
        if (IsOnHostThread) { action(); return; }
        form.Invoke(action);
    }

    public static T Invoke<T>(Func<T> func)
    {
        EnsureStarted();
        var form = _pumpForm;
        if (form == null || form.IsDisposed) return func();
        if (IsOnHostThread) return func();
        return (T)form.Invoke(func);
    }

    public static void Post(Action action)
    {
        EnsureStarted();
        var form = _pumpForm;
        if (form == null || form.IsDisposed) return;
        if (IsOnHostThread) { action(); return; }
        try { form.BeginInvoke(action); } catch (Exception ex) { AppLog.Trace("VstUiThread#3", ex); }
    }
}
