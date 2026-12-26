using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using AudioRouteMap.Native;
using AudioRouteMap.Services;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace AudioRouteMap;

public partial class App : System.Windows.Application
{
    [DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    private static int CountChildWindows(IntPtr parent)
    {
        if (parent == IntPtr.Zero) return 0;
        int c = 0;
        EnumChildWindows(parent, (_, _) => { c++; return true; }, IntPtr.Zero);
        return c;
    }

    private readonly AudioSnapshotCoordinator _coordinator = new();
    private readonly AudioConfigController _config = new();

    private Mutex? _singleInstanceMutex;
    private Forms.NotifyIcon? _trayIcon;
    private Forms.Timer? _trayClickTimer;
    private MainWindow? _mainWindow;
    private TrayMixerWindow? _trayMixer;
    private bool _shownTrayBalloonOnce;

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, exArgs) =>
        {
            try
            {
                string logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AudioRouteMap");
                Directory.CreateDirectory(logDir);
                File.AppendAllText(Path.Combine(logDir, "crash.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {exArgs.Exception}\n\n");
            }
            catch (Exception ex) { AppLog.Trace("App.xaml#1", ex); }
        };

        if (e.Args.Length >= 2 && e.Args[0] == "--test-gui")
        {
            string path = e.Args[1];
            string outFile = e.Args.Length >= 3 ? Path.GetFullPath(e.Args[2]) : Path.GetFullPath("gui_test.txt");
            try
            {
                if (path.EndsWith(".vst3", StringComparison.OrdinalIgnoreCase))
                {
                    using var h = new Vst3Host(path);
                    bool ok = h.Load(48000, 512, out string err);
                    if (!ok) { File.WriteAllText(outFile, $"LOAD_FAIL: {err}"); Shutdown(2); return; }
                    var ed = h.OpenEditor("GUI Probe");
                    Thread.Sleep(2200);
                    IntPtr hwnd = h.EditorHandle;
                    int kids = CountChildWindows(hwnd);
                    File.WriteAllText(outFile, $"VST3\nLoadOk={ok}\nOpenOk={ed.ok} Msg={ed.message}\nCtrlInfo={h.ControllerDebugInfo}\nHwnd=0x{hwnd:X}\nChildCount={kids}\nAttachHr=0x{h.LastAttachHr:X8}\nErr={h.LastEditorError}");
                    h.Dispose();
                }
                else
                {
                    using var h = new Vst2Host(path);
                    bool ok = h.Load(48000, 512, out string err);
                    if (!ok) { File.WriteAllText(outFile, $"LOAD_FAIL: {err}"); Shutdown(2); return; }
                    var ed = h.OpenEditor("GUI Probe");
                    Thread.Sleep(2200);
                    IntPtr hwnd = h.EditorHandle;
                    int kids = CountChildWindows(hwnd);
                    File.WriteAllText(outFile, $"VST2\nLoadOk={ok}\nOpenOk={ed.ok} Msg={ed.message}\nHwnd=0x{hwnd:X}\nChildCount={kids}\nEffEditOpenRes={h.EffEditOpenResult}\nRect={h.EditorRectInfo}\nErr={h.LastEditorError}");
                    h.Dispose();
                }
            }
            catch (Exception ex) { File.WriteAllText(outFile, $"EXC:\n{ex}"); }
            Shutdown(0);
            return;
        }

        if (e.Args.Length >= 1 && e.Args[0] == "--test-asio-host")
        {
            string outFile = e.Args.Length >= 2 ? Path.GetFullPath(e.Args[1]) : Path.GetFullPath("asio_host_test.txt");
            var sb = new System.Text.StringBuilder();
            using var root = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\ASIO");
            if (root != null)
            {
                foreach (string name in root.GetSubKeyNames())
                {
                    if (!name.Contains("Insert", StringComparison.OrdinalIgnoreCase) && !name.Equals("Voicemeeter Virtual ASIO", StringComparison.OrdinalIgnoreCase))
                        continue;
                    using var dk = root.OpenSubKey(name);
                    string clsid = dk?.GetValue("CLSID")?.ToString() ?? "";
                    sb.AppendLine($"=== {name} ({clsid}) ===");
                    try
                    {
                        using var host = new AsioHostEngine(clsid, 0, 1, 0, 1, (inL, inR, outL, outR, n) =>
                        {
                            Array.Copy(inL, outL, n);
                            Array.Copy(inR, outR, n);
                        });
                        var (ok, err) = host.Start();
                        if (ok)
                        {
                            Thread.Sleep(600);
                            sb.AppendLine($"START=OK SR={host.SampleRate} Buf={host.BufferFrames} InLat={host.InputLatencyFrames} OutLat={host.OutputLatencyFrames} LatMs={host.LatencyMs:F2} Types=[{host.SampleTypeInfo}] Callbacks={host.CallbackCount} InPk={host.InputPeak:F5} OutPk={host.OutputPeak:F5} CPU={host.CpuPct:F2}%");
                        }
                        else
                        {
                            sb.AppendLine($"START=FAIL Err={err}");
                        }
                    }
                    catch (Exception ex)
                    {
                        sb.AppendLine($"EXC={ex.GetType().Name}: {ex.Message}");
                    }
                }
            }
            File.WriteAllText(outFile, sb.ToString());
            Shutdown(0);
            return;
        }

        if (e.Args.Length >= 1 && e.Args[0] == "--test-asio")
        {
            string outFile = e.Args.Length >= 2 ? Path.GetFullPath(e.Args[1]) : Path.GetFullPath("asio_test.txt");
            var sb = new System.Text.StringBuilder();
            using var root = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\ASIO");
            if (root != null)
            {
                foreach (string name in root.GetSubKeyNames())
                {
                    using var dk = root.OpenSubKey(name);
                    string clsid = dk?.GetValue("CLSID")?.ToString() ?? "";
                    var res = AsioChannelProbe.ProbeCached(clsid);
                    sb.AppendLine($"=== {name} ({clsid}) ===");
                    sb.AppendLine($"Ok={res.Ok} In={res.InputChannels} Out={res.OutputChannels} SR={res.SampleRate} Buf={res.PreferredBuffer} ({res.MinBuffer}-{res.MaxBuffer}) Err={res.Error}");
                    foreach (var ch in res.Channels)
                        sb.AppendLine($"  [{(ch.IsInput ? "IN " : "OUT")} {ch.Index}] {ch.Name} (grp={ch.Group} type={ch.SampleType} active={ch.IsActive})");
                }
            }
            File.WriteAllText(outFile, sb.ToString());
            Shutdown(0);
            return;
        }

        if (e.Args.Length >= 1 && e.Args[0] == "--test-tray")
        {
            try
            {
                string outFile = e.Args.Length >= 2 ? Path.GetFullPath(e.Args[1]) : Path.GetFullPath("tray_test.txt");
                SettingsService.Load();
                var win = new TrayMixerWindow(_coordinator, _config, () => { });
                win.ToggleNearTray();
                for (int i = 0; i < 6; i++)
                {
                    Thread.Sleep(120);
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                }
                var wa = SystemParameters.WorkArea;
                var ws = DependencyPropertyHelper.GetValueSource(win, FrameworkElement.WidthProperty);
                File.WriteAllText(outFile, $"OK\nIsVisible={win.IsVisible}\nPropW={win.Width} (src={ws.BaseValueSource})\nMinW={win.MinWidth} MaxW={win.MaxWidth}\nActualW={win.ActualWidth}\nActualH={win.ActualHeight}\nLeft={win.Left}\nTop={win.Top}\nMaxH={win.MaxHeight}\nWorkArea={wa.Left},{wa.Top},{wa.Width}x{wa.Height}\nBorderW={(win.Content as FrameworkElement)?.ActualWidth}");
                win.Close();
            }
            catch (Exception ex)
            {
                string outFile = e.Args.Length >= 2 ? Path.GetFullPath(e.Args[1]) : Path.GetFullPath("tray_test.txt");
                File.WriteAllText(outFile, $"FAIL:\n{ex}");
            }
            Shutdown(0);
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--test-vst3")
        {
            try
            {
                string vst3Path = e.Args[1];
                string outFile = e.Args.Length >= 3 ? Path.GetFullPath(e.Args[2]) : Path.GetFullPath("vst3_test.txt");
                using var host = new AudioRouteMap.Native.Vst3Host(vst3Path);
                bool ok = host.Load(48000, 512, out string err);
                if (!ok)
                {
                    File.WriteAllText(outFile, $"FAIL: {err}");
                    Shutdown(2);
                    return;
                }
                float[] inL = new float[512], inR = new float[512], outL = new float[512], outR = new float[512];
                for (int i = 0; i < 512; i++)
                {
                    float s = MathF.Sin(2f * MathF.PI * 80f * i / 48000f) * 0.5f;
                    inL[i] = s; inR[i] = s;
                }
                unsafe
                {
                    fixed (float* pInL = inL, pInR = inR, pOutL = outL, pOutR = outR)
                    {
                        host.ProcessStereo(pInL, pInR, pOutL, pOutR, 512);
                    }
                }
                File.WriteAllText(outFile, $"OK\nName={host.EffectName}\nBinary={host.PluginPath}\nHasEditor={host.HasEditor}\nDelaySamples={host.InitialDelaySamples}\nInPeak={inL.Max(MathF.Abs):F4}\nOutPeak={outL.Max(MathF.Abs):F4}");
            }
            catch (Exception ex)
            {
                string outFile = e.Args.Length >= 3 ? Path.GetFullPath(e.Args[2]) : Path.GetFullPath("vst3_test.txt");
                File.WriteAllText(outFile, $"EXC:\n{ex}");
                Shutdown(1);
                return;
            }
            Shutdown(0);
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--test-vst")
        {
            try
            {
                string dllPath = e.Args[1];
                string outFile = e.Args.Length >= 3 ? Path.GetFullPath(e.Args[2]) : Path.GetFullPath("vst_test.txt");
                using var host = new AudioRouteMap.Native.Vst2Host(dllPath);
                bool ok = host.Load(48000, 512, out string err);
                if (!ok)
                {
                    File.WriteAllText(outFile, $"FAIL: {err}");
                    Shutdown(2);
                    return;
                }
                float[] inL = new float[512], inR = new float[512], outL = new float[512], outR = new float[512];
                for (int i = 0; i < 512; i++)
                {
                    float s = MathF.Sin(2f * MathF.PI * 80f * i / 48000f) * 0.5f;
                    inL[i] = s;
                    inR[i] = s;
                }
                unsafe
                {
                    fixed (float* pInL = inL, pInR = inR, pOutL = outL, pOutR = outR)
                    {
                        host.ProcessStereo(pInL, pInR, pOutL, pOutR, 512);
                    }
                }
                float inPeak = inL.Max(MathF.Abs);
                float outPeak = outL.Max(MathF.Abs);
                string? state = host.GetStateBase64();
                bool stateRoundTrip = false;
                if (!string.IsNullOrEmpty(state))
                {
                    host.SetStateBase64(state);
                    stateRoundTrip = true;
                }
                string report = $"OK\nName={host.EffectName}\nVendor={host.VendorName}\nIn={host.NumInputs}\nOut={host.NumOutputs}\nParams={host.NumParams}\nPrograms={host.NumPrograms}\nHasEditor={host.HasEditor}\nUsesChunks={host.UsesChunks}\nDelaySamples={host.InitialDelaySamples}\nInPeak={inPeak:F4}\nOutPeak={outPeak:F4}\nStateLen={state?.Length ?? 0}\nStateRoundTrip={stateRoundTrip}";
                File.WriteAllText(outFile, report);
            }
            catch (Exception ex)
            {
                File.WriteAllText("vst_test_error.txt", ex.ToString());
                Shutdown(1);
                return;
            }
            Shutdown(0);
            return;
        }

        if (e.Args.Length >= 4 && e.Args[0] == "--test-engine")
        {
            string dllPath = e.Args[1];
            string inEp = e.Args[2];
            string outEp = e.Args[3];
            string outFile = e.Args.Length >= 5 ? Path.GetFullPath(e.Args[4]) : Path.GetFullPath("engine_test.txt");
            var prev = SettingsService.Current.PluginNodes.ToList();
            bool prevEn = SettingsService.Current.PluginSupportEnabled;
            try
            {
                var tmp = new PluginNodeConfig
                {
                    Id = "__probe__",
                    Name = "Probe VST2",
                    Kind = "VST2",
                    PluginPath = dllPath,
                    Enabled = true,
                    WetDry = 1f,
                    InputSourceId = inEp,
                    OutputTargetId = outEp
                };
                SettingsService.Current.PluginSupportEnabled = true;
                SettingsService.Current.PluginNodes.Add(tmp);
                VstAudioEngine.Instance.SetSnapshotProvider(() => _coordinator.CollectFullSnapshot());
                var (ok, msg) = VstAudioEngine.Instance.StartPipeline("__probe__");
                Thread.Sleep(1500);
                var states = VstAudioEngine.Instance.GetAllRuntimeStates(new[] { tmp });
                var st = states["__probe__"];
                VstAudioEngine.Instance.StopPipeline("__probe__");
                File.WriteAllText(outFile, $"StartOk={ok}\nMsg={msg}\nIsRunning={st.IsRunning}\nStatus={st.Status}\nError={st.Error}\nSR={st.SampleRate}\nBuf={st.BufferFrames}\nLatencyMs={st.LatencyMs}\nCpuPct={st.CpuPct}\nInPeak={st.InputPeak:F5}\nOutPeak={st.OutputPeak:F5}\nInName={st.ResolvedInputName}\nOutName={st.ResolvedOutputName}");
            }
            finally
            {
                VstAudioEngine.Instance.StopAll();
                SettingsService.Update(s =>
                {
                    s.PluginNodes.RemoveAll(n => n.Id == "__probe__");
                    s.PluginSupportEnabled = prevEn;
                });
            }
            Shutdown(0);
            return;
        }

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

        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { VstAudioEngine.Instance.StopAll(); } catch (Exception ex) { AppLog.Trace("App.ProcessExit.StopVst", ex); }
            try { VoicemeeterClient.Instance.Dispose(); } catch (Exception ex) { AppLog.Trace("App.ProcessExit.Vm", ex); }
        };

        bool startInTrayOnly = e.Args.Any(a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase));
        if (!startInTrayOnly)
        {
            OpenMainWindow();
        }
        else
        {
            TrimMemoryToTray();
        }

        // Honor Auto-Start Engine preference for any enabled plugin nodes (delayed slightly so snapshot is ready)
        if (SettingsService.Current.PluginSupportEnabled &&
            SettingsService.Current.PluginNodes.Any(n => n.Enabled && n.AutoStartEngine))
        {
            Task.Run(async () =>
            {
                await Task.Delay(1800);
                try
                {
                    VstAudioEngine.Instance.SetSnapshotProvider(() => _coordinator.CollectFullSnapshot());
                    foreach (var pn in SettingsService.Current.PluginNodes.Where(n => n.Enabled && n.AutoStartEngine).ToList())
                    {
                        try { VstAudioEngine.Instance.StartPipeline(pn.Id); } catch (Exception ex) { AppLog.Trace("App.AutoStartPlugin", ex); }
                    }
                }
                catch (Exception ex) { AppLog.Trace("App.AutoStartTask", ex); }
            });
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

            var menu = new Forms.ContextMenuStrip
            {
                ShowImageMargin = true,
                ShowCheckMargin = true,
                Padding = new Forms.Padding(4),
                Font = new Drawing.Font("Segoe UI", 9.25f, Drawing.FontStyle.Regular),
                Renderer = new ThemedTrayMenuRenderer(AudioRouteMap.MainWindow.IsEffectiveLightTheme())
            };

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

            var muteOutItem = new Forms.ToolStripMenuItem("Mute Default Output");
            var muteInItem = new Forms.ToolStripMenuItem("Mute Default Mic");
            var defOutMenu = new Forms.ToolStripMenuItem("Default Output");
            var defInMenu = new Forms.ToolStripMenuItem("Default Input (Mic)");
            var stopDspItem = new Forms.ToolStripMenuItem("Stop All Live DSP");
            stopDspItem.Click += (_, _) =>
            {
                var r = VstAudioEngine.Instance.StopAll();
                _trayIcon?.ShowBalloonTip(2000, "Live DSP", r.message, Forms.ToolTipIcon.Info);
                if (_mainWindow != null) _mainWindow.RequestRefresh();
            };

            menu.Opening += (_, _) =>
            {
                try
                {
                    ApplyTrayMenuTheme(menu);
                    var snap = _coordinator.CollectTraySnapshot(includeDeviceDetails: false);
                    var activeOut = snap.Endpoints.Where(e => e.State == "Active" && e.DataFlow == "Render").OrderBy(e => e.FriendlyName).ToList();
                    var activeIn = snap.Endpoints.Where(e => e.State == "Active" && e.DataFlow == "Capture").OrderBy(e => e.FriendlyName).ToList();
                    var dOut = activeOut.FirstOrDefault(e => e.IsDefaultConsole) ?? activeOut.FirstOrDefault();
                    var dIn = activeIn.FirstOrDefault(e => e.IsDefaultConsole) ?? activeIn.FirstOrDefault();

                    muteOutItem.Enabled = dOut?.Volume != null;
                    muteOutItem.Checked = dOut?.Volume?.IsMuted == true;
                    muteOutItem.Text = dOut != null ? $"Mute Output ({ShortTrayName(dOut.FriendlyName)})" : "Mute Default Output";

                    muteInItem.Enabled = dIn?.Volume != null;
                    muteInItem.Checked = dIn?.Volume?.IsMuted == true;
                    muteInItem.Text = dIn != null ? $"Mute Mic ({ShortTrayName(dIn.FriendlyName)})" : "Mute Default Mic";

                    defOutMenu.DropDownItems.Clear();
                    foreach (var ep in activeOut)
                    {
                        var it = new Forms.ToolStripMenuItem(ep.FriendlyName) { Checked = ep.IsDefaultConsole };
                        string id = ep.Id;
                        it.Click += async (_, _) =>
                        {
                            await Task.Run(() => _config.SetDefaultEndpoint(id, "Console"));
                            UpdateTrayTooltip();
                            if (_mainWindow != null) _mainWindow.RequestRefresh();
                        };
                        defOutMenu.DropDownItems.Add(it);
                    }
                    defInMenu.DropDownItems.Clear();
                    foreach (var ep in activeIn)
                    {
                        var it = new Forms.ToolStripMenuItem(ep.FriendlyName) { Checked = ep.IsDefaultConsole };
                        string id = ep.Id;
                        it.Click += async (_, _) =>
                        {
                            await Task.Run(() => _config.SetDefaultEndpoint(id, "Console"));
                            UpdateTrayTooltip();
                            if (_mainWindow != null) _mainWindow.RequestRefresh();
                        };
                        defInMenu.DropDownItems.Add(it);
                    }

                    int dspRun = VstAudioEngine.Instance.RunningCount;
                    stopDspItem.Visible = dspRun > 0;
                    stopDspItem.Text = $"Stop All Live DSP ({dspRun})";

                    UpdateTrayTooltipFromSnapshot(dOut, dIn);
                }
                catch (Exception ex) { AppLog.Trace("App.TrayMenu.Opening", ex); }
            };

            muteOutItem.Click += async (_, _) =>
            {
                var snap = await Task.Run(() => _coordinator.CollectTraySnapshot(includeDeviceDetails: false));
                var dOut = snap.Endpoints.FirstOrDefault(e => e.State == "Active" && e.DataFlow == "Render" && e.IsDefaultConsole);
                if (dOut?.Volume != null)
                {
                    await Task.Run(() => _config.SetEndpointVolume(dOut.Id, null, !dOut.Volume.IsMuted));
                    UpdateTrayTooltip();
                    if (_mainWindow != null) _mainWindow.RequestRefresh();
                }
            };
            muteInItem.Click += async (_, _) =>
            {
                var snap = await Task.Run(() => _coordinator.CollectTraySnapshot(includeDeviceDetails: false));
                var dIn = snap.Endpoints.FirstOrDefault(e => e.State == "Active" && e.DataFlow == "Capture" && e.IsDefaultConsole);
                if (dIn?.Volume != null)
                {
                    await Task.Run(() => _config.SetEndpointVolume(dIn.Id, null, !dIn.Volume.IsMuted));
                    UpdateTrayTooltip();
                    if (_mainWindow != null) _mainWindow.RequestRefresh();
                }
            };

            var startupItem = new Forms.ToolStripMenuItem("Start with Windows (Tray)")
            {
                Checked = StartupService.IsEnabled(),
                CheckOnClick = false
            };
            startupItem.Click += (_, _) =>
            {
                bool next = !StartupService.IsEnabled();
                bool trayOnly = SettingsService.Current.AutoStartTrayOnly;
                var r = StartupService.SetEnabled(next, trayOnly);
                startupItem.Checked = StartupService.IsEnabled();
                _trayIcon?.ShowBalloonTip(2000, "Windows Startup", r.message, r.ok ? Forms.ToolTipIcon.Info : Forms.ToolTipIcon.Warning);
                if (_mainWindow != null) _mainWindow.RequestRefresh();
            };

            var exitItem = new Forms.ToolStripMenuItem("Exit Audio Route Map");
            exitItem.Click += (_, _) => Dispatcher.Invoke(ExitApp);

            menu.Items.Add(mixerItem);
            menu.Items.Add(openItem);
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add(muteOutItem);
            menu.Items.Add(muteInItem);
            menu.Items.Add(defOutMenu);
            menu.Items.Add(defInMenu);
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add(rawMicItem);
            menu.Items.Add(stopDspItem);
            menu.Items.Add(startupItem);
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add(exitItem);

            _trayIcon = new Forms.NotifyIcon
            {
                Icon = icon ?? Drawing.SystemIcons.Application,
                Text = "Windows Audio Route Map",
                ContextMenuStrip = menu,
                Visible = true
            };
            // Debounce MouseClick against DoubleClick so double-click opens Main Window without flashing Quick Mixer
            _trayClickTimer = new Forms.Timer { Interval = Math.Max(180, Math.Min(350, Forms.SystemInformation.DoubleClickTime / 2)) };
            _trayClickTimer.Tick += (_, _) =>
            {
                _trayClickTimer.Stop();
                Dispatcher.Invoke(ToggleTrayMixer);
            };
            _trayIcon.MouseClick += (_, e) =>
            {
                if (e.Button == Forms.MouseButtons.Left)
                {
                    _trayClickTimer?.Stop();
                    _trayClickTimer?.Start();
                }
            };
            _trayIcon.DoubleClick += (_, _) =>
            {
                _trayClickTimer?.Stop();
                Dispatcher.Invoke(OpenMainWindow);
            };
            UpdateTrayTooltip();
        }
        catch (Exception ex) { AppLog.Trace("App.InitSystemTray", ex); }
    }

