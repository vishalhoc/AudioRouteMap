namespace AudioRouteMap.Models;

public sealed class AudioSnapshot
{
    public DateTime TimestampUtc { get; set; }
    public string MachineName { get; set; } = "";
    public string OsVersion { get; set; } = "";
    public string UserName { get; set; } = "";
    public bool IsElevated { get; set; }
    public double CollectionDurationMs { get; set; }
    public float LiveSignalThreshold { get; set; } = 0.001f; // -60 dBFS unified silence floor

    public List<AudioServiceInfo> AudioServices { get; set; } = new();
    public List<AudioEndpointInfo> Endpoints { get; set; } = new();
    public List<AudioSessionInfo> Sessions { get; set; } = new();
    public LegacyApiSnapshot LegacyApis { get; set; } = new();
    public List<KernelDeviceInfo> KernelDevices { get; set; } = new();
    public List<ApoInfo> RegisteredApos { get; set; } = new();
    public List<VirtualRouterInfo> VirtualRouters { get; set; } = new();
    public SystemAudioConfig SystemConfig { get; set; } = new();
    public PluginSnapshotInfo Plugins { get; set; } = new();
    public AudioRoutingGraph Graph { get; set; } = new();
}

public sealed class PluginSnapshotInfo
{
    public bool Enabled { get; set; }
    public int RunningEngineCount { get; set; }
    public List<string> SearchPaths { get; set; } = new();
    public List<VstPluginInfo> DiscoveredPlugins { get; set; } = new();
    public List<AudioRouteMap.Services.PluginNodeConfig> Nodes { get; set; } = new();
    public Dictionary<string, PluginRuntimeState> RuntimeStates { get; set; } = new();
    public List<string> BusyEndpointIds { get; set; } = new();
}

public sealed class PluginRuntimeState
{
    public bool IsRunning { get; set; }
    public string Status { get; set; } = "STOPPED"; // RUNNING | STOPPED | ERROR | VST3_UNSUPPORTED | BYPASSED
    public string Error { get; set; } = "";
    public float InputPeak { get; set; }
    public float OutputPeak { get; set; }
    public int SampleRate { get; set; }
    public int BufferFrames { get; set; }
    public double LatencyMs { get; set; }
    public double CpuPct { get; set; }
    public int Xruns { get; set; }
    public bool HasEditor { get; set; }
    public bool IsEditorOpen { get; set; }
    public int NumInputs { get; set; }
    public int NumOutputs { get; set; }
    public int NumParams { get; set; }
    public string ResolvedInputName { get; set; } = "";
    public string ResolvedOutputName { get; set; } = "";
    public string EffectName { get; set; } = "";
    public string VendorName { get; set; } = "";
}

public sealed class VstPluginInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Format { get; set; } = ""; // Builtin | VST3 | VST2
    public string Path { get; set; } = "";
    public string Vendor { get; set; } = "";
    public string Version { get; set; } = "";
    public string Category { get; set; } = "";
    public long SizeKb { get; set; }
}

public sealed class SystemAudioConfig
{
    public int DuckingPreference { get; set; } = 3; // 0=Mute, 1=80%, 2=50%, 3=DoNothing
    public bool MonoMixEnabled { get; set; }
    public bool StartupEnabled { get; set; }
    public int SystemResponsiveness { get; set; } = 20;
    public MmcssTaskConfig AudioTask { get; set; } = new();
    public MmcssTaskConfig ProAudioTask { get; set; } = new();
}

public sealed class MmcssTaskConfig
{
    public string TaskName { get; set; } = "";
    public int Priority { get; set; }
    public int GpuPriority { get; set; }
    public int ClockRate { get; set; }
    public string SchedulingCategory { get; set; } = "";
    public string SfioPriority { get; set; } = "";
    public string BackgroundOnly { get; set; } = "";
}

