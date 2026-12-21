using System.Runtime.InteropServices;

namespace AudioRouteMap.Native;

internal enum ConnectorType
{
    UnknownConnector = 0,
    PhysicalInternal = 1,
    PhysicalExternal = 2,
    SoftwareIo = 3,
    SoftwareFixed = 4,
    Network = 5
}

internal enum PartType
{
    Connector = 0,
    Subunit = 1
}

[StructLayout(LayoutKind.Sequential)]
internal struct KsJackDescription
{
    public uint ChannelMapping;
    public uint Color;
    public uint ConnectionType;
    public uint GeoLocation;
    public uint GenLocation;
    public uint PortConnection;
    [MarshalAs(UnmanagedType.Bool)]
    public bool IsConnected;
}

[StructLayout(LayoutKind.Sequential)]
internal struct KsJackDescription2
{
    public uint DeviceStateInfo;
    public uint JackCapabilities;
}

[ComImport, Guid("2A07407E-6497-4A18-9787-32F79BD0D98F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDeviceTopology
{
    [PreserveSig]
    int GetConnectorCount(out uint pCount);
    [PreserveSig]
    int GetConnector(uint nIndex, out IConnector ppConnector);
    [PreserveSig]
    int GetSubunitCount(out uint pCount);
    [PreserveSig]
    int GetSubunit(uint nIndex, [MarshalAs(UnmanagedType.IUnknown)] out object ppSubunit);
    [PreserveSig]
    int GetPartById(uint nId, out IPart ppPart);
    [PreserveSig]
    int GetDeviceId([MarshalAs(UnmanagedType.LPWStr)] out string ppwstrDeviceId);
    [PreserveSig]
    int GetSignalPath(IPart pIPartFrom, IPart pIPartTo, [MarshalAs(UnmanagedType.Bool)] bool bRejectMixedPaths, out IPartsList ppParts);
}

[ComImport, Guid("9C2C4058-23F5-41DE-877A-DF3AF236A09E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IConnector
{
    [PreserveSig]
    int GetType(out ConnectorType pType);
    [PreserveSig]
    int GetDataFlow(out EDataFlow pFlow);
    [PreserveSig]
    int ConnectTo(IConnector pConnectTo);
    [PreserveSig]
    int Disconnect();
    [PreserveSig]
    int IsConnected([MarshalAs(UnmanagedType.Bool)] out bool pbConnected);
    [PreserveSig]
    int GetConnectedTo(out IConnector ppConTo);
    [PreserveSig]
    int GetConnectorIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string ppwstrConnectorId);
    [PreserveSig]
    int GetDeviceIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string ppwstrDeviceId);
}

[ComImport, Guid("AE2DE0E4-5BCA-4F2D-AA46-5D13F8FDB3A9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPart
{
    [PreserveSig]
    int GetName([MarshalAs(UnmanagedType.LPWStr)] out string ppwstrName);
    [PreserveSig]
    int GetLocalId(out uint pnId);
    [PreserveSig]
    int GetGlobalId([MarshalAs(UnmanagedType.LPWStr)] out string ppwstrGlobalId);
    [PreserveSig]
    int GetPartType(out PartType pPartType);
    [PreserveSig]
    int GetSubType(out Guid pSubType);
    [PreserveSig]
    int GetControlInterfaceCount(out uint pCount);
    [PreserveSig]
    int GetControlInterface(uint nIndex, out IControlInterface ppInterfaceDesc);
    [PreserveSig]
    int EnumPartsIncoming(out IPartsList ppParts);
    [PreserveSig]
    int EnumPartsOutgoing(out IPartsList ppParts);
    [PreserveSig]
    int GetTopologyObject(out IDeviceTopology ppTopology);
    [PreserveSig]
    int Activate(uint dwClsContext, ref Guid refiid, [MarshalAs(UnmanagedType.IUnknown)] out object ppvObject);
    [PreserveSig]
    int RegisterControlChangeCallback(ref Guid riid, IntPtr pNotify);
    [PreserveSig]
    int UnregisterControlChangeCallback(IntPtr pNotify);
}

[ComImport, Guid("6DAA848C-5EB0-45CC-AEA5-998A2CDA1FFB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPartsList
{
    [PreserveSig]
    int GetCount(out uint pCount);
    [PreserveSig]
    int GetPart(uint nIndex, out IPart ppPart);
}

[ComImport, Guid("45D37C3F-5140-444A-AE24-400789F3CBF3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IControlInterface
{
    [PreserveSig]
    int GetName([MarshalAs(UnmanagedType.LPWStr)] out string ppwstrName);
    [PreserveSig]
    int GetIID(out Guid pIID);
}

[ComImport, Guid("4509F757-2D46-4637-8E62-CE7DB944F57B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IKsJackDescription
{
    [PreserveSig]
    int GetJackCount(out uint pcJacks);
    [PreserveSig]
    int GetJackDescription(uint nJack, out KsJackDescription pDescription);
}

[ComImport, Guid("478F3A9B-E0C9-4827-9228-6F5505FFE76A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IKsJackDescription2
{
    [PreserveSig]
    int GetJackCount(out uint pcJacks);
    [PreserveSig]
    int GetJackDescription2(uint nJack, out KsJackDescription2 pDescription2);
}

[ComImport, Guid("BBF8E066-AAAA-49BE-9A4D-FD2A858EA27F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISpatialAudioClient
{
    [PreserveSig]
    int GetStaticObjectPosition(int type, out float x, out float y, out float z);
    [PreserveSig]
    int GetNativeStaticObjectTypeMask(out int mask);
    [PreserveSig]
    int GetMaxDynamicObjectCount(out uint value);
    [PreserveSig]
    int GetSupportedAudioObjectFormatEnumerator(out IntPtr enumerator);
    [PreserveSig]
    int GetMaxFrameCount(IntPtr objectFormat, out uint frameCountPerBuffer);
    [PreserveSig]
    int IsAudioObjectFormatSupported(IntPtr objectFormat);
    [PreserveSig]
    int IsSpatialAudioStreamAvailable(ref Guid streamUuid, IntPtr auxiliaryInfo);
}

[ComImport, Guid("85401FD4-6DE4-4B9D-9869-2D6753A82F3C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioAutoGainControl
{
    [PreserveSig]
    int GetEnabled([MarshalAs(UnmanagedType.Bool)] out bool pbEnabled);
    [PreserveSig]
    int SetEnabled([MarshalAs(UnmanagedType.Bool)] bool bEnable, ref Guid pguidEventContext);
}

[ComImport, Guid("7D8B1437-DD53-4350-9C1B-1EE2890BD938"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioLoudness
{
    [PreserveSig]
    int GetEnabled([MarshalAs(UnmanagedType.Bool)] out bool pbEnabled);
    [PreserveSig]
    int SetEnabled([MarshalAs(UnmanagedType.Bool)] bool bEnable, ref Guid pguidEventContext);
}

// IPerChannelDbLevel subclasses: exact vtable for hardware Tone controls
[ComImport, Guid("A2B1A1D9-4DB3-425D-A2B2-BD335CB3E2E5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioBass
{
    [PreserveSig] int GetChannelCount(out uint pcChannels);
    [PreserveSig] int GetLevelRange(uint nChannel, out float pfMinLevelDB, out float pfMaxLevelDB, out float pfStepping);
    [PreserveSig] int GetLevel(uint nChannel, out float pfLevelDB);
    [PreserveSig] int SetLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
    [PreserveSig] int SetLevelUniform(float fLevelDB, ref Guid pguidEventContext);
    [PreserveSig] int SetLevelAllChannels([MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] float[] aLevelsDB, uint cChannels, ref Guid pguidEventContext);
}

[ComImport, Guid("BB11C46F-EC28-493C-B88A-5DB88062CE98"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioMidrange
{
    [PreserveSig] int GetChannelCount(out uint pcChannels);
    [PreserveSig] int GetLevelRange(uint nChannel, out float pfMinLevelDB, out float pfMaxLevelDB, out float pfStepping);
    [PreserveSig] int GetLevel(uint nChannel, out float pfLevelDB);
    [PreserveSig] int SetLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
    [PreserveSig] int SetLevelUniform(float fLevelDB, ref Guid pguidEventContext);
    [PreserveSig] int SetLevelAllChannels([MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] float[] aLevelsDB, uint cChannels, ref Guid pguidEventContext);
}

[ComImport, Guid("0A717812-694E-4907-B74B-BAFA5CFDCA7B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioTreble
{
    [PreserveSig] int GetChannelCount(out uint pcChannels);
    [PreserveSig] int GetLevelRange(uint nChannel, out float pfMinLevelDB, out float pfMaxLevelDB, out float pfStepping);
    [PreserveSig] int GetLevel(uint nChannel, out float pfLevelDB);
    [PreserveSig] int SetLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
    [PreserveSig] int SetLevelUniform(float fLevelDB, ref Guid pguidEventContext);
    [PreserveSig] int SetLevelAllChannels([MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] float[] aLevelsDB, uint cChannels, ref Guid pguidEventContext);
}
