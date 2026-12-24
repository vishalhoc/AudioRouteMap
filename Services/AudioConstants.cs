using AudioRouteMap.Native;

namespace AudioRouteMap.Services;

internal static class AudioConstants
{
    public static readonly Guid IID_IAudioClient = new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
    public static readonly Guid IID_IAudioClient3 = new("7ED4EE07-8E67-4CD4-8C1A-2B7A5987AD42");
    public static readonly Guid IID_IAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    public static readonly Guid IID_IAudioMeterInformation = new("C02216F6-8C67-4B5B-9D00-D008E73E0064");
    public static readonly Guid IID_IAudioSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
    public static readonly Guid IID_IDeviceTopology = new("2A07407E-6497-4A18-9787-32F79BD0D98F");
    public static readonly Guid IID_IKsJackDescription = new("4509F757-2D46-4637-8E62-CE7DB944F57B");
    public static readonly Guid IID_IKsJackDescription2 = new("478F3A9B-E0C9-4827-9228-6F5505FFE76A");
    public static readonly Guid IID_ISpatialAudioClient = new("BBF8E066-AAAA-49BE-9A4D-FD2A858EA27F");
    public static readonly Guid IID_IAudioBass = new("A2B1A1D9-4DB3-425D-A2B2-BD335CB3E2E5");
    public static readonly Guid IID_IAudioMidrange = new("BB11C46F-EC28-493C-B88A-5DB88062CE98");
    public static readonly Guid IID_IAudioTreble = new("0A717812-694E-4907-B74B-BAFA5CFDCA7B");