public sealed class VirtualRouterInfo
{
    public string Name { get; set; } = "";
    public string Edition { get; set; } = "";
    public int ProcessId { get; set; }
    public string ExePath { get; set; } = "";
    public bool PostFxInsert { get; set; }
    public List<bool> InsertChannels { get; set; } = new();
    public List<RouterStripInfo> Strips { get; set; } = new();
    public List<RouterBusInfo> Buses { get; set; } = new();
}

public sealed class RouterStripInfo
{
    public int Index { get; set; }
    public string Name { get; set; } = "";
    public string Kind { get; set; } = ""; // Hardware | Virtual
    public string SourceEndpointId { get; set; } = "";
    public string SourceDeviceName { get; set; } = "";
    public string SourceDriverMode { get; set; } = "";
    public float GainDb { get; set; }
    public bool IsMuted { get; set; }
    public bool IsSolo { get; set; }
    public bool IsMono { get; set; }
    public float Comp { get; set; }
    public float Gate { get; set; }
    public float PeakLevel { get; set; }
    public float PeakL { get; set; }
    public float PeakR { get; set; }
    public List<string> RoutedBuses { get; set; } = new(); // e.g. A2, B2
}

public sealed class RouterBusInfo
{
    public int Index { get; set; }
    public string BusId { get; set; } = ""; // A1..A5, B1..B3
    public string Kind { get; set; } = "";  // Physical | Virtual
    public string DeviceName { get; set; } = "";
    public string DriverMode { get; set; } = ""; // KS | WDM | MME | ASIO | Virtual
    public string HardwareId { get; set; } = "";
    public int SampleRate { get; set; }
    public float GainDb { get; set; }
    public bool IsMuted { get; set; }
    public bool IsEqOn { get; set; }
    public bool IsMono { get; set; }
    public string BusMode { get; set; } = "normal"; // normal | Amix | Bmix
    public float PeakLevel { get; set; }
    public float PeakL { get; set; }
    public float PeakR { get; set; }
    public string TargetEndpointId { get; set; } = "";
    public string TargetKernelDeviceId { get; set; } = "";
}

public sealed class AudioServiceInfo
{
    public string Name { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Status { get; set; } = "";
    public int ProcessId { get; set; }
    public string ProcessName { get; set; } = "";
    public string BinaryPath { get; set; } = "";
    public double WorkingSetMb { get; set; }
    public int ThreadCount { get; set; }
    public string StartType { get; set; } = "";
    public List<string> LoadedAudioDlls { get; set; } = new();
}

public sealed class AudioEndpointInfo
{
    public string Id { get; set; } = "";
    public string ShortGuid { get; set; } = "";
    public string DataFlow { get; set; } = ""; // Render | Capture
    public string State { get; set; } = "";    // Active | Disabled | NotPresent | Unplugged
    public string FriendlyName { get; set; } = "";
    public string DeviceDesc { get; set; } = "";
    public string InterfaceName { get; set; } = "";
    public string EnumeratorName { get; set; } = "";
    public string PnpInstanceId { get; set; } = "";
    public string ContainerId { get; set; } = "";

    public bool IsDefaultConsole { get; set; }
    public bool IsDefaultMultimedia { get; set; }
    public bool IsDefaultCommunications { get; set; }

    public string FormFactor { get; set; } = "";
    public string JackSubType { get; set; } = "";
    public string JackSubTypeName { get; set; } = "";
    public uint PhysicalSpeakersMask { get; set; }
    public string PhysicalSpeakersText { get; set; } = "";

    public bool? SupportsEventDriven { get; set; }
    public bool? DisableSysFx { get; set; }
    public bool? MicAgcEnabled { get; set; }
    public bool? MicLoudnessEnabled { get; set; }
    public bool ListenEnabled { get; set; }
    public string ListenTargetEndpointId { get; set; } = "";
    public bool ListenOnBattery { get; set; } = true;
    public bool HasStandardApos { get; set; }
    public bool HasCompositeApos { get; set; }
    public bool HasOffloadApos { get; set; }
    public bool HasVoiceClarityApo { get; set; }
    public List<string> SignalProcessingModes { get; set; } = new();
    public string AudiodgBypassStatus { get; set; } = "";
    public bool AllowExclusiveMode { get; set; } = true;
    public bool ExclusiveModePriority { get; set; } = true;
    public bool IsExclusiveInUse { get; set; }
    public string ExclusiveInUseBy { get; set; } = "";
    public string DirectSoundGuid { get; set; } = "";
    public bool? IsSpatialAudioAvailable { get; set; }

