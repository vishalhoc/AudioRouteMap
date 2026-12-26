using System.Diagnostics;
using System.Security.Principal;
using AudioRouteMap.Models;
using AudioRouteMap.Native;

namespace AudioRouteMap.Services;

internal sealed class AudioSnapshotCoordinator
{
    private readonly ApoRegistryCollector _apoCollector = new();
    private readonly CoreAudioCollector _coreAudioCollector;
    private readonly KernelDeviceCollector _kernelCollector = new();
    private readonly LegacyApiCollector _legacyCollector = new();
    private readonly AudioServiceCollector _serviceCollector = new();
    private readonly VirtualRouterCollector _virtualRouterCollector = new();
    private readonly AudioGraphBuilder _graphBuilder = new();

    private readonly object _sync = new();
    private AudioSnapshot? _lastFullSnapshot;

    public AudioSnapshotCoordinator()
    {
        _coreAudioCollector = new CoreAudioCollector(_apoCollector);
    }

    public void ClearCaches()
    {
        lock (_sync)
        {
            _apoCollector.ClearCache();
            _coreAudioCollector.ClearStaticCache();
            AsioChannelProbe.ClearCache();
        }
    }

    public void ReleaseMemory()
    {
        lock (_sync)
        {
            _lastFullSnapshot = null;
            _apoCollector.ClearCache();
            _coreAudioCollector.ClearStaticCache();
        }
    }

    /// <summary>
    /// Ultra-lightweight snapshot for the System Tray Quick Mixer:
    /// skips graph building, registry dumps, APO scans, legacy APIs, kernel devices, and DLL module inspection.
    /// When includeDeviceDetails is true (Devices tab active), also includes cached MixFormat/SupportedFormats/Latency and Disabled endpoints.
    /// </summary>
    public AudioSnapshot CollectTraySnapshot(bool includeDeviceDetails = false)
    {
        lock (_sync)
        {
            var (endpoints, sessions) = _coreAudioCollector.CollectTrayLightweight(includeDeviceDetails);
            var systemConfig = SystemAudioConfigService.Collect();
            return new AudioSnapshot
            {
                TimestampUtc = DateTime.UtcNow,
                Endpoints = endpoints,
                Sessions = sessions,
                SystemConfig = systemConfig
            };
        }
    }

    public AudioSnapshot CollectFullSnapshot(bool clearCaches = false)
    {
        lock (_sync)
        {
            if (clearCaches)
            {
                _apoCollector.ClearCache();
                _coreAudioCollector.ClearStaticCache();
            }

            var sw = Stopwatch.StartNew();

            var (endpoints, sessions) = _coreAudioCollector.Collect();

            var extraHardwareIds = endpoints
                .Select(e => e.Topology.HardwareDeviceId)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            // Parallelize independent CPU/Registry/IPC/File collectors across cores
            var kernelTask = Task.Run(() =>
            {
                var kds = _kernelCollector.CollectAudioKernelDevices(extraHardwareIds);
                BluetoothTelemetryService.PopulateAll(kds);
                DriverConfigService.PopulateAll(endpoints, kds);
                return kds;
            });
            var servicesTask = Task.Run(() => _serviceCollector.CollectAudioServices());
            var aposTask = Task.Run(() => _apoCollector.CollectAllRegisteredApos());
            var sysCfgTask = Task.Run(() => SystemAudioConfigService.Collect());
            var pluginsTask = Task.Run(() => VstPluginService.BuildSnapshot(forceScan: false));

            Task.WaitAll(kernelTask, servicesTask, aposTask, sysCfgTask, pluginsTask);

            var kernelDevices = kernelTask.Result;
            var services = servicesTask.Result;
            var registeredApos = aposTask.Result;
            var systemConfig = sysCfgTask.Result;
            var plugins = pluginsTask.Result;

            // Legacy APIs & Virtual Routers need kernelDevices
            var legacyTask = Task.Run(() => _legacyCollector.Collect(endpoints, kernelDevices));
            var routersTask = Task.Run(() => _virtualRouterCollector.Collect(endpoints, kernelDevices));
            Task.WaitAll(legacyTask, routersTask);

            var legacyApis = legacyTask.Result;
            var virtualRouters = routersTask.Result;
            ApplyRouterExclusiveFlags(endpoints, virtualRouters);

            bool isElevated = false;
            try
            {
                using var id = WindowsIdentity.GetCurrent();
                isElevated = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch (Exception ex) { AppLog.Trace("AudioSnapshotCoordinator#1", ex); }

            var snapshot = new AudioSnapshot
            {
                TimestampUtc = DateTime.UtcNow,
                MachineName = Environment.MachineName,
                OsVersion = Environment.OSVersion.VersionString,
                UserName = Environment.UserName,
                IsElevated = isElevated,
                AudioServices = services,
                Endpoints = endpoints,
                Sessions = sessions,
                LegacyApis = legacyApis,
                KernelDevices = kernelDevices,
                RegisteredApos = registeredApos,
                VirtualRouters = virtualRouters,
                SystemConfig = systemConfig,
                Plugins = plugins
            };

            snapshot.Graph = _graphBuilder.Build(snapshot);
            sw.Stop();
            snapshot.CollectionDurationMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1);

            _lastFullSnapshot = snapshot;
            VstAudioEngine.Instance.UpdateSnapshot(snapshot);
            return snapshot;
        }
    }