    private static string ShortTrayName(string name)
    {
        int p = name.IndexOf(" (", StringComparison.Ordinal);
        string s = p > 0 ? name[..p].Trim() : name;
        return s.Length > 20 ? s[..18] + "…" : s;
    }

    private void UpdateTrayTooltip()
    {
        Task.Run(() =>
        {
            try
            {
                var snap = _coordinator.CollectTraySnapshot(includeDeviceDetails: false);
                var dOut = snap.Endpoints.FirstOrDefault(e => e.State == "Active" && e.DataFlow == "Render" && e.IsDefaultConsole);
                var dIn = snap.Endpoints.FirstOrDefault(e => e.State == "Active" && e.DataFlow == "Capture" && e.IsDefaultConsole);
                Dispatcher.BeginInvoke(() => UpdateTrayTooltipFromSnapshot(dOut, dIn));
            }
            catch (Exception ex) { AppLog.Trace("App.UpdateTrayTooltip", ex); }
        });
    }

    private void UpdateTrayTooltipFromSnapshot(AudioRouteMap.Models.AudioEndpointInfo? dOut, AudioRouteMap.Models.AudioEndpointInfo? dIn)
    {
        if (_trayIcon == null) return;
        string outTxt = dOut?.Volume != null
            ? (dOut.Volume.IsMuted ? "Out:MUTE" : $"Out:{Math.Round(dOut.Volume.MasterScalar * 100)}%")
            : "Out:—";
        string inTxt = dIn?.Volume != null
            ? (dIn.Volume.IsMuted ? "Mic:MUTE" : $"Mic:{Math.Round(dIn.Volume.MasterScalar * 100)}%")
            : "Mic:—";
        string text = $"Audio Route Map · {outTxt} · {inTxt}";
        if (text.Length > 63) text = text[..63];
        _trayIcon.Text = text;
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
            if (!SettingsService.Current.CloseToTray)
            {
                ExitApp();
                return;
            }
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

    private static void ApplyTrayMenuTheme(Forms.ContextMenuStrip? menu)
    {
        if (menu == null) return;
        bool light = AudioRouteMap.MainWindow.IsEffectiveLightTheme();
        menu.Renderer = new ThemedTrayMenuRenderer(light);
        menu.BackColor = light ? Drawing.Color.FromArgb(255, 255, 255) : Drawing.Color.FromArgb(13, 19, 31);
        menu.ForeColor = light ? Drawing.Color.FromArgb(16, 24, 40) : Drawing.Color.FromArgb(234, 240, 248);
        foreach (Forms.ToolStripItem it in menu.Items)
        {
            if (it is Forms.ToolStripMenuItem mi)
            {
                mi.ForeColor = menu.ForeColor;
                if (mi.DropDown is Forms.ToolStripDropDownMenu ddm)
                {
                    ddm.Renderer = menu.Renderer;
                    ddm.BackColor = menu.BackColor;
                    ddm.ForeColor = menu.ForeColor;
                    foreach (Forms.ToolStripItem sub in ddm.Items) sub.ForeColor = menu.ForeColor;
                }
            }
        }
    }

    internal void ApplyThemeToTrayMixer()
    {
        Dispatcher.Invoke(() =>
        {
            _trayMixer?.ApplyTheme();
            ApplyTrayMenuTheme(_trayIcon?.ContextMenuStrip);
        });
    }

    private sealed class ThemedTrayMenuRenderer : Forms.ToolStripProfessionalRenderer
    {
        private readonly bool _light;
        public ThemedTrayMenuRenderer(bool light) : base(new ThemedTrayColorTable(light))
        {
            _light = light;
            RoundedEdges = true;
        }
        protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
        {
            if (!e.Item.Enabled)
                e.TextColor = _light ? Drawing.Color.FromArgb(148, 163, 184) : Drawing.Color.FromArgb(95, 110, 132);
            else if (e.Item.Selected)
                e.TextColor = _light ? Drawing.Color.FromArgb(2, 6, 23) : Drawing.Color.White;
            else
                e.TextColor = _light ? Drawing.Color.FromArgb(16, 24, 40) : Drawing.Color.FromArgb(234, 240, 248);
            base.OnRenderItemText(e);
        }
        protected override void OnRenderItemCheck(Forms.ToolStripItemImageRenderEventArgs e)
        {
            var rect = new Drawing.Rectangle(e.ImageRectangle.X - 1, e.ImageRectangle.Y - 1, e.ImageRectangle.Width + 2, e.ImageRectangle.Height + 2);
            var accent = _light ? Drawing.Color.FromArgb(2, 132, 199) : Drawing.Color.FromArgb(56, 189, 248);
            var fill = _light ? Drawing.Color.FromArgb(224, 242, 254) : Drawing.Color.FromArgb(22, 46, 72);
            using var b = new Drawing.SolidBrush(fill);
            using var p = new Drawing.Pen(accent, 1f);
            e.Graphics.FillRectangle(b, rect);
            e.Graphics.DrawRectangle(p, rect);
            using var pen = new Drawing.Pen(accent, 2f);
            e.Graphics.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            e.Graphics.DrawLines(pen, new[]
            {
                new Drawing.Point(rect.Left + 4, rect.Top + rect.Height / 2),
                new Drawing.Point(rect.Left + 7, rect.Bottom - 5),
                new Drawing.Point(rect.Right - 4, rect.Top + 5)
            });
        }
        protected override void OnRenderSeparator(Forms.ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            var sep = _light ? Drawing.Color.FromArgb(214, 223, 236) : Drawing.Color.FromArgb(34, 48, 71);
            using var p = new Drawing.Pen(sep);
            e.Graphics.DrawLine(p, 10, y, e.Item.Width - 10, y);
        }
    }

    private sealed class ThemedTrayColorTable : Forms.ProfessionalColorTable
    {
        private readonly bool _light;
        public ThemedTrayColorTable(bool light) { _light = light; }
        public override Drawing.Color ToolStripDropDownBackground => _light ? Drawing.Color.FromArgb(255, 255, 255) : Drawing.Color.FromArgb(13, 19, 31);
        public override Drawing.Color ImageMarginGradientBegin => ToolStripDropDownBackground;
        public override Drawing.Color ImageMarginGradientMiddle => ToolStripDropDownBackground;
        public override Drawing.Color ImageMarginGradientEnd => ToolStripDropDownBackground;
        public override Drawing.Color MenuBorder => _light ? Drawing.Color.FromArgb(182, 196, 214) : Drawing.Color.FromArgb(52, 74, 107);
        public override Drawing.Color MenuItemBorder => _light ? Drawing.Color.FromArgb(125, 211, 252) : Drawing.Color.FromArgb(56, 189, 248);
        public override Drawing.Color MenuItemSelected => _light ? Drawing.Color.FromArgb(232, 244, 253) : Drawing.Color.FromArgb(24, 40, 62);
        public override Drawing.Color MenuItemSelectedGradientBegin => MenuItemSelected;
        public override Drawing.Color MenuItemSelectedGradientEnd => MenuItemSelected;
        public override Drawing.Color MenuItemPressedGradientBegin => MenuItemSelected;
        public override Drawing.Color MenuItemPressedGradientEnd => MenuItemSelected;
        public override Drawing.Color CheckBackground => Drawing.Color.Transparent;
        public override Drawing.Color CheckSelectedBackground => Drawing.Color.Transparent;
        public override Drawing.Color CheckPressedBackground => Drawing.Color.Transparent;
        public override Drawing.Color SeparatorDark => _light ? Drawing.Color.FromArgb(214, 223, 236) : Drawing.Color.FromArgb(34, 48, 71);
        public override Drawing.Color SeparatorLight => SeparatorDark;
    }

    internal void ToggleTrayMixer()
    {
        try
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
        catch (Exception ex)
        {
            try
            {
                string logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AudioRouteMap");
                Directory.CreateDirectory(logDir);
                File.AppendAllText(Path.Combine(logDir, "crash.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] ToggleTrayMixer: {ex}\n\n");
            }
            catch (Exception logEx) { AppLog.Trace("App.xaml#2", logEx); }
            _trayIcon?.ShowBalloonTip(3500, "Quick Mixer Error", ex.Message, Forms.ToolTipIcon.Error);
        }
    }

    internal void ReleaseSingleInstanceMutex()
    {
        try
        {
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
        }
        catch (Exception ex) { AppLog.Trace("App.ReleaseMutex", ex); }
        _singleInstanceMutex = null;
    }

    private static void TrimMemoryToTray()
    {
        // Never run aggressive compacting GC / EmptyWorkingSet while live VST2 audio engines are pumping!
        if (VstAudioEngine.Instance.RunningCount > 0) return;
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
            catch (Exception ex) { AppLog.Trace("App.TrimMemory", ex); }
        });
    }

    private void ExitApp()
    {
        _trayClickTimer?.Stop();
        _trayClickTimer?.Dispose();
        _trayClickTimer = null;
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
        VstAudioEngine.Instance.StopAll();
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
        VstAudioEngine.Instance.StopAll();
        VoicemeeterClient.Instance.Dispose();
        try { _singleInstanceMutex?.ReleaseMutex(); _singleInstanceMutex?.Dispose(); } catch (Exception ex) { AppLog.Trace("App.OnExit.Mutex", ex); }
        base.OnExit(e);
    }
}