    public WaveFormatInfo? MixFormat { get; set; }
    public WaveFormatInfo? DeviceFormat { get; set; }
    public WaveFormatInfo? OemFormat { get; set; }
    public bool FormatResamplingActive { get; set; }

    public EndpointLatencyInfo? Latency { get; set; }
    public EndpointVolumeInfo? Volume { get; set; }
    public PeakMeterInfo? PeakMeter { get; set; }

    public EndpointApoPipeline ApoPipeline { get; set; } = new();
    public TopologyPathInfo Topology { get; set; } = new();
    public List<EndpointToneControl> ToneControls { get; set; } = new();
    public Dictionary<string, string> Properties { get; set; } = new();
    public List<SupportedAudioFormat> SupportedFormats { get; set; } = new();
    public List<RegistryKeyDump> RegistryKeys { get; set; } = new();
    public DriverConfigInfo? DriverConfig { get; set; }
}

public sealed class DriverConfigInfo
{
    public string ProviderType { get; set; } = ""; // VB-Audio | Standard
    public string DriverName { get; set; } = "";
    public string DriverVersion { get; set; } = "";
    public string DriverBinary { get; set; } = "";
    public string RegistrySubKey { get; set; } = ""; // e.g. SOFTWARE\VB-Audio\MultiCable
    public string ValuePrefix { get; set; } = "";    // e.g. VBVoicemeeterVAIO
    public bool SupportsEdit { get; set; }
    public List<DriverConfigSetting> Settings { get; set; } = new();
    public string StatsNote { get; set; } = "";
}

public sealed class DriverConfigSetting
{
    public string Name { get; set; } = "";         // Registry value name
    public string Label { get; set; } = "";        // Friendly label
    public string Kind { get; set; } = "number";   // number | select | bool
    public string Unit { get; set; } = "";         // smp | Hz | ""
    public long Value { get; set; }
    public long Min { get; set; }
    public long Max { get; set; }
    public List<long> Options { get; set; } = new();
}

public sealed class SupportedAudioFormat
{
    public uint SampleRate { get; set; }
    public ushort BitsPerSample { get; set; }
    public ushort Channels { get; set; }
    public bool IsFloat { get; set; }
    public string Label { get; set; } = "";
}

public sealed class RegistryKeyDump
{
    public string Path { get; set; } = "";
    public List<RegistryValueEntry> Values { get; set; } = new();
}

public sealed class RegistryValueEntry
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public string Data { get; set; } = "";
}

public sealed class WaveFormatInfo
{
    public ushort FormatTag { get; set; }
    public string FormatTagName { get; set; } = "";
    public ushort Channels { get; set; }
    public uint SampleRate { get; set; }
    public uint AvgBytesPerSec { get; set; }
    public ushort BlockAlign { get; set; }
    public ushort BitsPerSample { get; set; }
    public ushort ValidBitsPerSample { get; set; }
    public uint ChannelMask { get; set; }
    public string ChannelMaskText { get; set; } = "";
    public string SubFormatGuid { get; set; } = "";
    public string SubFormatName { get; set; } = "";
    public string Summary => $"{SampleRate} Hz · {BitsPerSample}-bit{(ValidBitsPerSample > 0 && ValidBitsPerSample != BitsPerSample ? $" ({ValidBitsPerSample} valid)" : "")} · {Channels}ch {SubFormatName}";
}

