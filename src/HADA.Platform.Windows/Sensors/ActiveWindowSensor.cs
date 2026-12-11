using HADA.Core.Abstractions;
using HADA.Core.Entities;
using HADA.Core.Hosting;
using HADA.Core.Models;
using Microsoft.Extensions.Logging;

namespace HADA.Platform.Windows.Sensors;

/// <summary>
/// Publishes the title of the focused window. Must run in the user's session (the tray app), not the service.
/// </summary>
/// <remarks>
/// Polling rather than a foreground-change hook also catches title changes within the same window, such as browser tabs.
/// </remarks>
public sealed partial class ActiveWindowSensor(
    IEventBus bus, IEntityRegistry registry, ILogger<ActiveWindowSensor>? logger = null) : EagerBackgroundService
{
    public const string EntityId = BuiltInEntityIds.ActiveWindow;

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await registry.RegisterAsync(
            BuiltInDescriptors.ActiveWindow,
            stoppingToken);

        ForegroundWindowInfo? last = null;
        using var timer = new PeriodicTimer(PollInterval);
        do
        {
            ForegroundWindowInfo? current;
            try
            {
                current = ForegroundWindow.TryRead();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (logger is not null)
                {
                    LogReadFailed(logger, ex);
                }

                continue;
            }

            if (current is not { } window || current == last)
            {
                continue;
            }

            last = current;
            await bus.PublishAsync(
                new TelemetryEvent
                {
                    SensorId = EntityId,
                    State = window.Title.Length > 0 ? window.Title : window.ProcessName ?? "unknown",
                    Attributes = new Dictionary<string, object?> { ["process_name"] = window.ProcessName },
                },
                stoppingToken);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Reading the active window failed.")]
    private static partial void LogReadFailed(ILogger logger, Exception exception);
}
