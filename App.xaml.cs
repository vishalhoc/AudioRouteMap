using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using AudioRouteMap.Services;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace AudioRouteMap;

public partial class App : System.Windows.Application
{
    [DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    private readonly AudioSnapshotCoordinator _coordinator = new();
    private readonly AudioConfigController _config = new();

    private Mutex? _singleInstanceMutex;
    private Forms.NotifyIcon? _trayIcon;
    private MainWindow? _mainWindow;
    private TrayMixerWindow? _trayMixer;
    private bool _shownTrayBalloonOnce;

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Length >= 1 && e.Args[0] == "--dump")
        {
            try
            {
                string outPath = Path.GetFullPath(e.Args.Length >= 2 ? e.Args[1] : "snapshot.json");
                string? dir = Path.GetDirectoryName(outPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                var snap = _coordinator.CollectFullSnapshot();
                string json = JsonSerializer.Serialize(snap, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
                });
                File.WriteAllText(outPath, json);
            }
            catch (Exception ex)
            {
                File.WriteAllText("dump_error.txt", ex.ToString());
                Shutdown(1);
                return;
            }
            Shutdown(0);
            return;
        }

        // Enforce single instance (prevents duplicate AudioRouteMap PIDs appearing on each other's route maps)
        bool isNew;
        _singleInstanceMutex = new Mutex(true, @"Local\AudioRouteMap_SingleInstance_v1", out isNew);
        if (!isNew)
        {
            Shutdown(0);
            return;
        }

        // Load persistent settings from OneDrive\Documents\AudioRouteMap\settings.json
        SettingsService.Load();

        base.OnStartup(e);
        InitSystemTray();

        bool startInTrayOnly = e.Args.Any(a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase));
        if (!startInTrayOnly)
        {
            OpenMainWindow();
        }
        else
        {
            TrimMemoryToTray();
        }
    }

    private void InitSystemTray()
    {
        try
        {
            Drawing.Icon? icon = null;
            var res = GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            if (res?.Stream != null)
            {
                icon = new Drawing.Icon(res.Stream);
            }

            var menu = new Forms.ContextMenuStrip();

            var mixerItem = new Forms.ToolStripMenuItem("Quick Mixer (Active Apps)");
            mixerItem.Font = new Drawing.Font(mixerItem.Font, Drawing.FontStyle.Bold);
            mixerItem.Click += (_, _) => Dispatcher.Invoke(ToggleTrayMixer);

            var openItem = new Forms.ToolStripMenuItem("Open Audio Route Map");
            openItem.Click += (_, _) => Dispatcher.Invoke(OpenMainWindow);

            var rawMicItem = new Forms.ToolStripMenuItem("Bypass All Active Mics (Raw Mic)");
            rawMicItem.Click += async (_, _) =>
            {
                var r = await Task.Run(() => _config.BypassAllActiveMics());
                _trayIcon?.ShowBalloonTip(2600, "Raw Mic Mode", r.message, r.ok ? Forms.ToolTipIcon.Info : Forms.ToolTipIcon.Warning);
                if (_mainWindow != null) _mainWindow.RequestRefresh();
            };

            var exitItem = new Forms.ToolStripMenuItem("Exit Audio Route Map");
            exitItem.Click += (_, _) => Dispatcher.Invoke(ExitApp);

            menu.Items.Add(mixerItem);
            menu.Items.Add(openItem);
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add(rawMicItem);
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add(exitItem);

            _trayIcon = new Forms.NotifyIcon
            {
                Icon = icon ?? Drawing.SystemIcons.Application,
                Text = "Windows Audio Route Map — Click for Quick Mixer",
                ContextMenuStrip = menu,
                Visible = true
            };
            _trayIcon.MouseClick += (_, e) =>
            {
                if (e.Button == Forms.MouseButtons.Left)
                    Dispatcher.Invoke(ToggleTrayMixer);
            };
            _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(OpenMainWindow);
        }
        catch { }
    }

    internal void OpenMainWindow()
    {
        if (_mainWindow != null)
        {
            if (!_mainWindow.IsVisible) _mainWindow.Show();
            if (_mainWindow.WindowState == WindowState.Minimized) _mainWindow.WindowState = WindowState.Normal;
            _mainWindow.Activate();
            return;
        }

        _mainWindow = new MainWindow(_coordinator, _config, ToggleTrayMixer);
        _mainWindow.Closed += (_, _) =>
        {
            _mainWindow = null;
            // Free WebView2 + full snapshot caches immediately so tray-mode RAM stays ~40-60 MB!
            _coordinator.ReleaseMemory();
            TrimMemoryToTray();
            if (!_shownTrayBalloonOnce && _trayIcon != null)
            {
                _shownTrayBalloonOnce = true;
                _trayIcon.ShowBalloonTip(1800, "Windows Audio Route Map",
                    "Main UI closed (WebView2 freed). Running quietly in tray — click for Quick Mixer.",
                    Forms.ToolTipIcon.Info);
            }
        };
        _mainWindow.Show();
        _mainWindow.Activate();
    }

    internal void ToggleTrayMixer()
    {
        if (_trayMixer == null)
        {
            _trayMixer = new TrayMixerWindow(_coordinator, _config, OpenMainWindow, () =>
            {
                if (_mainWindow == null) TrimMemoryToTray();
            });
        }
        _trayMixer.ToggleNearTray();
    }

    private static void TrimMemoryToTray()
    {
        // Delay slightly so closed WebView2 child processes finish tearing down before GC compacts
        Task.Run(async () =>
        {
            await Task.Delay(350);
            try
            {
                GC.Collect(2, GCCollectionMode.Aggressive, true, true);
                GC.WaitForPendingFinalizers();
                GC.Collect(2, GCCollectionMode.Aggressive, true, true);
                using var proc = System.Diagnostics.Process.GetCurrentProcess();
                EmptyWorkingSet(proc.Handle);
            }
            catch { }
        });
    }

    private void ExitApp()
    {
        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }
        _trayMixer?.Close();
        _trayMixer = null;
        _mainWindow?.Close();
        _mainWindow = null;
        VoicemeeterClient.Instance.Dispose();
        Shutdown(0);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }
        VoicemeeterClient.Instance.Dispose();
        try { _singleInstanceMutex?.ReleaseMutex(); _singleInstanceMutex?.Dispose(); } catch { }
        base.OnExit(e);
    }
}