public sealed class EndpointLatencyInfo
{
    public double DefaultDevicePeriodMs { get; set; }
    public double MinDevicePeriodMs { get; set; }
    public uint CurrentEnginePeriodFrames { get; set; }
    public double CurrentEnginePeriodMs { get; set; }
    public uint DefaultEnginePeriodFrames { get; set; }
    public double DefaultEnginePeriodMs { get; set; }
    public uint MinEnginePeriodFrames { get; set; }
    public double MinEnginePeriodMs { get; set; }
    public uint MaxEnginePeriodFrames { get; set; }
    public double MaxEnginePeriodMs { get; set; }
    public uint FundamentalPeriodFrames { get; set; }
    public double? StreamLatencyMs { get; set; }
    public double PolicyDefaultPeriodMs { get; set; }
    public double PolicyMinPeriodMs { get; set; }
    public bool HasAudioClient3 { get; set; }
}

public sealed class EndpointVolumeInfo
{
    public float MasterScalar { get; set; }
    public float MasterDb { get; set; }
    public float MinDb { get; set; }
    public float MaxDb { get; set; }
    public float IncrementDb { get; set; }
    public uint StepCurrent { get; set; }
    public uint StepCount { get; set; }
    public bool IsMuted { get; set; }
    public uint HardwareSupportMask { get; set; }
    public string HardwareSupportText { get; set; } = "";
    public List<float> ChannelVolumesDb { get; set; } = new();
    public List<float> ChannelVolumesScalar { get; set; } = new();
}

public sealed class PeakMeterInfo
{
    public float MasterPeak { get; set; }
    public int ChannelCount { get; set; }
    public List<float> ChannelPeaks { get; set; } = new();
}

public sealed class EndpointApoPipeline
{
    public bool? BypassedByDisableSysFx { get; set; }
    public string UiClsid { get; set; } = "";
    public string UiDllPath { get; set; } = "";
    public List<ApoStageEntry> Stages { get; set; } = new();
    public List<string> ProcessingModes { get; set; } = new();
}

public sealed class ApoStageEntry
{
    public string Stage { get; set; } = ""; // SFX | MFX | EFX | LFX | GFX | Offload SFX | Offload MFX | Keyword SFX/MFX/EFX
    public int Order { get; set; }
    public ApoInfo Apo { get; set; } = new();
}

public sealed class ApoInfo
{
    public string Clsid { get; set; } = "";
    public string FriendlyName { get; set; } = "";
    public string ClsidName { get; set; } = "";
    public string Copyright { get; set; } = "";
    public string Version { get; set; } = "";
    public string DllPath { get; set; } = "";
    public string FileVersion { get; set; } = "";
    public string CompanyName { get; set; } = "";
    public uint Flags { get; set; }
    public string FlagsText { get; set; } = "";
    public uint MinInputConnections { get; set; }
    public uint MaxInputConnections { get; set; }
    public uint MinOutputConnections { get; set; }
    public uint MaxOutputConnections { get; set; }
    public uint MaxInstances { get; set; }
    public List<RegistryKeyDump> RegistryKeys { get; set; } = new();
}

public sealed class TopologyPathInfo
{
    public string ConnectedDeviceId { get; set; } = "";
    public string ConnectedConnectorId { get; set; } = "";
    public string EndpointConnectorType { get; set; } = "";
    public string EndpointConnectorDataFlow { get; set; } = "";
    public string HardwareDeviceId { get; set; } = "";
    public string HardwareTopologyId { get; set; } = "";
    public List<TopologyNodeInfo> Nodes { get; set; } = new();
    public List<TopologyEdgeInfo> Edges { get; set; } = new();
    public List<JackInfo> Jacks { get; set; } = new();
    public string KsNodeSummary { get; set; } = "";
    public bool IsTruncated { get; set; }
}