    public static readonly PropertyKey PKEY_Device_FriendlyName = new(new("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);
    public static readonly PropertyKey PKEY_Device_DeviceDesc = new(new("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 2);
    public static readonly PropertyKey PKEY_DeviceInterface_FriendlyName = new(new("026E516E-B814-414B-83CD-856D6FEF4822"), 2);
    public static readonly PropertyKey PKEY_Device_EnumeratorName = new(new("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 24);
    public static readonly PropertyKey PKEY_Device_InstanceId = new(new("78C34FC8-104A-4ACA-9EA4-524D52996E57"), 256);
    public static readonly PropertyKey PKEY_Device_ContainerId = new(new("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C"), 2);

    public static readonly PropertyKey PKEY_AudioEndpoint_FormFactor = new(new("1DA5D803-D492-4EDD-8C23-E0C0FFEE7F0E"), 0);
    public static readonly PropertyKey PKEY_AudioEndpoint_ControlPanelPageProvider = new(new("1DA5D803-D492-4EDD-8C23-E0C0FFEE7F0E"), 1);
    public static readonly PropertyKey PKEY_AudioEndpoint_Association = new(new("1DA5D803-D492-4EDD-8C23-E0C0FFEE7F0E"), 2);
    public static readonly PropertyKey PKEY_AudioEndpoint_PhysicalSpeakers = new(new("1DA5D803-D492-4EDD-8C23-E0C0FFEE7F0E"), 3);
    public static readonly PropertyKey PKEY_AudioEndpoint_GUID = new(new("1DA5D803-D492-4EDD-8C23-E0C0FFEE7F0E"), 4);
    public static readonly PropertyKey PKEY_AudioEndpoint_Disable_SysFx = new(new("1DA5D803-D492-4EDD-8C23-E0C0FFEE7F0E"), 5);
    public static readonly PropertyKey PKEY_AudioEndpoint_FullRangeSpeakers = new(new("1DA5D803-D492-4EDD-8C23-E0C0FFEE7F0E"), 6);
    public static readonly PropertyKey PKEY_AudioEndpoint_Supports_EventDriven_Mode = new(new("1DA5D803-D492-4EDD-8C23-E0C0FFEE7F0E"), 7);
    public static readonly PropertyKey PKEY_AudioEndpoint_JackSubType = new(new("1DA5D803-D492-4EDD-8C23-E0C0FFEE7F0E"), 8);
    public static readonly PropertyKey PKEY_AudioEngine_DeviceFormat = new(new("F19F064D-082C-4E27-BC73-6882A1BB8E4C"), 0);
    public static readonly PropertyKey PKEY_AudioEngine_OEMFormat = new(new("E4870E26-3CC5-4CD2-BA46-CA0A9A70ED04"), 3);
    public static readonly PropertyKey PKEY_AudioEndpoint_AllowExclusiveMode = new(new("B3F8FA53-0004-438E-9003-51A46E139BFC"), 3);
    public static readonly PropertyKey PKEY_AudioEndpoint_ExclusiveModePriority = new(new("B3F8FA53-0004-438E-9003-51A46E139BFC"), 4);
    public static readonly PropertyKey PKEY_AudioEndpoint_ListenTarget = new(new("24DBB0FC-9311-4B3D-9CF0-18FF155639D4"), 0);
    public static readonly PropertyKey PKEY_AudioEndpoint_ListenEnabled = new(new("24DBB0FC-9311-4B3D-9CF0-18FF155639D4"), 1);
    public static readonly PropertyKey PKEY_AudioEndpoint_ListenOnBattery = new(new("24DBB0FC-9311-4B3D-9CF0-18FF155639D4"), 2);

    public static string DecodeFormFactor(uint value) => value switch
    {
        0 => "RemoteNetworkDevice",
        1 => "Speakers",
        2 => "LineLevel",
        3 => "Headphones",
        4 => "Microphone",
        5 => "Headset",
        6 => "Handset",
        7 => "UnknownDigitalPassthrough",
        8 => "SPDIF",
        9 => "DigitalAudioDisplayDevice (HDMI/DP)",
        10 => "UnknownFormFactor",
        _ => $"FormFactor({value})"
    };

    public static string DecodeSubFormat(Guid g)
    {
        string s = g.ToString("D").ToUpperInvariant();
        return s switch
        {
            "00000001-0000-0010-8000-00AA00389B71" => "PCM",
            "00000003-0000-0010-8000-00AA00389B71" => "IEEE_FLOAT",
            "00000009-0000-0010-8000-00AA00389B71" => "DRM",
            "00000006-0000-0010-8000-00AA00389B71" => "ALAW",
            "00000007-0000-0010-8000-00AA00389B71" => "MULAW",
            "00000092-0000-0010-8000-00AA00389B71" => "DOLBY_AC3_SPDIF",
            "00000164-0000-0010-8000-00AA00389B71" => "WMAUDIO2",
            "00000165-0000-0010-8000-00AA00389B71" => "WMAUDIO3",
            _ => s
        };
    }

    public static string DecodeChannelMask(uint mask)
    {
        if (mask == 0) return "None";
        var names = new List<string>();
        (uint bit, string name)[] map =
        [
            (0x1, "FL"), (0x2, "FR"), (0x4, "FC"), (0x8, "LFE"),
            (0x10, "BL"), (0x20, "BR"), (0x40, "FLC"), (0x80, "FRC"),
            (0x100, "BC"), (0x200, "SL"), (0x400, "SR"), (0x800, "TC"),
            (0x1000, "TFL"), (0x2000, "TFC"), (0x4000, "TFR"),
            (0x8000, "TBL"), (0x10000, "TBC"), (0x20000, "TBR")
        ];
        foreach (var (bit, name) in map)
        {
            if ((mask & bit) != 0) names.Add(name);
        }
        return names.Count > 0 ? string.Join("+", names) : $"0x{mask:X}";
    }

    public static string DecodeKsNodeType(Guid g)
    {
        string s = g.ToString("D").ToUpperInvariant();
        return s switch
        {
            "DFF21AE1-F70F-11D0-B917-00A0C9223196" => "InputUndefined",
            "DFF21BE1-F70F-11D0-B917-00A0C9223196" => "Microphone",
            "DFF21BE2-F70F-11D0-B917-00A0C9223196" => "DesktopMicrophone",
            "DFF21BE3-F70F-11D0-B917-00A0C9223196" => "PersonalMicrophone",
            "DFF21BE4-F70F-11D0-B917-00A0C9223196" => "OmniDirectionalMicrophone",
            "DFF21BE5-F70F-11D0-B917-00A0C9223196" => "MicrophoneArray",
            "DFF21BE6-F70F-11D0-B917-00A0C9223196" => "ProcessingMicrophoneArray",
            "DFF21CE1-F70F-11D0-B917-00A0C9223196" => "Speaker",
            "DFF21CE2-F70F-11D0-B917-00A0C9223196" => "Headphones",
            "DFF21CE3-F70F-11D0-B917-00A0C9223196" => "HeadMountedDisplayAudio",
            "DFF21CE4-F70F-11D0-B917-00A0C9223196" => "DesktopSpeaker",
            "DFF21CE5-F70F-11D0-B917-00A0C9223196" => "RoomSpeaker",
            "DFF21CE6-F70F-11D0-B917-00A0C9223196" => "CommunicationSpeaker",
            "DFF21CE7-F70F-11D0-B917-00A0C9223196" => "LowFrequencyEffectsSpeaker",
            "DFF21DE1-F70F-11D0-B917-00A0C9223196" => "Handset",
            "DFF21DE2-F70F-11D0-B917-00A0C9223196" => "Headset",
            "DFF21EE1-F70F-11D0-B917-00A0C9223196" => "PhoneLine",
            "DFF21EE2-F70F-11D0-B917-00A0C9223196" => "Telephone",
            "DFF21EE3-F70F-11D0-B917-00A0C9223196" => "DownLinePhone",
            "DFF21FE1-F70F-11D0-B917-00A0C9223196" => "AnalogConnector",
            "DFF21FE2-F70F-11D0-B917-00A0C9223196" => "DigitalAudioInterface",
            "DFF21FE3-F70F-11D0-B917-00A0C9223196" => "LineConnector",
            "DFF21FE4-F70F-11D0-B917-00A0C9223196" => "LegacyAudioConnector",
            "DFF21FE5-F70F-11D0-B917-00A0C9223196" => "SPDIFInterface",
            "DFF21FE6-F70F-11D0-B917-00A0C9223196" => "1394DAStream",
            "DFF21FE7-F70F-11D0-B917-00A0C9223196" => "1394DVStreamSoundtrack",
            "DFF21FE8-F70F-11D0-B917-00A0C9223196" => "EmbeddedUndefined",
            // Processing subunits (verified live Windows 11 ksmedia.h GUIDs)
            "507AE360-C554-11D0-8A2B-00A0C9255AC1" => "DAC",
            "4D837FE0-C555-11D0-8A2B-00A0C9255AC1" => "ADC",
            "9DB7B9E0-C555-11D0-8A2B-00A0C9255AC1" => "SRC (SampleRateConverter)",
            "E573ADC0-C555-11D0-8A2B-00A0C9255AC1" => "SuperMix",
            "2CEAF780-C556-11D0-8A2B-00A0C9255AC1" => "Mux",
            "C0EB67D4-E807-11D0-958A-00C04FB925D3" => "Demux",
            "DA441A60-C556-11D0-8A2B-00A0C9255AC1" => "Sum",
            "02B223C0-C557-11D0-8A2B-00A0C9255AC1" => "Mute",
            "3A5ACC00-C557-11D0-8A2B-00A0C9255AC1" => "Volume",
            "E07F9040-C557-11D0-8A2B-00A0C9255AC1" => "Tone",
            "9D41B4A0-C557-11D0-8A2B-00A0C9255AC1" => "Equalizer",
            "E88C9BA0-C557-11D0-8A2B-00A0C9255AC1" => "AGC (AutoGain)",
            "144981E0-C558-11D0-8A2B-00A0C9255AC1" => "Delay",
            "41887440-C558-11D0-8A2B-00A0C9255AC1" => "Loudness",
            "A085651E-5F0D-4B36-A869-D195D6AB4B9E" => "PeakMeter",
            // Additional KS audio node types
            "3A247E73-D83D-4850-B4E5-23ADFB619C8F" => "AudioLoopback",
            "D1B9CC2A-F519-417F-91C9-55FA65481001" => "HDMI",
            "E47E4031-3EA6-418D-8F9B-B73843CCBA97" => "DisplayPort",
            "265E0C3F-FA39-4DF3-AB04-BE01B91E299A" => "BluetoothA2DP",
            "0D3B86A5-A890-4CD4-B031-91158C0A505F" => "BluetoothHFP",
            "1B581101-6879-4E1C-9E3A-B9DB5C8AA15F" => "USB",
            "E5323777-F976-4F5B-9B55-B94699C46E44" => "AudioModule",
            _ => $"KSNode({s})"
        };
    }

    public static string DecodeJackConnectionType(uint v) => v switch
    {
        0 => "Unknown",
        1 => "3.5mm Jack",
        2 => "1/4\" Jack",
        3 => "ATAPI Internal",
        4 => "RCA",
        5 => "Optical (TOSLINK)",
        6 => "Other Digital",
        7 => "Other Analog",
        8 => "Multichannel Analog DIN",
        9 => "XLR Professional",
        10 => "RJ-11 Modem",
        11 => "Combination Jack",
        _ => $"ConnType({v})"
    };

    public static string DecodeGeoLocation(uint v) => v switch
    {
        0x1 => "Rear",
        0x2 => "Front",
        0x3 => "Left",
        0x4 => "Right",
        0x5 => "Top",
        0x6 => "Bottom",
        0x7 => "Rear Panel",
        0x8 => "Riser",
        0x9 => "Inside Mobile Lid",
        0xA => "Drivebay",
        0xB => "HDMI",
        0xC => "Outside Mobile Lid",
        0xD => "ATAPI",
        0xE => "Not Applicable",
        0xF => "Reserved6",
        _ => $"Geo({v})"
    };

    public static string DecodeGenLocation(uint v) => v switch
    {
        0 => "PrimaryBox",
        1 => "Internal",
        2 => "Separate",
        3 => "Other",
        _ => $"GenLoc({v})"
    };

    public static string DecodePortConnection(uint v) => v switch
    {
        0 => "External Jack",
        1 => "Integrated Device",
        2 => "Integrated + Jack",
        3 => "Unknown",
        _ => $"PortConn({v})"
    };

    public static string DecodeAudioProcessingMode(string guidStr)
    {
        string s = guidStr.Trim('{', '}').ToUpperInvariant();
        return s switch
        {
            "C18E2F7E-933D-4965-B7D1-1EEF228D2AF3" => "Default",
            "9E90EA20-B493-4FD1-A1A8-7E1361A956CF" => "Raw",
            "D3993A3F-99C2-4402-B5EC-A92A0367664B" => "Communications",
            "FC1CFC9B-B9D6-4CFA-B5E0-4BB2166878B2" => "Speech",
            "4780004E-7133-41D8-8C74-660DADD2C0EE" => "Media",
            "B26FEB0D-EC94-477C-9494-D1AB8E753F6E" => "Movie",
            "98951333-B9CD-48B1-A0A3-FF40682D73F7" => "Notification",
            "D421759B-9E93-4CE2-BA49-0332C5C0C744" => "FarFieldSpeech",
            "C9453E73-8C5C-4463-9984-AF8BAB2F5447" => "Default (Legacy LFX)",
            "13AB3EBD-137E-4903-9D89-60BE8277FD17" => "Default (Legacy GFX)",
            _ => guidStr
        };
    }

    public static string DecodeControlInterface(Guid iid)
    {
        string s = iid.ToString("D").ToUpperInvariant();
        return s switch
        {
            "7FB7B48F-531D-44A2-BCB3-5AD5A134B3DC" => "IAudioVolumeLevel",
            "DF45AEEA-B74A-4B6B-AFAD-2366B6AA012E" => "IAudioMute",
            "DD79923C-0599-45E0-B8B6-C8DF7DB6E796" => "IAudioPeakMeter",
            "85401FD4-6DE4-4B9D-9869-2D6753A82F3C" => "IAudioAutoGainControl",
            "A2B1A1D9-4DB3-425D-A2B2-BD335CB3E2E5" => "IAudioBass",
            "BB11C46F-EC28-493C-B88A-5DB88062CE98" => "IAudioMidrange",
            "0A717812-694E-4907-B74B-BAFA5CFDCA7B" => "IAudioTreble",
            "7D8B1437-DD53-4350-9C1B-1EE2890BD938" => "IAudioLoudness",
            "72A22D78-CDE4-431D-B8CC-843A71199B6D" => "IAudioInputSelector",
            "4F03FD97-71D1-4D87-B0F5-150643F2411F" => "IAudioOutputSelector",
            "4509F757-2D46-4637-8E62-CE7DB944F57B" => "IKsJackDescription",
            "478F3A9B-E0C9-4827-9228-6F5505FFE76A" => "IKsJackDescription2",
            "3D5392F2-5439-40F1-AE65-F08F7B58C5FA" => "IKsJackSinkInformation",
            "3D78697B-6549-45E4-9CA1-5C1C9AC4F4CA" => "IKsFormatSupport",
            "28F54685-06FD-11D2-B27A-00A0C9223196" => "IKsControl",
            _ => iid.ToString("B")
        };
    }

    public static string DecodeApoFlags(uint flags)
    {
        var list = new List<string>();
        if ((flags & 0x1) != 0) list.Add("INPLACE");
        if ((flags & 0x2) != 0) list.Add("MIXER");
        if ((flags & 0x4) != 0) list.Add("SAMPLESPERFRAME_MUST_MATCH");
        if ((flags & 0x8) != 0) list.Add("DEFAULT");
        return list.Count > 0 ? string.Join(" | ", list) : $"0x{flags:X}";
    }

    public static string DecodeBluetoothServiceUuid(string uuid)
    {
        string u = uuid.Trim('{', '}').ToUpperInvariant();
        if (u.StartsWith("0000110B")) return "A2DP Sink (Stereo Audio)";
        if (u.StartsWith("0000110A")) return "A2DP Source (Stereo Audio)";
        if (u.StartsWith("0000110D")) return "A2DP Advanced Audio";
        if (u.StartsWith("0000111E")) return "HFP Hands-Free (Bidirectional Voice)";
        if (u.StartsWith("0000111F")) return "HFP Audio Gateway";
        if (u.StartsWith("00001108")) return "HSP Headset";
        if (u.StartsWith("0000110C") || u.StartsWith("0000110E") || u.StartsWith("0000110F")) return "AVRCP Remote Control";
        if (u.StartsWith("0000184E") || u.StartsWith("00001850") || u.StartsWith("00001853")) return "LE Audio";
        return uuid;
    }
}
