using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using HADA.Platform.Windows.Interop;

namespace HADA.Platform.Windows.Sensors;

/// <summary>
/// Finds apps actively recording through Windows Core Audio (WASAPI) on any active capture endpoint.
/// Works on Windows 11 26H1+ where CapabilityAccessManager moved live usage tracking from the ConsentStore registry
/// to its private SQLite database.
/// </summary>
public sealed class AudioCaptureSessions : IDisposable
{
    private const uint ClassContextAll = 0x17;
    private const uint DeviceStateActive = 1;

    private readonly Lock _gate = new();
    private IMMDeviceEnumerator? _enumerator;
    private bool _disposed;

    /// <summary>Returns the sorted names of apps with an active audio capture session right now.</summary>
    public IReadOnlyList<string> ActiveApps()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var apps = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                _enumerator ??= (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                if (_enumerator.EnumAudioEndpoints(EDataFlow.Capture, DeviceStateActive, out var devices) != 0 || devices is null)
                {
                    return [];
                }

                try
                {
                    if (devices.GetCount(out var count) != 0)
                    {
                        return [];
                    }

                    for (uint i = 0; i < count; i++)
                    {
                        if (devices.Item(i, out var device) != 0 || device is null)
                        {
                            continue;
                        }

                        try
                        {
                            CollectDeviceSessions(device, apps);
                        }
                        catch (COMException)
                        {
                            // A capture device disconnected while being inspected; check the remaining devices.
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(device);
                        }
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(devices);
                }
            }
            catch (COMException)
            {
                // The audio service restarted or has no active endpoints right now; retry on the next poll.
                ReleaseEnumerator();
            }

            return [.. apps];
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ReleaseEnumerator();
        }
    }

    private void ReleaseEnumerator()
    {
        if (_enumerator is not null)
        {
            Marshal.ReleaseComObject(_enumerator);
            _enumerator = null;
        }
    }

    private static void CollectDeviceSessions(IMMDevice device, SortedSet<string> apps)
    {
        object? activated = null;
        try
        {
            var iid = typeof(IAudioSessionManager2).GUID;
            if (device.Activate(ref iid, ClassContextAll, 0, out activated) != 0 || activated is not IAudioSessionManager2 manager)
            {
                return;
            }

            if (manager.GetSessionEnumerator(out var sessions) != 0 || sessions is null)
            {
                return;
            }

            try
            {
                if (sessions.GetCount(out var sessionCount) != 0)
                {
                    return;
                }

                for (var j = 0; j < sessionCount; j++)
                {
                    if (sessions.GetSession(j, out var session) != 0 || session is null)
                    {
                        continue;
                    }

                    try
                    {
                        if (session.GetState(out var state) != 0 || state != AudioSessionState.Active)
                        {
                            continue;
                        }

                        if (session is not IAudioSessionControl2 session2)
                        {
                            continue;
                        }

                        if (session2.IsSystemSoundsSession() == 0)
                        {
                            continue;
                        }

                        if (session2.GetProcessId(out var pid) == 0 && pid != 0
                            && MediaCapture.ProcessNameFor(pid) is { } name)
                        {
                            apps.Add(name);
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(session);
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(sessions);
            }
        }
        finally
        {
            if (activated is not null)
            {
                Marshal.ReleaseComObject(activated);
            }
        }
    }
}

/// <summary>
/// Watches active camera streaming through Media Foundation's Sensor Activity Monitor (Windows Camera Frame Server,
/// Windows 10 1703+). Keeps a live snapshot updated by OS callbacks without touching or opening any camera itself.
/// </summary>
public sealed class CameraActivityMonitor : IDisposable
{
    private readonly Lock _gate = new();
    private IMFSensorActivityMonitor? _monitor;
    private ReportCallback? _callback;
    private bool _mfStarted;
    private bool _disposed;
    private string[] _activeApps = [];

    private CameraActivityMonitor()
    {
    }

    /// <summary>Whether the Media Foundation monitor started successfully.</summary>
    public bool IsActive => Volatile.Read(ref _monitor) is not null;

    /// <summary>
    /// Starts watching camera activity, or returns <see langword="null"/> on Windows editions without Media Foundation
    /// sensor monitoring (such as Windows N without the Media Feature Pack or older builds).
    /// </summary>
    public static CameraActivityMonitor? TryStart()
    {
        var instance = new CameraActivityMonitor();
        if (instance.StartCore())
        {
            return instance;
        }

        instance.Dispose();
        return null;
    }

    /// <summary>The sorted names of apps actively streaming from any camera as of the latest OS report.</summary>
    public IReadOnlyList<string> ActiveApps() => Volatile.Read(ref _activeApps);

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_monitor is not null)
            {
                try
                {
                    _ = _monitor.Stop();
                }
                catch (COMException)
                {
                    // Shutting down anyway.
                }

                Marshal.ReleaseComObject(_monitor);
                _monitor = null;
            }

            _callback = null;
            Volatile.Write(ref _activeApps, []);

            if (_mfStarted)
            {
                _mfStarted = false;
                try
                {
                    _ = MediaFoundationNative.MFShutdown();
                }
                catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or COMException)
                {
                }
            }
        }
    }

    private bool StartCore()
    {
        try
        {
            if (MediaFoundationNative.MFStartup(MediaFoundationNative.MfVersion, MediaFoundationNative.MfStartupLite) != 0)
            {
                return false;
            }

            _mfStarted = true;
            var callback = new ReportCallback(this);
            if (MediaFoundationNative.MFCreateSensorActivityMonitor(callback, out var monitor) != 0 || monitor is null)
            {
                return false;
            }

            _callback = callback;
            _monitor = monitor;
            return monitor.Start() == 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or COMException or InvalidCastException)
        {
            return false;
        }
    }

    private void UpdateFromReport(IMFSensorActivitiesReport? report)
    {
        var apps = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        if (report is not null && report.GetCount(out var sensorCount) == 0)
        {
            for (uint i = 0; i < sensorCount; i++)
            {
                if (report.GetActivityReport(i, out var sensor) != 0 || sensor is null)
                {
                    continue;
                }

                try
                {
                    if (sensor.GetProcessCount(out var processCount) != 0)
                    {
                        continue;
                    }

                    for (uint j = 0; j < processCount; j++)
                    {
                        if (sensor.GetProcessActivity(j, out var activity) != 0 || activity is null)
                        {
                            continue;
                        }

                        try
                        {
                            if (activity.GetStreamingState(out var streaming) == 0
                                && streaming
                                && activity.GetProcessId(out var pid) == 0
                                && pid != 0
                                && MediaCapture.ProcessNameFor(pid) is { } name)
                            {
                                apps.Add(name);
                            }
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(activity);
                        }
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(sensor);
                }
            }
        }

        Volatile.Write(ref _activeApps, [.. apps]);
    }

    private sealed class ReportCallback(CameraActivityMonitor owner) : IMFSensorActivitiesReportCallback
    {
        public int OnActivitiesReport(IMFSensorActivitiesReport? sensorActivitiesReport)
        {
            try
            {
                owner.UpdateFromReport(sensorActivitiesReport);
            }
            catch (Exception)
            {
                // Never let a managed exception cross back into native Media Foundation threads.
            }

            return 0;
        }
    }
}
