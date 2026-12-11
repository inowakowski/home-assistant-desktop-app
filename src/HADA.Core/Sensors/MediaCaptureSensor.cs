using HADA.Core.Abstractions;
using HADA.Core.Entities;
using HADA.Core.Hosting;
using HADA.Core.Messaging;
using Microsoft.Extensions.Logging;

namespace HADA.Core.Sensors;

/// <summary>
/// Publishes whether the microphone and the camera are in use, with the apps using them as an attribute where the
/// system names them. Runs in the user's session. Left out where the system does not tell.
/// </summary>
public sealed partial class MediaCaptureSensor(
    IEventBus bus, IEntityRegistry registry, ISessionReadings session, ILogger<MediaCaptureSensor>? logger = null) : EagerBackgroundService
{
    public const string MicrophoneEntityId = BuiltInEntityIds.MicrophoneInUse;
    public const string CameraEntityId = BuiltInEntityIds.CameraInUse;

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (Read(CaptureDevice.Microphone).InUse is null && Read(CaptureDevice.Camera).InUse is null)
        {
            return;
        }

        await registry.RegisterAsync(
            new EntityDescriptor
            {
                Id = MicrophoneEntityId,
                Name = "Microphone in use",
                Kind = EntityKind.BinarySensor,
                Icon = "mdi:microphone",
            },
            stoppingToken);
        await registry.RegisterAsync(
            new EntityDescriptor
            {
                Id = CameraEntityId,
                Name = "Camera in use",
                Kind = EntityKind.BinarySensor,
                Icon = "mdi:webcam",
            },
            stoppingToken);

        var publisher = new ChangeOnlyPublisher(bus);
        using var timer = new PeriodicTimer(PollInterval);
        do
        {
            await PublishAsync(publisher, MicrophoneEntityId, CaptureDevice.Microphone, stoppingToken);
            await PublishAsync(publisher, CameraEntityId, CaptureDevice.Camera, stoppingToken);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private ValueTask PublishAsync(ChangeOnlyPublisher publisher, string entityId, CaptureDevice device, CancellationToken cancellationToken)
    {
        (bool? InUse, IReadOnlyList<string>? Apps) reading;
        try
        {
            reading = Read(device);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Transient OS/COM failures (e.g. a headset unplugging) must not kill the polling loop.
            if (logger is not null)
            {
                LogReadFailed(logger, device, ex);
            }

            return ValueTask.CompletedTask;
        }

        if (reading.InUse is not { } inUse)
        {
            return ValueTask.CompletedTask;
        }

        return publisher.PublishAsync(
            entityId,
            BinaryState.From(inUse),
            reading.Apps is { } apps ? new Dictionary<string, object?> { ["apps"] = apps } : null,
            cancellationToken);
    }

    /// <summary>Whether the device is in use, and by which apps where the system names them; the apps are asked for once.</summary>
    private (bool? InUse, IReadOnlyList<string>? Apps) Read(CaptureDevice device) =>
        session.AppsUsing(device) is { } apps ? (apps.Count > 0, apps) : (session.IsInUse(device), null);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Reading {Device} usage failed.")]
    private static partial void LogReadFailed(ILogger logger, CaptureDevice device, Exception exception);
}