    public AudioSnapshot CollectFastSnapshot()
    {
        lock (_sync)
        {
            if (_lastFullSnapshot == null)
                return CollectFullSnapshot();

            var sw = Stopwatch.StartNew();
            var fastTask = Task.Run(() => _coreAudioCollector.CollectFastUpdate(_lastFullSnapshot.Endpoints));
            var routerTask = Task.Run(() => _virtualRouterCollector.Collect(_lastFullSnapshot.Endpoints, _lastFullSnapshot.KernelDevices));
            var plugTask = Task.Run(() => VstPluginService.BuildSnapshot(forceScan: false));
            Task.WaitAll(fastTask, routerTask, plugTask);

            var (topologyChanged, sessions) = fastTask.Result;
            if (topologyChanged)
                return CollectFullSnapshot();

            var routers = routerTask.Result;
            ApplyRouterExclusiveFlags(_lastFullSnapshot.Endpoints, routers);

            var next = new AudioSnapshot
            {
                TimestampUtc = DateTime.UtcNow,
                MachineName = _lastFullSnapshot.MachineName,
                OsVersion = _lastFullSnapshot.OsVersion,
                UserName = _lastFullSnapshot.UserName,
                IsElevated = _lastFullSnapshot.IsElevated,
                AudioServices = _lastFullSnapshot.AudioServices,
                Endpoints = _lastFullSnapshot.Endpoints,
                Sessions = sessions,
                LegacyApis = _lastFullSnapshot.LegacyApis,
                KernelDevices = _lastFullSnapshot.KernelDevices,
                RegisteredApos = _lastFullSnapshot.RegisteredApos,
                VirtualRouters = routers,
                SystemConfig = _lastFullSnapshot.SystemConfig,
                Plugins = plugTask.Result
            };
            next.Graph = _graphBuilder.Build(next);
            sw.Stop();
            next.CollectionDurationMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1);
            _lastFullSnapshot = next;
            VstAudioEngine.Instance.UpdateSnapshot(next);
            return next;
        }
    }

    private static void ApplyRouterExclusiveFlags(List<AudioEndpointInfo> endpoints, List<VirtualRouterInfo> routers)
    {
        var epById = endpoints.ToDictionary(e => e.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var router in routers)
        {
            foreach (var bus in router.Buses)
            {
                if (bus.Kind != "Physical" || string.IsNullOrWhiteSpace(bus.TargetEndpointId) || string.IsNullOrWhiteSpace(bus.DeviceName)) continue;
                bool isExclusiveMode = bus.SampleRate > 0 && (
                    bus.DriverMode.Equals("KS", StringComparison.OrdinalIgnoreCase) ||
                    bus.DriverMode.Equals("WDM", StringComparison.OrdinalIgnoreCase) ||
                    bus.DriverMode.Equals("ASIO", StringComparison.OrdinalIgnoreCase));
                if (isExclusiveMode && epById.TryGetValue(bus.TargetEndpointId, out var ep))
                {
                    string tag = $"{router.Edition} Bus {bus.BusId} ({bus.DriverMode})";
                    ep.IsExclusiveInUse = true;
                    ep.ExclusiveInUseBy = string.IsNullOrEmpty(ep.ExclusiveInUseBy) ? tag : (ep.ExclusiveInUseBy.Contains(tag) ? ep.ExclusiveInUseBy : $"{ep.ExclusiveInUseBy}, {tag}");
                }
            }
            foreach (var st in router.Strips)
            {
                if (st.Kind != "Hardware" || string.IsNullOrWhiteSpace(st.SourceEndpointId) || string.IsNullOrWhiteSpace(st.SourceDeviceName)) continue;
                bool isExclusiveMode = st.RoutedBuses.Count > 0 && (
                    st.SourceDriverMode.Equals("KS", StringComparison.OrdinalIgnoreCase) ||
                    st.SourceDriverMode.Equals("WDM", StringComparison.OrdinalIgnoreCase) ||
                    st.SourceDriverMode.Equals("ASIO", StringComparison.OrdinalIgnoreCase));
                if (isExclusiveMode && epById.TryGetValue(st.SourceEndpointId, out var ep))
                {
                    string tag = $"{router.Edition} {st.Name} ({st.SourceDriverMode})";
                    ep.IsExclusiveInUse = true;
                    ep.ExclusiveInUseBy = string.IsNullOrEmpty(ep.ExclusiveInUseBy) ? tag : (ep.ExclusiveInUseBy.Contains(tag) ? ep.ExclusiveInUseBy : $"{ep.ExclusiveInUseBy}, {tag}");
                }
            }
        }
    }
}
