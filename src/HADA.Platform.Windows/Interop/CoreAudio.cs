using System.Runtime.InteropServices;

namespace HADA.Platform.Windows.Interop;

// Minimal Core Audio (MMDevice API) definitions. Vtable order matters: unused methods are declared only to keep
// the slots of the methods after them in the right place.

internal enum EDataFlow
{
    Render = 0,
    Capture = 1,
}

internal enum ERole
{
    Multimedia = 1,
    Communications = 2,
}

internal enum AudioSessionState
{
    Inactive = 0,
    Active = 1,
    Expired = 2,
}

[ComImport]
[Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
internal class MMDeviceEnumeratorComObject
{
}

[ComImport]
[Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    [PreserveSig]
    int EnumAudioEndpoints(EDataFlow dataFlow, uint stateMask, out IMMDeviceCollection? devices);

    [PreserveSig]
    int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice? endpoint);
}

[ComImport]
[Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceCollection
{
    [PreserveSig]
    int GetCount(out uint count);

    [PreserveSig]
    int Item(uint index, out IMMDevice? device);
}

[ComImport]
[Guid("D666063F-1587-4E43-81F1-B948E807363F")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    [PreserveSig]
    int Activate(ref Guid iid, uint classContext, nint activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object? instance);

    [PreserveSig]
    int OpenPropertyStore(uint access, out IPropertyStore? properties);
}

[ComImport]
[Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStore
{
    void GetCount();

    void GetAt();

    /// <summary>The value must be released with <see cref="NativeMethods.PropVariantClear"/>.</summary>
    [PreserveSig]
    int GetValue(in DevicePropertyKey key, out PropVariant value);
}

[ComImport]
[Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioEndpointVolume
{
    void RegisterControlChangeNotify();

    void UnregisterControlChangeNotify();

    void GetChannelCount();

    void SetMasterVolumeLevel();

    /// <param name="level">0 to 1.</param>
    /// <param name="eventContext">Identifies the caller to volume-change listeners; may be 0.</param>
    [PreserveSig]
    int SetMasterVolumeLevelScalar(float level, nint eventContext);

    void GetMasterVolumeLevel();

    [PreserveSig]
    int GetMasterVolumeLevelScalar(out float level);

    void SetChannelVolumeLevel();

    void SetChannelVolumeLevelScalar();

    void GetChannelVolumeLevel();

    void GetChannelVolumeLevelScalar();

    [PreserveSig]
    int SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, nint eventContext);

    [PreserveSig]
    int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
}

[ComImport]
[Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionManager2
{
    void GetAudioSessionControl();

    void GetSimpleAudioVolume();

    [PreserveSig]
    int GetSessionEnumerator(out IAudioSessionEnumerator? sessionEnum);
}

[ComImport]
[Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionEnumerator
{
    [PreserveSig]
    int GetCount(out int count);

    [PreserveSig]
    int GetSession(int index, out IAudioSessionControl? session);
}

[ComImport]
[Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionControl
{
    [PreserveSig]
    int GetState(out AudioSessionState state);
}

[ComImport]
[Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionControl2
{
    [PreserveSig]
    int GetState(out AudioSessionState state);

    void GetDisplayName();

    void SetDisplayName();

    void GetIconPath();

    void SetIconPath();

    void GetGroupingParam();

    void SetGroupingParam();

    void RegisterAudioSessionNotification();

    void UnregisterAudioSessionNotification();

    void GetSessionIdentifier();

    void GetSessionInstanceIdentifier();

    [PreserveSig]
    int GetProcessId(out uint processId);

    /// <summary>Returns <c>S_OK</c> (0) for the system sounds session, <c>S_FALSE</c> (1) for normal app sessions.</summary>
    [PreserveSig]
    int IsSystemSoundsSession();
}