public sealed class TopologyNodeInfo
{
    public string GlobalId { get; set; } = "";
    public uint LocalId { get; set; }
    public string Name { get; set; } = "";
    public string PartType { get; set; } = ""; // Connector | Subunit
    public string SubTypeGuid { get; set; } = "";
    public string SubTypeName { get; set; } = "";
    public string ConnectorType { get; set; } = "";
    public string DataFlow { get; set; } = "";
    public bool? IsConnected { get; set; }
    public string ConnectedToDeviceId { get; set; } = "";
    public string ConnectedToGlobalId { get; set; } = "";
    public List<string> ControlInterfaces { get; set; } = new();
    public string TopologyDeviceId { get; set; } = "";
    public float? HardwareVolumeDb { get; set; }
    public float? HardwareVolumeMinDb { get; set; }
    public float? HardwareVolumeMaxDb { get; set; }
    public float? HardwareVolumeStepDb { get; set; }
    public uint HardwareVolumeChannelCount { get; set; }
    public List<float> HardwareChannelVolumesDb { get; set; } = new();
    public bool? HardwareMuted { get; set; }
    public bool? HardwareAgcEnabled { get; set; }
    public bool? HardwareLoudnessEnabled { get; set; }
    public List<EndpointToneControl> ToneControls { get; set; } = new();
}

public sealed class EndpointToneControl
{
    public string Band { get; set; } = ""; // Bass | Midrange | Treble
    public float LevelDb { get; set; }
    public float MinDb { get; set; }
    public float MaxDb { get; set; }
    public float StepDb { get; set; }
    public uint ChannelCount { get; set; }
}

public sealed class TopologyEdgeInfo
{
    public string FromGlobalId { get; set; } = "";
    public string ToGlobalId { get; set; } = "";
}

public sealed class JackInfo
{
    public uint ChannelMapping { get; set; }
    public uint ColorRaw { get; set; }
    public string ColorHex { get; set; } = "";
    public string ConnectionType { get; set; } = "";
    public string GeoLocation { get; set; } = "";
    public string GenLocation { get; set; } = "";
    public string PortConnection { get; set; } = "";
    public bool IsConnected { get; set; }
    public uint? JackCapabilities { get; set; }
    public string JackCapabilitiesText { get; set; } = "";
    public string PartName { get; set; } = "";
}

