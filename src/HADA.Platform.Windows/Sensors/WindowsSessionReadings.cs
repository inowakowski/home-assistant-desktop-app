using HADA.Core.Abstractions;

namespace HADA.Platform.Windows.Sensors;

/// <summary>What the session's sensors read, from Windows.</summary>
public sealed class WindowsSessionReadings : ISessionReadings, IDisposable
{
    private readonly Lock _gate = new();
    private readonly AudioCaptureSessions _audioCapture = new();
    private CameraActivityMonitor? _cameraMonitor;
    private bool _cameraMonitorAttempted;
    private bool _disposed;

    public TimeSpan? ReadIdleTime() => UserInput.TryReadIdleTime();

    public IReadOnlyList<string>? AppsUsing(CaptureDevice device) => device switch
    {
        CaptureDevice.Microphone => MediaCapture.CombineApps(_audioCapture.ActiveApps(), MediaCapture.AppsUsing(MediaCapture.Microphone)),
        CaptureDevice.Camera => MediaCapture.CombineApps(ReadCameraApps(), MediaCapture.AppsUsing(MediaCapture.Camera)),
        _ => null,
    };

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _audioCapture.Dispose();
            _cameraMonitor?.Dispose();
            _cameraMonitor = null;
        }
    }

    private IReadOnlyList<string> ReadCameraApps()
    {
        CameraActivityMonitor? monitor;
        lock (_gate)
        {
            if (_disposed)
            {
                return [];
            }

            if (!_cameraMonitorAttempted)
            {
                _cameraMonitorAttempted = true;
                _cameraMonitor = CameraActivityMonitor.TryStart();
            }

            monitor = _cameraMonitor;
        }

        return monitor?.ActiveApps() ?? [];
    }
}
