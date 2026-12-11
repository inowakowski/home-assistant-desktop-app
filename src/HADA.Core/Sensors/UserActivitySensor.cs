using System.Globalization;
using HADA.Core.Abstractions;
using HADA.Core.Entities;
using HADA.Core.Hosting;
using HADA.Core.Messaging;
using HADA.Core.Models;
using Microsoft.Extensions.Logging;

namespace HADA.Core.Sensors;

/// <summary>
/// Publishes whether someone used the keyboard or mouse lately: within the last minute, unless the user chose
/// another threshold. Must run in the user's session. Left out where the system does not tell.
/// </summary>
/// <remarks>
/// A short window keeps the sensor responsive; "idle for 10 minutes" can also be expressed in Home Assistant
/// with a <c>for:</c> condition on the off state.
/// </remarks>
/// <param name="activeWindow">
/// How long after the last input the user still counts as active. Asked on every reading, so a changed setting
/// takes effect at once.
/// </param>
public sealed partial class UserActivitySensor(
    IEventBus bus,
    IEntityRegistry registry,
    ISessionReadings session,
    Func<TimeSpan>? activeWindow = null,
    ILogger<UserActivitySensor>? logger = null)
    : EagerBackgroundService
{
    public const string EntityId = BuiltInEntityIds.UserActive;

    public static readonly TimeSpan DefaultActiveWindow = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (session.ReadIdleTime() is null)
        {
            return;
        }

        await registry.RegisterAsync(
            new EntityDescriptor
            {
                Id = EntityId,
                Name = "User active",
                Kind = EntityKind.BinarySensor,
                Icon = "mdi:account-clock",
            },
            stoppingToken);

        var publisher = new ChangeOnlyPublisher(bus);
        using var timer = new PeriodicTimer(PollInterval);
        do
        {
            TimeSpan? read;
            try
            {
                read = session.ReadIdleTime();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (logger is not null)
                {
                    LogReadFailed(logger, ex);
                }

                continue;
            }

            if (read is { } idle)
            {
                await publisher.PublishAsync(
                    EntityId, BinaryState.From(idle < (activeWindow?.Invoke() ?? DefaultActiveWindow)), cancellationToken: stoppingToken);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Reading user idle time failed.")]
    private static partial void LogReadFailed(ILogger logger, Exception exception);
}

/// <summary>
/// Publishes how long nobody has used the keyboard or mouse, in whole minutes, so 0 while someone is at the computer.
/// Must run in the user's session. Left out where the system does not tell.
/// </summary>
public sealed partial class IdleTimeSensor(
    IEventBus bus, IEntityRegistry registry, ISessionReadings session, ILogger<IdleTimeSensor>? logger = null) : EagerBackgroundService
{
    public const string EntityId = BuiltInEntityIds.IdleTime;

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (session.ReadIdleTime() is null)
        {
            return;
        }

        await registry.RegisterAsync(
            new EntityDescriptor
            {
                Id = EntityId,
                Name = "Idle time",
                Kind = EntityKind.Sensor,
                DeviceClass = "duration",
                UnitOfMeasurement = "min",
                StateClass = "measurement",
                Icon = "mdi:timer-sand",
            },
            stoppingToken);

        // Whole minutes change at most once a minute while nobody is there, and not at all while somebody is.
        var publisher = new ChangeOnlyPublisher(bus);
        using var timer = new PeriodicTimer(PollInterval);
        do
        {
            TimeSpan? read;
            try
            {
                read = session.ReadIdleTime();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (logger is not null)
                {
                    LogReadFailed(logger, ex);
                }

                continue;
            }

            if (read is { } idle)
            {
                await publisher.PublishAsync(
                    EntityId, ((long)idle.TotalMinutes).ToString(CultureInfo.InvariantCulture), cancellationToken: stoppingToken);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Reading idle time failed.")]
    private static partial void LogReadFailed(ILogger logger, Exception exception);
}