public sealed class AudioSessionInfo
{
    public string Key { get; set; } = "";
    public string EndpointId { get; set; } = "";
    public string EndpointName { get; set; } = "";
    public string DataFlow { get; set; } = "";
    public int ProcessId { get; set; }
    public string ProcessName { get; set; } = "";
    public string FriendlyAppName { get; set; } = "";
    public string WindowTitle { get; set; } = "";
    public string ExePath { get; set; } = "";
    public string IconDataUrl { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string SessionIdentifier { get; set; } = "";
    public string SessionInstanceIdentifier { get; set; } = "";
    public string State { get; set; } = ""; // Active | Inactive | Expired
    public bool IsSystemSounds { get; set; }
    public float VolumeScalar { get; set; }
    public bool IsMuted { get; set; }
    public List<float> ChannelVolumes { get; set; } = new();
    public float PeakLevel { get; set; }
    public List<float> ChannelPeaks { get; set; } = new();
    public bool HasSessionMeter { get; set; }
    public string ActiveApi { get; set; } = "WASAPI";
    public string PersistedOutputEndpointId { get; set; } = "";
    public string PersistedInputEndpointId { get; set; } = "";
    public bool RoutePendingRestart { get; set; }
    public List<string> DetectedAudioApis { get; set; } = new();
    public List<string> LoadedLegacyDlls { get; set; } = new();
    public List<string> LoadedAudioModules { get; set; } = new();
}

public sealed class LegacyApiSnapshot
{
    public List<MmeWaveDeviceInfo> WaveOutDevices { get; set; } = new();
    public List<MmeWaveDeviceInfo> WaveInDevices { get; set; } = new();
    public List<MmeMidiDeviceInfo> MidiOutDevices { get; set; } = new();
    public List<MmeMidiDeviceInfo> MidiInDevices { get; set; } = new();
    public List<MmeMixerDeviceInfo> MixerDevices { get; set; } = new();
    public List<DirectSoundDeviceInfo> DirectSoundRender { get; set; } = new();
    public List<DirectSoundDeviceInfo> DirectSoundCapture { get; set; } = new();
    public List<AsioDriverInfo> AsioDrivers { get; set; } = new();
}

public sealed class MmeWaveDeviceInfo
{
    public int DeviceId { get; set; }
    public string Direction { get; set; } = ""; // WaveOut | WaveIn
    public string Name { get; set; } = "";
    public ushort ManufacturerId { get; set; }
    public ushort ProductId { get; set; }
    public string DriverVersion { get; set; } = "";
    public ushort Channels { get; set; }
    public uint FormatsMask { get; set; }
    public string FormatsSummary { get; set; } = "";
    public uint SupportMask { get; set; }
    public string SupportSummary { get; set; } = "";
    public string MappedEndpointId { get; set; } = "";
}

public sealed class MmeMidiDeviceInfo
{
    public int DeviceId { get; set; }
    public string Direction { get; set; } = ""; // MidiOut | MidiIn
    public string Name { get; set; } = "";
    public ushort ManufacturerId { get; set; }
    public ushort ProductId { get; set; }
    public string DriverVersion { get; set; } = "";
    public string Technology { get; set; } = "";
    public ushort Voices { get; set; }
    public ushort Notes { get; set; }
    public ushort ChannelMask { get; set; }
    public uint SupportMask { get; set; }
    public string MappedPnpId { get; set; } = "";
}

public sealed class MmeMixerDeviceInfo
{
    public int DeviceId { get; set; }
    public string Name { get; set; } = "";
    public ushort ManufacturerId { get; set; }
    public ushort ProductId { get; set; }
    public string DriverVersion { get; set; } = "";
    public uint Destinations { get; set; }
    public string MappedEndpointId { get; set; } = "";
}

public sealed class DirectSoundDeviceInfo
{
    public string Direction { get; set; } = ""; // Render | Capture
    public string Guid { get; set; } = "";
    public string Description { get; set; } = "";
    public string Module { get; set; } = "";
    public string MappedEndpointId { get; set; } = "";
}

public sealed class AsioDriverInfo
{
    public string Name { get; set; } = "";
    public string Clsid { get; set; } = "";
    public string Description { get; set; } = "";
    public string DllPath { get; set; } = "";
    public string FileVersion { get; set; } = "";
    public string CompanyName { get; set; } = "";
    public string Bitness { get; set; } = ""; // x64 | x86 | x64+x86
    public bool DriverExists { get; set; }
    public int InputChannels { get; set; }
    public int OutputChannels { get; set; }
    public double SampleRate { get; set; }
    public int BufferSize { get; set; }
    public int MinBuffer { get; set; }
    public int MaxBuffer { get; set; }
    public int InputLatencyFrames { get; set; }
    public int OutputLatencyFrames { get; set; }
    public string SampleTypeName { get; set; } = "";
    public string ProbeError { get; set; } = "";
    public string MappedEndpointId { get; set; } = "";
    public string MappedCaptureEndpointId { get; set; } = "";
    public List<string> InputChannelNames { get; set; } = new();
    public List<string> OutputChannelNames { get; set; } = new();
    public List<string> RelatedEndpointIds { get; set; } = new();
    public List<string> RelatedKernelDeviceIds { get; set; } = new();
}

public sealed class KernelDeviceInfo
{
    public string InstanceId { get; set; } = "";
    public string FriendlyName { get; set; } = "";
    public string DeviceDesc { get; set; } = "";
    public string Class { get; set; } = "";
    public string ClassGuid { get; set; } = "";
    public string Status { get; set; } = "";
    public uint ProblemCode { get; set; }
    public string Manufacturer { get; set; } = "";
    public string ServiceName { get; set; } = "";
    public string DriverBinaryPath { get; set; } = "";
    public bool DriverBinaryExists { get; set; }
    public string DriverBinaryVersion { get; set; } = "";
    public string DriverProvider { get; set; } = "";
    public string DriverVersion { get; set; } = "";
    public string DriverDate { get; set; } = "";
    public string InfPath { get; set; } = "";
    public string MatchingDeviceId { get; set; } = "";
    public string LocationInfo { get; set; } = "";
    public string PhysicalDeviceObjectName { get; set; } = "";
    public string ContainerId { get; set; } = "";
    public string BusType { get; set; } = "";
    public bool IsVirtual { get; set; }
    public bool IsPresent { get; set; }
    public List<string> HardwareIds { get; set; } = new();
    public BluetoothDeviceDetail? Bluetooth { get; set; }
    public List<ParentBusNode> ParentChain { get; set; } = new();
    public List<string> ConnectedEndpointIds { get; set; } = new();
    public List<RegistryKeyDump> RegistryKeys { get; set; } = new();
    public DriverConfigInfo? DriverConfig { get; set; }
    public string DriverClassSubKey { get; set; } = "";
    public int? PowerIdleConservationSec { get; set; }
    public int? PowerIdlePerformanceSec { get; set; }
    public int? PowerIdleState { get; set; }
}

public sealed class BluetoothDeviceDetail
{
    public string MacAddress { get; set; } = "";
    public string ProfileUuid { get; set; } = "";
    public string ProfileName { get; set; } = ""; // A2DP Sink | Hands-Free HFP | Headset HSP | AVRCP
    public string TransportType { get; set; } = "";
    public bool? IsConnected { get; set; }
    public int? BatteryPercent { get; set; }
}

public sealed class ParentBusNode
{
    public string InstanceId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Class { get; set; } = "";
    public string Service { get; set; } = "";
    public string Bus { get; set; } = "";
}

public sealed class AudioRoutingGraph
{
    public List<GraphNode> Nodes { get; set; } = new();
    public List<GraphEdge> Edges { get; set; } = new();
}

public sealed class GraphNode
{
    public string Id { get; set; } = "";
    public int Layer { get; set; }        // 0=Apps, 1=APIs, 2=WASAPI Engine, 3=APOs, 4=KS Topology, 5=Kernel Drivers, 6=Hardware/Jack/BT/Bus
    public string LayerName { get; set; } = "";
    public string Category { get; set; } = ""; // App | MME | DirectSound | ASIO | MIDI | EndpointRender | EndpointCapture | APO | KSTopology | Driver | Hardware
    public string Flow { get; set; } = "";     // Render | Capture | Bidirectional
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public string Badge { get; set; } = "";
    public string State { get; set; } = "";    // Active | Inactive | Disabled | Unplugged | NotPresent | Virtual
    public bool IsActiveSignal { get; set; }
    public bool HasLiveAudio { get; set; }
    public float PeakLevel { get; set; }
    public string RefType { get; set; } = "";  // Endpoint | Session | Apo | KernelDevice | WaveOut | WaveIn | DirectSound | Asio | Midi | Jack | Bus
    public string RefId { get; set; } = "";
    public string HealthLevel { get; set; } = ""; // "" | "warn" | "error"
    public List<string> HealthIssues { get; set; } = new();
    public Dictionary<string, string> Metrics { get; set; } = new();
}

public sealed class GraphEdge
{
    public string Id { get; set; } = "";
    public string FromId { get; set; } = "";
    public string ToId { get; set; } = "";
    public string Flow { get; set; } = ""; // Render | Capture | Bidirectional | Control
    public string Label { get; set; } = "";
    public bool IsActiveSignal { get; set; }
    public bool HasLiveAudio { get; set; }
    public string Kind { get; set; } = ""; // SessionToApi | ApiToEndpoint | EndpointToApo | ApoToTopology | EndpointToTopology | TopologyToDriver | DriverToHardware | VirtualBridge
    public string HealthLevel { get; set; } = ""; // "" | "warn" | "error"
    public List<string> HealthIssues { get; set; } = new();
}
