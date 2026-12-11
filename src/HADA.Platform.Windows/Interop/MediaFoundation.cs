using System.Runtime.InteropServices;

namespace HADA.Platform.Windows.Interop;

// Minimal Media Foundation Sensor Activity Monitor definitions (mfidl.h, Windows 10 1703+).
// Vtable order matters: unused methods are declared only to keep the slots of the methods after them in the right place.

[ComImport]
[Guid("39DC7F4A-B141-4719-813C-A7F46162A2B8")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFSensorProcessActivity
{
    [PreserveSig]
    int GetProcessId(out uint processId);

    void GetReportTime();

    void GetStreamingMode();

    [PreserveSig]
    int GetStreamingState([MarshalAs(UnmanagedType.Bool)] out bool streaming);
}

[ComImport]
[Guid("3E8C4BE1-A8C2-4528-90DE-2851BDE5FEAD")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFSensorActivityReport
{
    void GetFriendlyName();

    void GetSymbolicLink();

    [PreserveSig]
    int GetProcessCount(out uint count);

    [PreserveSig]
    int GetProcessActivity(uint index, out IMFSensorProcessActivity? processActivity);
}

[ComImport]
[Guid("683F7A5E-4A19-43CD-B1A9-DBF4AB3F7777")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFSensorActivitiesReport
{
    [PreserveSig]
    int GetCount(out uint count);

    [PreserveSig]
    int GetActivityReport(uint index, out IMFSensorActivityReport? report);
}

[ComImport]
[Guid("DE50EC22-251E-4274-8573-0E401479497E")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFSensorActivitiesReportCallback
{
    [PreserveSig]
    int OnActivitiesReport([MarshalAs(UnmanagedType.Interface)] IMFSensorActivitiesReport? sensorActivitiesReport);
}

[ComImport]
[Guid("D0CEF145-B3F4-4340-A2E5-7A5080CA05CB")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFSensorActivityMonitor
{
    [PreserveSig]
    int Start();

    [PreserveSig]
    int Stop();
}

internal static partial class MediaFoundationNative
{
    /// <summary>MF_VERSION for Windows Vista and later (MF_SDK_VERSION &lt;&lt; 16 | MF_API_VERSION).</summary>
    public const uint MfVersion = 0x00020070;

    /// <summary>MFSTARTUP_LITE: skips Media Foundation sockets initialization.</summary>
    public const uint MfStartupLite = 1;

    [LibraryImport("mfplat.dll")]
    public static partial int MFStartup(uint version, uint flags);

    [LibraryImport("mfplat.dll")]
    public static partial int MFShutdown();

    [DllImport("mfsensorgroup.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern int MFCreateSensorActivityMonitor(
        [MarshalAs(UnmanagedType.Interface)] IMFSensorActivitiesReportCallback callback,
        out IMFSensorActivityMonitor? activityMonitor);
}
